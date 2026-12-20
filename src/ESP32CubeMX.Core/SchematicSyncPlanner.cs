using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Builds the first project and plans/applys a three-way merge for later schematic updates.</summary>
public static class SchematicSyncPlanner
{
    public static ProjectConfig CreateProject(SchematicRecognitionResult recognition, IEnumerable<SchematicProposal> accepted, string sdkPath = "")
    {
        SchematicControllerCandidate candidate = recognition.SelectedController ?? throw new InvalidOperationException("请先选择 ESP32 主控。");
        DevicePackage package = PackageCatalog.All.FirstOrDefault(p => p.Target == candidate.Target && p.Id == candidate.PackageId)
            ?? throw new InvalidOperationException("找不到所选主控的封装资料。");
        ChipDefinition chip = ChipCatalog.Get(candidate.Target);
        ProjectConfig project = new()
        {
            Name = MakeProjectName(recognition.Snapshot.ProjectName),
            Target = candidate.Target,
            PackageId = candidate.PackageId,
            Framework = ProjectFrameworks.EspIdf,
            CpuFrequencyMHz = chip.CpuFrequenciesMHz.Max(),
            SdkPath = sdkPath,
            FlashSizeMb = package.IntegratedFlashMb > 0 ? package.IntegratedFlashMb : 4,
            EnablePsram = package.IntegratedPsramMb > 0,
            OctalMemory = package.OctalMemoryRequired
        };
        HashSet<string> valid = recognition.Proposals.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        List<SchematicProposal> chosen = accepted.Where(p => valid.Contains(p.Id)).Select(Clone).ToList();
        ApplySelected(project, chosen);
        project.SchematicSync = CreateSyncState(recognition, chosen);
        return project;
    }

    public static string MakeProjectName(string? draft)
    {
        string raw = Regex.Replace(draft?.Trim() ?? "", @"[^A-Za-z0-9_-]+", "_").Trim('_', '-');
        if (raw.Length == 0) raw = "ESP32_Project";
        if (!char.IsAsciiLetter(raw[0])) raw = "P" + raw;
        if (raw.Length > 48) raw = raw[..48].TrimEnd('_', '-');
        return raw.Length == 0 ? "ESP32_Project" : raw;
    }

    public static SchematicSyncState CreateSyncState(SchematicRecognitionResult recognition, IEnumerable<SchematicProposal> baseline) => new()
    {
        Connector = "ESP32CubeMX Connector",
        ProjectId = recognition.Snapshot.ProjectId,
        ProjectName = recognition.Snapshot.ProjectName,
        SchematicUuid = recognition.Snapshot.SchematicUuid,
        ControllerRef = recognition.SelectedController?.Reference ?? "",
        Target = recognition.SelectedController?.Target ?? "",
        PackageId = recognition.SelectedController?.PackageId ?? "",
        SnapshotHash = recognition.Snapshot.Hash,
        LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
        Baseline = baseline.Where(p => p.IsPin || p.IsPeripheral).Select(Clone).ToList()
    };

    private static void ApplySelected(ProjectConfig project, IEnumerable<SchematicProposal> proposals)
    {
        foreach (SchematicProposal proposal in proposals)
        {
            if (proposal.IsPin)
            {
                project.Pins.RemoveAll(p => p.Pin == proposal.Pin);
                project.Pins.Add(new PinAssignment
                {
                    Pin = proposal.Pin, Function = proposal.Function, Label = proposal.Label,
                    PullUp = proposal.PullUp, PullDown = proposal.PullDown, InitialHigh = proposal.InitialHigh
                });
            }
            else if (proposal.IsPeripheral)
            {
                project.Peripherals.RemoveAll(p => p.Instance == proposal.Instance);
                project.Peripherals.Add(new PeripheralConfig
                {
                    Kind = proposal.Kind, Instance = proposal.Instance,
                    Parameters = new Dictionary<string, string>(proposal.Parameters)
                });
            }
        }
    }

