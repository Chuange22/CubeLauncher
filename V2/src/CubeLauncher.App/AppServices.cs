using CubeLauncher.App.Services;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App;

/// <summary>Composition root: one HttpClient, all application services.</summary>
public sealed class AppServices
{
    public HttpClient Http { get; }
    public DohResolver Doh { get; }
    public LauncherPaths Paths { get; }
    public SettingsService Settings { get; }
    public InstanceService Instances { get; }
    public SystemCredentialStore Credentials { get; }
    public MicrosoftAuthProvider Auth { get; }
    public AccountStore Accounts { get; }
    public InstallService Installs { get; }
    public LaunchService Launcher { get; }
    public CommunityService Community { get; }
    public ModpackInstallService Modpacks { get; }
    public TemurinDownloadService Temurin { get; }
    public TerracottaService Terracotta { get; }
    public OptimizerService Optimizer { get; }
    public JavaProvisioner Java { get; }
    public SkinService Skins { get; }
    public AvatarService Avatar { get; }

    public AppServices()
    {
        Paths = new LauncherPaths();
        Paths.EnsureBaseLayout();
        AppLog.Init(Paths.LogsDir);
        CleanTemp(Paths.TempDir);
        AppLog.Info($"启动器启动。系统：{System.Runtime.InteropServices.RuntimeInformation.OSDescription}；"
                    + $"数据目录：{Paths.DataRoot}；游戏目录：{Paths.GameRoot}");
        Settings = new SettingsService(Paths.SettingsFile);

        // DoH 开关必须在建 HttpClient 之前读一次；之后改设置走 Doh 属性即时生效。
        Doh = new DohResolver();
        DohResolver.Enabled = Settings.Current.DohEnabled;
        // 解析结果存盘：第二次启动就不用重新查域名，省的是每开一个页面都有的那一下等待。
        DohResolver.CacheFile = Path.Combine(Paths.DataRoot, "cache", "dns.json");

        // 不开自动解压的话服务器会发原始 JSON：Modrinth 一个热门整合包的文件列表 2.6 MB，开了只要 250 KB。
        // 连接这一步交给 DoH 解析，其余（TLS、HTTP/2、重定向、连接复用）保持默认行为。
        // 系统代理和直连都建一份：代理节点可能把某些域名的 TLS 掐断，企业网络里又可能只有代理能出去，
        // 两条通道由 TransportFallbackHandler 互为备份。
        SocketsHttpHandler NewHandler(bool useProxy) => new()
        {
            AllowAutoRedirect = true,
            UseProxy = useProxy,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                     | System.Net.DecompressionMethods.Deflate
                                     | System.Net.DecompressionMethods.Brotli,
            ConnectCallback = Doh.ConnectAsync,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        HttpClient NewClient(HttpMessageHandler handler) => new(handler)
        {
            Timeout = TimeSpan.FromSeconds(60),
            DefaultRequestHeaders =
            {
                // Modrinth requires a descriptive User-Agent.
                { "User-Agent", "CubeLauncher/0.1.0 (unofficial community launcher; contact: local user)" },
            },
        };

        // 下载 / 页面内容：优先系统代理，网络层失败自动换直连。
        Http = NewClient(new TransportFallbackHandler(NewHandler(useProxy: true), NewHandler(useProxy: false)));

        // 微软登录：优先直连——Xbox / Minecraft 登录域名在国内本来就能直连，加速器代理反而常把它们中断；
        // 直连不通再退回系统代理。
        var authHttp = NewClient(new TransportFallbackHandler(NewHandler(useProxy: false), NewHandler(useProxy: true)));
        Instances = new InstanceService(Paths);
        Credentials = new SystemCredentialStore();
        Auth = new MicrosoftAuthProvider(authHttp, Settings.Current.MicrosoftClientId);
        Accounts = new AccountStore(Paths.AccountsFile, Credentials, Auth);
        Skins = new SkinService(Paths, Http, Accounts);
        Avatar = new AvatarService(Paths, Settings);
        Installs = new InstallService(Paths, Instances, Http, policy => new MojangApi(Http, policy), () => FilePolicy());
        Java = new JavaProvisioner(Paths, Http);
        Launcher = new LaunchService(Paths, Settings, Instances, Java);
        Community = new CommunityService(Http,
            () => new CurseForgeClient(Http, Settings.Current.CurseForgeApiKey), Paths);
        Modpacks = new ModpackInstallService(Installs, Instances, Paths, Http);
        Temurin = new TemurinDownloadService(Http);
        Terracotta = new TerracottaService(Paths, Http);
        Optimizer = new OptimizerService(Paths, Settings, Instances, Launcher, Community);
    }

    /// <summary>
    /// 临时目录里只放下载中的整合包、Forge 解压目录这类一次性文件，不会跨次使用。
    /// 同一份数据目录只会有一个启动器在跑（见 Program.cs 的互斥量），所以启动时可以放心清空，
    /// 否则中断的下载残片会一直占着硬盘。
    /// </summary>
    private static void CleanTemp(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir))
                try { File.Delete(f); } catch { /* 被占用的下次再清 */ }
            foreach (var d in Directory.GetDirectories(dir))
                try { Directory.Delete(d, recursive: true); } catch { /* 同上 */ }
        }
        catch { /* 清理失败不影响启动 */ }
    }

    public FetchSourcePolicy ManifestPolicy() => Settings.Current.VersionManifestSource switch
    {
        "官方" => FetchSourcePolicy.OfficialOnly,
        "镜像" => FetchSourcePolicy.MirrorOnly,
        "官方失败再镜像" => FetchSourcePolicy.OfficialThenMirror,
        _ => FetchSourcePolicy.Auto,
    };

    public FetchSourcePolicy FilePolicy() => Settings.Current.FileDownloadSource switch
    {
        "官方" => FetchSourcePolicy.OfficialOnly,
        "镜像" => FetchSourcePolicy.MirrorOnly,
        "官方失败再镜像" => FetchSourcePolicy.OfficialThenMirror,
        _ => FetchSourcePolicy.Auto,
    };
}
