using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AwaDesk.Music;

/// <summary>
/// Windows SMTC (GlobalSystemMediaTransportControls) driver dedicated to Spotify Desktop / Store app.
/// Strictly matches only Spotify sessions (never Chrome/Edge/WeChat video sessions), updates cached state
/// via WinRT events with timeout-protected async reads, and serves TryPoll() lock-fast without blocking.
/// </summary>
public sealed class SmtcMusicProvider : IMusicProvider
{
    private const long ManagerRetryIntervalMs = 5000;
    private const long SessionRescanIntervalMs = 2000;
    private const int MediaPropsTimeoutMs = 1500;
    private const int ThumbnailTimeoutMs = 800;

    private readonly string _coversDir;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _sessionLock = new();
    private readonly object _stateLock = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _initInProgress;
    private int _mediaRefreshSeq;
    private long _lastInitAttemptTickMs;
    private long _lastRescanTickMs;
    private bool _disposed;

    // Event-updated memory snapshot read by TryPoll() without blocking
    private bool _hasSession;
    private string _title = "";
    private string _artist = "";
    private string _album = "";
    private string _localCoverUrl = "";
    private string _trackKey = "";
    private bool _isPaused = true;
    private bool _hasTimeline;
    private double _timelineBasePosMs;
    private int _timelineEndMs;
    private DateTimeOffset _timelineLastUpdatedUtc;

    public string Id => "spotify";

    public SmtcMusicProvider(string? coversDirectory = null)
    {
        _coversDir = string.IsNullOrWhiteSpace(coversDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AwaDesk",
                "cache",
                "covers")
            : coversDirectory;

        TryStartManagerInit();
    }

    public bool TryPoll(out PlaybackSnapshot snapshot)
    {
        snapshot = new PlaybackSnapshot(false, "", "", true, SourceId: Id);
        if (_disposed) return false;

        long now = Environment.TickCount64;

        if (_manager is null)
        {
            if (_lastInitAttemptTickMs == 0 || (now - _lastInitAttemptTickMs) >= ManagerRetryIntervalMs)
            {
                TryStartManagerInit();
            }
            return true;
        }

        // Low-frequency safety check (every 2s) in case an SMTC session/timeline event was missed
        if (now - _lastRescanTickMs >= SessionRescanIntervalMs)
        {
            _lastRescanTickMs = now;
            if (!_hasSession)
            {
                RefreshSessionBinding();
            }
            else
            {
                GlobalSystemMediaTransportControlsSession? currentSession;
                lock (_sessionLock) { currentSession = _session; }
                if (currentSession is not null)
                {
                    ReadPlaybackAndTimelineSync(currentSession);
                }
            }
        }

        lock (_stateLock)
        {
            if (!_hasSession || string.IsNullOrWhiteSpace(_title))
            {
                return true;
            }

            int? reportedPosMs = null;
            if (_hasTimeline)
            {
                double rawPos = _timelineBasePosMs;
                if (!_isPaused && _timelineLastUpdatedUtc.Year >= 2000)
                {
                    double elapsedMs = (DateTimeOffset.UtcNow - _timelineLastUpdatedUtc).TotalMilliseconds;
                    if (elapsedMs > 0)
                    {
                        rawPos += elapsedMs;
                    }
                }

                if (_timelineEndMs > 0)
                {
                    rawPos = Math.Clamp(rawPos, 0.0, _timelineEndMs);
                }
                else
                {
                    rawPos = Math.Max(0.0, rawPos);
                }

                reportedPosMs = (int)Math.Round(rawPos);
            }

            snapshot = new PlaybackSnapshot(
                HasSong: true,
                Title: _title,
                Author: _artist,
                IsPaused: _isPaused,
                ReportedPositionMs: reportedPosMs,
                ReportedDurationMs: _timelineEndMs > 0 ? _timelineEndMs : null,
                Album: string.IsNullOrWhiteSpace(_album) ? null : _album,
                LocalCoverUrl: string.IsNullOrWhiteSpace(_localCoverUrl) ? null : _localCoverUrl,
                SourceId: Id);
            return true;
        }
    }

