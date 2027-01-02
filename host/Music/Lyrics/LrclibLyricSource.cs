using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

public sealed class LrclibLyricSource : ILyricSource
{
    private static readonly HttpClient Http = CreateClient();

    public string Name => "lrclib";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(6500)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "AwaDesk/1.0 (https://github.com/29840awa-dev/AwaDesk)");
        return client;
    }

    private sealed record LrclibCandidate(
        string TrackName,
        string ArtistName,
        string AlbumName,
        int DurationMs,
        string SyncedLyrics,
        double Score,
        double Rank);

    public async Task<LyricSearchResult?> FetchAsync(
        string title,
        string author,
        int? targetDurationMs,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        try
        {
            string primaryUrl = string.IsNullOrWhiteSpace(author)
                ? $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}"
                : $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(author)}";

            var (rawCount, candidates) = await SearchAsync(primaryUrl, title, author, targetDurationMs, cancellationToken);

            // When artist_name search misses (e.g. featured artist listed as "Yuna, USHER")
            // or lacks a duration-aligned match (<= 4s), augment with full-text `q=title author`.
            bool hasAlignedCandidate = targetDurationMs is > 30_000 &&
                candidates.Any(c =>
                    c.Score >= 0.65 &&
                    c.DurationMs > 0 &&
                    Math.Abs(c.DurationMs - targetDurationMs.Value) <= 4_000);

            bool needKeywordSearch = !string.IsNullOrWhiteSpace(author) &&
                (rawCount == 0 || (targetDurationMs is > 30_000 && !hasAlignedCandidate));

            if (needKeywordSearch)
            {
                try
                {
                    string keywordUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{title} {author}")}";
                    var (_, keywordCandidates) = await SearchAsync(keywordUrl, title, author, targetDurationMs, cancellationToken);
                    MergeCandidates(candidates, keywordCandidates);
                }
                catch { }
            }

            // Preserve track_name-only fallback if primary returned empty and keyword search still yielded nothing
            if (candidates.Count == 0 && rawCount == 0 && !string.IsNullOrWhiteSpace(author))
            {
                try
                {
                    string fallbackUrl = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}";
                    var (_, fallbackCandidates) = await SearchAsync(fallbackUrl, title, author, targetDurationMs, cancellationToken);
                    MergeCandidates(candidates, fallbackCandidates);
                }
                catch { }
            }

            if (candidates.Count == 0) return null;

            candidates.Sort((a, b) =>
            {
                int cmp = b.Rank.CompareTo(a.Rank);
                return cmp != 0 ? cmp : b.Score.CompareTo(a.Score);
            });

            foreach (var cand in candidates)
            {
                var lines = LyricParser.ParseLrc(cand.SyncedLyrics);
                if (lines.Count == 0) continue;

                return new LyricSearchResult(
                    Source: Name,
                    MatchedTitle: cand.TrackName,
                    MatchedArtist: cand.ArtistName,
                    Album: cand.AlbumName,
                    CoverUrl: "",
                    DurationMs: cand.DurationMs,
                    IsVerbatim: false,
                    Score: cand.Score,
                    Lines: lines);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(int RawCount, List<LrclibCandidate> Candidates)> SearchAsync(
        string url,
        string title,
        string author,
        int? targetDurationMs,
        CancellationToken cancellationToken)
    {
        var candidates = new List<LrclibCandidate>();

        using var resp = await Http.GetAsync(url, cancellationToken);
        if (!resp.IsSuccessStatusCode) return (0, candidates);

        string json = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return (0, candidates);

        int rawCount = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            rawCount++;

            if (item.TryGetProperty("instrumental", out var instEl) &&
                instEl.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            string? syncedLyrics = item.TryGetProperty("syncedLyrics", out var syncEl) &&
                                   syncEl.ValueKind == JsonValueKind.String
                ? syncEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(syncedLyrics)) continue;

            string trackName = GetStringProp(item, "trackName");
            if (string.IsNullOrWhiteSpace(trackName))
            {
                trackName = GetStringProp(item, "name");
            }
            string artistName = GetStringProp(item, "artistName");
            string albumName = GetStringProp(item, "albumName");

            double score = LyricParser.ScoreCandidate(title, author, trackName, artistName);
            if (score < 0.50) continue;

            int durationMs = 0;
            if (item.TryGetProperty("duration", out var durEl) &&
                durEl.ValueKind == JsonValueKind.Number &&
                durEl.TryGetDouble(out double durationSec) &&
                durationSec > 0)
            {
                durationMs = (int)Math.Round(durationSec * 1000.0);
            }

            double rank = score + LyricParser.ComputeDurationAdjustment(durationMs, targetDurationMs);
            candidates.Add(new LrclibCandidate(
                trackName,
                artistName,
                albumName,
                durationMs,
                syncedLyrics,
                score,
                rank));
        }

        return (rawCount, candidates);
    }

    private static void MergeCandidates(List<LrclibCandidate> target, List<LrclibCandidate> incoming)
    {
        if (incoming.Count == 0) return;

        var indexByKey = new Dictionary<(string Track, string Artist, int DurationMs, int LyricsLen), int>(target.Count + incoming.Count);
        for (int i = 0; i < target.Count; i++)
        {
            var c = target[i];
            var key = (c.TrackName.Trim().ToLowerInvariant(), c.ArtistName.Trim().ToLowerInvariant(), c.DurationMs, c.SyncedLyrics.Length);
            indexByKey.TryAdd(key, i);
        }

        foreach (var cand in incoming)
        {
            var key = (cand.TrackName.Trim().ToLowerInvariant(), cand.ArtistName.Trim().ToLowerInvariant(), cand.DurationMs, cand.SyncedLyrics.Length);
            if (indexByKey.TryGetValue(key, out int existingIdx))
            {
                var cur = target[existingIdx];
                if (cand.Rank > cur.Rank || (Math.Abs(cand.Rank - cur.Rank) < 1e-9 && cand.Score > cur.Score))
                {
                    target[existingIdx] = cand;
                }
            }
            else
            {
                indexByKey[key] = target.Count;
                target.Add(cand);
            }
        }
    }

    private static string GetStringProp(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? "")
            : "";
    }
}