    public static SchematicUpdatePlan PlanUpdate(ProjectConfig current, SchematicRecognitionResult latest)
    {
        SchematicSyncState? state = current.SchematicSync;
        SchematicControllerCandidate? selected = latest.SelectedController;
        if (state is null || selected is null || latest.Proposals.Count == 0 && state.Baseline.Count == 0)
            return new() { Recognition = latest, Changes = [] };
        if (!string.Equals(state.ControllerRef, selected.Reference, StringComparison.OrdinalIgnoreCase)
            || state.Target != selected.Target || state.PackageId != selected.PackageId
            || !string.Equals(state.ProjectId, latest.Snapshot.ProjectId, StringComparison.Ordinal))
            return new() { Recognition = latest, Changes = [] };

        List<SchematicProposal> oldBaseline = state.Baseline.Where(p => p.IsPin || p.IsPeripheral).ToList();
        Dictionary<string, SchematicProposal> oldById = oldBaseline.GroupBy(p => p.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Dictionary<string, SchematicProposal> incomingById = latest.Proposals.Where(p => p.IsPin || p.IsPeripheral)
            .GroupBy(p => p.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Dictionary<string, SchematicProposal> currentById = CurrentProposals(current);
        List<SchematicChange> changes = [];

        foreach (string id in oldById.Keys.Union(incomingById.Keys, StringComparer.Ordinal))
        {
            oldById.TryGetValue(id, out SchematicProposal? before);
            incomingById.TryGetValue(id, out SchematicProposal? after);
            currentById.TryGetValue(id, out SchematicProposal? now);
            if (after is not null)
            {
                if (before is not null && SemanticEqual(before, after)) continue;
                if (now is not null && SemanticEqual(now, after)) continue;
                if (before is not null && now is not null && SemanticEqual(before, now))
                {
                    bool locked = IsLocked(current, before);
                    if (locked) { changes.Add(Conflict(before, after, now, "该引脚在软件中已锁定，不会自动采用原理图的新值。")); continue; }
                    changes.Add(Change("Update", after, before, now, after.Confidence == SchematicConfidence.Confirmed,
                        after.Title, after.Detail, after.Evidence, ""));
                }
                else if (before is null && now is null)
                {
                    changes.Add(Change("Add", after, null, null, after.Confidence == SchematicConfidence.Confirmed,
                        after.Title, after.Detail, after.Evidence, ""));
                }
                else
                {
                    string reason = now is null ? "上次导入的项目已从软件中移除，而原理图给出了新的建议。"
                        : before is null ? "软件中已有同一引脚/外设的手工配置，与原理图建议不同。"
                        : IsLocked(current, before) ? "该引脚在软件中已锁定，不会自动采用原理图的新值。"
                        : "软件里的值已被手动修改，与原理图最新建议不同。";
                    changes.Add(Conflict(before ?? now, after, now, reason));
                }
            }
            else if (before is not null)
            {
                if (now is null) continue;
                bool locked = IsLocked(current, before);
                if (locked) { changes.Add(Conflict(before, null, now, "该引脚在软件中已锁定，但原理图中已没有对应连接。")); continue; }
                if (!SemanticEqual(before, now))
                {
                    changes.Add(Conflict(before, null, now, "原理图中已没有对应连接，但软件里的值已被手动修改。"));
                    continue;
                }
                changes.Add(Change("Remove", null, before, now,
                    before.Confidence == SchematicConfidence.Confirmed,
                    "移除 " + before.Title, before.Detail, before.Evidence, ""));
            }
        }
        changes = changes.OrderBy(c => (c.Incoming ?? c.Baseline)?.IsPin == true ? 0 : 1)
            .ThenBy(c => (c.Incoming ?? c.Baseline)?.Pin ?? 0)
            .ThenBy(c => (c.Incoming ?? c.Baseline)?.Instance ?? "", StringComparer.Ordinal).ToList();
        return new() { Recognition = latest, Changes = changes };
    }

    private static SchematicChange Change(string action, SchematicProposal? after, SchematicProposal? before, SchematicProposal? now, bool defaultSelected,
        string title, string detail, string evidence, string reason) => new()
    {
        Id = (after ?? before)!.Id, Action = action, Category = (after ?? before)!.Category,
        Title = title, Detail = detail, Evidence = evidence, Reason = reason, Confidence = after?.Confidence ?? before!.Confidence,
        DefaultSelected = defaultSelected, IsRemoval = action == "Remove", Baseline = before, Incoming = after, Current = now
    };

    private static SchematicChange Conflict(SchematicProposal? before, SchematicProposal? after, SchematicProposal? now, string reason)
    {
        SchematicProposal baseline = before ?? after!;
        string detail = $"当前软件值：{Describe(now)}\n原理图建议：{Describe(after)}";
        return new()
        {
            Id = baseline.Id, Action = "Conflict", Category = baseline.Category,
            Title = "冲突：" + (after?.Title ?? baseline.Title), Detail = detail,
            Evidence = after?.Evidence ?? baseline.Evidence, Reason = reason,
            Confidence = after?.Confidence ?? baseline.Confidence, IsConflict = true, DefaultSelected = false,
            Baseline = before, Incoming = after, Current = now
        };
    }

    public static string Describe(SchematicProposal? proposal) => proposal switch
    {
        null => "（未配置）",
        { IsPin: true } p => $"{p.Function}（GPIO{p.Pin}）",
        { IsPeripheral: true } p => $"{p.Instance} {p.Kind}",
        _ => proposal.Title
    };

    private static bool IsLocked(ProjectConfig project, SchematicProposal proposal) => proposal.IsPin && project.Pins.Any(p => p.Pin == proposal.Pin && p.Locked);

    private static Dictionary<string, SchematicProposal> CurrentProposals(ProjectConfig project)
    {
        Dictionary<string, SchematicProposal> result = new(StringComparer.Ordinal);
        foreach (PinAssignment pin in project.Pins)
        {
            result[$"pin:{pin.Pin}"] = new SchematicProposal
            {
                Id = $"pin:{pin.Pin}", Category = "pin", Pin = pin.Pin, Function = pin.Function, Label = pin.Label,
                PullUp = pin.PullUp, PullDown = pin.PullDown, InitialHigh = pin.InitialHigh
            };
        }
        foreach (PeripheralConfig peripheral in project.Peripherals)
            result[$"peripheral:{peripheral.Instance}"] = new SchematicProposal
            {
                Id = $"peripheral:{peripheral.Instance}", Category = "peripheral", Kind = peripheral.Kind,
                Instance = peripheral.Instance, Parameters = new Dictionary<string, string>(peripheral.Parameters)
            };
        return result;
    }

    private static SchematicProposal? CurrentProposal(ProjectConfig project, SchematicProposal reference)
    {
        if (reference.IsPin)
        {
            PinAssignment? pin = project.Pins.FirstOrDefault(p => p.Pin == reference.Pin);
            return pin is null ? null : new SchematicProposal
            {
                Id = reference.Id, Category = "pin", Pin = pin.Pin, Function = pin.Function, Label = pin.Label,
                PullUp = pin.PullUp, PullDown = pin.PullDown, InitialHigh = pin.InitialHigh
            };
        }
        PeripheralConfig? peripheral = project.Peripherals.FirstOrDefault(p => p.Instance == reference.Instance);
        return peripheral is null ? null : new SchematicProposal
        {
            Id = reference.Id, Category = "peripheral", Kind = peripheral.Kind, Instance = peripheral.Instance,
            Parameters = new Dictionary<string, string>(peripheral.Parameters)
        };
    }

    private static bool SemanticEqual(SchematicProposal? left, SchematicProposal? right)
    {
        if (left is null || right is null) return false;
        if (left.Category != right.Category) return false;
        if (left.IsPin)
            return left.Pin == right.Pin && left.Function == right.Function && left.PullUp == right.PullUp && left.PullDown == right.PullDown
                && left.InitialHigh == right.InitialHigh && left.Label == right.Label;
        if (left.IsPeripheral)
            return left.Kind == right.Kind && left.Instance == right.Instance && ParametersEqual(left.Parameters, right.Parameters);
        return false;
    }

    private static bool ParametersEqual(Dictionary<string, string> left, Dictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value) && value == pair.Value);

    public static ProjectConfig ApplyUpdate(ProjectConfig current, SchematicUpdatePlan plan, IEnumerable<string> acceptedIds)
    {
        HashSet<string> accepted = acceptedIds.ToHashSet(StringComparer.Ordinal);
        ProjectConfig next = JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(current))!;
        foreach (SchematicChange change in plan.Changes.Where(c => accepted.Contains(c.Id)))
        {
            if (change.Category == "pin")
            {
                int pin = (change.Incoming ?? change.Baseline)!.Pin;
                if (change.Incoming is null) { next.Pins.RemoveAll(p => p.Pin == pin); continue; }
                PinAssignment? existing = next.Pins.FirstOrDefault(p => p.Pin == pin);
                next.Pins.RemoveAll(p => p.Pin == pin);
                PinAssignment assignment = existing is null ? new() { Pin = pin } : ClonePin(existing);
                assignment.Pin = pin; assignment.Function = change.Incoming.Function; assignment.Label = change.Incoming.Label;
                assignment.PullUp = change.Incoming.PullUp; assignment.PullDown = change.Incoming.PullDown; assignment.InitialHigh = change.Incoming.InitialHigh;
                next.Pins.Add(assignment);
            }
            else if (change.Category == "peripheral")
            {
                string instance = (change.Incoming ?? change.Baseline)!.Instance;
                if (change.Incoming is null) { next.Peripherals.RemoveAll(p => p.Instance == instance); continue; }
                PeripheralConfig? existing = next.Peripherals.FirstOrDefault(p => p.Instance == instance);
                PeripheralConfig config = existing is null ? new() { Instance = instance } : ClonePeripheral(existing);
                config.Kind = change.Incoming.Kind; config.Instance = change.Incoming.Instance;
                config.Parameters = new Dictionary<string, string>(change.Incoming.Parameters);
                next.Peripherals.RemoveAll(p => p.Instance == instance);
                next.Peripherals.Add(config);
            }
        }

        SchematicSnapshot snapshot = plan.Recognition.Snapshot;
        SchematicControllerCandidate? controller = plan.Recognition.SelectedController;
        SchematicSyncState state = current.SchematicSync ?? new();
        List<SchematicProposal> baseline = [];
        HashSet<string> baselineIds = new(StringComparer.Ordinal);
        foreach (SchematicProposal latest in plan.Recognition.Proposals.Where(p => p.IsPin || p.IsPeripheral))
        {
            SchematicProposal? now = CurrentProposal(next, latest);
            if (now is not null && SemanticEqual(now, latest) && baselineIds.Add(latest.Id)) baseline.Add(Clone(latest));
        }
        foreach (SchematicProposal old in state.Baseline.Where(p => p.IsPin || p.IsPeripheral))
        {
            if (baselineIds.Contains(old.Id)) continue;
            bool unacceptedConflict = plan.Changes.Any(c => c.Id == old.Id && c.IsConflict && !accepted.Contains(c.Id));
            if (CurrentProposal(next, old) is null && !unacceptedConflict) continue;
            if (baselineIds.Add(old.Id)) baseline.Add(Clone(old));
        }
        next.SchematicSync = new SchematicSyncState
        {
            Connector = "ESP32CubeMX Connector",
            ProjectId = snapshot.ProjectId,
            ProjectName = string.IsNullOrWhiteSpace(snapshot.ProjectName) ? state.ProjectName : snapshot.ProjectName,
            SchematicUuid = snapshot.SchematicUuid,
            ControllerRef = controller?.Reference ?? state.ControllerRef,
            Target = controller?.Target ?? state.Target,
            PackageId = controller?.PackageId ?? state.PackageId,
            SnapshotHash = snapshot.Hash,
            LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
            Baseline = baseline.OrderBy(p => p.Category == "pin" ? 0 : 1).ThenBy(p => p.Pin).ThenBy(p => p.Instance, StringComparer.Ordinal).ToList()
        };
        return next;
    }

