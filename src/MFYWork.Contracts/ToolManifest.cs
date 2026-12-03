using System.Text.Json.Serialization;

namespace MFYWork.Contracts;

public sealed class ToolManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("minToolboxVersion")]
    public string MinToolboxVersion { get; set; } = "1.0.0";

    [JsonPropertyName("category")]
    public string Category { get; set; } = "其他";

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("entry")]
    public ToolEntry Entry { get; set; } = new();

    [JsonPropertyName("window")]
    public ToolWindowOptions Window { get; set; } = new();
}

public sealed class ToolEntry
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "process";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("arguments")]
    public List<string> Arguments { get; set; } = new();

    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; set; } = ".";
}

public sealed class ToolWindowOptions
{
    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "separate";

    [JsonPropertyName("singleInstance")]
    public bool SingleInstance { get; set; } = true;

    [JsonPropertyName("showInTaskbar")]
    public bool ShowInTaskbar { get; set; } = true;
}
