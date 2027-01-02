using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using AwaDesk.Music;
using AwaDesk.Music.Lyrics;
using AwaDesk.Sensors;
using AwaDesk.Windowing;
using Wf = System.Windows.Forms;

namespace AwaDesk.Core;

public sealed class AppController : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly ConfigStore _configStore;
    private readonly IpcBridge _ipc;
    private readonly CoverCacheService _coverCache;
    private readonly WindowManager _windowManager;
    private readonly SensorBus _sensorBus;
    private readonly ScreenLuminanceSensor _luminanceSensor;
    private readonly AudioSensor _audioSensor;
    private readonly BluetoothBatterySensor _batterySensor;
    private readonly LyricService _lyricService;
    private readonly MusicCoordinator _musicCoordinator;
    private readonly HotkeyManager _hotkeyManager;
    private readonly Wf.NotifyIcon _trayIcon;
    private bool _disposed;

    public AppController(Dispatcher dispatcher, string[] args)
    {
        _dispatcher = dispatcher;
        _configStore = new ConfigStore();
        _ipc = new IpcBridge();
        _coverCache = new CoverCacheService(_configStore);

        string wwwrootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot");
        _windowManager = new WindowManager(_configStore, _ipc, wwwrootPath, _coverCache.CacheRootDirectory);

        // Register desktop widgets: Stage 1 desktop lyric + Stage 2 integrated top music/headphone card
        _windowManager.RegisterWidget(new HostWidgetDescriptor(
            Id: "lyric",
            Title: "桌面歌词",
            Route: "lyric",
            SubscribedTopics: new[] { "config:full", "music:*", "sensor:luminance" },
            AllowAltDrag: false));

        _windowManager.RegisterWidget(new HostWidgetDescriptor(
            Id: "song",
            Title: "顶部音乐与耳机卡片",
            Route: "song",
            SubscribedTopics: new[] { "config:full", "music:*", "sensor:audio", "sensor:battery" },
            AllowAltDrag: true));

        ApplyCliOverrides(args);

        _sensorBus = new SensorBus(_ipc);
        _luminanceSensor = new ScreenLuminanceSensor(
            _configStore,
            () => _windowManager.TryGetWidgetScreenRect("lyric"));
        _audioSensor = new AudioSensor(
            _dispatcher,
            _configStore,
            () => _ipc.HasReadySubscriber("sensor:audio"));
        _batterySensor = new BluetoothBatterySensor(
            () => _audioSensor.CurrentDeviceName);

        _sensorBus.Register(_luminanceSensor);
        _sensorBus.Register(_audioSensor);
        _sensorBus.Register(_batterySensor);

        _lyricService = new LyricService(_configStore);
        _musicCoordinator = new MusicCoordinator(
            _configStore,
            _ipc,
            _lyricService,
            _coverCache,
            () => new CompositeMusicProvider(_coverCache.CoversDirectory));

        _hotkeyManager = new HotkeyManager();
        _trayIcon = CreateTrayIcon();

        WireCommandsAndEvents();
    }

    public async Task StartAsync()
    {
        // Publish initial config sticky snapshot and start background sensors & music polling
        // concurrently with WebView2 initialization so lyrics & card data are ready on first paint.
        _ipc.Publish("config:full", _configStore.CloneCurrent(), sticky: true);
        _sensorBus.Start();
        _musicCoordinator.Start();
        RegisterDefaultHotkeys();

        await _windowManager.InitializeAsync();

        // Delayed Kuwo Music auto-launch (1.5s after startup so UI initializes with zero I/O contention)
        if (_configStore.Current.Music.AutoLaunchKuwo)
        {
            string kuwoPath = _configStore.Current.Music.KuwoExePath;
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500);
                if (!_disposed)
                {
                    KuwoMusicProvider.TryAutoLaunchKuwo(kuwoPath);
                }
            });
        }
    }

    private void ApplyCliOverrides(string[] args)
    {
        double? lyricX = null;
        double? lyricY = null;
        double? songX = null;
        double? songY = null;

        foreach (string arg in args)
        {
            if (arg.StartsWith("--lyric-x=", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(arg["--lyric-x=".Length..], out double lx))
            {
                lyricX = lx;
            }
            else if (arg.StartsWith("--lyric-y=", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(arg["--lyric-y=".Length..], out double ly))
            {
                lyricY = ly;
            }
            else if (arg.StartsWith("--song-x=", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(arg["--song-x=".Length..], out double sx))
            {
                songX = sx;
            }
            else if (arg.StartsWith("--song-y=", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(arg["--song-y=".Length..], out double sy))
            {
                songY = sy;
            }
        }

        if ((lyricX.HasValue || lyricY.HasValue) &&
            _configStore.Current.Widgets.TryGetValue("lyric", out var lyricCur))
        {
            _windowManager.SetEphemeralPositionOverride("lyric", lyricX ?? lyricCur.X, lyricY ?? lyricCur.Y);
        }

        if ((songX.HasValue || songY.HasValue) &&
            _configStore.Current.Widgets.TryGetValue("song", out var songCur))
        {
            _windowManager.SetEphemeralPositionOverride("song", songX ?? songCur.X, songY ?? songCur.Y);
        }
    }

    private void WireCommandsAndEvents()
    {
        _configStore.ConfigChanged += cfg =>
        {
            _ipc.Publish("config:full", cfg, sticky: true);
            _audioSensor.SetPinnedDeviceId(cfg.General.PinnedAudioDeviceId);
            _dispatcher.BeginInvoke(async () =>
            {
                await _windowManager.SyncWindowsWithConfigAsync(cfg);
                UpdateTrayTooltip();
            });
            _luminanceSensor.ResetState();
            _sensorBus.TriggerImmediate(_luminanceSensor.Topic);
        };

        _musicCoordinator.StateSummaryChanged += () =>
        {
            _dispatcher.BeginInvoke(UpdateTrayTooltip);
        };

        _audioSensor.DeviceOrVolumeChanged += () =>
        {
            _sensorBus.TriggerImmediate(_batterySensor.Topic);
            _dispatcher.BeginInvoke(UpdateTrayTooltip);
        };

        _batterySensor.BatteryChanged += _ =>
        {
            _dispatcher.BeginInvoke(UpdateTrayTooltip);
        };

        _ipc.RegisterCommand("config:update", (_, payload) =>
        {
            _configStore.ReplaceFromJson(payload);
        });

        _ipc.RegisterCommand("lyric:adjustOffset", (_, payload) =>
        {
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("deltaMs", out var dEl) &&
                dEl.TryGetInt32(out int deltaMs))
            {
                _musicCoordinator.AdjustSongOffset(deltaMs);
            }
        });

        _ipc.RegisterCommand("window:setLocked", (widgetId, payload) =>
        {
            string targetId = widgetId;
            bool locked = true;
            if (payload.ValueKind == JsonValueKind.Object)
            {
                if (payload.TryGetProperty("widgetId", out var idEl) && !string.IsNullOrWhiteSpace(idEl.GetString()))
                    targetId = idEl.GetString()!;
                if (payload.TryGetProperty("locked", out var lEl) && lEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    locked = lEl.GetBoolean();
            }

            _configStore.Update(cfg =>
            {
                if (cfg.Widgets.TryGetValue(targetId, out var wc))
                {
                    wc.Locked = locked;
                }
            });
        });

        _ipc.RegisterCommand("window:startDrag", (widgetId, _) =>
        {
            _windowManager.StartDrag(widgetId);
        });

        _ipc.RegisterCommand("app:toggleTopCards", (_, _) => ToggleTopCardsHidden());

        _ipc.RegisterCommand("audio:listDevices", (widgetId, _) =>
        {
            var devices = _audioSensor.GetActiveRenderDevices();
            string pinnedId = _configStore.Current.General.PinnedAudioDeviceId ?? "";
            _ipc.SendTo(widgetId, "audio:devices", new
            {
                pinnedDeviceId = pinnedId,
                devices
            });
        });

        _ipc.RegisterCommand("audio:pinDevice", (_, payload) =>
        {
            string deviceId = "";
            if (payload.ValueKind == JsonValueKind.String)
            {
                deviceId = payload.GetString() ?? "";
            }
            else if (payload.ValueKind == JsonValueKind.Object &&
                     payload.TryGetProperty("deviceId", out var idEl) &&
                     idEl.ValueKind == JsonValueKind.String)
            {
                deviceId = idEl.GetString() ?? "";
            }

            _configStore.Update(cfg =>
            {
                cfg.General.PinnedAudioDeviceId = deviceId.Trim();
            });
        });
    }

    private void RegisterDefaultHotkeys()
    {
        // Note: If legacy HeadphoneVolumeWidget is still running, Ctrl+Alt+H may be occupied.
        // TryRegister fails gracefully without throwing.
        _hotkeyManager.TryRegister(
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            NativeMethods.VK_H,
            ToggleTopCardsHidden,
            out _);

        // Ctrl+Alt+[ and Ctrl+Alt+] to nudge current song lyric offset by ±200ms
        _hotkeyManager.TryRegister(
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            NativeMethods.VK_OEM_4,
            () => _musicCoordinator.AdjustSongOffset(-200),
            out _);

        _hotkeyManager.TryRegister(
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            NativeMethods.VK_OEM_6,
            () => _musicCoordinator.AdjustSongOffset(200),
            out _);
    }

    private void ToggleTopCardsHidden()
    {
        _configStore.Update(cfg =>
        {
            cfg.General.TopCardsHidden = !cfg.General.TopCardsHidden;
        });
    }

    private void UpdateTrayTooltip()
    {
        if (_disposed) return;
        try
        {
            var s = _musicCoordinator.GetSummary();
            var audio = _audioSensor.LatestPayload;
            var bat = _batterySensor.LatestPayload;
            bool hidden = _configStore.Current.General.TopCardsHidden;

            string batPart = bat.Available && bat.Percent >= 0 ? $" · 电{bat.Percent}%" : "";
            string hidePart = hidden ? " [顶栏隐藏]" : "";
            string volPart = audio.IsMuted ? "静音" : $"{(int)Math.Round(audio.Volume * 100)}%";

            string text = s.HasSong
                ? $"AwaDesk · {(s.IsPaused ? "[暂停]" : "")}{s.Title} · 音{volPart}{batPart}{hidePart}"
                : $"AwaDesk · {audio.ShortName} 音{volPart}{batPart}{hidePart}";

            _trayIcon.Text = text.Length > 63 ? text[..63] : text;
        }
        catch { }
    }

    private Wf.NotifyIcon CreateTrayIcon()
    {
        var icon = new Wf.NotifyIcon
        {
            Icon = BuildTrayIconBitmap(),
            Visible = true,
            Text = "AwaDesk 桌面歌词与悬浮组件平台"
        };

        // Double-click tray icon to quickly toggle top integrated card visibility (keep lyrics)
        icon.DoubleClick += (_, _) => ToggleTopCardsHidden();

        var menu = new Wf.ContextMenuStrip();
        menu.Opening += (_, _) => PopulateTrayMenu(menu);
        icon.ContextMenuStrip = menu;
        return icon;
    }

    private void PopulateTrayMenu(Wf.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var cfg = _configStore.Current;
        var summary = _musicCoordinator.GetSummary();
        var audio = _audioSensor.LatestPayload;
        var bat = _batterySensor.LatestPayload;

        string headerText = summary.HasSong
            ? $"{(summary.IsPaused ? "⏸" : "▶")} {summary.Title}{(string.IsNullOrEmpty(summary.Author) ? "" : " - " + summary.Author)}"
            : "♪ AwaDesk · 等待酷我音乐播放";
        menu.Items.Add(new Wf.ToolStripMenuItem(headerText) { Enabled = false });

        string audioLine = $"🎧 {audio.ShortName} · 音量 {(audio.IsMuted ? "静音" : $"{(int)Math.Round(audio.Volume * 100)}%")}";
        if (bat.Available && bat.Percent >= 0)
        {
            audioLine += $" · 电量 {bat.Percent}%";
        }
        menu.Items.Add(new Wf.ToolStripMenuItem(audioLine) { Enabled = false });
        menu.Items.Add(new Wf.ToolStripSeparator());

        // Individual card toggles
        var songCfg = cfg.Widgets["song"];
        var showSongItem = new Wf.ToolStripMenuItem("显示顶部音乐耳机卡片") { Checked = songCfg.Visible };
        showSongItem.Click += (_, _) => _configStore.Update(c => c.Widgets["song"].Visible = !c.Widgets["song"].Visible);
        menu.Items.Add(showSongItem);

        var lyricCfg = cfg.Widgets["lyric"];
        var showLyricItem = new Wf.ToolStripMenuItem("显示桌面歌词") { Checked = lyricCfg.Visible };
        showLyricItem.Click += (_, _) => _configStore.Update(c => c.Widgets["lyric"].Visible = !c.Widgets["lyric"].Visible);
        menu.Items.Add(showLyricItem);

        var hideTopItem = new Wf.ToolStripMenuItem("隐藏顶部卡片（只保留歌词）  Ctrl+Alt+H")
        {
            Checked = cfg.General.TopCardsHidden
        };
        hideTopItem.Click += (_, _) => ToggleTopCardsHidden();
        menu.Items.Add(hideTopItem);

        menu.Items.Add(new Wf.ToolStripSeparator());

        // Audio output device submenu
        var audioDeviceMenu = new Wf.ToolStripMenuItem("音频输出设备");
        string pinnedId = cfg.General.PinnedAudioDeviceId ?? "";
        var autoDeviceItem = new Wf.ToolStripMenuItem("自动跟随系统默认")
        {
            Checked = string.IsNullOrEmpty(pinnedId)
        };
        autoDeviceItem.Click += (_, _) => _configStore.Update(c => c.General.PinnedAudioDeviceId = "");
        audioDeviceMenu.DropDownItems.Add(autoDeviceItem);

        var devices = _audioSensor.GetActiveRenderDevices();
        if (devices.Count > 0)
        {
            audioDeviceMenu.DropDownItems.Add(new Wf.ToolStripSeparator());
            foreach (var dev in devices)
            {
                string label = dev.IsCurrent ? $"{dev.Name}  (当前)" : dev.Name;
                string capturedId = dev.Id;
                var devItem = new Wf.ToolStripMenuItem(label)
                {
                    Checked = !string.IsNullOrEmpty(pinnedId) &&
                              string.Equals(pinnedId, capturedId, StringComparison.OrdinalIgnoreCase)
                };
                devItem.Click += (_, _) => _configStore.Update(c => c.General.PinnedAudioDeviceId = capturedId);
                audioDeviceMenu.DropDownItems.Add(devItem);
            }
        }
        menu.Items.Add(audioDeviceMenu);

        // Lyric color mode submenu
        var colorMenu = new Wf.ToolStripMenuItem("歌词颜色模式");
        string curThemeHint = _luminanceSensor.CurrentTheme == "dark-text" ? "（当前：深色字）" : "（当前：白色字）";
        AddColorModeItem(colorMenu, "自动随背景切换 " + curThemeHint, "auto", cfg.Lyric.ColorMode);
        AddColorModeItem(colorMenu, "固定白色字（深色背景）", "white", cfg.Lyric.ColorMode);
        AddColorModeItem(colorMenu, "固定深色字（浅色背景）", "dark", cfg.Lyric.ColorMode);
        menu.Items.Add(colorMenu);

        // Lyric offset submenu
        var offsetMenu = new Wf.ToolStripMenuItem($"歌词时间偏移（当前 {summary.SongOffsetMs:+#;-#;0} ms）");
        AddOffsetItem(offsetMenu, "延后 1.0 秒 / 歌词快了 (-1000 ms)", -1000);
        AddOffsetItem(offsetMenu, "延后 0.5 秒 / 歌词快了 (-500 ms)", -500);
        AddOffsetItem(offsetMenu, "延后 0.2 秒 / 歌词快了 (-200 ms)  Ctrl+Alt+[", -200);
        AddOffsetItem(offsetMenu, "提前 0.2 秒 / 歌词慢了 (+200 ms)  Ctrl+Alt+]", 200);
        AddOffsetItem(offsetMenu, "提前 0.5 秒 / 歌词慢了 (+500 ms)", 500);
        AddOffsetItem(offsetMenu, "提前 1.0 秒 / 歌词慢了 (+1000 ms)", 1000);
        offsetMenu.DropDownItems.Add(new Wf.ToolStripSeparator());
        var resetOffsetItem = new Wf.ToolStripMenuItem("重置当前歌曲偏移 (0 ms)");
        resetOffsetItem.Click += (_, _) => _musicCoordinator.ResetSongOffset();
        offsetMenu.DropDownItems.Add(resetOffsetItem);
        menu.Items.Add(offsetMenu);

        // Lyric style toggles
        var blurItem = new Wf.ToolStripMenuItem("非当前行景深模糊") { Checked = cfg.Lyric.BlurEffectEnabled };
        blurItem.Click += (_, _) => _configStore.Update(c => c.Lyric.BlurEffectEnabled = !c.Lyric.BlurEffectEnabled);
        menu.Items.Add(blurItem);

        var transItem = new Wf.ToolStripMenuItem("显示双语翻译") { Checked = cfg.Lyric.ShowTranslation };
        transItem.Click += (_, _) => _configStore.Update(c => c.Lyric.ShowTranslation = !c.Lyric.ShowTranslation);
        menu.Items.Add(transItem);

        menu.Items.Add(new Wf.ToolStripSeparator());

        // Position lock & reset
        var lockSongItem = new Wf.ToolStripMenuItem(songCfg.Locked ? "解锁拖动顶部卡片（也可按住 Alt 拖动）" : "锁定顶部卡片位置")
        {
            Checked = !songCfg.Locked
        };
        lockSongItem.Click += (_, _) => _configStore.Update(c => c.Widgets["song"].Locked = !c.Widgets["song"].Locked);
        menu.Items.Add(lockSongItem);

        var lockLyricItem = new Wf.ToolStripMenuItem(lyricCfg.Locked ? "解锁拖动桌面歌词" : "锁定桌面歌词位置")
        {
            Checked = !lyricCfg.Locked
        };
        lockLyricItem.Click += (_, _) => _configStore.Update(c => c.Widgets["lyric"].Locked = !c.Widgets["lyric"].Locked);
        menu.Items.Add(lockLyricItem);

        var resetAllPosItem = new Wf.ToolStripMenuItem("一键重置全部卡片默认坐标");
        resetAllPosItem.Click += (_, _) => _configStore.Update(c =>
        {
            c.Widgets["song"].X = 1975;
            c.Widgets["song"].Y = 35;
            c.Widgets["song"].Width = 565;
            c.Widgets["song"].Height = 140;
            c.Widgets["song"].Locked = true;

            c.Widgets["lyric"].X = 1975;
            c.Widgets["lyric"].Y = 205;
            c.Widgets["lyric"].Width = 565;
            c.Widgets["lyric"].Height = 920;
            c.Widgets["lyric"].Locked = true;
        });
        menu.Items.Add(resetAllPosItem);

        var refetchItem = new Wf.ToolStripMenuItem("重新抓取当前歌词（忽略缓存）");
        refetchItem.Click += (_, _) => _musicCoordinator.RefetchCurrentLyrics();
        menu.Items.Add(refetchItem);

        var clearCacheItem = new Wf.ToolStripMenuItem("清空本地歌词缓存");
        clearCacheItem.Click += (_, _) => _lyricService.ClearCache();
        menu.Items.Add(clearCacheItem);

        menu.Items.Add(new Wf.ToolStripSeparator());

        var autoLaunchKuwoItem = new Wf.ToolStripMenuItem("启动时自动打开酷我音乐") { Checked = cfg.Music.AutoLaunchKuwo };
        autoLaunchKuwoItem.Click += (_, _) => _configStore.Update(c => c.Music.AutoLaunchKuwo = !c.Music.AutoLaunchKuwo);
        menu.Items.Add(autoLaunchKuwoItem);

        var launchKuwoItem = new Wf.ToolStripMenuItem("启动酷我音乐");
        launchKuwoItem.Click += (_, _) => Task.Run(() => KuwoMusicProvider.TryAutoLaunchKuwo(cfg.Music.KuwoExePath));
        menu.Items.Add(launchKuwoItem);

        var exitItem = new Wf.ToolStripMenuItem("退出 AwaDesk");
        exitItem.Click += (_, _) => _dispatcher.BeginInvoke(() => System.Windows.Application.Current?.Shutdown());
        menu.Items.Add(exitItem);
    }

    private void AddColorModeItem(Wf.ToolStripMenuItem parent, string label, string mode, string currentMode)
    {
        var item = new Wf.ToolStripMenuItem(label)
        {
            Checked = string.Equals(currentMode, mode, StringComparison.OrdinalIgnoreCase)
        };
        item.Click += (_, _) => _configStore.Update(c => c.Lyric.ColorMode = mode);
        parent.DropDownItems.Add(item);
    }

    private void AddOffsetItem(Wf.ToolStripMenuItem parent, string label, int deltaMs)
    {
        var item = new Wf.ToolStripMenuItem(label);
        item.Click += (_, _) => _musicCoordinator.AdjustSongOffset(deltaMs);
        parent.DropDownItems.Add(item);
    }

    private static Icon BuildTrayIconBitmap()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("AwaDesk.Assets.awadesk.ico");
            if (stream != null)
            {
                return new Icon(stream, Wf.SystemInformation.SmallIconSize);
            }
        }
        catch { }

        try
        {
            string diskIco = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "awadesk.ico");
            if (File.Exists(diskIco))
            {
                return new Icon(diskIco, Wf.SystemInformation.SmallIconSize);
            }

            if (!string.IsNullOrEmpty(Environment.ProcessPath))
            {
                var extracted = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        // Fallback minimalist obsidian + champagne gold soundwave icon
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(255, 22, 22, 26));
        g.FillRectangle(bgBrush, 1, 1, 14, 14);

        using var barBrush = new LinearGradientBrush(
            new PointF(8f, 13f),
            new PointF(8f, 3f),
            Color.FromArgb(255, 229, 169, 99),
            Color.FromArgb(255, 245, 237, 226));
        g.FillRectangle(barBrush, 3, 5, 2, 6);
        g.FillRectangle(barBrush, 7, 3, 2, 10);
        g.FillRectangle(barBrush, 11, 5, 2, 6);

        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hotkeyManager.Dispose();
        _musicCoordinator.Dispose();
        _sensorBus.Dispose();
        _windowManager.Dispose();
        _coverCache.Dispose();
        try
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        catch { }
    }
}
