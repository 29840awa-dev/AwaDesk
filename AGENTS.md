# AGENTS.md — AwaDesk 开发与扩展指南

本文档面向参与 **AwaDesk** 二次开发（适配新播放器、新增歌词源、扩展系统传感器、新增桌面悬浮卡片、调优歌词动效）的 AI 编程助手与开发者，提供核心架构、扩展契约与底层避坑红线。

---

## 1. 架构总览

AwaDesk 采用 **原生宿主 + 共享 WebView2 + 现代前端组件** 的轻量化双层架构：

- **原生宿主（`host/`）**：C# / .NET 10（目标框架 `net10.0-windows10.0.19041.0`），基于 WPF 应用生命周期 + WinForms 系统托盘 + 原生 Win32 透明悬浮窗。
- **共享 WebView2 渲染底座（`host/Windowing/`）**：所有悬浮卡片共享同一个 `CoreWebView2Environment`，通过虚拟域名映射实现**零本地端口**加载：
  - `awadesk.local` → 映射至前端打包输出目录 `host/wwwroot/`
  - `awadesk-cache.local` → 映射至本地运行时封面/缓存目录
- **前端界面（`frontend/`）**：React 19 + TypeScript + Vite + Tailwind CSS v4，编译产物输出到 `host/wwwroot/`。
- **双向通信（`host/Core/IpcBridge.cs` & `frontend/src/bridge/`）**：基于 Topic 的发布/订阅模型（支持 Sticky 粘性状态重放），按卡片声明的 `SubscribedTopics` 精准推送，避免无效广播。

---

## 2. 四大扩展契约（二开优先走扩展口，勿破坏核心）

进行功能扩展时，应优先实现既有抽象接口并按规范注册，尽量避免侵入 `MusicCoordinator`、`WindowManager`、`IpcBridge` 等核心调度代码。

| 扩展方向 | 需实现的契约 / 入口 | 注册位置 |
| --- | --- | --- |
| **新增音乐播放器** | 实现 `host/Music/IMusicProvider.cs`（`Id`、`TryPoll(out PlaybackSnapshot)`） | 接入 `host/Music/CompositeMusicProvider.cs` |
| **新增歌词源** | 实现 `host/Music/Lyrics/ILyricSource.cs`（`Name`、`FetchAsync(...)`） | 注册进 `host/Music/Lyrics/LyricService.cs`（必要时在 `ConfigStore` 的 `LyricSourcePriority` 中调整优先级） |
| **新增系统传感器** | 实现 `host/Sensors/ISensorPlugin.cs`（`Topic`、`Interval`、`IsSticky`、`Sample()`） | 在 `host/Core/AppController.cs` 中注册进 `host/Sensors/SensorBus.cs` |
| **新增前端悬浮卡片** | 在 `frontend/src/widgets/` 实现组件并在 `frontend/src/registry/widgetRegistry.ts` 注册路由与 `subscribedTopics` | 在 `host/Core/AppController.cs`（`_windowManager.RegisterWidget(...)`）与 `host/Core/ConfigStore.cs`（`EnsureDefaults()`）注册窗口配置 |

---

## 3. 必须严守的底层避坑红线

1. **WebView2 严禁启用 `--process-per-site`**
   - 多个透明窗口共享 `CoreWebView2Environment` 且加载同源虚拟域名（`awadesk.local`）时，启用 `--process-per-site` 会导致第二个窗口的 `window.chrome.webview` 注入失败、IPC 彻底断连。
   - 当前仅保留 `--disable-background-timer-throttling --disable-renderer-backgrounding`，切勿随意追加进程模型相关启动参数。

2. **透明穿透窗体切勿改回 WPF `WindowChrome`**
   - `host/Windowing/WidgetWindow.cs` 基于原生 Win32 WinForms `Form` + `DwmExtendFrameIntoClientArea(-1)` + `WS_EX_LAYERED | WS_EX_TRANSPARENT` 实现真透明与鼠标穿透。
   - 严禁将其重构回 WPF `Window` / `WindowChrome`，WPF 的 `WindowChrome` 会剥离 `WS_EX_LAYERED` 导致透明穿透失效或闪烁。

3. **CoreAudio COM 线程安全与内存布局**
   - 所有手工声明的 CoreAudio COM 接口方法必须标注 `[PreserveSig]`，严禁依赖默认异常封送。
   - `PROPVARIANT` 结构体必须严格保持 `Size = 24`（x64 对齐要求）。
   - 所有 MTA 回调（如 `IAudioEndpointVolumeCallback.OnNotify`、`IMMNotificationClient`）**只能**将轻量通知投递回 STA/Dispatcher 线程处理，严禁在回调线程中直接调用或释放任何 COM 对象（极易触发死锁或访问违例）。

4. **高频轮询与前端渲染性能**
   - 播放状态轮询频率高达约 60 ms，**严禁**在每次轮询中反复调用 `Process.GetProcessesByName`、枚举进程窗口或重建音频会话，必须缓存进程句柄/会话并在失效时按需刷新。
   - 前端**严禁**给整首歌的所有歌词行或单字全局挂载 `will-change`（会引发显存暴涨与合成层雪崩），仅应对当前活跃/临近元素按需使用。
   - 播放暂停或无有效动画需求时，**严禁**让 `requestAnimationFrame`（`rAF`）循环无限空转，必须及时停止并由状态变更事件重新唤醒。

5. **歌词匹配、过滤与缓存版本号**
   - 只要修改了歌词解析、评分、排序或缓存数据结构逻辑，必须递增 `host/Music/MusicModels.cs` 中的 `LyricCacheEntry.CurrentSchemaVersion`，使旧版磁盘缓存自动失效重抓。
   - 保持繁简归一化（用于搜索词、匹配打分与缓存键一致）以及翻唱/异语/乐器版本过滤（`LyricParser.HasUnrequestedVersionTag`），避免低置信度翻唱逐字歌词覆盖高置信度原唱歌词。

6. **Windows 脚本编码规范**
   - 仓库中任何包含中文的 `.ps1` 脚本必须以 **UTF-8 with BOM + CRLF** 编码保存（含中文的 `.bat` / `.cmd` 需用 **GBK + CRLF**），避免 Windows PowerShell 5.1 解析乱码。

---

## 4. 构建与验证方式

在仓库根目录使用 PowerShell 执行构建脚本（首次构建前需完成 `frontend` 下的 `npm install` 与 `dotnet restore host/AwaDesk.csproj`）：

```powershell
# 完整构建：前端 TypeScript 类型检查 + Vite 打包至 host/wwwroot + 编译 C# Release 宿主
./build.ps1

# 仅修改 C# 宿主代码时，跳过前端以加速迭代
./build.ps1 -SkipFrontend

# 发布独立输出目录至 dist/AwaDesk
./build.ps1 -Publish
```

### 运行时目录

- 配置、WebView2 用户数据与本地缓存（歌词缓存、专辑封面缓存）统一存放在：
  ```text
  %LocalAppData%\AwaDesk\
  ```
- 调试歌词抓取或配置迁移时，可在关闭程序后定向清理 `%LocalAppData%\AwaDesk\` 下对应的缓存子目录或查看 `config.json`。
