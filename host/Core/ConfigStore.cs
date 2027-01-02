using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AwaDesk.Core;

public sealed class WidgetInstanceConfig
{
    public bool Visible { get; set; } = true;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Locked { get; set; } = true;
    public bool ClickThrough { get; set; } = true;
    public bool HoverAutoHide { get; set; } = false;
    public bool HideWithTopCards { get; set; } = false;
}

public sealed class CustomLyricPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string LayoutMode { get; set; } = "horizontal";
    public string PrimaryFont { get; set; } = "Microsoft YaHei UI";
    public string FallbackFont { get; set; } = "Segoe UI";
    public string FontSize { get; set; } = "medium";
    public string TextAlign { get; set; } = "center";
    public bool BoldEnabled { get; set; } = false;
    public bool BlurEffectEnabled { get; set; } = true;
    public bool SpringAnimationEnabled { get; set; } = true;
    public bool KaraokeLyricEnabled { get; set; } = true;
    public bool ScaleEffectEnabled { get; set; } = true;
    public bool CurrentLyricEnhanced { get; set; } = true;
    public double LyricBaseOpacity { get; set; } = 0.5;
    public double SubLineFontSize { get; set; } = 0.72;
    public double SubLineOpacity { get; set; } = 0.86;
    public double TopFadeRange { get; set; } = 16;
    public double BottomFadeRange { get; set; } = 16;
}

public sealed class LyricStyleConfig
{
    public string LayoutMode { get; set; } = "horizontal"; // horizontal, vertical
    public string PrimaryFont { get; set; } = "Microsoft YaHei UI";
    public string FallbackFont { get; set; } = "Segoe UI";
    public string FontSize { get; set; } = "extraSmall"; // extraSmall, small, medium, large
    public string TextAlign { get; set; } = "center";    // left, center, right
    public bool BoldEnabled { get; set; } = false;
    public bool BlurEffectEnabled { get; set; } = true;
    public bool SpringAnimationEnabled { get; set; } = true;
    public bool KaraokeLyricEnabled { get; set; } = true;
    public bool ScaleEffectEnabled { get; set; } = true;
    public bool CurrentLyricEnhanced { get; set; } = true;
    public bool ShowTranslation { get; set; } = true;
    public string SubLineMode { get; set; } = "translation"; // off, translation, romanization, both
    public bool RomaOnlyActiveLine { get; set; } = false;
    public bool ShowTitleWhenNoLyric { get; set; } = true;
    public bool HideOnPause { get; set; } = false;
    public double TopFadeRange { get; set; } = 16;
    public double BottomFadeRange { get; set; } = 16;
    public double LyricBaseOpacity { get; set; } = 0.5;
    public double SubLineFontSize { get; set; } = 0.72;
    public double SubLineOpacity { get; set; } = 0.86;
    public string ColorMode { get; set; } = "auto";      // auto, white, dark, custom
    public string CustomColor { get; set; } = "rgba(255, 255, 255, 1)";
    public string CustomShadowColor { get; set; } = "rgba(0, 0, 0, 0.78)";
    public string NoLyricText { get; set; } = "纯音乐，请欣赏";
    public int GlobalOffsetMs { get; set; } = 0;
    public List<CustomLyricPreset> CustomPresets { get; set; } = new();
}

public sealed class MusicConfig
{
    public string Provider { get; set; } = "auto";
    public bool AllowBrowserSmtc { get; set; } = false;
    public List<string> LyricSourcePriority { get; set; } = new() { "netease", "kugou", "qq", "lrclib" };
}

public sealed class GeneralConfig
{
    public bool TopCardsHidden { get; set; } = false;
    public bool AutoHideOnFullscreen { get; set; } = true;
    public bool HideLyricOnFullscreen { get; set; } = false;
    public bool AutoStart { get; set; } = false;
    public string PinnedAudioDeviceId { get; set; } = "";
    public string CardStyle { get; set; } = "obsidian"; // matte, obsidian, apple
    public string TopCardMode { get; set; } = "bento";  // bento, island
    public bool OnboardingCompleted { get; set; } = false;
}

