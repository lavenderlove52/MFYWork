using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using MFYWork.Toolbox.Services;
using MFYWork.Toolbox.ViewModels;

namespace MFYWork.Toolbox;

public partial class MainWindow : Window
{
    private const int UseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr window,
        int attribute,
        ref int value,
        int valueSize);

    private readonly ToolLauncher _launcher = new();
    private readonly ObservableCollection<ToolCardViewModel> _tools = [];
    private readonly ICollectionView _toolView;

    public MainWindow()
    {
        InitializeComponent();
        _toolView = CollectionViewSource.GetDefaultView(_tools);
        _toolView.Filter = FilterTool;
        DataContext = this;
        _launcher.ProcessChanged += LauncherProcessChanged;
        LoadTools();
    }

    public ICollectionView ToolView => _toolView;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            int enabled = 1;
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
        }
        catch
        {
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _launcher.ProcessChanged -= LauncherProcessChanged;
        _launcher.Dispose();
        base.OnClosed(e);
    }

    private void LoadTools()
    {
        _tools.Clear();
        ToolCatalogResult result = new ToolCatalog(AppPaths.ToolsDirectory).Load();
        foreach (ToolDescriptor tool in result.Tools)
        {
            ToolCardViewModel card = new(tool, _launcher, Dispatcher);
            _tools.Add(card);
        }

        ToolCountText.Text = $"{_tools.Count} 个工具";
        ErrorText.Text = String.Join(Environment.NewLine, result.Errors);
        ErrorPanel.Visibility = result.Errors.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        _toolView.Refresh();
    }

    private void LauncherProcessChanged(object? sender, ToolProcessChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(() =>
        {
            foreach (ToolCardViewModel tool in _tools)
            {
                tool.HandleProcessChanged(sender, args);
            }
        });
    }

    private bool FilterTool(object item)
    {
        if (item is not ToolCardViewModel tool)
        {
            return false;
        }
        string query = SearchBox?.Text?.Trim() ?? "";
        if (query.Length == 0)
        {
            return true;
        }

        return tool.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || tool.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || tool.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void SearchBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = String.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        _toolView?.Refresh();
    }

    private void RefreshButtonClick(object sender, RoutedEventArgs e)
    {
        LoadTools();
    }
}
