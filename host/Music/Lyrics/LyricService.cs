using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDesk.Core;

namespace AwaDesk.Music.Lyrics;

public sealed class LyricService
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly ConfigStore _configStore;
    private readonly IReadOnlyList<ILyricSource> _sources;
    private readonly KuwoTrackMetaService _kuwoMetaService;
    private readonly string _cacheDir;

    public LyricService(
        ConfigStore configStore,
        IEnumerable<ILyricSource>? sources = null,
        KuwoTrackMetaService? kuwoMetaService = null)
    {
        _configStore = configStore;
        _sources = (sources ?? new ILyricSource[]
        {
            new NeteaseLyricSource(),
            new KugouLyricSource(),
            new QQMusicLyricSource(),
            new LrclibLyricSource()
        }).ToList();
        _kuwoMetaService = kuwoMetaService ?? new KuwoTrackMetaService();

        _cacheDir = Path.Combine(configStore.DataDirectory, "cache", "lyrics");
        Directory.CreateDirectory(_cacheDir);
    }

    public async Task<LyricCacheEntry> GetLyricsAsync(
        string title,
        string author,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default,
        Action<TrackEarlyMeta>? onTrackMetaReady = null,
        int? knownDurationMs = null)
    {
        string cachePath = GetCachePath(title, author);
        LyricCacheEntry? existingCache = TryReadCache(cachePath);

        // Instrumental / off-vocal / karaoke tracks: skip lyric search so vocal lyrics are never forced onto instrumentals.
        if (LyricParser.IsInstrumentalTitle(title))
        {
            string instAlbum = "";
            string instCover = "";
            int instDuration = knownDurationMs is > 0 ? knownDurationMs.Value : 0;

            if (knownDurationMs is null or <= 30_000)
            {
                bool instHasKana = LyricParser.ContainsJapaneseKana(title) || LyricParser.ContainsJapaneseKana(author);
                string instSearchTitle = instHasKana ? title : LyricParser.ToSimplifiedChinese(title);
                string instSearchAuthor = instHasKana ? author : LyricParser.ToSimplifiedChinese(author);
                var meta = await _kuwoMetaService.FetchTrackMetaAsync(instSearchTitle, instSearchAuthor, cancellationToken);
                if (meta is not null)
                {
                    instAlbum = meta.Album;
                    instCover = meta.CoverUrl;
                    if (meta.DurationMs > 0) instDuration = meta.DurationMs;

                    if (onTrackMetaReady is not null && !cancellationToken.IsCancellationRequested &&
                        (instDuration > 0 || !string.IsNullOrWhiteSpace(instCover) || !string.IsNullOrWhiteSpace(instAlbum)))
                    {
                        try { onTrackMetaReady(new TrackEarlyMeta(instAlbum, instCover, instDuration)); } catch { }
                    }

                    if (!string.IsNullOrWhiteSpace(meta.MusicId))
                    {
                        string? hdCover = await _kuwoMetaService.FetchHdCoverUrlAsync(meta.MusicId, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(hdCover))
                        {
                            instCover = hdCover;
                        }
                    }
                }
            }

            return new LyricCacheEntry
            {
                Title = title,
                Author = author,
                Album = instAlbum,
                CoverUrl = instCover,
                DurationMs = instDuration,
                Source = "instrumental",
                HasLyrics = false,
                IsVerbatim = false,
                OffsetMs = existingCache?.OffsetMs ?? 0,
                Lines = new List<LyricLine>(),
                CachedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }

        bool cacheDurationMismatched = existingCache is not null &&
                                       knownDurationMs is > 30_000 &&
                                       existingCache.DurationMs > 0 &&
                                       Math.Abs(existingCache.DurationMs - knownDurationMs.Value) > 6_000;

        bool cacheValid = existingCache is not null &&
                          existingCache.SchemaVersion == LyricCacheEntry.CurrentSchemaVersion &&
                          existingCache.HasLyrics &&
                          !cacheDurationMismatched;
        if (!forceRefresh && cacheValid)
        {
            return existingCache!;
        }

        // Convert Traditional Chinese metadata (e.g. Spotify) to Simplified for catalog/lyric search
        // while keeping Japanese songs containing Kana untouched.
        bool hasKana = LyricParser.ContainsJapaneseKana(title) || LyricParser.ContainsJapaneseKana(author);
        string searchTitle = hasKana ? title : LyricParser.ToSimplifiedChinese(title);
        string searchAuthor = hasKana ? author : LyricParser.ToSimplifiedChinese(author);

        // Phase 1: Fast Kuwo catalog ruler lookup (~150-250ms, 1.5s cap, degrades silently).
        // When caller already provides a precise track duration (e.g. Spotify SMTC), skip Kuwo lookup
        // and jump straight into the 3-source verbatim lyric race using knownDurationMs as ruler.
        KuwoTrackMeta? kuwoMeta = null;
        int? targetDurationMs;
        if (knownDurationMs is > 30_000)
        {
            targetDurationMs = knownDurationMs;
        }
        else
        {
            kuwoMeta = await _kuwoMetaService.FetchTrackMetaAsync(searchTitle, searchAuthor, cancellationToken);
            targetDurationMs = kuwoMeta is { DurationMs: > 0 } ? kuwoMeta.DurationMs : knownDurationMs;
        }

        bool emittedEarlyCover = false;
        bool emittedEarlyDuration = false;
        if (kuwoMeta is not null && onTrackMetaReady is not null && !cancellationToken.IsCancellationRequested)
        {
            if (kuwoMeta.DurationMs > 0 || !string.IsNullOrWhiteSpace(kuwoMeta.CoverUrl) || !string.IsNullOrWhiteSpace(kuwoMeta.Album))
            {
                emittedEarlyCover = !string.IsNullOrWhiteSpace(kuwoMeta.CoverUrl);
                emittedEarlyDuration = kuwoMeta.DurationMs > 0;
                try
                {
                    onTrackMetaReady(new TrackEarlyMeta(kuwoMeta.Album, kuwoMeta.CoverUrl, kuwoMeta.DurationMs));
                }
                catch { }
            }
        }

        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        raceCts.CancelAfter(TimeSpan.FromMilliseconds(6500));

        // Resolve Kuwo 500x500 HD cover in parallel with the 3 lyric sources;
        // if Kuwo's initial search result had no cover, emit HD cover immediately as soon as it arrives.
        var kuwoCoverTask = kuwoMeta is not null && !string.IsNullOrWhiteSpace(kuwoMeta.MusicId)
            ? FetchHdCoverAndNotifyAsync(kuwoMeta, onTrackMetaReady, () => emittedEarlyCover, () => emittedEarlyCover = true, raceCts.Token)
            : Task.FromResult<string?>(null);

        // Phase 2: Parallel 3-source lyric race with Kuwo's targetDurationMs passed into every source
        var pending = _sources
            .Select(s => SafeFetchAsync(s, searchTitle, searchAuthor, targetDurationMs, raceCts.Token))
            .ToList();

        var valid = new List<LyricSearchResult>();
        bool fastReturnTriggered = false;
        bool tightenedOnLrc = false;
        bool wantTranslation = _configStore.Current.Lyric.ShowTranslation;

        while (pending.Count > 0)
        {
            var finished = await Task.WhenAny(pending);
            pending.Remove(finished);

            var res = await finished;
            if (res is not null)
            {
                valid.Add(res);

                // Opportunistically backfill cover/duration to the top card from whichever lyric source responds first
                if (onTrackMetaReady is not null && res.Score >= 0.65 && !cancellationToken.IsCancellationRequested)
                {
                    bool needCover = !emittedEarlyCover && !string.IsNullOrWhiteSpace(res.CoverUrl);
                    bool needDuration = !emittedEarlyDuration && res.DurationMs > 0;
                    if (needCover || needDuration)
                    {
                        if (needCover) emittedEarlyCover = true;
                        if (needDuration) emittedEarlyDuration = true;
                        try
                        {
                            onTrackMetaReady(new TrackEarlyMeta(
                                res.Album,
                                needCover ? res.CoverUrl : "",
                                needDuration ? res.DurationMs : 0));
                        }
                        catch { }
                    }
                }

                bool durationAligned = targetDurationMs is null ||
                                       res.DurationMs <= 0 ||
                                       Math.Abs(res.DurationMs - targetDurationMs.Value) <= 5_000;

                bool resHasTranslation = res.Lines.Any(l => !string.IsNullOrEmpty(l.Translation));
                bool resHasRomanization = res.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization));
                bool needTranslationWindow = wantTranslation &&
                                             ((!resHasTranslation && !LyricParser.IsPredominantlyChinese(res.Lines)) ||
                                              (!resHasRomanization && LyricParser.ContainsKanaOrHangul(res.Lines)));

                // As soon as we have a high-confidence, duration-aligned studio verbatim result,
                // wait at most 350ms for peers (or 1500ms if bilingual translation is enabled and still missing).
                if (!fastReturnTriggered &&
                    res.IsVerbatim &&
                    res.Score >= 0.82 &&
                    durationAligned &&
                    res.Lines.Count > 0 &&
                    !LyricParser.HasUnrequestedVersionTag(searchTitle, res.MatchedTitle) &&
                    pending.Count > 0)
                {
                    fastReturnTriggered = true;
                    raceCts.CancelAfter(TimeSpan.FromMilliseconds(needTranslationWindow ? 1500 : 350));
                }
                else if (!fastReturnTriggered &&
                         !tightenedOnLrc &&
                         res.Score >= 0.80 &&
                         durationAligned &&
                         res.Lines.Count >= 3 &&
                         !LyricParser.HasUnrequestedVersionTag(searchTitle, res.MatchedTitle) &&
                         pending.Count > 0)
                {
                    // Already have a solid lyric match; keep 2500ms for domestic sources when awaiting
                    // bilingual translation or non-Chinese verbatim lyrics (e.g. multi-step Kugou/NetEase).
                    tightenedOnLrc = true;
                    bool waitDomesticExtended = needTranslationWindow ||
                                                (!res.IsVerbatim && !LyricParser.IsPredominantlyChinese(res.Lines));
                    raceCts.CancelAfter(TimeSpan.FromMilliseconds(waitDomesticExtended ? 2500 : 1200));
                }
            }
        }

        var best = SelectBestResult(valid, searchTitle, searchAuthor, targetDurationMs);

        string? kuwoHdCover = null;
        if (kuwoCoverTask.IsCompletedSuccessfully)
        {
            kuwoHdCover = kuwoCoverTask.Result;
        }
        else if (!kuwoCoverTask.IsCompleted && string.IsNullOrWhiteSpace(best?.CoverUrl))
        {
            try
            {
                var done = await Task.WhenAny(kuwoCoverTask, Task.Delay(250, cancellationToken));
                if (done == kuwoCoverTask && kuwoCoverTask.IsCompletedSuccessfully)
                {
                    kuwoHdCover = kuwoCoverTask.Result;
                }
            }
            catch { }
        }

        // Kuwo same-ID mismatch rule + empty fallback:
        // If all 3 sources returned no lyrics, OR the chosen candidate's duration differs from Kuwo's
        // real targetDurationMs by > 10s (e.g. 261s long-intro version vs Kuwo's 227s no-intro master),
        // fetch Kuwo's official same-musicId LRC so lyrics stay 100% locked to Kuwo's exact audio master.
        List<LyricLine> finalLines = best?.Lines.ToList() ?? new List<LyricLine>();
        string finalSource = best?.Source ?? "none";
        bool finalVerbatim = best?.IsVerbatim ?? false;
        int durationMs = best?.DurationMs ?? 0;

        bool isDurationMismatched =
            targetDurationMs is > 30_000 &&
            best is not null &&
            best.DurationMs > 0 &&
            Math.Abs(best.DurationMs - targetDurationMs.Value) > 8_000;

        if (finalLines.Count == 0 || isDurationMismatched)
        {
            // Lazily query Kuwo metadata if Phase 1 was skipped (e.g. Spotify song where all 3 sources missed)
            if (kuwoMeta is null && !cancellationToken.IsCancellationRequested)
            {
                kuwoMeta = await _kuwoMetaService.FetchTrackMetaAsync(searchTitle, searchAuthor, cancellationToken);
            }

            if (kuwoMeta is not null && !string.IsNullOrWhiteSpace(kuwoMeta.MusicId))
            {
                var kuwoLrc = await _kuwoMetaService.FetchFallbackLrcAsync(kuwoMeta.MusicId, cancellationToken);
                if (kuwoLrc.Count > 0)
                {
                    finalLines = kuwoLrc;
                    finalSource = "kuwo";
                    finalVerbatim = false;
                    if (targetDurationMs is > 0)
                    {
                        durationMs = targetDurationMs.Value;
                    }
                }
            }
        }

        // Enrich album / coverUrl / durationMs:
        // If winning lyric source lacks cover/album (e.g. Kugou KRC or Kuwo fallback), prefer Kuwo's exact HD cover & album first,
        // then fall back to high-confidence peer sources (prepping Stage 2 SongCard).
        string album = string.Equals(finalSource, "kuwo", StringComparison.Ordinal)
            ? (kuwoMeta?.Album ?? best?.Album ?? "")
            : (best?.Album ?? "");
        string coverUrl = best?.CoverUrl ?? "";

        if (string.IsNullOrWhiteSpace(coverUrl))
        {
            if (!string.IsNullOrWhiteSpace(kuwoHdCover))
                coverUrl = kuwoHdCover;
            else if (!string.IsNullOrWhiteSpace(kuwoMeta?.CoverUrl))
                coverUrl = kuwoMeta!.CoverUrl;
        }

        if (string.IsNullOrWhiteSpace(album) && !string.IsNullOrWhiteSpace(kuwoMeta?.Album))
        {
            album = kuwoMeta!.Album;
        }

        if (durationMs <= 0 && targetDurationMs is > 0)
        {
            durationMs = targetDurationMs.Value;
        }

        // Cross-source human translation grafting (Stage 1: ±800ms same-duration; Stage 2: cross-duration DP sequence alignment)
        int refDur = targetDurationMs is > 30_000 ? targetDurationMs.Value : durationMs;
        var sourcePriority = _configStore.Current.Music.LyricSourcePriority;
        double GetSourcePriorityBonus(string source)
        {
            int idx = sourcePriority.FindIndex(p => string.Equals(p, source, StringComparison.OrdinalIgnoreCase));
            return idx >= 0 ? (sourcePriority.Count - idx) * 0.015 : 0.0;
        }

        static bool IsCrossDurationDonorEligible(LyricSearchResult donor, string queryTitle, string queryAuthor, int referenceDurationMs)
        {
            double minScore;
            if (LyricParser.IsCrossScriptArtist(queryTitle, donor.MatchedTitle))
            {
                minScore = 0.52;
            }
            else if (LyricParser.IsCrossScriptArtist(queryAuthor, donor.MatchedArtist) &&
                     LyricParser.ComputeTextSimilarity(queryTitle, donor.MatchedTitle) >= 0.90)
            {
                minScore = 0.62;
            }
            else
            {
                minScore = 0.80;
            }

            if (donor.Score < minScore) return false;
            if (LyricParser.HasUnrequestedVersionTag(queryTitle, donor.MatchedTitle)) return false;
            if (referenceDurationMs > 30_000 && donor.DurationMs > 0)
            {
                if (donor.DurationMs < 60_000) return false;
                double ratio = (double)donor.DurationMs / referenceDurationMs;
                if (ratio < 0.65 || ratio > 1.55) return false;
            }
            return true;
        }

        if (finalLines.Count >= 4 && !finalLines.Any(l => !string.IsNullOrEmpty(l.Translation)))
        {
            List<LyricLine>? bestGrafted = null;
            int bestGraftedCount = 0;
            int bestMatchedCount = 0;

            // Stage 1: Same-duration timestamp-aligned translation grafting (±800ms)
            foreach (var donor in valid.OrderByDescending(v => v.Score + LyricParser.ComputeDurationAdjustment(v.DurationMs, targetDurationMs)))
            {
                if (!donor.Lines.Any(l => !string.IsNullOrEmpty(l.Translation)))
                    continue;
                if (LyricParser.HasUnrequestedVersionTag(searchTitle, donor.MatchedTitle))
                    continue;
                if (refDur > 30_000 && donor.DurationMs > 0 && Math.Abs(donor.DurationMs - refDur) > 10_000)
                    continue;

                var grafted = LyricParser.TryGraftTranslations(
                    finalLines,
                    donor.Lines,
                    out int matchedCount,
                    out int graftedCount,
                    toleranceMs: 800);
                if (grafted is not null &&
                    (graftedCount > bestGraftedCount ||
                     (graftedCount == bestGraftedCount && matchedCount > bestMatchedCount)))
                {
                    bestGrafted = grafted;
                    bestGraftedCount = graftedCount;
                    bestMatchedCount = matchedCount;
                }
            }

            // Stage 2: Cross-duration sequence-aligned translation grafting (e.g. extended intro/outro master)
            if (bestGrafted is null && finalLines.Count >= 6)
            {
                foreach (var donor in valid.OrderByDescending(v => v.Score + GetSourcePriorityBonus(v.Source)))
                {
                    if (!donor.Lines.Any(l => !string.IsNullOrEmpty(l.Translation)))
                        continue;
                    if (!IsCrossDurationDonorEligible(donor, searchTitle, searchAuthor, refDur))
                        continue;

                    var grafted = LyricParser.TryGraftTranslationsBySequence(
                        finalLines,
                        donor.Lines,
                        out int matchedCount,
                        out int graftedCount);
                    if (grafted is not null &&
                        (graftedCount > bestGraftedCount ||
                         (graftedCount == bestGraftedCount && matchedCount > bestMatchedCount)))
                    {
                        bestGrafted = grafted;
                        bestGraftedCount = graftedCount;
                        bestMatchedCount = matchedCount;
                    }
                }
            }

            if (bestGrafted is not null)
            {
                finalLines = bestGrafted;
            }
        }

        // Cross-source romanization grafting when finalLines still lacks Romanization (non-Chinese tracks)
        if (finalLines.Count >= 4 &&
            !finalLines.Any(l => !string.IsNullOrEmpty(l.Romanization)) &&
            !LyricParser.IsPredominantlyChinese(finalLines))
        {
            List<LyricLine>? bestRomaGrafted = null;
            int bestRomaCount = 0;
            int bestMatchedCount = 0;

            // Stage 1: Same-duration timestamp-aligned romanization grafting (±800ms)
            foreach (var donor in valid.OrderByDescending(v => v.Score + LyricParser.ComputeDurationAdjustment(v.DurationMs, targetDurationMs)))
            {
                if (!donor.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization)))
                    continue;
                if (LyricParser.HasUnrequestedVersionTag(searchTitle, donor.MatchedTitle))
                    continue;
                if (refDur > 30_000 && donor.DurationMs > 0 && Math.Abs(donor.DurationMs - refDur) > 10_000)
                    continue;

                var grafted = LyricParser.TryGraftTranslations(
                    finalLines,
                    donor.Lines,
                    out int matchedCount,
                    out _,
                    toleranceMs: 800);
                if (grafted is not null)
                {
                    int romaCount = grafted.Count(l => !string.IsNullOrEmpty(l.Romanization));
                    if (romaCount > bestRomaCount ||
                        (romaCount > 0 && romaCount == bestRomaCount && matchedCount > bestMatchedCount))
                    {
                        bestRomaGrafted = grafted;
                        bestRomaCount = romaCount;
                        bestMatchedCount = matchedCount;
                    }
                }
            }

            // Stage 2: Cross-duration sequence-aligned romanization grafting (handles cross-script artists too)
            if (bestRomaGrafted is null && finalLines.Count >= 6)
            {
                foreach (var donor in valid.OrderByDescending(v => v.Score + GetSourcePriorityBonus(v.Source)))
                {
                    if (!donor.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization)))
                        continue;
                    if (!IsCrossDurationDonorEligible(donor, searchTitle, searchAuthor, refDur))
                        continue;

                    var grafted = LyricParser.TryGraftTranslationsBySequence(
                        finalLines,
                        donor.Lines,
                        out int matchedCount,
                        out _);
                    if (grafted is not null)
                    {
                        int romaCount = grafted.Count(l => !string.IsNullOrEmpty(l.Romanization));
                        if (romaCount > bestRomaCount ||
                            (romaCount > 0 && romaCount == bestRomaCount && matchedCount > bestMatchedCount))
                        {
                            bestRomaGrafted = grafted;
                            bestRomaCount = romaCount;
                            bestMatchedCount = matchedCount;
                        }
                    }
                }
            }

            if (bestRomaGrafted is not null)
            {
                finalLines = bestRomaGrafted;
            }
        }

        // Cross-duration same-tempo verbatim grafting (runs after translation grafting so grafted Translations are preserved)
        if (!finalVerbatim && finalLines.Count >= 6)
        {
            List<LyricLine>? bestVerbatim = null;
            int bestVerbatimCount = 0;
            int bestMatchedCount = 0;

            foreach (var donor in valid.OrderByDescending(v => v.Score + GetSourcePriorityBonus(v.Source)))
            {
                if (!donor.IsVerbatim)
                    continue;
                if (!IsCrossDurationDonorEligible(donor, searchTitle, searchAuthor, refDur))
                    continue;

                var grafted = LyricParser.TryGraftVerbatimBySequence(
                    finalLines,
                    donor.Lines,
                    out int matchedCount,
                    out int verbatimCount);
                if (grafted is not null &&
                    (verbatimCount > bestVerbatimCount ||
                     (verbatimCount == bestVerbatimCount && matchedCount > bestMatchedCount)))
                {
                    bestVerbatim = grafted;
                    bestVerbatimCount = verbatimCount;
                    bestMatchedCount = matchedCount;
                }
            }

            if (bestVerbatim is not null)
            {
                finalLines = bestVerbatim;
                finalVerbatim = true;
            }
        }

        foreach (var peer in valid.OrderByDescending(v => v.Score + LyricParser.ComputeDurationAdjustment(v.DurationMs, targetDurationMs)))
        {
            bool crossScriptHighTitle = LyricParser.IsCrossScriptArtist(searchAuthor, peer.MatchedArtist) &&
                                        LyricParser.ComputeTextSimilarity(searchTitle, peer.MatchedTitle) >= 0.90 &&
                                        !LyricParser.HasUnrequestedVersionTag(searchTitle, peer.MatchedTitle);
            bool dualCrossScriptVerified = LyricParser.IsCrossScriptArtist(searchTitle, peer.MatchedTitle) &&
                                           !LyricParser.HasUnrequestedVersionTag(searchTitle, peer.MatchedTitle) &&
                                           finalLines.Count >= 6 &&
                                           peer.Lines.Count >= 6 &&
                                           LyricParser.AreSameSongLyrics(finalLines, peer.Lines);
            double minPeerScore = dualCrossScriptVerified ? 0.55 : (crossScriptHighTitle ? 0.62 : 0.70);
            if (peer.Score < minPeerScore) continue;
            if (string.IsNullOrWhiteSpace(album) && !string.IsNullOrWhiteSpace(peer.Album))
                album = peer.Album;
            if (string.IsNullOrWhiteSpace(coverUrl) && !string.IsNullOrWhiteSpace(peer.CoverUrl))
                coverUrl = peer.CoverUrl;
            if (durationMs <= 0 && peer.DurationMs > 0)
                durationMs = peer.DurationMs;
        }

        var entry = new LyricCacheEntry
        {
            Title = title,
            Author = author,
            Album = album,
            CoverUrl = coverUrl,
            DurationMs = durationMs,
            Source = finalSource,
            HasLyrics = finalLines.Count > 0,
            IsVerbatim = finalVerbatim,
            OffsetMs = existingCache?.OffsetMs ?? 0,
            Lines = finalLines,
            CachedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        bool finalDurationMismatched = targetDurationMs is > 30_000 &&
                                       durationMs > 0 &&
                                       Math.Abs(durationMs - targetDurationMs.Value) > 6_000;

        // Only persist disk cache when real lyrics were found and duration is not severely mismatched,
        // avoiding locking transient failures or wrong-master versions into disk cache.
        if (!cancellationToken.IsCancellationRequested && entry.HasLyrics && !finalDurationMismatched)
        {
            TryWriteCache(cachePath, entry);
        }

        return entry;
    }

    public void SaveSongOffset(string title, string author, int offsetMs)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        string cachePath = GetCachePath(title, author);
        var entry = TryReadCache(cachePath) ?? new LyricCacheEntry
        {
            Title = title,
            Author = author,
            CachedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        entry.OffsetMs = offsetMs;
        TryWriteCache(cachePath, entry);
    }

    public (int FileCount, long TotalBytes) GetCacheStats()
    {
        int count = 0;
        long bytes = 0;
        try
        {
            if (!Directory.Exists(_cacheDir)) return (0, 0);
            foreach (string file in Directory.GetFiles(_cacheDir, "*.json"))
            {
                try
                {
                    var fi = new FileInfo(file);
                    count++;
                    bytes += fi.Length;
                }
                catch { }
            }
        }
        catch { }
        return (count, bytes);
    }

    public int ClearCache()
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(_cacheDir)) return 0;
            foreach (string file in Directory.GetFiles(_cacheDir, "*.json"))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch { }
            }
        }
        catch { }
        return removed;
    }

    private LyricSearchResult? SelectBestResult(
        List<LyricSearchResult> candidates,
        string queryTitle,
        string queryAuthor,
        int? targetDurationMs)
    {
        if (candidates.Count == 0) return null;

        // Fall back to consensus duration across high-confidence sources if Kuwo ruler wasn't available
        int? referenceDurationMs = targetDurationMs;
        if (referenceDurationMs is null or <= 30_000)
        {
            var durations = candidates
                .Where(c => c.Score >= 0.72 && c.DurationMs > 30_000 && !LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle))
                .Select(c => c.DurationMs)
                .OrderBy(d => d)
                .ToList();
            if (durations.Count >= 2)
            {
                referenceDurationMs = durations[durations.Count / 2];
            }
        }

        var priority = _configStore.Current.Music.LyricSourcePriority;
        double GetPriorityBonus(string source)
        {
            int idx = priority.FindIndex(p => string.Equals(p, source, StringComparison.OrdinalIgnoreCase));
            return idx >= 0 ? (priority.Count - idx) * 0.015 : 0.0;
        }

        bool IsDurationAligned(LyricSearchResult c) =>
            referenceDurationMs is null or <= 30_000 ||
            c.DurationMs <= 0 ||
            Math.Abs(c.DurationMs - referenceDurationMs.Value) <= 5_000;

        // Find a high-confidence, untagged, duration-aligned original candidate (e.g. LRCLIB "花の塔 - Sayuri")
        // so cross-script domestic candidates (e.g. Kugou/NetEase "花の塔 - さユり") can be cross-verified by lyric text.
        var referenceOriginal = candidates
            .Where(c =>
                c.Lines.Count >= 6 &&
                c.Score >= 0.90 &&
                !LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle) &&
                IsDurationAligned(c))
            .OrderByDescending(c => c.Score + LyricParser.ComputeDurationAdjustment(c.DurationMs, referenceDurationMs))
            .FirstOrDefault();

        var effectiveScores = new Dictionary<LyricSearchResult, double>(candidates.Count, ReferenceEqualityComparer.Instance);
        var promotedCrossScriptPeers = new List<LyricSearchResult>();

        foreach (var c in candidates)
        {
            double eff = c.Score;
            if (c.Lines.Count >= 6 &&
                !LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle) &&
                IsDurationAligned(c))
            {
                bool sameTitleCrossScriptArtist =
                    LyricParser.IsCrossScriptArtist(queryAuthor, c.MatchedArtist) &&
                    LyricParser.ComputeTextSimilarity(queryTitle, c.MatchedTitle) >= 0.90;

                if (sameTitleCrossScriptArtist)
                {
                    bool verifiedByLyrics = referenceOriginal is not null &&
                                            !ReferenceEquals(c, referenceOriginal) &&
                                            LyricParser.AreSameSongLyrics(referenceOriginal.Lines, c.Lines);
                    bool verifiedByStrictDurationVerbatim = referenceOriginal is null &&
                                                            c.IsVerbatim &&
                                                            referenceDurationMs is > 30_000 &&
                                                            c.DurationMs > 0 &&
                                                            Math.Abs(c.DurationMs - referenceDurationMs.Value) <= 3_000;
                    if (verifiedByLyrics || verifiedByStrictDurationVerbatim)
                    {
                        eff = Math.Max(c.Score, 0.92);
                        promotedCrossScriptPeers.Add(c);
                    }
                }
                else if (LyricParser.IsCrossScriptArtist(queryTitle, c.MatchedTitle) &&
                         referenceOriginal is not null &&
                         !ReferenceEquals(c, referenceOriginal) &&
                         LyricParser.AreSameSongLyrics(referenceOriginal.Lines, c.Lines))
                {
                    // Cross-script title (including same-artist e.g. "Zenzenzense - movie ver. / RADWIMPS" -> "前前前世 (movie ver.) / RADWIMPS"
                    // and dual cross-script e.g. "Byoushinwo Kamu - ZUTOMAYO" -> "秒針を噛む - ずっと真夜中でいいのに。"):
                    // verified via lyric-body or Latin-text <-> Romanization comparison against referenceOriginal.
                    eff = Math.Max(c.Score, 0.92);
                    promotedCrossScriptPeers.Add(c);
                }
            }
            effectiveScores[c] = eff;
        }

        // Second pass: transitively verify remaining cross-script domestic peers (e.g. verbatim Kugou KRC without romanization)
        // against a Pass-1 verified original-script peer (e.g. NetEase Japanese LRC+translation+romanization verified against LRCLIB romaji).
        if (promotedCrossScriptPeers.Count > 0)
        {
            foreach (var c in candidates)
            {
                if (effectiveScores[c] >= 0.92 ||
                    c.Lines.Count < 6 ||
                    LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle) ||
                    !IsDurationAligned(c))
                {
                    continue;
                }

                if (!LyricParser.IsCrossScriptArtist(queryTitle, c.MatchedTitle) &&
                    !(LyricParser.IsCrossScriptArtist(queryAuthor, c.MatchedArtist) &&
                      LyricParser.ComputeTextSimilarity(queryTitle, c.MatchedTitle) >= 0.90))
                {
                    continue;
                }

                foreach (var peer in promotedCrossScriptPeers)
                {
                    if (!ReferenceEquals(c, peer) &&
                        LyricParser.AreSameSongLyrics(peer.Lines, c.Lines))
                    {
                        effectiveScores[c] = Math.Max(effectiveScores[c], 0.92);
                        break;
                    }
                }
            }
        }
        double GetEffectiveScore(LyricSearchResult c) => effectiveScores[c];

        // Check whether we have an exact, untagged, duration-aligned original synced lyric (e.g. from LRCLIB)
        // so that a mismatched-artist verbatim cover cannot override a high-confidence original.
        double bestOriginalSyncScore = candidates
            .Where(c =>
                c.Lines.Count >= 3 &&
                c.Score >= 0.90 &&
                !LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle) &&
                IsDurationAligned(c))
            .Select(c => c.Score)
            .DefaultIfEmpty(0.0)
            .Max();

        double minVerbatimScore = bestOriginalSyncScore >= 0.90
            ? Math.Max(0.82, bestOriginalSyncScore - 0.12)
            : 0.75;

        // 1. Strongly prefer non-Live/non-DJ/non-cover, duration-aligned (<= 5s diff) verbatim (YRC / KRC / QRC)
        var strongVerbatim = candidates
            .Where(c =>
            {
                if (!c.IsVerbatim || c.Lines.Count < 3 || GetEffectiveScore(c) < minVerbatimScore) return false;
                if (LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle)) return false;
                if (!IsDurationAligned(c)) return false;
                return true;
            })
            .OrderByDescending(c =>
                GetEffectiveScore(c) +
                LyricParser.ComputeDurationAdjustment(c.DurationMs, referenceDurationMs) +
                (c.Lines.Any(l => !string.IsNullOrEmpty(l.Translation)) ? 0.04 : 0.0) +
                (c.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization)) ? 0.02 : 0.0) +
                GetPriorityBonus(c.Source))
            .FirstOrDefault();
        if (strongVerbatim is not null) return strongVerbatim;

        // 2. Otherwise rank by match score + duration alignment (heavily penalizing >6s mismatch by -0.60) + real lyric presence + verbatim + translation
        return candidates
            .OrderByDescending(c =>
            {
                double effScore = GetEffectiveScore(c);
                bool hasUnrequestedTag = LyricParser.HasUnrequestedVersionTag(queryTitle, c.MatchedTitle);
                double durAdj = (referenceDurationMs is > 30_000 && c.DurationMs > 0 && Math.Abs(c.DurationMs - referenceDurationMs.Value) > 6_000)
                    ? -0.60
                    : LyricParser.ComputeDurationAdjustment(c.DurationMs, referenceDurationMs);
                double rank = effScore + durAdj;
                if (hasUnrequestedTag) rank -= 0.25;
                if (c.Lines.Count >= 3) rank += 0.45;
                else if (c.Lines.Count > 0) rank += 0.10;
                if (c.IsVerbatim && c.Lines.Count >= 3 && effScore >= 0.75 && !hasUnrequestedTag) rank += 0.16;
                if (c.Lines.Any(l => !string.IsNullOrEmpty(l.Translation))) rank += 0.05;
                if (c.Lines.Any(l => !string.IsNullOrEmpty(l.Romanization))) rank += 0.02;
                rank += GetPriorityBonus(c.Source);
                return rank;
            })
            .FirstOrDefault();
    }

    private async Task<string?> FetchHdCoverAndNotifyAsync(
        KuwoTrackMeta kuwoMeta,
        Action<TrackEarlyMeta>? onTrackMetaReady,
        Func<bool> hasEarlyCover,
        Action markEarlyCoverEmitted,
        CancellationToken ct)
    {
        string? hdUrl = await _kuwoMetaService.FetchHdCoverUrlAsync(kuwoMeta.MusicId, ct);
        if (!string.IsNullOrWhiteSpace(hdUrl) &&
            onTrackMetaReady is not null &&
            !hasEarlyCover() &&
            !ct.IsCancellationRequested)
        {
            markEarlyCoverEmitted();
            try
            {
                onTrackMetaReady(new TrackEarlyMeta(kuwoMeta.Album, hdUrl, kuwoMeta.DurationMs));
            }
            catch { }
        }
        return hdUrl;
    }

    private static async Task<LyricSearchResult?> SafeFetchAsync(
        ILyricSource source,
        string title,
        string author,
        int? targetDurationMs,
        CancellationToken ct)
    {
        try
        {
            return await source.FetchAsync(title, author, targetDurationMs, ct);
        }
        catch
        {
            return null;
        }
    }

    private string GetCachePath(string title, string author)
    {
        string normTitle = LyricParser.ToSimplifiedChinese(title.Trim()).ToLowerInvariant();
        string normAuthor = LyricParser.ToSimplifiedChinese(author.Trim()).ToLowerInvariant();
        string rawKey = $"{normTitle}|{normAuthor}";
        byte[] hash = SHA256.HashData(Utf8NoBom.GetBytes(rawKey));
        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return Path.Combine(_cacheDir, $"{hex}.json");
    }

    private static LyricCacheEntry? TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path, Utf8NoBom);
            return JsonSerializer.Deserialize<LyricCacheEntry>(json, ConfigStore.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void TryWriteCache(string path, LyricCacheEntry entry)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            string json = JsonSerializer.Serialize(entry, ConfigStore.JsonOptions);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }
}