public sealed class IslandConfig
{
    public string DockStyle { get; set; } = "floating"; // floating, notch
    public string MonitorDeviceName { get; set; } = ""; // empty = primary screen
    public double HorizontalOffsetPx { get; set; } = 0;
    public int HoverDwellMs { get; set; } = 180;
    public int CollapseDelayMs { get; set; } = 320;
    public bool NotifyOnTrackChange { get; set; } = true;
    public bool NotifyOnVolumeChange { get; set; } = true;
    public bool NotifyOnBluetooth { get; set; } = true;
    public bool ShowMediaControls { get; set; } = true;
    public string LayoutDensity { get; set; } = "spacious"; // spacious, compact
    public string PositionMode { get; set; } = "top"; // top, free
    public double? FreeAnchorX { get; set; } = null;
    public double? FreeAnchorY { get; set; } = null;
    public bool TopEdgeTriggerOnly { get; set; } = false;
}

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 4;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Dictionary<string, WidgetInstanceConfig> Widgets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public LyricStyleConfig Lyric { get; set; } = new();
    public MusicConfig Music { get; set; } = new();
    public GeneralConfig General { get; set; } = new();
    public IslandConfig Island { get; set; } = new();

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.EnsureDefaults();
        return cfg;
    }

    public static (double X, double Y, double Width, double Height) GetDefaultWidgetBounds(string widgetId)
    {
        System.Drawing.Rectangle wa;
        try
        {
            wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                 ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            if (wa.Width <= 0 || wa.Height <= 0)
            {
                wa = new System.Drawing.Rectangle(0, 0, 1920, 1080);
            }
        }
        catch
        {
            wa = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        }

        double songX = Math.Max(wa.Left + 20, wa.Right - 565 - 20);
        if (string.Equals(widgetId, "song", StringComparison.OrdinalIgnoreCase))
        {
            return (songX, wa.Top + 35, 565, 140);
        }

        double lyricHeight = Math.Clamp(wa.Height - 240, 360, 920);
        return (songX, wa.Top + 205, 565, lyricHeight);
    }

    public void EnsureDefaults()
    {
        Widgets ??= new Dictionary<string, WidgetInstanceConfig>(StringComparer.OrdinalIgnoreCase);
        Lyric ??= new LyricStyleConfig();
        Music ??= new MusicConfig();
        General ??= new GeneralConfig();
        Island ??= new IslandConfig();

        Lyric.LayoutMode = string.Equals(Lyric.LayoutMode?.Trim(), "vertical", StringComparison.OrdinalIgnoreCase)
            ? "vertical"
            : "horizontal";

        string normSubMode = Lyric.SubLineMode?.Trim().ToLowerInvariant() ?? "";
        Lyric.SubLineMode = normSubMode switch
        {
            "off" or "translation" or "romanization" or "both" => normSubMode,
            _ => Lyric.ShowTranslation ? "translation" : "off"
        };
        Lyric.ShowTranslation = !string.Equals(Lyric.SubLineMode, "off", StringComparison.OrdinalIgnoreCase);

        Lyric.CustomPresets ??= new List<CustomLyricPreset>();
        if (Lyric.CustomPresets.Count > 0)
        {
            const int maxCustomPresets = 8;
            const int maxPresetNameLength = 24;
            var cleanedPresets = new List<CustomLyricPreset>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenNames = new HashSet<string>(
                new[] { "Apple Music 沉浸", "右侧极简画报", "温润楷书通透", "电影感人文宋体", "墨韵古风竖排", "日系动漫竖排" },
                StringComparer.OrdinalIgnoreCase);

            foreach (var item in Lyric.CustomPresets)
            {
                if (item is null) continue;
                string id = item.Id?.Trim() ?? "";
                string name = item.Name?.Trim() ?? "";
                if (name.Length > maxPresetNameLength)
                {
                    name = name[..maxPresetNameLength].Trim();
                }
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;
                if (!seenIds.Add(id)) continue;
                if (!seenNames.Add(name)) continue;

                string fontSize = (item.FontSize?.Trim().ToLowerInvariant()) switch
                {
                    "extrasmall" => "extraSmall",
                    "small" => "small",
                    "medium" => "medium",
                    "large" => "large",
                    _ => "medium"
                };

                string textAlign = (item.TextAlign?.Trim().ToLowerInvariant()) switch
                {
                    "left" => "left",
                    "center" => "center",
                    "right" => "right",
                    _ => "center"
                };

                cleanedPresets.Add(new CustomLyricPreset
                {
                    Id = id,
                    Name = name,
                    LayoutMode = string.Equals(item.LayoutMode?.Trim(), "vertical", StringComparison.OrdinalIgnoreCase)
                        ? "vertical"
                        : "horizontal",
                    PrimaryFont = string.IsNullOrWhiteSpace(item.PrimaryFont) ? "Microsoft YaHei UI" : item.PrimaryFont.Trim(),
                    FallbackFont = string.IsNullOrWhiteSpace(item.FallbackFont) ? "Segoe UI" : item.FallbackFont.Trim(),
                    FontSize = fontSize,
                    TextAlign = textAlign,
                    BoldEnabled = item.BoldEnabled,
                    BlurEffectEnabled = item.BlurEffectEnabled,
                    SpringAnimationEnabled = item.SpringAnimationEnabled,
                    KaraokeLyricEnabled = item.KaraokeLyricEnabled,
                    ScaleEffectEnabled = item.ScaleEffectEnabled,
                    CurrentLyricEnhanced = item.CurrentLyricEnhanced,
                    LyricBaseOpacity = double.IsFinite(item.LyricBaseOpacity) ? Math.Clamp(item.LyricBaseOpacity, 0.15, 0.85) : 0.5,
                    SubLineFontSize = double.IsFinite(item.SubLineFontSize) ? Math.Clamp(item.SubLineFontSize, 0.45, 0.9) : 0.72,
                    SubLineOpacity = (double.IsFinite(item.SubLineOpacity) && item.SubLineOpacity > 0)
                        ? Math.Clamp(item.SubLineOpacity, 0.2, 1.0)
                        : 0.86,
                    TopFadeRange = double.IsFinite(item.TopFadeRange) ? Math.Clamp(item.TopFadeRange, 6, 34) : 16,
                    BottomFadeRange = double.IsFinite(item.BottomFadeRange) ? Math.Clamp(item.BottomFadeRange, 4, 34) : 16
                });

                if (cleanedPresets.Count >= maxCustomPresets)
                {
                    break;
                }
            }

            Lyric.CustomPresets = cleanedPresets;
        }

        string? normalizedCardStyle = General.CardStyle?.Trim();
        General.CardStyle = normalizedCardStyle?.ToLowerInvariant() switch
        {
            "matte" => "matte",
            "apple" => "apple",
            "obsidian" => "obsidian",
            _ => "obsidian"
        };

        General.TopCardMode = string.Equals(General.TopCardMode?.Trim(), "island", StringComparison.OrdinalIgnoreCase)
            ? "island"
            : "bento";

        Island.DockStyle = string.Equals(Island.DockStyle?.Trim(), "notch", StringComparison.OrdinalIgnoreCase)
            ? "notch"
            : "floating";
        Island.LayoutDensity = string.Equals(Island.LayoutDensity?.Trim(), "compact", StringComparison.OrdinalIgnoreCase)
            ? "compact"
            : "spacious";
        Island.PositionMode = string.Equals(Island.PositionMode?.Trim(), "free", StringComparison.OrdinalIgnoreCase)
            ? "free"
            : "top";
        if (Island.FreeAnchorX.HasValue && !double.IsFinite(Island.FreeAnchorX.Value))
        {
            Island.FreeAnchorX = null;
        }
        if (Island.FreeAnchorY.HasValue && !double.IsFinite(Island.FreeAnchorY.Value))
        {
            Island.FreeAnchorY = null;
        }
        Island.MonitorDeviceName = Island.MonitorDeviceName?.Trim() ?? "";
        if (!double.IsFinite(Island.HorizontalOffsetPx))
        {
            Island.HorizontalOffsetPx = 0;
        }
        Island.HoverDwellMs = Math.Clamp(Island.HoverDwellMs, 80, 600);
        Island.CollapseDelayMs = Math.Clamp(Island.CollapseDelayMs, 120, 1000);

        if (!Widgets.ContainsKey("lyric"))
        {
            var (lx, ly, lw, lh) = GetDefaultWidgetBounds("lyric");
            Widgets["lyric"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = lx,
                Y = ly,
                Width = lw,
                Height = lh,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = false,
                HideWithTopCards = false
            };
        }

        // Stage 2: Integrated top music + headphone soundwave card (aligned with 565px lyric column)
        if (!Widgets.ContainsKey("song"))
        {
            var (sx, sy, sw, sh) = GetDefaultWidgetBounds("song");
            Widgets["song"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = sx,
                Y = sy,
                Width = sw,
                Height = sh,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = true,
                HideWithTopCards = true
            };
        }

        string normProvider = (Music.Provider ?? "").Trim().ToLowerInvariant();
        Music.Provider = normProvider switch
        {
            "auto" or "smtc" or "spotify" or "kuwo" => normProvider,
            _ => "auto"
        };
        if (Music.LyricSourcePriority is null || Music.LyricSourcePriority.Count == 0)
        {
            Music.LyricSourcePriority = new List<string> { "netease", "kugou", "qq", "lrclib" };
        }
        else
        {
            string[] knownSources = { "netease", "kugou", "qq", "lrclib" };
            var cleaned = new List<string>();
            foreach (var src in Music.LyricSourcePriority)
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                string norm = src.Trim().ToLowerInvariant();
                if (!cleaned.Contains(norm, StringComparer.OrdinalIgnoreCase))
                {
                    cleaned.Add(norm);
                }
            }
            foreach (var known in knownSources)
            {
                if (!cleaned.Contains(known, StringComparer.OrdinalIgnoreCase))
                {
                    cleaned.Add(known);
                }
            }
            Music.LyricSourcePriority = cleaned;
        }
    }
}

