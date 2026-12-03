using MFYWork.Contracts;

namespace MFYWork.Toolbox.Services;

public sealed class ToolDescriptor
{
    public required ToolManifest Manifest { get; init; }
    public required string ToolDirectory { get; init; }
    public required string ManifestPath { get; init; }
    public required string EntryPath { get; init; }
    public required string WorkingDirectory { get; init; }
    public string? IconPath { get; init; }
}

public sealed class ToolCatalogResult
{
    public List<ToolDescriptor> Tools { get; } = [];
    public List<string> Errors { get; } = [];
}
