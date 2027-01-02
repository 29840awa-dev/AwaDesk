using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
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
/// Universal Windows SMTC (GlobalSystemMediaTransportControls) music engine supporting mainstream
/// domestic and international desktop music players (NetEase Cloud Music, QQ Music, KuGou, Kuwo new,
/// Soda Music, Apple Music, LX Music, YesPlayMusic, MusicFree, Foobar2000, AIMP, MusicBee, TIDAL,
/// Spotify, etc.) plus optional non-video browser music sessions.
/// Updates cached state via WinRT events with timeout-protected async reads and serves TryPoll()
/// lock-fast without blocking.
/// </summary>
public sealed class SmtcMusicProvider : IMusicProvider, IMediaControlProvider
{
    private const long ManagerRetryIntervalMs = 5000;
    private const long SessionRescanIntervalMs = 2000;
    private const int MediaPropsTimeoutMs = 1500;
    private const int ThumbnailTimeoutMs = 800;

    private sealed record PlayerRule(
        string SourceId,
        string DisplayName,
        string[] Keywords,
        string[] ProcessNames,
        bool UseTokenMatch = false,
        bool IsBrowser = false);

    private sealed record CandidateSession(
        GlobalSystemMediaTransportControlsSession Session,
        string Aumid,
        string SourceId,
        string DisplayName,
        string[] ProcessNames,
        bool IsBrowser,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus Status,
        bool IsPlaying,
        bool IsBound,
        bool IsLastActive,
        bool IsSystemCurrent,
        bool HasKnownTitle);

    private static readonly PlayerRule[] NativeMusicRules =
    {
        new("spotify", "Spotify", new[] { "spotify" }, new[] { "Spotify" }),
        new("netease", "网易云音乐", new[] { "cloudmusic", "netease" }, new[] { "cloudmusic" }),
        new("qqmusic", "QQ 音乐", new[] { "qqmusic", "tencent.qqmusic" }, new[] { "QQMusic" }),
        new("kugou", "酷狗音乐", new[] { "kugou" }, new[] { "KuGou" }),
        new("kuwo_smtc", "酷我音乐", new[] { "kuwo", "kwmusic" }, new[] { "kwmusic", "KuwoMusic" }),
        new("sodamusic", "汽水音乐", new[] { "sodamusic", "qishui", "douyinmusic", "luna" }, new[] { "SodaMusic", "QishuiMusic" }),
        new("applemusic", "Apple Music", new[] { "applemusic", "appleinc.applemusic" }, new[] { "AppleMusic" }),
        new("lxmusic", "洛雪音乐", new[] { "lx-music", "lxmusic" }, new[] { "lx-music-desktop" }),
        new("yesplaymusic", "YesPlayMusic", new[] { "yesplaymusic" }, new[] { "YesPlayMusic" }),
        new("musicfree", "MusicFree", new[] { "musicfree" }, new[] { "MusicFree" }),
        new("foobar2000", "Foobar2000", new[] { "foobar2000" }, new[] { "foobar2000" }),
        new("aimp", "AIMP", new[] { "aimp" }, new[] { "AIMP" }),
        new("musicbee", "MusicBee", new[] { "musicbee" }, new[] { "MusicBee" }),
        new("tidal", "TIDAL", new[] { "tidal" }, new[] { "TIDAL" }),
        new("qobuz", "Qobuz", new[] { "qobuz" }, new[] { "Qobuz" }),
        new("ytmusic", "YouTube Music", new[] { "ytmdesktop", "youtube-music" }, new[] { "YouTube Music Desktop App", "ytmdesktop", "YouTube Music" }),
        new("cider", "Cider", new[] { "cider" }, new[] { "Cider" }),
        new("harmonoid", "Harmonoid", new[] { "harmonoid" }, new[] { "harmonoid" }),
        new("dopamine", "Dopamine", new[] { "dopamine" }, new[] { "Dopamine" }),
        new("hyplayer", "HyPlayer", new[] { "hyplayer" }, new[] { "HyPlayer" }),
        new("saltplayer", "Salt Player", new[] { "saltplayer" }, new[] { "SaltPlayer" }),
    };

