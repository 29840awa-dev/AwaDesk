using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

public sealed class QQMusicLyricSource : ILyricSource
{
    private static readonly HttpClient Http = CreateClient();

    public string Name => "qq";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://y.qq.com/");
        return client;
    }

    public async Task<LyricSearchResult?> FetchAsync(string title, string author, int? targetDurationMs, CancellationToken cancellationToken)
    {
        try
        {
            string query = string.IsNullOrWhiteSpace(author) ? title : $"{title} {author}";
            var candidates = await SearchCandidatesAsync(query, title, author, targetDurationMs, cancellationToken);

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
                string fallbackQuery = string.IsNullOrWhiteSpace(author) ? baseTitle : $"{baseTitle} {author}";
                var fallbackCandidates = await SearchCandidatesAsync(fallbackQuery, title, author, targetDurationMs, cancellationToken);
                MergeCandidates(candidates, fallbackCandidates);
            }

            if (candidates.Count == 0) return null;

            candidates.Sort((a, b) =>
            {
                int cmp = b.Rank.CompareTo(a.Rank);
                return cmp != 0 ? cmp : b.Score.CompareTo(a.Score);
            });

            int maxTries = Math.Min(2, candidates.Count);
            for (int i = 0; i < maxTries; i++)
            {
                var candidate = candidates[i];

                // Try QQ PlayLyricInfo first (supports QRC verbatim + LRC + translation + romanization)
                var (qrcText, lrcText, transText, romaText) = await FetchPlayLyricInfoAsync(candidate.SongId, candidate.SongMid, cancellationToken);

                if (string.IsNullOrWhiteSpace(qrcText) && string.IsNullOrWhiteSpace(lrcText))
                {
                    (lrcText, transText) = await FetchLegacyLyricAsync(candidate.SongMid, cancellationToken);
                }

                List<LyricLine> lines;
                bool isVerbatim = false;

                if (!string.IsNullOrWhiteSpace(qrcText))
                {
                    lines = LyricParser.ParseQrc(qrcText, transText, romaText);
                    if (lines.Count > 0)
                    {
                        isVerbatim = true;
                    }
                    else
                    {
                        lines = LyricParser.ParseLrc(lrcText ?? "", transText, romaText);
                    }
                }
                else
                {
                    lines = LyricParser.ParseLrc(lrcText ?? "", transText, romaText);
                }

                if (lines.Count == 0 && i + 1 < maxTries) continue;

                string coverUrl = string.IsNullOrWhiteSpace(candidate.AlbumMid)
                    ? ""
                    : $"https://y.gtimg.cn/music/photo_new/T002R500x500M000{candidate.AlbumMid}.jpg";

                return new LyricSearchResult(
                    Source: Name,
                    MatchedTitle: candidate.Title,
                    MatchedArtist: candidate.Artist,
                    Album: candidate.Album,
                    CoverUrl: coverUrl,
                    DurationMs: candidate.DurationMs,
                    IsVerbatim: isVerbatim,
                    Score: candidate.Score,
                    Lines: lines);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private readonly record struct QQCandidate(
        long SongId,
        string SongMid,
        string Title,
        string Artist,
        string Album,
        string AlbumMid,
        int DurationMs,
        double Score,
        double Rank);

    private static async Task<List<QQCandidate>> SearchCandidatesAsync(
        string query,
        string title,
        string author,
        int? targetDurationMs,
        CancellationToken ct)
    {
        var list = await SearchMusicUAsync(query, title, author, targetDurationMs, ct);
        if (list.Count > 0) return list;
        return await SearchLegacyCgiAsync(query, title, author, targetDurationMs, ct);
    }

    private static void MergeCandidates(List<QQCandidate> target, List<QQCandidate> incoming)
    {
        if (incoming.Count == 0) return;

        var indexByMid = new Dictionary<string, int>(target.Count + incoming.Count, StringComparer.Ordinal);
        for (int i = 0; i < target.Count; i++)
        {
            indexByMid.TryAdd(target[i].SongMid, i);
        }

        foreach (var cand in incoming)
        {
            if (indexByMid.TryGetValue(cand.SongMid, out int idx))
            {
                var cur = target[idx];
                if (cand.Rank > cur.Rank || (Math.Abs(cand.Rank - cur.Rank) < 1e-9 && cand.Score > cur.Score))
                {
                    target[idx] = cand;
                }
            }
            else
            {
                indexByMid[cand.SongMid] = target.Count;
                target.Add(cand);
            }
        }
    }

    private static async Task<List<QQCandidate>> SearchMusicUAsync(string query, string title, string author, int? targetDurationMs, CancellationToken ct)
    {
        var reqObj = new
        {
            comm = new { ct = 19, cv = 1859, uin = "0" },
            req = new
            {
                method = "DoSearchForQQMusicDesktop",
                module = "music.search.SearchCgiService",
                param = new
                {
                    grp = 1,
                    num_per_page = 8,
                    page_num = 1,
                    query,
                    search_type = 0
                }
            }
        };

        try
        {
            string bodyJson = JsonSerializer.Serialize(reqObj);
            using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync("https://u.y.qq.com/cgi-bin/musicu.fcg", content, ct);
            if (!resp.IsSuccessStatusCode) return new List<QQCandidate>();

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("code", out var rootCodeEl) &&
                rootCodeEl.TryGetInt32(out int rootCode) && rootCode != 0)
            {
                return new List<QQCandidate>();
            }
            if (TryNavigate(doc.RootElement, out var reqCodeEl, "req", "code") &&
                reqCodeEl.TryGetInt32(out int reqCode) && reqCode != 0)
            {
                return new List<QQCandidate>();
            }

            if (!TryNavigate(doc.RootElement, out var listEl, "req", "data", "body", "song", "list") ||
                listEl.ValueKind != JsonValueKind.Array)
            {
                return new List<QQCandidate>();
            }

            return ExtractCandidates(listEl, title, author, targetDurationMs);
        }
        catch
        {
            return new List<QQCandidate>();
        }
    }

    private static async Task<List<QQCandidate>> SearchLegacyCgiAsync(string query, string title, string author, int? targetDurationMs, CancellationToken ct)
    {
        try
        {
            string url = $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w={Uri.EscapeDataString(query)}&p=1&n=8&format=json&cr=1&new_json=1";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return new List<QQCandidate>();

            string json = (await resp.Content.ReadAsStringAsync(ct)).Trim();
            // Unwrap JSONP callback(...) if QQ returns wrapped output
            if (!json.StartsWith('{'))
            {
                int start = json.IndexOf('(');
                int end = json.LastIndexOf(')');
                if (start >= 0 && end > start)
                {
                    json = json[(start + 1)..end];
                }
            }

            using var doc = JsonDocument.Parse(json);
            if (!TryNavigate(doc.RootElement, out var listEl, "data", "song", "list") ||
                listEl.ValueKind != JsonValueKind.Array)
            {
                return new List<QQCandidate>();
            }

            return ExtractCandidates(listEl, title, author, targetDurationMs);
        }
        catch
        {
            return new List<QQCandidate>();
        }
    }

    private static List<QQCandidate> ExtractCandidates(JsonElement listEl, string title, string author, int? targetDurationMs)
    {
        var candidates = new List<QQCandidate>();
        bool queryMentionsPiano =
            title.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
            author.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("钢琴", StringComparison.Ordinal) ||
            author.Contains("钢琴", StringComparison.Ordinal);

        int idx = 0;
        foreach (var song in listEl.EnumerateArray())
        {
            int curIdx = idx++;
            string mid = song.TryGetProperty("mid", out var midEl) ? (midEl.GetString() ?? "")
                : (song.TryGetProperty("songmid", out var smEl) ? (smEl.GetString() ?? "") : "");
            long id = song.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long iv) ? iv
                : (song.TryGetProperty("songid", out var sidEl) && sidEl.TryGetInt64(out long siv) ? siv : 0);
            if (string.IsNullOrWhiteSpace(mid)) continue;

            string sName = song.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "")
                : (song.TryGetProperty("songname", out var snEl) ? (snEl.GetString() ?? "") : "");
            string sArtist = ExtractSingers(song);
            double score = LyricParser.ScoreCandidate(title, author, sName, sArtist);
            int durMs = song.TryGetProperty("interval", out var ivEl) && ivEl.TryGetInt32(out int secs) ? secs * 1000 : 0;

            bool isUnrequestedPianoArtist = !queryMentionsPiano &&
                (sArtist.Contains("piano", StringComparison.OrdinalIgnoreCase) ||
                 sArtist.Contains("钢琴", StringComparison.Ordinal));
            if (isUnrequestedPianoArtist)
            {
                score = Math.Max(0.0, score - 0.12);
            }

            bool highArtistMatch = !string.IsNullOrWhiteSpace(author) &&
                                   LyricParser.ComputeTextSimilarity(author, sArtist) >= 0.80;
            int maxCrossScriptIdx = highArtistMatch ? 8 : 5;
            if (score < 0.42 &&
                !isUnrequestedPianoArtist &&
                curIdx < maxCrossScriptIdx &&
                LyricParser.IsCrossScriptArtist(title, sName) &&
                !LyricParser.HasUnrequestedVersionTag(title, sName) &&
                targetDurationMs is > 30_000 &&
                durMs > 0 &&
                Math.Abs(durMs - targetDurationMs.Value) <= 5_000)
            {
                score = 0.55;
            }
            if (score < 0.42) continue;

            double rank = score + LyricParser.ComputeDurationAdjustment(durMs, targetDurationMs);
            if (LyricParser.HasUnrequestedVersionTag(title, sName))
            {
                rank -= 0.15;
            }

            string albumName = "";
            string albumMid = "";
            if (song.TryGetProperty("album", out var albEl) && albEl.ValueKind == JsonValueKind.Object)
            {
                albumName = albEl.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                albumMid = albEl.TryGetProperty("mid", out var am) ? (am.GetString() ?? "") : "";
            }
            else
            {
                albumName = song.TryGetProperty("albumname", out var an) ? (an.GetString() ?? "") : "";
                albumMid = song.TryGetProperty("albummid", out var am) ? (am.GetString() ?? "") : "";
            }
            candidates.Add(new QQCandidate(id, mid, sName, sArtist, albumName, albumMid, durMs, score, rank));
        }

        return candidates;
    }

    private static async Task<(string? Qrc, string? Lrc, string? Trans, string? Roma)> FetchPlayLyricInfoAsync(long songId, string songMid, CancellationToken ct)
    {
        try
        {
            var reqObj = new
            {
                comm = new { ct = 19, cv = 2111, uin = "0" },
                req = new
                {
                    module = "music.musichallSong.PlayLyricInfo",
                    method = "GetPlayLyricInfo",
                    param = new
                    {
                        songID = songId,
                        songMID = songMid,
                        qrc = 1,
                        trans = 1,
                        roma = 1,
                        crypt = 0,
                        lrc_t = 0,
                        qrc_t = 0,
                        trans_t = 0,
                        roma_t = 0,
                        cv = 2111,
                        ct = 19
                    }
                }
            };

            string bodyJson = JsonSerializer.Serialize(reqObj);
            using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync("https://u.y.qq.com/cgi-bin/musicu.fcg", content, ct);
            if (!resp.IsSuccessStatusCode) return (null, null, null, null);

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!TryNavigate(doc.RootElement, out var dataEl, "req", "data"))
                return (null, null, null, null);

            string? qrc = DecodeMaybeBase64(dataEl.TryGetProperty("qrc", out var qEl) ? qEl.GetString() : null);
            string? lrc = DecodeMaybeBase64(dataEl.TryGetProperty("lyric", out var lEl) ? lEl.GetString() : null);
            string? trans = DecodeMaybeBase64(dataEl.TryGetProperty("trans", out var tEl) ? tEl.GetString() : null);
            string? roma = DecodeMaybeBase64(dataEl.TryGetProperty("roma", out var rEl) ? rEl.GetString() : null);

            // Ignore encrypted hex QRC/roma payloads (if QQ returns crypt hex instead of plaintext XML/QRC)
            if (!string.IsNullOrWhiteSpace(qrc) && !qrc.Contains('[') && !qrc.Contains("LyricContent", StringComparison.OrdinalIgnoreCase))
            {
                qrc = null;
            }
            if (!string.IsNullOrWhiteSpace(roma) && !roma.Contains('[') && !roma.Contains("LyricContent", StringComparison.OrdinalIgnoreCase))
            {
                roma = null;
            }

            return (qrc, lrc, trans, roma);
        }
        catch
        {
            return (null, null, null, null);
        }
    }

    private static async Task<(string? Lrc, string? Trans)> FetchLegacyLyricAsync(string songMid, CancellationToken ct)
    {
        try
        {
            string url = $"https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid={Uri.EscapeDataString(songMid)}&g_tk=5381&format=json&nobase64=1";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return (null, null);

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? lrc = DecodeMaybeBase64(root.TryGetProperty("lyric", out var lEl) ? lEl.GetString() : null);
            string? trans = DecodeMaybeBase64(root.TryGetProperty("trans", out var tEl) ? tEl.GetString() : null);
            return (lrc, trans);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? DecodeMaybeBase64(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (input.Contains('[') || input.Contains('\n')) return input;

        try
        {
            byte[] bytes = Convert.FromBase64String(input);
            string decoded = Encoding.UTF8.GetString(bytes);
            if (decoded.Contains('[')) return decoded;
        }
        catch { }

        return input;
    }

    private static string ExtractSingers(JsonElement song)
    {
        if (!song.TryGetProperty("singer", out var sEl) || sEl.ValueKind != JsonValueKind.Array)
            return "";

        var names = new List<string>();
        foreach (var s in sEl.EnumerateArray())
        {
            if (s.TryGetProperty("name", out var nEl))
            {
                string? name = nEl.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
            }
        }
        return string.Join("/", names);
    }

    private static bool TryNavigate(JsonElement root, out JsonElement target, params string[] path)
    {
        target = root;
        foreach (string seg in path)
        {
            if (target.ValueKind != JsonValueKind.Object || !target.TryGetProperty(seg, out target))
                return false;
        }
        return true;
    }
}
