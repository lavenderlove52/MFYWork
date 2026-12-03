using System.Diagnostics;
using System.IO;

namespace MFYWork.Toolbox.Services;

public sealed class ToolProcessChangedEventArgs : EventArgs
{
    public required string ToolId { get; init; }
    public required bool IsRunning { get; init; }
    public required string Message { get; init; }
}

public sealed class ToolLaunchResult
{
    public required bool Started { get; init; }
    public required string Message { get; init; }
}

public sealed class ToolLauncher : IDisposable
{
    private readonly Dictionary<string, Process> _processes =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<ToolProcessChangedEventArgs>? ProcessChanged;

    public ToolLaunchResult Launch(ToolDescriptor tool)
    {
        if (_disposed)
        {
            return new ToolLaunchResult { Started = false, Message = "主界面已经关闭" };
        }

        if (_processes.TryGetValue(tool.Manifest.Id, out Process? existing))
        {
            try
            {
                if (!existing.HasExited)
                {
                    return new ToolLaunchResult
                    {
                        Started = false,
                        Message = tool.Manifest.Window.SingleInstance
                            ? "工具已经在运行"
                            : "工具进程仍在运行"
                    };
                }
            }
            catch
            {
            }
            _processes.Remove(tool.Manifest.Id);
            existing.Dispose();
        }

        if (!File.Exists(tool.EntryPath))
        {
            return new ToolLaunchResult
            {
                Started = false,
                Message = "工具入口不存在，可能需要重新构建"
            };
        }

        try
        {
            AppPaths.EnsureUserTheme();
            string dataDirectory = AppPaths.GetToolDataDirectory(tool.Manifest.Id);
            Directory.CreateDirectory(dataDirectory);

            ProcessStartInfo startInfo = new()
            {
                FileName = tool.EntryPath,
                WorkingDirectory = tool.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string argument in tool.Manifest.Entry.Arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.Environment["MFYWORK_TOOL_ID"] = tool.Manifest.Id;
            startInfo.Environment["MFYWORK_DATA_DIR"] = dataDirectory;
            startInfo.Environment["MFYWORK_THEME_FILE"] = AppPaths.ThemeFile;
            startInfo.Environment["MFYWORK_TOOLBOX_VERSION"] = ToolboxInfo.VersionText;

            Process process = new()
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            string toolId = tool.Manifest.Id;
            bool singleInstance = tool.Manifest.Window.SingleInstance;
            DateTime startedAt = DateTime.UtcNow;
            process.Exited += delegate
            {
                int? exitCode = null;
                try
                {
                    exitCode = process.ExitCode;
                }
                catch
                {
                }

                _processes.Remove(toolId);
                bool activatedExistingInstance =
                    singleInstance
                    && exitCode == 0
                    && DateTime.UtcNow - startedAt < TimeSpan.FromSeconds(4);
                ProcessChanged?.Invoke(
                    this,
                    new ToolProcessChangedEventArgs
                    {
                        ToolId = toolId,
                        IsRunning = false,
                        Message = activatedExistingInstance
                            ? "已在运行，已显示现有窗口"
                            : exitCode.HasValue
                            ? $"已退出（代码 {exitCode.Value}）"
                            : "已退出"
                    });
                process.Dispose();
            };

            if (!process.Start())
            {
                process.Dispose();
                return new ToolLaunchResult { Started = false, Message = "工具启动失败" };
            }

            _processes[toolId] = process;
            ProcessChanged?.Invoke(
                this,
                new ToolProcessChangedEventArgs
                {
                    ToolId = toolId,
                    IsRunning = true,
                    Message = "运行中"
                });
            return new ToolLaunchResult { Started = true, Message = "运行中" };
        }
        catch (Exception exception)
        {
            return new ToolLaunchResult
            {
                Started = false,
                Message = "启动失败：" + exception.Message
            };
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _processes.Clear();
    }
}
