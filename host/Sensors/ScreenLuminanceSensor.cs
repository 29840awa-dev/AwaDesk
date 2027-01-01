using System;
using System.Collections.Generic;
using AwaDesk.Core;
using AwaDesk.Windowing;

namespace AwaDesk.Sensors;

public sealed record LuminancePayload(string Theme, double Luminance, string Mode);

/// <summary>
/// Samples 7 points in the lyric window's transparent top/bottom fade & side margins on a background thread.
/// Uses median perceived luminance (0.299R + 0.587G + 0.114B) + hysteresis (162 / 122, initial 148) to prevent flicker.
/// </summary>
public sealed class ScreenLuminanceSensor : ISensorPlugin
{
    private readonly ConfigStore _configStore;
    private readonly Func<ScreenRect?> _lyricRectProvider;
    private string? _lastEmittedTheme;
    private string? _lastMode;
    private double _lastLuminance = -1;

    public string Topic => "sensor:luminance";
    public TimeSpan Interval => TimeSpan.FromMilliseconds(400);
    public bool IsSticky => true;

    public ScreenLuminanceSensor(ConfigStore configStore, Func<ScreenRect?> lyricRectProvider)
    {
        _configStore = configStore;
        _lyricRectProvider = lyricRectProvider;
    }

    public string CurrentTheme => _lastEmittedTheme ?? "light-text";

    public void ResetState()
    {
        _lastEmittedTheme = null;
        _lastMode = null;
    }

    public object? Sample()
    {
        string mode = _configStore.Current.Lyric.ColorMode ?? "auto";
        string desiredTheme;
        double lum = _lastLuminance;

        if (mode == "white")
        {
            desiredTheme = "light-text";
        }
        else if (mode == "dark")
        {
            desiredTheme = "dark-text";
        }
        else if (mode == "custom")
        {
            desiredTheme = "custom";
        }
        else
        {
            lum = SampleBackgroundLuminance();
            if (lum < 0) return null;
            _lastLuminance = lum;

            if (_lastEmittedTheme == "dark-text")
                desiredTheme = lum <= 122.0 ? "light-text" : "dark-text";
            else if (_lastEmittedTheme == "light-text")
                desiredTheme = lum >= 162.0 ? "dark-text" : "light-text";
            else
                desiredTheme = lum >= 148.0 ? "dark-text" : "light-text";
        }

        if (string.Equals(_lastEmittedTheme, desiredTheme, StringComparison.Ordinal) &&
            string.Equals(_lastMode, mode, StringComparison.Ordinal))
        {
            return null;
        }

        _lastEmittedTheme = desiredTheme;
        _lastMode = mode;
        return new LuminancePayload(desiredTheme, Math.Round(Math.Max(0, lum), 1), mode);
    }

    private double SampleBackgroundLuminance()
    {
        int screenW = NativeMethods.GetSystemMetrics(0);
        int screenH = NativeMethods.GetSystemMetrics(1);
        if (screenW <= 0 || screenH <= 0) return -1;

        var rectOpt = _lyricRectProvider();
        ScreenRect rect;
        if (rectOpt.HasValue && rectOpt.Value.Width > 60 && rectOpt.Value.Height > 60)
        {
            rect = rectOpt.Value;
        }
        else
        {
            var lyricCfg = _configStore.Current.Widgets.TryGetValue("lyric", out var wc)
                ? wc
                : new WidgetInstanceConfig { X = 1975, Y = 205, Width = 565, Height = 920 };
            rect = new ScreenRect(
                (int)lyricCfg.X,
                (int)lyricCfg.Y,
                (int)(lyricCfg.X + lyricCfg.Width),
                (int)(lyricCfg.Y + lyricCfg.Height));
        }

        int w = Math.Max(60, rect.Width);
        int h = Math.Max(60, rect.Height);

        int[,] pts =
        {
            { rect.Left + 20, rect.Top + 36 },
            { rect.Left + w / 2, rect.Top + 24 },
            { rect.Right - 20, rect.Top + 36 },
            { rect.Left + 14, rect.Top + (int)(h * 0.38) },
            { rect.Right - 14, rect.Top + (int)(h * 0.38) },
            { rect.Left + 20, rect.Bottom - 36 },
            { rect.Right - 20, rect.Bottom - 36 }
        };

        var samples = new List<double>(7);
        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return -1;

        try
        {
            for (int i = 0; i < pts.GetLength(0); i++)
            {
                int x = Math.Clamp(pts[i, 0], 0, screenW - 1);
                int y = Math.Clamp(pts[i, 1], 0, screenH - 1);
                uint rgb = NativeMethods.GetPixel(hdc, x, y);
                if (rgb == 0xFFFFFFFF) continue;
                int r = (int)(rgb & 0xFF);
                int g = (int)((rgb >> 8) & 0xFF);
                int b = (int)((rgb >> 16) & 0xFF);
                samples.Add(0.299 * r + 0.587 * g + 0.114 * b);
            }
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }

        if (samples.Count == 0) return -1;
        samples.Sort();
        return samples[samples.Count / 2];
    }

    public void Dispose()
    {
        // Nothing unmanaged to hold
    }
}
