using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;

namespace CubeLauncher.App.ViewModels;

// ---------------- 通用确认 / 提示 ----------------

public sealed partial class ConfirmDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly TaskCompletionSource<bool> _tcs = new();

    public string Title { get; }
    public string Message { get; }
    public bool ShowCancel { get; }
    public Task<bool> Task => _tcs.Task;

    public ConfirmDialogViewModel(DialogService dialog, string title, string message, bool showCancel)
    {
        _dialog = dialog;
        Title = title;
        Message = message;
        ShowCancel = showCancel;
    }

    [RelayCommand]
    private void Ok()
    {
        _tcs.TrySetResult(true);
        _dialog.Close();
    }

    [RelayCommand]
    private void Cancel()
    {
        _tcs.TrySetResult(false);
        _dialog.Close();
    }
}

// ---------------- 单行文本输入 ----------------

public sealed partial class TextInputDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly TaskCompletionSource<string?> _tcs = new();

    public string Title { get; }
    public string Prompt { get; }
    public Task<string?> Task => _tcs.Task;

    [ObservableProperty] private string _text;

    public TextInputDialogViewModel(DialogService dialog, string title, string prompt, string initial)
    {
        _dialog = dialog;
        Title = title;
        Prompt = prompt;
        _text = initial;
    }

    [RelayCommand]
    private void Ok()
    {
        _tcs.TrySetResult(Text.Trim());
        _dialog.Close();
    }

    [RelayCommand]
    private void Cancel()
    {
        _tcs.TrySetResult(null);
        _dialog.Close();
    }
}

// ---------------- 长文本（崩溃日志尾部等） ----------------

public sealed partial class ScrollTextDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly TaskCompletionSource _tcs = new();

    public string Title { get; }
    public string Text { get; }
    public Task Task => _tcs.Task;

    public ScrollTextDialogViewModel(DialogService dialog, string title, string text)
    {
        _dialog = dialog;
        Title = title;
        Text = text;
    }

    [RelayCommand]
    private void Ok()
    {
        _tcs.TrySetResult();
        _dialog.Close();
    }
}

// ---------------- 实例版本独立设置 ----------------

public sealed partial class InstanceOverridesDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;

    public GameInstance Instance { get; }
    public string Title => $"版本独立设置 — {Instance.Name}";

    [ObservableProperty] private string _javaPath = "";
    [ObservableProperty] private int _memoryMode; // 0 跟随全局 / 1 自动 / 2 自定义
    [ObservableProperty] private decimal? _memoryMb = 4096m;
    [ObservableProperty] private string _gameWindowTitle = "";
    [ObservableProperty] private int _isolationIndex; // 0 跟随全局 / 1 隔离全部 / 2 仅隔离存档 / 3 共享

    public bool IsCustomMemory => MemoryMode == 2;

    public InstanceOverridesDialogViewModel(DialogService dialog, MainWindowViewModel main, GameInstance instance)
    {
        _dialog = dialog;
        _main = main;
        Instance = instance;
        var o = instance.Overrides;
        _javaPath = o.JavaPath ?? "";
        _memoryMode = o.MemoryAuto is null ? 0 : o.MemoryAuto.Value ? 1 : 2;
        _memoryMb = o.MemoryMb ?? 4096m;
        _gameWindowTitle = o.GameWindowTitle ?? "";
        _isolationIndex = o.Isolation is null ? 0 : (int)o.Isolation.Value + 1;
    }

    partial void OnMemoryModeChanged(int value) => OnPropertyChanged(nameof(IsCustomMemory));

    [RelayCommand]
    private async Task SaveAsync()
    {
        static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        Instance.Overrides = new InstanceSettingsOverride
        {
            JavaPath = NullIfEmpty(JavaPath),
            MemoryAuto = MemoryMode switch { 0 => null, 1 => true, _ => false },
            MemoryMb = MemoryMode == 2 && MemoryMb is { } mb ? (int)mb : null,
            GameWindowTitle = NullIfEmpty(GameWindowTitle),
            Isolation = IsolationIndex == 0 ? null : (VersionIsolation?)(IsolationIndex - 1),
        };
        await _main.Services.Instances.SaveAsync(Instance);
        _dialog.Close();
    }

    [RelayCommand]
    private void Cancel() => _dialog.Close();
}

// ---------------- 微软设备码登录 ----------------

