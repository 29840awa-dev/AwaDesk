using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

/// <summary>
/// Kugou KRC true verbatim lyric source (zero extra NuGet dependencies: HttpClient + ZLibStream).
/// Searches Kugou lyrics candidates (with mobilecdn song-hash fallback), downloads KRC payload,
/// decrypts via Base64 -> "krc1" header check -> 16-byte cycling XOR -> ZLibStream -> UTF-8.
/// </summary>
public sealed class KugouLyricSource : ILyricSource
{
    private static readonly HttpClient Http = CreateClient();

    // Standard Kugou KRC 16-byte cycling XOR key
    private static readonly byte[] KrcXorKey =
    {
        64, 71, 97, 119, 94, 50, 116, 71,
        81, 54, 49, 45, 206, 210, 110, 105
    };

    public string Name => "kugou";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(3200)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public async Task<LyricSearchResult?> FetchAsync(string title, string author, int? targetDurationMs, CancellationToken cancellationToken)
    {
        try
        {
            var (candidates, albumName, songDurationMs) = await ResolveCandidatesAsync(title, title, author, targetDurationMs, cancellationToken);

            static bool IsDurationAligned(int durMs, int? targetMs) =>
                targetMs is null or <= 30_000 ||
                durMs <= 0 ||
                Math.Abs(durMs - targetMs.Value) <= 5_000;

            bool hasHighConfidenceAligned = candidates.Any(c =>
                c.Score >= 0.78 && IsDurationAligned(c.DurationMs, targetDurationMs));

            string baseTitle = LyricParser.StripHyphenVersionSuffix(title);
            if (!hasHighConfidenceAligned &&
                !string.IsNullOrWhiteSpace(baseTitle) &&
                !string.Equals(baseTitle, title.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var (fallbackCandidates, fallbackAlbum, fallbackDurMs) = await ResolveCandidatesAsync(baseTitle, title, author, targetDurationMs, cancellationToken);
                MergeCandidates(candidates, fallbackCandidates);
                if (string.IsNullOrWhiteSpace(albumName) && !string.IsNullOrWhiteSpace(fallbackAlbum))
                {
                    albumName = fallbackAlbum;
                }
                if (songDurationMs <= 0 && fallbackDurMs > 0)
                {
                    songDurationMs = fallbackDurMs;
                }
                int? sortDurMs = targetDurationMs is > 0 ? targetDurationMs : (songDurationMs > 0 ? songDurationMs : null);
                SortCandidates(candidates, title, sortDurMs);
            }

            if (candidates.Count == 0) return null;

            // Try up to top 2 candidates in case the first KRC fails decryption or has empty lines
            int maxTries = Math.Min(2, candidates.Count);
            for (int i = 0; i < maxTries; i++)
            {
                var cand = candidates[i];
                var downloaded = await DownloadKrcAsync(cand.Id, cand.AccessKey, cancellationToken);
                if (downloaded is null) continue;

                var (rawContent, fmt) = downloaded.Value;
                List<LyricLine> lines;
                bool isVerbatim = false;

                if (string.Equals(fmt, "krc", StringComparison.OrdinalIgnoreCase))
                {
                    string? plainKrc = TryDecryptKrc(rawContent);
                    if (!string.IsNullOrWhiteSpace(plainKrc))
                    {
                        lines = LyricParser.ParseKrc(plainKrc);
                        if (lines.Count > 0)
                        {
                            isVerbatim = lines.Any(l => l.Words is { Count: > 0 });
                        }
                    }
                    else
                    {
                        lines = new List<LyricLine>();
                    }
                }
                else
                {
                    string? decodedLrc = TryDecodeBase64Utf8(rawContent);
                    lines = !string.IsNullOrWhiteSpace(decodedLrc)
                        ? LyricParser.ParseLrc(decodedLrc)
                        : new List<LyricLine>();
                }

                if (lines.Count == 0) continue;

                int finalDur = cand.DurationMs > 0 ? cand.DurationMs : songDurationMs;
                return new LyricSearchResult(
                    Source: Name,
                    MatchedTitle: cand.Song,
                    MatchedArtist: cand.Singer,
                    Album: albumName,
                    CoverUrl: "",
                    DurationMs: finalDur,
                    IsVerbatim: isVerbatim,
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

    private readonly record struct KugouLyricCandidate(
        string Id,
        string AccessKey,
        string Song,
        string Singer,
        int DurationMs,
        int KrcType,
        int KugouScore,
        double Score);

    private readonly record struct KugouSongMeta(
        string Hash,
        string Song,
        string Singer,
        string Album,
        int DurationMs,
        double Score);

    private static async Task<(List<KugouLyricCandidate> Candidates, string AlbumName, int SongDurationMs)> ResolveCandidatesAsync(
        string searchTitle,
        string originalTitle,
        string author,
        int? targetDurationMs,
        CancellationToken cancellationToken)
    {
        string query = string.IsNullOrWhiteSpace(author) ? searchTitle : $"{searchTitle} {author}";
        string dashQuery = string.IsNullOrWhiteSpace(author) ? searchTitle : $"{author} - {searchTitle}";

        string albumName = "";
        int songDurationMs = 0;
        List<KugouLyricCandidate> candidates;

        // 1. Resolve exact studio song hash & duration via mobilecdn (aligned to targetDurationMs when available)
        var songHit = await SearchSongMetaAsync(query, originalTitle, author, targetDurationMs, cancellationToken);
        if (songHit is not null)
        {
            albumName = songHit.Value.Album;
            songDurationMs = songHit.Value.DurationMs;
            string guidedKeyword = string.IsNullOrWhiteSpace(songHit.Value.Singer)
                ? songHit.Value.Song
                : $"{songHit.Value.Singer} - {songHit.Value.Song}";

            // Prefer caller's exact targetDurationMs ruler so Kugou returns KRC for the exact same audio master
            int? preferredDurationMs = targetDurationMs is > 0
                ? targetDurationMs
                : (songHit.Value.DurationMs > 0 ? songHit.Value.DurationMs : null);

            bool hashMatchesTarget = targetDurationMs is null or <= 0 ||
                                     songHit.Value.DurationMs <= 0 ||
                                     Math.Abs(songHit.Value.DurationMs - targetDurationMs.Value) <= 8_000;

            candidates = await SearchLyricCandidatesAsync(
                guidedKeyword,
                originalTitle,
                author,
                hashMatchesTarget ? songHit.Value.Hash : null,
                preferredDurationMs,
                cancellationToken);

            if (candidates.Count == 0 && hashMatchesTarget)
            {
                candidates = await SearchLyricCandidatesAsync(dashQuery, originalTitle, author, null, preferredDurationMs, cancellationToken);
            }
            else if (candidates.Count == 0 && !hashMatchesTarget)
            {
                // Fallback to songHit's own hash if duration-guided keyword search returned nothing
                candidates = await SearchLyricCandidatesAsync(guidedKeyword, originalTitle, author, songHit.Value.Hash, songHit.Value.DurationMs, cancellationToken);
            }
        }
        else
        {
            int? preferredDurationMs = targetDurationMs is > 0 ? targetDurationMs : null;
            candidates = await SearchLyricCandidatesAsync(dashQuery, originalTitle, author, null, preferredDurationMs, cancellationToken);
            if (candidates.Count == 0)
            {
                candidates = await SearchLyricCandidatesAsync(query, originalTitle, author, null, preferredDurationMs, cancellationToken);
            }
        }

        return (candidates, albumName, songDurationMs);
    }

    private static void MergeCandidates(List<KugouLyricCandidate> target, List<KugouLyricCandidate> incoming)
    {
        if (incoming.Count == 0) return;

        var indexByKey = new Dictionary<(string Id, string AccessKey), int>(target.Count + incoming.Count);
        for (int i = 0; i < target.Count; i++)
        {
            indexByKey.TryAdd((target[i].Id, target[i].AccessKey), i);
        }

        foreach (var cand in incoming)
        {
            var key = (cand.Id, cand.AccessKey);
            if (indexByKey.TryGetValue(key, out int idx))
            {
                var cur = target[idx];
                if (cand.Score > cur.Score || (Math.Abs(cand.Score - cur.Score) < 1e-9 && cand.KugouScore > cur.KugouScore))
                {
                    target[idx] = cand;
                }
            }
            else
            {
                indexByKey[key] = target.Count;
                target.Add(cand);
            }
        }
    }

    private static void SortCandidates(List<KugouLyricCandidate> results, string title, int? durationMs)
    {
        bool hasFullLengthCandidate = results.Any(r => r.DurationMs >= 90_000);
        results.Sort((a, b) =>
        {
            double Rank(KugouLyricCandidate c)
            {
                double r = c.Score + LyricParser.ComputeDurationAdjustment(c.DurationMs, durationMs);
                if (durationMs is > 30_000 && c.DurationMs > 0)
                {
                    int diff = Math.Abs(c.DurationMs - durationMs.Value);
                    if (diff <= 5_000) r += 0.35;
                }
                if (LyricParser.HasUnrequestedVersionTag(title, c.Song)) r -= 0.15;
                if (c.KrcType == 1) r += 0.05;
                if (hasFullLengthCandidate && c.DurationMs > 0 && c.DurationMs < 90_000) r -= 0.25;
                return r;
            }

            int cmp = Rank(b).CompareTo(Rank(a));
            return cmp != 0 ? cmp : b.KugouScore.CompareTo(a.KugouScore);
        });
    }

    private static async Task<List<KugouLyricCandidate>> SearchLyricCandidatesAsync(
        string query,
        string title,
        string author,
        string? hash,
        int? durationMs,
        CancellationToken ct)
    {
        var results = new List<KugouLyricCandidate>();
        try
        {
            var sb = new StringBuilder("https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=");
            sb.Append(Uri.EscapeDataString(query));
            if (durationMs is > 0)
            {
                sb.Append("&duration=").Append(durationMs.Value);
            }
            if (!string.IsNullOrWhiteSpace(hash))
            {
                sb.Append("&hash=").Append(Uri.EscapeDataString(hash));
            }

            using var resp = await Http.GetAsync(sb.ToString(), ct);
            if (!resp.IsSuccessStatusCode) return results;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("candidates", out var candsEl) ||
                candsEl.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            bool queryMentionsPiano =
                title.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                author.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("钢琴", StringComparison.Ordinal) ||
                author.Contains("钢琴", StringComparison.Ordinal);

            int idx = 0;
            foreach (var c in candsEl.EnumerateArray())
            {
                int curIdx = idx++;
                string id = ReadStringProp(c, "id");
                string accessKey = ReadStringProp(c, "accesskey");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(accessKey))
                    continue;

                string song = ReadStringProp(c, "song");
                string singer = ReadStringProp(c, "singer");
                int dur = ReadIntProp(c, "duration");
                int krcType = ReadIntProp(c, "krctype");
                int kgScore = ReadIntProp(c, "score");

                double score = LyricParser.ScoreCandidate(title, author, song, singer);
                bool isUnrequestedPianoArtist = !queryMentionsPiano &&
                    (singer.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                     singer.Contains("钢琴", StringComparison.Ordinal));
                if (isUnrequestedPianoArtist)
                {
                    score = Math.Max(0.0, score - 0.12);
                }

                // When queried by exact matched hash, trust Kugou's hash mapping slightly more if title is empty
                if (score < 0.42 && !string.IsNullOrWhiteSpace(hash) && string.IsNullOrWhiteSpace(song))
                {
                    score = 0.78;
                }

                bool highArtistMatch = !string.IsNullOrWhiteSpace(author) &&
                                       LyricParser.ComputeTextSimilarity(author, singer) >= 0.80;
                int maxCrossScriptIdx = highArtistMatch ? 8 : 5;
                if (score < 0.42 &&
                    !isUnrequestedPianoArtist &&
                    (!string.IsNullOrWhiteSpace(hash) || curIdx < maxCrossScriptIdx) &&
                    LyricParser.IsCrossScriptArtist(title, song) &&
                    !LyricParser.HasUnrequestedVersionTag(title, song) &&
                    (!string.IsNullOrWhiteSpace(hash) ||
                     (durationMs is > 30_000 && dur > 0 && Math.Abs(dur - durationMs.Value) <= 5_000)))
                {
                    score = 0.55;
                }
                if (score < 0.42) continue;

                results.Add(new KugouLyricCandidate(id, accessKey, song, singer, dur, krcType, kgScore, score));
            }

            // When a targetDurationMs ruler is known, eliminate >15s mismatched/cut KRC candidates
            if (durationMs is > 30_000)
            {
                results.RemoveAll(c => c.DurationMs > 0 && Math.Abs(c.DurationMs - durationMs.Value) > 15_000);
            }

            SortCandidates(results, title, durationMs);
        }
        catch { }

        return results;
    }

    private static async Task<KugouSongMeta?> SearchSongMetaAsync(
        string query,
        string title,
        string author,
        int? targetDurationMs,
        CancellationToken ct)
    {
        try
        {
            // Note: mobilecdn.kugou.com only serves valid responses over HTTP (its HTTPS cert is invalid)
            string url = $"http://mobilecdn.kugou.com/api/v3/search/song?format=json&keyword={Uri.EscapeDataString(query)}&page=1&pagesize=8&showtype=1";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                dataEl.ValueKind != JsonValueKind.Object ||
                !dataEl.TryGetProperty("info", out var infoEl) ||
                infoEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            bool queryMentionsPiano =
                title.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                author.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("钢琴", StringComparison.Ordinal) ||
                author.Contains("钢琴", StringComparison.Ordinal);

            KugouSongMeta? best = null;
            double bestRank = double.NegativeInfinity;
            int idx = 0;
            foreach (var item in infoEl.EnumerateArray())
            {
                int curIdx = idx++;
                string hash = ReadStringProp(item, "hash");
                if (string.IsNullOrWhiteSpace(hash)) continue;

                string song = ReadStringProp(item, "songname");
                string singer = ReadStringProp(item, "singername");
                string album = ReadStringProp(item, "album_name");
                int durSec = ReadIntProp(item, "duration");
                int durMs = durSec * 1000;
                double score = LyricParser.ScoreCandidate(title, author, song, singer);
                bool isUnrequestedPianoArtist = !queryMentionsPiano &&
                    (singer.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                     singer.Contains("钢琴", StringComparison.Ordinal));
                if (isUnrequestedPianoArtist)
                {
                    score = Math.Max(0.0, score - 0.12);
                }

                bool highArtistMatch = !string.IsNullOrWhiteSpace(author) &&
                                       LyricParser.ComputeTextSimilarity(author, singer) >= 0.80;
                int maxCrossScriptIdx = highArtistMatch ? 8 : 5;
                if (score < 0.45 &&
                    !isUnrequestedPianoArtist &&
                    curIdx < maxCrossScriptIdx &&
                    LyricParser.IsCrossScriptArtist(title, song) &&
                    !LyricParser.HasUnrequestedVersionTag(title, song) &&
                    targetDurationMs is > 30_000 &&
                    durMs > 0 &&
                    Math.Abs(durMs - targetDurationMs.Value) <= 5_000)
                {
                    score = 0.55;
                }
                if (score < 0.45) continue;

                double rank = score + LyricParser.ComputeDurationAdjustment(durMs, targetDurationMs);
                if (LyricParser.HasUnrequestedVersionTag(title, song))
                {
                    rank -= 0.15;
                }
                if (targetDurationMs is > 30_000 && durMs > 0)
                {
                    int diff = Math.Abs(durMs - targetDurationMs.Value);
                    if (diff <= 5_000) rank += 0.25;
                    else if (diff > 15_000) rank -= 0.35;
                }
                // Penalize short clips (< 90s) when selecting primary song hash
                if (durSec > 0 && durSec < 90 && (targetDurationMs is null or >= 90_000))
                {
                    rank -= 0.20;
                }

                if (best is null || rank > bestRank)
                {
                    bestRank = rank;
                    best = new KugouSongMeta(hash, song, singer, album, durMs, score);
                }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(string Content, string Fmt)?> DownloadKrcAsync(
        string id,
        string accessKey,
        CancellationToken ct)
    {
        try
        {
            string url = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(id)}&accesskey={Uri.EscapeDataString(accessKey)}&fmt=krc&charset=utf8";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string content = ReadStringProp(root, "content");
            if (string.IsNullOrWhiteSpace(content)) return null;

            string fmt = ReadStringProp(root, "fmt");
            if (string.IsNullOrWhiteSpace(fmt)) fmt = "krc";
            return (content, fmt);
        }
        catch
        {
            return null;
        }
    }

    public static string? TryDecryptKrc(string base64Content)
    {
        try
        {
            byte[] raw = Convert.FromBase64String(base64Content);
            if (raw.Length <= 4) return null;

            // Validate magic header "krc1"
            if (raw[0] != (byte)'k' || raw[1] != (byte)'r' || raw[2] != (byte)'c' || raw[3] != (byte)'1')
                return null;

            byte[] xored = new byte[raw.Length - 4];
            for (int i = 0; i < xored.Length; i++)
            {
                xored[i] = (byte)(raw[i + 4] ^ KrcXorKey[i & 15]);
            }

            using var inputMs = new MemoryStream(xored);
            using var zlib = new ZLibStream(inputMs, CompressionMode.Decompress);
            using var outputMs = new MemoryStream();
            zlib.CopyTo(outputMs);

            string text = Encoding.UTF8.GetString(outputMs.ToArray());
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }
            return text;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryDecodeBase64Utf8(string base64Content)
    {
        try
        {
            byte[] raw = Convert.FromBase64String(base64Content);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return null;
        }
    }

    private static string ReadStringProp(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop)) return "";
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? "",
            JsonValueKind.Number => prop.GetRawText(),
            _ => ""
        };
    }

    private static int ReadIntProp(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop)) return 0;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)) return v;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int sv)) return sv;
        return 0;
    }
}
