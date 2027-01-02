using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using AwaDesk.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AwaDesk.Windowing;

public sealed record HostWidgetDescriptor(
    string Id,
    string Title,
    string Route,
    IReadOnlyCollection<string> SubscribedTopics,
    bool AllowAltDrag = false,
    bool IsDynamicIsland = false);

public readonly record struct IslandHitbox(
    double X,
    double Y,
    double Width,
    double Height,
    double ViewportWidth,
    double ViewportHeight);

/// <summary>
/// Native Win32 borderless transparent host window (WinForms Form + DwmExtendFrameIntoClientArea(-1)
/// + Microsoft.Web.WebView2.WinForms.WebView2).
/// Using a plain Win32 Form instead of WPF Window avoids WPF HwndTarget stripping WS_EX_LAYERED
/// in WM_STYLECHANGING, guaranteeing true OS-level click-through (WS_EX_LAYERED | WS_EX_TRANSPARENT)
/// and hardware-accelerated 60 FPS LWA_ALPHA opacity fading.
/// </summary>
public sealed class WidgetWindow : Form, IIpcTarget
{
    public const string VirtualHostName = "awadesk.local";
    public const string CacheVirtualHostName = "awadesk-cache.local";

    private readonly IpcBridge _ipc;
    private readonly WebView2 _webView;
    private readonly string _wwwrootPath;
    private readonly string _cacheRootPath;
    private readonly string _route;
    private bool _clickThrough;
    private bool _hoverHidden;
    private bool _forceHidden;
    private bool _altInteractive;
    private bool _islandAllowMouseInput;
    private bool _locked;
    private bool _isDragging;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private int _dragStartWinX;
    private int _dragStartWinY;
    private int _dragPinnedTop;
    private int _dragPinnedHeight;
    private readonly object _hitboxLock = new();
    private IslandHitbox _islandHitbox = new(250, 0, 260, 56, 760, 300);
    private IntPtr _hwnd;
    private volatile bool _webViewReady;
    private double _currentAlpha = 1.0;
    private byte _lastAppliedAlphaByte = 255;

