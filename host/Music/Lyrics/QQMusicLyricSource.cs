using System;
using System.Collections.Generic;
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
            var candidate = await SearchMusicUAsync(query, title, author, targetDurationMs, cancellationToken)
                            ?? await SearchLegacyCgiAsync(query, title, author, targetDurationMs, cancellationToken);
            if (candidate is null) return null;

            // Try QQ PlayLyricInfo first (supports QRC verbatim + LRC + translation + romanization)
            var (qrcText, lrcText, transText, romaText) = await FetchPlayLyricInfoAsync(candidate.Value.SongId, candidate.Value.SongMid, cancellationToken);

            if (string.IsNullOrWhiteSpace(qrcText) && string.IsNullOrWhiteSpace(lrcText))
            {
                (lrcText, transText) = await FetchLegacyLyricAsync(candidate.Value.SongMid, cancellationToken);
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

            string coverUrl = string.IsNullOrWhiteSpace(candidate.Value.AlbumMid)
                ? ""
                : $"https://y.gtimg.cn/music/photo_new/T002R500x500M000{candidate.Value.AlbumMid}.jpg";

            return new LyricSearchResult(
                Source: Name,
                MatchedTitle: candidate.Value.Title,
                MatchedArtist: candidate.Value.Artist,
                Album: candidate.Value.Album,
                CoverUrl: coverUrl,
                DurationMs: candidate.Value.DurationMs,
                IsVerbatim: isVerbatim,
                Score: candidate.Value.Score,
                Lines: lines);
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
        double Score);

    private static async Task<QQCandidate?> SearchMusicUAsync(string query, string title, string author, int? targetDurationMs, CancellationToken ct)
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
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("code", out var rootCodeEl) &&
                rootCodeEl.TryGetInt32(out int rootCode) && rootCode != 0)
            {
                return null;
            }
            if (TryNavigate(doc.RootElement, out var reqCodeEl, "req", "code") &&
                reqCodeEl.TryGetInt32(out int reqCode) && reqCode != 0)
            {
                return null;
            }

            if (!TryNavigate(doc.RootElement, out var listEl, "req", "data", "body", "song", "list") ||
                listEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return PickBestCandidate(listEl, title, author, targetDurationMs);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<QQCandidate?> SearchLegacyCgiAsync(string query, string title, string author, int? targetDurationMs, CancellationToken ct)
    {
        try
        {
            string url = $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w={Uri.EscapeDataString(query)}&p=1&n=8&format=json&cr=1&new_json=1";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;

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
                return null;
            }

            return PickBestCandidate(listEl, title, author, targetDurationMs);
        }
        catch
        {
            return null;
        }
    }

    private static QQCandidate? PickBestCandidate(JsonElement listEl, string title, string author, int? targetDurationMs)
    {
        QQCandidate? best = null;
        double bestRank = double.NegativeInfinity;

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

            if (score < 0.42 &&
                curIdx < 3 &&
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

            if (best is null || rank > bestRank)
            {
                bestRank = rank;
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
                best = new QQCandidate(id, mid, sName, sArtist, albumName, albumMid, durMs, score);
            }
        }

        return best;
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