    private static PinAssignment ClonePin(PinAssignment p) => new()
    {
        Pin = p.Pin, Function = p.Function, Label = p.Label, Locked = p.Locked, PullUp = p.PullUp, PullDown = p.PullDown,
        InitialHigh = p.InitialHigh, DriveStrength = p.DriveStrength, InterruptMode = p.InterruptMode, Hold = p.Hold
    };

    private static PeripheralConfig ClonePeripheral(PeripheralConfig p) => new()
    {
        Kind = p.Kind, Instance = p.Instance, ClockSource = p.ClockSource,
        Parameters = new Dictionary<string, string>(p.Parameters),
        Devices = p.Devices.Select(d => new BusDeviceConfig
        {
            Name = d.Name, Address = d.Address, SpeedHz = d.SpeedHz, Mode = d.Mode, ChipSelect = d.ChipSelect, TenBitAddress = d.TenBitAddress
        }).ToList()
    };

    private static SchematicProposal Clone(SchematicProposal p) => new()
    {
        Id = p.Id, Category = p.Category, Title = p.Title, Detail = p.Detail, Evidence = p.Evidence,
        Confidence = p.Confidence, Pin = p.Pin, Function = p.Function, PullUp = p.PullUp, PullDown = p.PullDown,
        InitialHigh = p.InitialHigh, Label = p.Label, Net = p.Net, Kind = p.Kind, Instance = p.Instance,
        Parameters = new Dictionary<string, string>(p.Parameters)
    };
}
