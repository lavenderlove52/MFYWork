using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using MFYWork.Contracts;

namespace MFYWork.Toolbox.Services;

public sealed partial class ToolCatalog
{
    private readonly string _toolsDirectory;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public ToolCatalog(string toolsDirectory)
    {
        _toolsDirectory = Path.GetFullPath(toolsDirectory);
    }

    public ToolCatalogResult Load()
    {
        ToolCatalogResult result = new();
        if (!Directory.Exists(_toolsDirectory))
        {
            result.Errors.Add($"工具目录不存在：{_toolsDirectory}");
            return result;
        }

        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> manifests = Directory
            .EnumerateDirectories(_toolsDirectory)
            .Select(directory => Path.Combine(directory, "tool.json"))
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        foreach (string manifestPath in manifests)
        {
            string toolDirectory = Path.GetDirectoryName(manifestPath) ?? _toolsDirectory;
            string? error;
            ToolDescriptor? descriptor = LoadOne(manifestPath, toolDirectory, out error);
            if (descriptor is null)
            {
                result.Errors.Add(error ?? $"无法加载工具清单：{manifestPath}");
                continue;
            }

            if (!ids.Add(descriptor.Manifest.Id))
            {
                result.Errors.Add(
                    $"重复的工具 ID“{descriptor.Manifest.Id}”：{manifestPath}");
                continue;
            }
            result.Tools.Add(descriptor);
        }

        result.Tools.Sort((left, right) =>
            StringComparer.CurrentCultureIgnoreCase.Compare(
                left.Manifest.Name,
                right.Manifest.Name));
        return result;
    }

    private ToolDescriptor? LoadOne(
        string manifestPath,
        string toolDirectory,
        out string? error)
    {
        error = null;
        ToolManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ToolManifest>(
                File.ReadAllText(manifestPath),
                _jsonOptions);
        }
        catch (Exception exception)
        {
            error = $"清单 JSON 无效：{manifestPath}；{exception.Message}";
            return null;
        }

        if (manifest is null)
        {
            error = $"清单为空：{manifestPath}";
            return null;
        }

        if (manifest.SchemaVersion != 1)
        {
            error = $"不支持的清单版本 {manifest.SchemaVersion}：{manifestPath}";
            return null;
        }
        if (!IdPattern().IsMatch(manifest.Id ?? ""))
        {
            error = $"工具 ID 格式无效：{manifestPath}";
            return null;
        }
        if (String.IsNullOrWhiteSpace(manifest.Name)
            || String.IsNullOrWhiteSpace(manifest.Description)
            || String.IsNullOrWhiteSpace(manifest.Category))
        {
            error = $"工具名称、说明或分类为空：{manifestPath}";
            return null;
        }
        if (!SemanticVersionPattern().IsMatch(manifest.Version ?? ""))
        {
            error = $"工具版本不是有效的语义化版本：{manifestPath}";
            return null;
        }
        if (!IsToolboxCompatible(manifest.MinToolboxVersion))
        {
            error = $"工具要求工具箱版本 {manifest.MinToolboxVersion}，当前为 {ToolboxInfo.VersionText}：{manifestPath}";
            return null;
        }
        if (manifest.Entry is null
            || !String.Equals(manifest.Entry.Kind, "process", StringComparison.Ordinal))
        {
            error = $"工具入口必须是 process：{manifestPath}";
            return null;
        }

        string? entryPath = ResolveInside(toolDirectory, manifest.Entry.Path);
        if (entryPath is null || !File.Exists(entryPath))
        {
            error = $"工具入口不存在或越出工具目录：{manifestPath}";
            return null;
        }
        if (HasReparsePoint(toolDirectory, entryPath))
        {
            error = $"工具入口不允许使用符号链接或 junction：{manifestPath}";
            return null;
        }

        string? workingDirectory = ResolveInside(
            toolDirectory,
            manifest.Entry.WorkingDirectory ?? ".");
        if (workingDirectory is null || !Directory.Exists(workingDirectory))
        {
            error = $"工具工作目录无效：{manifestPath}";
            return null;
        }
        if (HasReparsePoint(toolDirectory, workingDirectory))
        {
            error = $"工具工作目录不允许使用符号链接或 junction：{manifestPath}";
            return null;
        }
        if (manifest.Entry.Arguments is null
            || manifest.Entry.Arguments.Any(argument => argument is null))
        {
            error = $"工具参数列表无效：{manifestPath}";
            return null;
        }

        string? iconPath = null;
        if (!String.IsNullOrWhiteSpace(manifest.Icon))
        {
            iconPath = ResolveInside(toolDirectory, manifest.Icon);
            if (iconPath is null || !File.Exists(iconPath)
                || HasReparsePoint(toolDirectory, iconPath))
            {
                iconPath = null;
            }
        }

        return new ToolDescriptor
        {
            Manifest = manifest,
            ToolDirectory = Path.GetFullPath(toolDirectory),
            ManifestPath = Path.GetFullPath(manifestPath),
            EntryPath = entryPath,
            WorkingDirectory = workingDirectory,
            IconPath = iconPath
        };
    }

    private static string? ResolveInside(string root, string relativePath)
    {
        if (String.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        string rootCanonical = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(
            Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (String.Equals(candidate, rootCanonical, StringComparison.OrdinalIgnoreCase))
        {
            return candidate;
        }

        return candidate.StartsWith(
            rootCanonical + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)
            ? candidate
            : null;
    }

    private static bool HasReparsePoint(string root, string target)
    {
        string rootFull = Path.GetFullPath(root);
        string relative = Path.GetRelativePath(rootFull, target);
        if (relative == ".")
        {
            return false;
        }

        string current = rootFull;
        foreach (string segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsToolboxCompatible(string? minimumVersion)
    {
        if (String.IsNullOrWhiteSpace(minimumVersion))
        {
            return false;
        }
        string core = minimumVersion.Split('-', '+')[0];
        return System.Version.TryParse(core, out System.Version? parsed)
            && parsed <= ToolboxInfo.Version;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,63}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemanticVersionPattern();
}
