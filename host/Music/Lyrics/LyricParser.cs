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
        @"作\s*词|填\s*词|词|作\s*曲|谱\s*曲|曲|编\s*曲|配\s*器|词\s*曲|原\s*曲|原\s*词|翻\s*译|译\s*词|译\s*者|" +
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

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();

    public static List<LyricLine> ParseYrc(string yrcContent, string? translationLrc = null, string? romanizationContent = null)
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
        AttachRomanizations(lines, romanizationContent);
        return FilterCreditLines(lines);
    }

    public static List<LyricLine> ParseQrc(string qrcContent, string? translationLrc = null, string? romanizationContent = null)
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
        AttachRomanizations(lines, romanizationContent);
        return FilterCreditLines(lines);
    }

    public static List<LyricLine> ParseKrc(string krcContent)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(krcContent)) return lines;

        List<string>? krcTranslations = null;
        List<string>? krcRomanizations = null;
        var rawLines = krcContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        int offsetMs = ExtractOffsetMs(rawLines);

        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            var langMatch = KrcLanguageTagRegex().Match(trimmed);
            if (langMatch.Success)
            {
                (krcTranslations, krcRomanizations) = TryParseKrcLanguageTracks(langMatch.Groups[1].Value);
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

        // Attach KRC embedded bilingual translations & romanizations BEFORE credit filtering so row indices stay aligned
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

        if (krcRomanizations is not null && krcRomanizations.Count > 0)
        {
            int count = Math.Min(lines.Count, krcRomanizations.Count);
            for (int i = 0; i < count; i++)
            {
                string roma = NormalizeInlineSpaces(krcRomanizations[i]);
                if (!string.IsNullOrWhiteSpace(roma) &&
                    !string.Equals(roma, lines[i].Text, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = lines[i] with { Romanization = roma };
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

    private static (List<string>? Translations, List<string>? Romanizations) TryParseKrcLanguageTracks(string base64Json)
    {
        List<string>? translations = null;
        List<string>? romanizations = null;

        try
        {
            byte[] bytes = Convert.FromBase64String(base64Json);
            string json = Encoding.UTF8.GetString(bytes);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("content", out var contentArr) ||
                contentArr.ValueKind != JsonValueKind.Array)
            {
                return (null, null);
            }

            // In KRC language JSON: type == 1 is line translation, type == 0 is romanization/pinyin
            foreach (var item in contentArr.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var typeEl) ||
                    !typeEl.TryGetInt32(out int langType) ||
                    (langType != 1 && langType != 0))
                {
                    continue;
                }

                if (!item.TryGetProperty("lyricContent", out var lcArr) ||
                    lcArr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                if (langType == 1 && translations is null)
                {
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
                    translations = result;
                }
                else if (langType == 0 && romanizations is null)
                {
                    var result = new List<string>();
                    foreach (var row in lcArr.EnumerateArray())
                    {
                        if (row.ValueKind == JsonValueKind.Array)
                        {
                            var parts = new List<string>();
                            foreach (var seg in row.EnumerateArray())
                            {
                                if (seg.ValueKind == JsonValueKind.String)
                                {
                                    string? s = seg.GetString();
                                    if (!string.IsNullOrWhiteSpace(s))
                                    {
                                        parts.Add(s.Trim());
                                    }
                                }
                            }
                            result.Add(NormalizeInlineSpaces(string.Join(" ", parts)));
                        }
                        else if (row.ValueKind == JsonValueKind.String)
                        {
                            result.Add(NormalizeInlineSpaces(row.GetString() ?? ""));
                        }
                        else
                        {
                            result.Add("");
                        }
                    }
                    romanizations = result;
                }
            }
        }
        catch { }

        return (translations, romanizations);
    }

    private static string NormalizeInlineSpaces(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        return MultiWhitespaceRegex().Replace(input.Trim(), " ");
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

    public static List<LyricLine> ParseLrc(string lrcContent, string? translationLrc = null, string? romanizationContent = null)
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
        AttachRomanizations(lines, romanizationContent);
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

    private const int AttachToleranceMs = 400;

    private static int[] MatchEntriesOneToOne(
        IReadOnlyList<LyricLine> lines,
        IReadOnlyList<(int StartMs, string Text)> entries)
    {
        var matchedEntryForLine = new int[lines.Count];
        Array.Fill(matchedEntryForLine, -1);
        if (lines.Count == 0 || entries.Count == 0) return matchedEntryForLine;

        var candidates = new List<(int Diff, int LineIdx, int EntryIdx)>(lines.Count * 2);
        int startEntry = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            int targetMs = lines[i].StartMs;
            if (i > 0 && targetMs < lines[i - 1].StartMs)
            {
                startEntry = 0;
            }

            while (startEntry < entries.Count && entries[startEntry].StartMs < targetMs - AttachToleranceMs)
            {
                startEntry++;
            }

            for (int j = startEntry; j < entries.Count; j++)
            {
                int entryMs = entries[j].StartMs;
                if (entryMs > targetMs + AttachToleranceMs)
                    break;

                if (IsCreditOrWatermark(entries[j].Text) || IsPunctuationOnly(entries[j].Text))
                    continue;

                int diff = Math.Abs(entryMs - targetMs);
                candidates.Add((diff, i, j));
            }
        }

        if (candidates.Count == 0) return matchedEntryForLine;

        candidates.Sort((a, b) =>
        {
            int cmp = a.Diff.CompareTo(b.Diff);
            if (cmp != 0) return cmp;
            cmp = a.LineIdx.CompareTo(b.LineIdx);
            return cmp != 0 ? cmp : a.EntryIdx.CompareTo(b.EntryIdx);
        });

        var entryUsed = new bool[entries.Count];
        foreach (var (_, lineIdx, entryIdx) in candidates)
        {
            if (matchedEntryForLine[lineIdx] >= 0 || entryUsed[entryIdx])
                continue;

            matchedEntryForLine[lineIdx] = entryIdx;
            entryUsed[entryIdx] = true;
        }

        return matchedEntryForLine;
    }

    public static void AttachTranslations(List<LyricLine> lines, string? translationLrc)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(translationLrc)) return;

        var transEntries = ParseLrcRawEntries(translationLrc);
        if (transEntries.Count == 0) return;

        var matched = MatchEntriesOneToOne(lines, transEntries);
        for (int i = 0; i < lines.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Translation))
                continue;

            int entryIdx = matched[i];
            if (entryIdx < 0) continue;

            string trans = transEntries[entryIdx].Text;
            if (!string.IsNullOrWhiteSpace(trans) &&
                !string.Equals(trans, lines[i].Text, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = lines[i] with { Translation = trans };
            }
        }
    }

    private static List<(int StartMs, string Text)> ParseRomanizationEntries(string? content)
    {
        var entries = new List<(int StartMs, string Text)>();
        if (string.IsNullOrWhiteSpace(content)) return entries;

        string decoded = WebUtility.HtmlDecode(content);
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
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('{') || LrcMetaTagRegex().IsMatch(trimmed))
                continue;

            // 1. NetEase yromalrc ([lineStart,lineDur](wStart,wDur,0)text) or QQ QRC roma ([lineStart,lineDur]text(wStart,wDur))
            var lineMatch = YrcLineRegex().Match(trimmed);
            if (lineMatch.Success &&
                int.TryParse(lineMatch.Groups[1].Value, out int lineStart))
            {
                string body = lineMatch.Groups[3].Value;
                var tokens = new List<string>();

                var yrcMatches = YrcWordRegex().Matches(body);
                if (yrcMatches.Count > 0)
                {
                    foreach (Match wm in yrcMatches)
                    {
                        string wText = wm.Groups[3].Value;
                        if (wText.Length > 0) tokens.Add(wText);
                    }
                }
                else
                {
                    var qrcMatches = QrcWordRegex().Matches(body);
                    if (qrcMatches.Count > 0)
                    {
                        foreach (Match wm in qrcMatches)
                        {
                            string wText = wm.Groups[1].Value;
                            if (wText.Length > 0) tokens.Add(wText);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(body))
                    {
                        tokens.Add(body);
                    }
                }

                string text = JoinRomanizationTokens(tokens);
                if (!string.IsNullOrWhiteSpace(text) && text != "//")
                {
                    entries.Add((Math.Max(0, lineStart - offsetMs), text));
                }
                continue;
            }

            // 2. Standard LRC ([mm:ss.xx]text)
            var matches = LrcTimestampRegex().Matches(trimmed);
            if (matches.Count == 0) continue;

            string lrcText = NormalizeInlineSpaces(LrcTimestampRegex().Replace(trimmed, ""));
            if (string.IsNullOrWhiteSpace(lrcText) || lrcText == "//")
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
                entries.Add((totalMs, lrcText));
            }
        }

        entries.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return entries;
    }

    private static string JoinRomanizationTokens(List<string> tokens)
    {
        if (tokens.Count == 0) return "";
        bool hasAnySpace = false;
        foreach (string tok in tokens)
        {
            for (int i = 0; i < tok.Length; i++)
            {
                if (char.IsWhiteSpace(tok[i]))
                {
                    hasAnySpace = true;
                    break;
                }
            }
            if (hasAnySpace) break;
        }

        if (hasAnySpace || tokens.Count == 1)
        {
            return NormalizeInlineSpaces(string.Concat(tokens));
        }

        var nonEmpty = new List<string>(tokens.Count);
        foreach (string tok in tokens)
        {
            string t = tok.Trim();
            if (t.Length > 0) nonEmpty.Add(t);
        }
        return NormalizeInlineSpaces(string.Join(" ", nonEmpty));
    }

    public static int CountRomanizationMatches(IReadOnlyList<LyricLine> lines, string? romaContent)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(romaContent)) return 0;

        var romaEntries = ParseRomanizationEntries(romaContent);
        if (romaEntries.Count == 0) return 0;

        var matched = MatchEntriesOneToOne(lines, romaEntries);
        int hits = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            int entryIdx = matched[i];
            if (entryIdx < 0) continue;

            string roma = romaEntries[entryIdx].Text;
            if (!string.IsNullOrWhiteSpace(roma) &&
                !string.Equals(roma, lines[i].Text, StringComparison.OrdinalIgnoreCase))
            {
                hits++;
            }
        }
        return hits;
    }

    public static void AttachRomanizations(List<LyricLine> lines, string? romaContent)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(romaContent)) return;

        var romaEntries = ParseRomanizationEntries(romaContent);
        if (romaEntries.Count == 0) return;

        var matched = MatchEntriesOneToOne(lines, romaEntries);
        for (int i = 0; i < lines.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Romanization))
                continue;

            int entryIdx = matched[i];
            if (entryIdx < 0) continue;

            string roma = romaEntries[entryIdx].Text;
            if (!string.IsNullOrWhiteSpace(roma) &&
                !string.Equals(roma, lines[i].Text, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = lines[i] with { Romanization = roma };
            }
        }
    }

    public static bool ContainsKanaOrHangul(IReadOnlyList<LyricLine> lines)
    {
        foreach (var line in lines)
        {
            string t = line.Text;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\uAC00' && c <= '\uD7AF'))
                    return true;
            }
        }
        return false;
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
        @"(?:\b(?:live|dj|remix|cover|instrumental|acoustic|unplugged|demo|sped\s*up|slowed|(?:0\.[5-9]|1\.[1-5])x|russian\s*ver(?:sion)?|japanese\s*ver(?:sion)?|korean\s*ver(?:sion)?|chinese\s*ver(?:sion)?|english\s*ver(?:sion)?|piano\s*ver(?:sion)?|duet\s*ver(?:sion)?|orchestral)\b|伴奏|现场|演唱会|dj版|加速版?|慢速版?|翻唱|消音|纯音乐版|俄语版|日语版|韩语版|英语版|英文版|钢琴版|纯钢琴|翻弹)",
        RegexOptions.IgnoreCase)]
    private static partial Regex VersionVariantRegex();

    [GeneratedRegex(@"\s+-\s+\S.*$")]
    private static partial Regex HyphenVersionSuffixRegex();

    public static string StripHyphenVersionSuffix(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        string trimmed = title.Trim();
        var m = HyphenVersionSuffixRegex().Match(trimmed);
        if (!m.Success) return trimmed;
        string prefix = trimmed[..m.Index].Trim();
        return prefix.Length > 0 ? prefix : trimmed;
    }

    [GeneratedRegex(
        @"(?:\b(?:instrumental|off[\s\-]*vocal|karaoke|inst)\b\.?|伴奏|纯音乐版?|无人声)",
        RegexOptions.IgnoreCase)]
    private static partial Regex InstrumentalTitleRegex();

    public static bool IsInstrumentalTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        string simp = ToSimplifiedChinese(title);
        return InstrumentalTitleRegex().IsMatch(simp);
    }

    public static bool IsPredominantlyChinese(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count == 0) return false;
        int cjk = 0;
        int letters = 0;
        foreach (var line in lines)
        {
            string t = line.Text;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\uAC00' && c <= '\uD7AF'))
                    return false;
                if (c >= '\u4E00' && c <= '\u9FFF')
                {
                    cjk++;
                    letters++;
                }
                else if (char.IsLetter(c))
                {
                    letters++;
                }
            }
        }
        return cjk >= 10 && letters > 0 && (double)cjk / letters >= 0.45;
    }

    public static double ComputeTextSimilarity(string a, string b)
    {
        string na = Normalize(a);
        string nb = Normalize(b);
        if (string.IsNullOrEmpty(na) || string.IsNullOrEmpty(nb)) return 0.0;
        return Similarity(na, nb);
    }

    public static bool IsCrossScriptArtist(string? queryArtist, string? candArtist)
    {
        if (string.IsNullOrWhiteSpace(queryArtist) || string.IsNullOrWhiteSpace(candArtist))
            return false;

        static (bool hasLatin, bool hasEastAsian) AnalyzeScript(string s)
        {
            bool hasLatin = false;
            bool hasEastAsian = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                {
                    hasLatin = true;
                }
                else if ((c >= '\u4E00' && c <= '\u9FFF') ||
                         (c >= '\u3040' && c <= '\u30FF') ||
                         (c >= '\uAC00' && c <= '\uD7AF'))
                {
                    hasEastAsian = true;
                }

                if (hasLatin && hasEastAsian) break;
            }
            return (hasLatin, hasEastAsian);
        }

        var (qLatin, qEastAsian) = AnalyzeScript(queryArtist);
        var (cLatin, cEastAsian) = AnalyzeScript(candArtist);

        return (qLatin && !qEastAsian && cEastAsian) ||
               (cLatin && !cEastAsian && qEastAsian);
    }

    public static bool AreSameSongLyrics(IReadOnlyList<LyricLine> a, IReadOnlyList<LyricLine> b)
    {
        if (a is null || b is null || a.Count < 6 || b.Count < 6)
            return false;

        int minCount = Math.Min(a.Count, b.Count);
        if (AlignLinesBySequence(a, b, out _, out _, out _, out int matchedCount) &&
            matchedCount >= 6 &&
            (double)matchedCount / minCount >= 0.50)
        {
            return true;
        }

        if (AlignLinesBySequence(b, a, out _, out _, out _, out int reverseMatchedCount) &&
            reverseMatchedCount >= 6 &&
            (double)reverseMatchedCount / minCount >= 0.50)
        {
            return true;
        }

        if (AreLatinTextAndRomanizationSameSong(a, b) ||
            AreLatinTextAndRomanizationSameSong(b, a))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeCompactAlnum(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var sb = new StringBuilder(input.Length);
        foreach (char ch in input)
        {
            if (ch >= 'A' && ch <= 'Z')
            {
                sb.Append((char)(ch + 32));
            }
            else if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
            }
            else if (ch >= '\u00C0' && ch <= '\u024F')
            {
                string decomp = ch.ToString().Normalize(NormalizationForm.FormD);
                foreach (char dc in decomp)
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(dc) != UnicodeCategory.NonSpacingMark &&
                        char.IsLetterOrDigit(dc))
                    {
                        sb.Append(char.ToLowerInvariant(dc));
                    }
                }
            }
            else if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        return sb.ToString();
    }

    private static bool IsPredominantlyLatin(IReadOnlyList<LyricLine> lines)
    {
        int latinLetters = 0;
        int totalLetters = 0;
        foreach (var line in lines)
        {
            string t = line.Text;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '\u00C0' && c <= '\u024F'))
                {
                    latinLetters++;
                    totalLetters++;
                }
                else if (char.IsLetter(c))
                {
                    totalLetters++;
                }
            }
        }
        return totalLetters >= 20 && (double)latinLetters / totalLetters >= 0.80;
    }

    private static HashSet<string> BuildNgrams(string text, int n)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (text.Length < n) return set;
        for (int i = 0; i <= text.Length - n; i++)
        {
            set.Add(text.Substring(i, n));
        }
        return set;
    }

    private static bool AreLatinTextAndRomanizationSameSong(
        IReadOnlyList<LyricLine> latinSide,
        IReadOnlyList<LyricLine> romaSide)
    {
        if (!IsPredominantlyLatin(latinSide))
            return false;

        var latinLines = new List<string>(latinSide.Count);
        foreach (var line in latinSide)
        {
            string norm = NormalizeCompactAlnum(line.Text);
            if (norm.Length > 0) latinLines.Add(norm);
        }
        if (latinLines.Count < 4) return false;

        var romaLines = new List<string>(romaSide.Count);
        foreach (var line in romaSide)
        {
            if (string.IsNullOrWhiteSpace(line.Romanization)) continue;
            string norm = NormalizeCompactAlnum(line.Romanization);
            if (norm.Length > 0) romaLines.Add(norm);
        }
        if (romaLines.Count < 4) return false;

        // 1. Leading 12-20 lines concatenated 4-gram Jaccard / containment (resilient to split vs merged line breaks)
        string latinConcat = string.Concat(latinLines.Take(20));
        string romaConcat = string.Concat(romaLines.Take(20));
        if (latinConcat.Length >= 40 && romaConcat.Length >= 40)
        {
            var latinGrams = BuildNgrams(latinConcat, 4);
            var romaGrams = BuildNgrams(romaConcat, 4);
            if (latinGrams.Count >= 20 && romaGrams.Count >= 20)
            {
                int intersection = 0;
                foreach (string g in latinGrams)
                {
                    if (romaGrams.Contains(g)) intersection++;
                }

                int union = latinGrams.Count + romaGrams.Count - intersection;
                double jaccard = union > 0 ? (double)intersection / union : 0.0;
                double containment = (double)intersection / Math.Min(latinGrams.Count, romaGrams.Count);
                if (jaccard >= 0.45 || containment >= 0.45)
                {
                    return true;
                }
            }
        }

        // 2. Fallback: at least 4 lines mutually contained or highly similar
        int matchedLines = 0;
        var matchedDistinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (string lLine in latinLines)
        {
            if (lLine.Length < 8) continue;
            bool found = false;
            foreach (string rLine in romaLines)
            {
                if (rLine.Length < 8) continue;
                if (lLine.Contains(rLine, StringComparison.Ordinal) ||
                    rLine.Contains(lLine, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }

                int minLen = Math.Min(lLine.Length, rLine.Length);
                int maxLen = Math.Max(lLine.Length, rLine.Length);
                if ((double)minLen / maxLen >= 0.65 && Similarity(lLine, rLine) >= 0.72)
                {
                    found = true;
                    break;
                }
            }

            if (found)
            {
                matchedLines++;
                matchedDistinct.Add(lLine);
                if (matchedLines >= 4 && matchedDistinct.Count >= 2)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Verifies that <paramref name="donorLines"/> represent the same song &amp; language as <paramref name="targetLines"/>
    /// by pairing lines within <paramref name="toleranceMs"/> and checking normalized original-text similarity (&gt;= 0.50).
    /// When at least 4 lines and 35% of target lines match, grafts donor translations onto a copy of targetLines.
    /// </summary>
    public static List<LyricLine>? TryGraftTranslations(
        IReadOnlyList<LyricLine> targetLines,
        IReadOnlyList<LyricLine> donorLines,
        out int matchedOriginalCount,
        out int graftedCount,
        int toleranceMs = 800)
    {
        matchedOriginalCount = 0;
        graftedCount = 0;

        if (targetLines.Count < 4 || donorLines.Count == 0)
            return null;

        var donorNorm = new string[donorLines.Count];
        for (int j = 0; j < donorLines.Count; j++)
        {
            donorNorm[j] = Normalize(donorLines[j].Text);
        }

        var matchedDonorIdx = new int[targetLines.Count];
        Array.Fill(matchedDonorIdx, -1);

        for (int i = 0; i < targetLines.Count; i++)
        {
            string tNorm = Normalize(targetLines[i].Text);
            if (string.IsNullOrEmpty(tNorm)) continue;

            int targetMs = targetLines[i].StartMs;
            int bestJ = -1;
            double bestSim = 0.0;
            int bestDiff = int.MaxValue;

            for (int j = 0; j < donorLines.Count; j++)
            {
                int diff = Math.Abs(donorLines[j].StartMs - targetMs);
                if (diff > toleranceMs)
                {
                    if (donorLines[j].StartMs > targetMs + toleranceMs)
                        break;
                    continue;
                }

                if (string.IsNullOrEmpty(donorNorm[j])) continue;

                double sim = Similarity(tNorm, donorNorm[j]);
                if (sim < 0.50) continue;

                if (sim > bestSim + 0.05 || (Math.Abs(sim - bestSim) <= 0.05 && diff < bestDiff))
                {
                    bestSim = sim;
                    bestDiff = diff;
                    bestJ = j;
                }
            }

            if (bestJ >= 0)
            {
                matchedOriginalCount++;
                matchedDonorIdx[i] = bestJ;
            }
        }

        double coverage = (double)matchedOriginalCount / targetLines.Count;
        if (matchedOriginalCount < 4 || coverage < 0.35)
            return null;

        var result = new List<LyricLine>(targetLines.Count);
        for (int i = 0; i < targetLines.Count; i++)
        {
            var line = targetLines[i];
            int dj = matchedDonorIdx[i];
            if (dj >= 0)
            {
                bool changed = false;
                string? trans = donorLines[dj].Translation?.Trim();
                if (string.IsNullOrWhiteSpace(line.Translation) &&
                    !string.IsNullOrWhiteSpace(trans) &&
                    !string.Equals(trans, line.Text, StringComparison.OrdinalIgnoreCase))
                {
                    line = line with { Translation = trans };
                    changed = true;
                }

                string? roma = donorLines[dj].Romanization?.Trim();
                if (string.IsNullOrWhiteSpace(line.Romanization) &&
                    !string.IsNullOrWhiteSpace(roma) &&
                    !string.Equals(roma, line.Text, StringComparison.OrdinalIgnoreCase))
                {
                    line = line with { Romanization = roma };
                    changed = true;
                }

                if (changed)
                {
                    graftedCount++;
                }
            }
            result.Add(line);
        }

        return graftedCount > 0 ? result : null;
    }

    private static bool AlignLinesBySequence(
        IReadOnlyList<LyricLine> targetLines,
        IReadOnlyList<LyricLine> donorLines,
        out int[] matchedDonorIdx,
        out int[] matchedDonorCount,
        out double[] matchedSim,
        out int matchedCount)
    {
        matchedDonorIdx = Array.Empty<int>();
        matchedDonorCount = Array.Empty<int>();
        matchedSim = Array.Empty<double>();
        matchedCount = 0;

        int n = targetLines.Count;
        int m = donorLines.Count;
        if (n < 6 || m == 0 || n > 300 || m > 300)
            return false;

        var targetNorm = new string[n];
        for (int i = 0; i < n; i++)
            targetNorm[i] = Normalize(targetLines[i].Text);

        var donorNorm = new string[m];
        for (int j = 0; j < m; j++)
            donorNorm[j] = Normalize(donorLines[j].Text);

        const double MatchMinSim = 0.65;
        const double MergeMinSim = 0.72;
        const double MergeMinLenRatio = 0.70;
        const double MergeBonus = 0.08;
        const int MergeMaxGapMs = 4_000;
        const double GapPenalty = -0.04;

        var dp = new double[n + 1, m + 1];
        // 1 = 1-to-1 match (i-1, j-1), 2 = skip target i (i-1, j), 3 = skip donor j (i, j-1), 4 = 1-to-2 merge (i-1, j-2)
        var trace = new byte[n + 1, m + 1];

        for (int i = 1; i <= n; i++)
        {
            dp[i, 0] = i * GapPenalty;
            trace[i, 0] = 2;
        }
        for (int j = 1; j <= m; j++)
        {
            dp[0, j] = j * GapPenalty;
            trace[0, j] = 3;
        }

        for (int i = 1; i <= n; i++)
        {
            string tn = targetNorm[i - 1];
            bool hasTn = tn.Length > 0;

            for (int j = 1; j <= m; j++)
            {
                double best = dp[i - 1, j] + GapPenalty;
                byte dir = 2;

                double left = dp[i, j - 1] + GapPenalty;
                if (left > best)
                {
                    best = left;
                    dir = 3;
                }

                if (hasTn)
                {
                    string dn = donorNorm[j - 1];
                    if (dn.Length > 0)
                    {
                        double sim = Similarity(tn, dn);
                        if (sim >= MatchMinSim)
                        {
                            double diag = dp[i - 1, j - 1] + sim;
                            // Prefer diagonal match on ties to prevent cross-section jumps
                            if (diag >= best - 1e-9)
                            {
                                best = diag;
                                dir = 1;
                            }
                        }
                    }

                    // 1-to-2 transition: target line i-1 matches adjacent donor lines (j-2, j-1)
                    if (j >= 2 && donorLines[j - 1].StartMs - donorLines[j - 2].EndMs <= MergeMaxGapMs)
                    {
                        string d1 = donorNorm[j - 2];
                        string d2 = donorNorm[j - 1];
                        if (d1.Length > 0 && d2.Length > 0 &&
                            tn.Length > d1.Length && tn.Length > d2.Length)
                        {
                            string combinedNorm = d1 + d2;
                            int maxLen = Math.Max(tn.Length, combinedNorm.Length);
                            double lenRatio2 = Math.Min(tn.Length, combinedNorm.Length) / (double)maxLen;
                            if (lenRatio2 >= MergeMinLenRatio)
                            {
                                double sim2 = Similarity(tn, combinedNorm);
                                if (sim2 >= MergeMinSim)
                                {
                                    double diag2 = dp[i - 1, j - 2] + sim2 + MergeBonus;
                                    if (diag2 >= best - 1e-9)
                                    {
                                        best = diag2;
                                        dir = 4;
                                    }
                                }
                            }
                        }
                    }
                }

                dp[i, j] = best;
                trace[i, j] = dir;
            }
        }

        matchedDonorIdx = new int[n];
        matchedDonorCount = new int[n];
        matchedSim = new double[n];
        Array.Fill(matchedDonorIdx, -1);

        int ci = n;
        int cj = m;
        while (ci > 0 || cj > 0)
        {
            byte dir = trace[ci, cj];
            if (dir == 1)
            {
                matchedDonorIdx[ci - 1] = cj - 1;
                matchedDonorCount[ci - 1] = 1;
                matchedSim[ci - 1] = Similarity(targetNorm[ci - 1], donorNorm[cj - 1]);
                matchedCount++;
                ci--;
                cj--;
            }
            else if (dir == 4)
            {
                matchedDonorIdx[ci - 1] = cj - 2;
                matchedDonorCount[ci - 1] = 2;
                matchedSim[ci - 1] = Similarity(targetNorm[ci - 1], donorNorm[cj - 2] + donorNorm[cj - 1]);
                matchedCount++;
                ci -= 1;
                cj -= 2;
            }
            else if (dir == 2)
            {
                ci--;
            }
            else
            {
                cj--;
            }
        }

        return matchedCount > 0;
    }

    /// <summary>
    /// Cross-duration translation grafting using monotonic DP sequence alignment (ignores absolute timestamp offset).
    /// Supports both 1-to-1 and 1-to-2 merged donor alignments. Strictly preserves targetLines' StartMs, EndMs, Text, and Words.
    /// </summary>
    public static List<LyricLine>? TryGraftTranslationsBySequence(
        IReadOnlyList<LyricLine> targetLines,
        IReadOnlyList<LyricLine> donorLines,
        out int matchedOriginalCount,
        out int graftedCount)
    {
        matchedOriginalCount = 0;
        graftedCount = 0;

        if (!AlignLinesBySequence(targetLines, donorLines, out var matchedDonorIdx, out var matchedDonorCount, out _, out matchedOriginalCount))
            return null;

        if (matchedOriginalCount < 6 || (double)matchedOriginalCount / targetLines.Count < 0.45)
            return null;

        var result = new List<LyricLine>(targetLines.Count);
        for (int i = 0; i < targetLines.Count; i++)
        {
            var line = targetLines[i];
            int dj = matchedDonorIdx[i];
            int spanCount = matchedDonorCount[i];
            if (dj >= 0 && spanCount > 0)
            {
                bool changed = false;

                if (string.IsNullOrWhiteSpace(line.Translation))
                {
                    string? trans;
                    if (spanCount == 2 && dj + 1 < donorLines.Count)
                    {
                        string? t1 = donorLines[dj].Translation?.Trim();
                        string? t2 = donorLines[dj + 1].Translation?.Trim();
                        if (!string.IsNullOrWhiteSpace(t1) && !string.IsNullOrWhiteSpace(t2))
                        {
                            trans = string.Equals(t1, t2, StringComparison.OrdinalIgnoreCase)
                                ? t1
                                : $"{t1} {t2}";
                        }
                        else
                        {
                            trans = !string.IsNullOrWhiteSpace(t1) ? t1 : t2;
                        }
                    }
                    else
                    {
                        trans = donorLines[dj].Translation?.Trim();
                    }

                    if (!string.IsNullOrWhiteSpace(trans) &&
                        !string.Equals(trans, line.Text, StringComparison.OrdinalIgnoreCase))
                    {
                        line = line with { Translation = trans };
                        changed = true;
                    }
                }

                if (string.IsNullOrWhiteSpace(line.Romanization))
                {
                    string? roma;
                    if (spanCount == 2 && dj + 1 < donorLines.Count)
                    {
                        string? r1 = donorLines[dj].Romanization?.Trim();
                        string? r2 = donorLines[dj + 1].Romanization?.Trim();
                        if (!string.IsNullOrWhiteSpace(r1) && !string.IsNullOrWhiteSpace(r2))
                        {
                            roma = string.Equals(r1, r2, StringComparison.OrdinalIgnoreCase)
                                ? r1
                                : $"{r1} {r2}";
                        }
                        else
                        {
                            roma = !string.IsNullOrWhiteSpace(r1) ? r1 : r2;
                        }
                    }
                    else
                    {
                        roma = donorLines[dj].Romanization?.Trim();
                    }

                    if (!string.IsNullOrWhiteSpace(roma) &&
                        !string.Equals(roma, line.Text, StringComparison.OrdinalIgnoreCase))
                    {
                        line = line with { Romanization = roma };
                        changed = true;
                    }
                }

                if (changed)
                {
                    graftedCount++;
                }
            }
            result.Add(line);
        }

        return graftedCount > 0 ? result : null;
    }

    /// <summary>
    /// Cross-duration verbatim word-timing grafting using monotonic DP sequence alignment (1-to-1 and 1-to-2)
    /// with tempo-ratio safety guard (rejects sped-up/slowed masters whose median inter-line tempo ratio falls outside [0.92, 1.08]).
    /// Preserves any existing Translation on targetLines.
    /// </summary>
    public static List<LyricLine>? TryGraftVerbatimBySequence(
        IReadOnlyList<LyricLine> targetLines,
        IReadOnlyList<LyricLine> donorLines,
        out int matchedOriginalCount,
        out int verbatimCount)
    {
        matchedOriginalCount = 0;
        verbatimCount = 0;

        if (!AlignLinesBySequence(targetLines, donorLines, out var matchedDonorIdx, out var matchedDonorCount, out var matchedSim, out matchedOriginalCount))
            return null;

        if (matchedOriginalCount < 6 || (double)matchedOriginalCount / targetLines.Count < 0.50)
            return null;

        // Tempo consistency guard across adjacent matched line pairs (uses first donor line StartMs for 1-to-2 pairs)
        var tempoRatios = new List<double>();
        int prevI = -1;
        int prevDj = -1;
        for (int i = 0; i < targetLines.Count; i++)
        {
            int dj = matchedDonorIdx[i];
            if (dj < 0) continue;

            if (prevI >= 0)
            {
                int donorSpan = donorLines[dj].StartMs - donorLines[prevDj].StartMs;
                int targetSpan = targetLines[i].StartMs - targetLines[prevI].StartMs;
                if (donorSpan >= 2000 && targetSpan >= 2000)
                {
                    tempoRatios.Add(targetSpan / (double)donorSpan);
                }
            }

            prevI = i;
            prevDj = dj;
        }

        if (tempoRatios.Count < 4)
            return null;

        tempoRatios.Sort();
        int mid = tempoRatios.Count / 2;
        double medianTempoRatio = (tempoRatios.Count % 2 == 1)
            ? tempoRatios[mid]
            : (tempoRatios[mid - 1] + tempoRatios[mid]) * 0.5;

        if (medianTempoRatio < 0.92 || medianTempoRatio > 1.08)
            return null;

        var result = new List<LyricLine>(targetLines.Count);
        for (int i = 0; i < targetLines.Count; i++)
        {
            var targetLine = targetLines[i];
            int dj = matchedDonorIdx[i];
            int spanCount = matchedDonorCount[i];

            if (dj < 0 || spanCount == 0 || matchedSim[i] < 0.78)
            {
                result.Add(targetLine);
                continue;
            }

            IReadOnlyList<LyricWord> donorWords;
            string donorDisplayText;
            int donorLineStartMs = donorLines[dj].StartMs;

            if (spanCount == 2)
            {
                if (dj + 1 >= donorLines.Count ||
                    donorLines[dj].Words is not { Count: > 0 } w1 ||
                    donorLines[dj + 1].Words is not { Count: > 0 } w2)
                {
                    result.Add(targetLine);
                    continue;
                }

                string text1 = donorLines[dj].Text.Trim();
                string text2 = donorLines[dj + 1].Text.Trim();
                donorDisplayText = NeedsAsciiSpaceBetween(text1, text2)
                    ? $"{text1} {text2}"
                    : text1 + text2;

                string tNorm = Normalize(targetLine.Text);
                string dNorm = Normalize(donorDisplayText);
                int maxNormLen = Math.Max(tNorm.Length, dNorm.Length);
                if (maxNormLen == 0 || (double)Math.Min(tNorm.Length, dNorm.Length) / maxNormLen < 0.75)
                {
                    result.Add(targetLine);
                    continue;
                }

                var merged = new List<LyricWord>(w1.Count + w2.Count);
                for (int k = 0; k < w1.Count; k++) merged.Add(w1[k]);

                if (NeedsAsciiSpaceBetween(merged[^1].Text, w2[0].Text))
                {
                    merged[^1] = merged[^1] with { Text = merged[^1].Text + " " };
                }

                for (int k = 0; k < w2.Count; k++) merged.Add(w2[k]);
                donorWords = merged;
            }
            else
            {
                if (donorLines[dj].Words is not { Count: > 0 } singleWords)
                {
                    result.Add(targetLine);
                    continue;
                }

                donorDisplayText = donorLines[dj].Text;
                string tNorm = Normalize(targetLine.Text);
                string dNorm = Normalize(donorDisplayText);
                int maxNormLen = Math.Max(tNorm.Length, dNorm.Length);
                if (maxNormLen == 0 || (double)Math.Min(tNorm.Length, dNorm.Length) / maxNormLen < 0.75)
                {
                    // Reject half-line / split-line substring matches so verbatim grafting never eats part of targetLine.Text
                    result.Add(targetLine);
                    continue;
                }

                donorWords = singleWords;
            }

            int donorFirstStart = donorWords[0].StartMs;
            int donorLastEnd = donorFirstStart;
            for (int k = 0; k < donorWords.Count; k++)
            {
                int wEnd = donorWords[k].StartMs + Math.Max(1, donorWords[k].DurationMs);
                if (wEnd > donorLastEnd) donorLastEnd = wEnd;
            }
            int donorWordSpan = donorLastEnd - donorFirstStart;

            int maxAllowedEnd = (i + 1 < targetLines.Count)
                ? Math.Max(targetLine.StartMs + 200, targetLines[i + 1].StartMs)
                : Math.Max(targetLine.EndMs, targetLine.StartMs + Math.Max(200, donorWordSpan));

            int availableWindow = maxAllowedEnd - targetLine.StartMs;
            if (donorWordSpan < 300 || donorWordSpan > availableWindow + 1200)
            {
                result.Add(targetLine);
                continue;
            }

            int donorBase = Math.Min(donorLineStartMs, donorFirstStart);
            int shift = targetLine.StartMs - donorBase;

            int wordCount = donorWords.Count;
            var rawStarts = new int[wordCount];
            var rawDurs = new int[wordCount];
            int rawLastEnd = targetLine.StartMs;

            for (int k = 0; k < wordCount; k++)
            {
                var w = donorWords[k];
                int wStart = Math.Max(targetLine.StartMs, w.StartMs + shift);
                if (k > 0 && wStart < rawStarts[k - 1])
                    wStart = rawStarts[k - 1];
                int wDur = Math.Max(1, w.DurationMs);
                rawStarts[k] = wStart;
                rawDurs[k] = wDur;
                int wEnd = wStart + wDur;
                if (wEnd > rawLastEnd) rawLastEnd = wEnd;
            }

            var shiftedWords = new List<LyricWord>(wordCount);
            int shiftedLastEnd = targetLine.StartMs;

            if (rawLastEnd > maxAllowedEnd)
            {
                double rawSpan = Math.Max(1.0, rawLastEnd - targetLine.StartMs);
                double scale = availableWindow / rawSpan;
                int prevStart = targetLine.StartMs;

                for (int k = 0; k < wordCount; k++)
                {
                    int relStart = (int)Math.Round((rawStarts[k] - targetLine.StartMs) * scale);
                    int wStart = targetLine.StartMs + Math.Clamp(relStart, 0, Math.Max(0, availableWindow - 1));
                    if (k > 0 && wStart < prevStart)
                        wStart = prevStart;

                    int wDur = Math.Max(1, (int)Math.Round(rawDurs[k] * scale));
                    if (wStart + wDur > maxAllowedEnd)
                        wDur = Math.Max(1, maxAllowedEnd - wStart);

                    prevStart = wStart;
                    shiftedWords.Add(new LyricWord(wStart, wDur, donorWords[k].Text));
                    int wEnd = wStart + wDur;
                    if (wEnd > shiftedLastEnd) shiftedLastEnd = wEnd;
                }
            }
            else
            {
                for (int k = 0; k < wordCount; k++)
                {
                    shiftedWords.Add(new LyricWord(rawStarts[k], rawDurs[k], donorWords[k].Text));
                    int wEnd = rawStarts[k] + rawDurs[k];
                    if (wEnd > shiftedLastEnd) shiftedLastEnd = wEnd;
                }
            }

            // Restore uncensored display words if donor came from a Clean version containing pure-asterisk tokens (e.g. "****")
            RestoreCensoredAsteriskWords(shiftedWords, targetLine.Text, ref donorDisplayText);

            int newEndMs = Math.Clamp(shiftedLastEnd, targetLine.StartMs + 200, maxAllowedEnd);
            result.Add(targetLine with
            {
                EndMs = newEndMs,
                Text = donorDisplayText,
                Words = shiftedWords
            });
            verbatimCount++;
        }

        if (verbatimCount < 6 || (double)verbatimCount / targetLines.Count < 0.60)
            return null;

        return result;
    }

    private static bool NeedsAsciiSpaceBetween(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
        char lc = left[^1];
        char rc = right[0];
        if (char.IsWhiteSpace(lc) || char.IsWhiteSpace(rc)) return false;
        return (lc <= 0x7F && !char.IsControl(lc)) || (rc <= 0x7F && !char.IsControl(rc));
    }

    private static void RestoreCensoredAsteriskWords(List<LyricWord> words, string targetText, ref string displayText)
    {
        if (words.Count == 0 || string.IsNullOrWhiteSpace(targetText)) return;

        static bool IsPureAsterisks(string s)
        {
            if (s.Length == 0) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '*') return false;
            }
            return true;
        }

        bool hasCensored = false;
        var tokenIndices = new List<int>(words.Count);
        for (int k = 0; k < words.Count; k++)
        {
            string core = words[k].Text.Trim();
            if (core.Length == 0) continue;
            tokenIndices.Add(k);
            if (!hasCensored && IsPureAsterisks(core))
            {
                hasCensored = true;
            }
        }

        if (!hasCensored) return;

        var targetTokens = targetText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokenIndices.Count != targetTokens.Length) return;

        bool changed = false;
        for (int idx = 0; idx < tokenIndices.Count; idx++)
        {
            int k = tokenIndices[idx];
            string raw = words[k].Text;
            string core = raw.Trim();
            if (!IsPureAsterisks(core)) continue;

            string replacement = targetTokens[idx];
            if (string.IsNullOrEmpty(replacement) || replacement.Contains('*', StringComparison.Ordinal))
                continue;

            int coreStart = raw.IndexOf(core, StringComparison.Ordinal);
            string leadingWs = coreStart > 0 ? raw[..coreStart] : "";
            string trailingWs = (coreStart + core.Length < raw.Length) ? raw[(coreStart + core.Length)..] : "";

            words[k] = words[k] with { Text = leadingWs + replacement + trailingWs };
            changed = true;
        }

        if (changed)
        {
            displayText = string.Concat(words.Select(w => w.Text)).Trim();
        }
    }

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