    // Communication and pure video apps are strictly blocked (checked after NativeMusicRules so
    // qqmusic / douyinmusic are never affected).
    private static readonly string[] ExcludedNonMusicKeywords =
    {
        "wechat", "weixin", "wechatappex",
        "tencent.qq", "qq.exe", "\\qq", "tim.exe",
        "dingtalk", "feishu", "lark",
        "potplayer", "vlc", "mpv", "kmplayer", "mpc-hc", "mpc-be", "zunevideo",
        "bilibili", "iqiyi", "qiyi", "youku", "qqlive", "tencentvideo", "douyin",
        "discord", "msteams", "ms-teams", "telegram", "zoom"
    };

    private static readonly PlayerRule[] BrowserRules =
    {
        new("browser_chrome", "Chrome 网页音乐", new[] { "chrome" }, new[] { "chrome" }, IsBrowser: true),
        new("browser_edge", "Edge 网页音乐", new[] { "msedge", "microsoftedge", "edge" }, new[] { "msedge" }, UseTokenMatch: true, IsBrowser: true),
        new("browser_firefox", "Firefox 网页音乐", new[] { "firefox" }, new[] { "firefox" }, IsBrowser: true),
        new("browser_brave", "Brave 网页音乐", new[] { "brave" }, new[] { "brave" }, IsBrowser: true),
        new("browser_arc", "Arc 网页音乐", new[] { "thebrowsercompany", "arc" }, new[] { "Arc" }, UseTokenMatch: true, IsBrowser: true),
        new("browser_opera", "Opera 网页音乐", new[] { "opera" }, new[] { "opera" }, IsBrowser: true),
        new("browser_vivaldi", "Vivaldi 网页音乐", new[] { "vivaldi" }, new[] { "vivaldi" }, IsBrowser: true),
    };

    private readonly string _coversDir;
    private readonly Func<bool>? _allowBrowserSmtcGetter;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _sessionLock = new();
    private readonly object _stateLock = new();
    private readonly ConcurrentDictionary<string, string> _knownSessionTitles = new(StringComparer.OrdinalIgnoreCase);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _initInProgress;
    private int _mediaRefreshSeq;
    private long _lastInitAttemptTickMs;
    private long _lastRescanTickMs;
    private bool _lastAllowBrowserSmtc;
    private bool _disposed;

    // Event-updated memory snapshot read by TryPoll() without blocking
    private bool _hasSession;
    private string _activeSourceId = "smtc";
    private string _activeDisplayName = "";
    private string[] _activeProcessNames = Array.Empty<string>();
    private string _activeAumid = "";
    private string _lastActiveAumid = "";
    private bool _activeIsBrowser;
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

    public string Id => "smtc";

    public string CurrentSourceId
    {
        get
        {
            lock (_stateLock)
            {
                return _hasSession && !string.IsNullOrEmpty(_activeSourceId) ? _activeSourceId : Id;
            }
        }
    }

    public string CurrentDisplayName
    {
        get
        {
            lock (_stateLock)
            {
                return _hasSession ? _activeDisplayName : "";
            }
        }
    }

