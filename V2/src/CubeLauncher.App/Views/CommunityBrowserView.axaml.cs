using Avalonia.Controls;
using Avalonia.Input;
using CubeLauncher.App.ViewModels;
using CubeLauncher.Core;

namespace CubeLauncher.App.Views;

public partial class CommunityBrowserView : UserControl
{
    private CommunityProject? _lastHovered;

    public CommunityBrowserView()
    {
        InitializeComponent();
        // PointerEntered 不冒泡，所以用冒泡的 PointerMoved：鼠标在哪个项目上，就提前取它的文件列表
        AddHandler(PointerMovedEvent, OnPointerMoved, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is not CommunityBrowserViewModel vm) return;
        if ((e.Source as Control)?.DataContext is not CommunityProject project) return;
        if (ReferenceEquals(project, _lastHovered)) return;
        _lastHovered = project;
        vm.Prefetch(project);
    }
}
