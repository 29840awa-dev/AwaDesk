using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using AwaDesk.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AwaDesk.Windowing;

/// <summary>
/// Interactive desktop Settings Center window sharing the single CoreWebView2Environment
/// and virtual hosts (awadesk.local + awadesk-cache.local) with all overlay widgets.
/// Uses standard Win32 chrome with Windows 11 immersive dark title bar for native DPI,
/// Aero Snap, and zero white-flash startup.
/// </summary>
public sealed class SettingsWindow : Form, IIpcTarget
{
    public const string TargetId = "settings";

    private static readonly string[] DefaultSubscribedTopics =
    {
        "config:full",
        "music:*",
        "sensor:luminance",
        "sensor:audio",
        "sensor:battery",
        "audio:devices",
        "display:*",
        "settings:*",
        "fonts:custom"
    };

    private readonly IpcBridge _ipc;
    private readonly WebView2 _webView;
    private readonly string _wwwrootPath;
    private readonly string _cacheRootPath;
    private volatile bool _webViewReady;

    public string WidgetId => TargetId;
    public IReadOnlyCollection<string> SubscribedTopics => DefaultSubscribedTopics;
    public bool IsWebViewReady => _webViewReady;

    public SettingsWindow(
        IpcBridge ipc,
        string wwwrootPath,
        string cacheRootPath,
        Icon? appIcon = null)
    {
        _ipc = ipc;
        _wwwrootPath = wwwrootPath;
        _cacheRootPath = cacheRootPath;

        Text = "AwaDesk 设置中心";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1000, 690);
        MinimumSize = new Size(820, 560);
        BackColor = Color.FromArgb(255, 17, 17, 21); // #111115 obsidian dark
        ShowInTaskbar = true;
        TopMost = false;
        KeyPreview = true;

        if (appIcon is not null)
        {
            try { Icon = (Icon)appIcon.Clone(); } catch { }
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(255, 17, 17, 21),
            BackColor = Color.FromArgb(255, 17, 17, 21)
        };
        Controls.Add(_webView);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyImmersiveDarkTitleBar();
    }

    private void ApplyImmersiveDarkTitleBar()
    {
        try
        {
            int useDark = 1;
            int hr = NativeMethods.DwmSetWindowAttribute(
                Handle,
                NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE,
                ref useDark,
                sizeof(int));
            if (hr != 0)
            {
                NativeMethods.DwmSetWindowAttribute(
                    Handle,
                    NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1,
                    ref useDark,
                    sizeof(int));
            }

            // Windows 11 caption & text colors (COLORREF = 0x00BBGGRR)
            int captionColor = 0x00151111; // #111115
            int textColor = 0x00E9EFF3;    // #F3EFE9
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
        }
        catch { }
    }

    public async Task InitializeWebViewAsync(CoreWebView2Environment sharedEnvironment)
    {
        _webView.DefaultBackgroundColor = Color.FromArgb(255, 17, 17, 21);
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
            WidgetWindow.VirtualHostName,
            _wwwrootPath,
            CoreWebView2HostResourceAccessKind.Allow);

        if (!string.IsNullOrWhiteSpace(_cacheRootPath))
        {
            Directory.CreateDirectory(_cacheRootPath);
            core.SetVirtualHostNameToFolderMapping(
                WidgetWindow.CacheVirtualHostName,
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

        _webViewReady = true;
        core.Navigate($"https://{WidgetWindow.VirtualHostName}/index.html#/settings");
    }

    public void BringToFrontSafely()
    {
        if (IsDisposed) return;
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
        Show();
        Activate();
        BringToFront();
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

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _webViewReady = false;
        try { _webView.Dispose(); } catch { }
        base.OnFormClosed(e);
    }
}