    public SmtcMusicProvider(string? coversDirectory = null, Func<bool>? allowBrowserSmtcGetter = null)
    {
        _coversDir = string.IsNullOrWhiteSpace(coversDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AwaDesk",
                "cache",
                "covers")
            : coversDirectory;
        _allowBrowserSmtcGetter = allowBrowserSmtcGetter;
        _lastAllowBrowserSmtc = allowBrowserSmtcGetter?.Invoke() ?? false;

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

        // React immediately when the user toggles AllowBrowserSmtc in Settings
        bool allowBrowser = GetAllowBrowserSmtc();
        if (allowBrowser != _lastAllowBrowserSmtc)
        {
            _lastAllowBrowserSmtc = allowBrowser;
            _lastRescanTickMs = now;
            RefreshSessionBinding();
        }
        // Low-frequency safety check (every 2s) in case an SMTC session/playback/timeline event was missed
        else if (now - _lastRescanTickMs >= SessionRescanIntervalMs)
        {
            _lastRescanTickMs = now;
            RefreshSessionBinding();

            GlobalSystemMediaTransportControlsSession? currentSession;
            lock (_sessionLock) { currentSession = _session; }
            if (currentSession is not null)
            {
                ReadPlaybackAndTimelineSync(currentSession);
            }
        }

        lock (_stateLock)
        {
            if (!_hasSession || string.IsNullOrWhiteSpace(_title))
            {
                return true;
            }

            int? reportedPosMs = null;
            int? reportedDurMs = null;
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

                if (_timelineEndMs > 1000)
                {
                    rawPos = Math.Clamp(rawPos, 0.0, _timelineEndMs);
                    reportedDurMs = _timelineEndMs;
                }
                else
                {
                    rawPos = Math.Max(0.0, rawPos);
                }

                reportedPosMs = (int)Math.Round(rawPos);
            }

            string sourceId = string.IsNullOrEmpty(_activeSourceId) ? Id : _activeSourceId;
            snapshot = new PlaybackSnapshot(
                HasSong: true,
                Title: _title,
                Author: _artist,
                IsPaused: _isPaused,
                ReportedPositionMs: reportedPosMs,
                ReportedDurationMs: reportedDurMs,
                Album: string.IsNullOrWhiteSpace(_album) ? null : _album,
                LocalCoverUrl: string.IsNullOrWhiteSpace(_localCoverUrl) ? null : _localCoverUrl,
                SourceId: sourceId);
            return true;
        }
    }

    private bool GetAllowBrowserSmtc()
    {
        try
        {
            return _allowBrowserSmtcGetter?.Invoke() ?? false;
        }
        catch
        {
            return false;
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

        bool allowBrowser = GetAllowBrowserSmtc();
        _lastAllowBrowserSmtc = allowBrowser;

        CandidateSession? best = null;
        string prevBoundAumid;
        string lastActiveAumid;
        GlobalSystemMediaTransportControlsSession? currentBoundSession;

        lock (_sessionLock)
        {
            currentBoundSession = _session;
        }
        lock (_stateLock)
        {
            prevBoundAumid = _activeAumid;
            lastActiveAumid = _lastActiveAumid;
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionManager? mgr;
            lock (_sessionLock) { mgr = _manager; }
            if (mgr is null) return;

            var sessions = mgr.GetSessions();
            if (sessions is null || sessions.Count == 0)
            {
                DetachAndClear();
                return;
            }

            GlobalSystemMediaTransportControlsSession? sysCurrent = null;
            string sysCurrentAumid = "";
            try
            {
                sysCurrent = mgr.GetCurrentSession();
                if (sysCurrent is not null)
                {
                    sysCurrentAumid = SafeGetAumid(sysCurrent);
                }
            }
            catch { }

            var candidates = new List<CandidateSession>(sessions.Count);
            foreach (var s in sessions)
            {
                if (s is null) continue;
                string aumid = SafeGetAumid(s);
                if (string.IsNullOrWhiteSpace(aumid)) continue;

                GlobalSystemMediaTransportControlsSessionPlaybackInfo? pb = null;
                try { pb = s.GetPlaybackInfo(); } catch { }

                MediaPlaybackType? pbType = pb?.PlaybackType;
                if (!TryIdentifyPlayer(
                        aumid,
                        allowBrowser,
                        pbType,
                        out string sourceId,
                        out string displayName,
                        out string[] processNames,
                        out bool isBrowser))
                {
                    continue;
                }

                var status = pb?.PlaybackStatus ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
                bool isPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                bool isBound = ReferenceEquals(s, currentBoundSession) ||
                               (!string.IsNullOrEmpty(prevBoundAumid) &&
                                string.Equals(aumid, prevBoundAumid, StringComparison.OrdinalIgnoreCase));
                bool isLastActive = !string.IsNullOrEmpty(lastActiveAumid) &&
                                    string.Equals(aumid, lastActiveAumid, StringComparison.OrdinalIgnoreCase);
                bool isSysCurrent = sysCurrent is not null &&
                                    (ReferenceEquals(s, sysCurrent) ||
                                     (!string.IsNullOrEmpty(sysCurrentAumid) &&
                                      string.Equals(aumid, sysCurrentAumid, StringComparison.OrdinalIgnoreCase)));
                bool hasKnownTitle = _knownSessionTitles.TryGetValue(aumid, out string? cachedTitle) &&
                                     !string.IsNullOrWhiteSpace(cachedTitle);

                candidates.Add(new CandidateSession(
                    Session: s,
                    Aumid: aumid,
                    SourceId: sourceId,
                    DisplayName: displayName,
                    ProcessNames: processNames,
                    IsBrowser: isBrowser,
                    Status: status,
                    IsPlaying: isPlaying,
                    IsBound: isBound,
                    IsLastActive: isLastActive,
                    IsSystemCurrent: isSysCurrent,
                    HasKnownTitle: hasKnownTitle));
            }

            if (candidates.Count > 0)
            {
                best = SelectBestCandidate(candidates);
            }
        }
        catch
        {
            return;
        }

        if (best is null)
        {
            DetachAndClear();
            return;
        }

        bool sessionChanged = false;
        bool playerChanged = !string.Equals(prevBoundAumid, best.Aumid, StringComparison.OrdinalIgnoreCase);

        lock (_sessionLock)
        {
            if (_disposed) return;

            if (!ReferenceEquals(_session, best.Session))
            {
                DetachSessionLocked();
                _session = best.Session;
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                sessionChanged = true;
            }
        }

        lock (_stateLock)
        {
            _hasSession = true;
            _activeSourceId = best.SourceId;
            _activeDisplayName = best.DisplayName;
            _activeProcessNames = best.ProcessNames;
            _activeAumid = best.Aumid;
            _activeIsBrowser = best.IsBrowser;
            if (best.IsPlaying || string.IsNullOrEmpty(_lastActiveAumid))
            {
                _lastActiveAumid = best.Aumid;
            }

            if (playerChanged)
            {
                _title = "";
                _artist = "";
                _album = "";
                _localCoverUrl = "";
                _trackKey = "";
                _isPaused = !best.IsPlaying;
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

        if (sessionChanged || playerChanged)
        {
            ReadPlaybackAndTimelineSync(best.Session);
            TriggerMediaPropertiesRefresh(best.Session);
        }
    }

    private static CandidateSession SelectBestCandidate(List<CandidateSession> candidates)
    {
        // Priority 1: Actively playing whitelisted sessions
        var playing = candidates.Where(c => c.IsPlaying).ToList();
        if (playing.Count > 0)
        {
            // If multiple players are playing simultaneously, prefer currently bound active session,
            // then system CurrentSession, then first playing session.
            return playing.FirstOrDefault(c => c.IsBound)
                ?? playing.FirstOrDefault(c => c.IsSystemCurrent)
                ?? playing[0];
        }

        // Priority 2: All whitelisted sessions are paused/stopped -> keep bound or last active session
        var retained = candidates.FirstOrDefault(c => c.IsBound)
                    ?? candidates.FirstOrDefault(c => c.IsLastActive);
        if (retained is not null)
        {
            return retained;
        }

        // Priority 3: First whitelisted session with known track info (preferring system CurrentSession & Paused)
        var withTitle = candidates.Where(c => c.HasKnownTitle).ToList();
        if (withTitle.Count > 0)
        {
            return withTitle.FirstOrDefault(c => c.IsSystemCurrent)
                ?? withTitle.FirstOrDefault(c => c.Status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                ?? withTitle[0];
        }

        // Priority 4: System CurrentSession, then Paused, then first whitelisted session
        return candidates.FirstOrDefault(c => c.IsSystemCurrent)
            ?? candidates.FirstOrDefault(c => c.Status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
            ?? candidates[0];
    }

    private void DetachAndClear()
    {
        lock (_sessionLock)
        {
            if (_disposed) return;
            DetachSessionLocked();
        }
        ClearCachedState();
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
            _activeSourceId = Id;
            _activeDisplayName = "";
            _activeProcessNames = Array.Empty<string>();
            _activeAumid = "";
            _activeIsBrowser = false;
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

    /// <summary>
    /// Returns a fast, read-only snapshot of all active Windows SMTC sessions for diagnostics in Settings UI.
    /// </summary>
    public IReadOnlyList<SmtcSessionSnapshot> GetDetectedSessionsSnapshot()
    {
        if (_disposed) return Array.Empty<SmtcSessionSnapshot>();

        GlobalSystemMediaTransportControlsSessionManager? mgr;
        lock (_sessionLock) { mgr = _manager; }
        if (mgr is null) return Array.Empty<SmtcSessionSnapshot>();

        bool allowBrowser = GetAllowBrowserSmtc();
        string activeAumid;
        string activeTitle;
        lock (_stateLock)
        {
            activeAumid = _activeAumid;
            activeTitle = _title;
        }

        var result = new List<SmtcSessionSnapshot>();
        try
        {
            var sessions = mgr.GetSessions();
            if (sessions is null) return result;

            foreach (var s in sessions)
            {
                if (s is null) continue;
                string aumid = SafeGetAumid(s);
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? pb = null;
                try { pb = s.GetPlaybackInfo(); } catch { }

                string status = pb?.PlaybackStatus.ToString() ?? "Unknown";
                bool recognized = TryIdentifyPlayer(
                    aumid,
                    allowBrowser,
                    pb?.PlaybackType,
                    out string sourceId,
                    out string displayName,
                    out _,
                    out _);

                string title = "";
                if (!string.IsNullOrEmpty(aumid) &&
                    string.Equals(aumid, activeAumid, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(activeTitle))
                {
                    title = activeTitle;
                }
                else if (!string.IsNullOrEmpty(aumid) && _knownSessionTitles.TryGetValue(aumid, out string? cached))
                {
                    title = cached;
                }

                result.Add(new SmtcSessionSnapshot(
                    Aumid: aumid,
                    Status: status,
                    Title: title,
                    IsRecognized: recognized,
                    SourceId: recognized ? sourceId : "",
                    DisplayName: recognized ? displayName : ""));
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// Asynchronous version of GetDetectedSessionsSnapshot() that also probes uncached session titles
    /// with a short timeout so the Settings diagnostic drawer displays fresh track titles.
    /// </summary>
    public async Task<IReadOnlyList<SmtcSessionSnapshot>> GetDetectedSessionsSnapshotAsync(CancellationToken ct = default)
    {
        if (_disposed) return Array.Empty<SmtcSessionSnapshot>();

        GlobalSystemMediaTransportControlsSessionManager? mgr;
        lock (_sessionLock) { mgr = _manager; }
        if (mgr is null) return Array.Empty<SmtcSessionSnapshot>();

        bool allowBrowser = GetAllowBrowserSmtc();
        var result = new List<SmtcSessionSnapshot>();

        try
        {
            var sessions = mgr.GetSessions();
            if (sessions is null) return result;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            foreach (var s in sessions)
            {
                if (s is null) continue;
                string aumid = SafeGetAumid(s);
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? pb = null;
                try { pb = s.GetPlaybackInfo(); } catch { }

                string status = pb?.PlaybackStatus.ToString() ?? "Unknown";
                bool recognized = TryIdentifyPlayer(
                    aumid,
                    allowBrowser,
                    pb?.PlaybackType,
                    out string sourceId,
                    out string displayName,
                    out _,
                    out _);

                string title = "";
                try
                {
                    var (ok, props) = await WaitWithTimeoutAsync(
                        s.TryGetMediaPropertiesAsync().AsTask(),
                        250,
                        linkedCts.Token).ConfigureAwait(false);
                    if (ok && props is not null)
                    {
                        var (normTitle, normArtist, _) = NormalizeSmtcMetadata(props.Title, props.Artist, props.AlbumTitle);
                        title = string.IsNullOrEmpty(normArtist) ? normTitle : $"{normTitle} - {normArtist}";
                        if (!string.IsNullOrEmpty(aumid))
                        {
                            _knownSessionTitles[aumid] = normTitle;
                        }
                    }
                }
                catch { }

                if (string.IsNullOrEmpty(title) &&
                    !string.IsNullOrEmpty(aumid) &&
                    _knownSessionTitles.TryGetValue(aumid, out string? cached))
                {
                    title = cached;
                }

                result.Add(new SmtcSessionSnapshot(
                    Aumid: aumid,
                    Status: status,
                    Title: title,
                    IsRecognized: recognized,
                    SourceId: recognized ? sourceId : "",
                    DisplayName: recognized ? displayName : ""));
            }
        }
        catch { }

        return result;
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed) return;

        // If a browser session transitioned to Video playback, immediately drop it via RefreshSessionBinding
        bool isBrowser;
        lock (_stateLock) { isBrowser = _activeIsBrowser; }
        if (isBrowser)
        {
            try
            {
                var pb = sender.GetPlaybackInfo();
                if (pb?.PlaybackType == MediaPlaybackType.Video)
                {
                    RefreshSessionBinding();
                    return;
                }
            }
            catch { }
        }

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
                    if (!isPaused && !string.IsNullOrEmpty(_activeAumid))
                    {
                        _lastActiveAumid = _activeAumid;
                    }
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
            double endMsRaw = tl.EndTime.TotalMilliseconds;
            bool hasValidTimeline = endMsRaw > 1000.0 || posMs > 0.0;
            int endMs = endMsRaw > 1000.0
                ? (int)Math.Min(int.MaxValue, Math.Round(endMsRaw))
                : 0;
            DateTimeOffset updatedUtc = tl.LastUpdatedTime.Year >= 2000
                ? tl.LastUpdatedTime.ToUniversalTime()
                : DateTimeOffset.UtcNow;

            lock (_stateLock)
            {
                _hasSession = true;
                if (Environment.TickCount64 < _seekGuardUntilTickMs)
                {
                    if (endMs > 1000 && _timelineEndMs <= 1000)
                    {
                        _timelineEndMs = endMs;
                    }
                    return;
                }

                _timelineBasePosMs = hasValidTimeline ? posMs : 0;
                _timelineEndMs = endMs;
                _timelineLastUpdatedUtc = updatedUtc;
                _hasTimeline = hasValidTimeline;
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

            bool isVideoPlayback = props.PlaybackType == MediaPlaybackType.Video;
            string sessionAumid = SafeGetAumid(session);

            bool activeIsBrowser;
            lock (_stateLock) { activeIsBrowser = _activeIsBrowser; }

            // Strictly block video playback inside browser sessions (e.g. Bilibili / Douyin / YouTube video)
            if (activeIsBrowser && isVideoPlayback)
            {
                if (!string.IsNullOrEmpty(sessionAumid))
                {
                    _knownSessionTitles[sessionAumid] = "";
                }
                lock (_stateLock)
                {
                    if (string.Equals(_activeAumid, sessionAumid, StringComparison.OrdinalIgnoreCase))
                    {
                        _title = "";
                        _artist = "";
                        _album = "";
                        _localCoverUrl = "";
                        _trackKey = "";
                        _hasTimeline = false;
                        _timelineBasePosMs = 0;
                        _timelineEndMs = 0;
                    }
                }
                return;
            }

            var (title, artist, album) = NormalizeSmtcMetadata(props.Title, props.Artist, props.AlbumTitle);
            if (!string.IsNullOrEmpty(sessionAumid))
            {
                _knownSessionTitles[sessionAumid] = title;
            }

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

            // Cache SMTC thumbnail on track change or when player refreshes MediaProperties for the same track.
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
            bool freshHasTimeline = false;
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
                    double posMs = Math.Max(0.0, tl.Position.TotalMilliseconds);
                    double endMsRaw = tl.EndTime.TotalMilliseconds;
                    freshHasTimeline = endMsRaw > 1000.0 || posMs > 0.0;
                    freshPosMs = posMs;
                    freshEndMs = endMsRaw > 1000.0
                        ? (int)Math.Min(int.MaxValue, Math.Round(endMsRaw))
                        : 0;
                    freshUpdatedUtc = tl.LastUpdatedTime.Year >= 2000
                        ? tl.LastUpdatedTime.ToUniversalTime()
                        : DateTimeOffset.UtcNow;
                }
            }
            catch { }

            lock (_stateLock)
            {
                // Ensure the bound session did not switch away while awaiting WinRT async properties
                if (!string.IsNullOrEmpty(sessionAumid) &&
                    !string.IsNullOrEmpty(_activeAumid) &&
                    !string.Equals(sessionAumid, _activeAumid, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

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
                        if (freshEndMs > 1000 && _timelineEndMs <= 1000)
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
                            _timelineBasePosMs = freshHasTimeline ? freshPosMs.Value : 0;
                            _timelineEndMs = freshEndMs;
                            _timelineLastUpdatedUtc = freshUpdatedUtc;
                            _hasTimeline = freshHasTimeline;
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

    /// <summary>
    /// Cleans messy SMTC metadata reported by domestic and international music clients:
    /// 1) Strips control/invisible format characters and trims surrounding whitespace.
    /// 2) Splits "Title - Artist" when Artist is empty (common in QQ Music / NetEase).
    /// 3) Strips Apple Music's "Artist — Album" em-dash suffix from Artist (and backfills Album if empty).
    /// </summary>
    internal static (string Title, string Artist, string Album) NormalizeSmtcMetadata(
        string? rawTitle,
        string? rawArtist,
        string? rawAlbum)
    {
        string title = CleanMetadataField(rawTitle);
        string artist = CleanMetadataField(rawArtist);
        string album = CleanMetadataField(rawAlbum);

        if (string.IsNullOrEmpty(artist) && !string.IsNullOrEmpty(title))
        {
            int sepIdx = title.LastIndexOf(" - ", StringComparison.Ordinal);
            if (sepIdx > 0 && sepIdx + 3 < title.Length)
            {
                string left = title[..sepIdx].Trim();
                string right = title[(sepIdx + 3)..].Trim();
                if (!string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right))
                {
                    title = left;
                    artist = right;
                }
            }
        }

        if (!string.IsNullOrEmpty(artist))
        {
            int emDashIdx = artist.IndexOf(" — ", StringComparison.Ordinal);
            if (emDashIdx > 0 && emDashIdx + 3 < artist.Length)
            {
                string left = artist[..emDashIdx].Trim();
                string right = artist[(emDashIdx + 3)..].Trim();
                if (!string.IsNullOrEmpty(left) &&
                    !string.IsNullOrEmpty(right) &&
                    (string.IsNullOrEmpty(album) || string.Equals(right, album, StringComparison.OrdinalIgnoreCase)))
                {
                    artist = left;
                    if (string.IsNullOrEmpty(album))
                    {
                        album = right;
                    }
                }
            }
        }

        return (title, artist, album);
    }

    private static string CleanMetadataField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var sb = new StringBuilder(value.Length);
        bool prevWasSpace = false;
        foreach (char ch in value)
        {
            if (ch is '\r' or '\n' or '\t')
            {
                if (!prevWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
                continue;
            }

            if (char.IsControl(ch) ||
                ch is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\uFEFF')
            {
                continue;
            }

            if (ch == ' ')
            {
                if (!prevWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            prevWasSpace = false;
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Identifies mainstream desktop music players by SMTC SourceAppUserModelId (AUMID).
    /// </summary>
    internal static bool TryIdentifyPlayer(
        string? aumid,
        out string sourceId,
        out string displayName,
        out string[] processNames)
    {
        return TryIdentifyPlayer(
            aumid,
            allowBrowserSmtc: false,
            playbackType: null,
            out sourceId,
            out displayName,
            out processNames,
            out _);
    }

    /// <summary>
    /// Identifies mainstream desktop music players and (optionally, when allowBrowserSmtc is enabled
    /// and playbackType is not Video) browser music sessions, while blocking communication &amp; video apps.
    /// </summary>
    internal static bool TryIdentifyPlayer(
        string? aumid,
        bool allowBrowserSmtc,
        MediaPlaybackType? playbackType,
        out string sourceId,
        out string displayName,
        out string[] processNames,
        out bool isBrowser)
    {
        sourceId = "";
        displayName = "";
        processNames = Array.Empty<string>();
        isBrowser = false;

        if (string.IsNullOrWhiteSpace(aumid)) return false;
        string trimmed = aumid.Trim();

        // 1. Native desktop music players (always checked first so qqmusic / douyinmusic match cleanly)
        foreach (var rule in NativeMusicRules)
        {
            if (MatchesRule(trimmed, rule))
            {
                sourceId = rule.SourceId;
                displayName = rule.DisplayName;
                processNames = rule.ProcessNames;
                isBrowser = false;
                return true;
            }
        }

        // 2. Explicitly exclude communication & pure video software
        foreach (string excluded in ExcludedNonMusicKeywords)
        {
            if (trimmed.Contains(excluded, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // 3. Optional browser music sessions (strictly exclude Video sessions)
        if (!allowBrowserSmtc || playbackType == MediaPlaybackType.Video)
        {
            return false;
        }

        foreach (var rule in BrowserRules)
        {
            if (MatchesRule(trimmed, rule))
            {
                sourceId = rule.SourceId;
                displayName = rule.DisplayName;
                processNames = rule.ProcessNames;
                isBrowser = true;
                return true;
            }
        }

        return false;
    }

    private static bool MatchesRule(string aumid, PlayerRule rule)
    {
        foreach (string kw in rule.Keywords)
        {
            if (rule.UseTokenMatch && kw.Length <= 4)
            {
                if (ContainsAsciiToken(aumid, kw))
                {
                    return true;
                }
            }
            else if (aumid.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsAsciiToken(string text, string token)
    {
        int startIndex = 0;
        while (startIndex <= text.Length - token.Length)
        {
            int idx = text.IndexOf(token, startIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;

            bool leftBoundary = idx == 0 || !char.IsLetter(text[idx - 1]);
            int afterIdx = idx + token.Length;
            bool rightBoundary = afterIdx >= text.Length || !char.IsLetter(text[afterIdx]);
            if (leftBoundary && rightBoundary)
            {
                return true;
            }
            startIndex = idx + 1;
        }
        return false;
    }

    private static string SafeGetAumid(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.SourceAppUserModelId ?? "";
        }
        catch
        {
            return "";
        }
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
    /// Validates that an SMTC thumbnail looks like a 1:1 static album cover rather than an MV / Canvas video frame:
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
            return new MediaControlCapabilities(false, false, false, false, false, false, "");
        }

        lock (_stateLock)
        {
            if (!_hasSession)
            {
                return new MediaControlCapabilities(false, false, false, false, false, false, "");
            }

            string sourceId = string.IsNullOrEmpty(_activeSourceId) ? Id : _activeSourceId;
            bool canControl = _canPlayPause || _canPrevious || _canNext;
            bool canSeek = _canSeek && _timelineEndMs > 1000;
            return new MediaControlCapabilities(
                CanControl: canControl,
                CanPlayPause: _canPlayPause,
                CanPrevious: _canPrevious,
                CanNext: _canNext,
                CanSeek: canSeek,
                CanFocusPlayer: true,
                ActiveSource: sourceId);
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

        if (!canSeek || endMs <= 1000) return false;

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

        string[] configuredProcNames;
        string activeAumid;
        lock (_stateLock)
        {
            if (!_hasSession) return false;
            configuredProcNames = _activeProcessNames;
            activeAumid = _activeAumid;
        }

        var candidateNames = BuildFocusProcessCandidates(configuredProcNames, activeAumid);
        if (candidateNames.Count == 0) return false;

        IntPtr targetHwnd = IntPtr.Zero;
        var pids = new HashSet<uint>();

        foreach (string procName in candidateNames)
        {
            Process[] procs = Array.Empty<Process>();
            try
            {
                procs = Process.GetProcessesByName(procName);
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

            if (targetHwnd != IntPtr.Zero) break;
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

    private static List<string> BuildFocusProcessCandidates(string[] configuredNames, string aumid)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string cleaned = name.Trim();
            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^4].Trim();
            }
            if (!string.IsNullOrEmpty(cleaned) && seen.Add(cleaned))
            {
                list.Add(cleaned);
            }
        }

        if (configuredNames is not null)
        {
            foreach (string n in configuredNames)
            {
                AddName(n);
            }
        }

        // Fallback: extract .exe base name from AUMID (e.g. "C:\...\QQMusic.exe" or "cloudmusic.exe")
        if (!string.IsNullOrWhiteSpace(aumid))
        {
            int exeIdx = aumid.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                string upToExe = aumid[..(exeIdx + 4)];
                int slashIdx = upToExe.LastIndexOfAny(new[] { '\\', '/', '!' });
                string fileName = slashIdx >= 0 ? upToExe[(slashIdx + 1)..] : upToExe;
                AddName(fileName);
            }
        }

        return list;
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
