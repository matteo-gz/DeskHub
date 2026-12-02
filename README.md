# DeskHub ◈

一款与 **DeskTimer**、**PinNote** 同系打造的**极致轻量 Windows 原生软件生态工具箱、订阅与热更新中心**（类似百 KB 级的 JetBrains Toolbox）。

基于纯原生 **C# + WPF + Win32 API** 构建，**零第三方库依赖**，生成的独立单文件 `DeskHub.exe` 仅 **`~90 KB`**，收起到系统托盘时静置 CPU 严格 **`0.0%`**。

---

## ✨ 核心特性

- **预置官方生态 + 无限扩展订阅机制**：
  - 默认内置 **[DeskTimer](https://github.com/matteo-gz/DeskTimer)**（桌面倒计时与闹钟）与 **[PinNote](https://github.com/matteo-gz/PinNote)**（系统级强置顶便签与清单）。
  - **一键扩展新软件**：后续开发更多软件时，只需在仓库根目录的 [`catalog.json`](catalog.json) 追加一个软件节点即可向所有客户端同步推送；用户也可在面板点击 **`+ 订阅`** 手动输入任意 `owner/repo` 订阅第三方或个人新仓库。
- **工业级安全下载、SHA256 严格校验与无感热更新**：
  - 自动拉取 GitHub Releases 最新 `*-win.zip` 与 `SHA256SUMS.txt` 清单，在独立 `.staging` 隔离目录解压并**逐字节比对 EXE 的 SHA256 哈希值**（不匹配立即拦截并清理）。
  - **进程平滑热替换**：更新时自动检测旧版程序是否在运行，先优雅关闭释放文件锁、采用 `.old` 备份原子替换新版 EXE，若更新前正在运行则自动重新拉起，且**完整保留用户在 `%LOCALAPPDATA%` 或 `data\` 下的笔记与定时数据**。
- **灵活的分软件订阅策略与常驻轮询**：
  - 支持对每款软件单独配置：**`订阅 · 后台静默自动更新`**、**`订阅 · 仅新版本弹窗提醒`** 或 **`仅手动管理`**。
  - 支持 `每 30 分钟 / 2 小时 / 6 小时` 定时轮询及开机静默启动至系统托盘（`--minimized`）。
- **统一桌面启动台与快捷方式管理**：
  - 在主面板或右键右下角托盘图标，即可一键启动/停止已装软件、实时查看 **`● 运行中`** 状态、生成桌面/开始菜单快捷方式、打开安装目录或安全卸载。
- **双色冻结画刷主题 + 纯便携模式 + 镜像加速支持**：
  - 支持 **`🌙 极夜深空`** 与 **`☀ 清爽浅白`** 两套零分配主题切换。
  - 支持 `portable.flag` 纯便携模式（连同子软件一起装进 U 盘随身携带），并支持配置可选 GitHub Release 下载加速镜像前缀与 Token。

---

## 🚀 零依赖一键编译

Windows 10 / 11 自带所需原生编译器，**无需安装 Visual Studio 或额外 SDK**，在 PowerShell 执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

约 1 秒即可在 `dist\DeskHub.exe` 生成成品。

---

## 🌱 如何向生态添加更多软件？

只需在 [`catalog.json`](catalog.json) 的 `apps` 数组中新增一项并提交推送即可：

```json
{
  "id": "your-new-app",
  "name": "YourNewApp",
  "tagline": "一句话介绍新工具的核心用途",
  "category": "效率工具",
  "repo": "matteo-gz/YourNewApp",
  "exeName": "YourNewApp.exe",
  "iconSymbol": "⚡",
  "accentHex": "#10B981",
  "supportsPortableFlag": true,
  "official": true
}
```

新软件仓库发版时遵循与 `DeskTimer` / `PinNote` 相同的标准 Release 产物（`*-win.zip` + 可选 `SHA256SUMS.txt`），`DeskHub` 即可自动完成版本检测、SHA256 校验、安装与热升级！

浏览器扩展使用 `"kind": "web"`。官方扩展 **书签栏管家** 会随 DeskHub 一起打包。在面板点 **打开安装页** 后，DeskHub 会在 `127.0.0.1` 上打开一个安装网页。页面上点 **安装到 Chrome** 或 **安装到 Edge**，扩展就会装进对应浏览器。如果那个浏览器当时开着，会先关掉再打开，原来的网页会尽量恢复。这个服务只监听本机，不对外网开放。

```json
{
  "id": "chrome-bookmark-manager",
  "name": "书签栏管家",
  "tagline": "Chrome / Edge 书签栏可视化管理",
  "category": "浏览器扩展",
  "kind": "web",
  "repo": "matteo-gz/chrome-bookmark-manager",
  "localDir": "extensions/chrome-bookmark-manager",
  "iconSymbol": "🔖",
  "accentHex": "#7C3AED",
  "supportsPortableFlag": false,
  "official": true
}
```
