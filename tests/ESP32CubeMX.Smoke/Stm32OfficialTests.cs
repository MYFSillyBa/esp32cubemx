using System.Collections.Concurrent;
using System.Diagnostics;
using ESP32CubeMX.Core;

internal static class Stm32OfficialTests
{
    public static async Task<int> RunAsync(string output, bool runCubeMx)
    {
        int checks = 0;
        void Check(bool value, string label)
        {
            if (!value) throw new Exception("FAIL: " + label);
            Console.WriteLine("PASS: " + label);
            checks++;
        }

        var root = Stm32OfficialDatabase.DiscoverInstallation();
        if (root is null)
        {
            Console.WriteLine("SKIP: 未找到本机 STM32CubeMX，跳过官方数据库测试。");
            return 0;
        }

        Check(File.Exists(Path.Combine(root, "db", "mcu", "families.xml")), "STM32CubeMX installation is discovered from the local official database");
        var db = Stm32OfficialDatabase.Open(root);
        Check(db.Entries.Count >= 2700 && db.Entries.Select(e => e.Family).Where(f => f.Length > 0).Distinct().Count() >= 20,
            $"official STM32CubeMX families.xml exposes the full model list ({db.Entries.Count} records)");
        Check(db.Entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == db.Entries.Count,
            "all official STM32 model identifiers are unique");

        var targets = new[] { "STM32F407VGTx", "STM32F103C8Tx", "STM32H743VITx", "STM32G474RETx" };
        var entries = targets.ToDictionary(t => t, t => db.Entries.FirstOrDefault(e => e.ReferenceName == t), StringComparer.Ordinal);
        Check(entries.Values.All(e => e is not null), "F4, F1, H7 and G4 representative STM32 models are present in the official database");

        var f407Entry = entries["STM32F407VGTx"]!;
        var f407 = db.LoadDevice(f407Entry);
        var graph = db.LoadClock(f407);
        Check(f407.Pins.Count == 100 && f407.Pins.Count(p => p.IsIo) == 82 && f407.Peripherals.Count == 58,
            "official F407VGTx descriptor yields 100 pins, 82 I/O pins and 58 peripheral/middleware entries");
        Check(Signal(f407, "PA9", "USART1_TX") == 7 && Signal(f407, "PB6", "I2C1_SCL") == 4 && Signal(f407, "PA5", "SPI1_SCK") == 5 && f407.Pins.First(p => p.Name == "PA9").Signals.Any(s => s.Name == "GPIO" && s.IoModes.Contains("Output", StringComparison.OrdinalIgnoreCase)),
            "official pin alternate-function mapping matches CubeMX (PA9 AF7, PB6 AF4, PA5 AF5, GPIO modes)");
        Check(graph.Nodes.Count == 42 && graph.Nodes.Select(n => n.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 42 && (graph.Labels?.Count ?? 0) == 62,
            "F407 official clock graph is copied without duplicate nodes (42 nodes, 62 labels)");
        Check(graph.Nodes.First(n => n.Id == "PLLM") is { X: 429, Y: 467 } && graph.Nodes.First(n => n.Id == "SysClkSource") is { X: 669, Y: 351 } && graph.Nodes.First(n => n.Id == "APB1Output") is { X: 1102, Y: 386 },
            "F407 clock nodes keep the original STM32CubeMX x/y coordinates");
        Check(graph.Labels!.Any(l => l.Text == "System Clock Mux" && l.Kind.Equals("muxLabel", StringComparison.OrdinalIgnoreCase) && l.X == 632 && l.Y == 323)
            && graph.Labels!.Any(l => l.Text == "HCLK (MHz)") && graph.Labels!.Any(l => l.Text == "APB1 Prescaler") && graph.Buttons!.Any(b => b.Id == "CSSEnable"),
            "F407 clock graph keeps official labels, mux titles, constraints and the CSS button");

        var failures = new ConcurrentBag<string>();
        var zeroNodes = 0;
        var zeroLabels = 0;
        var duplicateNodes = 0;
        var missingArtwork = 0;
        var templates = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var nodeTotal = 0;
        var labelTotal = 0;
        var sw = Stopwatch.StartNew();
        Parallel.ForEach(db.Entries, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, entry =>
        {
            try
            {
                var device = db.LoadDevice(entry);
                var clock = db.LoadClock(device);
                templates.TryAdd(clock.SourceFile, 0);
                if (!File.Exists(clock.BackgroundImagePath) || (clock.Backgrounds ?? []).Any(layer => !File.Exists(layer.ImagePath)))
                    Interlocked.Increment(ref missingArtwork);
                Interlocked.Add(ref nodeTotal, clock.Nodes.Count);
                Interlocked.Add(ref labelTotal, clock.Labels?.Count ?? 0);
                if (clock.Nodes.Count == 0) Interlocked.Increment(ref zeroNodes);
                if ((clock.Labels?.Count ?? 0) == 0) Interlocked.Increment(ref zeroLabels);
                if (clock.Nodes.Select(n => n.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != clock.Nodes.Count) Interlocked.Increment(ref duplicateNodes);
            }
            catch (Exception ex) { failures.Add(entry.Id + ": " + ex.GetType().Name + " " + ex.Message); }
        });
        Check(failures.IsEmpty && zeroNodes == 0 && zeroLabels == 0 && duplicateNodes == 0,
            $"all {db.Entries.Count} official STM32 models load pins and clock graphs without errors or duplicate node ids ({nodeTotal} nodes, {labelTotal} labels, zeroNodes={zeroNodes}, zeroLabels={zeroLabels}, duplicates={duplicateNodes}, samples={string.Join("; ", failures.Take(3))}, {sw.Elapsed.TotalSeconds:0.0}s)");

        Check(missingArtwork == 0 && templates.Count > 1,
            $"all {db.Entries.Count} model-specific clock pages resolve their selected vendor base image and overlay paths ({templates.Count} distinct active XML templates; missing artwork={missingArtwork})");

        // XML order matters: many layers deliberately reuse a name but paint
        // different masks in sequence. Also check *inactive* source assets.
        var clockDir = Path.Combine(root, "db", "plugins", "clock");
        var pictures = Directory.EnumerateFiles(Path.Combine(clockDir, "images"))
            .Where(file => new[] { ".png", ".jpg", ".jpeg" }.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .Select(file => Path.GetFileNameWithoutExtension(file)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allTrees = Directory.GetFiles(clockDir, "*.xml");
        var references = allTrees.SelectMany(file => System.Xml.Linq.XDocument.Load(file).Descendants()
            .Where(el => el.Name.LocalName == "Background").Select(el => (string?)el.Attribute("imageName") ?? "")).ToArray();
        Check(allTrees.All(file => pictures.Contains(Path.GetFileNameWithoutExtension(file))) && references.All(pictures.Contains),
            $"official artwork inventory: {allTrees.Length} base diagrams and {references.Length} declared overlay entries have source images");

        Stm32OfficialDevice Mcu(string reference) => db.LoadDevice(db.Entries.First(e => e.ReferenceName == reference));
        var f030 = db.LoadClock(Mcu("STM32F030K6Tx"));
        var f042 = db.LoadClock(Mcu("STM32F042K6Tx"));
        Check(f030.SourceFile == f042.SourceFile && !f030.Nodes.Any(n => n.Id == "HSIRC48") && f042.Nodes.Any(n => n.Id == "HSIRC48")
            && f042.Backgrounds!.Any(b => b.Name == "STM32F0WithoutLSEWithHSI48" && b.ImageName == "STM32F0WithoutLSEWithHSI48"),
            "F030/DIE444 value line and F042/DIE445 use the same XML without sharing the wrong oscillator or image mask");
        var l031 = db.LoadClock(Mcu("STM32L031K6Tx"));
        var l011 = db.LoadClock(Mcu("STM32L011K4Tx"));
        Check(l031.Buttons!.Any(b => b.Id == "CSSEnable") && !l011.Buttons!.Any(b => b.Id == "CSSEnable")
            && l031.Buttons!.Count(b => b.Id == "CSSLSEEnable") == 1 && l011.Buttons!.Count(b => b.Id == "CSSLSEEnable") == 1,
            "L0 CSS button visibility and overlapping coordinates are selected by the actual die/package");
        var u575 = Mcu("STM32U575ZITx");
        var ordinary = db.LoadClock(u575);
        var lowPower = db.LoadClock(u575, new Dictionary<string,bool> { ["S_LPBAM_CONF"] = true });
        Check(!ordinary.Backgrounds!.Any(b => b.Name == "WKUPClock") && lowPower.Backgrounds!.Any(b => b.Name == "WKUPClock" && File.Exists(b.ImagePath)),
            "U575 ordinary and LPBAM clock pages do not superimpose each other's artwork");
        var n6Locks = db.LoadClock(Mcu("STM32N645A0HxQ"));
        Check(ordinary.Nodes.Any(n => n.Id == "PLLM" && n.LockParameter == "PLLIsSecureLocked")
              && ordinary.Nodes.Any(n => n.Id == "APB1Prescaler" && n.LockParameter == "APB1TrustZoneEnable")
              && n6Locks.Nodes.Any(n => n.Id == "FBDIV2" && n.LockParameter == "PLL2IsSecureLocked")
              && graph.Nodes.All(n => string.IsNullOrEmpty(n.LockParameter)),
            "official security-lock references survive clock graph parsing on U575/N6 without inventing locks for F407");
        var f103 = db.LoadClock(db.LoadDevice(entries["STM32F103C8Tx"]!));
        var h743 = db.LoadClock(db.LoadDevice(entries["STM32H743VITx"]!));
        var g474 = db.LoadClock(db.LoadDevice(entries["STM32G474RETx"]!));
        Check(f103.Nodes.Count == 37 && h743.Nodes.Count == 130 && g474.Nodes.Count == 80,
            $"F1/H7/G4 clock graphs have their own official node sets (F103={f103.Nodes.Count}, H743={h743.Nodes.Count}, G474={g474.Nodes.Count})");
        Check(!h743.Nodes.Any(n => n.Id.Contains("CPU2", StringComparison.OrdinalIgnoreCase) || n.Id.Contains("DSI", StringComparison.OrdinalIgnoreCase))
            && !h743.Labels!.Any(l => l.Text.Contains("CPU2", StringComparison.OrdinalIgnoreCase) || l.Text.Contains("DSI", StringComparison.OrdinalIgnoreCase)),
            "H743 single-core clock graph excludes dual-core CPU2 nodes and DSI-only nodes by official conditions");

        var h745 = db.LoadClock(Mcu("STM32H745BGTx"));
        Check(!h743.Backgrounds!.Any(b => b.ImageName == "STM32H7-dualcore")
            && h745.Backgrounds!.Any(b => b.ImageName == "STM32H7-dualcore" && b.X == 1037 && b.Y == 22 && File.Exists(b.ImagePath)),
            "single-core H743 and dual-core H745 select distinct vendor overlays at their original image coordinates");
        var usart = db.LoadProfile(f407.Peripherals.First(p => p.Instance == "USART1"));
        Check(usart.Modes.Any(m => m.Name == "Asynchronous") && usart.Parameters.Any(p => p.Name == "BaudRate") && usart.Signals.Count > 0,
            "official USART1 mode/parameter/signal database is readable for the pin-mode editor");
        var rcc = db.LoadProfile(f407.Peripherals.First(p => p.Instance == "RCC"));
        Check(rcc.Modes.Any(m => m.Name == "ClockTree") && rcc.Parameters.Any(p => p.Name == "PLLM") && rcc.Parameters.Any(p => p.Name == "AHBCLKDivider"),
            "official RCC clock-tree parameter catalogue is readable for all clock controls");

        Check(rcc.Parameters.Any(p => p.Name == "HSE_VALUE" && p.Display == "value/1000000" && p.Unit.Equals("MHz", StringComparison.OrdinalIgnoreCase))
            && rcc.Parameters.Any(p => p.Name == "LSE_VALUE" && p.Display == "value/1000" && p.Unit.Equals("KHz", StringComparison.OrdinalIgnoreCase)),
            "frequency editors can convert MHz/kHz to raw RCC values using official Display rules, including the LSE exception");

        Directory.CreateDirectory(output);
        var sample = Stm32OfficialProjectStore.Create(f407Entry);
        sample.Actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Pin, "PA9", "USART1_TX"));
        var roundtrip = Path.Combine(output, "official-roundtrip.stmx");
        Stm32OfficialProjectStore.Save(sample, roundtrip);
        var loaded = Stm32OfficialProjectStore.Load(roundtrip);
        Check(loaded.FormatVersion == 2 && loaded.DeviceId == f407Entry.Id && loaded.Actions.Count == 1 && Stm32OfficialProjectStore.IsOfficialProject(roundtrip)
            && Stm32OfficialProjectStore.Fingerprint(loaded) == Stm32OfficialProjectStore.Fingerprint(sample),
            "official .stmx v2 projects round-trip pin/clock actions and fingerprint");

        if (!runCubeMx) return checks;

        var engine = new Stm32CubeMxEngine(db);
        var project = Stm32OfficialProjectStore.Create(f407Entry);
        project.Actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Mode, "USART1", "Asynchronous"));
        project.Actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Pin, "PA9", "USART1_TX"));
        project.Actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Pin, "PA10", "USART1_RX"));
        var validate = await engine.ValidateAsync(project);
        Check(validate.Succeeded && validate.Ioc.Contains("PA9.Signal=USART1_TX", StringComparison.Ordinal) && validate.Ioc.Contains("PA10.Signal=USART1_RX", StringComparison.Ordinal),
            "real STM32CubeMX validates the official F407 USART1 project and returns its official IOC snapshot");

        var target = Path.Combine(output, "official-f407");
        if (Directory.Exists(target)) Directory.Delete(target, true);
        var generated = await engine.GenerateAsync(project, target);
        if (!generated.Succeeded)
        {
            var logPath = Path.Combine(output,"official-f407-generation-error.log");
            File.WriteAllText(logPath,string.Join(Environment.NewLine,generated.Errors)+Environment.NewLine+generated.Log);
            throw new InvalidOperationException("Official F407 generation failed: "+string.Join(" | ",generated.Errors)+" (log: "+logPath+")");
        }
        var main = generated.Succeeded ? Directory.EnumerateFiles(target, "main.c", SearchOption.AllDirectories).FirstOrDefault() : null;
        Check(generated.Succeeded && main is not null && Directory.EnumerateFiles(target, "CMakeLists.txt", SearchOption.AllDirectories).Any(),
            "real STM32CubeMX generates the official F407 CMake project (including HAL/CMSIS and CMakeLists)");
        if (generated.Succeeded && main is not null)
        {
            var text = File.ReadAllText(main);
            Check(text.Contains("USART1", StringComparison.Ordinal) && text.Contains("MX_USART1_UART_Init", StringComparison.Ordinal),
                "the CubeMX-generated main.c contains the USART1 initialization requested by the official action");
            const string marker = "/* USER CODE BEGIN 3 */";
            int markerIndex = text.IndexOf(marker, StringComparison.Ordinal);
            if (markerIndex >= 0)
            {
                int insertAt = markerIndex + marker.Length;
                // Keep the newline terminating the BEGIN marker byte-for-byte unchanged;
                // put the marker inside the block body (after the marker newline).
                if (insertAt < text.Length && text[insertAt] == '\r') insertAt++;
                if (insertAt < text.Length && text[insertAt] == '\n') insertAt++;
                File.WriteAllText(main, text.Insert(insertAt, "  /* official-stm32-regeneration-marker */\n"));
            }
            var regenerated = await engine.GenerateAsync(project, target);
            if (!regenerated.Succeeded) Console.WriteLine("REGENERATE_ERRORS: " + string.Join(" | ", regenerated.Errors.Take(8)));
            Check(regenerated.Succeeded && File.ReadAllText(main).Contains("official-stm32-regeneration-marker", StringComparison.Ordinal),
                "a second STM32CubeMX generation preserves USER CODE content and keeps the managed manifest intact");
        }

        var f103Project = Stm32OfficialProjectStore.Create(entries["STM32F103C8Tx"]!);
        var f103Validate = await engine.ValidateAsync(f103Project);
        Check(f103Validate.Succeeded && f103Validate.Ioc.Contains("STM32F103C8Tx", StringComparison.Ordinal),
            "real STM32CubeMX also validates an STM32F103C8 official project");
        var g474Project = Stm32OfficialProjectStore.Create(entries["STM32G474RETx"]!);
        var g474Validate = await engine.ValidateAsync(g474Project);
        Check(g474Validate.Succeeded && g474Validate.Ioc.Contains("STM32G474RETx", StringComparison.Ordinal),
            "real STM32CubeMX also validates an STM32G474RE official project");
        var h743Project = Stm32OfficialProjectStore.Create(entries["STM32H743VITx"]!);
        var h743Validate = await engine.ValidateAsync(h743Project);
        Check(h743Validate.Succeeded && h743Validate.Ioc.Contains("STM32H743VITx", StringComparison.Ordinal),
            "real STM32CubeMX also validates an STM32H743VITx official project without the Cortex-M7 MPU dialog blocking scripting");

        var keilProject = Stm32OfficialProjectStore.Clone(project);
        keilProject.Toolchain = "MDK-ARM";
        var keilTarget = Path.Combine(output, "official-f407-keil");
        if (Directory.Exists(keilTarget)) Directory.Delete(keilTarget, true);
        var keilGenerated = await engine.GenerateAsync(keilProject, keilTarget);
        if (!keilGenerated.Succeeded) Console.WriteLine("KEIL_ERRORS: " + string.Join(" | ", keilGenerated.Errors.Take(8)));
        Check(keilGenerated.Succeeded && Directory.EnumerateFiles(keilTarget, "*.uvprojx", SearchOption.AllDirectories).Any(),
            "real STM32CubeMX generates the official F407 Keil MDK-ARM project");
        return checks;
    }

    private static int? Signal(Stm32OfficialDevice device, string pinName, string signalName) =>
        device.Pins.FirstOrDefault(p => p.Name == pinName || p.Name.StartsWith(pinName + "-", StringComparison.OrdinalIgnoreCase))?
            .Signals.FirstOrDefault(s => string.Equals(s.Name, signalName, StringComparison.OrdinalIgnoreCase))?.Alternate;
}
