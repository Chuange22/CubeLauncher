using CubeLauncher.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

public sealed partial class MoreViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;

    /// <summary>赞助卡片直接展示在「更多」页右侧，复用「关于」的文案与复制命令。</summary>
    public AboutDialogViewModel About { get; }

    public MoreViewModel(MainWindowViewModel main)
    {
        _main = main;
        About = new AboutDialogViewModel(main.Dialog);
    }

    private const string HelpText =
        "帮助\n\n" +
        "1. 没有游戏版本？到「下载」→「整合包」，点任意整合包右边的「下载」，会自动装好所有东西，直接就能玩。\n" +
        "2. 账号：点左下角头像，可以添加微软账号（需要已拥有 Minecraft Java 版），或者添加离线账号（起个玩家名即可，用于单人和联机）。\n" +
        "3. 和朋友一起玩：「联机」页 → 创建房间 → 进游戏「对局域网开放」→ 把邀请码发给朋友。朋友选「我有邀请码」。双方游戏版本要一致。\n" +
        "4. 觉得卡：主页或「我的游戏」里点「一键优化」，不满意可以撤销。\n" +
        "5. 想装 Mod / 资源包 / 光影：「下载」对应分类，上方选好「安装到」哪个游戏版本，点「下载」；会自动挑兼容的版本。\n" +
        "6. 下载慢：「设置 → 其他」里切换下载源。启动异常：在「我的游戏」里点进游戏，看「日志」标签。";

    private const string LicenseText =
        "开源许可\n\n" +
        "· Avalonia UI — MIT License\n" +
        "· .NET Runtime / SDK — MIT License\n" +
        "· CommunityToolkit.Mvvm — MIT License\n" +
        "· Material Design Icons（界面矢量图标）— Apache License 2.0\n" +
        "· Terracotta 陶瓦联机（一键联机）© burningtnt 及贡献者 — AGPL-3.0，\n" +
        "  以未修改的官方发行包、独立进程方式使用；源码：github.com/burningtnt/Terracotta\n" +
        "· xunit — Apache License 2.0\n\n" +
        "上述项目均不对本启动器背书。";

    [RelayCommand]
    private async Task ShowHelpAsync() => await _main.Dialog.ShowLongTextAsync("帮助", HelpText);

    [RelayCommand]
    private void ShowAbout() => _main.Dialog.Show(new AboutDialogViewModel(_main.Dialog));

    [RelayCommand]
    private async Task ShowLicensesAsync() => await _main.Dialog.ShowLongTextAsync("开源许可", LicenseText);

    [RelayCommand]
    private void OpenLogsFolder() => ProcessUtil.OpenFolder(_main.Services.Paths.LogsDir);
}

/// <summary>「关于」窗口：版本、作者署名与联系方式、赞赏码、非官方声明。</summary>
public sealed partial class AboutDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;

    public AboutDialogViewModel(DialogService dialog) => _dialog = dialog;

    public string Version => "小菜园启动器 0.1.0（本地构建）";
    public string AuthorName => "葉が落ちる";
    public string AuthorQq => "3683116695";

    public string AntiPiracyText =>
        "本启动器由「葉が落ちる」独立开发，免费发布。\n" +
        "如果你是花钱买到的，那就是被骗了；欢迎凭 QQ 联系作者核实、反馈。";

    public string GroupName => "叶落の神秘集中营";
    public string GroupNumber => "316336202";
    public string GroupIntro => $"「{GroupName}」是作者自己的群：反馈问题、提建议、聊 Minecraft 都欢迎。扫码或搜群号加入。";

    public string IntroText =>
        "小菜园启动器是为新手做的 Minecraft Java 版启动器：不用懂 Mod 加载器、不用手动配环境，打开就能玩。";

    public string FeaturesText =>
        "· 一键装整合包：在「下载」里挑一个整合包点下载，游戏本体、加载器、Mod 会自动装好，装完直接能玩。\n" +
        "· 一键联机：创建房间、发邀请码，朋友输入邀请码就能一起玩，不用公网 IP、不用自己配端口。\n" +
        "· 一键优化：针对卡顿自动调整设置，不满意可以一键撤销。\n" +
        "· 下载 Mod / 资源包 / 光影 / 数据包：自动挑选与游戏版本兼容的文件，并可按 Fabric / Forge / NeoForge 筛选。\n" +
        "· 下载源：官方与镜像并发请求，谁快用谁；Modrinth 超时会自动切到 MCIM 镜像，镜像故障也不会拖慢下载。\n" +
        "· 账号：支持微软正版登录和离线账号，可自定义头像、导入皮肤。\n" +
        "· 启动页：一眼看到当前游戏版本和运行状态，可随时启动或查看日志。";

    public string ThanksText =>
        "感谢你使用小菜园启动器！它是作者一个人慢慢做出来的，如果它帮到了你，" +
        "欢迎自愿赞赏一份心意——多少都好，不赞赏也完全不影响使用。你的每一份支持，都会让作者更有动力继续把它做得更好。";

    public string DisclaimerText =>
        "小菜园启动器是非官方的 Minecraft Java 启动器，与 Mojang / Microsoft 没有任何隶属关系。\n" +
        "Minecraft 是 Mojang Synergies AB 的商标。\n" +
        "微软账号登录会校验是否拥有正版；离线账号只用于单人、局域网与联机房间，请支持正版。";

    [RelayCommand]
    private async Task CopyQqAsync()
    {
        var clipboard = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } window } ? window.Clipboard : null;
        if (clipboard is not null) await clipboard.SetTextAsync(AuthorQq);
    }

    [RelayCommand]
    private async Task CopyGroupAsync()
    {
        var clipboard = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } window } ? window.Clipboard : null;
        if (clipboard is not null) await clipboard.SetTextAsync(GroupNumber);
    }

    [RelayCommand]
    private void Close() => _dialog.Close();
}
