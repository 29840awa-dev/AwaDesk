using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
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
    private readonly CustomFontManager _customFontManager;
    private readonly WindowManager _windowManager;
    private readonly SensorBus _sensorBus;
    private readonly ScreenLuminanceSensor _luminanceSensor;
    private readonly AudioSensor _audioSensor;
    private readonly BluetoothBatterySensor _batterySensor;
    private readonly LyricService _lyricService;
    private readonly MusicCoordinator _musicCoordinator;
    private readonly HotkeyManager _hotkeyManager;
    private readonly Wf.NotifyIcon _trayIcon;
    private bool _openSettingsOnStart;
    private bool _lastAutoStart;
    private bool _disposed;

    public AppController(Dispatcher dispatcher, string[] args)
    {
        _dispatcher = dispatcher;
        _configStore = new ConfigStore();
        _ipc = new IpcBridge();
        _coverCache = new CoverCacheService(_configStore);
        _customFontManager = new CustomFontManager(_configStore);

        string wwwrootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot");
        _windowManager = new WindowManager(_configStore, _ipc, wwwrootPath, _coverCache.CacheRootDirectory);

        // Register desktop widgets: Stage 1 desktop lyric + Stage 2 integrated top music/headphone card
        _windowManager.RegisterWidget(new HostWidgetDescriptor(
            Id: "lyric",
            Title: "桌面歌词",
            Route: "lyric",
            SubscribedTopics: new[] { "config:full", "music:*", "sensor:luminance", "fonts:custom" },
            AllowAltDrag: false));

        _windowManager.RegisterWidget(new HostWidgetDescriptor(
            Id: "song",
            Title: "顶部音乐与耳机卡片",
            Route: "song",
            SubscribedTopics: new[] { "config:full", "music:*", "sensor:audio", "sensor:battery" },
            AllowAltDrag: true));

        _windowManager.RegisterWidget(new HostWidgetDescriptor(
            Id: "island",
            Title: "顶部灵动岛",
            Route: "island",
            SubscribedTopics: new[] { "config:full", "music:*", "sensor:audio", "sensor:battery", "island:*" },
            AllowAltDrag: true,
            IsDynamicIsland: true));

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
            () => new CompositeMusicProvider(
                _coverCache.CoversDirectory,
                () => _configStore.Current.Music.Provider,
                () => _configStore.Current.Music.AllowBrowserSmtc));

        _lastAutoStart = _configStore.Current.General.AutoStart;
        _hotkeyManager = new HotkeyManager();
        _trayIcon = CreateTrayIcon();

        WireCommandsAndEvents();
    }

    public async Task StartAsync()
    {
        // Publish initial config & custom fonts sticky snapshots and start background sensors & music polling
        // concurrently with WebView2 initialization so lyrics & card data are ready on first paint.
        _ipc.Publish("config:full", _configStore.CloneCurrent(), sticky: true);
        _ipc.Publish("fonts:custom", _customFontManager.BuildIpcPayload(), sticky: true);
        _sensorBus.Start();
        _musicCoordinator.Start();
        RegisterDefaultHotkeys();

        await _windowManager.InitializeAsync();

        if (_openSettingsOnStart)
        {
            await _windowManager.OpenSettingsWindowAsync(_trayIcon.Icon);
        }

        // First-time onboarding: auto-open Settings Center once windows & IPC are ready
        if (!_openSettingsOnStart && !_configStore.Current.General.OnboardingCompleted)
        {
            _ = _dispatcher.BeginInvoke(async () =>
            {
                if (!_disposed)
                {
                    await _windowManager.OpenSettingsWindowAsync(_trayIcon.Icon);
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
            else if (string.Equals(arg, "--open-settings", StringComparison.OrdinalIgnoreCase))
            {
                _openSettingsOnStart = true;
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
            _musicCoordinator.NotifyConfigChanged();

            if (cfg.General.AutoStart != _lastAutoStart)
            {
                _lastAutoStart = cfg.General.AutoStart;
                AutoStartManager.SetEnabled(cfg.General.AutoStart);
            }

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
            _sensorBus.TriggerImmediate(_audioSensor.Topic);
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

        _ipc.RegisterCommand("lyric:setSongOffset", (_, payload) =>
        {
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("offsetMs", out var oEl) &&
                oEl.TryGetInt32(out int offsetMs))
            {
                _musicCoordinator.SetSongOffset(offsetMs);
            }
        });

        _ipc.RegisterCommand("lyric:resetOffset", (_, _) =>
        {
            _musicCoordinator.ResetSongOffset();
        });

        _ipc.RegisterCommand("lyric:refetch", (widgetId, _) =>
        {
            _musicCoordinator.RefetchCurrentLyrics();
            _ipc.SendTo(widgetId, "settings:actionResult", new
            {
                action = "lyric:refetch",
                ok = true,
                message = "已触发重新抓取当前歌曲歌词"
            });
        });

        _ipc.RegisterCommand("lyric:clearCache", (widgetId, _) =>
        {
            int removed = _lyricService.ClearCache();
            SendSettingsSystemInfo(widgetId);
            _ipc.SendTo(widgetId, "settings:actionResult", new
            {
                action = "lyric:clearCache",
                ok = true,
                message = removed > 0 ? $"已清理 {removed} 条本地歌词缓存" : "本地歌词缓存当前为空"
            });
        });

        _ipc.RegisterCommand("window:resetPositions", (widgetId, payload) =>
        {
            string target = "all";
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("widgetId", out var idEl) &&
                !string.IsNullOrWhiteSpace(idEl.GetString()))
            {
                target = idEl.GetString()!.Trim().ToLowerInvariant();
            }

            _configStore.Update(c =>
            {
                if (target is "all" or "song")
                {
                    var (sx, sy, sw, sh) = AppConfig.GetDefaultWidgetBounds("song");
                    c.Widgets["song"].X = sx;
                    c.Widgets["song"].Y = sy;
                    c.Widgets["song"].Width = sw;
                    c.Widgets["song"].Height = sh;
                    c.Widgets["song"].Locked = true;
                }
                if (target is "all" or "lyric")
                {
                    var (lx, ly, lw, lh) = AppConfig.GetDefaultWidgetBounds("lyric");
                    c.Widgets["lyric"].X = lx;
                    c.Widgets["lyric"].Y = ly;
                    c.Widgets["lyric"].Width = lw;
                    c.Widgets["lyric"].Height = lh;
                    c.Widgets["lyric"].Locked = true;
                }
            });

            _ipc.SendTo(widgetId, "settings:actionResult", new
            {
                action = "window:resetPositions",
                ok = true,
                message = "已恢复默认坐标与尺寸"
            });
        });

        _ipc.RegisterCommand("app:openSettings", (_, _) =>
        {
            _dispatcher.BeginInvoke(async () => await _windowManager.OpenSettingsWindowAsync(_trayIcon.Icon));
        });

        _ipc.RegisterCommand("app:openDataDir", (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_configStore.DataDirectory);
                Process.Start(new ProcessStartInfo(_configStore.DataDirectory) { UseShellExecute = true });
            }
            catch { }
        });

        _ipc.RegisterCommand("app:openConfigFile", (_, _) =>
        {
            try
            {
                if (File.Exists(_configStore.ConfigPath))
                {
                    Process.Start(new ProcessStartInfo(_configStore.ConfigPath) { UseShellExecute = true });
                }
            }
            catch { }
        });

        _ipc.RegisterCommand("config:resetDefaults", (widgetId, _) =>
        {
            _configStore.Update(c =>
            {
                bool wasOnboardingCompleted = c.General.OnboardingCompleted;
                var def = AppConfig.CreateDefault();
                c.SchemaVersion = def.SchemaVersion;
                c.Widgets = def.Widgets;
                c.Lyric = def.Lyric;
                c.Music = def.Music;
                c.General = def.General;
                c.General.OnboardingCompleted = wasOnboardingCompleted;
                c.Island = def.Island;
            });
            SendSettingsSystemInfo(widgetId);
            _ipc.SendTo(widgetId, "settings:actionResult", new
            {
                action = "config:resetDefaults",
                ok = true,
                message = "已恢复全部默认配置"
            });
        });

        _ipc.RegisterCommand("settings:getSystemInfo", (widgetId, _) =>
        {
            SendSettingsSystemInfo(widgetId);
        });

        _ipc.RegisterCommand("fonts:import", (widgetId, _payload) =>
        {
            _dispatcher.BeginInvoke(() =>
            {
                try
                {
                    using var dlg = new Wf.OpenFileDialog
                    {
                        Title = "选择要导入的本地字体文件",
                        Filter = "字体文件 (*.ttf;*.otf;*.woff2;*.woff)|*.ttf;*.otf;*.woff2;*.woff",
                        Multiselect = true,
                        CheckFileExists = true
                    };

                    if (dlg.ShowDialog() != Wf.DialogResult.OK || dlg.FileNames.Length == 0)
                    {
                        return;
                    }

                    string[] selectedFiles = (string[])dlg.FileNames.Clone();
                    _ = Task.Run(() =>
                    {
                        var result = _customFontManager.ImportFiles(selectedFiles);
                        _ipc.Publish("fonts:custom", _customFontManager.BuildIpcPayload(), sticky: true);

                        if (result.Imported.Count > 0)
                        {
                            var primary = result.Imported[0];
                            _configStore.Update(c => c.Lyric.PrimaryFont = primary.Family);

                            string msg = result.Imported.Count == 1
                                ? $"已导入并应用字体「{primary.Family}」"
                                : $"已导入 {result.Imported.Count} 个字体，当前已应用「{primary.Family}」";
                            if (result.Duplicates.Count > 0)
                            {
                                msg += $"（跳过 {result.Duplicates.Count} 个重复）";
                            }
                            if (result.Errors.Count > 0)
                            {
                                msg += $"，{result.Errors.Count} 个失败";
                            }

                            _ipc.SendTo(widgetId, "settings:actionResult", new
                            {
                                action = "fonts:import",
                                ok = true,
                                message = msg
                            });
                        }
                        else if (result.Duplicates.Count > 0)
                        {
                            var dup = result.Duplicates[0];
                            _configStore.Update(c => c.Lyric.PrimaryFont = dup.Family);
                            string msg = result.Duplicates.Count == 1
                                ? $"字体「{dup.Family}」已存在，已为你切换应用"
                                : $"选中的 {result.Duplicates.Count} 个字体均已导入，已切换至「{dup.Family}」";
                            _ipc.SendTo(widgetId, "settings:actionResult", new
                            {
                                action = "fonts:import",
                                ok = true,
                                message = msg
                            });
                        }
                        else if (result.Errors.Count > 0)
                        {
                            _ipc.SendTo(widgetId, "settings:actionResult", new
                            {
                                action = "fonts:import",
                                ok = false,
                                message = result.Errors[0]
                            });
                        }
                    });
                }
                catch (Exception ex)
                {
                    _ipc.SendTo(widgetId, "settings:actionResult", new
                    {
                        action = "fonts:import",
                        ok = false,
                        message = $"打开字体选择器失败：{ex.Message}"
                    });
                }
            });
        });

        _ipc.RegisterCommand("fonts:delete", (widgetId, payload) =>
        {
            string fontId = "";
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("id", out var idEl) &&
                idEl.ValueKind == JsonValueKind.String)
            {
                fontId = idEl.GetString() ?? "";
            }

            var result = _customFontManager.DeleteFont(fontId);
            if (!result.Deleted || result.RemovedEntry is null)
            {
                _ipc.SendTo(widgetId, "settings:actionResult", new
                {
                    action = "fonts:delete",
                    ok = false,
                    message = result.Error ?? "删除字体失败"
                });
                return;
            }

            _ipc.Publish("fonts:custom", _customFontManager.BuildIpcPayload(), sticky: true);

            string deletedFamily = result.RemovedEntry.Family;
            bool fellBack = false;
            if (string.Equals(
                    _configStore.Current.Lyric.PrimaryFont?.Trim(),
                    deletedFamily.Trim(),
                    StringComparison.OrdinalIgnoreCase))
            {
                _configStore.Update(c => c.Lyric.PrimaryFont = "Microsoft YaHei UI");
                fellBack = true;
            }

            _ipc.SendTo(widgetId, "settings:actionResult", new
            {
                action = "fonts:delete",
                ok = true,
                message = fellBack
                    ? $"已删除字体「{deletedFamily}」，主字体已回落至微软雅黑"
                    : $"已删除字体「{deletedFamily}」"
            });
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

        _ipc.RegisterCommand("island:hitbox", (_, payload) =>
        {
            if (payload.ValueKind != JsonValueKind.Object) return;
            if (payload.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out double x) &&
                payload.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out double y) &&
                payload.TryGetProperty("width", out var wEl) && wEl.TryGetDouble(out double w) &&
                payload.TryGetProperty("height", out var hEl) && hEl.TryGetDouble(out double h) &&
                payload.TryGetProperty("viewportWidth", out var vwEl) && vwEl.TryGetDouble(out double vw) &&
                payload.TryGetProperty("viewportHeight", out var vhEl) && vhEl.TryGetDouble(out double vh))
            {
                _windowManager.UpdateIslandHitbox(new IslandHitbox(x, y, w, h, vw, vh));
            }
        });

        _ipc.RegisterCommand("island:pointerCapture", (_, payload) =>
        {
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("active", out var activeEl) &&
                activeEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                _windowManager.SetIslandPointerCapture(activeEl.GetBoolean());
            }
        });

        _ipc.RegisterCommand("island:resetOffset", (_, _) =>
        {
            _configStore.Update(c => c.Island.HorizontalOffsetPx = 0);
        });

        _ipc.RegisterCommand("island:startPickPosition", (_, _) =>
        {
            _windowManager.StartIslandPositionPick();
        });

        _ipc.RegisterCommand("island:setHorizontalPreset", (_, payload) =>
        {
            string preset = "center";
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("preset", out var pEl) &&
                pEl.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(pEl.GetString()))
            {
                preset = pEl.GetString()!;
            }
            _windowManager.SetIslandHorizontalPreset(preset);
        });

        _ipc.RegisterCommand("media:control", (_widgetId, payload) =>
        {
            if (payload.ValueKind != JsonValueKind.Object ||
                !payload.TryGetProperty("action", out var actEl) ||
                actEl.ValueKind != JsonValueKind.String)
            {
                return;
            }

            MediaControlAction? action = (actEl.GetString() ?? "").Trim().ToLowerInvariant() switch
            {
                "toggleplaypause" => MediaControlAction.TogglePlayPause,
                "previous" => MediaControlAction.Previous,
                "next" => MediaControlAction.Next,
                _ => null
            };

            if (action.HasValue)
            {
                MediaControlAction captured = action.Value;
                _ = Task.Run(async () =>
                {
                    try { await _musicCoordinator.ExecuteMediaControlAsync(captured).ConfigureAwait(false); }
                    catch { }
                });
            }
        });

        _ipc.RegisterCommand("media:focusPlayer", (_, _) =>
        {
            _dispatcher.BeginInvoke(() => _musicCoordinator.TryFocusPlayerWindow());
        });

        _ipc.RegisterCommand("music:getSmtcSessions", (widgetId, _payload) =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var sessions = await _musicCoordinator.GetDetectedSmtcSessionsAsync().ConfigureAwait(false);
                    _ipc.SendTo(widgetId, "music:smtcSessions", new { sessions });
                }
                catch { }
            });
        });

        _ipc.RegisterCommand("media:seek", (_widgetId, payload) =>
        {
            if (payload.ValueKind != JsonValueKind.Object ||
                !payload.TryGetProperty("positionMs", out var posEl))
            {
                return;
            }

            int positionMs;
            if (posEl.TryGetInt32(out int intPos))
            {
                positionMs = intPos;
            }
            else if (posEl.TryGetDouble(out double dblPos) && double.IsFinite(dblPos))
            {
                positionMs = (int)Math.Clamp(Math.Round(dblPos), 0, int.MaxValue);
            }
            else
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try { await _musicCoordinator.SeekPlaybackAsync(positionMs).ConfigureAwait(false); }
                catch { }
            });
        });

        _ipc.RegisterCommand("audio:setVolume", (_, payload) =>
        {
            if (payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("volume", out var volEl) &&
                volEl.TryGetDouble(out double volume) &&
                double.IsFinite(volume))
            {
                _audioSensor.SetVolumeScalar((float)Math.Clamp(volume, 0.0, 1.0));
            }
        });

        _ipc.RegisterCommand("audio:toggleMute", (_, _) =>
        {
            _audioSensor.ToggleMute();
        });

        _ipc.RegisterCommand("display:listMonitors", (widgetId, _) =>
        {
            var monitors = _windowManager.GetMonitorInfos();
            _ipc.SendTo(widgetId, "display:monitors", new { monitors });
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

    private void SendSettingsSystemInfo(string widgetId)
    {
        var (fileCount, totalBytes) = _lyricService.GetCacheStats();
        bool autoStartReg = AutoStartManager.IsEnabled();
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.2.0";

        var curated = new[]
        {
            "MiSans",
            "Microsoft YaHei UI",
            "Microsoft YaHei",
            "PingFang SC",
            "HarmonyOS Sans SC",
            "Source Han Sans SC",
            "Noto Sans SC",
            "Noto Sans SC Light",
            "Noto Serif SC",
            "STKaiti",
            "KaiTi",
            "STFangsong",
            "FangSong",
            "STZhongsong",
            "Yu Gothic UI",
            "DengXian Light",
            "DengXian",
            "Segoe UI",
            "SimHei"
        };

        var installedFonts = new List<string>();
        try
        {
            using var fc = new InstalledFontCollection();
            var allNames = new HashSet<string>(
                fc.Families.Select(f => f.Name).Where(n => !string.IsNullOrWhiteSpace(n)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var name in curated)
            {
                if (allNames.Contains(name))
                {
                    installedFonts.Add(name);
                }
            }
            foreach (var name in allNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                if (!installedFonts.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    installedFonts.Add(name);
                }
            }
        }
        catch
        {
            installedFonts.AddRange(curated);
        }

        _ipc.SendTo(widgetId, "settings:systemInfo", new
        {
            dataDirectory = _configStore.DataDirectory,
            configPath = _configStore.ConfigPath,
            cacheFileCount = fileCount,
            cacheTotalBytes = totalBytes,
            autoStartRegistered = autoStartReg,
            appVersion = version,
            installedFonts
        });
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

        // Left double-click tray icon to open the Settings Center
        icon.MouseDoubleClick += (_, e) => { if (e.Button == Wf.MouseButtons.Left) _dispatcher.BeginInvoke(async () => await _windowManager.OpenSettingsWindowAsync(_trayIcon.Icon)); };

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
            : "♪ AwaDesk · 等待音乐播放";
        menu.Items.Add(new Wf.ToolStripMenuItem(headerText) { Enabled = false });

        string audioLine = $"🎧 {audio.ShortName} · 音量 {(audio.IsMuted ? "静音" : $"{(int)Math.Round(audio.Volume * 100)}%")}";
        if (bat.Available && bat.Percent >= 0)
        {
            audioLine += $" · 电量 {bat.Percent}%";
        }
        menu.Items.Add(new Wf.ToolStripMenuItem(audioLine) { Enabled = false });
        menu.Items.Add(new Wf.ToolStripSeparator());

        // Primary entry: Visual Settings Center
        var openSettingsItem = new Wf.ToolStripMenuItem("⚙  打开设置中心...");
        openSettingsItem.Font = new Font(openSettingsItem.Font, FontStyle.Bold);
        openSettingsItem.Click += (_, _) => _dispatcher.BeginInvoke(async () => await _windowManager.OpenSettingsWindowAsync(_trayIcon.Icon));
        menu.Items.Add(openSettingsItem);
        menu.Items.Add(new Wf.ToolStripSeparator());

        // Top card mode switcher: Bento vs Dynamic Island
        bool isIslandMode = string.Equals(cfg.General.TopCardMode, "island", StringComparison.OrdinalIgnoreCase);
        var topModeMenu = new Wf.ToolStripMenuItem($"顶部卡片形态（{(isIslandMode ? "顶部灵动岛" : "常驻 Bento")}）");
        var bentoModeItem = new Wf.ToolStripMenuItem("常驻 Bento") { Checked = !isIslandMode };
        bentoModeItem.Click += (_, _) => _configStore.Update(c => c.General.TopCardMode = "bento");
        topModeMenu.DropDownItems.Add(bentoModeItem);

        var islandModeItem = new Wf.ToolStripMenuItem("顶部灵动岛") { Checked = isIslandMode };
        islandModeItem.Click += (_, _) => _configStore.Update(c => c.General.TopCardMode = "island");
        topModeMenu.DropDownItems.Add(islandModeItem);
        menu.Items.Add(topModeMenu);

        // Individual card toggles
        var songCfg = cfg.Widgets["song"];
        var showSongItem = new Wf.ToolStripMenuItem(isIslandMode ? "显示顶部灵动岛" : "显示顶部音乐耳机卡片") { Checked = songCfg.Visible };
        showSongItem.Click += (_, _) => _configStore.Update(c => c.Widgets["song"].Visible = !c.Widgets["song"].Visible);
        menu.Items.Add(showSongItem);

        var lyricCfg = cfg.Widgets["lyric"];
        var showLyricItem = new Wf.ToolStripMenuItem("显示桌面歌词") { Checked = lyricCfg.Visible };
        showLyricItem.Click += (_, _) => _configStore.Update(c => c.Widgets["lyric"].Visible = !c.Widgets["lyric"].Visible);
        menu.Items.Add(showLyricItem);

        var hideTopItem = new Wf.ToolStripMenuItem(isIslandMode ? "隐藏顶部灵动岛（只保留歌词）  Ctrl+Alt+H" : "隐藏顶部卡片（只保留歌词）  Ctrl+Alt+H")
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

        var subLineMenu = new Wf.ToolStripMenuItem("副歌词显示");
        string curSubMode = cfg.Lyric.SubLineMode ?? (cfg.Lyric.ShowTranslation ? "translation" : "off");
        AddSubLineModeItem(subLineMenu, "关闭", "off", curSubMode);
        AddSubLineModeItem(subLineMenu, "仅中文翻译", "translation", curSubMode);
        AddSubLineModeItem(subLineMenu, "仅音译（罗马音）", "romanization", curSubMode);
        AddSubLineModeItem(subLineMenu, "翻译 + 音译", "both", curSubMode);
        menu.Items.Add(subLineMenu);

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
            var (sx, sy, sw, sh) = AppConfig.GetDefaultWidgetBounds("song");
            c.Widgets["song"].X = sx;
            c.Widgets["song"].Y = sy;
            c.Widgets["song"].Width = sw;
            c.Widgets["song"].Height = sh;
            c.Widgets["song"].Locked = true;

            var (lx, ly, lw, lh) = AppConfig.GetDefaultWidgetBounds("lyric");
            c.Widgets["lyric"].X = lx;
            c.Widgets["lyric"].Y = ly;
            c.Widgets["lyric"].Width = lw;
            c.Widgets["lyric"].Height = lh;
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

    private void AddSubLineModeItem(Wf.ToolStripMenuItem parent, string label, string mode, string currentMode)
    {
        var item = new Wf.ToolStripMenuItem(label)
        {
            Checked = string.Equals(currentMode, mode, StringComparison.OrdinalIgnoreCase)
        };
        item.Click += (_, _) => _configStore.Update(c =>
        {
            c.Lyric.SubLineMode = mode;
            c.Lyric.ShowTranslation = !string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase);
        });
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
