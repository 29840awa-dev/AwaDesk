# AwaDesk 智能助手指南

## 用户只想下载或安装时

1. 先确认系统和架构。这里的安装包面向 Windows 10（19041）及以上的 x64 电脑，需要 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)，无需另装 .NET、Node.js 或开发工具。
2. 查看[上游 Releases](https://github.com/29840awa-dev/AwaDesk/releases) 的正式版附件。没有指定版本时可查询 [latest API](https://api.github.com/repos/29840awa-dev/AwaDesk/releases/latest)；指定版本时按原始标签查找（如 `v1.00`，不要改写为 `v1.0.0`）。
3. 从实际的 `assets` 选择 `AwaDesk-<标签>-win-x64-Setup.exe`，用 `browser_download_url` 下载。若未发布或缺少对应附件，明确告知用户，不把 GitHub 自动生成的 Source code 压缩包当作安装包。用户同意后再从源码编译。
4. 比对附件大小和 `Get-FileHash -Algorithm SHA256` 的结果，参考 GitHub 的 `digest` 或同名 `.exe.sha256`。摘要不符时停止；没有摘要时说明无法验证。不要覆盖已有文件或把“下载”当成“运行”授权。

安装包默认安装到 `%LOCALAPPDATA%\Programs\AwaDesk`，从开始菜单启动。更新前从托盘选择“退出 AwaDesk”。卸载用 Windows 的“已安装的应用”；不要顺带删除 `%LOCALAPPDATA%\AwaDesk` 下的用户数据。

## 从哪里读代码

| 要理解的行为 | 从这里开始 |
| --- | --- |
| 启动、单实例、托盘和热键 | [Program.cs](host/Program.cs) 创建应用，[AppController.cs](host/Core/AppController.cs) 注册窗口、传感器和命令。 |
| 音乐与歌词 | [CompositeMusicProvider](host/Music/CompositeMusicProvider.cs) 汇合酷我与 Spotify SMTC，[MusicCoordinator](host/Music/MusicCoordinator.cs) 协调状态；[LyricService](host/Music/Lyrics/LyricService.cs) 处理多源歌词与缓存。 |
| 亮度、音频和耳机电量 | [Sensors](host/Sensors/) 中的插件通过 [SensorBus](host/Sensors/SensorBus.cs) 向界面发布状态。 |
| 窗口和消息 | [WindowManager](host/Windowing/WindowManager.cs) 共享 WebView2 环境；[WidgetWindow](host/Windowing/WidgetWindow.cs) 加载本地页面。[IpcBridge](host/Core/IpcBridge.cs) 与 [前端桥接](frontend/src/bridge/) 两端的消息类型和字段需同步。 |
| 卡片和路由 | [App.tsx](frontend/src/App.tsx) 根据 `#/lyric` 或 `#/song` 选择 [组件注册表](frontend/src/registry/widgetRegistry.ts) 中的组件；新增卡片时同步宿主的 `RegisterWidget`、路由和订阅主题。 |

## 构建与排查

- 在 Windows 上按 [README 的本地构建步骤](README.md#本地构建) 还原依赖。默认 `./build.ps1` 先运行 TypeScript 检查和 Vite，再编译宿主。改了前端不要用 `-SkipFrontend`。
- `./build.ps1 -Publish` 输出依赖 .NET 10 Desktop Runtime 的目录版。交付完整的 `dist/AwaDesk/`，不要只复制 EXE。`./build.ps1 -Installer` 则生成自带运行时的安装包和校验文件。
- 空白窗口：检查 WebView2 和发布目录的 `wwwroot/index.html`、`wwwroot/assets/`。构建产物来自 [Vite 配置](frontend/vite.config.ts)，不要手改 `host/wwwroot`。
- 无窗口时先检查托盘和已有进程；启动异常查看 `%LOCALAPPDATA%\AwaDesk\logs\crash.log`。[ConfigStore](host/Core/ConfigStore.cs) 管理 `config.json`。排查时先备份设置，分享日志前去除个人信息。
