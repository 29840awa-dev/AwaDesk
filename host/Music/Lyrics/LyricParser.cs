using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AwaDesk.Music.Lyrics;

public static partial class LyricParser
{
    // NetEase YRC line: [lineStart,lineDur](wordStart,wordDur,0)字...
    [GeneratedRegex(@"^\[(\d+),(\d+)\](.*)$")]
    private static partial Regex YrcLineRegex();

    [GeneratedRegex(@"\((\d+),(\d+),\d+\)([^(]*)")]
    private static partial Regex YrcWordRegex();

    // QQ QRC line: [lineStart,lineDur]字(wordStart,wordDur)...
    [GeneratedRegex(@"([^\(\r\n]+?)\((\d+),(\d+)\)")]
    private static partial Regex QrcWordRegex();

    // Kugou KRC word: <wordOffsetMs,wordDurMs,0>字
    [GeneratedRegex(@"<(\d+),(\d+),\d+>([^<]*)")]
    private static partial Regex KrcWordRegex();

    // Kugou KRC embedded language translation header: [language:base64]
    [GeneratedRegex(@"^\[language:([A-Za-z0-9+/=]+)\]$", RegexOptions.IgnoreCase)]
    private static partial Regex KrcLanguageTagRegex();

    // Standard LRC timestamp: [mm:ss.xx] or [mm:ss.xxx] or [mm:ss:xx]
    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]")]
    private static partial Regex LrcTimestampRegex();

    // Metadata / credit filter helpers
    [GeneratedRegex(@"^\[offset:\s*([+-]?\d+)\s*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetTagRegex();

    [GeneratedRegex(@"^\[(?:ti|ar|al|by|offset|re|ve|id|hash|sign|qq|total):.*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex LrcMetaTagRegex();

    [GeneratedRegex(
        @"^[\s\p{Ps}\p{Pi}【「『（\(\[·•\-—]*(" +
        @"作\s*词|填\s*词|词|作\s*曲|谱\s*曲|曲|编\s*曲|配\s*器|词\s*曲|原\s*曲|原\s*词|翻\s*译|译\s*词|" +
        @"联合制作人?|执行制作人?|配唱制作人?|制\s*作\s*人|制\s*作|执\s*行|总\s*监|" +
        @"演\s*唱|主\s*唱|原\s*唱|翻\s*唱|歌\s*手|人\s*声|乐\s*手|" +
        @"和\s*声\s*编\s*写?|和\s*声|和\s*音|伴\s*唱|" +
        @"木\s*吉\s*他|电\s*吉\s*他|吉\s*他|贝\s*斯|贝\s*司|架\s*子\s*鼓|大\s*鼓|鼓|打\s*击\s*乐|" +
        @"钢\s*琴|键\s*盘|合\s*成\s*器|手\s*风\s*琴|弦\s*乐\s*编\s*写?|弦\s*乐|小\s*提\s*琴|大\s*提\s*琴|提\s*琴|" +
        @"萨\s*克\s*斯|口\s*琴|小\s*号|长\s*笛|笛\s*子|古\s*筝|二\s*胡|琵\s*琶|唢\s*呐|管\s*弦\s*乐|乐\s*器|演\s*奏|指\s*挥|合\s*唱|" +
        @"编\s*程|缩\s*混|后\s*期|混\s*音\s*棚|混\s*音\s*师?|混\s*音\s*室?|混\s*音|母\s*带\s*处\s*理?|母\s*带\s*工\s*程\s*师?|母\s*带|" +
        @"人\s*声\s*录\s*音|人\s*声\s*编\s*辑|音\s*频\s*编\s*辑|修\s*音|工\s*程\s*师?|工\s*程|录\s*音\s*师?|录\s*音\s*棚|录\s*音\s*室|录\s*音|" +
        @"总\s*监\s*制|监\s*制|联\s*合\s*出\s*品|出\s*品\s*人?|出\s*品\s*方|出\s*品|工\s*作\s*室|唱\s*片|" +
        @"统\s*筹|策\s*划|企\s*划|发\s*行\s*方?|宣\s*发|宣\s*传|推\s*广|营\s*销|" +
        @"词\s*曲\s*版\s*权|录\s*音\s*版\s*权|版\s*权|特\s*别\s*鸣\s*谢|鸣\s*谢|特\s*别\s*感\s*谢|感\s*谢|封\s*面|视\s*觉|设\s*计|文\s*案|专\s*辑|歌\s*名|" +
        @"OP\s*/\s*SP|OP|SP|" +
        @"Lyrics?(?:\s+by)?|Words?(?:\s+by)?|Lyricist|Composed?(?:\s+by)?|Composer|Music(?:\s+by)?|" +
        @"Arranged?(?:\s+by)?|Arranger|Arrangement|Executive\s+Producer|Produced?(?:\s+by)?|Producer|" +
        @"Lead\s+Vocals?|Backing\s+Vocals?|Vocals?|Guitar|Bass|Drums?|Piano|Keyboards?|Strings?|Violin|Cello|" +
        @"Synthesizer|Programming|Mix(?:ed|ing)?(?:\s+by)?|Mix\s+Engineer|Master(?:ed|ing)?(?:\s+by)?|" +
        @"Record(?:ed|ing)?(?:\s+by)?|Studio|Engineer|Supervisor|Publisher|Copyright|Label|Written\s+by" +
        @")(?:\s*[/、&]\s*[^:：=\r\n]{1,16})*\s*(?:[:：=]|(?<=\sby)\s+\S)",
        RegexOptions.IgnoreCase)]
    private static partial Regex CreditPrefixRegex();

    [GeneratedRegex(
        @"^[\s\p{Ps}\p{Pi}【「『（\(\[·•\-—]*([^，。！？、,.\!\?\s:：]{1,10}(?:[\s/&、][^，。！？,.\!\?\s:：]{1,8}){0,2})\s*[:：]\s*\S+",
        RegexOptions.IgnoreCase)]
    private static partial Regex GenericCreditLineRegex();

    [GeneratedRegex(@"^[\s:：\-—_~～·•.,，。!?！？/\\|()（）\[\]【】]+$")]
    private static partial Regex PunctuationOnlyRegex();

    [GeneratedRegex(
        @"未经著作权人许可|未经授权|不得翻唱|不得翻录|不得使用|QQ音乐|网易云音乐|酷我音乐|酷狗音乐|腾讯音乐人|版权所有|All\s+Rights\s+Reserved|享有本翻译作品的著作权|本作品经过正版授权|此歌曲为没有填词的纯音乐|纯音乐[，,\s]*请您?欣赏|暂无歌词",
        RegexOptions.IgnoreCase)]
    private static partial Regex WatermarkRegex();

    public static List<LyricLine> ParseYrc(string yrcContent, string? translationLrc = null)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(yrcContent)) return lines;

        var rawLines = yrcContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        int offsetMs = ExtractOffsetMs(rawLines);
        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('{') || LrcMetaTagRegex().IsMatch(trimmed))
                continue; // Skip NetEase JSON metadata lines {"t":0,"c":[...]} and metadata tags

            var lineMatch = YrcLineRegex().Match(trimmed);
            if (!lineMatch.Success) continue;

            if (!int.TryParse(lineMatch.Groups[1].Value, out int lineStart) ||
                !int.TryParse(lineMatch.Groups[2].Value, out int lineDur))
                continue;

            string body = lineMatch.Groups[3].Value;
            var words = new List<LyricWord>();
            var textParts = new List<string>();

            foreach (Match wm in YrcWordRegex().Matches(body))
            {
                if (!int.TryParse(wm.Groups[1].Value, out int wStart) ||
                    !int.TryParse(wm.Groups[2].Value, out int wDur))
                    continue;

                string wText = wm.Groups[3].Value;
                if (wText.Length == 0) continue;

                words.Add(new LyricWord(wStart, Math.Max(1, wDur), wText));
                textParts.Add(wText);
            }

            string fullText = string.Concat(textParts).Trim();
            if (string.IsNullOrWhiteSpace(fullText)) continue;

            int lineEnd = lineStart + Math.Max(lineDur, 200);
            lines.Add(new LyricLine(lineStart, lineEnd, fullText, null, words));
        }

        ApplyOffset(lines, offsetMs);
        lines.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        AttachTranslations(lines, translationLrc);
        return FilterCreditLines(lines);
    }

    public static List<LyricLine> ParseQrc(string qrcContent, string? translationLrc = null)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(qrcContent)) return lines;

        string decoded = WebUtility.HtmlDecode(qrcContent);
        // Unwrap XML LyricContent="..." if present
        int attrIdx = decoded.IndexOf("LyricContent=\"", StringComparison.OrdinalIgnoreCase);
        if (attrIdx >= 0)
        {
            int start = attrIdx + "LyricContent=\"".Length;
            int end = decoded.LastIndexOf('"');
            if (end > start)
            {
                decoded = decoded[start..end];
            }
        }

        var rawLines = decoded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        int offsetMs = ExtractOffsetMs(rawLines);
        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || LrcMetaTagRegex().IsMatch(trimmed))
                continue;

            var lineMatch = YrcLineRegex().Match(trimmed);
            if (!lineMatch.Success) continue;

            if (!int.TryParse(lineMatch.Groups[1].Value, out int lineStart) ||
                !int.TryParse(lineMatch.Groups[2].Value, out int lineDur))
                continue;

            string body = lineMatch.Groups[3].Value;
            var words = new List<LyricWord>();
            var textParts = new List<string>();

            foreach (Match wm in QrcWordRegex().Matches(body))
            {
                string wText = wm.Groups[1].Value;
                if (!int.TryParse(wm.Groups[2].Value, out int wStart) ||
                    !int.TryParse(wm.Groups[3].Value, out int wDur))
                    continue;

                if (wText.Length == 0) continue;
                words.Add(new LyricWord(wStart, Math.Max(1, wDur), wText));
                textParts.Add(wText);
            }

            string fullText = string.Concat(textParts).Trim();
            if (string.IsNullOrWhiteSpace(fullText)) continue;

            int lineEnd = lineStart + Math.Max(lineDur, 200);
            lines.Add(new LyricLine(lineStart, lineEnd, fullText, null, words));
        }

        ApplyOffset(lines, offsetMs);
        lines.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        AttachTranslations(lines, translationLrc);
        return FilterCreditLines(lines);
    }

    public static List<LyricLine> ParseKrc(string krcContent)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(krcContent)) return lines;

        List<string>? krcTranslations = null;
        var rawLines = krcContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        int offsetMs = ExtractOffsetMs(rawLines);

        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            var langMatch = KrcLanguageTagRegex().Match(trimmed);
            if (langMatch.Success)
            {
                krcTranslations = TryParseKrcLanguageTranslations(langMatch.Groups[1].Value);
                continue;
            }

            if (LrcMetaTagRegex().IsMatch(trimmed)) continue;

            var lineMatch = YrcLineRegex().Match(trimmed);
            if (!lineMatch.Success) continue;

            if (!int.TryParse(lineMatch.Groups[1].Value, out int lineStart) ||
                !int.TryParse(lineMatch.Groups[2].Value, out int lineDur))
                continue;

            string body = lineMatch.Groups[3].Value;
            var words = new List<LyricWord>();
            var textParts = new List<string>();

            foreach (Match wm in KrcWordRegex().Matches(body))
            {
                if (!int.TryParse(wm.Groups[1].Value, out int wOffset) ||
                    !int.TryParse(wm.Groups[2].Value, out int wDur))
                    continue;

                string wText = wm.Groups[3].Value;
                if (wText.Length == 0) continue;

                int wStart = lineStart + Math.Max(0, wOffset);
                words.Add(new LyricWord(wStart, Math.Max(1, wDur), wText));
                textParts.Add(wText);
            }

            string fullText = string.Concat(textParts).Trim();
            if (string.IsNullOrWhiteSpace(fullText))
            {
                // Preserve raw slot alignment with KRC [language:] translation indices by skipping only after tracking?
                // Kugou's lyricContent array aligns 1-to-1 with timed lines; skip empty lines safely below.
                continue;
            }

            int lineEnd = lineStart + Math.Max(lineDur, 200);
            lines.Add(new LyricLine(lineStart, lineEnd, fullText, null, words.Count > 0 ? words : null));
        }

        // Attach KRC embedded bilingual translations BEFORE credit filtering so row indices stay aligned
        if (krcTranslations is not null && krcTranslations.Count > 0)
        {
            int count = Math.Min(lines.Count, krcTranslations.Count);
            for (int i = 0; i < count; i++)
            {
                string trans = krcTranslations[i].Trim();
                if (!string.IsNullOrWhiteSpace(trans) &&
                    !string.Equals(trans, lines[i].Text, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = lines[i] with { Translation = trans };
                }
            }
        }

        ApplyOffset(lines, offsetMs);
        lines.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return FilterCreditLines(lines);
    }

    private static int ExtractOffsetMs(string[] rawLines)
    {
        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed[0] != '[') continue;
            var m = OffsetTagRegex().Match(trimmed);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
            {
                if (Math.Abs(val) <= 15_000)
                {
                    return val;
                }
            }
        }
        return 0;
    }

    /// <summary>
    /// Applies standard LRC/KRC/YRC/QRC [offset:±ms] semantics:
    /// positive offset shifts lyrics earlier (timestamp - offset); negative offset delays lyrics (timestamp + |offset|).
    /// </summary>
    private static void ApplyOffset(List<LyricLine> lines, int offsetMs)
    {
        if (offsetMs == 0 || lines.Count == 0) return;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int newStart = Math.Max(0, line.StartMs - offsetMs);
            int newEnd = Math.Max(newStart + 200, line.EndMs - offsetMs);

            IReadOnlyList<LyricWord>? newWords = null;
            if (line.Words is not null)
            {
                var shiftedWords = new List<LyricWord>(line.Words.Count);
                foreach (var w in line.Words)
                {
                    shiftedWords.Add(new LyricWord(Math.Max(0, w.StartMs - offsetMs), w.DurationMs, w.Text));
                }
                newWords = shiftedWords;
            }

            lines[i] = line with { StartMs = newStart, EndMs = newEnd, Words = newWords };
        }
    }

    private static List<string>? TryParseKrcLanguageTranslations(string base64Json)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(base64Json);
            string json = Encoding.UTF8.GetString(bytes);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("content", out var contentArr) ||
                contentArr.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            // In KRC language JSON: type == 1 is line translation, type == 0 is romanization/pinyin
            foreach (var item in contentArr.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var typeEl) ||
                    !typeEl.TryGetInt32(out int langType) ||
                    langType != 1)
                {
                    continue;
                }

                if (!item.TryGetProperty("lyricContent", out var lcArr) ||
                    lcArr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var result = new List<string>();
                foreach (var row in lcArr.EnumerateArray())
                {
                    if (row.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var seg in row.EnumerateArray())
                        {
                            if (seg.ValueKind == JsonValueKind.String)
                            {
                                sb.Append(seg.GetString());
                            }
                        }
                        result.Add(sb.ToString());
                    }
                    else if (row.ValueKind == JsonValueKind.String)
                    {
                        result.Add(row.GetString() ?? "");
                    }
                    else
                    {
                        result.Add("");
                    }
                }
                return result;
            }
        }
        catch { }

        return null;
    }

    public static int EstimateLrcLineEndMs(int startMs, int? nextStartMs, string text)
    {
        if (nextStartMs is null)
            return startMs + 5000;

        int nextStart = nextStartMs.Value;
        if (nextStart - startMs > 9500)
        {
            int charCount = string.IsNullOrWhiteSpace(text) ? 0 : text.Trim().Length;
            int estimatedDur = Math.Clamp(charCount * 350 + 1800, 3500, 7500);
            return Math.Max(startMs + 200, Math.Min(nextStart - 200, startMs + estimatedDur));
        }

        return Math.Max(startMs + 200, nextStart);
    }

    public static List<LyricLine> ParseLrc(string lrcContent, string? translationLrc = null)
    {
        var rawEntries = ParseLrcRawEntries(lrcContent);
        if (rawEntries.Count == 0) return new List<LyricLine>();

        var lines = new List<LyricLine>(rawEntries.Count);
        for (int i = 0; i < rawEntries.Count; i++)
        {
            int start = rawEntries[i].StartMs;
            int? nextStart = (i + 1 < rawEntries.Count) ? rawEntries[i + 1].StartMs : null;
            int end = EstimateLrcLineEndMs(start, nextStart, rawEntries[i].Text);

            lines.Add(new LyricLine(start, end, rawEntries[i].Text, null, null));
        }

        AttachTranslations(lines, translationLrc);
        return FilterCreditLines(lines);
    }

    /// <summary>
    /// Removes non-lyric credit/metadata/watermark lines (e.g. 作词/作曲/编曲/制作人/版权/0s title line)
    /// from the leading intro section (&lt;30s) and trailing outro credits while guaranteeing real lyrics stay intact.
    /// </summary>
    public static List<LyricLine> FilterCreditLines(List<LyricLine> lines)
    {
        if (lines.Count == 0) return lines;

        // If the entire lyric file is only 1-2 instrumental/placeholder notice lines, treat as no lyrics
        if (lines.Count <= 2 && lines.All(l => WatermarkRegex().IsMatch(l.Text)))
        {
            return new List<LyricLine>();
        }

        if (lines.Count <= 1) return lines;

        var remove = new bool[lines.Count];

        // 1. Contiguous leading metadata block (including 0s "Song - Artist" title line and generic "Tag: Name" credits)
        int i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (IsCreditOrWatermark(line.Text) ||
                IsGenericCreditLine(line.Text) ||
                IsPunctuationOnly(line.Text) ||
                (i <= 1 && IsOpeningTitleLine(line)))
            {
                remove[i] = true;
                i++;
            }
            else
            {
                break;
            }
        }

        // 2. Explicit or generic "Tag : Name" / watermark / punctuation-only lines within the first 45s intro window
        for (int j = i; j < lines.Count; j++)
        {
            if (lines[j].StartMs >= 45_000) break;
            if (IsCreditOrWatermark(lines[j].Text) ||
                IsGenericCreditLine(lines[j].Text) ||
                IsPunctuationOnly(lines[j].Text))
            {
                remove[j] = true;
            }
        }

        // 3. Contiguous trailing credits / copyright / mixing / thanks block (up to last 12 lines)
        int tailLimit = Math.Max(0, lines.Count - 12);
        for (int k = lines.Count - 1; k >= tailLimit; k--)
        {
            if (IsCreditOrWatermark(lines[k].Text) ||
                IsGenericCreditLine(lines[k].Text) ||
                IsPunctuationOnly(lines[k].Text))
            {
                remove[k] = true;
            }
            else
            {
                break;
            }
        }

        // Also strip stray pure-punctuation / lone-colon lines anywhere in the song
        for (int m = 0; m < lines.Count; m++)
        {
            if (!remove[m] && IsPunctuationOnly(lines[m].Text))
            {
                remove[m] = true;
            }
        }

        var filtered = new List<LyricLine>(lines.Count);
        for (int idx = 0; idx < lines.Count; idx++)
        {
            if (!remove[idx])
            {
                filtered.Add(lines[idx]);
            }
        }

        // Safety guard: never wipe out the entire song
        return filtered.Count > 0 ? filtered : lines;
    }

    private static bool IsCreditOrWatermark(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        string trimmed = text.Trim();
        return CreditPrefixRegex().IsMatch(trimmed) || WatermarkRegex().IsMatch(trimmed);
    }

    private static bool IsPunctuationOnly(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        return PunctuationOnlyRegex().IsMatch(text.Trim());
    }

    private static bool IsGenericCreditLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        // Exclude real lyric sentences containing sentence-ending punctuation
        if (trimmed.IndexOfAny(new[] { '。', '！', '？', '!', '?' }) >= 0) return false;

        var m = GenericCreditLineRegex().Match(trimmed);
        if (!m.Success) return false;

        string label = m.Groups[1].Value.Trim();
        if (label.Length == 0) return false;

        // Exclude obvious spoken-dialogue subjects in lyrics (e.g. "我说：", "你说：", "她说：", "他说：", "有人说：")
        if (label.EndsWith("说", StringComparison.Ordinal) ||
            label.EndsWith("问", StringComparison.Ordinal) ||
            label.EndsWith("答", StringComparison.Ordinal) ||
            label.EndsWith("唱", StringComparison.Ordinal) ||
            label.EndsWith("喊", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static bool IsOpeningTitleLine(LyricLine line)
    {
        if (line.StartMs > 2500) return false;
        string t = line.Text.Trim();
        if (t.Length == 0 || t.Length > 60) return false;
        // Allow commas (e.g. "张杰 - 这，就是爱"), only reject sentence-ending punctuation
        if (t.IndexOfAny(new[] { '。', '！', '？', '!', '?' }) >= 0) return false;
        return t.Contains(" - ", StringComparison.Ordinal) ||
               (t.IndexOf('-') is > 0 and var idx && idx < t.Length - 1);
    }

    private static List<(int StartMs, string Text)> ParseLrcRawEntries(string? content)
    {
        var entries = new List<(int StartMs, string Text)>();
        if (string.IsNullOrWhiteSpace(content)) return entries;

        string decoded = WebUtility.HtmlDecode(content);
        var rawLines = decoded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        int offsetMs = ExtractOffsetMs(rawLines);
        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('{') || LrcMetaTagRegex().IsMatch(trimmed))
                continue;

            var matches = LrcTimestampRegex().Matches(trimmed);
            if (matches.Count == 0) continue;

            string text = LrcTimestampRegex().Replace(trimmed, "").Trim();
            if (string.IsNullOrWhiteSpace(text) || text == "//")
                continue;

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, out int min) ||
                    !int.TryParse(m.Groups[2].Value, out int sec))
                    continue;

                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value;
                    if (frac.Length == 1) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 100;
                    else if (frac.Length == 2) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 10;
                    else ms = int.Parse(frac[..3], CultureInfo.InvariantCulture);
                }

                int totalMs = Math.Max(0, min * 60_000 + sec * 1000 + ms - offsetMs);
                entries.Add((totalMs, text));
            }
        }

        entries.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return entries;
    }

    private static void AttachTranslations(List<LyricLine> lines, string? translationLrc)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(translationLrc)) return;

        var transEntries = ParseLrcRawEntries(translationLrc);
        if (transEntries.Count == 0) return;

        for (int i = 0; i < lines.Count; i++)
        {
            int targetMs = lines[i].StartMs;
            int bestDiff = int.MaxValue;
            string? bestTrans = null;

            foreach (var t in transEntries)
            {
                int diff = Math.Abs(t.StartMs - targetMs);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestTrans = t.Text;
                }
                else if (t.StartMs > targetMs + 400)
                {
                    break;
                }
            }

            if (bestTrans is not null && bestDiff <= 400 &&
                !string.Equals(bestTrans, lines[i].Text, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = lines[i] with { Translation = bestTrans };
            }
        }
    }

    public static double ScoreCandidate(string queryTitle, string queryArtist, string candTitle, string candArtist)
    {
        string qt = Normalize(queryTitle);
        string ct = Normalize(candTitle);
        double titleScore = Similarity(qt, ct);

        if (string.IsNullOrWhiteSpace(queryArtist))
            return titleScore;

        string qa = Normalize(queryArtist);
        string ca = Normalize(candArtist);
        double artistScore = Similarity(qa, ca);

        // If artist matches via token containment (e.g. "林俊杰" in "林俊杰/蔡卓妍")
        if (artistScore < 0.85 && !string.IsNullOrEmpty(qa) && !string.IsNullOrEmpty(ca) &&
            (ca.Contains(qa, StringComparison.Ordinal) || qa.Contains(ca, StringComparison.Ordinal)))
        {
            artistScore = Math.Max(artistScore, 0.90);
        }

        // Penalize mismatching versions (Live / 现场 / DJ / 加速 / Remix / 伴奏 / 翻唱) when query doesn't ask for them
        double penalty = HasUnrequestedVersionTag(queryTitle, candTitle) ? 0.18 : 0.0;

        return Math.Clamp(titleScore * 0.68 + artistScore * 0.32 - penalty, 0.0, 1.0);
    }

    [GeneratedRegex(
        @"(?:\b(?:live|dj|remix|cover|instrumental|acoustic|unplugged|demo|sped\s*up|slowed|(?:0\.[5-9]|1\.[1-5])x|russian\s*ver(?:sion)?|japanese\s*ver(?:sion)?|korean\s*ver(?:sion)?|chinese\s*ver(?:sion)?|piano\s*ver(?:sion)?|duet\s*ver(?:sion)?|orchestral)\b|伴奏|现场|演唱会|dj版|加速版?|慢速版?|翻唱|消音|纯音乐版|俄语版|日语版|韩语版|钢琴版|纯钢琴|翻弹)",
        RegexOptions.IgnoreCase)]
    private static partial Regex VersionVariantRegex();

    private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);

    public static string ToSimplifiedChinese(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";

        bool hasCjk = false;
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] >= '\u2E80')
            {
                hasCjk = true;
                break;
            }
        }
        if (!hasCjk) return input;

        try
        {
            int srcLen = input.Length;
            int destLen = LCMapStringEx(
                "zh-CN",
                LCMAP_SIMPLIFIED_CHINESE,
                input,
                srcLen,
                null,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);
            if (destLen <= 0) return input;

            char[] buf = new char[destLen];
            int written = LCMapStringEx(
                "zh-CN",
                LCMAP_SIMPLIFIED_CHINESE,
                input,
                srcLen,
                buf,
                destLen,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);
            return written > 0 ? new string(buf, 0, written) : input;
        }
        catch
        {
            return input;
        }
    }

    public static bool ContainsJapaneseKana(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is >= '\u3040' and <= '\u30FF')
                return true;
        }
        return false;
    }

    public static bool HasUnrequestedVersionTag(string queryTitle, string candTitle)
    {
        if (string.IsNullOrWhiteSpace(candTitle)) return false;
        string simpCand = ToSimplifiedChinese(candTitle);
        var candMatches = VersionVariantRegex().Matches(simpCand);
        if (candMatches.Count == 0) return false;

        string qLower = ToSimplifiedChinese(queryTitle ?? "").ToLowerInvariant();
        foreach (Match m in candMatches)
        {
            string tag = m.Value.Trim().ToLowerInvariant();
            if (tag.Length > 0 && !qLower.Contains(tag, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Computes version-alignment score adjustment against the Kuwo reference track duration.
    /// Rewards exact master-version duration matches (&lt;= 2.5s / &lt;= 5s) and heavily penalizes
    /// studio-vs-Live / DJ / sped-up mismatches (&gt; 8s / &gt; 15s).
    /// </summary>
    public static double ComputeDurationAdjustment(int candidateDurationMs, int? targetDurationMs)
    {
        if (targetDurationMs is null or <= 0 || candidateDurationMs <= 0)
            return 0.0;

        int diff = Math.Abs(candidateDurationMs - targetDurationMs.Value);
        if (diff <= 2_500) return 0.18;
        if (diff <= 5_000) return 0.08;
        if (diff > 15_000) return -0.40;
        if (diff > 8_000) return -0.22;
        return 0.0;
    }

    private static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        // Convert Traditional Chinese to Simplified before stripping brackets / punctuation
        string s = ToSimplifiedChinese(input);
        // Strip bracketed suffixes like (Live), （正式版）, [伴奏]
        s = Regex.Replace(s, @"[\(\[\（【].*?[\)\]）】]", " ");
        s = s.ToLowerInvariant();
        var chars = new List<char>(s.Length);
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars.Add(c);
            }
        }
        return new string(chars.ToArray());
    }

    private static double Similarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b)) return 1.0;
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
        if (a == b) return 1.0;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
        {
            double ratio = (double)Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length);
            return 0.78 + 0.22 * ratio;
        }

        int dist = Levenshtein(a, b);
        int maxLen = Math.Max(a.Length, b.Length);
        return Math.Max(0.0, 1.0 - (double)dist / maxLen);
    }

    private static int Levenshtein(string a, string b)
    {
        int n = a.Length;
        int m = b.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }
}
