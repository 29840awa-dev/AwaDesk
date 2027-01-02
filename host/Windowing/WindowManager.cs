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

namespace AwaDesk.Windowing;

public sealed class WindowManager : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly IpcBridge _ipc;
    private readonly string _wwwrootPath;
    private readonly string _cacheRootPath;
    private readonly string _webViewUserDataDir;
    private readonly Dictionary<string, HostWidgetDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double X, double Y)> _ephemeralPositionOverrides = new(StringComparer.OrdinalIgnoreCase);

    private CoreWebView2Environment? _sharedEnv;
    private SettingsWindow? _settingsWindow;
    private bool _settingsOpening;
    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _zOrderTimer;
    private int _zOrderRetryCount;
    private int _fullscreenPollCounter;
    private bool _isFullscreenAppActive;
    private bool _disposed;

    public WindowManager(ConfigStore configStore, IpcBridge ipc, string wwwrootPath, string cacheRootPath)
    {
        _configStore = configStore;
        _ipc = ipc;
        _wwwrootPath = wwwrootPath;
        _cacheRootPath = cacheRootPath;
        _webViewUserDataDir = Path.Combine(configStore.DataDirectory, "WebView2Data");

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += OnAnimationTick;

        _zOrderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _zOrderTimer.Tick += (_, _) => EnsureWidgetsTopMost();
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

        foreach (var kv in _descriptors)
        {
            string id = kv.Key;
            var desc = kv.Value;

            if (!config.Widgets.TryGetValue(id, out var widgetCfg) || !widgetCfg.Visible)
            {
                CloseWidget(id);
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
        if (_disposed || _windows.Count == 0) return;

        var cfg = _configStore.Current;
        if (cfg.General.AutoHideOnFullscreen)
        {
            _fullscreenPollCounter++;
            if (_fullscreenPollCounter >= 30) // ~480ms
            {
                _fullscreenPollCounter = 0;
                _isFullscreenAppActive = IsForegroundAppFullscreen();
            }
        }
        else
        {
            _isFullscreenAppActive = false;
        }

        bool altHeld = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
        bool hasCursor = NativeMethods.GetCursorPos(out var pt);

        bool forceHideTopCards = cfg.General.TopCardsHidden ||
                                 (cfg.General.AutoHideOnFullscreen && _isFullscreenAppActive);
        bool forceHideLyric = cfg.General.AutoHideOnFullscreen &&
                              cfg.General.HideLyricOnFullscreen &&
                              _isFullscreenAppActive;

        foreach (var win in _windows.Values)
        {
            bool forceHidden = win.HideWithTopCards ? forceHideTopCards : forceHideLyric;
            bool altInteractive = !forceHidden && win.AllowAltDrag && altHeld;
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

    private bool IsForegroundAppFullscreen()
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out int quns) == 0 &&
                quns == NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN)
            {
                return true;
            }

            IntPtr fg = NativeMethods.GetForegroundWindow();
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
                return false;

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

            int screenW = NativeMethods.GetSystemMetrics(0);
            int screenH = NativeMethods.GetSystemMetrics(1);
            if (screenW <= 0 || screenH <= 0) return false;

            if (!NativeMethods.GetWindowRect(fg, out var r)) return false;

            // Covers full primary screen including taskbar (normal maximized apps stop above taskbar)
            return r.Left <= 0 && r.Top <= 0 && r.Right >= screenW && r.Bottom >= screenH;
        }
        catch
        {
            return false;
        }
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
        _animTimer.Stop();
        _zOrderTimer.Stop();
        CloseSettingsWindow();
        foreach (var id in _windows.Keys.ToList())
        {
            CloseWidget(id);
        }
    }
}
