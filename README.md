# AwaDesk

轻量、高颜值的 Windows 桌面歌词与可扩展悬浮卡片平台，基于 **C# (.NET 10) 原生宿主 + 共享 WebView2 + React / TypeScript / Vite** 构建。

## 下载与安装

- **Windows 用户**：在 [Releases](https://github.com/29840awa-dev/AwaDesk/releases) 的 Assets 中选择 `AwaDesk-<版本标签>-win-x64-Setup.exe`。如果没有这个附件，说明该版本未提供安装包；`Source code` 是源码，请参考下方的[本地构建](#本地构建)。
- **智能助手 / Agent**：请先阅读 [AGENTS.md](AGENTS.md)，其中说明如何选择和校验下载文件、理解项目结构及排查启动问题。

安装包适用于 Windows 10（19041）及以上的 x64 电脑，已包含 .NET 桌面运行时，仍需 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。可用 `Get-FileHash -Algorithm SHA256` 核对同名 `.sha256` 文件中的摘要。双击安装后，从开始菜单打开 AwaDesk。

## 核心亮点

- **酷我 + Spotify SMTC 双引擎与实时拖拽同步**：自动感知酷我音乐与 Spotify（Windows SMTC）播放状态、曲目信息与高精度时间轴，进度拖拽实时跟手同步。
- **Apple Music 风格逐字弹簧歌词**：多源逐字歌词（网易云 / QQ 音乐 / 酷狗）并行抓取与本地缓存，支持逐字卡拉 OK 扫光、弹簧物理滚动、非当前行景深模糊、双语翻译、间奏呼吸三点及单曲时间偏移微调。
- **6 块复古哑光 Bento 卡片 + 17 频段真实 WASAPI FFT 声浪**：克制高级的曜石黑哑光 Bento 卡片视觉，融合专辑封面动态取色与基于 NAudio WASAPI 环回采集的 17 频段真实频谱声浪。
- **蓝牙耳机电量与系统只读音量**：通过底层 `cfgmgr32` 毫秒级直读蓝牙设备电量（`BTHENUM` / `BTHLE`），结合 CoreAudio 实时展示当前音频输出设备、只读音量百分比与静音状态。
- **背景明暗自动变色与全屏隐藏**：后台线程 7 点屏幕亮度迟滞采样，300 ms 平滑切换深色/浅色歌词文字；全屏视频或游戏时自动隐藏顶部卡片仅保留歌词，支持 60 FPS 鼠标悬停淡出穿透与全局热键控制。
- **可扩展组件底座**：后端提供 `IMusicProvider`、`ISensorPlugin`、`SensorBus` 与 `IpcBridge`，前端提供 `WidgetRegistry`，便于持续扩展新的桌面悬浮组件。

## 项目结构

```text
AwaDesk/
├── AGENTS.md                       # 下载校验、代码导航与排查指南
├── installer/AwaDesk.iss           # Windows x64 安装包配置
├── host/                           # C# (.NET 10) 原生宿主（WPF + WinForms 托盘 + WebView2）
│   ├── Assets/awadesk.ico          # 多尺寸应用与托盘图标
│   ├── Core/                       # 应用控制器、配置持久化、全局热键、IPC 桥接
│   ├── Music/                      # 酷我 + Spotify SMTC 音乐引擎、封面缓存、多源逐字歌词
│   ├── Sensors/                    # 屏幕亮度、WASAPI FFT 音频、蓝牙耳机电量传感器
│   └── Windowing/                  # 共享 WebView2Environment、无边框透明置顶窗体管理
├── frontend/                       # React 19 + TypeScript + Vite + Tailwind CSS v4 前端组件
│   └── src/
│       ├── bridge/                 # Host <-> WebView2 IPC 通信与类型定义
│       ├── registry/               # 悬浮组件注册表
│       └── widgets/                # 桌面歌词 (/lyric) 与顶部 Bento 卡片 (/song)
└── build.ps1                       # 一键前后端类型检查、打包与宿主编译脚本
```

## 本地构建

### 环境要求

- Windows 10 / 11（已安装 WebView2 Runtime）
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js](https://nodejs.org/)（20.19+ 的 20.x，或 22.12 及以上）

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

# 发布为独立输出目录到 dist/AwaDesk
./build.ps1 -Publish
```

构建完成后，可执行文件位于：

```text
host\bin\Release\net10.0-windows10.0.19041.0\AwaDesk.exe
```

### 制作 Windows x64 安装包

完成上面的依赖还原后，将 [Inno Setup 6](https://jrsoftware.org/isinfo.php) 的 `ISCC.exe` 所在目录加入 `PATH`（已测试 6.7.3），然后在仓库根目录执行：

```powershell
./build.ps1 -Installer
```

该命令完整构建前端和自包含的 Release 宿主，在 `dist/` 生成 `AwaDesk-v1.00-win-x64-Setup.exe` 与同名 `.exe.sha256` 校验文件。发布时将这两个文件一起上传至对应标签的 Release。

## 常用交互与快捷键

- `Ctrl + Alt + H` / 双击系统托盘图标：切换隐藏/显示顶部 Bento 卡片（仅保留桌面歌词）
- `Ctrl + Alt + [` / `Ctrl + Alt + ]`：当前歌曲歌词偏移 `-200 ms` / `+200 ms`
- 按住 `Alt` 拖动顶部卡片：临时解锁并自由微调位置
- 系统托盘右键菜单：切换组件显隐、音频输出设备、歌词颜色模式、偏移微调、重新抓取歌词与坐标重置
