using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwaDesk.Core;
using AwaDesk.Music.Lyrics;

namespace AwaDesk.Music;

/// <summary>
/// Polls IMusicProvider on a dedicated STA thread (keeping CoreAudio COM strictly STA-safe),
/// maintains a high-precision Stopwatch playback clock, fetches lyrics asynchronously via LyricService,
/// and broadcasts track / lyrics / playback clock frames over IpcBridge.
/// </summary>
public sealed class MusicCoordinator : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly IpcBridge _ipc;
    private readonly LyricService _lyricService;
    private readonly CoverCacheService _coverCache;
    private readonly Func<IMusicProvider> _providerFactory;

    private const int PollIntervalMs = 60;
    private const int ClockBroadcastIntervalMs = 200;
    private const int NoSongDebounceTicks = 10; // ~600ms at 60ms poll interval

    private readonly object _stateLock = new();
    private readonly Stopwatch _playStopwatch = new();
    private long _accumulatedMs;
    private long _pausedSinceTickMs;
    private bool _hasSong;
    private int _consecutiveNoSongPolls;
    private bool _isPaused = true;
    private string _currentTitle = "";
    private string _currentAuthor = "";
    private string _currentAlbum = "";
    private string _currentCoverUrl = "";
    private string _currentSource = "kuwo";
    private int _currentDurationMs;
    private int _songOffsetMs;
    private string _currentTrackKey = "";
    private bool _fetchHadKnownDuration;
    private int _fetchKnownDurationMs;
    private int _loadedLyricsDurationMs;
    private bool _durationRefetchAttempted;
    private LyricDocument _currentLyrics = new(false, false, "none", Array.Empty<LyricLine>(), "纯音乐，请欣赏");
    private MediaControlCapabilities _currentCapabilities = new(false, false, false, false, false, false, "");
    private volatile IMediaControlProvider? _activeControlProvider;
    private volatile CompositeMusicProvider? _activeCompositeProvider;

    private CancellationTokenSource? _fetchCts;
    private Thread? _pollThread;
    private volatile bool _running;
    private bool _disposed;

    public event Action? StateSummaryChanged;

    public MusicCoordinator(
        ConfigStore configStore,
        IpcBridge ipc,
        LyricService lyricService,
        CoverCacheService coverCache,
        Func<IMusicProvider> providerFactory)
    {
        _configStore = configStore;
        _ipc = ipc;
        _lyricService = lyricService;
        _coverCache = coverCache;
        _providerFactory = providerFactory;
    }

    public (bool HasSong, string Title, string Author, bool IsPaused, int SongOffsetMs) GetSummary()
    {
        lock (_stateLock)
        {
            return (_hasSong, _currentTitle, _currentAuthor, _isPaused, _songOffsetMs);
        }
    }

    public void Start()
    {
        if (_running || _disposed) return;
        _running = true;

        // Publish clean initial sticky states immediately
        PublishTrackLocked();
        PublishLyricsLocked();
        PublishCapabilitiesLocked();
        PublishPlaybackClock();

        _pollThread = new Thread(PollLoop)
        {
            Name = "AwaDesk.MusicPollSTA",
            IsBackground = true
        };
        _pollThread.SetApartmentState(ApartmentState.STA);
        _pollThread.Start();
    }

    public void AdjustSongOffset(int deltaMs)
    {
        string title;
        string author;
        int newOffset;

        lock (_stateLock)
        {
            if (!_hasSong) return;
            _songOffsetMs = Math.Clamp(_songOffsetMs + deltaMs, -30_000, 30_000);
            title = _currentTitle;
            author = _currentAuthor;
            newOffset = _songOffsetMs;
        }

        _lyricService.SaveSongOffset(title, author, newOffset);
        PublishPlaybackClock();
        StateSummaryChanged?.Invoke();
    }

    public void SetSongOffset(int offsetMs)
    {
        string title;
        string author;
        int clamped = Math.Clamp(offsetMs, -30_000, 30_000);

        lock (_stateLock)
        {
            if (!_hasSong) return;
            _songOffsetMs = clamped;
            title = _currentTitle;
            author = _currentAuthor;
        }

        _lyricService.SaveSongOffset(title, author, clamped);
        PublishPlaybackClock();
        StateSummaryChanged?.Invoke();
    }

    public void ResetSongOffset()
    {
        SetSongOffset(0);
    }

    public void NotifyConfigChanged()
    {
        bool shouldRepublishLyrics = false;
        lock (_stateLock)
        {
            string configuredNoLyric = _configStore.Current.Lyric.NoLyricText;
            if (!_currentLyrics.HasLyrics &&
                !string.Equals(_currentLyrics.Source, "loading", StringComparison.Ordinal) &&
                !string.Equals(_currentLyrics.NoLyricText, configuredNoLyric, StringComparison.Ordinal))
            {
                _currentLyrics = _currentLyrics with { NoLyricText = configuredNoLyric };
                shouldRepublishLyrics = true;
            }
            if (shouldRepublishLyrics)
            {
                PublishLyricsLocked();
            }
        }
        PublishPlaybackClock();
    }

    public void SeekLocalPositionMs(int positionMs)
    {
        lock (_stateLock)
        {
            if (!_hasSong) return;
            _accumulatedMs = Math.Max(0, positionMs);
            if (!_isPaused)
            {
                _playStopwatch.Restart();
            }
            else
            {
                _playStopwatch.Reset();
            }
        }
        PublishPlaybackClock();
    }

    public void RefetchCurrentLyrics()
    {
        string title;
        string author;
        string trackKey;
        int? knownDurationMs;

        lock (_stateLock)
        {
            if (!_hasSong || string.IsNullOrWhiteSpace(_currentTitle)) return;
            title = _currentTitle;
            author = _currentAuthor;
            trackKey = _currentTrackKey;
            knownDurationMs = !string.Equals(_currentSource, "kuwo", StringComparison.OrdinalIgnoreCase) && _currentDurationMs > 30_000
                ? _currentDurationMs
                : null;
            _fetchHadKnownDuration = knownDurationMs.HasValue;
            _fetchKnownDurationMs = knownDurationMs ?? 0;
        }

        TriggerLyricFetch(trackKey, title, author, forceRefresh: true, knownDurationMs: knownDurationMs);
    }

    public Task<bool> ExecuteMediaControlAsync(MediaControlAction action)
    {
        var ctrl = _activeControlProvider;
        if (_disposed || ctrl is null)
        {
            return Task.FromResult(false);
        }
        return ctrl.ExecuteControlAsync(action);
    }

    public async Task<bool> SeekPlaybackAsync(int positionMs)
    {
        var ctrl = _activeControlProvider;
        if (_disposed || ctrl is null)
        {
            return false;
        }

        int targetMs = Math.Max(0, positionMs);
        lock (_stateLock)
        {
            if (!_hasSong) return false;
            if (_currentDurationMs > 0)
            {
                targetMs = Math.Clamp(targetMs, 0, _currentDurationMs);
            }
        }

        bool ok = await ctrl.SeekAsync(targetMs).ConfigureAwait(false);
        if (ok && !_disposed)
        {
            SeekLocalPositionMs(targetMs);
        }
        return ok;
    }

    public bool TryFocusPlayerWindow()
    {
        var ctrl = _activeControlProvider;
        if (_disposed || ctrl is null)
        {
            return false;
        }
        return ctrl.TryFocusPlayerWindow();
    }

    public Task<IReadOnlyList<SmtcSessionSnapshot>> GetDetectedSmtcSessionsAsync(CancellationToken ct = default)
    {
        var comp = _activeCompositeProvider;
        if (_disposed || comp is null)
        {
            return Task.FromResult<IReadOnlyList<SmtcSessionSnapshot>>(Array.Empty<SmtcSessionSnapshot>());
        }
        return comp.GetDetectedSmtcSessionsSnapshotAsync(ct);
    }

    private void PollLoop()
    {
        using var provider = _providerFactory();
        var controlProvider = provider as IMediaControlProvider;
        _activeControlProvider = controlProvider;
        _activeCompositeProvider = provider as CompositeMusicProvider;
        long lastClockBroadcastTick = 0;

        try
        {
            while (_running && !_disposed)
            {
                try
                {
                    bool immediateBroadcast = false;
                    bool trackOrSourceChanged = false;
                    if (provider.TryPoll(out var snapshot))
                    {
                        immediateBroadcast = ProcessSnapshot(snapshot, out trackOrSourceChanged);
                    }

                    SyncCapabilities(controlProvider, forcePublish: trackOrSourceChanged);

                    long now = Environment.TickCount64;
                    if (immediateBroadcast)
                    {
                        lastClockBroadcastTick = now;
                    }
                    else if (now - lastClockBroadcastTick >= ClockBroadcastIntervalMs)
                    {
                        lastClockBroadcastTick = now;
                        PublishPlaybackClock();
                    }
                }
                catch { }

                Thread.Sleep(PollIntervalMs);
            }
        }
        finally
        {
            _activeControlProvider = null;
            _activeCompositeProvider = null;
        }
    }

    private void SyncCapabilities(IMediaControlProvider? controlProvider, bool forcePublish)
    {
        var next = controlProvider is not null
            ? controlProvider.GetCapabilities()
            : new MediaControlCapabilities(false, false, false, false, false, false, "");

        bool shouldPublish = false;
        lock (_stateLock)
        {
            if (forcePublish || !Equals(next, _currentCapabilities))
            {
                _currentCapabilities = next;
                shouldPublish = true;
            }
        }

        if (shouldPublish)
        {
            _ipc.Publish("music:capabilities", next, sticky: true);
        }
    }

    private bool ProcessSnapshot(PlaybackSnapshot snap, out bool trackOrSourceChanged)
    {
        bool trackChanged = false;
        bool sourceChanged = false;
        bool trackMetaUpdated = false;
        bool pauseChanged = false;
        bool positionSynced = false;
        string? fetchKey = null;
        string? fetchTitle = null;
        string? fetchAuthor = null;
        int? fetchKnownDurationMs = null;

        string snapSource = string.IsNullOrWhiteSpace(snap.SourceId) ? "kuwo" : snap.SourceId;

        lock (_stateLock)
        {
            if (!snap.HasSong)
            {
                if (_hasSong)
                {
                    _consecutiveNoSongPolls++;
                    if (_consecutiveNoSongPolls >= NoSongDebounceTicks)
                    {
                        _hasSong = false;
                        _consecutiveNoSongPolls = 0;
                        _isPaused = true;
                        _currentTitle = "";
                        _currentAuthor = "";
                        _currentAlbum = "";
                        _currentCoverUrl = "";
                        _currentSource = snapSource;
                        _currentDurationMs = 0;
                        _songOffsetMs = 0;
                        _currentTrackKey = "";
                        _fetchHadKnownDuration = false;
                        _fetchKnownDurationMs = 0;
                        _loadedLyricsDurationMs = 0;
                        _durationRefetchAttempted = false;
                        _accumulatedMs = 0;
                        _pausedSinceTickMs = 0;
                        _playStopwatch.Reset();
                        _currentLyrics = new LyricDocument(false, false, "none", Array.Empty<LyricLine>(), _configStore.Current.Lyric.NoLyricText);
                        trackChanged = true;
                    }
                }
            }
            else
            {
                _consecutiveNoSongPolls = 0;
                string newKey = $"{snap.Title}|{snap.Author}";
                if (!string.Equals(newKey, _currentTrackKey, StringComparison.Ordinal))
                {
                    _hasSong = true;
                    _currentTrackKey = newKey;
                    _currentTitle = snap.Title;
                    _currentAuthor = snap.Author;
                    _currentAlbum = snap.Album ?? "";
                    _currentCoverUrl = snap.LocalCoverUrl ?? "";
                    _currentSource = snapSource;
                    _currentDurationMs = snap.ReportedDurationMs ?? 0;
                    _songOffsetMs = 0;
                    _accumulatedMs = Math.Max(0, snap.ReportedPositionMs ?? 0);
                    _pausedSinceTickMs = 0;
                    _isPaused = snap.IsPaused;

                    if (_isPaused) _playStopwatch.Reset();
                    else _playStopwatch.Restart();

                    _currentLyrics = new LyricDocument(false, false, "loading", Array.Empty<LyricLine>(), "正在搜索歌词...");
                    trackChanged = true;
                    fetchKey = newKey;
                    fetchTitle = snap.Title;
                    fetchAuthor = snap.Author;
                    fetchKnownDurationMs = snap.ReportedDurationMs is > 30_000 ? snap.ReportedDurationMs : null;
                    _fetchHadKnownDuration = fetchKnownDurationMs.HasValue;
                    _fetchKnownDurationMs = fetchKnownDurationMs ?? 0;
                    _loadedLyricsDurationMs = 0;
                    _durationRefetchAttempted = false;
                }
                else
                {
                    if (!string.Equals(_currentSource, snapSource, StringComparison.Ordinal))
                    {
                        _currentSource = snapSource;
                        sourceChanged = true;
                        trackMetaUpdated = true;
                    }

                    if (string.IsNullOrEmpty(_currentAlbum) && !string.IsNullOrWhiteSpace(snap.Album))
                    {
                        _currentAlbum = snap.Album;
                        trackMetaUpdated = true;
                    }

                    if (!string.IsNullOrWhiteSpace(snap.LocalCoverUrl) &&
                        !string.Equals(_currentCoverUrl, snap.LocalCoverUrl, StringComparison.Ordinal) &&
                        (string.IsNullOrEmpty(_currentCoverUrl) || !string.Equals(snapSource, "kuwo", StringComparison.OrdinalIgnoreCase)))
                    {
                        _currentCoverUrl = snap.LocalCoverUrl;
                        trackMetaUpdated = true;
                    }

                    if (snap.ReportedDurationMs is > 0 && _currentDurationMs != snap.ReportedDurationMs.Value)
                    {
                        _currentDurationMs = snap.ReportedDurationMs.Value;
                        trackMetaUpdated = true;
                        positionSynced = true;
                    }

                    // Guard against SMTC reporting track title before TimelineProperties duration arrives:
                    // once a valid duration (> 30s) arrives for the same song, trigger a single supplementary
                    // fetch if the initial fetch lacked a known duration or shifted significantly.
                    if (snap.ReportedDurationMs is > 30_000 && !_durationRefetchAttempted)
                    {
                        int reportedDur = snap.ReportedDurationMs.Value;
                        bool loadedLyricsMismatch = _loadedLyricsDurationMs > 0 &&
                                                    Math.Abs(_loadedLyricsDurationMs - reportedDur) > 6_000;
                        bool loadedLyricsAligned = _loadedLyricsDurationMs > 0 &&
                                                   Math.Abs(_loadedLyricsDurationMs - reportedDur) <= 6_000;
                        bool fetchDurationShifted = _fetchHadKnownDuration &&
                                                    _fetchKnownDurationMs > 0 &&
                                                    Math.Abs(_fetchKnownDurationMs - reportedDur) > 6_000;

                        if (!_fetchHadKnownDuration)
                        {
                            _durationRefetchAttempted = true;
                            _fetchHadKnownDuration = true;
                            _fetchKnownDurationMs = reportedDur;

                            if (!loadedLyricsAligned)
                            {
                                fetchKey = _currentTrackKey;
                                fetchTitle = _currentTitle;
                                fetchAuthor = _currentAuthor;
                                fetchKnownDurationMs = reportedDur;
                            }
                        }
                        else if (fetchDurationShifted || (loadedLyricsMismatch && Math.Abs(_fetchKnownDurationMs - reportedDur) > 5_000))
                        {
                            _durationRefetchAttempted = true;
                            _fetchKnownDurationMs = reportedDur;
                            fetchKey = _currentTrackKey;
                            fetchTitle = _currentTitle;
                            fetchAuthor = _currentAuthor;
                            fetchKnownDurationMs = reportedDur;
                        }
                    }

                    if (snap.ResetClockToZero)
                    {
                        _accumulatedMs = 0;
                        _playStopwatch.Reset();
                        _pausedSinceTickMs = 0;
                        _isPaused = true;
                        pauseChanged = true;
                    }
                    else if (snap.IsPaused != _isPaused)
                    {
                        if (snap.IsPaused)
                        {
                            if (snap.ReportedPositionMs.HasValue)
                            {
                                _accumulatedMs = Math.Max(0, snap.ReportedPositionMs.Value);
                            }
                            else
                            {
                                long rollbackMs = Math.Clamp(snap.PauseRollbackMs, 0, 2500);
                                _accumulatedMs = Math.Max(0, _accumulatedMs + _playStopwatch.ElapsedMilliseconds - rollbackMs);
                            }
                            _playStopwatch.Reset();
                            _pausedSinceTickMs = Environment.TickCount64;
                        }
                        else
                        {
                            long pausedDurationMs = _pausedSinceTickMs > 0
                                ? Environment.TickCount64 - _pausedSinceTickMs
                                : 0;
                            _pausedSinceTickMs = 0;

                            if (snap.ReportedPositionMs.HasValue)
                            {
                                _accumulatedMs = Math.Max(0, snap.ReportedPositionMs.Value);
                            }
                            else if (_currentDurationMs > 15_000 &&
                                     _accumulatedMs >= _currentDurationMs - 8_000 &&
                                     pausedDurationMs >= 1_000)
                            {
                                // Support single-track repeat ONLY when near track end (>= duration - 8s)
                                // AND a genuine pause/silence interruption lasted >= 1s before resuming.
                                _accumulatedMs = 0;
                            }

                            _playStopwatch.Restart();
                        }
                        _isPaused = snap.IsPaused;
                        pauseChanged = true;
                    }

                    // Real-time seekbar drag / mid-song startup sync when provider reports exact position (e.g. Spotify SMTC)
                    if (snap.ReportedPositionMs.HasValue)
                    {
                        long localPos = _accumulatedMs + (_isPaused ? 0 : _playStopwatch.ElapsedMilliseconds);
                        long reportedPos = Math.Max(0, snap.ReportedPositionMs.Value);
                        if (Math.Abs(localPos - reportedPos) > 1200)
                        {
                            _accumulatedMs = reportedPos;
                            if (!_isPaused) _playStopwatch.Restart();
                            else _playStopwatch.Reset();
                            positionSynced = true;
                        }
                    }
                }
            }

            if (trackChanged)
            {
                PublishTrackLocked();
                PublishLyricsLocked();
            }
            else if (trackMetaUpdated)
            {
                PublishTrackLocked();
            }
        }

        if (trackChanged || pauseChanged || positionSynced)
        {
            PublishPlaybackClock();
        }

        if (trackChanged || pauseChanged || trackMetaUpdated)
        {
            StateSummaryChanged?.Invoke();
        }

        if (fetchKey is not null && fetchTitle is not null && fetchAuthor is not null)
        {
            TriggerLyricFetch(fetchKey, fetchTitle, fetchAuthor, forceRefresh: false, knownDurationMs: fetchKnownDurationMs);
        }

        trackOrSourceChanged = trackChanged || sourceChanged;
        return trackChanged || pauseChanged || positionSynced;
    }

    private void TriggerLyricFetch(
        string trackKey,
        string title,
        string author,
        bool forceRefresh,
        int? knownDurationMs = null)
    {
        CancellationTokenSource nextCts;
        lock (_stateLock)
        {
            try { _fetchCts?.Cancel(); } catch { }
            try { _fetchCts?.Dispose(); } catch { }
            nextCts = new CancellationTokenSource();
            _fetchCts = nextCts;
        }

        _ = Task.Run(async () =>
        {
            string? coverDownloadStartedForUrl = null;

            void TriggerCoverCacheIfNeeded(string remoteCoverUrl)
            {
                if (string.IsNullOrWhiteSpace(remoteCoverUrl) || nextCts.Token.IsCancellationRequested)
                    return;

                string? immediateLocal = _coverCache.TryGetCachedUrl(remoteCoverUrl);
                bool shouldStartAsync = false;

                lock (_stateLock)
                {
                    if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
                        return;

                    if (!string.IsNullOrEmpty(immediateLocal))
                    {
                        if (!string.Equals(_currentCoverUrl, immediateLocal, StringComparison.Ordinal))
                        {
                            _currentCoverUrl = immediateLocal;
                            PublishTrackLocked();
                        }
                        return;
                    }

                    if (!string.IsNullOrEmpty(_currentCoverUrl) ||
                        string.Equals(coverDownloadStartedForUrl, remoteCoverUrl, StringComparison.Ordinal))
                    {
                        return;
                    }

                    coverDownloadStartedForUrl = remoteCoverUrl;
                    shouldStartAsync = true;
                }

                if (!shouldStartAsync) return;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        string cachedUrl = await _coverCache.EnsureCachedAsync(remoteCoverUrl, nextCts.Token);
                        if (string.IsNullOrEmpty(cachedUrl) || nextCts.Token.IsCancellationRequested)
                            return;

                        lock (_stateLock)
                        {
                            if (string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal) &&
                                string.IsNullOrEmpty(_currentCoverUrl))
                            {
                                _currentCoverUrl = cachedUrl;
                                PublishTrackLocked();
                            }
                        }
                    }
                    catch { }
                });
            }

            void HandleEarlyMeta(TrackEarlyMeta early)
            {
                if (nextCts.Token.IsCancellationRequested) return;

                bool trackUpdated = false;
                bool durationUpdated = false;

                lock (_stateLock)
                {
                    if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
                        return;

                    if (string.IsNullOrEmpty(_currentAlbum) && !string.IsNullOrWhiteSpace(early.Album))
                    {
                        _currentAlbum = early.Album;
                        trackUpdated = true;
                    }

                    if (_currentDurationMs <= 0 && early.DurationMs > 0)
                    {
                        _currentDurationMs = early.DurationMs;
                        trackUpdated = true;
                        durationUpdated = true;
                    }

                    if (trackUpdated)
                    {
                        PublishTrackLocked();
                    }
                }

                if (durationUpdated)
                {
                    PublishPlaybackClock();
                }

                if (!string.IsNullOrWhiteSpace(early.CoverUrl))
                {
                    TriggerCoverCacheIfNeeded(early.CoverUrl);
                }
            }

            try
            {
                var entry = await _lyricService.GetLyricsAsync(
                    title,
                    author,
                    forceRefresh,
                    nextCts.Token,
                    HandleEarlyMeta,
                    knownDurationMs);
                if (nextCts.Token.IsCancellationRequested) return;

                // Resolve local cover cache hit immediately without delaying lyrics
                string remoteCoverUrl = entry.CoverUrl ?? "";
                string? localCoverUrl = _coverCache.TryGetCachedUrl(remoteCoverUrl);

                bool applied = false;
                lock (_stateLock)
                {
                    if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
                        return;

                    if (string.IsNullOrEmpty(_currentAlbum) && !string.IsNullOrWhiteSpace(entry.Album))
                        _currentAlbum = entry.Album;
                    if (string.IsNullOrEmpty(_currentCoverUrl) && !string.IsNullOrEmpty(localCoverUrl))
                        _currentCoverUrl = localCoverUrl;
                    if (_currentDurationMs <= 0 && entry.DurationMs > 0)
                        _currentDurationMs = entry.DurationMs;

                    _loadedLyricsDurationMs = entry.DurationMs;
                    _songOffsetMs = entry.OffsetMs;
                    _currentLyrics = new LyricDocument(
                        HasLyrics: entry.HasLyrics,
                        IsVerbatim: entry.IsVerbatim,
                        Source: entry.Source,
                        Lines: entry.Lines,
                        NoLyricText: _configStore.Current.Lyric.NoLyricText);

                    PublishTrackLocked();
                    PublishLyricsLocked();
                    applied = true;
                }

                if (applied)
                {
                    PublishPlaybackClock();
                    StateSummaryChanged?.Invoke();

                    if (!string.IsNullOrWhiteSpace(remoteCoverUrl))
                    {
                        TriggerCoverCacheIfNeeded(remoteCoverUrl);
                    }
                }
            }
            catch { }
        });
    }

    private void PublishTrackLocked()
    {
        var track = new TrackInfo(
            HasSong: _hasSong,
            Title: _currentTitle,
            Author: _currentAuthor,
            Album: _currentAlbum,
            CoverUrl: _currentCoverUrl,
            DurationMs: _currentDurationMs,
            Source: _currentSource);
        _ipc.Publish("music:track", track, sticky: true);
    }

    private void PublishLyricsLocked()
    {
        _ipc.Publish("music:lyrics", _currentLyrics, sticky: true);
    }

    private void PublishCapabilitiesLocked()
    {
        _ipc.Publish("music:capabilities", _currentCapabilities, sticky: true);
    }

    private void PublishPlaybackClock()
    {
        PlaybackClockPayload payload;
        lock (_stateLock)
        {
            long pos = _hasSong
                ? _accumulatedMs + (_isPaused ? 0 : _playStopwatch.ElapsedMilliseconds)
                : 0;
            int totalOffset = _songOffsetMs + _configStore.Current.Lyric.GlobalOffsetMs;
            payload = new PlaybackClockPayload(
                IsPaused: _isPaused,
                PositionMs: (int)Math.Clamp(pos, 0, int.MaxValue),
                TimestampMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                OffsetMs: totalOffset,
                DurationMs: _currentDurationMs,
                SongOffsetMs: _songOffsetMs);
        }

        _ipc.Publish("music:playback", payload, sticky: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _fetchCts?.Cancel(); } catch { }
        try { _fetchCts?.Dispose(); } catch { }
        try { _pollThread?.Join(800); } catch { }
    }
}
