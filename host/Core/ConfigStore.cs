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

public sealed class LyricStyleConfig
{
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
    public bool ShowTitleWhenNoLyric { get; set; } = true;
    public bool HideOnPause { get; set; } = false;
    public double TopFadeRange { get; set; } = 16;
    public double BottomFadeRange { get; set; } = 16;
    public double LyricBaseOpacity { get; set; } = 0.5;
    public double SubLineFontSize { get; set; } = 0.62;
    public double SubLineOpacity { get; set; } = 0.45;
    public string ColorMode { get; set; } = "auto";      // auto, white, dark, custom
    public string CustomColor { get; set; } = "rgba(255, 255, 255, 1)";
    public string CustomShadowColor { get; set; } = "rgba(0, 0, 0, 0.78)";
    public string NoLyricText { get; set; } = "纯音乐，请欣赏";
    public int GlobalOffsetMs { get; set; } = 0;
}

public sealed class MusicConfig
{
    public string Provider { get; set; } = "auto";
    public string KuwoExePath { get; set; } = @"D:\酷我音乐\kuwo\kuwomusic\9.3.9.0_BD1\bin\kwmusic.exe";
    public bool AutoLaunchKuwo { get; set; } = false;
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
}

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Dictionary<string, WidgetInstanceConfig> Widgets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public LyricStyleConfig Lyric { get; set; } = new();
    public MusicConfig Music { get; set; } = new();
    public GeneralConfig General { get; set; } = new();

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.EnsureDefaults();
        return cfg;
    }

    public void EnsureDefaults()
    {
        Widgets ??= new Dictionary<string, WidgetInstanceConfig>(StringComparer.OrdinalIgnoreCase);
        Lyric ??= new LyricStyleConfig();
        Music ??= new MusicConfig();
        General ??= new GeneralConfig();

        string? normalizedCardStyle = General.CardStyle?.Trim();
        General.CardStyle = normalizedCardStyle?.ToLowerInvariant() switch
        {
            "matte" => "matte",
            "apple" => "apple",
            "obsidian" => "obsidian",
            _ => "obsidian"
        };

        if (!Widgets.ContainsKey("lyric"))
        {
            Widgets["lyric"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = 1975,
                Y = 205,
                Width = 565,
                Height = 920,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = false,
                HideWithTopCards = false
            };
        }

        // Stage 2: Integrated top music + headphone soundwave card (aligned with 565px lyric column)
        if (!Widgets.ContainsKey("song"))
        {
            Widgets["song"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = 1975,
                Y = 35,
                Width = 565,
                Height = 140,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = true,
                HideWithTopCards = true
            };
        }

        // Legacy standalone headphone card stays disabled (merged into integrated /song card)
        if (!Widgets.ContainsKey("headphone"))
        {
            Widgets["headphone"] = new WidgetInstanceConfig
            {
                Visible = false,
                X = 2420,
                Y = 50,
                Width = 114,
                Height = 128,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = true,
                HideWithTopCards = true
            };
        }

        if (string.IsNullOrWhiteSpace(Music.Provider))
        {
            Music.Provider = "auto";
        }
        if (string.IsNullOrWhiteSpace(Music.KuwoExePath))
        {
            Music.KuwoExePath = @"D:\酷我音乐\kuwo\kuwomusic\9.3.9.0_BD1\bin\kwmusic.exe";
        }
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
                    bool migrated = MigrateIfNeeded(cfg);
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

            cfg.Widgets["song"] = new WidgetInstanceConfig
            {
                Visible = true,
                X = 1975,
                Y = 35,
                Width = 565,
                Height = 140,
                Locked = true,
                ClickThrough = true,
                HoverAutoHide = true,
                HideWithTopCards = true
            };

            if (cfg.Widgets.TryGetValue("headphone", out var hp))
            {
                hp.Visible = false;
            }
            else
            {
                cfg.Widgets["headphone"] = new WidgetInstanceConfig
                {
                    Visible = false,
                    X = 2420,
                    Y = 50,
                    Width = 114,
                    Height = 128,
                    Locked = true,
                    ClickThrough = true,
                    HoverAutoHide = true,
                    HideWithTopCards = true
                };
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
