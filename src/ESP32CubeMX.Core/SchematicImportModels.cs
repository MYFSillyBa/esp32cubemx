using System.Text.Json.Serialization;

namespace ESP32CubeMX.Core;

public enum SchematicConfidence
{
    Confirmed,
    Probable,
    Unidentified
}

public sealed record SchematicControllerCandidate(
    string Reference,
    string Target,
    string PackageId,
    string DisplayName,
    string Evidence,
    int Score);

public sealed class SchematicProposal
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = "pin";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Evidence { get; set; } = "";
    public SchematicConfidence Confidence { get; set; }
    public int Pin { get; set; } = -1;
    public string Function { get; set; } = "";
    public bool PullUp { get; set; }
    public bool PullDown { get; set; }
    public bool InitialHigh { get; set; }
    public int DriveStrength { get; set; } = -1;
    public string InterruptMode { get; set; } = "Both";
    public bool Hold { get; set; }
    public string Label { get; set; } = "";
    public string Net { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Instance { get; set; } = "";
    public string ClockSource { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = [];
    public List<BusDeviceConfig> Devices { get; set; } = [];
    public string PackageId { get; set; } = "";
    public bool SuggestedDefault { get; set; }
    public string Origin { get; set; } = "本地规则";
    public string GroupId { get; set; } = "";

    [JsonIgnore]
    public bool IsPin => Category == "pin";

    [JsonIgnore]
    public bool IsPeripheral => Category == "peripheral";

    [JsonIgnore]
    public bool IsApplicable => Confidence!=SchematicConfidence.Unidentified&&(IsPeripheral||IsPin&&!string.IsNullOrEmpty(Function));

    [JsonIgnore]
    public bool DefaultSelected => IsApplicable&&(Confidence==SchematicConfidence.Confirmed||SuggestedDefault);
}

public sealed class SchematicRecognitionResult
{
    public SchematicSnapshot Snapshot { get; init; } = new();
    public IReadOnlyList<SchematicControllerCandidate> Controllers { get; init; } = [];
    public SchematicControllerCandidate? SelectedController { get; init; }
    public IReadOnlyList<SchematicProposal> Proposals { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class SchematicSyncState
{
    public string Connector { get; set; } = "ESP32CubeMX Connector";
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string SchematicUuid { get; set; } = "";
    public string ControllerRef { get; set; } = "";
    public string Target { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string SnapshotHash { get; set; } = "";
    public string LastSyncedAt { get; set; } = "";
    public List<SchematicProposal> Baseline { get; set; } = [];
}

public sealed class SchematicChange
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "Add";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Category { get; set; } = "pin";
    public SchematicConfidence Confidence { get; set; }
    public bool DefaultSelected { get; set; }
    public bool IsConflict { get; set; }
    public bool IsRemoval { get; set; }
    public bool Locked { get; set; }
    public string GroupId { get; set; } = "";
    public SchematicProposal? Baseline { get; set; }
    public SchematicProposal? Incoming { get; set; }
    public SchematicProposal? Current { get; set; }
}

public sealed class SchematicUpdatePlan
{
    public SchematicRecognitionResult Recognition { get; init; } = new();
    public IReadOnlyList<SchematicChange> Changes { get; init; } = [];
}

public sealed class JlcEdaSession
{
    public string SessionId { get; init; } = "";
    public string Path { get; init; } = "";
    public string Title { get; init; } = "";
    public bool Headless { get; init; }
    public string Display => string.IsNullOrWhiteSpace(Title) ? Path : Title;
}
