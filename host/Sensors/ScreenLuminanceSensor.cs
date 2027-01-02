using System;
using System.Collections.Generic;
using AwaDesk.Core;
using AwaDesk.Windowing;

namespace AwaDesk.Sensors;

public sealed record LuminancePayload(string Theme, double Luminance, string Mode);

/// <summary>
/// Samples 9 points just outside the lyric window's outer edges on a background thread.
/// Uses median perceived luminance (0.299R + 0.587G + 0.114B), EMA smoothing,
/// hysteresis (165 / 115, initial 148), 3-sample confirmation debounce, and unlock freeze to prevent flicker.
/// </summary>
public sealed class ScreenLuminanceSensor : ISensorPlugin
{
    private const int RequiredConfirmCount = 3;

    private readonly ConfigStore _configStore;
    private readonly Func<ScreenRect?> _lyricRectProvider;
    private string? _lastEmittedTheme;
    private string? _lastMode;
    private double _lastLuminance = -1;
    private double _smoothedLum = -1;
    private string? _pendingTheme;
    private int _pendingConfirmCount;

    public string Topic => "sensor:luminance";
    public TimeSpan Interval => TimeSpan.FromMilliseconds(600);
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
        _lastLuminance = -1;
        _smoothedLum = -1;
        _pendingTheme = null;
        _pendingConfirmCount = 0;
    }

    public object? Sample()
    {
        string mode = _configStore.Current.Lyric.ColorMode ?? "auto";
        string desiredTheme;
        double lum = _lastLuminance;

        if (mode == "white")
        {
            _smoothedLum = -1;
            _pendingTheme = null;
            _pendingConfirmCount = 0;
            desiredTheme = "light-text";
        }
        else if (mode == "dark")
        {
            _smoothedLum = -1;
            _pendingTheme = null;
            _pendingConfirmCount = 0;
            desiredTheme = "dark-text";
        }
        else if (mode == "custom")
        {
            _smoothedLum = -1;
            _pendingTheme = null;
            _pendingConfirmCount = 0;
            desiredTheme = "custom";
        }
        else
        {
            bool isUnlocked = _configStore.Current.Widgets.TryGetValue("lyric", out var wc) && !wc.Locked;
            if (isUnlocked && _lastEmittedTheme is "dark-text" or "light-text")
            {
                _pendingTheme = null;
                _pendingConfirmCount = 0;
                if (string.Equals(_lastMode, mode, StringComparison.Ordinal))
                {
                    return null;
                }
                desiredTheme = _lastEmittedTheme;
            }
            else
            {
                double rawLum = SampleBackgroundLuminance();
                if (rawLum < 0) return null;

                _smoothedLum = _smoothedLum < 0
                    ? rawLum
                    : (_smoothedLum * 0.60 + rawLum * 0.40);
                lum = _smoothedLum;
                _lastLuminance = lum;

                if (_lastEmittedTheme is not ("dark-text" or "light-text") ||
                    !string.Equals(_lastMode, mode, StringComparison.Ordinal))
                {
                    desiredTheme = lum >= 148.0 ? "dark-text" : "light-text";
                    _pendingTheme = null;
                    _pendingConfirmCount = 0;
                }
                else
                {
                    string? candidateTheme = null;
                    if (_lastEmittedTheme == "dark-text" && lum <= 115.0)
                    {
                        candidateTheme = "light-text";
                    }
                    else if (_lastEmittedTheme == "light-text" && lum >= 165.0)
                    {
                        candidateTheme = "dark-text";
                    }

                    if (candidateTheme is not null)
                    {
                        if (string.Equals(_pendingTheme, candidateTheme, StringComparison.Ordinal))
                        {
                            _pendingConfirmCount++;
                        }
                        else
                        {
                            _pendingTheme = candidateTheme;
                            _pendingConfirmCount = 1;
                        }

                        if (_pendingConfirmCount >= RequiredConfirmCount)
                        {
                            desiredTheme = candidateTheme;
                            _pendingTheme = null;
                            _pendingConfirmCount = 0;
                        }
                        else
                        {
                            desiredTheme = _lastEmittedTheme;
                        }
                    }
                    else
                    {
                        _pendingTheme = null;
                        _pendingConfirmCount = 0;
                        desiredTheme = _lastEmittedTheme;
                    }
                }
            }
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
        if (screenW <= 5 || screenH <= 5) return -1;

        var rectOpt = _lyricRectProvider();
        ScreenRect rect;
        if (rectOpt.HasValue && rectOpt.Value.Width > 60 && rectOpt.Value.Height > 60)
        {
            rect = rectOpt.Value;
        }
        else
        {
            WidgetInstanceConfig lyricCfg;
            if (_configStore.Current.Widgets.TryGetValue("lyric", out var wc))
            {
                lyricCfg = wc;
            }
            else
            {
                var (lx, ly, lw, lh) = AppConfig.GetDefaultWidgetBounds("lyric");
                lyricCfg = new WidgetInstanceConfig { X = lx, Y = ly, Width = lw, Height = lh };
            }
            rect = new ScreenRect(
                (int)lyricCfg.X,
                (int)lyricCfg.Y,
                (int)(lyricCfg.X + lyricCfg.Width),
                (int)(lyricCfg.Y + lyricCfg.Height));
        }

        int w = Math.Max(60, rect.Width);
        int h = Math.Max(60, rect.Height);

        int maxX = screenW - 3;
        int maxY = screenH - 3;
        int topY = Math.Clamp(rect.Top - 10, 2, maxY);
        int bottomY = Math.Clamp(rect.Bottom + 10, 2, maxY);
        int leftX = Math.Clamp(rect.Left - 10, 2, maxX);
        int rightX = Math.Clamp(rect.Right + 10, 2, maxX);

        int[,] pts =
        {
            { rect.Left + 24, topY },
            { rect.Left + w / 2, topY },
            { rect.Right - 24, topY },
            { leftX, rect.Top + (int)(h * 0.28) },
            { leftX, rect.Top + (int)(h * 0.52) },
            { rightX, rect.Top + (int)(h * 0.28) },
            { rightX, rect.Top + (int)(h * 0.52) },
            { rect.Left + 24, bottomY },
            { rect.Right - 24, bottomY }
        };

        var samples = new List<double>(9);
        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return -1;

        try
        {
            for (int i = 0; i < pts.GetLength(0); i++)
            {
                int x = Math.Clamp(pts[i, 0], 2, maxX);
                int y = Math.Clamp(pts[i, 1], 2, maxY);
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