public sealed partial class DeviceCodeDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;
    private readonly CancellationTokenSource _cts = new();

    [ObservableProperty] private string _userCode = "";
    [ObservableProperty] private string _verificationUri = "";
    [ObservableProperty] private string _status = "正在获取设备码…";
    [ObservableProperty] private bool _isBusy = true;
    [ObservableProperty] private bool _isError;

    public DeviceCodeDialogViewModel(DialogService dialog, MainWindowViewModel main)
    {
        _dialog = dialog;
        _main = main;
    }

    /// <summary>启动设备码流程；成功/取消后自行关闭会话框。</summary>
    public async void Start()
    {
        var services = _main.Services;
        AppLog.Info("开始微软登录（设备码）");
        try
        {
            var device = await services.Auth.BeginDeviceCodeAsync(_cts.Token);
            UserCode = device.UserCode;
            VerificationUri = device.VerificationUri;
            Status = "等待你在浏览器中完成授权…";
            AppLog.Info("已获取设备码，等待浏览器授权");

            var token = await services.Auth.PollDeviceCodeAsync(device,
                new Progress<string>(s => Status = s), _cts.Token);
            AppLog.Info("浏览器授权完成，开始 Xbox / XSTS / Minecraft 验证");

            Status = "正在验证 Minecraft 所有权…";
            var account = await services.Auth.CompleteLoginAsync(token.AccessToken, _cts.Token);
            AppLog.Info("Minecraft 验证通过，保存账号");
            await services.Accounts.UpsertAsync(account, token.RefreshToken ?? "", _cts.Token);
            await _main.RefreshAccountsAsync(account.Id);
            AppLog.Info("微软登录成功");
            _dialog.Close();
        }
        catch (NoMinecraftOwnershipException)
        {
            IsError = true;
            IsBusy = false;
            Status = "该账号未拥有 Minecraft Java 版，不能进入启动。";
        }
        catch (OperationCanceledException)
        {
            _dialog.Close();
        }
        catch (AuthFailedException ex)
        {
            IsError = true;
            IsBusy = false;
            Status = ex.Message;
            LogFailure(ex);
        }
        catch (Exception ex)
        {
            IsError = true;
            IsBusy = false;
            LogFailure(ex);
            // 本地环节出错（比如保存凭据）：把原因原样给出，方便定位
            Status = $"登录已通过，但在本机保存时出错：{ex.Message}";
        }
    }

    /// <summary>登录失败原因写到 logs/login-error.log，方便反馈。只记录异常类型、消息和堆栈，不含任何令牌。</summary>
    private void LogFailure(Exception ex)
    {
        AppLog.Error("微软登录失败", ex);
        Status += "\n（详细记录：设置 → 日志）";
    }

    [RelayCommand]
    private async Task CopyCodeAsync(Window? window)
    {
        if (window?.Clipboard is { } clipboard && UserCode.Length > 0)
            await clipboard.SetTextAsync(UserCode);
    }

    [RelayCommand]
    private void OpenBrowser()
    {
        if (VerificationUri.Length > 0)
            Platform.ProcessUtil.OpenUrl(VerificationUri);
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts.Cancel();
        _dialog.Close();
    }
}

// ---------------- 一键性能优化 ----------------

