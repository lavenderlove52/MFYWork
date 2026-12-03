using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using MFYWork.Toolbox.Services;

namespace MFYWork.Toolbox.ViewModels;

public sealed class ToolCardViewModel : INotifyPropertyChanged
{
    private readonly ToolDescriptor _tool;
    private readonly ToolLauncher _launcher;
    private readonly Dispatcher _dispatcher;
    private readonly RelayCommand _launchCommand;
    private string _status = "就绪";
    private bool _isRunning;

    public ToolCardViewModel(
        ToolDescriptor tool,
        ToolLauncher launcher,
        Dispatcher dispatcher)
    {
        _tool = tool;
        _launcher = launcher;
        _dispatcher = dispatcher;
        _launchCommand = new RelayCommand(Launch, () => !IsRunning);
    }

    public string Name => _tool.Manifest.Name;
    public string Description => _tool.Manifest.Description;
    public string Category => _tool.Manifest.Category;
    public string VersionText => "v" + _tool.Manifest.Version;
    public string Initial
    {
        get
        {
            string compact = Name?.Trim() ?? "";
            if (compact.Length == 0)
            {
                return "?";
            }
            return (compact.Length <= 2 ? compact : compact[..2]).ToUpperInvariant();
        }
    }
    public ICommand LaunchCommand => _launchCommand;

    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value)
            {
                return;
            }
            _status = value;
            OnPropertyChanged();
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning == value)
            {
                return;
            }
            _isRunning = value;
            OnPropertyChanged();
            _launchCommand.RaiseCanExecuteChanged();
        }
    }

    public void HandleProcessChanged(object? sender, ToolProcessChangedEventArgs args)
    {
        if (!String.Equals(args.ToolId, _tool.Manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            IsRunning = args.IsRunning;
            Status = args.Message;
        });
    }

    private void Launch()
    {
        ToolLaunchResult result = _launcher.Launch(_tool);
        IsRunning = result.Started;
        Status = result.Message;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
