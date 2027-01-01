using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

public sealed record KuwoTrackMeta(
    string MusicId,
    string Title,
    string Artist,
    string Album,
    int DurationMs,
    string CoverUrl,
    double Score);

/// <summary>
/// Lightweight Kuwo public catalog lookup executed before multi-source lyric matching.
/// Provides the exact track duration ruler (targetDurationMs), album name, HD cover URL,
/// and Kuwo musicId (for optional official LRC fallback) in ~150-250ms, degrading silently on timeout.
/// </summary>
public sealed class KuwoTrackMetaService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly Regex KuwoFieldRegex = new(
        @"['""](NAME|ARTIST|ALBUM|DURATION|DC_TARGETID|MUSICRID|hts_MVPIC|web_albumpic_short|PICPATH)['""]\s*:\s*(?:'([^']*)'|""([^""]*)"")",
        RegexOptions.Compiled);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public async Task<KuwoTrackMeta?> FetchTrackMetaAsync(string title, string author, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        try
        {
            string query = string.IsNullOrWhiteSpace(author) ? title : $"{title} {author}";
            string url = $"http://search.kuwo.cn/r.s?all={Uri.EscapeDataString(query)}&ft=music&rformat=json&encoding=utf8&rn=5&pn=0&vipver=1&client=kt";

            using var resp = await Http.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            if (string.IsNullOrWhiteSpace(body)) return null;

            var parsed = new List<(KuwoTrackMeta Meta, int Index)>();
            int index = 0;

            foreach (var raw in ParseAbsListEntries(body))
            {
                index++;
                string candName = raw.Name;
                string candArtist = raw.Artist;
                string candAlbum = raw.Album;
                string musicId = raw.MusicId;
                string htsMvPic = raw.HtsMvPic;
                string webAlbumPic = raw.WebAlbumPic;
                int durSec = raw.DurationSec;

                if (string.IsNullOrWhiteSpace(candName) || durSec <= 20) continue;

                // Kuwo's official #1 catalog tracks frequently append "-电视剧《...》..." / "-原曲：..." / "-《...》主题曲".
                // When the full title has NO unrequested version tag (Live/DJ/Remix/伴奏/翻唱), also score the
                // base song name before '-' so the official #1 studio master doesn't lose to lower-ranked duplicates.
                double baseScore = LyricParser.ScoreCandidate(title, author, candName, candArtist);
                if (!LyricParser.HasUnrequestedVersionTag(title, candName))
                {
                    int dashIdx = candName.IndexOfAny(new[] { '-', '—' });
                    if (dashIdx > 0)
                    {
                        string strippedName = candName[..dashIdx].Trim();
                        if (strippedName.Length > 0)
                        {
                            baseScore = Math.Max(baseScore, LyricParser.ScoreCandidate(title, author, strippedName, candArtist));
                        }
                    }
                }
                if (baseScore < 0.52) continue;

                string cover = "";
                if (!string.IsNullOrWhiteSpace(webAlbumPic))
                {
                    cover = webAlbumPic.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? webAlbumPic
                        : $"https://img1.kuwo.cn/star/albumcover/{webAlbumPic.TrimStart('/')}";
                }
                else if (!string.IsNullOrWhiteSpace(htsMvPic))
                {
                    cover = htsMvPic;
                }

                parsed.Add((new KuwoTrackMeta(
                    MusicId: musicId,
                    Title: candName,
                    Artist: candArtist,
                    Album: candAlbum,
                    DurationMs: durSec * 1000,
                    CoverUrl: cover,
                    Score: baseScore), index));
            }

            if (parsed.Count == 0) return null;

            // Detect whether a genuine full-length non-variant track (>= 180s) exists so short ringtone/cut clips (< 150s) are penalized.
            // Never use max duration across Remix/Club variants, otherwise a 6-minute Remix would falsely penalize a 3m47s studio track.
            bool hasFullNonVariant = false;
            foreach (var p in parsed)
            {
                if (p.Meta.Score >= 0.65 &&
                    p.Meta.DurationMs >= 180_000 &&
                    !LyricParser.HasUnrequestedVersionTag(title, p.Meta.Title))
                {
                    hasFullNonVariant = true;
                    break;
                }
            }

            KuwoTrackMeta? best = null;
            double bestRank = double.NegativeInfinity;
            foreach (var (meta, idx) in parsed)
            {
                // Favor Kuwo's higher catalog rank (official version is typically #1)
                double rank = meta.Score + Math.Max(0, 6 - idx) * 0.015;
                if (hasFullNonVariant && meta.DurationMs < 150_000)
                {
                    rank -= 0.35;
                }
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = meta;
                }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> FetchHdCoverUrlAsync(string musicId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(musicId)) return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        try
        {
            string url = $"http://artistpicserver.kuwo.cn/pic.web?corp=kuwo&type=rid_pic&pictype=500&size=500&rid={Uri.EscapeDataString(musicId)}";
            using var resp = await Http.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            string picUrl = (await resp.Content.ReadAsStringAsync(timeoutCts.Token)).Trim();
            if (picUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                picUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return picUrl;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<LyricLine>> FetchFallbackLrcAsync(string musicId, CancellationToken ct)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(musicId)) return lines;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            string url = $"http://m.kuwo.cn/newh5/singles/songinfoandlrc?musicId={Uri.EscapeDataString(musicId)}";
            using var resp = await Http.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return lines;

            string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                dataEl.ValueKind != JsonValueKind.Object ||
                !dataEl.TryGetProperty("lrclist", out var listEl) ||
                listEl.ValueKind != JsonValueKind.Array)
            {
                return lines;
            }

            var rawEntries = new List<(int StartMs, string Text)>();
            foreach (var item in listEl.EnumerateArray())
            {
                string timeStr = item.TryGetProperty("time", out var tEl) ? (tEl.GetString() ?? "") : "";
                string text = item.TryGetProperty("lineLyric", out var lEl) ? CleanText(lEl.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (double.TryParse(timeStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0)
                {
                    rawEntries.Add(((int)Math.Round(sec * 1000), text));
                }
            }

            rawEntries.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
            for (int i = 0; i < rawEntries.Count; i++)
            {
                int start = rawEntries[i].StartMs;
                int? nextStart = i + 1 < rawEntries.Count ? rawEntries[i + 1].StartMs : null;
                int end = LyricParser.EstimateLrcLineEndMs(start, nextStart, rawEntries[i].Text);
                lines.Add(new LyricLine(start, end, rawEntries[i].Text, null, null));
            }

            return LyricParser.FilterCreditLines(lines);
        }
        catch
        {
            return lines;
        }
    }

    private readonly record struct RawKuwoEntry(
        string Name,
        string Artist,
        string Album,
        string MusicId,
        string HtsMvPic,
        string WebAlbumPic,
        int DurationSec);

    private static List<RawKuwoEntry> ParseAbsListEntries(string body)
    {
        var entries = new List<RawKuwoEntry>();

        // 1. Primary path: standard double-quoted JSON returned by search.kuwo.cn/r.s?...&rformat=json
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("abslist", out var listEl) &&
                listEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in listEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    string name = CleanText(ReadJsonStr(item, "NAME"));
                    string artist = CleanText(ReadJsonStr(item, "ARTIST"));
                    string album = CleanText(ReadJsonStr(item, "ALBUM"));
                    int durSec = ReadJsonInt(item, "DURATION");

                    string musicId = ReadJsonStr(item, "DC_TARGETID").Trim();
                    if (string.IsNullOrWhiteSpace(musicId))
                    {
                        string mrid = ReadJsonStr(item, "MUSICRID").Trim();
                        musicId = mrid.StartsWith("MUSIC_", StringComparison.OrdinalIgnoreCase)
                            ? mrid["MUSIC_".Length..].Trim()
                            : mrid;
                    }

                    string htsMvPic = ReadJsonStr(item, "hts_MVPIC").Trim();
                    string webAlbumPic = ReadJsonStr(item, "web_albumpic_short").Trim();

                    entries.Add(new RawKuwoEntry(name, artist, album, musicId, htsMvPic, webAlbumPic, durSec));
                }
                return entries;
            }
        }
        catch
        {
            // Fall through to single/double-quote regex fallback when Kuwo returns JS-style single-quoted object
        }

        // 2. Fallback path: JS-style single-quoted or mixed-quote response
        foreach (string itemObj in ExtractAbsListObjects(body))
        {
            string candName = "";
            string candArtist = "";
            string candAlbum = "";
            string musicId = "";
            string htsMvPic = "";
            string webAlbumPic = "";
            int durSec = 0;

            foreach (Match fm in KuwoFieldRegex.Matches(itemObj))
            {
                string key = fm.Groups[1].Value;
                string val = fm.Groups[2].Success ? fm.Groups[2].Value : fm.Groups[3].Value;
                switch (key)
                {
                    case "NAME" when candName.Length == 0:
                        candName = CleanText(val);
                        break;
                    case "ARTIST" when candArtist.Length == 0:
                        candArtist = CleanText(val);
                        break;
                    case "ALBUM" when candAlbum.Length == 0:
                        candAlbum = CleanText(val);
                        break;
                    case "DURATION" when durSec == 0:
                        int.TryParse(val, out durSec);
                        break;
                    case "DC_TARGETID" when musicId.Length == 0:
                        musicId = val.Trim();
                        break;
                    case "MUSICRID" when musicId.Length == 0:
                        musicId = val.StartsWith("MUSIC_", StringComparison.OrdinalIgnoreCase)
                            ? val["MUSIC_".Length..].Trim()
                            : val.Trim();
                        break;
                    case "hts_MVPIC" when htsMvPic.Length == 0:
                        htsMvPic = val.Trim();
                        break;
                    case "web_albumpic_short" when webAlbumPic.Length == 0:
                        webAlbumPic = val.Trim();
                        break;
                }
            }

            entries.Add(new RawKuwoEntry(candName, candArtist, candAlbum, musicId, htsMvPic, webAlbumPic, durSec));
        }

        return entries;
    }

    private static string ReadJsonStr(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop)) return "";
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? "",
            JsonValueKind.Number => prop.GetRawText(),
            _ => ""
        };
    }

    private static int ReadJsonInt(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop)) return 0;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int n)) return n;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int sn)) return sn;
        return 0;
    }

    private static string CleanText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string unescaped = raw
            .Replace("\\\\u0026", "&", StringComparison.OrdinalIgnoreCase)
            .Replace("\\u0026", "&", StringComparison.OrdinalIgnoreCase);
        return WebUtility.HtmlDecode(unescaped).Replace('\u00A0', ' ').Trim();
    }

    private static IEnumerable<string> ExtractAbsListObjects(string body)
    {
        int listIdx = body.IndexOf("'abslist'", StringComparison.OrdinalIgnoreCase);
        if (listIdx < 0)
            listIdx = body.IndexOf("\"abslist\"", StringComparison.OrdinalIgnoreCase);
        if (listIdx < 0) yield break;
        int arrStart = body.IndexOf('[', listIdx);
        if (arrStart < 0) yield break;

        int depth = 0;
        int objStart = -1;
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        for (int i = arrStart + 1; i < body.Length; i++)
        {
            char c = body[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (c == '\\' && (inSingle || inDouble))
            {
                escaped = true;
                continue;
            }
            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                continue;
            }
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                continue;
            }
            if (inSingle || inDouble) continue;

            if (c == '{')
            {
                if (depth == 0) objStart = i;
                depth++;
            }
            else if (c == '}')
            {
                if (depth > 0) depth--;
                if (depth == 0 && objStart >= 0)
                {
                    yield return body.Substring(objStart, i - objStart + 1);
                    objStart = -1;
                }
            }
            else if (c == ']' && depth == 0)
            {
                yield break;
            }
        }
    }
}