    private void TryStartManagerInit()
    {
        if (_disposed || _manager is not null) return;
        if (Interlocked.CompareExchange(ref _initInProgress, 1, 0) != 0) return;

        _lastInitAttemptTickMs = Environment.TickCount64;
        _ = Task.Run(InitManagerAsync);
    }

    private async Task InitManagerAsync()
    {
        try
        {
            var (ok, mgr) = await WaitWithTimeoutAsync(
                GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(),
                3000,
                _disposeCts.Token).ConfigureAwait(false);

            if (!ok || mgr is null || _disposed) return;

            lock (_sessionLock)
            {
                if (_disposed) return;
                _manager = mgr;
                _manager.SessionsChanged += OnSessionsChanged;
                _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            }

            RefreshSessionBinding();
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _initInProgress, 0);
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (_disposed) return;
        RefreshSessionBinding();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed) return;
        RefreshSessionBinding();
    }

    private void RefreshSessionBinding()
    {
        if (_disposed) return;

        GlobalSystemMediaTransportControlsSession? matched = null;
        try
        {
            GlobalSystemMediaTransportControlsSessionManager? mgr;
            lock (_sessionLock) { mgr = _manager; }
            if (mgr is null) return;

            var sessions = mgr.GetSessions();
            if (sessions is not null)
            {
                foreach (var s in sessions)
                {
                    if (s is null || !IsSpotifySession(s)) continue;

                    if (matched is null)
                    {
                        matched = s;
                    }

                    try
                    {
                        var pb = s.GetPlaybackInfo();
                        if (pb is not null &&
                            pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            matched = s;
                            break;
                        }
                    }
                    catch { }
                }
            }
        }
        catch
        {
            return;
        }

        bool changed = false;
        lock (_sessionLock)
        {
            if (_disposed) return;

            if (!ReferenceEquals(_session, matched))
            {
                DetachSessionLocked();
                if (matched is not null)
                {
                    _session = matched;
                    _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                    _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                    _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                }
                changed = true;
            }
        }

        if (matched is null)
        {
            ClearCachedState();
            return;
        }

        if (changed)
        {
            lock (_stateLock)
            {
                _hasSession = true;
            }
            ReadPlaybackAndTimelineSync(matched);
            TriggerMediaPropertiesRefresh(matched);
        }
    }

    private void DetachSessionLocked()
    {
        if (_session is null) return;
        try { _session.MediaPropertiesChanged -= OnMediaPropertiesChanged; } catch { }
        try { _session.PlaybackInfoChanged -= OnPlaybackInfoChanged; } catch { }
        try { _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged; } catch { }
        _session = null;
    }

    private void ClearCachedState()
    {
        lock (_stateLock)
        {
            _hasSession = false;
            _title = "";
            _artist = "";
            _album = "";
            _localCoverUrl = "";
            _trackKey = "";
            _isPaused = true;
            _hasTimeline = false;
            _timelineBasePosMs = 0;
            _timelineEndMs = 0;
            _timelineLastUpdatedUtc = default;
        }
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed) return;
        ReadPlaybackAndTimelineSync(sender);
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (_disposed) return;
        ReadTimelineSync(sender);
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (_disposed) return;
        TriggerMediaPropertiesRefresh(sender);
    }

    private void ReadPlaybackAndTimelineSync(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var pb = session.GetPlaybackInfo();
            if (pb is not null)
            {
                bool isPaused = pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                lock (_stateLock)
                {
                    _hasSession = true;
                    _isPaused = isPaused;
                }
            }
        }
        catch { }

        ReadTimelineSync(session);
    }

    private void ReadTimelineSync(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var tl = session.GetTimelineProperties();
            if (tl is null) return;

            double posMs = Math.Max(0.0, tl.Position.TotalMilliseconds);
            int endMs = tl.EndTime.TotalMilliseconds > 0
                ? (int)Math.Min(int.MaxValue, Math.Round(tl.EndTime.TotalMilliseconds))
                : 0;
            DateTimeOffset updatedUtc = tl.LastUpdatedTime.Year >= 2000
                ? tl.LastUpdatedTime.ToUniversalTime()
                : DateTimeOffset.UtcNow;

            lock (_stateLock)
            {
                _hasSession = true;
                _timelineBasePosMs = posMs;
                _timelineEndMs = endMs;
                _timelineLastUpdatedUtc = updatedUtc;
                _hasTimeline = endMs > 0 || posMs > 0;
            }
        }
        catch { }
    }

    private void TriggerMediaPropertiesRefresh(GlobalSystemMediaTransportControlsSession session)
    {
        if (_disposed) return;
        int seq = Interlocked.Increment(ref _mediaRefreshSeq);
        _ = Task.Run(() => RefreshMediaPropertiesAsync(session, seq));
    }

    private async Task RefreshMediaPropertiesAsync(GlobalSystemMediaTransportControlsSession session, int seq)
    {
        try
        {
            var (ok, props) = await WaitWithTimeoutAsync(
                session.TryGetMediaPropertiesAsync().AsTask(),
                MediaPropsTimeoutMs,
                _disposeCts.Token).ConfigureAwait(false);

            if (!ok || props is null || _disposed) return;

            // Drop stale out-of-order async completion
            if (seq != Volatile.Read(ref _mediaRefreshSeq)) return;

            string title = (props.Title ?? "").Trim();
            string artist = (props.Artist ?? "").Trim();
            string album = (props.AlbumTitle ?? "").Trim();
            string newKey = $"{title}|{artist}";

            string prevKey;
            int prevEndMs;
            string existingCover;
            lock (_stateLock)
            {
                prevKey = _trackKey;
                prevEndMs = _timelineEndMs;
                existingCover = _localCoverUrl;
            }

            bool trackChanged = !string.Equals(newKey, prevKey, StringComparison.Ordinal);

            // Cache SMTC thumbnail immediately on track change (or if cover not yet populated)
            string? localCoverUrl = trackChanged ? null : existingCover;
            if (!string.IsNullOrWhiteSpace(title) &&
                props.Thumbnail is not null &&
                (trackChanged || string.IsNullOrWhiteSpace(existingCover)))
            {
                string? saved = await TryCacheThumbnailAsync(props.Thumbnail, _disposeCts.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(saved))
                {
                    localCoverUrl = saved;
                }
            }

            if (_disposed || seq != Volatile.Read(ref _mediaRefreshSeq)) return;

            // Read fresh playback & timeline snapshot alongside the new metadata
            bool? freshIsPaused = null;
            double? freshPosMs = null;
            int freshEndMs = 0;
            DateTimeOffset freshUpdatedUtc = default;

            try
            {
                var pb = session.GetPlaybackInfo();
                if (pb is not null)
                {
                    freshIsPaused = pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }

                var tl = session.GetTimelineProperties();
                if (tl is not null)
                {
                    freshPosMs = Math.Max(0.0, tl.Position.TotalMilliseconds);
                    freshEndMs = tl.EndTime.TotalMilliseconds > 0
                        ? (int)Math.Min(int.MaxValue, Math.Round(tl.EndTime.TotalMilliseconds))
                        : 0;
                    freshUpdatedUtc = tl.LastUpdatedTime.Year >= 2000
                        ? tl.LastUpdatedTime.ToUniversalTime()
                        : DateTimeOffset.UtcNow;
                }
            }
            catch { }

            lock (_stateLock)
            {
                _hasSession = true;
                _title = title;
                _artist = artist;
                _album = album;
                _trackKey = newKey;
                if (trackChanged)
                {
                    _localCoverUrl = localCoverUrl ?? "";
                }
                else if (!string.IsNullOrWhiteSpace(localCoverUrl))
                {
                    _localCoverUrl = localCoverUrl;
                }

                if (freshIsPaused.HasValue)
                {
                    _isPaused = freshIsPaused.Value;
                }

                if (freshPosMs.HasValue)
                {
                    // Guard against stale end-of-previous-track timeline arriving slightly after MediaPropertiesChanged
                    bool looksLikePreviousTail =
                        trackChanged &&
                        !string.IsNullOrEmpty(prevKey) &&
                        prevEndMs > 10_000 &&
                        freshEndMs == prevEndMs &&
                        freshPosMs.Value >= prevEndMs - 3_000;

                    if (looksLikePreviousTail)
                    {
                        _timelineBasePosMs = 0;
                        _timelineEndMs = 0;
                        _timelineLastUpdatedUtc = DateTimeOffset.UtcNow;
                        _hasTimeline = false;
                    }
                    else
                    {
                        _timelineBasePosMs = freshPosMs.Value;
                        _timelineEndMs = freshEndMs;
                        _timelineLastUpdatedUtc = freshUpdatedUtc;
                        _hasTimeline = freshEndMs > 0 || freshPosMs.Value > 0;
                    }
                }
                else if (trackChanged)
                {
                    _timelineBasePosMs = 0;
                    _timelineEndMs = 0;
                    _hasTimeline = false;
                }
            }
        }
        catch { }
    }

    private async Task<string?> TryCacheThumbnailAsync(IRandomAccessStreamReference thumbRef, CancellationToken ct)
    {
        try
        {
            var (okOpen, stream) = await WaitWithTimeoutAsync(
                thumbRef.OpenReadAsync().AsTask(),
                ThumbnailTimeoutMs,
                ct).ConfigureAwait(false);

            if (!okOpen || stream is null) return null;

            using (stream)
            {
                if (stream.Size < 256 || stream.Size > 10 * 1024 * 1024)
                    return null;

                uint size = (uint)stream.Size;
                using var reader = new DataReader(stream.GetInputStreamAt(0));
                var (okLoad, loaded) = await WaitWithTimeoutAsync(
                    reader.LoadAsync(size).AsTask(),
                    ThumbnailTimeoutMs,
                    ct).ConfigureAwait(false);

                if (!okLoad || loaded < 256) return null;

                byte[] bytes = new byte[loaded];
                reader.ReadBytes(bytes);

                byte[] hashBytes = SHA256.HashData(bytes);
                string hash = Convert.ToHexString(hashBytes)[..24].ToLowerInvariant();
                string ext = DetectImageExtension(bytes);
                string fileName = $"smtc_{hash}{ext}";
                string targetPath = Path.Combine(_coversDir, fileName);

                Directory.CreateDirectory(_coversDir);
                if (!File.Exists(targetPath) || new FileInfo(targetPath).Length < 256)
                {
                    string tmpPath = targetPath + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                    await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
                    File.Move(tmpPath, targetPath, overwrite: true);
                }

                return $"https://{CoverCacheService.CacheVirtualHostName}/covers/{fileName}";
            }
        }
        catch
        {
            return null;
        }
    }

    private static string DetectImageExtension(byte[] data)
    {
        if (data.Length >= 4 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            return ".png";
        }

        if (data.Length >= 3 &&
            data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ".jpg";
        }

        if (data.Length >= 12 &&
            data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
        {
            return ".webp";
        }

        return ".jpg";
    }

    private static bool IsSpotifySession(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            string aumid = session.SourceAppUserModelId ?? "";
            return aumid.Contains("spotify", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(bool Ok, T? Value)> WaitWithTimeoutAsync<T>(
        Task<T> task,
        int timeoutMs,
        CancellationToken ct)
    {
        var delayTask = Task.Delay(timeoutMs, ct);
        var finished = await Task.WhenAny(task, delayTask).ConfigureAwait(false);
        if (finished == task)
        {
            return (true, await task.ConfigureAwait(false));
        }
        return (false, default);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }

        lock (_sessionLock)
        {
            DetachSessionLocked();
            if (_manager is not null)
            {
                try { _manager.SessionsChanged -= OnSessionsChanged; } catch { }
                try { _manager.CurrentSessionChanged -= OnCurrentSessionChanged; } catch { }
                _manager = null;
            }
        }

        try { _disposeCts.Dispose(); } catch { }
    }
}