public sealed partial class OptimizeDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;
    private OptimizePlan? _plan;

    public GameInstance Instance { get; }
    public string Title => $"一键优化 — {Instance.Name}";

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _hasPlan;
    [ObservableProperty] private string _hardwareText = "正在检测你的电脑…";
    [ObservableProperty] private string _settingsText = "";
    [ObservableProperty] private string _graphicsText = "";
    [ObservableProperty] private string _modsText = "";
    [ObservableProperty] private bool _doSettings = true;
    [ObservableProperty] private bool _doGraphics = true;
    [ObservableProperty] private bool _doMods = true;
    [ObservableProperty] private bool _canMods;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private string _resultText = "";

    public bool IsPlanning => HasPlan && !IsDone;
    public bool NothingSelected => !DoSettings && !DoGraphics && !(DoMods && CanMods);

    public OptimizeDialogViewModel(DialogService dialog, MainWindowViewModel main, GameInstance instance)
    {
        _dialog = dialog;
        _main = main;
        Instance = instance;
        CanUndo = main.Services.Optimizer.HasUndo(instance);
    }

    partial void OnHasPlanChanged(bool value) => OnPropertyChanged(nameof(IsPlanning));
    partial void OnIsDoneChanged(bool value) => OnPropertyChanged(nameof(IsPlanning));
    partial void OnDoSettingsChanged(bool value) => OnPropertyChanged(nameof(NothingSelected));
    partial void OnDoGraphicsChanged(bool value) => OnPropertyChanged(nameof(NothingSelected));
    partial void OnDoModsChanged(bool value) => OnPropertyChanged(nameof(NothingSelected));
    partial void OnCanModsChanged(bool value) => OnPropertyChanged(nameof(NothingSelected));

    public async void Start()
    {
        try
        {
            var plan = await _main.Services.Optimizer.AnalyzeAsync(Instance, CancellationToken.None);
            _plan = plan;
            HardwareText = $"你的电脑：{plan.TotalMemoryMb / 1024.0:0.#} GB 内存 · {plan.Cores} 线程 → 性能档位「{PerformanceTuning.TierName(plan.Tier)}」";
            SettingsText = $"游戏内存：{plan.CurrentMemoryText} → {plan.RecommendedMemoryMb} MB（按已装 {plan.ModCount} 个 Mod 估算，不给满以免卡顿），"
                         + "并启用更平稳的垃圾回收参数，减少突然卡一下。";
            GraphicsText = plan.OptionChanges.Count == 0
                ? "画面选项已经够省了，不需要改。"
                : "画面选项：" + string.Join("、", plan.OptionChanges.Take(5)
                    .Select(c => $"{PerformanceTuning.DescribeOption(c.Key)} {c.Old ?? "默认"}→{c.New}"))
                  + (plan.OptionChanges.Count > 5 ? $" 等 {plan.OptionChanges.Count} 项" : "")
                  + "。原来的设置会先备份。";
            CanMods = plan.ModsToAdd.Count > 0;
            DoMods = CanMods;
            ModsText = CanMods
                ? "安装性能 Mod（自动选择适配 " + Instance.GameVersion + " 的版本）：" + string.Join("、", plan.ModsToAdd.Select(m => m.Name)) + "。"
                : plan.ModsNote ?? "没有需要安装的性能 Mod。";
            if (plan.ModsAlreadyThere.Count > 0 && CanMods)
                ModsText += $" 已有：{string.Join("、", plan.ModsAlreadyThere)}。";
            HasPlan = true;
        }
        catch (Exception ex)
        {
            HardwareText = "检测失败：" + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (_plan is null) return;
        var plan = _plan;
        var steps = new OptimizeSteps(DoSettings, DoGraphics, DoMods && CanMods);
        OptimizeResult? result = null;
        try
        {
            await _main.Busy.RunAsync("正在优化…", async (progress, ct) =>
            {
                result = await _main.Services.Optimizer.ApplyAsync(Instance, plan, steps, progress, ct);
            });
        }
        catch (OperationCanceledException)
        {
            ResultText = "已取消。已经做完的部分仍然有效，可以点「撤销优化」还原。";
            IsDone = true;
            CanUndo = _main.Services.Optimizer.HasUndo(Instance);
            return;
        }
        catch (Exception ex)
        {
            ResultText = "优化中途出错：" + ex.Message + "\n已经做完的部分可以点「撤销优化」还原。";
            IsDone = true;
            CanUndo = _main.Services.Optimizer.HasUndo(Instance);
            return;
        }

        var lines = new List<string>();
        if (result!.SettingsDone) lines.Add($"✓ 内存已设为 {result.MemoryMb} MB，垃圾回收参数已启用");
        if (steps.Graphics) lines.Add(result.GraphicsChanged > 0 ? $"✓ 调整了 {result.GraphicsChanged} 项画面设置" : "✓ 画面设置本来就合适");
        if (result.ModsInstalled.Count > 0) lines.Add("✓ 已安装：" + string.Join("、", result.ModsInstalled));
        if (result.ModsSkipped.Count > 0) lines.Add("• 跳过：" + string.Join("、", result.ModsSkipped));
        lines.Add("");
        lines.Add("下次启动游戏就会生效。不满意可以随时撤销。");
        ResultText = string.Join("\n", lines);
        IsDone = true;
        CanUndo = true;
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        var notes = await _main.Services.Optimizer.UndoAsync(Instance, CancellationToken.None);
        ResultText = "已撤销优化，恢复成优化前的样子。" + (notes.Count > 0 ? "\n" + string.Join("\n", notes) : "");
        CanUndo = false;
        IsDone = true;
    }

    [RelayCommand]
    private void Close() => _dialog.Close();
}
