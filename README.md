# AwaDesk

[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](./LICENSE)
[![Version](https://img.shields.io/badge/Version-v1.2.0-e0a458.svg)](https://github.com/29840awa-dev/AwaDesk/releases/tag/v1.2.0)

轻量、高颜值的 Windows 桌面歌词与灵动岛悬浮组件平台，基于 **C# (.NET 10) 原生宿主 + 共享 WebView2 + React / TypeScript / Vite** 构建。

## 下载与安装

前往 [GitHub Releases](https://github.com/29840awa-dev/AwaDesk/releases) 的 Assets 下载对应版本的正式产物（`Source code` 为源码压缩包，非可直接运行的程序）：

- **安装包版（推荐）**：`AwaDesk-v<版本>-win-x64-Setup.exe` — 已内置 .NET 10 桌面运行时，仅需 Windows 10（19041）及以上 x64 系统与 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)，默认安装至 `%LocalAppData%\Programs\AwaDesk`（无需管理员权限），附带开始菜单入口与标准卸载程序。
- **便携压缩包版**：`AwaDesk-v<版本>-win-x64.zip` — 解压后直接运行 `AwaDesk.exe`（需已安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) 与 WebView2 Runtime）。
- **校验下载文件**：可对比同名 `.sha256` 文件或 Release 页面的摘要值：
  ```powershell
  Get-FileHash -Algorithm SHA256 .\AwaDesk-v1.2.0-win-x64-Setup.exe
  ```

## 核心亮点

- **通用多播放器引擎（Windows SMTC + 酷我兼容 + 可选网页音乐）**：
  - 原生识别 **网易云音乐、QQ 音乐、酷狗音乐、酷我音乐、汽水音乐、Spotify、Apple Music、洛雪音乐（LX Music）、YesPlayMusic、MusicFree、Foobar2000、AIMP、MusicBee、TIDAL、Qobuz、Cider、HyPlayer、Salt Player** 等主流播放器，谁在播放自动无缝接管。
  - 支持在设置中心按需开启 **浏览器网页音乐兼容**（Chrome / Edge / Firefox / Brave / Arc / Opera / Vivaldi 等），同时严格屏蔽微信、QQ、钉钉、PotPlayer、VLC 等非音乐软件会话。
  - 保留老版酷我音乐（`kwmusic.exe`）后台窗口与 CoreAudio 音频会话自动识别引擎，开箱即用。
- **顶部灵动岛（Dynamic Island）与常驻 Bento 双形态**：
  - **顶部灵动岛**：提供**舒展 / 紧凑**双版型与专辑封面动态融合材质；支持悬浮与刘海停靠风格、多显示器切换、左/中/右顶部停靠预设、**顶边防误触触发**以及从**设置页拖拽图标直放桌面任意位置**的自由定位。
  - **深度交互能力**：内置切歌/播放暂停控制、**进度条悬停预览与拖拽跳转**（播放器不支持 seek 时给出清晰反馈）、**系统音量滚轮/滑块与静音交互**、切歌/音量/蓝牙耳机电量气泡通知，以及**快捷锁定/解锁桌面歌词**。
  - **常驻 Bento 卡片**：支持曜石黑 / 复古哑光 / Apple 透感三种卡片材质，融合专辑封面动态取色、实时蓝牙耳机电量（底层 `cfgmgr32` 毫秒级读取 `BTHENUM` / `BTHLE`）与基于 NAudio WASAPI 环回采集的 **17 频段真实 FFT 声浪**。
- **Apple Music 风格逐字桌面歌词**：
  - **多源并行竞速**：集成网易云（YRC）、酷狗（KRC）、QQ 音乐（QRC/LRC）与 LRCLIB 海外母带库，内置繁简归一化、跨时长母带对齐与翻唱/伴奏版本过滤，结果持久化到本地缓存。
  - **丰富排版与动效**：支持**横排 / 竖排**双布局、**中文翻译 / 罗马音音译 / 双副行**自由切换、逐字卡拉 OK 扫光、弹簧物理滚动、非当前行景深模糊、间奏呼吸三点、上下边缘渐隐以及单曲/全局时间轴偏移微调。
  - **个性化预设与字体**：内置多套精选风格预设，支持保存最多 8 套自定义预设与**本地字体文件导入**（`.ttf` / `.otf` / `.woff2` / `.woff`）。
  - **背景明暗自适应与全屏避让**：后台线程 9 点屏幕亮度迟滞采样，平滑切换浅色/深色歌词文字；支持全屏游戏/视频时自动隐藏顶部卡片或同步隐藏歌词，支持锁定穿透与默认屏幕自适应定位（兼容 1080p / 2K / 4K 与多屏工作区）。
- **可视化设置中心与首次启动引导**：
  - 内置 3 步首次启动欢迎向导，快速选定顶部形态、歌词风格预设与双语阅读习惯。
  - 提供卡片与布局、歌词外观、词源与时间轴（含 SMTC 活跃会话实时排查）、音频与系统四大模块，所有改动即时生效并写入本地 `config.json`。
- **可扩展组件底座**：后端提供 `IMusicProvider`、`ILyricSource`、`ISensorPlugin`、`SensorBus` 与 `IpcBridge`，前端提供 `WidgetRegistry`，便于持续扩展新的桌面悬浮组件。

## 项目结构

```text
AwaDesk/
├── host/                           # C# (.NET 10) 原生宿主（WPF + WinForms 托盘 + WebView2）
│   ├── Assets/awadesk.ico          # 多尺寸应用与托盘图标
│   ├── Core/                       # 应用控制器、配置持久化、自定义字体管理、全局热键、IPC 桥接
│   ├── Music/                      # 通用 SMTC + 酷我多播放器引擎、封面缓存、多源逐字歌词与解析
│   ├── Sensors/                    # 屏幕亮度、WASAPI FFT 音频与音量控制、蓝牙耳机电量传感器
│   └── Windowing/                  # 共享 WebView2Environment、无边框透明置顶窗体、灵动岛命中与定位
├── frontend/                       # React 19 + TypeScript + Vite + Tailwind CSS v4 前端
│   └── src/
│       ├── bridge/                 # Host <-> WebView2 IPC 通信、自定义字体加载、播放器元数据
│       ├── registry/               # 悬浮组件注册表
│       ├── settings/               # 可视化设置中心（卡片/歌词/词源/系统）与首次启动向导
│       └── widgets/                # 桌面歌词 (/lyric)、顶部 Bento 卡片 (/song) 与顶部灵动岛 (/island)
├── installer/                      # Inno Setup 6 Windows x64 安装包配置 (AwaDesk.iss)
└── build.ps1                       # 一键前后端类型检查、打包、发布与安装包构建脚本
```

## 本地构建

### 环境要求

- Windows 10 / 11（已安装 WebView2 Runtime）
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js](https://nodejs.org/)（`20.19+` 或 `22.12+`，满足 Vite 8 要求）

### 构建命令

首次构建前安装前端依赖并还原宿主包：

```powershell
cd frontend
npm ci
cd ..
dotnet restore host/AwaDesk.csproj
```

执行一键完整构建（前端 TypeScript 校验 + Vite 打包到 `host/wwwroot` + 编译 C# Release 宿主）：

```powershell
./build.ps1
```

常用构建参数：

```powershell
# 仅重新编译 C# 宿主（跳过前端构建）
./build.ps1 -SkipFrontend

# 发布为独立输出目录到 dist/AwaDesk（依赖本机 .NET 10 Desktop Runtime）
./build.ps1 -Publish

# 构建自包含 Windows x64 安装包（需安装 Inno Setup 6，输出 Setup.exe 与 .sha256）
./build.ps1 -Installer
```

### 制作 Windows x64 安装包

安装 [Inno Setup 6](https://jrsoftware.org/isinfo.php)（脚本会自动检测 `PATH` 及默认安装路径中的 `ISCC.exe`），在仓库根目录执行：

```powershell
./build.ps1 -Installer
```

该命令会自动从 `host/AwaDesk.csproj` 读取版本号，完整构建前端与自带 .NET 10 运行时的自包含 Release 宿主，并在 `dist/` 下生成 `AwaDesk-v<版本>-win-x64-Setup.exe` 及其 `.exe.sha256` 校验文件。

构建完成后，可执行文件位于：

```text
host\bin\Release\net10.0-windows10.0.19041.0\AwaDesk.exe
```

## 常用交互与快捷键

- **左键双击系统托盘图标**：打开可视化设置中心
- `Ctrl + Alt + H`：切换隐藏 / 显示顶部卡片 / 灵动岛（保留桌面歌词）
- `Ctrl + Alt + [` / `Ctrl + Alt + ]`：当前歌曲歌词偏移 `-200 ms` / `+200 ms`
- **按住 `Alt` + 鼠标拖动**：在锁定状态下临时拖动顶部卡片 / 灵动岛位置
- **系统托盘右键菜单**：快速打开设置中心、切换常驻 Bento / 顶部灵动岛形态、开关组件、切换音频监听设备、切换歌词颜色/副歌词模式、微调时间偏移、重抓歌词与重置默认坐标

## 🤖 AI 辅助二开（For AI Agents）

想基于 AwaDesk 适配更多音乐播放器、接入新的歌词源/系统传感器，或扩展自定义桌面悬浮卡片？  
请直接让你的 AI 编程助手先阅读根目录的 **[AGENTS.md](./AGENTS.md)**。  
文档浓缩了项目的双层架构、四大扩展契约（`IMusicProvider` / `ILyricSource` / `ISensorPlugin` / `WidgetRegistry`）、WebView2 与 CoreAudio 底层避坑红线以及构建验证命令，可直接用于引导高质量二次开发。

## 致谢与免责声明

- 视觉与交互设计灵感致敬 Apple Music 歌词、Dynamic Island 与 Bento 桌面美学（*Inspired by Apple Music & Now Playing*）。
- 歌词文本与专辑封面均由客户端实时获取自公开网络接口，仅缓存于用户本地用于个人展示，相关内容版权归原权利人所有。
- 本项目仅作个人学习、技术研究与桌面美化交流使用，请勿用于商业用途或侵犯第三方合法权益。

## 开源协议

本项目基于 **GNU General Public License v3.0 (GPL-3.0)** 协议开源，详情请参阅 [LICENSE](./LICENSE)。
