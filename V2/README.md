# 小菜园启动器（CubeLauncher）· Apple 风格副本

> 本目录是 Apple（macOS / iOS）视觉风格的重做副本，原来的设计版本完整保留在上一级目录的 `CubeLauncher/`，两份互不影响。

小菜园启动器（项目代号 CubeLauncher）是一个**非官方**的 Minecraft：Java 版第三方启动器。

- 本项目与 Mojang、Microsoft、网易**没有任何隶属关系**。
- 仅使用官方公开接口（Mojang `piston-meta` / `piston-data`、Microsoft identity platform、Xbox Live、Minecraft Services、Modrinth Labrinth、CurseForge API）。
- **两种账号**：
  - **微软正版账号**：登录链路包含所有权校验（`entitlements/mcstore`），未拥有 Minecraft：Java 版的账号不能以正版身份启动。
  - **离线账号**：只需要起一个玩家名，用于单人游戏、局域网和一键联机；使用标准离线 UUID（`OfflinePlayer:<名字>`），
    **不会**向任何服务器伪造正版会话。离线账号能不能进某个服务器由服务器自己决定。
- 不提供外置登录、皮肤站或伪造正版会话的功能；不内置 CurseForge API Key（需要时在设置中填你自己的）。
- **请支持正版。** 离线账号是为了让没有网络验证条件的场景（单机、局域网、联机房间）也能用，不是用来绕过购买。
- 不复制 PCL2 的任何源码、文案、图标、主题图或自定义主页；仅参考其单窗口信息架构。
- 界面信息架构参考了开源的 [Axolotl 美西螈启动器](https://github.com/Mystic-Stars/Axolotl)（基于 Modrinth App，GPL-3.0）：
  左侧导航栏 + 主页 / 发现 / 实例库 / 实例详情 的划分。**没有复制它的任何源码、图标或素材**；
  视觉与交互是本项目自己的设计语言（见下）。若日后直接引入其代码，本项目需按 GPL-3.0 发布。

## 技术栈

- C# / .NET 8 + Avalonia UI 11（真原生桌面渲染，无浏览器内核）
- 四层架构：
  - **UI**（`CubeLauncher.App/Views, ViewModels`）：页面、绑定、进度
  - **Application**（`CubeLauncher.App/Services`）：安装任务、启动编排、设置合并、实例管理
  - **Core**（`CubeLauncher.Core`）：版本 json 合并、参数拼接、账户与微软登录链路、下载队列、社区资源客户端
  - **Platform**（`CubeLauncher.Platform`）：路径、进程优先级（仅 Windows）、Windows Credential Manager / macOS Keychain、Java 发现
- 所有网络与安装均异步，取消可中断当前任务；配置写入走临时文件 + 原子替换；refresh token 只进系统凭据库，不落地 json；日志会过滤 accessToken。

## 界面与设计语言

本副本采用 Apple（macOS / iOS）原生软件风格，设计语言仍然来自应用图标：

- **系统色板 + SF 字体栈**：浅色 `#FFFFFF / #F5F5F7`，深色 `#1C1C1E / #2C2C2E`；
  强调色用系统蓝 `#0071E3`（深色 `#0A84FF`），配一点低饱和腮红粉。
- **毛玻璃材质**：卡片与大组件用半透明叠加坡度高光的玻璃质感，边缘一圈更亮的发丝线，
  不做粗描边；深色主题下是一层提亮的半透明白，浅色下是压暗的白。
- **边缘折射光**：悬停时卡片亮起一圈 1px 亮环 + 一圈模糊外发光（`BoxShadow` 的模糊半径模拟
  高斯扩散），并轻微上浮放大，观感接近玻璃边缘把光折回来的效果；主按钮则是同色系的光晕。
- **平滑过渡**：按钮、卡片、标签的悬停反馈用 160–200ms 的颜色/阴影/位移过渡淡入淡出，
  不做瞬间变色；卡片悬停时轻微上浮 2px 并加深阴影。
- **App 图标式 squircle**：左侧导航选中态、账号与实例头像使用平滑的圆角方形路径**填充**，
  不再用描边“糊”圆角，所以边缘没有颗粒感；选中时图标变为强调色。
- **发丝边线 + 极克制阴影**：普通卡片 1px 边框、14–20px 圆角；对话框用 macOS sheet 质感的柔光阴影。
- **无装饰性色块**：去掉了旧版卡片角上的灰色装饰短条，靠材质与边线区分层次。
- **石墨外框 + 圆角内窗**：保留图标“深色外框 + 浅色内窗”的结构，内窗四角 26px；
  深色主题下只有内窗变暗，外框保持石墨色。
- 图标路径取自 Material Design Icons（Apache-2.0），配色与控件样式集中在 `Styles/Theme.axaml`。
- 图标路径取自 Material Design Icons（Apache-2.0），配色与控件样式集中在 `Styles/Theme.axaml`。

页面：**主页**（继续游戏 + 三个“一键”入口 + 最新内容）、**启动**（正版 / 离线两个标签，显示皮肤头像和昵称，
小图标依次是换皮肤、改离线昵称、切换账号；底部是“启动游戏”、版本选择、版本设置）、**下载**（整合包、Mod、资源包、光影包、数据包、原版游戏）、
**联机**、**我的游戏**（实例列表）、实例详情（内容管理：启用/停用/删除 Mod 与资源，日志，一键优化）、设置、
**更多**（帮助 / 关于 / 开源许可 / 日志目录的 2×2 图标网格 + 粉丝群与赞助卡片）；
账号在左下角头像里管理（添加微软账号 / 添加离线账号）。

**头像与皮肤**（设置 → 个性化）：
- 自定义头像：选一张图片（png/jpg/webp/bmp/gif，8 MB 内），左下角账号图标就换成它；可随时恢复默认。
- 导入皮肤：64×64 或 64×32 的 PNG（128 KB 内）。正版账号会上传到 Mojang，进游戏和别的启动器里也会变
  （Mojang 对更换皮肤有频率限制）；离线账号只保存在本机，用于启动器内显示，游戏里看到需要另装皮肤类 Mod（如 CustomSkinLoader）。
- 正版账号的皮肤从 Mojang 读取并缓存 6 小时。

交互原则：一个页面只做一件事，常用的事点一下就做完，高级选项默认折叠。

## 开箱即用

- **不用自己装 Java**：启动或安装 Forge/NeoForge 时，如果本机没有版本完全匹配的 Java（8 / 17 / 21 / 25 按游戏版本自动判断），
  会自动下载 Temurin JRE 到启动器自己的 `runtime/` 目录（不碰系统环境），下载源按 清华镜像 → 官方 → gh-proxy 依次尝试，
  文件必须通过 Adoptium 公布的 SHA-256。只需要下载一次。
- **第一次打开**：主页就有「一键安装最新版 Minecraft」；点「启动」时如果还没有账号，会直接弹出账号窗口，
  加完账号自动接着启动。
- **出问题不会闪退**：界面线程的异常会记到 `logs/crash-*.log` 并提示；同一份数据目录只能同时开一个启动器。
- **游戏日志**：完整输出保存在实例的 `logs/launcher-output.log`（与游戏自己的 `logs/latest.log` 分开，互不抢占）。

## 三个“一键”

- **一键联机**（`联机` 页）：创建房间 → 在游戏里「对局域网开放」→ 把邀请码发给朋友；朋友粘贴邀请码加入。
  不需要懂 IP、端口、内网穿透。底层使用开源项目 **[Terracotta（陶瓦联机）](https://github.com/burningtnt/Terracotta)**
  （AGPL-3.0，附带允许通过进程接口集成的例外条款；界面底部按其要求标注了版权信息）。
  我们只下载它**未修改**的官方发行包（固定 v0.4.2，每个平台固定 SHA-256，校验不过即删除），作为独立进程运行，
  通过它的本地 HTTP 接口创建/加入房间；关闭启动器时一并退出。首次使用需下载约 8 MB 组件。
  双方需使用相同的游戏版本（和 Mod）；网络较难直连时可能连不上。
- **一键优化**（主页 / 实例详情）：先分析电脑配置（内存、线程数 → 入门/主流/高配）和实例（Mod 数量），然后一次做三件事，
  每件事都可以单独取消勾选，**整体可撤销**：
  1. 内存与 JVM 参数：按 Mod 数量给内存（不盲目给满），启用 G1 低停顿参数集（Aikar flags 的稳妥子集）。
  2. 画面设置（`options.txt`，先备份）：只往“更省资源”的方向改，用户自己调得更低的保留，不会让画面变重。
  3. 性能 Mod（Modrinth，自动匹配游戏版本/加载器，含依赖）：Fabric/Quilt：Sodium、Lithium、FerriteCore、ModernFix、
     ImmediatelyFast、Entity Culling；Forge/NeoForge：Embeddium、FerriteCore、ModernFix、Entity Culling。
     已有 15 个以上 Mod 的实例（多半是整合包）默认不再加 Mod；原版没有加载器则只做前两项。
  撤销记录保存在实例目录的 `optimizer-undo.json`；若撤销前你又手动改过 `options.txt`，则不覆盖你的修改。
- **一键下载**（`下载` 页）：每个搜索结果右侧都有「下载」。整合包：确认后自动新建游戏版本并装好游戏、加载器和全部 Mod；
  Mod / 资源包 / 光影 / 数据包：装到页面上方「安装到」选中的游戏版本，自动挑选兼容的最新正式版并补齐必需依赖，
  没有兼容文件时会明确提示而不是乱装。「热门 / 最新发布 / 最近更新」一键切换；内容联网实时读取，回到页面超过 10 分钟会自动刷新。

## 目录布局

```
%APPDATA%/CubeLauncher/            （Windows）
~/Library/Application Support/CubeLauncher/  （macOS）
  config/settings.json  accounts.json
  meta/                 版本清单缓存
  libraries/  assets/
  versions/<实例 id>/
    instance.json  <id>.json  <id>.jar  natives/  logs/
    mods/ resourcepacks/ shaderpacks/ saves/ config/ datapacks/
```

## 编译与测试

```bash
dotnet build
dotnet test tests/CubeLauncher.Core.Tests
```

核心逻辑单元测试（70+ 例）覆盖：json 继承合并、规则过滤（os/arch/version/features）、
内存自动计算（系统余量、32 位上限 1536MB）、依赖解析（环/缺失检测）、
URL 镜像白名单（只重写已知官方主机）、Modrinth 兼容性挑选（仅 Mod 按加载器过滤；Quilt 接受 Fabric Mod）、
离线账号 UUID 与名字校验、性能优化的纯逻辑（档位判断、内存推荐、`options.txt` 合并、性能 Mod 判重）。

开发时想用一份全新的数据目录（不碰真实的 `%APPDATA%/CubeLauncher`），
启动前设置环境变量 `CUBELAUNCHER_DATA=<目录>` 即可。

## 存放位置与日志

- 设置 → 其他 → 下载：「游戏下载路径」把游戏版本、整合包、Mod、资源文件、自动下载的 Java 放到别的盘；
  「日志存放路径」更换启动器日志的位置。两者保存在数据目录下的 `location.json`。
  游戏下载路径**重新打开启动器后生效**，已有游戏不会自动搬，需要自己把旧位置的 `versions`、`libraries`、`assets`
  等文件夹复制过去；日志路径立即生效。设置和账号始终留在原数据目录。自定义位置所在的盘不在时，启动器回落到默认位置。
- 启动器运行日志：默认 `<数据目录>/logs/launcher.log`（超过 2 MB 轮转为 `launcher.old.log`），
  在 设置 → 日志 可查看、复制、打开文件夹、清理。记录启动、登录各步骤、安装与启动失败；不含令牌和启动命令行。

## 下载稳定性

- 每次读取下载数据都有 20 秒无响应超时：连不上或数据流停住时会换下一个候选地址（官方 / 镜像）重试，不会再一直卡住。
  `HttpClient.Timeout` 只覆盖到收到响应头，之前数据流中途停住会永远等下去。
- 进度每 0.5 秒刷新一次并显示整体速度；整合包安装失败或取消时，会删除新建的版本文件夹；启动时清空临时目录里的下载残片。

## Microsoft 登录的 Client ID

本仓库构建已在 `MicrosoftAuthProvider.DefaultClientId` 内置 CubeLauncher 的
Entra 公共客户端应用 ID（`600a2182-209a-4405-b1c6-0f6de48514e7`，
`signInAudience=PersonalMicrosoftAccount`、`acceptedAccessTokenVersion=2`、
回退公共客户端；设备码可申请 `XboxLive.signin + offline_access`，已实测可用）。
设置页仍可覆盖为发行方自己的应用 ID（注册步骤：应用注册 → 仅个人 Microsoft 账户 →
公共客户端流/回退公共客户端 → 复制客户端 ID）。

登录链路：device code → MSA token → Xbox Live → XSTS →
Minecraft Services(login_with_xbox) → entitlements 所有权检查 → profile(uuid/用户名)。
refresh token 进 Windows Credential Manager / macOS Keychain；启动前 accessToken
不足 5 分钟则刷新。

## 平台与打包

- Windows 10/11 x64：自包含单文件 exe（用户不需要装 .NET）：
  `dotnet publish src/CubeLauncher.App/CubeLauncher.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o artifacts/win-x64`
  （约 46 MB，双击即用）。`build/publish-windows.ps1` 额外生成 NSIS 安装包脚本。
- macOS 12+：`build/publish-macos.sh` 产出 `.app`（osx-arm64 优先，含 osx-x64）。
  **.app 需要本地签名后才能在他机稳定启动**（`codesign --deep -s -` 或使用开发者证书）；
  公证（notarization）是后续步骤，当前**未完成**。
- Apple Silicon 优先 arm64 Java；若只存在 x64 原生库场景请先在设置中指定 x64 JRE。

## 已实现 / 未完成清单

已实现：
- 主窗口四页导航（启动/下载/设置/更多）、设置原子读写、实例目录与隔离
- 原版下载（版本清单缓存、libraries/assets/sha1/断点续传/镜像回退）与启动
- 微软设备码登录、所有权检查、refresh 刷新；离线账号（自定义玩家名，标准离线 UUID）；
  断网时可用「上次验证的会话」启动（仅限本机已校验账号，锁定 uuid）
- 一键联机（Terracotta 集成）、一键优化、列表上一键下载（见上）
- Fabric / Quilt 一键安装与启动；Fabric API 赛后可选自动安装
- Modrinth 搜索（分类/排序/分页）、应用内详情页、一键安装到当前实例：
  详情页按实例游戏版本（Mod 还要加载器）标出兼容文件，默认选中最新兼容正式版，
  不兼容的文件置灰且无法安装；必选依赖递归安装（环/缺失报告），可选依赖弹窗询问后才安装
- CurseForge 搜索（用户自备 Key 时启用）
- NeoForge / Forge 1.13+ processor 安装（子进程执行、outputs 跳过、超时/非零退出判失败）
- 整合包一键安装：下载页 → 整合包 → 搜索 → 详情 → 「一键安装整合包」，自动创建新版本；
  也可导入本地 .mrpack。安装按 原版→加载器→文件→覆盖 分阶段、单进度条，取消/失败的版本不会出现在启动列表
- Java 自动准备（见上）；新版本（26.x，Java 25、natives 位于 classpath 的新格式）与 1.21.x 均已实机启动验证
- F12 临时显示被隐藏的页面（不写盘）

未完成 / 明确限制：
- CurseForge 来源目前只支持搜索与浏览；安装其文件、安装 CurseForge 格式整合包（manifest.json）**未实现**
  （整合包一键安装目前只支持 Modrinth 的 .mrpack）。
- Forge 1.12 及更早的旧安装格式：**不支持**（UI 会明确提示，不会假装成功）。
- macOS 公证未完成；M1 上个别老旧 MC 版本的原生库仅 x64，需要手动选 x64 JRE。
- 一键联机依赖第三方组件，防火墙/杀毒软件可能需要放行；Windows Defender 偶尔会误报，属已知情况。
- 一键优化的 JVM 参数（社区通用的 Aikar flags 子集）已在 Java 21 上实机启动验证；Java 8 / 17 / 25 未逐一验证，
  如果某个 Java 不认某个参数，撤销优化即可恢复。
- 未实机验证：微软登录弹窗、macOS、两台电脑之间的真实联机、Forge/NeoForge 安装、1.12 及更早的旧版本启动。
- “仅隔离存档”模式接受设置但默认不推荐；共享模式会显示 Mod 污染警告。
- 「启动后关闭到托盘」当前退化为最小化（托盘图标未实现，代码有标注）。
- 背景音乐播放、第三方自定义主页渲染未实现（主页支持空白/内置预设/本地文件选择，
  本地文件仅显示文件内容摘要，不执行任何嵌入脚本）。
- 背景图路径等少量设置项已持久化，UI 渲染消费待后续版本。

## 人工测试清单

发布前请逐项验证（建议 Windows 和 macOS 各走一遍全流程启动）：

| # | 场景 | 预期 |
|---|------|------|
| 1 | 无 Minecraft 所有权的微软账号登录 | 明确报错，不能进入启动 |
| 2 | 有所有权账号登录 → 安装并启动原版 | 成功进入主菜单 |
| 3 | 同上 → 安装 Fabric → 可选安装 Fabric API → 启动 | 成功 |
| 4 | 断网 + 有本机已校验账号 → 选择“用上次验证的会话启动” | 可启动，界面标明“离线会话，不保证服务器接受” |
| 5 | 添加离线账号（起个玩家名）→ 启动 | 可进入单人游戏；离线账号不会冒充正版去登录需要正版验证的服务器 |
| 6 | 建立两个“隔离全部”实例，各装不同 Mod | 两个实例的 mods 互不可见 |
| 7 | 设置内存 6144MB + 自定义窗口标题 → 启动 | 进程命令行可见 `-Xmx6144m` 与标题参数 |
| 8 | 安装中途点取消 | 实例不在可启动列表中（InstallComplete=false），重安装无残留错误 |
| 9 | 触发一次崩溃 | 实例 logs/launcher-output.log 存在（游戏自己的 logs/latest.log 不受影响），UI 显示退出码与最后 200 行 |
| 10 | Windows 走通原版启动；macOS 走通原版启动 | 两者成功；走不通的项已在本清单标未完成 |
| 11 | CurseForge 未填 Key | CF 源明确提示去设置页，不崩溃 |
| 12 | Modrinth 装包含可选依赖的 Mod | 必选依赖自动安装，可选依赖只提示不安装 |
| 13 | Fabric 安装 1.12 Forge | 显示“暂不支持该旧安装格式” |
| 14 | 断点续传：下载大文件中断后重试 | 从 .part 续传或重新校验后覆盖，sha1 失败不入库 |
| 15 | 隐私：检查 settings.json / 日志 | 无 accessToken、refresh token、密码明文 |
| 16 | 联机：A 创建房间并在游戏里对局域网开放，B 粘贴邀请码加入 | B 的「多人游戏」里出现 A 的世界，可进入 |
| 17 | 联机：邀请码粘错一位 | 提示“邀请码不对”，不崩溃 |
| 18 | 一键优化 → 撤销 | mods / options.txt / 内存与参数都恢复到优化前 |
| 19 | 列表上点「下载」装 Mod 到与其不兼容的实例 | 明确提示没有兼容文件，不安装 |

## 法律声明

Minecraft 是 Mojang Synergies AB 的商标。本项目为独立开发的开源工具，
未获 Mojang 或 Microsoft 认可或背书。使用本启动器进行游戏需要遵守
《Minecraft 最终用户许可协议》并持有正版账号。