public sealed class ConfigStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly object _lock = new();
    private readonly string _configPath;
    private AppConfig _current;

    public event Action<AppConfig>? ConfigChanged;

    public string DataDirectory { get; }
    public string ConfigPath => _configPath;

    public ConfigStore(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AwaDesk");
        Directory.CreateDirectory(DataDirectory);
        _configPath = Path.Combine(DataDirectory, "config.json");
        _current = LoadInternal();
    }

    public AppConfig Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public AppConfig CloneCurrent()
    {
        lock (_lock)
        {
            string json = JsonSerializer.Serialize(_current, JsonOptions);
            var copy = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? AppConfig.CreateDefault();
            copy.EnsureDefaults();
            return copy;
        }
    }

    public void Update(Action<AppConfig> mutator, bool save = true)
    {
        AppConfig snapshot;
        lock (_lock)
        {
            mutator(_current);
            _current.EnsureDefaults();
            if (save)
            {
                SaveLocked(_current);
            }
            snapshot = CloneLocked(_current);
        }

        ConfigChanged?.Invoke(snapshot);
    }

    public void ReplaceFromJson(JsonElement element)
    {
        AppConfig? parsed = element.Deserialize<AppConfig>(JsonOptions);
        if (parsed is null) return;
        if (parsed.Lyric is not null &&
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty("lyric", out var lyricEl) &&
            lyricEl.ValueKind == JsonValueKind.Object &&
            !lyricEl.TryGetProperty("subLineMode", out _))
        {
            parsed.Lyric.SubLineMode = parsed.Lyric.ShowTranslation ? "translation" : "off";
        }
        parsed.EnsureDefaults();

        AppConfig snapshot;
        lock (_lock)
        {
            _current = parsed;
            SaveLocked(_current);
            snapshot = CloneLocked(_current);
        }

        ConfigChanged?.Invoke(snapshot);
    }

    private AppConfig LoadInternal()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath, Utf8NoBom);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg is not null)
                {
                    bool migrated = false;
                    if (cfg.Lyric is not null &&
                        !json.Contains("\"subLineMode\"", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.Lyric.SubLineMode = cfg.Lyric.ShowTranslation ? "translation" : "off";
                    }
                    // Existing users upgrading from older versions without onboardingCompleted
                    // silently skip the first-run onboarding wizard.
                    if (!json.Contains("\"onboardingCompleted\"", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.General ??= new GeneralConfig();
                        cfg.General.OnboardingCompleted = true;
                        migrated = true;
                    }
                    if (MigrateIfNeeded(cfg))
                    {
                        migrated = true;
                    }
                    cfg.EnsureDefaults();
                    if (migrated)
                    {
                        SaveLocked(cfg);
                    }
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to default if corrupted
        }

        var def = AppConfig.CreateDefault();
        SaveLocked(def);
        return def;
    }

    private static bool MigrateIfNeeded(AppConfig cfg)
    {
        bool changed = false;

        // One-time migration: SchemaVersion 1 -> 2
        // Enables the integrated 565x140 top card ("song"), keeps legacy "headphone" disabled,
        // and preserves all existing user "lyric" bounds & style settings untouched.
        if (cfg.SchemaVersion < 2)
        {
            cfg.Widgets ??= new Dictionary<string, WidgetInstanceConfig>(StringComparer.OrdinalIgnoreCase);

            var (sx, sy, sw, sh) = AppConfig.GetDefaultWidgetBounds("song");
            cfg.Widgets["song"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = sx,
                Y = sy,
                Width = sw,
                Height = sh,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = true,
                HideWithTopCards = true
            };

            if (cfg.Widgets.TryGetValue("headphone", out var hp))
            {
                hp.Visible = false;
            }

            cfg.SchemaVersion = 2;
            changed = true;
        }

        // One-time migration: SchemaVersion 2 -> 3
        // Promotes legacy "kuwo" default provider to "auto" (dual-engine Spotify SMTC + Kuwo)
        // and ensures "lrclib" is registered in LyricSourcePriority.
        if (cfg.SchemaVersion < 3)
        {
            cfg.Music ??= new MusicConfig();
            if (string.IsNullOrWhiteSpace(cfg.Music.Provider) ||
                string.Equals(cfg.Music.Provider, "kuwo", StringComparison.OrdinalIgnoreCase))
            {
                cfg.Music.Provider = "auto";
            }
            if (cfg.Music.LyricSourcePriority is not null &&
                !cfg.Music.LyricSourcePriority.Exists(s => string.Equals(s, "lrclib", StringComparison.OrdinalIgnoreCase)))
            {
                cfg.Music.LyricSourcePriority.Add("lrclib");
            }
            cfg.SchemaVersion = 3;
            changed = true;
        }

        // One-time migration: SchemaVersion 3 -> 4
        // Adds General.TopCardMode (defaulting to "bento" for zero regression) and IslandConfig,
        // without touching any existing user Widgets["song"] / Widgets["lyric"] coordinates or styles.
        if (cfg.SchemaVersion < 4)
        {
            cfg.General ??= new GeneralConfig();
            if (string.IsNullOrWhiteSpace(cfg.General.TopCardMode))
            {
                cfg.General.TopCardMode = "bento";
            }
            cfg.Island ??= new IslandConfig();
            cfg.SchemaVersion = AppConfig.CurrentSchemaVersion;
            changed = true;
        }

        return changed;
    }

    private void SaveLocked(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string json = JsonSerializer.Serialize(cfg, JsonOptions);
            string tmpPath = _configPath + ".tmp";
            File.WriteAllText(tmpPath, json, Utf8NoBom);
            File.Move(tmpPath, _configPath, overwrite: true);
        }
        catch
        {
            // Keep running even if disk write transiently fails
        }
    }

    private static AppConfig CloneLocked(AppConfig cfg)
    {
        string json = JsonSerializer.Serialize(cfg, JsonOptions);
        var copy = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? AppConfig.CreateDefault();
        copy.EnsureDefaults();
        return copy;
    }
}
