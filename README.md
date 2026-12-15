# 小菜园启动器（CubeLauncher）

> 新手也能直接玩的 Minecraft：Java 版第三方启动器。
> 不用配 Java、不用懂 Forge 和 Fabric 的区别、不用查 IP——点下去就能进游戏。

**非官方项目**，与 Mojang、Microsoft、网易没有任何隶属关系。

![主页](docs/screenshots/home.png)

---

## 这个启动器能做什么

- **一键安装最新版 Minecraft**：自动挑 Java、自动补全依赖，装完直接能点启动。
- **一键安装整合包**：从 Modrinth 选个整合包，点一下装好，Mod 和配置一并处理。
- **一键联机**：开个房间把邀请码发给朋友，对方粘贴就进来了。不用端口映射，不用内网穿透。
- **一键优化**：给游戏分配更合理的内存和 JVM 参数，减少卡顿，随时可撤销。
- **下载中心**：整合包 / Mod / 资源包 / 光影 / 数据包 / 原版游戏，分类清楚，自动挑兼容版本。
- **两种账号**：
  - **微软正版**：走官方登录链路，含所有权校验，没买游戏不能以正版身份启动。
  - **离线**：起个玩家名就能进单人、局域网和联机房间。不伪造正版会话，能不能进某个服务器由服务器自己决定。
- **多游戏目录**：已经有一份 `.minecraft` 的，直接添加进来继续用，不用重下。
- **国内网络优化**：下载域名走 DoH 解析、Modrinth 官方接口与国内镜像竞速、镜像源可切换。

| 下载 | 联机 |
|---|---|
| ![下载](docs/screenshots/download.png) | ![联机](docs/screenshots/multiplayer.png) |

---

## 两个版本

仓库里放了两个完整版本，各自独立，可以分别构建：

| 目录 | 版本 | 说明 |
|---|---|---|
| [`V1/`](V1/) | **V1** | 初版，深色卡片式界面 |
| [`V2/`](V2/) | **V2** | 当前版本，重新设计的 macOS / iOS 风格界面：毛玻璃材质、边缘折射光、弹性滚动、即时切换的下载标签页 |

两个版本共用同一套核心逻辑（`CubeLauncher.Core` / `CubeLauncher.Platform`），区别主要在界面层。
想改界面看 V2，想读最简单的实现看 V1。

![更多](docs/screenshots/more.png)

---

## 技术栈

- **C# / .NET 8 + Avalonia UI 11** — 真原生渲染，没有浏览器内核，Windows / macOS / Linux 都能跑
- **四层架构**：

  | 层 | 项目 | 职责 |
  |---|---|---|
  | UI | `CubeLauncher.App/Views` · `ViewModels` | 页面、数据绑定、动画与主题 |
  | Application | `CubeLauncher.App/Services` | 安装任务、启动编排、设置合并、实例管理 |
  | Core | `CubeLauncher.Core` | 版本 JSON 合并、参数拼接、微软登录链路、下载队列、社区资源客户端 |
  | Platform | `CubeLauncher.Platform` | 路径、进程优先级、系统凭据库（Windows Credential Manager / macOS Keychain）、Java 发现 |

- 网络与安装全部异步，取消可中断当前任务
- 配置文件写临时文件再原子替换，避免写到一半断电把配置写坏
- refresh token 只进系统凭据库，不落地 JSON；日志会过滤 accessToken
- 下载域名走 DoH 解析并落盘缓存，重启不用重新查

---

## 自己构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```bash
# 调试运行
dotnet run --project V2/src/CubeLauncher.App/CubeLauncher.App.csproj

# 跑测试
dotnet test V2/tests/CubeLauncher.Core.Tests/CubeLauncher.Core.Tests.csproj

# 发布成单文件（Windows x64）
dotnet publish V2/src/CubeLauncher.App/CubeLauncher.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -o publish
```

V1 把上面命令里的 `V2` 换成 `V1` 即可。

---

## 参与贡献

欢迎提 Issue、提 PR、fork 自己改。这个项目本来就是一个人慢慢写出来的，
任何形式的参与都很欢迎——包括把界面重做一遍、把某个模块整个换掉。

- 提交信息请用 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/)：`feat:` / `fix:` / `refactor:` / `docs:` / `chore:`
- 代码风格偏好函数式写法：纯函数、不可变数据、组合优于继承，避免共享可变状态
- 改核心逻辑请带上测试

---

## 开源许可

本仓库以 **Apache License 2.0** 授权，全文见 [LICENSE](LICENSE)。
第三方组件的许可见 [NOTICE](NOTICE)。

简单说：

- ✅ 可以随便用、改、商用、闭源分发
- ✅ 可以二次开源，可以不公开你的修改
- ✅ 附带专利授权，对使用者更友好
- ⚠️ 保留版权声明和 NOTICE 文件
- ⚠️ **不授予商标权**：请勿直接使用"小菜园启动器"这一名称和项目 Logo，fork 时换个自己的名字

### 关于联机功能的许可

一键联机使用开源项目 [Terracotta（陶瓦联机）](https://github.com/burningtnt/Terracotta)，它采用 AGPL-3.0。

本启动器**不打包、不修改** Terracotta：首次使用时从官方发行地址下载未经修改的发行包，
以独立进程启动，两者只通过本地进程间接口通信。因此它不是本作品的一部分，
AGPL-3.0 不会传导到本仓库的代码上。如果你要修改 Terracotta 本身，请遵守它的 AGPL-3.0。

---

## 免责声明

- 本项目仅供学习交流，请支持正版。
- 离线账号是为了让没有网络验证条件的场景（单机、局域网、联机房间）也能用，**不是用来绕过购买**。
- 不提供外置登录、皮肤站或伪造正版会话的功能；不内置 CurseForge API Key（需要时在设置里填你自己的）。
- 不复制 PCL2 的任何源码、文案、图标、主题图或自定义主页；界面信息架构参考了开源的
  [Axolotl 美西螈启动器](https://github.com/Mystic-Stars/Axolotl)，**没有复制它的任何源码、图标或素材**。
