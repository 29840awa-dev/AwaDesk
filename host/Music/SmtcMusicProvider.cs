using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDesk.Windowing;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AwaDesk.Music;

/// <summary>
/// Windows SMTC (GlobalSystemMediaTransportControls) driver dedicated to Spotify Desktop / Store app.
/// Strictly matches only Spotify sessions (never Chrome/Edge/WeChat video sessions), updates cached state
/// via WinRT events with timeout-protected async reads, and serves TryPoll() lock-fast without blocking.
/// </summary>
public sealed class SmtcMusicProvider : IMusicProvider, IMediaControlProvider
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
    private bool _canPlayPause;
    private bool _canPrevious;
    private bool _canNext;
    private bool _canSeek;
    private bool _hasTimeline;
    private double _timelineBasePosMs;
    private int _timelineEndMs;
    private DateTimeOffset _timelineLastUpdatedUtc;
    private long _seekGuardUntilTickMs;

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
            _canPlayPause = false;
            _canPrevious = false;
            _canNext = false;
            _canSeek = false;
            _hasTimeline = false;
            _timelineBasePosMs = 0;
            _timelineEndMs = 0;
            _timelineLastUpdatedUtc = default;
            _seekGuardUntilTickMs = 0;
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
                var controls = pb.Controls;
                bool canPlayPause = controls is not null &&
                                    (controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled);
                bool canPrevious = controls is not null && controls.IsPreviousEnabled;
                bool canNext = controls is not null && controls.IsNextEnabled;
                bool canSeek = controls is not null && controls.IsPlaybackPositionEnabled;

                lock (_stateLock)
                {
                    _hasSession = true;
                    _isPaused = isPaused;
                    _canPlayPause = canPlayPause;
                    _canPrevious = canPrevious;
                    _canNext = canNext;
                    _canSeek = canSeek;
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
                if (Environment.TickCount64 < _seekGuardUntilTickMs)
                {
                    if (endMs > 0 && _timelineEndMs <= 0)
                    {
                        _timelineEndMs = endMs;
                    }
                    return;
                }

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
            bool isVideoPlayback = props.PlaybackType == MediaPlaybackType.Video;

            // Cache SMTC thumbnail on track change or when Spotify refreshes MediaProperties for the same track.
            // Reject MV/video frames (PlaybackType.Video, non-square aspect ratio, or letterboxed/pillarboxed video frames)
            // so MusicCoordinator gracefully falls back to 1:1 HD album covers from domestic metadata sources.
            string? localCoverUrl = trackChanged ? null : existingCover;
            if (!string.IsNullOrWhiteSpace(title) &&
                !isVideoPlayback &&
                props.Thumbnail is not null)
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
            bool? freshCanPlayPause = null;
            bool? freshCanPrevious = null;
            bool? freshCanNext = null;
            bool? freshCanSeek = null;
            double? freshPosMs = null;
            int freshEndMs = 0;
            DateTimeOffset freshUpdatedUtc = default;

            try
            {
                var pb = session.GetPlaybackInfo();
                if (pb is not null)
                {
                    freshIsPaused = pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    var controls = pb.Controls;
                    freshCanPlayPause = controls is not null &&
                                        (controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled);
                    freshCanPrevious = controls is not null && controls.IsPreviousEnabled;
                    freshCanNext = controls is not null && controls.IsNextEnabled;
                    freshCanSeek = controls is not null && controls.IsPlaybackPositionEnabled;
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
                    _seekGuardUntilTickMs = 0;
                }
                else if (!string.IsNullOrWhiteSpace(localCoverUrl))
                {
                    _localCoverUrl = localCoverUrl;
                }

                if (freshIsPaused.HasValue)
                {
                    _isPaused = freshIsPaused.Value;
                }
                if (freshCanPlayPause.HasValue)
                {
                    _canPlayPause = freshCanPlayPause.Value;
                }
                if (freshCanPrevious.HasValue)
                {
                    _canPrevious = freshCanPrevious.Value;
                }
                if (freshCanNext.HasValue)
                {
                    _canNext = freshCanNext.Value;
                }
                if (freshCanSeek.HasValue)
                {
                    _canSeek = freshCanSeek.Value;
                }

                if (freshPosMs.HasValue)
                {
                    if (!trackChanged && Environment.TickCount64 < _seekGuardUntilTickMs)
                    {
                        if (freshEndMs > 0 && _timelineEndMs <= 0)
                        {
                            _timelineEndMs = freshEndMs;
                        }
                    }
                    else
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

                // Reject MV/Canvas video frames (non-square aspect ratio or symmetric black-bar letterbox/pillarbox)
                if (!IsValidAlbumCoverImage(bytes))
                {
                    return null;
                }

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

    /// <summary>
    /// Validates that an SMTC thumbnail looks like a 1:1 static album cover rather than a Spotify MV / Canvas video frame:
    /// rejects tiny images, non-square aspect ratios (&gt;12% difference, e.g. 16:9 / 4:3 / 9:16),
    /// and square thumbnails containing symmetric pure-black letterbox or pillarbox bars around video content.
    /// </summary>
    internal static bool IsValidAlbumCoverImage(byte[] data)
    {
        if (data is null || data.Length < 256) return false;

        try
        {
            using var ms = new MemoryStream(data, writable: false);
            using var bmp = new Bitmap(ms);

            int w = bmp.Width;
            int h = bmp.Height;
            if (w < 48 || h < 48) return false;

            double aspectDiff = Math.Abs(w - h) / (double)Math.Max(w, h);
            if (aspectDiff > 0.12)
                return false;

            if (HasSymmetricBlackBars(bmp, horizontal: true) || HasSymmetricBlackBars(bmp, horizontal: false))
                return false;

            return true;
        }
        catch
        {
            // If System.Drawing cannot decode an uncommon format (e.g. WebP), do not block normal covers
            return true;
        }
    }

    private static bool HasSymmetricBlackBars(Bitmap bmp, bool horizontal)
    {
        int primary = horizontal ? bmp.Height : bmp.Width;
        int secondary = horizontal ? bmp.Width : bmp.Height;
        int minBar = (int)(primary * 0.14);
        int maxBar = (int)(primary * 0.30);
        if (minBar < 8 || maxBar <= minBar) return false;

        const int sampleCount = 24;
        int step = Math.Max(1, secondary / sampleCount);

        bool IsRowOrColPureBlack(int idx)
        {
            int total = 0;
            int dark = 0;
            for (int s = 0; s < secondary; s += step)
            {
                Color c = horizontal ? bmp.GetPixel(s, idx) : bmp.GetPixel(idx, s);
                total++;
                if (c.R <= 6 && c.G <= 6 && c.B <= 6)
                {
                    dark++;
                }
            }
            return total > 0 && (double)dark / total >= 0.96;
        }

        int leadingBar = 0;
        for (int i = 0; i <= maxBar; i++)
        {
            if (IsRowOrColPureBlack(i)) leadingBar++;
            else break;
        }
        if (leadingBar < minBar || leadingBar > maxBar) return false;

        int trailingBar = 0;
        for (int i = primary - 1; i >= primary - 1 - maxBar; i--)
        {
            if (IsRowOrColPureBlack(i)) trailingBar++;
            else break;
        }
        if (trailingBar < minBar || trailingBar > maxBar) return false;

        // Genuine letterboxed/pillarboxed video frames have symmetric bars on both sides
        if (Math.Abs(leadingBar - trailingBar) > Math.Max(4, (int)(primary * 0.025)))
            return false;

        // Verify the inner region actually has non-black visual content (avoid false positives on all-black covers)
        int innerStart = leadingBar + Math.Max(4, (int)(primary * 0.03));
        int innerEnd = primary - trailingBar - Math.Max(4, (int)(primary * 0.03));
        if (innerEnd <= innerStart) return false;

        int innerStepP = Math.Max(1, (innerEnd - innerStart) / 12);
        int innerTotal = 0;
        int innerNonBlack = 0;
        double lumaSum = 0;

        for (int p = innerStart; p < innerEnd; p += innerStepP)
        {
            for (int s = 0; s < secondary; s += step)
            {
                Color c = horizontal ? bmp.GetPixel(s, p) : bmp.GetPixel(p, s);
                double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                lumaSum += luma;
                innerTotal++;
                if (luma >= 14.0) innerNonBlack++;
            }
        }

        if (innerTotal == 0) return false;
        double avgLuma = lumaSum / innerTotal;
        double nonBlackRatio = (double)innerNonBlack / innerTotal;

        return avgLuma >= 18.0 && nonBlackRatio >= 0.40;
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

    public MediaControlCapabilities GetCapabilities()
    {
        if (_disposed)
        {
            return new MediaControlCapabilities(false, false, false, false, false, false, Id);
        }

        lock (_stateLock)
        {
            if (!_hasSession)
            {
                return new MediaControlCapabilities(false, false, false, false, false, false, Id);
            }

            bool canControl = _canPlayPause || _canPrevious || _canNext;
            bool canSeek = _canSeek && _timelineEndMs > 0;
            return new MediaControlCapabilities(
                CanControl: canControl,
                CanPlayPause: _canPlayPause,
                CanPrevious: _canPrevious,
                CanNext: _canNext,
                CanSeek: canSeek,
                CanFocusPlayer: true,
                ActiveSource: Id);
        }
    }

    public async Task<bool> ExecuteControlAsync(MediaControlAction action)
    {
        if (_disposed) return false;

        GlobalSystemMediaTransportControlsSession? session;
        lock (_sessionLock) { session = _session; }
        if (session is null) return false;

        bool isPausedSnapshot;
        lock (_stateLock) { isPausedSnapshot = _isPaused; }

        try
        {
            switch (action)
            {
                case MediaControlAction.TogglePlayPause:
                {
                    var (ok, res) = await WaitWithTimeoutAsync(
                        session.TryTogglePlayPauseAsync().AsTask(),
                        MediaPropsTimeoutMs,
                        _disposeCts.Token).ConfigureAwait(false);
                    if (ok && res) return true;

                    var fallbackTask = isPausedSnapshot
                        ? session.TryPlayAsync().AsTask()
                        : session.TryPauseAsync().AsTask();
                    var (okFb, resFb) = await WaitWithTimeoutAsync(
                        fallbackTask,
                        MediaPropsTimeoutMs,
                        _disposeCts.Token).ConfigureAwait(false);
                    return okFb && resFb;
                }
                case MediaControlAction.Previous:
                {
                    var (ok, res) = await WaitWithTimeoutAsync(
                        session.TrySkipPreviousAsync().AsTask(),
                        MediaPropsTimeoutMs,
                        _disposeCts.Token).ConfigureAwait(false);
                    return ok && res;
                }
                case MediaControlAction.Next:
                {
                    var (ok, res) = await WaitWithTimeoutAsync(
                        session.TrySkipNextAsync().AsTask(),
                        MediaPropsTimeoutMs,
                        _disposeCts.Token).ConfigureAwait(false);
                    return ok && res;
                }
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> SeekAsync(int positionMs)
    {
        if (_disposed) return false;

        GlobalSystemMediaTransportControlsSession? session;
        lock (_sessionLock) { session = _session; }
        if (session is null) return false;

        int endMs;
        bool canSeek;
        lock (_stateLock)
        {
            endMs = _timelineEndMs;
            canSeek = _canSeek;
        }

        if (!canSeek || endMs <= 0) return false;

        int clampedMs = Math.Clamp(positionMs, 0, endMs);
        long ticks = (long)clampedMs * 10_000L;

        try
        {
            var (ok, res) = await WaitWithTimeoutAsync(
                session.TryChangePlaybackPositionAsync(ticks).AsTask(),
                MediaPropsTimeoutMs,
                _disposeCts.Token).ConfigureAwait(false);

            if (!ok || !res) return false;

            lock (_stateLock)
            {
                _timelineBasePosMs = clampedMs;
                _timelineLastUpdatedUtc = DateTimeOffset.UtcNow;
                _hasTimeline = true;
                _seekGuardUntilTickMs = Environment.TickCount64 + 700;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryFocusPlayerWindow()
    {
        if (_disposed) return false;

        IntPtr targetHwnd = IntPtr.Zero;
        var pids = new HashSet<uint>();
        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcessesByName("Spotify");
            foreach (var p in procs)
            {
                try
                {
                    pids.Add((uint)p.Id);
                    if (targetHwnd == IntPtr.Zero)
                    {
                        IntPtr h = p.MainWindowHandle;
                        if (h != IntPtr.Zero && NativeMethods.IsWindow(h))
                        {
                            targetHwnd = h;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            foreach (var p in procs)
            {
                try { p.Dispose(); } catch { }
            }
        }

        if (targetHwnd == IntPtr.Zero && pids.Count > 0)
        {
            try
            {
                var sb = new StringBuilder(128);
                IntPtr fallbackHwnd = IntPtr.Zero;
                NativeMethods.EnumWindows((hWnd, _) =>
                {
                    NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                    if (!pids.Contains(pid)) return true;

                    sb.Clear();
                    int len = NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                    if (len > 0)
                    {
                        if (NativeMethods.IsWindowVisible(hWnd))
                        {
                            targetHwnd = hWnd;
                            return false;
                        }
                        if (fallbackHwnd == IntPtr.Zero)
                        {
                            fallbackHwnd = hWnd;
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                if (targetHwnd == IntPtr.Zero)
                {
                    targetHwnd = fallbackHwnd;
                }
            }
            catch { }
        }

        if (targetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(targetHwnd))
        {
            return false;
        }

        try
        {
            if (NativeMethods.IsIconic(targetHwnd) || !NativeMethods.IsWindowVisible(targetHwnd))
            {
                NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_RESTORE);
            }
            NativeMethods.SetForegroundWindow(targetHwnd);
            return true;
        }
        catch
        {
            return false;
        }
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
