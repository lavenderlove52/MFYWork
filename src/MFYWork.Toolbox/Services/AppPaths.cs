using System.IO;
using System.Text;

namespace MFYWork.Toolbox.Services;

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MFYWork");

    public static string ThemesDirectory { get; } = Path.Combine(Root, "themes");
    public static string ThemeFile { get; } = Path.Combine(ThemesDirectory, "user-theme.json");

    public static string ToolsDirectory
    {
        get
        {
            string overridePath = Environment.GetEnvironmentVariable("MFYWORK_TOOLS_DIR") ?? "";
            return String.IsNullOrWhiteSpace(overridePath)
                ? Path.Combine(AppContext.BaseDirectory, "tools")
                : Path.GetFullPath(overridePath);
        }
    }

    public static string GetToolDataDirectory(string toolId)
    {
        return Path.Combine(Root, "tools", toolId);
    }

    public static void EnsureUserTheme()
    {
        Directory.CreateDirectory(ThemesDirectory);
        if (File.Exists(ThemeFile))
        {
            return;
        }

        const string theme = """
            {
              "schemaVersion": 1,
              "background": "#11151C",
              "foreground": "#F4F7FB",
              "accent": "#5B8DEF"
            }
            """;
        File.WriteAllText(ThemeFile, theme, new UTF8Encoding(false));
    }
}
