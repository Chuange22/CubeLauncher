using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CubeLauncher.App.Services;

/// <summary>
/// 全局忙碌层状态。所有安装类长任务都经 RunAsync 执行：UI 顶层显示
/// Stage/Percent/Detail 与取消按钮；唯一 CancellationTokenSource 供任务取消。
/// </summary>
public sealed partial class BusyService : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOverlay))]
    private bool _isBusy;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private int _percent;

    /// <summary>用户点了“隐藏”：任务继续在后台跑，全屏遮罩收起，进度改到下载页顶部显示。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOverlay))]
    private bool _isHidden;

    public bool ShowOverlay => IsBusy && !IsHidden;

    private CancellationTokenSource? _cts;

    public async Task RunAsync(string title, Func<IProgress<InstallProgressEvent>, CancellationToken, Task> work)
    {
        if (IsBusy) throw new InvalidOperationException("已有任务正在执行，请先完成或取消。");
        IsHidden = false; // 新任务总是先显示出来
        IsBusy = true;
        Title = title;
        Stage = title;
        Detail = "";
        Percent = 0;
        _cts = new CancellationTokenSource();
        // Progress<T> 在 UI 线程创建时会捕获 AvaloniaSynchronizationContext，回调自动回到 UI 线程。
        var progress = new Progress<InstallProgressEvent>(OnProgress);
        try
        {
            await work(progress, _cts.Token);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void OnProgress(InstallProgressEvent e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnProgress(e));
            return;
        }
        Stage = e.Stage;
        Detail = e.Detail;
        Percent = Math.Clamp(e.Percent, 0, 100);
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Hide() => IsHidden = true;

    [RelayCommand]
    private void Show() => IsHidden = false;
}
