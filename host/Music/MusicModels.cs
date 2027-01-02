using System;
using System.Collections.Generic;

namespace AwaDesk.Music;

public sealed record TrackInfo(
    bool HasSong,
    string Title,
    string Author,
    string Album,
    string CoverUrl,
    int DurationMs,
    string Source);

public sealed record PlaybackSnapshot(
    bool HasSong,
    string Title,
    string Author,
    bool IsPaused,
    int? ReportedPositionMs = null,
    int? ReportedDurationMs = null,
    int PauseRollbackMs = 0,
    bool ResetClockToZero = false,
    string? Album = null,
    string? LocalCoverUrl = null,
    string SourceId = "kuwo");

public sealed record PlaybackClockPayload(
    bool IsPaused,
    int PositionMs,
    long TimestampMs,
    int OffsetMs,
    int DurationMs,
    int SongOffsetMs = 0);

public sealed record LyricWord(
    int StartMs,
    int DurationMs,
    string Text);

public sealed record LyricLine(
    int StartMs,
    int EndMs,
    string Text,
    string? Translation,
    IReadOnlyList<LyricWord>? Words,
    string? Romanization = null);

public sealed record LyricDocument(
    bool HasLyrics,
    bool IsVerbatim,
    string Source,
    IReadOnlyList<LyricLine> Lines,
    string NoLyricText);

public sealed record TrackEarlyMeta(
    string Album,
    string CoverUrl,
    int DurationMs);

public sealed record SmtcSessionSnapshot(
    string Aumid,
    string Status,
    string Title,
    bool IsRecognized,
    string SourceId = "",
    string DisplayName = "");

public sealed record LyricSearchResult(
    string Source,
    string MatchedTitle,
    string MatchedArtist,
    string Album,
    string CoverUrl,
    int DurationMs,
    bool IsVerbatim,
    double Score,
    IReadOnlyList<LyricLine> Lines);

public sealed class LyricCacheEntry
{
    public const int CurrentSchemaVersion = 18;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Album { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public int DurationMs { get; set; }
    public string Source { get; set; } = "";
    public bool HasLyrics { get; set; }
    public bool IsVerbatim { get; set; }
    public int OffsetMs { get; set; }
    public List<LyricLine> Lines { get; set; } = new();
    public long CachedAtUnixMs { get; set; }
}
