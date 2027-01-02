using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using AwaDesk.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Wf = System.Windows.Forms;

namespace AwaDesk.Windowing;

public sealed record MonitorDisplayInfo(
    string DeviceName,
    string Label,
    bool IsPrimary,
    int Width,
    int Height);

public sealed class WindowManager : IDisposable
{
    private const double IslandLogicalWidth = 760.0;
    private const double IslandLogicalHeight = 300.0;
    private const double IslandCenterSnapPx = 24.0;

    private readonly Dispatcher _dispatcher;
    private readonly ConfigStore _configStore;
    private readonly IpcBridge _ipc;
    private readonly string _wwwrootPath;
    private readonly string _cacheRootPath;
    private readonly string _webViewUserDataDir;
    private readonly Dictionary<string, HostWidgetDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double X, double Y)> _ephemeralPositionOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fullscreenMonitorDevices = new(StringComparer.OrdinalIgnoreCase);

    private CoreWebView2Environment? _sharedEnv;
    private SettingsWindow? _settingsWindow;
    private bool _settingsOpening;
    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _zOrderTimer;
    private int _zOrderRetryCount;
    private int _fullscreenPollCounter;

    // Dynamic Island 60Hz hover/click-through arbitration state
    private bool _islandExpanded;
    private bool _islandHoverPublished;
    private bool _lastSentIslandExpanded;
    private bool _lastSentIslandForceHidden;
    private bool _lastSentIslandPicking;
    private long _islandHoverEnterTickMs;
    private long _islandLeaveTickMs;
    private volatile bool _islandPointerCaptured;
    private bool _islandSuppressExpandUntilLeave;
    private bool _wasIslandDragging;

    // Native 60Hz drag-out position picker state (from Settings Center)
    private bool _islandPickingPosition;
    private Rectangle _islandPickOrigBounds;
    private bool _islandPickHasOrigBounds;
    private bool _islandPickLastOutside;

    private bool _disposed;

    public WindowManager(ConfigStore configStore, IpcBridge ipc, string wwwrootPath, string cacheRootPath)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _configStore = configStore;
        _ipc = ipc;
        _wwwrootPath = wwwrootPath;
        _cacheRootPath = cacheRootPath;
        _webViewUserDataDir = Path.Combine(configStore.DataDirectory, "WebView2Data");

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += OnAnimationTick;

        _zOrderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _zOrderTimer.Tick += (_, _) => EnsureWidgetsTopMost();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void RegisterWidget(HostWidgetDescriptor descriptor)
    {
        _descriptors[descriptor.Id] = descriptor;
    }

    public void SetEphemeralPositionOverride(string widgetId, double x, double y)
    {
        _ephemeralPositionOverrides[widgetId] = (x, y);
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_webViewUserDataDir);
        var envOptions = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding"
        };
        _sharedEnv = await CoreWebView2Environment.CreateAsync(null, _webViewUserDataDir, envOptions);

        await SyncWindowsWithConfigAsync(_configStore.Current);
        _animTimer.Start();
        _zOrderTimer.Start();
    }

    public async Task SyncWindowsWithConfigAsync(AppConfig config)
    {
        if (_disposed || _sharedEnv is null) return;

        bool isIslandMode = string.Equals(config.General.TopCardMode, "island", StringComparison.OrdinalIgnoreCase);
        bool topCardVisible = config.Widgets.TryGetValue("song", out var songCfg) && songCfg.Visible;

        bool ShouldBeOpen(string id, HostWidgetDescriptor desc)
        {
            if (desc.IsDynamicIsland)
            {
                return isIslandMode && topCardVisible;
            }
            if (string.Equals(id, "song", StringComparison.OrdinalIgnoreCase))
            {
                return !isIslandMode && topCardVisible;
            }
            return config.Widgets.TryGetValue(id, out var wc) && wc.Visible;
        }

        // First close widgets that should no longer be visible so Bento <-> Island switching never overlaps.
        foreach (var kv in _descriptors)
        {
            if (!ShouldBeOpen(kv.Key, kv.Value))
            {
                CloseWidget(kv.Key);
            }
        }

        foreach (var kv in _descriptors)
        {
            string id = kv.Key;
            var desc = kv.Value;

            if (!ShouldBeOpen(id, desc))
            {
                continue;
            }

            if (desc.IsDynamicIsland)
            {
                bool isFreePos = string.Equals(config.Island.PositionMode, "free", StringComparison.OrdinalIgnoreCase);
                if (_windows.TryGetValue(id, out var existingIsland))
                {
                    existingIsland.IsIslandFreePosition = isFreePos;
                    if (!_islandPickingPosition)
                    {
                        existingIsland.ApplyBounds(ComputeIslandBounds(config.Island, existingIsland.Hwnd));
                    }
                }
                else
                {
                    ResetIslandRuntimeState();
                    Rectangle bounds = ComputeIslandBounds(config.Island, IntPtr.Zero);
                    var effectiveCfg = new WidgetInstanceConfig
                    {
                        Visible = true,
                        X = bounds.Left,
                        Y = bounds.Top,
                        Width = bounds.Width,
                        Height = bounds.Height,
                        Locked = true,
                        ClickThrough = true,
                        HoverAutoHide = false,
                        HideWithTopCards = true
                    };

                    var win = new WidgetWindow(desc, effectiveCfg, _ipc, _wwwrootPath, _cacheRootPath)
                    {
                        IsIslandFreePosition = isFreePos
                    };
                    win.BoundsMoved += OnWidgetMoved;
                    _windows[id] = win;
                    _ipc.RegisterTarget(win);
                    win.Show();
                    win.ApplyBounds(ComputeIslandBounds(config.Island, win.Hwnd));
                    await win.InitializeWebViewAsync(_sharedEnv);
                }
                continue;
            }

            if (!config.Widgets.TryGetValue(id, out var widgetCfg))
            {
                continue;
            }

            if (_windows.TryGetValue(id, out var existing))
            {
                bool hasOverride = _ephemeralPositionOverrides.ContainsKey(id);
                existing.ApplyConfig(widgetCfg, applyPosition: !hasOverride);
            }
            else
            {
                var effectiveCfg = new WidgetInstanceConfig
                {
                    Visible = widgetCfg.Visible,
                    X = _ephemeralPositionOverrides.TryGetValue(id, out var ov) ? ov.X : widgetCfg.X,
                    Y = _ephemeralPositionOverrides.TryGetValue(id, out ov) ? ov.Y : widgetCfg.Y,
                    Width = widgetCfg.Width,
                    Height = widgetCfg.Height,
                    Locked = widgetCfg.Locked,
                    ClickThrough = widgetCfg.ClickThrough,
                    HoverAutoHide = widgetCfg.HoverAutoHide,
                    HideWithTopCards = widgetCfg.HideWithTopCards
                };

                var win = new WidgetWindow(desc, effectiveCfg, _ipc, _wwwrootPath, _cacheRootPath);
                win.BoundsMoved += OnWidgetMoved;
                _windows[id] = win;
                _ipc.RegisterTarget(win);
                win.Show();
                await win.InitializeWebViewAsync(_sharedEnv);
            }
        }

        EnsureWidgetsTopMost();
    }

    public void UpdateIslandHitbox(IslandHitbox hitbox)
    {
        if (_windows.TryGetValue("island", out var win))
        {
            win.SetIslandHitbox(hitbox);
        }
    }

    public void SetIslandPointerCapture(bool active)
    {
        _islandPointerCaptured = active;
    }

    public void SetIslandHorizontalPreset(string preset)
    {
        if (_disposed) return;

        var cfg = _configStore.Current;
        var screen = ResolveTargetScreen(cfg.Island.MonitorDeviceName);
        Rectangle sb = screen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        int winW = _windows.TryGetValue("island", out var win) && !win.IsDisposed
            ? win.Width
            : ComputeIslandBounds(cfg.Island, IntPtr.Zero).Width;

        double centerLeft = sb.Left + (sb.Width - winW) / 2.0;
        double minOffset = sb.Left - centerLeft;
        double maxOffset = Math.Max(sb.Left, sb.Right - winW) - centerLeft;

        string norm = (preset ?? "center").Trim().ToLowerInvariant();
        double rawOffset = norm switch
        {
            "left" => -sb.Width * 0.25,
            "right" => sb.Width * 0.25,
            _ => 0.0
        };
        double clampedOffset = norm == "center"
            ? 0.0
            : Math.Round(Math.Clamp(rawOffset, minOffset, maxOffset));

        _configStore.Update(c =>
        {
            c.Island.PositionMode = "top";
            c.Island.HorizontalOffsetPx = clampedOffset;
        });
    }

    public void StartIslandPositionPick()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(StartIslandPositionPick);
            return;
        }

        if (_windows.TryGetValue("island", out var islandWin) && !islandWin.IsDisposed)
        {
            _islandPickOrigBounds = islandWin.Bounds;
            _islandPickHasOrigBounds = true;
        }
        else
        {
            _islandPickHasOrigBounds = false;
        }

        _islandPickingPosition = true;
        _islandPickLastOutside = false;

        // Force collapse during position pick
        _islandExpanded = false;
        _islandHoverEnterTickMs = 0;
        _islandLeaveTickMs = 0;
        _islandPointerCaptured = false;
        PublishIslandHoverIfChanged(expanded: false, forceHidden: false);

        SendIslandPickState(active: true, outside: false);
    }

    private void CancelIslandPositionPick(bool notifySettings = true)
    {
        if (!_islandPickingPosition) return;
        _islandPickingPosition = false;
        _islandPickLastOutside = false;
        _islandSuppressExpandUntilLeave = true;

        if (_islandPickHasOrigBounds &&
            _windows.TryGetValue("island", out var islandWin) &&
            !islandWin.IsDisposed)
        {
            islandWin.ApplyBounds(_islandPickOrigBounds);
        }

        if (notifySettings)
        {
            SendIslandPickState(active: false, outside: false, cancelled: true);
        }
    }

    private void SendIslandPickState(bool active, bool outside, bool? placed = null, bool? cancelled = null)
    {
        _ipc.SendTo(SettingsWindow.TargetId, "settings:islandPickState", new
        {
            active,
            outside,
            placed,
            cancelled
        });
    }

    private static Rectangle ComputeIslandPickBounds(NativeMethods.POINT pt, IntPtr islandHwnd)
    {
        var screen = Wf.Screen.FromPoint(new Point(pt.X, pt.Y))
                     ?? Wf.Screen.PrimaryScreen
                     ?? Wf.Screen.AllScreens.FirstOrDefault();
        Rectangle sb = screen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        uint dpi = 0;
        try
        {
            if (islandHwnd != IntPtr.Zero)
            {
                dpi = NativeMethods.GetDpiForWindow(islandHwnd);
            }
            if (dpi == 0)
            {
                dpi = NativeMethods.GetDpiForSystem();
            }
        }
        catch { }

        double scale = dpi > 0 ? Math.Clamp(dpi / 96.0, 1.0, 4.0) : 1.0;
        int winW = Math.Clamp((int)Math.Round(IslandLogicalWidth * scale), 60, Math.Max(60, sb.Width));
        int winH = Math.Clamp((int)Math.Round(IslandLogicalHeight * scale), 40, Math.Max(40, sb.Height));

        int maxLeft = Math.Max(sb.Left, sb.Right - winW);
        int maxTop = Math.Max(sb.Top, sb.Bottom - winH);
        int rawX = pt.X - winW / 2;
        int rawY = pt.Y - (int)Math.Round(22.0 * scale);
        int x = Math.Clamp(rawX, sb.Left, maxLeft);
        int y = Math.Clamp(rawY, sb.Top, maxTop);
        return new Rectangle(x, y, winW, winH);
    }

    private void TickIslandPositionPick(bool hasCursor, NativeMethods.POINT pt, bool leftDown)
    {
        bool escDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
        if (escDown)
        {
            CancelIslandPositionPick(notifySettings: true);
            return;
        }

        if (_settingsWindow is null || _settingsWindow.IsDisposed || !_settingsWindow.IsHandleCreated)
        {
            CancelIslandPositionPick(notifySettings: false);
            return;
        }

        bool hasSettingsRect = NativeMethods.GetWindowRect(_settingsWindow.Handle, out var settingsRect);
        bool outside = hasCursor && (!hasSettingsRect ||
            pt.X < settingsRect.Left || pt.X > settingsRect.Right ||
            pt.Y < settingsRect.Top || pt.Y > settingsRect.Bottom);

        WidgetWindow? islandWin = _windows.TryGetValue("island", out var w) && !w.IsDisposed ? w : null;

        if (leftDown)
        {
            if (outside)
            {
                if (islandWin is not null)
                {
                    Rectangle previewBounds = ComputeIslandPickBounds(pt, islandWin.Hwnd);
                    islandWin.ApplyBounds(previewBounds);
                }
            }
            else if (_islandPickHasOrigBounds && islandWin is not null)
            {
                islandWin.ApplyBounds(_islandPickOrigBounds);
            }

            if (outside != _islandPickLastOutside)
            {
                _islandPickLastOutside = outside;
                SendIslandPickState(active: true, outside: outside);
            }
            return;
        }

        // Left button released: commit if outside Settings window, cancel if inside
        _islandPickingPosition = false;
        _islandPickLastOutside = false;
        _islandSuppressExpandUntilLeave = true;

        if (outside && hasCursor)
        {
            Rectangle finalBounds = ComputeIslandPickBounds(pt, islandWin?.Hwnd ?? IntPtr.Zero);
            var dropScreen = Wf.Screen.FromPoint(new Point(pt.X, pt.Y)) ?? Wf.Screen.PrimaryScreen;
            double anchorX = Math.Round(finalBounds.Left + finalBounds.Width / 2.0);
            double anchorY = finalBounds.Top;

            _configStore.Update(c =>
            {
                c.Island.PositionMode = "free";
                c.Island.FreeAnchorX = anchorX;
                c.Island.FreeAnchorY = anchorY;
                if (dropScreen is not null)
                {
                    c.Island.MonitorDeviceName = dropScreen.DeviceName;
                }
            });

            SendIslandPickState(active: false, outside: true, placed: true);
        }
        else
        {
            if (_islandPickHasOrigBounds && islandWin is not null)
            {
                islandWin.ApplyBounds(_islandPickOrigBounds);
            }
            SendIslandPickState(active: false, outside: false, cancelled: true);
        }
    }

    public IReadOnlyList<MonitorDisplayInfo> GetMonitorInfos()
    {
        var screens = Wf.Screen.AllScreens;
        if (screens.Length == 0) return Array.Empty<MonitorDisplayInfo>();

        var ordered = screens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.Left)
            .ThenBy(s => s.Bounds.Top)
            .ToArray();

        var result = new List<MonitorDisplayInfo>(ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
        {
            var s = ordered[i];
            int idx = i + 1;
            string label = s.Primary
                ? $"显示器 {idx}（主屏 · {s.Bounds.Width}×{s.Bounds.Height}）"
                : $"显示器 {idx}（{s.Bounds.Width}×{s.Bounds.Height}）";
            result.Add(new MonitorDisplayInfo(
                DeviceName: s.DeviceName,
                Label: label,
                IsPrimary: s.Primary,
                Width: s.Bounds.Width,
                Height: s.Bounds.Height));
        }
        return result;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            RepositionIslandWindow(_configStore.Current);
        });
    }

    private void RepositionIslandWindow(AppConfig config)
    {
        if (_islandPickingPosition) return;
        if (_windows.TryGetValue("island", out var win) && !win.IsDisposed)
        {
            win.ApplyBounds(ComputeIslandBounds(config.Island, win.Hwnd));
        }
    }

    private static bool IsIslandFreeMode(IslandConfig cfg) =>
        string.Equals(cfg.PositionMode, "free", StringComparison.OrdinalIgnoreCase) &&
        cfg.FreeAnchorX.HasValue && cfg.FreeAnchorY.HasValue &&
        double.IsFinite(cfg.FreeAnchorX.Value) && double.IsFinite(cfg.FreeAnchorY.Value);

    private static Wf.Screen? ResolveTargetScreen(string? monitorDeviceName)
    {
        var screens = Wf.Screen.AllScreens;
        if (screens.Length == 0) return Wf.Screen.PrimaryScreen;

        if (!string.IsNullOrWhiteSpace(monitorDeviceName))
        {
            string target = monitorDeviceName.Trim();
            foreach (var s in screens)
            {
                if (string.Equals(s.DeviceName, target, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
        }

        return Wf.Screen.PrimaryScreen ?? screens[0];
    }

    private static Rectangle ComputeIslandBounds(IslandConfig islandCfg, IntPtr hwnd)
    {
        bool isFree = IsIslandFreeMode(islandCfg);
        Wf.Screen? screen = isFree
            ? (Wf.Screen.FromPoint(new Point(
                   (int)Math.Round(islandCfg.FreeAnchorX!.Value),
                   (int)Math.Round(islandCfg.FreeAnchorY!.Value)))
               ?? Wf.Screen.PrimaryScreen
               ?? Wf.Screen.AllScreens.FirstOrDefault())
            : ResolveTargetScreen(islandCfg.MonitorDeviceName);
        Rectangle screenBounds = screen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        uint dpi = 0;
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                dpi = NativeMethods.GetDpiForWindow(hwnd);
            }
            if (dpi == 0)
            {
                dpi = NativeMethods.GetDpiForSystem();
            }
        }
        catch { }

        double scale = dpi > 0 ? Math.Clamp(dpi / 96.0, 1.0, 4.0) : 1.0;
        int winW = Math.Clamp((int)Math.Round(IslandLogicalWidth * scale), 60, Math.Max(60, screenBounds.Width));
        int winH = Math.Clamp((int)Math.Round(IslandLogicalHeight * scale), 40, Math.Max(40, screenBounds.Height));

        int maxLeft = Math.Max(screenBounds.Left, screenBounds.Right - winW);
        if (isFree)
        {
            int maxTop = Math.Max(screenBounds.Top, screenBounds.Bottom - winH);
            int freeX = (int)Math.Clamp(
                Math.Round(islandCfg.FreeAnchorX!.Value - winW / 2.0),
                screenBounds.Left,
                maxLeft);
            int freeY = (int)Math.Clamp(
                Math.Round(islandCfg.FreeAnchorY!.Value),
                screenBounds.Top,
                maxTop);
            return new Rectangle(freeX, freeY, winW, winH);
        }

        int y = screenBounds.Top;
        double centerLeft = screenBounds.Left + (screenBounds.Width - winW) / 2.0;
        int x = (int)Math.Clamp(Math.Round(centerLeft + islandCfg.HorizontalOffsetPx), screenBounds.Left, maxLeft);

        return new Rectangle(x, y, winW, winH);
    }

    private void ResetIslandRuntimeState()
    {
        _islandExpanded = false;
        _islandHoverPublished = false;
        _lastSentIslandExpanded = false;
        _lastSentIslandForceHidden = false;
        _lastSentIslandPicking = false;
        _islandHoverEnterTickMs = 0;
        _islandLeaveTickMs = 0;
        _islandPointerCaptured = false;
        _islandSuppressExpandUntilLeave = false;
        _wasIslandDragging = false;
    }

    public ScreenRect? TryGetWidgetScreenRect(string widgetId)
    {
        return _windows.TryGetValue(widgetId, out var win)
            ? win.TryGetScreenRectThreadSafe()
            : null;
    }

    public void StartDrag(string widgetId)
    {
        if (_windows.TryGetValue(widgetId, out var win))
        {
            win.RunOnUiThread(() => win.StartNativeDrag());
        }
    }

    public void CloseWidget(string widgetId)
    {
        if (_windows.Remove(widgetId, out var win))
        {
            if (win.IsDynamicIsland)
            {
                ResetIslandRuntimeState();
            }
            _ipc.UnregisterTarget(widgetId);
            try { win.Close(); } catch { }
        }
    }

    public async Task OpenSettingsWindowAsync(Icon? appIcon = null)
    {
        if (_disposed || _sharedEnv is null) return;

        if (_settingsWindow is not null && !_settingsWindow.IsDisposed)
        {
            _settingsWindow.BringToFrontSafely();
            return;
        }

        if (_settingsOpening) return;
        _settingsOpening = true;
        try
        {
            var win = new SettingsWindow(_ipc, _wwwrootPath, _cacheRootPath, appIcon);
            win.FormClosed += (_, _) =>
            {
                CancelIslandPositionPick(notifySettings: false);
                _ipc.UnregisterTarget(SettingsWindow.TargetId);
                if (ReferenceEquals(_settingsWindow, win))
                {
                    _settingsWindow = null;
                }
            };

            _settingsWindow = win;
            _ipc.RegisterTarget(win);
            win.Show();
            win.Activate();
            await win.InitializeWebViewAsync(_sharedEnv);
        }
        catch
        {
            CloseSettingsWindow();
        }
        finally
        {
            _settingsOpening = false;
        }
    }

    public void CloseSettingsWindow()
    {
        var win = _settingsWindow;
        _settingsWindow = null;
        if (win is null) return;
        _ipc.UnregisterTarget(SettingsWindow.TargetId);
        try
        {
            if (!win.IsDisposed)
            {
                win.Close();
            }
        }
        catch { }
    }

    private void OnWidgetMoved(string widgetId, double x, double y)
    {
        if (_descriptors.TryGetValue(widgetId, out var desc) && desc.IsDynamicIsland)
        {
            var cfg = _configStore.Current;
            bool isFreePos = string.Equals(cfg.Island.PositionMode, "free", StringComparison.OrdinalIgnoreCase);

            var fallbackBounds = ComputeIslandBounds(cfg.Island, IntPtr.Zero);
            int winW = _windows.TryGetValue(widgetId, out var win) && !win.IsDisposed
                ? win.Width
                : fallbackBounds.Width;
            int winH = win is not null && !win.IsDisposed
                ? win.Height
                : fallbackBounds.Height;

            if (isFreePos)
            {
                var targetScreen = Wf.Screen.FromPoint(new Point(
                                       (int)Math.Round(x + winW / 2.0),
                                       (int)Math.Round(y)))
                                   ?? Wf.Screen.PrimaryScreen;
                Rectangle freeSb = targetScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                double clampedX = Math.Clamp(x, freeSb.Left, Math.Max(freeSb.Left, freeSb.Right - winW));
                double clampedY = Math.Clamp(y, freeSb.Top, Math.Max(freeSb.Top, freeSb.Bottom - winH));

                double anchorX = Math.Round(clampedX + winW / 2.0);
                double anchorY = Math.Round(clampedY);

                _configStore.Update(c =>
                {
                    c.Island.FreeAnchorX = anchorX;
                    c.Island.FreeAnchorY = anchorY;
                    if (targetScreen is not null)
                    {
                        c.Island.MonitorDeviceName = targetScreen.DeviceName;
                    }
                });
                return;
            }

            var screen = ResolveTargetScreen(cfg.Island.MonitorDeviceName);
            Rectangle sb = screen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

            double centerLeft = sb.Left + (sb.Width - winW) / 2.0;
            double minOffset = sb.Left - centerLeft;
            double maxOffset = Math.Max(sb.Left, sb.Right - winW) - centerLeft;
            double rawOffset = Math.Clamp(x - centerLeft, minOffset, maxOffset);
            double snappedOffset = Math.Abs(rawOffset) <= IslandCenterSnapPx ? 0.0 : Math.Round(rawOffset);

            _configStore.Update(c => c.Island.HorizontalOffsetPx = snappedOffset);
            return;
        }

        if (_ephemeralPositionOverrides.ContainsKey(widgetId))
        {
            _ephemeralPositionOverrides[widgetId] = (x, y);
            return;
        }

        _configStore.Update(cfg =>
        {
            if (cfg.Widgets.TryGetValue(widgetId, out var wc))
            {
                wc.X = x;
                wc.Y = y;
            }
        });
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (_disposed || (_windows.Count == 0 && !_islandPickingPosition)) return;

        bool altHeld = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
        bool leftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        bool hasCursor = NativeMethods.GetCursorPos(out var pt);

        if (_islandPickingPosition)
        {
            TickIslandPositionPick(hasCursor, pt, leftDown);
        }

        if (_windows.Count == 0) return;

        var cfg = _configStore.Current;
        if (cfg.General.AutoHideOnFullscreen)
        {
            _fullscreenPollCounter++;
            if (_fullscreenPollCounter >= 30) // ~480ms
            {
                _fullscreenPollCounter = 0;
                UpdateFullscreenMonitors();
            }
        }
        else if (_fullscreenMonitorDevices.Count > 0)
        {
            _fullscreenMonitorDevices.Clear();
        }

        foreach (var win in _windows.Values)
        {
            if (win.IsDragging)
            {
                if (hasCursor)
                {
                    win.UpdateActiveDrag(pt, leftDown);
                }
                else if (!leftDown)
                {
                    win.UpdateActiveDrag(default, false);
                }
            }

            bool isScreenFullscreen = cfg.General.AutoHideOnFullscreen && IsWindowOnFullscreenMonitor(win);
            bool forceHidden = win.HideWithTopCards
                ? (cfg.General.TopCardsHidden || isScreenFullscreen)
                : (cfg.General.HideLyricOnFullscreen && isScreenFullscreen);
            bool altInteractive = !forceHidden && win.AllowAltDrag && altHeld;

            if (win.IsDynamicIsland)
            {
                TickDynamicIsland(win, cfg, forceHidden, altInteractive, hasCursor, pt);
                continue;
            }

            bool hoverHidden = false;
            if (!forceHidden && win.HoverAutoHide && !altHeld && !win.IsDragging && hasCursor)
            {
                var rectOpt = win.TryGetScreenRectThreadSafe();
                if (rectOpt.HasValue)
                {
                    var r = rectOpt.Value;
                    if (pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Top && pt.Y <= r.Bottom)
                    {
                        hoverHidden = true;
                    }
                }
            }

            win.SetInteractionState(hoverHidden, forceHidden, altInteractive);
            win.StepOpacity((forceHidden || hoverHidden) ? 0.0 : 1.0);
        }
    }

    private void TickDynamicIsland(
        WidgetWindow win,
        AppConfig cfg,
        bool forceHidden,
        bool altInteractive,
        bool hasCursor,
        NativeMethods.POINT pt)
    {
        if (_wasIslandDragging && !win.IsDragging)
        {
            _islandSuppressExpandUntilLeave = true;
        }
        _wasIslandDragging = win.IsDragging;

        if (_islandPickingPosition)
        {
            _islandExpanded = false;
            _islandHoverEnterTickMs = 0;
            _islandLeaveTickMs = 0;
            _islandPointerCaptured = false;

            bool previewVisible = !forceHidden || _islandPickLastOutside;
            win.SetIslandInteractionState(allowMouseInput: false, forceHidden: !previewVisible, altInteractive: false);
            PublishIslandHoverIfChanged(expanded: false, forceHidden: !previewVisible, picking: _islandPickLastOutside);
            win.StepOpacity(previewVisible ? 1.0 : 0.0);
            return;
        }

        if (forceHidden)
        {
            _islandExpanded = false;
            _islandHoverEnterTickMs = 0;
            _islandLeaveTickMs = 0;
            _islandPointerCaptured = false;

            win.SetIslandInteractionState(allowMouseInput: false, forceHidden: true, altInteractive: false);
            PublishIslandHoverIfChanged(expanded: false, forceHidden: true, picking: false);
            win.StepOpacity(0.0);
            return;
        }

        if (altInteractive || win.IsDragging)
        {
            _islandExpanded = false;
            _islandHoverEnterTickMs = 0;
            _islandLeaveTickMs = 0;
            _islandPointerCaptured = false;

            win.SetIslandInteractionState(allowMouseInput: true, forceHidden: false, altInteractive: altInteractive);
            PublishIslandHoverIfChanged(expanded: false, forceHidden: false, picking: false);
            win.StepOpacity(1.0);
            return;
        }

        bool isFreeMode = IsIslandFreeMode(cfg.Island);
        bool pointerInHitbox = false;
        bool pointerInHitboxX = false;
        double hitboxTop = 0;
        int targetScreenTop = 0;

        if (hasCursor)
        {
            var rectOpt = win.TryGetScreenRectThreadSafe();
            if (rectOpt.HasValue && rectOpt.Value.Width > 0 && rectOpt.Value.Height > 0)
            {
                var winRect = rectOpt.Value;
                targetScreenTop = isFreeMode
                    ? winRect.Top
                    : (ResolveTargetScreen(cfg.Island.MonitorDeviceName)?.Bounds.Top ?? winRect.Top);

                var hb = win.GetIslandHitbox();
                if (hb.ViewportWidth > 0 && hb.ViewportHeight > 0 && hb.Width > 0 && hb.Height > 0)
                {
                    double scaleX = winRect.Width / hb.ViewportWidth;
                    double scaleY = winRect.Height / hb.ViewportHeight;
                    double left = winRect.Left + hb.X * scaleX;
                    double top = winRect.Top + hb.Y * scaleY;
                    double right = left + hb.Width * scaleX;
                    double bottom = top + hb.Height * scaleY;
                    hitboxTop = top;
                    pointerInHitboxX = pt.X >= left && pt.X <= right;
                    pointerInHitbox = pointerInHitboxX && pt.Y >= top && pt.Y <= bottom;
                }
            }
        }

        long now = Environment.TickCount64;
        bool mouseButtonDown =
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0;

        if (!_islandExpanded)
        {
            _islandLeaveTickMs = 0;
            if (_islandSuppressExpandUntilLeave)
            {
                if (!pointerInHitbox)
                {
                    _islandSuppressExpandUntilLeave = false;
                }
                _islandHoverEnterTickMs = 0;
            }
            else
            {
                bool canTriggerExpand = (!isFreeMode && cfg.Island.TopEdgeTriggerOnly)
                    ? (pointerInHitboxX && pt.Y >= targetScreenTop && pt.Y <= targetScreenTop + 4)
                    : pointerInHitbox;

                if (canTriggerExpand && !mouseButtonDown)
                {
                    if (_islandHoverEnterTickMs == 0)
                    {
                        _islandHoverEnterTickMs = now;
                    }

                    if (now - _islandHoverEnterTickMs >= cfg.Island.HoverDwellMs)
                    {
                        _islandExpanded = true;
                        _islandHoverEnterTickMs = 0;
                    }
                }
                else
                {
                    _islandHoverEnterTickMs = 0;
                }
            }
        }
        else
        {
            _islandHoverEnterTickMs = 0;
            // In top-dock floating mode, keep expanded while cursor rests in the narrow top gap directly above the card
            // (so TopEdgeTriggerOnly expansion at y<=4 does not immediately start collapsing before moving down).
            bool pointerInTopBridge = !isFreeMode &&
                                      pointerInHitboxX &&
                                      pt.Y >= targetScreenTop &&
                                      pt.Y <= hitboxTop;
            if (pointerInHitbox || pointerInTopBridge || _islandPointerCaptured)
            {
                _islandLeaveTickMs = 0;
            }
            else
            {
                if (_islandLeaveTickMs == 0)
                {
                    _islandLeaveTickMs = now;
                }

                if (now - _islandLeaveTickMs >= cfg.Island.CollapseDelayMs)
                {
                    _islandExpanded = false;
                    _islandLeaveTickMs = 0;
                    _islandPointerCaptured = false;
                }
            }
        }

        // Zero-dead-zone click-through:
        // - Collapsed: always click-through unless Alt-dragging (handled above).
        // - Expanded: interactive ONLY while cursor is inside hitbox or pointer-captured (e.g. volume/seek drag).
        //   Immediately restores click-through the tick cursor leaves hitbox so adjacent browser tabs stay clickable.
        bool allowMouseInput = _islandExpanded && (pointerInHitbox || _islandPointerCaptured);

        win.SetIslandInteractionState(allowMouseInput, forceHidden: false, altInteractive: false);
        PublishIslandHoverIfChanged(expanded: _islandExpanded, forceHidden: false, picking: false);
        win.StepOpacity(1.0);
    }

    private void PublishIslandHoverIfChanged(bool expanded, bool forceHidden, bool picking = false)
    {
        if (_islandHoverPublished &&
            _lastSentIslandExpanded == expanded &&
            _lastSentIslandForceHidden == forceHidden &&
            _lastSentIslandPicking == picking)
        {
            return;
        }

        _islandHoverPublished = true;
        _lastSentIslandExpanded = expanded;
        _lastSentIslandForceHidden = forceHidden;
        _lastSentIslandPicking = picking;
        _ipc.Publish("island:hover", new { expanded, forceHidden, picking }, sticky: true);
    }

    private bool IsWindowOnFullscreenMonitor(WidgetWindow win)
    {
        if (_fullscreenMonitorDevices.Count == 0) return false;
        try
        {
            Wf.Screen? screen = null;
            var rectOpt = win.TryGetScreenRectThreadSafe();
            if (rectOpt.HasValue)
            {
                var r = rectOpt.Value;
                screen = Wf.Screen.FromRectangle(new Rectangle(r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height)));
            }
            else if (win.Hwnd != IntPtr.Zero)
            {
                screen = Wf.Screen.FromHandle(win.Hwnd);
            }

            return screen is not null && _fullscreenMonitorDevices.Contains(screen.DeviceName);
        }
        catch
        {
            return false;
        }
    }

    private void UpdateFullscreenMonitors()
    {
        _fullscreenMonitorDevices.Clear();
        try
        {
            bool d3dFull = NativeMethods.SHQueryUserNotificationState(out int quns) == 0 &&
                           quns == NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN;

            IntPtr fg = NativeMethods.GetForegroundWindow();
            bool validFg = IsExternalVisibleForegroundWindow(fg);

            if (validFg && NativeMethods.GetWindowRect(fg, out var r))
            {
                foreach (var screen in Wf.Screen.AllScreens)
                {
                    var sb = screen.Bounds;
                    // Covers full monitor including taskbar (normal maximized apps stop above taskbar)
                    if (r.Left <= sb.Left && r.Top <= sb.Top && r.Right >= sb.Right && r.Bottom >= sb.Bottom)
                    {
                        _fullscreenMonitorDevices.Add(screen.DeviceName);
                    }
                }

                if (_fullscreenMonitorDevices.Count == 0 && d3dFull)
                {
                    var fgScreen = Wf.Screen.FromHandle(fg);
                    if (fgScreen is not null)
                    {
                        _fullscreenMonitorDevices.Add(fgScreen.DeviceName);
                    }
                }
            }
            else if (d3dFull)
            {
                var primary = Wf.Screen.PrimaryScreen;
                if (primary is not null)
                {
                    _fullscreenMonitorDevices.Add(primary.DeviceName);
                }
            }
        }
        catch { }
    }

    private bool IsExternalVisibleForegroundWindow(IntPtr fg)
    {
        if (fg == IntPtr.Zero ||
            fg == NativeMethods.GetDesktopWindow() ||
            fg == NativeMethods.GetShellWindow())
        {
            return false;
        }

        foreach (var win in _windows.Values)
        {
            if (win.Hwnd == fg) return false;
        }

        if (_settingsWindow is not null && !_settingsWindow.IsDisposed && _settingsWindow.IsHandleCreated && _settingsWindow.Handle == fg)
        {
            return false;
        }

        if (!NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
        {
            return false;
        }

        var cls = new StringBuilder(64);
        if (NativeMethods.GetClassName(fg, cls, cls.Capacity) > 0)
        {
            string c = cls.ToString();
            if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "NotifyIconOverflowWindow"
                or "TopLevelWindowForOverflowXamlIsland")
            {
                return false;
            }
        }

        return true;
    }

    public void EnsureWidgetsTopMost()
    {
        if (_disposed || _windows.Count == 0) return;

        try
        {
            var activeTargets = new Dictionary<IntPtr, WidgetWindow>();
            foreach (var win in _windows.Values)
            {
                if (win.Hwnd != IntPtr.Zero && !win.IsForceHidden)
                {
                    activeTargets[win.Hwnd] = win;
                }
            }
            if (activeTargets.Count == 0) return;

            bool seenNormalWindow = false;
            var demoted = new List<IntPtr>();

            NativeMethods.EnumWindows((hWnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                    return true;

                int ex = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
                bool isTopMost = (ex & NativeMethods.WS_EX_TOPMOST) != 0;

                if (activeTargets.ContainsKey(hWnd))
                {
                    if (!isTopMost || seenNormalWindow)
                    {
                        demoted.Add(hWnd);
                    }
                    return true;
                }

                if (isTopMost) return true;

                if (!seenNormalWindow)
                {
                    if (NativeMethods.GetWindowRect(hWnd, out var r) &&
                        r.Width > 80 && r.Height > 80)
                    {
                        seenNormalWindow = true;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (demoted.Count == 0)
            {
                _zOrderRetryCount = 0;
                return;
            }

            const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                               NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
            bool forceReinsert = _zOrderRetryCount >= 1;

            foreach (var hwnd in demoted)
            {
                if (forceReinsert)
                {
                    NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                }
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            }

            _zOrderRetryCount = Math.Min(_zOrderRetryCount + 1, 3);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _animTimer.Stop();
        _zOrderTimer.Stop();
        CloseSettingsWindow();
        foreach (var id in _windows.Keys.ToList())
        {
            CloseWidget(id);
        }
    }
}
