using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

public sealed class NeteaseLyricSource : ILyricSource
{
    private static readonly HttpClient Http = CreateClient();

    public string Name => "netease";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(3200)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "os=pc");
        return client;
    }

    private sealed record NeteaseCandidate(
        long Id,
        double Score,
        double Rank,
        string Title,
        string Artist,
        string Album,
        string CoverUrl,
        int DurationMs);

    public async Task<LyricSearchResult?> FetchAsync(string title, string author, int? targetDurationMs, CancellationToken cancellationToken)
    {
        try
        {
            string query = string.IsNullOrWhiteSpace(author) ? title : $"{title} {author}";
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["s"] = query,
                ["type"] = "1",
                ["limit"] = "8",
                ["offset"] = "0"
            });

            using var searchResp = await Http.PostAsync("https://music.163.com/api/cloudsearch/pc", form, cancellationToken);
            if (!searchResp.IsSuccessStatusCode) return null;

            string searchJson = await searchResp.Content.ReadAsStringAsync(cancellationToken);
            using var searchDoc = JsonDocument.Parse(searchJson);
            if (!searchDoc.RootElement.TryGetProperty("result", out var resultEl) ||
                !resultEl.TryGetProperty("songs", out var songsEl) ||
                songsEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var candidates = new List<NeteaseCandidate>();

            foreach (var song in songsEl.EnumerateArray())
            {
                long id = song.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long v) ? v : 0;
                if (id <= 0) continue;

                string sName = song.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string sArtist = ExtractArtists(song);
                double score = LyricParser.ScoreCandidate(title, author, sName, sArtist);
                if (score < 0.42) continue;

                int dt = song.TryGetProperty("dt", out var dtEl) && dtEl.TryGetInt32(out int dtVal) ? dtVal : 0;
                double rank = score + LyricParser.ComputeDurationAdjustment(dt, targetDurationMs);

                string album = "";
                string cover = "";
                if (song.TryGetProperty("al", out var alEl) && alEl.ValueKind == JsonValueKind.Object)
                {
                    album = alEl.TryGetProperty("name", out var anEl) ? (anEl.GetString() ?? "") : "";
                    string pic = alEl.TryGetProperty("picUrl", out var pEl) ? (pEl.GetString() ?? "") : "";
                    if (pic.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    {
                        pic = "https://" + pic[7..];
                    }
                    cover = pic;
                }

                candidates.Add(new NeteaseCandidate(id, score, rank, sName, sArtist, album, cover, dt));
            }

            if (candidates.Count == 0) return null;

            candidates.Sort((a, b) => b.Rank.CompareTo(a.Rank));

            var primaryCand = candidates[0];
            var primaryRes = await FetchLyricForCandidateAsync(primaryCand, cancellationToken);

            // If primary candidate has verbatim YRC lyrics, return immediately
            if (primaryRes is not null && primaryRes.IsVerbatim && primaryRes.Lines.Count >= 3)
            {
                return primaryRes;
            }

            // Otherwise, try the #2 ranked candidate when #1 lacks lyrics or lacks YRC
            if (candidates.Count >= 2)
            {
                var secondaryCand = candidates[1];
                bool primaryHasLyrics = primaryRes is not null && primaryRes.Lines.Count > 0;

                if (!primaryHasLyrics)
                {
                    var secondaryRes = await FetchLyricForCandidateAsync(secondaryCand, cancellationToken);
                    if (secondaryRes is not null && secondaryRes.Lines.Count > 0)
                    {
                        return secondaryRes;
                    }
                }
                else if (IsSameVersionCandidate(title, primaryCand, secondaryCand, targetDurationMs))
                {
                    var secondaryRes = await FetchLyricForCandidateAsync(secondaryCand, cancellationToken);
                    if (secondaryRes is not null && secondaryRes.IsVerbatim && secondaryRes.Lines.Count >= 3)
                    {
                        return secondaryRes;
                    }
                }
            }

            return primaryRes;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSameVersionCandidate(
        string queryTitle,
        NeteaseCandidate primary,
        NeteaseCandidate secondary,
        int? targetDurationMs)
    {
        if (secondary.Score < 0.65 || secondary.Score < primary.Score - 0.15)
            return false;

        if (LyricParser.HasUnrequestedVersionTag(queryTitle, secondary.Title) &&
            !LyricParser.HasUnrequestedVersionTag(queryTitle, primary.Title))
        {
            return false;
        }

        if (targetDurationMs is > 30_000 && secondary.DurationMs > 0)
        {
            if (Math.Abs(secondary.DurationMs - targetDurationMs.Value) > 6_000)
                return false;
        }
        else if (primary.DurationMs > 0 && secondary.DurationMs > 0)
        {
            if (Math.Abs(secondary.DurationMs - primary.DurationMs) > 6_000)
                return false;
        }

        return true;
    }

    private async Task<LyricSearchResult?> FetchLyricForCandidateAsync(NeteaseCandidate cand, CancellationToken cancellationToken)
    {
        try
        {
            string lyricUrl = $"https://music.163.com/api/song/lyric?id={cand.Id}&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1&yrv=-1";
            using var lyricResp = await Http.GetAsync(lyricUrl, cancellationToken);
            if (!lyricResp.IsSuccessStatusCode) return null;

            string lyricJson = await lyricResp.Content.ReadAsStringAsync(cancellationToken);
            using var lyricDoc = JsonDocument.Parse(lyricJson);
            var root = lyricDoc.RootElement;

            string? yrc = GetNestedString(root, "yrc", "lyric");
            string? klyric = GetNestedString(root, "klyric", "lyric");
            string? lrc = GetNestedString(root, "lrc", "lyric");
            string? ytlrc = GetNestedString(root, "ytlrc", "lyric");
            string? tlyric = GetNestedString(root, "tlyric", "lyric");
            string? translation = !string.IsNullOrWhiteSpace(ytlrc) ? ytlrc : tlyric;

            List<LyricLine> lines;
            bool isVerbatim = false;

            if (!string.IsNullOrWhiteSpace(yrc))
            {
                lines = LyricParser.ParseYrc(yrc, translation);
                if (lines.Count > 0)
                {
                    isVerbatim = true;
                }
                else
                {
                    lines = LyricParser.ParseLrc(lrc ?? "", translation);
                }
            }
            else if (!string.IsNullOrWhiteSpace(klyric))
            {
                lines = LyricParser.ParseYrc(klyric, translation);
                if (lines.Count > 0)
                {
                    isVerbatim = true;
                }
                else
                {
                    lines = LyricParser.ParseLrc(lrc ?? "", translation);
                }
            }
            else
            {
                lines = LyricParser.ParseLrc(lrc ?? "", translation);
            }

            return new LyricSearchResult(
                Source: Name,
                MatchedTitle: cand.Title,
                MatchedArtist: cand.Artist,
                Album: cand.Album,
                CoverUrl: cand.CoverUrl,
                DurationMs: cand.DurationMs,
                IsVerbatim: isVerbatim,
                Score: cand.Score,
                Lines: lines);
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractArtists(JsonElement song)
    {
        if (!song.TryGetProperty("ar", out var arEl) || arEl.ValueKind != JsonValueKind.Array)
            return "";

        var names = new List<string>();
        foreach (var a in arEl.EnumerateArray())
        {
            if (a.TryGetProperty("name", out var nEl))
            {
                string? name = nEl.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
            }
        }
        return string.Join("/", names);
    }

    private static string? GetNestedString(JsonElement root, string objProp, string strProp)
    {
        if (root.TryGetProperty(objProp, out var obj) &&
            obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(strProp, out var str) &&
            str.ValueKind == JsonValueKind.String)
        {
            return str.GetString();
        }
        return null;
    }
}