    public string WidgetId { get; }
    public IReadOnlyCollection<string> SubscribedTopics { get; }
    public bool AllowAltDrag { get; }
    public bool IsDynamicIsland { get; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsIslandFreePosition { get; set; }
    public bool IsWebViewReady => _webViewReady;
    public IntPtr Hwnd => _hwnd;
    public bool IsDragging => _isDragging;
    public bool IsForceHidden => _forceHidden;
    public bool HoverAutoHide { get; private set; }
    public bool HideWithTopCards { get; private set; }

    public event Action<string, double, double>? BoundsMoved;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_LAYERED |
                          NativeMethods.WS_EX_TOOLWINDOW |
                          NativeMethods.WS_EX_NOACTIVATE |
                          NativeMethods.WS_EX_TOPMOST;
            if (IsDynamicIsland
                ? (!_islandAllowMouseInput || _forceHidden)
                : ((_clickThrough && _locked) || _hoverHidden || _forceHidden))
            {
                cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT;
            }
            return cp;
        }
    }

    public WidgetWindow(
        HostWidgetDescriptor descriptor,
        WidgetInstanceConfig config,
        IpcBridge ipc,
        string wwwrootPath,
        string cacheRootPath)
    {
        WidgetId = descriptor.Id;
        SubscribedTopics = descriptor.SubscribedTopics;
        AllowAltDrag = descriptor.AllowAltDrag;
        IsDynamicIsland = descriptor.IsDynamicIsland;
        _ipc = ipc;
        _wwwrootPath = wwwrootPath;
        _cacheRootPath = cacheRootPath;
        _route = descriptor.Route.TrimStart('/');

        _locked = config.Locked;
        _clickThrough = config.ClickThrough;
        HoverAutoHide = !IsDynamicIsland && config.HoverAutoHide;
        HideWithTopCards = IsDynamicIsland || config.HideWithTopCards;

        Text = $"AwaDesk - {descriptor.Title}";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Black; // Pure black (alpha=0) under DwmExtendFrameIntoClientArea(-1)
        DoubleBuffered = false;

        Bounds = new Rectangle(
            (int)Math.Round(config.X),
            (int)Math.Round(config.Y),
            Math.Max(60, (int)Math.Round(config.Width)),
            Math.Max(40, (int)Math.Round(config.Height)));

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent,
            BackColor = Color.Black
        };
        Controls.Add(_webView);

        Load += OnFormLoaded;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _hwnd = Handle;

        var margins = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        NativeMethods.DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        _lastAppliedAlphaByte = 255;
        ApplyWindowStyles();
    }

    private void OnFormLoaded(object? sender, EventArgs e)
    {
        ApplyWindowStyles();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Fill with 0x00000000 so DWM glass stays completely transparent around/before WebView2 paints
        e.Graphics.Clear(Color.Black);
    }

    protected override void WndProc(ref Message m)
    {
        if (IsDynamicIsland)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE && !_isDragging)
            {
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }

            if (m.Msg == NativeMethods.WM_MOVING && _isDragging && !IsIslandFreePosition && m.LParam != IntPtr.Zero)
            {
                var rect = Marshal.PtrToStructure<NativeMethods.RECT>(m.LParam);
                rect.Top = _dragPinnedTop;
                rect.Bottom = _dragPinnedTop + _dragPinnedHeight;
                Marshal.StructureToPtr(rect, m.LParam, fDeleteOld: false);
                m.Result = (IntPtr)1;
                return;
            }
        }

        base.WndProc(ref m);
    }

    public async Task InitializeWebViewAsync(CoreWebView2Environment sharedEnvironment)
    {
        _webView.DefaultBackgroundColor = Color.Transparent;
        await _webView.EnsureCoreWebView2Async(sharedEnvironment);

        var core = _webView.CoreWebView2;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled =
#if DEBUG
            true;
#else
            false;
#endif

        Directory.CreateDirectory(_wwwrootPath);
        core.SetVirtualHostNameToFolderMapping(
            VirtualHostName,
            _wwwrootPath,
            CoreWebView2HostResourceAccessKind.Allow);

        if (!string.IsNullOrWhiteSpace(_cacheRootPath))
        {
            Directory.CreateDirectory(_cacheRootPath);
            core.SetVirtualHostNameToFolderMapping(
                CacheVirtualHostName,
                _cacheRootPath,
                CoreWebView2HostResourceAccessKind.Allow);
        }

        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                string raw = e.WebMessageAsJson;
                if (raw.StartsWith('"'))
                {
                    raw = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "";
                }
                _ipc.HandleIncomingMessage(WidgetId, raw);
            }
            catch { }
        };

        core.NavigationCompleted += (_, _) => ApplyWindowStyles();

        _webViewReady = true;
        core.Navigate($"https://{VirtualHostName}/index.html#/{_route}");
        ApplyWindowStyles();
    }

    public void ApplyConfig(WidgetInstanceConfig cfg, bool applyPosition = true)
    {
        if (applyPosition && !_isDragging)
        {
            int x = (int)Math.Round(cfg.X);
            int y = (int)Math.Round(cfg.Y);
            int w = Math.Max(60, (int)Math.Round(cfg.Width));
            int h = Math.Max(40, (int)Math.Round(cfg.Height));
            if (Left != x || Top != y || Width != w || Height != h)
            {
                Bounds = new Rectangle(x, y, w, h);
            }
        }

        _locked = cfg.Locked;
        _clickThrough = cfg.ClickThrough;
        HoverAutoHide = !IsDynamicIsland && cfg.HoverAutoHide;
        HideWithTopCards = IsDynamicIsland || cfg.HideWithTopCards;
        ApplyWindowStyles();
    }

    public void ApplyBounds(Rectangle bounds)
    {
        if (_isDragging) return;
        int w = Math.Max(60, bounds.Width);
        int h = Math.Max(40, bounds.Height);
        if (Left != bounds.Left || Top != bounds.Top || Width != w || Height != h)
        {
            Bounds = new Rectangle(bounds.Left, bounds.Top, w, h);
        }
    }

    public void SetIslandHitbox(IslandHitbox hitbox)
    {
        if (!double.IsFinite(hitbox.X) ||
            !double.IsFinite(hitbox.Y) ||
            !double.IsFinite(hitbox.Width) ||
            !double.IsFinite(hitbox.Height) ||
            !double.IsFinite(hitbox.ViewportWidth) ||
            !double.IsFinite(hitbox.ViewportHeight) ||
            hitbox.Width <= 0 ||
            hitbox.Height <= 0 ||
            hitbox.ViewportWidth <= 0 ||
            hitbox.ViewportHeight <= 0)
        {
            return;
        }

        lock (_hitboxLock)
        {
            _islandHitbox = hitbox;
        }
    }

    public IslandHitbox GetIslandHitbox()
    {
        lock (_hitboxLock)
        {
            return _islandHitbox;
        }
    }

    public void SetInteractionState(bool hoverHidden, bool forceHidden, bool altInteractive)
    {
        bool altChanged = altInteractive != _altInteractive;
        bool changed = hoverHidden != _hoverHidden || forceHidden != _forceHidden || altChanged;
        _hoverHidden = hoverHidden;
        _forceHidden = forceHidden;
        _altInteractive = altInteractive;
        if (changed)
        {
            ApplyWindowStyles();
            if (altChanged)
            {
                _ipc.SendTo(WidgetId, "window:altMode", new { active = altInteractive });
            }
        }
    }

    public void SetIslandInteractionState(bool allowMouseInput, bool forceHidden, bool altInteractive)
    {
        bool prevEffectiveClickThrough = ComputeEffectiveClickThrough();
        bool altChanged = altInteractive != _altInteractive;
        bool forceHiddenChanged = forceHidden != _forceHidden;

        _islandAllowMouseInput = allowMouseInput;
        _hoverHidden = false;
        _forceHidden = forceHidden;
        _altInteractive = altInteractive;

        bool nextEffectiveClickThrough = ComputeEffectiveClickThrough();
        if (nextEffectiveClickThrough != prevEffectiveClickThrough || altChanged || forceHiddenChanged)
        {
            ApplyWindowStyles();
            if (altChanged)
            {
                _ipc.SendTo(WidgetId, "window:altMode", new { active = altInteractive });
            }
        }
    }

    public void StepOpacity(double targetOpacity)
    {
        if (Math.Abs(_currentAlpha - targetOpacity) > 0.008)
        {
            double factor = targetOpacity < _currentAlpha ? 0.16 : 0.12;
            double next = _currentAlpha + (targetOpacity - _currentAlpha) * factor;
            if (Math.Abs(next - targetOpacity) < 0.012) next = targetOpacity;
            _currentAlpha = next;
        }
        else if (Math.Abs(_currentAlpha - targetOpacity) > 0.0001)
        {
            _currentAlpha = targetOpacity;
        }

        byte alphaByte = (byte)Math.Clamp((int)Math.Round(_currentAlpha * 255.0), 0, 255);
        if (alphaByte != _lastAppliedAlphaByte && _hwnd != IntPtr.Zero)
        {
            if (NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, alphaByte, NativeMethods.LWA_ALPHA))
            {
                _lastAppliedAlphaByte = alphaByte;
            }
        }
    }

    public void RunOnUiThread(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (!InvokeRequired)
        {
            action();
        }
        else
        {
            try { BeginInvoke(action); } catch { }
        }
    }

    public void StartNativeDrag()
    {
        bool altHeld = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
        bool canDrag = !_locked || (AllowAltDrag && (_altInteractive || altHeld));
        if (_hwnd == IntPtr.Zero || IsDisposed || !canDrag) return;

        bool leftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        if (!leftDown || !NativeMethods.GetCursorPos(out var pt)) return;

        _dragStartCursorX = pt.X;
        _dragStartCursorY = pt.Y;
        _dragStartWinX = Left;
        _dragStartWinY = Top;
        _dragPinnedTop = Top;
        _dragPinnedHeight = Height;
        _isDragging = true;
        ApplyWindowStyles();
    }

    internal void UpdateActiveDrag(NativeMethods.POINT cursorPt, bool leftButtonDown)
    {
        if (!_isDragging) return;
        if (_hwnd == IntPtr.Zero || IsDisposed)
        {
            _isDragging = false;
            return;
        }

        if (leftButtonDown)
        {
            int nextX = _dragStartWinX + (cursorPt.X - _dragStartCursorX);
            int nextY = (IsDynamicIsland && !IsIslandFreePosition)
                ? _dragPinnedTop
                : (_dragStartWinY + (cursorPt.Y - _dragStartCursorY));

            if (nextX != Left || nextY != Top)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    IntPtr.Zero,
                    nextX,
                    nextY,
                    0,
                    0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
            return;
        }

        _isDragging = false;
        ApplyWindowStyles();
        BoundsMoved?.Invoke(WidgetId, Left, Top);
    }

    public ScreenRect? TryGetScreenRectThreadSafe()
    {
        IntPtr hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return null;
        if (NativeMethods.GetWindowRect(hwnd, out var rect))
            return new ScreenRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return null;
    }

    public void PostMessageJson(string json)
    {
        if (!IsWebViewReady || IsDisposed || !IsHandleCreated) return;
        if (!InvokeRequired)
        {
            PostMessageOnUiThread(json);
        }
        else
        {
            try { BeginInvoke(() => PostMessageOnUiThread(json)); } catch { }
        }
    }

    private void PostMessageOnUiThread(string json)
    {
        try
        {
            if (!IsDisposed)
            {
                _webView.CoreWebView2?.PostWebMessageAsJson(json);
            }
        }
        catch { }
    }

    private bool ComputeEffectiveClickThrough()
    {
        if (IsDynamicIsland)
        {
            bool allowMouse = _islandAllowMouseInput || (AllowAltDrag && _altInteractive) || _isDragging;
            return !allowMouse || _forceHidden;
        }

        // If unlocked or Alt-interactive (for Alt-drag enabled cards), temporarily allow mouse input unless hidden.
        bool allowNormalMouse = !_locked || (AllowAltDrag && _altInteractive) || _isDragging;
        return (_clickThrough && !allowNormalMouse) || _hoverHidden || _forceHidden;
    }

    public void ApplyWindowStyles()
    {
        if (_hwnd == IntPtr.Zero || IsDisposed) return;

        bool effectiveClickThrough = ComputeEffectiveClickThrough();

        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        ex |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        if (effectiveClickThrough)
            ex |= NativeMethods.WS_EX_TRANSPARENT;
        else
            ex &= ~NativeMethods.WS_EX_TRANSPARENT;

        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
        NativeMethods.SetWindowPos(
            _hwnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, _lastAppliedAlphaByte, NativeMethods.LWA_ALPHA);

        _webView.Enabled = !effectiveClickThrough;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _webViewReady = false;
        try { _webView.Dispose(); } catch { }
        base.OnFormClosed(e);
    }
}
