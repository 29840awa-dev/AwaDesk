using System;
using System.Collections.Generic;
using System.Linq;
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

            bool queryMentionsPiano =
                title.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                author.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("钢琴", StringComparison.Ordinal) ||
                author.Contains("钢琴", StringComparison.Ordinal);

            var candidates = new List<NeteaseCandidate>();

            int searchIdx = 0;
            foreach (var song in songsEl.EnumerateArray())
            {
                int curIdx = searchIdx++;
                long id = song.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long v) ? v : 0;
                if (id <= 0) continue;

                string sName = song.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string sArtist = ExtractArtists(song);
                double score = LyricParser.ScoreCandidate(title, author, sName, sArtist);
                int dt = song.TryGetProperty("dt", out var dtEl) && dtEl.TryGetInt32(out int dtVal) ? dtVal : 0;

                // Penalize pure-piano cover artists when the query did not ask for a piano version
                bool isUnrequestedPianoArtist = !queryMentionsPiano &&
                    (sArtist.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                     sArtist.Contains("钢琴", StringComparison.Ordinal));
                if (isUnrequestedPianoArtist)
                {
                    score = Math.Max(0.0, score - 0.12);
                }

                // Retain top-3 duration-aligned cross-script title candidates (e.g. "Byoushinwo Kamu" -> "秒針を噛む")
                // for downstream lyric-text cross-verification in LyricService.
                if (score < 0.42 &&
                    !isUnrequestedPianoArtist &&
                    curIdx < 3 &&
                    LyricParser.IsCrossScriptArtist(title, sName) &&
                    !LyricParser.HasUnrequestedVersionTag(title, sName) &&
                    targetDurationMs is > 30_000 &&
                    dt > 0 &&
                    Math.Abs(dt - targetDurationMs.Value) <= 5_000)
                {
                    score = 0.55;
                }

                if (score < 0.42) continue;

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

            static bool HasTranslation(LyricSearchResult? r) =>
                r is not null && r.Lines.Any(l => !string.IsNullOrEmpty(l.Translation));

            static bool HasRomanization(LyricSearchResult? r) =>
                r is not null && r.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization));

            static bool HasSubstantialLyrics(LyricSearchResult? r) =>
                r is not null && r.Lines.Count >= 3;

            int maxProbe = Math.Min(3, candidates.Count);
            LyricSearchResult? bestRes = null;
            NeteaseCandidate? bestCand = null;

            for (int i = 0; i < maxProbe; i++)
            {
                var cand = candidates[i];

                if (i > 0 && bestRes is not null && HasSubstantialLyrics(bestRes))
                {
                    bool bestIsVerbatim = bestRes.IsVerbatim;
                    bool bestHasTrans = HasTranslation(bestRes);
                    bool bestHasRoma = HasRomanization(bestRes);
                    bool bestNeedsRoma = !bestHasRoma && LyricParser.ContainsKanaOrHangul(bestRes.Lines);
                    bool bestIsChinese = LyricParser.IsPredominantlyChinese(bestRes.Lines);

                    // Already have optimal verbatim (with translation + romanization when Kana/Hangul, or native Chinese)
                    if (bestIsVerbatim && (bestIsChinese || (bestHasTrans && !bestNeedsRoma)))
                        break;

                    bool sameVersion = bestCand is not null &&
                                       IsSameVersionCandidate(title, bestCand, cand, targetDurationMs);
                    if (!sameVersion)
                        continue;

                    bool rankClose = bestCand is not null && (bestCand.Rank - cand.Rank) <= 0.12;
                    if (bestIsVerbatim)
                    {
                        // Only probe further to find missing translation or romanization for a close-ranked foreign verbatim track
                        if (!rankClose) continue;
                    }
                    else
                    {
                        // Non-verbatim: probe if close-ranked for translation/romanization, or allow verbatim upgrade
                        if (bestHasTrans && !bestNeedsRoma && !rankClose) continue;
                    }
                }

                var res = await FetchLyricForCandidateAsync(cand, cancellationToken);
                if (res is null || res.Lines.Count == 0)
                    continue;

                if (bestRes is null)
                {
                    bestRes = res;
                    bestCand = cand;
                    continue;
                }

                bool prevHasLyrics = HasSubstantialLyrics(bestRes);
                bool curHasLyrics = HasSubstantialLyrics(res);
                bool prevHasTrans = HasTranslation(bestRes);
                bool curHasTrans = HasTranslation(res);
                bool prevHasRoma = HasRomanization(bestRes);
                bool curHasRoma = HasRomanization(res);
                bool prevVerbatim = bestRes.IsVerbatim && prevHasLyrics;
                bool curVerbatim = res.IsVerbatim && curHasLyrics;

                if (!prevHasLyrics && curHasLyrics)
                {
                    bestRes = res;
                    bestCand = cand;
                }
                else if (prevVerbatim && curHasLyrics &&
                         ((!prevHasTrans && curHasTrans) || (!prevHasRoma && curHasRoma)))
                {
                    // Preserve verbatim timing while grafting missing translation/romanization from the close-ranked peer
                    var grafted = LyricParser.TryGraftTranslations(bestRes.Lines, res.Lines, out _, out _)
                                  ?? LyricParser.TryGraftTranslationsBySequence(bestRes.Lines, res.Lines, out _, out _);
                    if (grafted is not null)
                    {
                        bestRes = bestRes with { Lines = grafted };
                    }
                }
                else if (curHasLyrics && prevHasLyrics)
                {
                    int curTier = (curVerbatim ? 4 : 0) + (curHasTrans ? 2 : 0) + (curHasRoma ? 1 : 0);
                    int prevTier = (prevVerbatim ? 4 : 0) + (prevHasTrans ? 2 : 0) + (prevHasRoma ? 1 : 0);
                    if (curTier > prevTier)
                    {
                        if ((prevHasTrans && !curHasTrans) || (prevHasRoma && !curHasRoma))
                        {
                            var grafted = LyricParser.TryGraftTranslations(res.Lines, bestRes.Lines, out _, out _)
                                          ?? LyricParser.TryGraftTranslationsBySequence(res.Lines, bestRes.Lines, out _, out _);
                            if (grafted is not null)
                            {
                                res = res with { Lines = grafted };
                            }
                        }
                        bestRes = res;
                        bestCand = cand;
                    }
                }
            }

            return bestRes;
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
        bool crossScriptSameSong =
            primary.Score >= 0.55 &&
            secondary.Score >= 0.55 &&
            LyricParser.ComputeTextSimilarity(primary.Title, secondary.Title) >= 0.90;

        if (!crossScriptSameSong &&
            (secondary.Score < 0.65 || secondary.Score < primary.Score - 0.15))
        {
            return false;
        }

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
            string lyricUrl = $"https://music.163.com/api/song/lyric?id={cand.Id}&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1&rv=-1&yrv=-1";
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
            string? yromalrc = GetNestedString(root, "yromalrc", "lyric");
            string? romalrc = GetNestedString(root, "romalrc", "lyric");
            string? romanization = !string.IsNullOrWhiteSpace(yromalrc) ? yromalrc : romalrc;

            List<LyricLine> lines;
            bool isVerbatim = false;

            if (!string.IsNullOrWhiteSpace(yrc))
            {
                lines = LyricParser.ParseYrc(yrc, translation, romanization);
                if (lines.Count > 0)
                {
                    isVerbatim = true;
                }
                else
                {
                    lines = LyricParser.ParseLrc(lrc ?? "", translation, romanization);
                }
            }
            else if (!string.IsNullOrWhiteSpace(klyric))
            {
                lines = LyricParser.ParseYrc(klyric, translation, romanization);
                if (lines.Count > 0)
                {
                    isVerbatim = true;
                }
                else
                {
                    lines = LyricParser.ParseLrc(lrc ?? "", translation, romanization);
                }
            }
            else
            {
                lines = LyricParser.ParseLrc(lrc ?? "", translation, romanization);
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
