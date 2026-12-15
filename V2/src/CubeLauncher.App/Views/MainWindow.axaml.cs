using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CubeLauncher.App.ViewModels;

namespace CubeLauncher.App.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _forceShowAllTimer = new()
    {
        Interval = TimeSpan.FromSeconds(5),
    };

    public MainWindow()
    {
        InitializeComponent();
        // macOS 红绿灯在左上角，给左侧导航栏多留一点位置
        if (OperatingSystem.IsMacOS()) RailTop.Margin = new Thickness(0, 14, 0, 18);
        Header.PointerPressed += OnHeaderPointerPressed;
        _forceShowAllTimer.Tick += (_, _) =>
        {
            _forceShowAllTimer.Stop();
            if (DataContext is MainWindowViewModel vm) vm.ClearForceShowAll();
        };
    }

    // 顶栏空白处可拖动窗口、双击最大化；页签等控件自己处理点击
    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<RadioButton>(true) is not null) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        BeginMoveDrag(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // F12：把被功能隐藏的顶栏项临时全部显示出来（5 秒，不写盘）
        if (e.Key == Key.F12 && DataContext is MainWindowViewModel vm)
        {
            vm.ToggleForceShowAll();
            _forceShowAllTimer.Stop();
            if (vm.ForceShowAll) _forceShowAllTimer.Start();
            e.Handled = true;
        }
    }
}
