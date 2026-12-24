using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record Stm32OfficialRun(
    bool Succeeded,
    string Ioc,
    string Log,
    IReadOnlyList<string> Errors,
    string GeneratedDirectory = "",
    IReadOnlyList<string>? QueryLines = null);

public sealed partial class Stm32CubeMxEngine
{
    private const int MaxLogChars = 2_000_000;
    private const int MaxQueryLines = 20_000;
    private static readonly TimeSpan ValidationTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(15);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly Regex KoRegex = new(@"^\s*KO\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PluginErrorRegex = new(@"Error:\s*true\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex ExceptionRegex = new(@"(Exception in thread|java\.lang\.[A-Za-z]+Exception|Caused by:\s|\bat\s+[A-Za-z0-9_$.]+\([A-Za-z0-9_$.]+\.java:\d+\))", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BenignRegex = new(@"(WARN|WARNING|INFO|DEBUG|Loading|Loaded|Starting|Started|Shutdown|Shutting down|Closing|Closed|Saving|Saved|Generating|Generated|Copying|Copied|Downloading|Downloaded|Checking|Checked|Validating|Validated|Initializing|Initialized|Opening|Opened|Reading|Read|Writing|Written|Parsing|Parsed|Resolving|Resolved|Updating|Updated|Installing|Installed|Removing|Removed|Creating|Created|Deleting|Deleted|Scanning|Scanned|Searching|Searched|Found|Not found|No |Please |Using |Used |Trying |Tried |Waiting |Waited |Skipping|Skipped|Ignoring|Ignored|Retrying|Retried|Successfully|Completed|Finished|Done|OK\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex SafeTokenRegex = new(@"^[A-Za-z0-9_.\-]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeIdentifierRegex = new(@"^[A-Za-z0-9_.\-+/()]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeValueRegex = new(@"^[A-Za-z0-9_.\-+/():, ]{1,256}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafePathRegex = new(@"^[A-Za-z0-9_.\-+/():\\ ]{1,1024}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeNameRegex = new(@"^[A-Za-z0-9_.\-]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> QueryCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["modes"] = "get mode available",
        ["activeModes"] = "get mode active",
        ["parameters"] = "get mode_param_list",
        ["dmaRequests"] = "dma available_periph_requests",
        ["interrupts"] = "NVIC get_ip_interrupts",
        ["pinFunctions"] = "get functions",
        ["clockChoices"] = "clock resolution"
    };

    private static readonly HashSet<string> AllowedToolchains = new(StringComparer.OrdinalIgnoreCase)
    {
        "CMake", "MDK-ARM", "EWARM", "Makefile", "STM32CubeIDE"
    };

    private static readonly HashSet<string> AllowedCompilers = new(StringComparer.OrdinalIgnoreCase)
    {
        "GCC", "ST Arm Clang"
    };

    private static readonly HashSet<string> AllowedCopyModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "copy only", "copy all", "copy as reference"
    };

    private static readonly string[] FormatArtifacts =
    {
        "CMakeLists.txt", ".uvprojx", ".ewp", "Makefile", ".project"
    };

    private readonly Stm32OfficialDatabase _db;

    public Stm32CubeMxEngine(Stm32OfficialDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public Task<Stm32OfficialRun> ValidateAsync(Stm32OfficialProject project, Action<string>? progress = null, CancellationToken cancellationToken = default) =>
        ValidateCoreAsync(project,null,progress,cancellationToken);

    private async Task<Stm32OfficialRun> ValidateCoreAsync(Stm32OfficialProject project,string? extraQuery, Action<string>? progress, CancellationToken cancellationToken,bool reloadClock=false,string? preQuery=null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var device = ResolveDevice(project);
        var scratch = CreateScratch();
        try
        {
            var initial = ResolveInitialIoc(project, device, out var initialError);
            if (initial is null)
                return Failure(initialError ?? "Initial IOC is missing or does not match the selected device.", "");

            var script = BuildScript(project, device, initial, scratch, null, null, extraQuery,reloadClock,preQuery);
            var result = await RunCubeMxAsync(script, scratch, ValidationTimeout, progress, cancellationToken).ConfigureAwait(false);
            var errors = new List<string>(result.Errors);
            string verifiedLog=result.Log;
            var iocPath = Path.Combine(scratch, "snapshot.ioc");
            string ioc = "";
            if (File.Exists(iocPath))
            {
                ioc = File.ReadAllText(iocPath);
                if(result.ExitCode==0&&errors.Count==0&&project.Actions.Any(a=>Stm32OfficialPinAliases.AliasParameter(a,device)))
                {
                    try
                    {
                        if(!Stm32IocDocument.MatchesReference(Stm32IocDocument.Parse(ioc),device.Entry.ReferenceName))
                            throw new InvalidDataException("不能将 GPIO 参数应用到不匹配的官方型号。");
                        var overlay=Stm32OfficialPinAliases.Prepare(project,device,_db,ioc);
                        if(overlay.Text!=ioc)
                        {
                            var second=Path.Combine(scratch,"pin-properties");Directory.CreateDirectory(second);
                            var patched=Path.Combine(second,"input.ioc");var final=Path.Combine(second,"confirmed.ioc");
                            File.WriteAllText(patched,overlay.Text,new UTF8Encoding(false));
                            var cmds="config load "+Quote(patched)+"\nconfig saveext "+Quote(final)+"\nexit\n";
                            var checkedRun=await RunCubeMxAsync(cmds,second,ValidationTimeout,progress,cancellationToken).ConfigureAwait(false);
                            verifiedLog+="\n"+checkedRun.Log;errors.AddRange(checkedRun.Errors);
                            if(checkedRun.ExitCode!=0||!File.Exists(final))errors.Add("官方引擎未完成别名引脚参数复核。");
                            else
                            {
                                var reloaded=File.ReadAllText(final);
                                Stm32OfficialPinAliases.Verify(overlay,ioc,reloaded,errors);
                                ioc=reloaded;
                            }
                        }
                        else Stm32OfficialPinAliases.Verify(overlay,ioc,ioc,errors);
                    }
                    catch(InvalidDataException ex){errors.Add(ex.Message);}
                }
                var values = Stm32IocDocument.Parse(ioc);
                if (!Stm32IocDocument.MatchesReference(values, device.Entry.ReferenceName))
                    errors.Add($"Official snapshot does not match device '{device.Entry.ReferenceName}'.");
                else
                {
                    var expectedContext = Stm32OfficialTrustZone.ReadContext(initial);
                    if (expectedContext is not null && Stm32OfficialTrustZone.ReadContext(ioc) != expectedContext)
                        errors.Add($"官方引擎没有保留所选工程上下文 {expectedContext}；此结果不会用于生成。");
                    VerifyRequested(project, ioc, values, errors);
                    errors.AddRange(Stm32GpioReadback.Check(project, device, _db, ioc, values));
                }
            }
            else errors.Add("Official snapshot IOC was not produced.");

            var succeeded = result.ExitCode == 0 && errors.Count == 0 && ioc.Length > 0;
            return new Stm32OfficialRun(succeeded, succeeded ? ioc : "", verifiedLog, errors.Distinct(StringComparer.Ordinal).ToArray(), QueryLines: extraQuery is null && preQuery is null ? null : result.Lines);
        }
        finally
        {
            TryDeleteDirectory(scratch);
        }
    }

    public async Task<Stm32OfficialRun> GenerateAsync(Stm32OfficialProject project, string output, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("Output directory is required.", nameof(output));

        var validation = await ValidateAsync(project, progress, cancellationToken).ConfigureAwait(false);
        if (!validation.Succeeded)
            return validation with { GeneratedDirectory = "" };

        var device = ResolveDevice(project);
        var target = Path.GetFullPath(output);
        var scratch = CreateScratch();
        try
        {
            var acceptedIoc = Path.Combine(scratch, "accepted.ioc");
            File.WriteAllText(acceptedIoc, validation.Ioc, new UTF8Encoding(false));

            var staging = Path.Combine(scratch, "stage");
            Directory.CreateDirectory(staging);
            var script = BuildScript(project, device, validation.Ioc, scratch, staging, acceptedIoc, null);
            var result = await RunCubeMxAsync(script, scratch, GenerationTimeout, progress, cancellationToken).ConfigureAwait(false);
            var errors = new List<string>(result.Errors);
            if (result.ExitCode != 0) errors.Add($"STM32CubeMX exited with code {result.ExitCode}.");
            if (!Directory.Exists(staging) || !Directory.EnumerateFileSystemEntries(staging).Any())
                errors.Add("STM32CubeMX did not generate any files.");
            else
                VerifyGenerationArtifacts(staging, errors);
            if (errors.Count > 0)
                return new Stm32OfficialRun(false, "", result.Log, errors.Distinct(StringComparer.Ordinal).ToArray());

            var generated = CollectGeneratedFiles(staging);
            if (generated.Count == 0)
                return new Stm32OfficialRun(false, "", result.Log, ["Generated output is empty."]);

            var manifest = LoadManifest(target);
            var plan = BuildPlan(target, staging, generated, manifest, errors);
            if (errors.Count > 0)
                return new Stm32OfficialRun(false, "", result.Log, errors.Distinct(StringComparer.Ordinal).ToArray());

            ApplyPlan(target, staging, plan, manifest, project, validation.Ioc, device, scratch, errors);
            if (errors.Count > 0)
                return new Stm32OfficialRun(false, "", result.Log, errors.Distinct(StringComparer.Ordinal).ToArray());
            return new Stm32OfficialRun(true, validation.Ioc, result.Log, [], target);
        }
        finally
        {
            TryDeleteDirectory(scratch);
        }
    }

    public async Task<Stm32OfficialRun> QueryAsync(Stm32OfficialProject project, string queryKind, string target, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(queryKind) || !QueryCommands.TryGetValue(queryKind.Trim(), out var command))
            return Failure($"Unsupported query kind '{queryKind}'.", "");

        var kind = queryKind.Trim();
        var targetText = (target ?? "").Trim();
        if (targetText.Length > 0 && !SafeIdentifierRegex.IsMatch(targetText))
            return Failure("Query target must be a simple identifier.", "");

        string queryLine;
        if (string.Equals(kind, "clockChoices", StringComparison.OrdinalIgnoreCase))
        {
            queryLine = command;
        }
        else if (string.Equals(kind, "parameters", StringComparison.OrdinalIgnoreCase))
        {
            if (targetText.Length == 0)
                return Failure("Query 'parameters' requires a target of the form 'IP mode'.", "");
            var parts = targetText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !SafeIdentifierRegex.IsMatch(parts[0]) || !SafeIdentifierRegex.IsMatch(parts[1]))
                return Failure("Query 'parameters' requires a target of the form 'IP mode'.", "");
            queryLine = $"{command} {parts[0]} {parts[1]}";
        }
        else
        {
            if (targetText.Length == 0)
                return Failure($"Query '{kind}' requires a target.", "");
            queryLine = $"{command} {targetText}";
        }

        var device = ResolveDevice(project);
        var scratch = CreateScratch();
        try
        {
            var initial = ResolveInitialIoc(project, device, out var initialError);
            if (initial is null) return Failure(initialError ?? "Initial IOC is missing.", "");

            var queryProject=project;
            if(project.Actions.Any(a=>Stm32OfficialPinAliases.AliasParameter(a,device)))
            {
                if(!string.IsNullOrEmpty(project.VerifiedIoc)&&project.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(project))
                    initial=project.VerifiedIoc;
                else
                {
                    var preflight=await ValidateAsync(project,progress,cancellationToken).ConfigureAwait(false);
                    if(!preflight.Succeeded)return preflight;
                    initial=preflight.Ioc;
                }
                queryProject=Stm32OfficialProjectStore.Clone(project);queryProject.Actions.Clear();
            }
            var script = BuildScript(queryProject, device, initial, scratch, null, null, queryLine);
            var result = await RunCubeMxAsync(script, scratch, ValidationTimeout, progress, cancellationToken).ConfigureAwait(false);
            var lines = result.Lines
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Where(l => !KoRegex.IsMatch(l) && !PluginErrorRegex.IsMatch(l) && !ExceptionRegex.IsMatch(l))
                .Where(l => !BenignRegex.IsMatch(l))
                .Take(MaxQueryLines)
                .ToArray();
            var succeeded = result.ExitCode == 0 && result.Errors.Count == 0;
            return new Stm32OfficialRun(succeeded, "", result.Log, result.Errors, "", lines);
        }
        finally
        {
            TryDeleteDirectory(scratch);
        }
    }

    public static string RenderAction(Stm32OfficialAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        static string T(string value) => (value ?? "").Trim();

        return action.Kind switch
        {
            Stm32OfficialActionKind.Mode => $"set mode {RequireIdentifier(T(action.Target), "mode target")} {RenderModeName(T(action.Name))}",
            Stm32OfficialActionKind.ModeReset => $"reset mode {RequireIdentifier(T(action.Target), "mode target")} {RenderModeName(T(action.Name))}",
            Stm32OfficialActionKind.Pin => string.IsNullOrWhiteSpace(action.Name)
                ? "reset pin " + RequireIdentifier(T(action.Target), "pin")
                : $"set pin {RequireIdentifier(T(action.Target), "pin")} {RequireIdentifier(T(action.Name), "pin signal")}",
            Stm32OfficialActionKind.GpioParameter when T(action.Name) == "GPIO_Label" && T(action.Value).Length == 0
                => $"set gpio parameters {RequireIdentifier(T(action.Target), "gpio target")} GPIO_Label \"\"",
            Stm32OfficialActionKind.GpioParameter => $"set gpio parameters {RequireIdentifier(T(action.Target), "gpio target")} {RequireIdentifier(T(action.Name), "gpio parameter")} {RequireValue(T(action.Value), "gpio value")}",
            Stm32OfficialActionKind.IpParameter => $"set ip parameters {RequireIdentifier(T(action.Target), "ip target")} {RequireIdentifier(T(action.Name), "ip parameter")} {RequireValue(T(action.Value), "ip value")}",
            Stm32OfficialActionKind.Clock => $"clock set {RequireIdentifier(T(action.Target), "clock target")} {RequireValue(T(action.Value), "clock value")}",
            Stm32OfficialActionKind.ClockResolve => "clock resolution",
            Stm32OfficialActionKind.DmaAdd => $"dma add {RequireIdentifier(T(action.Target), "dma target")}",
            Stm32OfficialActionKind.DmaDelete => $"dma delete {RequireIdentifier(T(action.Target), "dma target")}",
            Stm32OfficialActionKind.DmaFlow => $"dma set_flow {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma flow")}",
            Stm32OfficialActionKind.DmaParameter => string.IsNullOrWhiteSpace(action.Extra)
                ? $"dma set_param {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma parameter")} {RequireValue(T(action.Value), "dma value")}"
                : $"dma set_param {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma parameter")} {RequireValue(T(action.Value), "dma value")} {RequireIdentifier(T(action.Extra), "dma flow")}",
            Stm32OfficialActionKind.NvicEnable => $"NVIC enable {RequireIdentifier(T(action.Target), "nvic target")}",
            Stm32OfficialActionKind.NvicDisable => $"NVIC disable {RequireIdentifier(T(action.Target), "nvic target")}",
            Stm32OfficialActionKind.NvicPriorityGroup => $"NVIC set_prioritygroup {RequireIdentifier(T(action.Target), "nvic group")}",
            Stm32OfficialActionKind.NvicPriority => $"NVIC set_priority {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic priority")}",
            Stm32OfficialActionKind.NvicSubpriority => $"NVIC set_subpriority {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic subpriority")}",
            Stm32OfficialActionKind.NvicHandler => $"NVIC set_irqhandlergenerated {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic handler")}",
            Stm32OfficialActionKind.NvicFreeRtos => $"NVIC set_usesfreertosfunctions {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic freertos")}",
            Stm32OfficialActionKind.Driver => $"setDriver {RequireIdentifier(T(action.Target), "driver target")} {RequireIdentifier(T(action.Name), "driver name")}",
            Stm32OfficialActionKind.Context => $"set context {RequireIdentifier(T(action.Target), "context target")} {RequireIdentifier(T(action.Name), "context name")}",
            Stm32OfficialActionKind.ContextProject => $"set contextProject {RequireIdentifier(T(action.Target), "context project target")} {RequireIdentifier(T(action.Name), "context project name")}",
            Stm32OfficialActionKind.PackEnable => RenderPackEnable(action),
            Stm32OfficialActionKind.PackValidate => "pack validate",
            Stm32OfficialActionKind.UserConstant => $"set userconst {RequireIdentifier(T(action.Target), "userconst target")} {RequireValue(T(action.Value), "userconst value")}",
            Stm32OfficialActionKind.ClearPinout => "clearpinout",
            _ => throw new InvalidOperationException($"Unsupported action kind '{action.Kind}'.")
        };
    }

    private static string RenderPackEnable(Stm32OfficialAction action)
    {
        var parts = (action.Extra ?? "").Split('|');
        if (parts.Length is < 2 or > 3)
            throw new InvalidOperationException("PackEnable requires Extra as 'class|group[|variant]'.");
        var packClass = parts[0].Trim();
        var group = parts[1].Trim();
        var variant = parts.Length == 3 ? parts[2].Trim() : "";
        if (!SafeTokenRegex.IsMatch(packClass) || !SafeTokenRegex.IsMatch(group))
            throw new InvalidOperationException("PackEnable class/group must be simple identifiers.");
        if (variant.Length > 0 && !SafeTokenRegex.IsMatch(variant))
            throw new InvalidOperationException("PackEnable variant must be a simple identifier.");
        var command = $"pack enable {RequireIdentifier(action.Target.Trim(), "pack vendor")} {RequireIdentifier(action.Name.Trim(), "pack name")} {RequireValue(action.Value.Trim(), "pack version")} {packClass} {group}";
        return variant.Length > 0 ? command + " " + variant : command;
    }

    public static bool CanAddressPinToken(string value) => !string.IsNullOrWhiteSpace(value) && SafeIdentifierRegex.IsMatch(value);

    private static string RequireIdentifier(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeIdentifierRegex.IsMatch(value))
            throw new InvalidOperationException($"Invalid {label} '{value}'.");
        return value;
    }

    private static string RequireValue(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeValueRegex.IsMatch(value))
            throw new InvalidOperationException($"Invalid {label} '{value}'.");
        return value;
    }

    private static string RequirePath(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafePathRegex.IsMatch(value))
            throw new InvalidOperationException($"Invalid {label} '{value}'.");
        return value;
    }

    private Stm32OfficialDevice ResolveDevice(Stm32OfficialProject project)
    {
        if (string.IsNullOrWhiteSpace(project.DeviceId))
            throw new InvalidOperationException("STM32 project has no device id.");
        var device = _db.LoadDevice(project.DeviceId);
        if (string.IsNullOrWhiteSpace(project.ReferenceName))
            project.ReferenceName = device.Entry.ReferenceName;
        return device;
    }

    private static string? ResolveInitialIoc(Stm32OfficialProject project, Stm32OfficialDevice device, out string? error) =>
        Stm32OfficialTrustZone.PrepareInput(project, device, out error);

    private static string BuildScript(Stm32OfficialProject project, Stm32OfficialDevice device, string initialIoc, string scratch, string? outputDirectory, string? acceptedIocPath, string? extraQuery,bool reloadClock=false,string? preQuery=null)
    {
        var builder = new StringBuilder();
        if (string.IsNullOrWhiteSpace(initialIoc))
            builder.Append("load ").Append(device.Entry.ReferenceName).Append('\n');
        else
        {
            var initialPath = Path.Combine(scratch, "initial.ioc");
            File.WriteAllText(initialPath, initialIoc, new UTF8Encoding(false));
            builder.Append("config load ").Append(Quote(initialPath)).Append('\n');
        }

        if (outputDirectory is null)
        {
            if(!string.IsNullOrWhiteSpace(preQuery)) builder.Append(preQuery).Append('\n');
            // The selected project context is established before loading; do not reassign it afterward.
            foreach (var action in project.Actions ?? [])
                if (action.Kind != Stm32OfficialActionKind.ContextProject && !Stm32OfficialPinAliases.DeferredParameter(action,device))
                    builder.Append(Stm32OfficialPinAliases.Command(action,device)).Append('\n');
        }

        // The public RCC parameter setter can save an input without refreshing the live clock
        // solver. Reload the official model once in the same JVM after RCC parameter updates.
        if (outputDirectory is null && (reloadClock || (project.Actions ?? []).Any(a =>
                a.Kind == Stm32OfficialActionKind.IpParameter && string.Equals(a.Target, "RCC", StringComparison.OrdinalIgnoreCase))))
        {
            // A normal save canonicalizes the currently loaded IOC; saveext alone can
            // retain obsolete base keys alongside new .Ext defaults (HSIDiv/RTC mux).
            // ONLY invoke the public current-document save if this script explicitly
            // loaded our scratch/initial.ioc, never the user's original file or an
            // unsaved "load MCU" project. Then verify another official saveext/reload.
            if(reloadClock&&!string.IsNullOrWhiteSpace(initialIoc))
                builder.Append("config save\n");
            string oscillatorSnapshot = Quote(Path.Combine(scratch, "oscillator-values.ioc"));
            builder.Append("config saveext ").Append(oscillatorSnapshot).Append('\n');
            builder.Append("config load ").Append(oscillatorSnapshot).Append('\n');
        }

        if (!string.IsNullOrWhiteSpace(extraQuery))
            builder.Append(extraQuery).Append('\n');

        if (outputDirectory is not null)
        {
            if (!AllowedToolchains.Contains(project.Toolchain ?? ""))
                throw new InvalidOperationException($"Unsupported toolchain '{project.Toolchain}'.");
            if (!AllowedCompilers.Contains(project.Compiler ?? ""))
                throw new InvalidOperationException($"Unsupported compiler '{project.Compiler}'.");
            if (!AllowedCopyModes.Contains(project.LibraryCopyMode ?? ""))
                throw new InvalidOperationException($"Unsupported library copy mode '{project.LibraryCopyMode}'.");

            var name = Stm32OfficialProjectStore.SanitizeName(project.Name);
            if (!SafeNameRegex.IsMatch(name))
                throw new InvalidOperationException($"Invalid project name '{project.Name}'.");

            builder.Append("project name ").Append(name).Append('\n');
            builder.Append("project toolchain ").Append(project.Toolchain).Append('\n');
            builder.Append("project path ").Append(Quote(RequirePath(outputDirectory, "output directory"))).Append('\n');
            builder.Append("project couplefilesbyip ").Append(project.SplitPeripheralFiles ? '1' : '0').Append('\n');
            builder.Append("project generateunderroot 1\n");
            if (!string.IsNullOrWhiteSpace(project.FirmwarePath))
                builder.Append("project setCustomFWPath ").Append(Quote(RequirePath(project.FirmwarePath, "firmware path"))).Append('\n');
            // CubeMX only accepts "project compiler" for toolchains that expose
            // more than one compiler/linker (currently CMake).  MDK-ARM and the
            // other IDE generators answer that command with "KO" but still
            // generate successfully, so do not send it for them.
            if (string.Equals(project.Toolchain, "CMake", StringComparison.OrdinalIgnoreCase))
                builder.Append("project compiler ").Append(project.Compiler).Append('\n');
            builder.Append("SetCopyLibrary ").Append(Quote(project.LibraryCopyMode ?? "")).Append('\n');
            builder.Append("project generate\n");
        }

        builder.Append("config saveext ").Append(Quote(Path.Combine(scratch, "snapshot.ioc"))).Append('\n');
        builder.Append("exit\n");
        return builder.ToString();
    }

    private static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";

    private sealed record ProcessResult(int ExitCode, string Log, IReadOnlyList<string> Errors, IReadOnlyList<string> Lines);

    private async Task<ProcessResult> RunCubeMxAsync(string script, string scratch, TimeSpan timeout, Action<string>? progress, CancellationToken cancellationToken)
    {
        var scriptPath = Path.Combine(scratch, "script.txt");
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        var java = FindJava();
        if (java is null)
            return new ProcessResult(-1, "", ["STM32CubeMX JRE (jre/bin/java) was not found in the installation."], []);

        var exe = Path.Combine(_db.InstallationPath, "STM32CubeMX.exe");
        if (!File.Exists(exe))
            return new ProcessResult(-1, "", ["STM32CubeMX.exe was not found in the installation."], []);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // CubeMX shares some application state even when multiple copies use different
            // scratch directories and isolated desktops. Serialize our own Windows app
            // instances, not just windows within one process (the in-process Gate above).
            using var lease = OperatingSystem.IsWindows()
                ? await AcquireBackendLeaseAsync(Path.Combine(Path.GetTempPath(), "ESP32CubeMX-CubeMX-backend-v1.lock"), timeout, progress, cancellationToken).ConfigureAwait(false)
                : null;
            var info = new ProcessStartInfo(java)
            {
                WorkingDirectory = _db.InstallationPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            // CubeMX 6.17 opens a modal "Memory Protection Unit for Cortex-M7"
            // dialog for STM32F7/H7 devices.  In unattended scripting that dialog
            // blocks the run forever.  MX_SKIP_POPUP is the official CubeMX
            // system-property switch that skips this prompt.
            info.ArgumentList.Add("-DMX_SKIP_POPUP=true");
            info.ArgumentList.Add("-jar");
            info.ArgumentList.Add(exe);
            info.ArgumentList.Add("-q");
            info.ArgumentList.Add(scriptPath);

            using var owned = QuietCubeMx.Start(info);
            var process = owned.Child;

            var log = new StringBuilder();
            var lines = new List<string>();
            var errors = new List<string>();
            var gate = new object();

            void Append(string line)
            {
                lock (gate)
                {
                    if (log.Length < MaxLogChars) log.AppendLine(line);
                    if (lines.Count < MaxQueryLines) lines.Add(line);
                    if (KoRegex.IsMatch(line)) errors.Add(line.Trim());
                    else if (PluginErrorRegex.IsMatch(line)) errors.Add(line.Trim());
                    else if (ExceptionRegex.IsMatch(line)) errors.Add(line.Trim());
                }
                try { progress?.Invoke(line); } catch { /* progress must not break the run */ }
            }

            var stdout = ReadAsync(owned.Output, Append);
            var stderr = ReadAsync(owned.Error, Append);

            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            int waitingForPrompt = 0;
            using var monitorStop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
            var promptMonitor = owned.WatchForPromptAsync(message =>
            {
                if (Interlocked.Exchange(ref waitingForPrompt, 1) != 0) return;
                lock (gate) errors.Add(message);
                try { progress?.Invoke(message); } catch { }
                linked.Cancel();
            }, monitorStop.Token);
            using var registration = linked.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); } catch { /* best effort */ }
            });

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (Volatile.Read(ref waitingForPrompt) == 0)
                    lock (gate) errors.Add(cancellationToken.IsCancellationRequested ? "STM32CubeMX run was cancelled." : "STM32CubeMX run timed out; no external confirmation was performed.");
            }

            finally { monitorStop.Cancel(); }
            await promptMonitor.ConfigureAwait(false);
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false); }
            catch (TimeoutException) { lock (gate) errors.Add("STM32CubeMX 后台输出未正常结束，结果不予采用。"); }
            lock (gate) return new ProcessResult(process.HasExited ? process.ExitCode : -1, log.ToString(), errors.ToArray(), lines.ToArray());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ProcessResult(-1, "", ["无法完成 STM32CubeMX 后台操作（不会切换到可见窗口）：" + ex.Message], []);
        }
        finally
        {
            Gate.Release();
        }
    }

    // Exclusive handles are released by Windows if an instance exits unexpectedly. Leave
    // the empty rendezvous file in place; deleting a shared lock file would introduce a race.
    private static async Task<FileStream> AcquireBackendLeaseAsync(string path, TimeSpan timeout, Action<string>? progress, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        bool reported = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (elapsed.Elapsed >= timeout)
                    throw new IOException("等待另一 ESP32CubeMX 实例释放官方后端超时；没有启动另一个 CubeMX 进程。", ex);
                if (!reported)
                {
                    try { progress?.Invoke("正在等待另一 ESP32CubeMX 实例释放官方后端。"); } catch { /* a progress display cannot block the job */ }
                    reported = true;
                }
                await Task.Delay(125,cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task ReadAsync(StreamReader reader, Action<string> append)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is string line) append(line);
    }

    private string? FindJava()
    {
        var candidates = new[]
        {
            Path.Combine(_db.InstallationPath, "jre", "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"),
            Path.Combine(_db.InstallationPath, "jre", "bin", "java")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void VerifyRequested(Stm32OfficialProject project, string snapshot, IReadOnlyDictionary<string, string> values, List<string> errors)
    {
        var expectedPins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resetPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pinLabels = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var expectedParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in project.Actions ?? [])
        {
            if (action.Kind == Stm32OfficialActionKind.ClearPinout)
            {
                expectedPins.Clear();
                resetPins.Clear(); pinLabels.Clear();
            }
            else if (action.Kind == Stm32OfficialActionKind.Pin)
            {
                var pin = action.Target.Trim();
                if (pin.Length == 0) continue;
                if (string.IsNullOrWhiteSpace(action.Name)) { expectedPins.Remove(pin); resetPins.Add(pin); pinLabels.Remove(pin); }
                else { expectedPins[pin] = action.Name.Trim(); resetPins.Remove(pin); }
            }
            else if (action.Kind==Stm32OfficialActionKind.GpioParameter && action.Name=="GPIO_Label")
                pinLabels[action.Target.Trim()] = action.Value.Trim();
            else if (action.Kind == Stm32OfficialActionKind.IpParameter)
            {
                var target = action.Target.Trim();
                var name = action.Name.Trim();
                if (target.Length == 0 || name.Length == 0) continue;
                expectedParams[target + "." + name] = action.Value.Trim();
            }
        }

        if (expectedPins.Count > 0 || resetPins.Count > 0)
        {
            var active = Stm32IocDocument.ActivePins(snapshot);
            foreach(var reset in resetPins)
                if(active.ContainsKey(reset))errors.Add($"Pin '{reset}' is still assigned in the official snapshot.");
            foreach (var pair in expectedPins)
            {
                if (!active.TryGetValue(pair.Key, out var signal) || !Stm32OfficialPinEditing.MatchesSnapshotSignal(pair.Value, signal, values))
                    errors.Add($"Requested pin '{pair.Key}' -> '{pair.Value}' was not applied by STM32CubeMX.");
            }
        }

        foreach(var (pin,requested) in pinLabels)
            if(!string.Equals(Stm32IocDocument.GetValue(values,pin+".GPIO_Label")??"",requested,StringComparison.Ordinal))
                errors.Add($"GPIO label for '{pin}' did not match the official snapshot.");

        foreach (var pair in expectedParams)
        {
            var actual = Stm32IocDocument.GetValue(values, pair.Key);
            if (actual is null)
            {
                errors.Add($"Requested parameter '{pair.Key}' was not present in the official snapshot.");
                continue;
            }
            if (!ValuesEquivalent(actual, pair.Value))
                errors.Add($"Requested parameter '{pair.Key}' = '{pair.Value}' was not applied (actual '{actual}').");
        }
    }

    private static bool ValuesEquivalent(string actual, string expected)
    {
        var a = (actual ?? "").Trim();
        var e = (expected ?? "").Trim();
        if (string.Equals(a, e, StringComparison.OrdinalIgnoreCase)) return true;
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var da)
            && double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out var de))
            return Math.Abs(da - de) < 1e-9;
        return false;
    }

    private static string CreateScratch()
    {
        var path = Path.Combine(Path.GetTempPath(), "stm32cubemx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch { /* scratch cleanup is best effort */ }
    }

    private static Stm32OfficialRun Failure(string message, string log) =>
        new(false, "", log, [message]);

    private static void VerifyGenerationArtifacts(string staging, List<string> errors)
    {
        var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).ToList();
        if (!files.Any(f => string.Equals(f, "main.c", StringComparison.OrdinalIgnoreCase) || string.Equals(f, "main.cpp", StringComparison.OrdinalIgnoreCase)))
            errors.Add("Generated output does not contain main.c or main.cpp.");
        if (!files.Any(f => FormatArtifacts.Any(a => f.EndsWith(a, StringComparison.OrdinalIgnoreCase))))
            errors.Add("Generated output does not contain a project format artifact (CMakeLists.txt/.uvprojx/.ewp/Makefile/.project).");
    }

    private static List<string> CollectGeneratedFiles(string staging)
    {
        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(staging, file);
            if (relative.StartsWith(".stm32mx", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(relative);
        }
        return result;
    }

    private sealed class Manifest
    {
        public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static Manifest LoadManifest(string target)
    {
        var path = Path.Combine(target, ".stm32mx", "manifest.json");
        if (!File.Exists(path)) return new Manifest();
        try
        {
            return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? new Manifest();
        }
        catch (JsonException)
        {
            return new Manifest();
        }
    }

    private sealed record PlanEntry(string Relative, string Source, bool IsNew, bool IsUserCode, string? MergedContent);

    private static List<PlanEntry> BuildPlan(string target, string staging, List<string> generated, Manifest manifest, List<string> errors)
    {
        var plan = new List<PlanEntry>();
        foreach (var relative in generated)
        {
            var destination = Path.Combine(target, relative);
            if (!IsSafeRelative(relative) || !IsWithin(target, destination))
            {
                errors.Add($"Generated path '{relative}' escapes the output directory.");
                continue;
            }
            if (HasReparsePoint(target, destination))
            {
                errors.Add($"Generated path '{relative}' traverses a reparse point.");
                continue;
            }

            var source = Path.Combine(staging, relative);
            var isNew = !File.Exists(destination);
            var isUserCode = relative.EndsWith(".c", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".h", StringComparison.OrdinalIgnoreCase);

            if (!isNew && !manifest.Files.ContainsKey(relative))
            {
                errors.Add($"Refusing to overwrite unmanaged file '{relative}'.");
                continue;
            }

            string? merged = null;
            if (!isNew && isUserCode)
            {
                var existing = File.ReadAllText(destination);
                var generatedText = File.ReadAllText(source);
                var existingMerger = new UserCodeMerger(existing);
                var generatedMerger = new UserCodeMerger(generatedText);
                var existingSkeletonHash = HashText(existingMerger.Skeleton);
                if (!string.Equals(existingSkeletonHash, manifest.Files[relative], StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Protected file '{relative}' was modified outside USER CODE blocks; refusing to overwrite.");
                    continue;
                }
                try
                {
                    merged = generatedMerger.Merge(existingMerger);
                }
                catch (IOException ex)
                {
                    errors.Add($"Cannot merge USER CODE for '{relative}': {ex.Message}");
                    continue;
                }
            }
            else if (!isNew)
            {
                var existingHash = HashFile(destination);
                if (!string.Equals(existingHash, manifest.Files[relative], StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Managed file '{relative}' was modified; refusing to overwrite.");
                    continue;
                }
            }

            plan.Add(new PlanEntry(relative, relative, isNew, isUserCode, merged));
        }
        return plan;
    }

    private static void ApplyPlan(string target, string staging, List<PlanEntry> plan, Manifest manifest, Stm32OfficialProject project, string ioc, Stm32OfficialDevice device, string scratch, List<string> errors)
    {
        if (HasReparsePoint(target, target))
        {
            errors.Add("Output directory is a reparse point.");
            return;
        }
        Directory.CreateDirectory(target);

        var backupDir = Path.Combine(scratch, "backup");
        Directory.CreateDirectory(backupDir);
        var backups = new List<(string Destination, string Backup)>();
        var written = new List<string>();

        try
        {
            foreach (var entry in plan)
            {
                var destination = Path.Combine(target, entry.Relative);
                if (File.Exists(destination))
                {
                    var backup = Path.Combine(backupDir, entry.Relative.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_'));
                    File.Copy(destination, backup, true);
                    backups.Add((destination, backup));
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (entry.MergedContent is not null)
                {
                    File.WriteAllText(destination, entry.MergedContent, new UTF8Encoding(false));
                }
                else
                {
                    var source = Path.Combine(staging, entry.Source);
                    File.Copy(source, destination, true);
                }
                written.Add(destination);
            }

            var mainPath = Path.Combine(target, "Core", "Src", "main.c");
            if (File.Exists(mainPath))
            {
                var text = File.ReadAllText(mainPath);
                var header = "/*\n * Generated by STM32CubeMX.\n * 由 STM32CubeMX 生成。\n */\n";
                if (!text.StartsWith(header, StringComparison.Ordinal))
                    File.WriteAllText(mainPath, header + text, new UTF8Encoding(false));
            }

            var newManifest = new Manifest();
            foreach (var entry in plan)
            {
                var destination = Path.Combine(target, entry.Relative);
                try
                {
                    if (entry.IsUserCode)
                    {
                        var merger = new UserCodeMerger(File.ReadAllText(destination));
                        newManifest.Files[entry.Relative] = HashText(merger.Skeleton);
                    }
                    else
                    {
                        newManifest.Files[entry.Relative] = HashFile(destination);
                    }
                }
                catch (IOException ex)
                {
                    throw new IOException($"Generated file '{entry.Relative}' has an unsupported USER CODE marker: {ex.Message}", ex);
                }
            }

            foreach (var pair in manifest.Files)
            {
                if (newManifest.Files.ContainsKey(pair.Key)) continue;
                var destination = Path.Combine(target, pair.Key);
                if (File.Exists(destination)) newManifest.Files[pair.Key] = pair.Value;
            }

            var manifestPath = Path.Combine(target, ".stm32mx", "manifest.json");
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(newManifest, new JsonSerializerOptions { WriteIndented = true }));

            var persisted = Stm32OfficialProjectStore.Clone(project);
            persisted.ReferenceName = device.Entry.ReferenceName;
            Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(persisted, ioc, Stm32OfficialProjectStore.Fingerprint(persisted));
            var projectName = Stm32OfficialProjectStore.SanitizeName(project.Name);
            Stm32OfficialProjectStore.Save(persisted, Path.Combine(target, projectName + Stm32OfficialProjectStore.Extension));
            File.WriteAllText(Path.Combine(target, projectName + ".ioc"), ioc, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"Failed to apply generated files: {ex.Message}");
            foreach (var (destination, backup) in backups)
            {
                try { File.Copy(backup, destination, true); } catch { /* best effort rollback */ }
            }
            foreach (var path in written)
            {
                if (!backups.Any(b => string.Equals(b.Destination, path, StringComparison.OrdinalIgnoreCase)))
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort rollback */ }
                }
            }
        }
    }

    private static bool IsSafeRelative(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return false;
        if (Path.IsPathRooted(relative)) return false;
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.All(p => p.Length > 0 && p != "." && p != "..");
    }

    private static bool IsWithin(string root, string path)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var normalizedPath = Path.GetFullPath(path);
        return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasReparsePoint(string root, string path)
    {
        var current = Path.GetFullPath(path);
        var normalizedRoot = Path.GetFullPath(root);
        while (current.Length > normalizedRoot.Length)
        {
            if (Directory.Exists(current) || File.Exists(current))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
            }
            current = Path.GetDirectoryName(current) ?? normalizedRoot;
        }
        if (Directory.Exists(normalizedRoot))
        {
            var attributes = File.GetAttributes(normalizedRoot);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")));
}
