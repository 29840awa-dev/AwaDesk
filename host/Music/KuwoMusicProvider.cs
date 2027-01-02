using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwaDesk.Windowing;

namespace AwaDesk.Music;

/// <summary>
/// Dedicated driver for Kuwo Music 9.3.9.0 (kwmusic.exe + KwService.exe).
/// - Reads current song title & artist from kwmusic.exe window title ("歌名-歌手-酷我音乐").
/// - Detects live playing / paused state via CoreAudio per-session IAudioMeterInformation on KwService.exe (fallback kwmusic.exe).
/// - Debounces brief silence (~1.2s) to avoid false pause triggers during track switches or quiet passages.
/// </summary>
public sealed class KuwoMusicProvider : IMusicProvider, IMediaControlProvider
{
    private const int eRender = 0;
    private const int eConsole = 0;
    private const int DEVICE_STATE_ACTIVE = 1;
    private const int CLSCTX_ALL = 23;
    private const float AudiblePeakThreshold = 0.00001f;
    private const long SilencePauseDebounceMs = 2200;
    private const long InactiveSessionDebounceMs = 800;
    private const long MaxPauseRollbackMs = 2500;
    private const long TrackSwitchResetWindowMs = 1500;
    private const long TrackSwitchBufferSilenceMs = 220;
    private const long ProcessRefreshIntervalMs = 2000;
    private const long SessionRefreshIntervalMs = 2000;
    private const long MissingSessionRetryMs = 500;
    private const long WindowRescanCooldownMs = 500;

    private sealed class CachedAudioSession
    {
        public object Rcw { get; }
        public IAudioSessionControl2 Control { get; }
        public IAudioMeterInformation? Meter { get; }

        public CachedAudioSession(object rcw, IAudioSessionControl2 control, IAudioMeterInformation? meter)
        {
            Rcw = rcw;
            Control = control;
            Meter = meter;
        }
    }

    private IMMDeviceEnumerator? _enumerator;
    private IntPtr _cachedHwnd = IntPtr.Zero;
    private readonly HashSet<uint> _cachedKuwoPids = new();
    private readonly HashSet<uint> _cachedAudioPids = new();
    private readonly List<CachedAudioSession> _cachedSessions = new();
    private readonly StringBuilder _titleBuffer = new(256);
    private long _lastProcessRefreshTickMs;
    private long _lastSessionRefreshTickMs;
    private long _lastWindowRescanTickMs;
    private long _lastAudibleTickMs;
    private long _trackSwitchTickMs;
    private long _silenceStartedTickMs;
    private bool _trackSwitchResetUsed;
    private bool _waitingForFirstAudio;
    private bool _lastIsPaused = true;
    private string _lastTrackKey = "";
    private bool _disposed;

    public string Id => "kuwo";

    public KuwoMusicProvider()
    {
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }
        catch
        {
            _enumerator = null;
        }
    }

    public static bool TryAutoLaunchKuwo(string exePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return false;

            var existing = Process.GetProcessesByName("kwmusic");
            try
            {
                if (existing.Length > 0) return true;
            }
            finally
            {
                foreach (var p in existing) p.Dispose();
            }

            string? workDir = Path.GetDirectoryName(exePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Directory.Exists(workDir) ? workDir : AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryPoll(out PlaybackSnapshot snapshot)
    {
        snapshot = new PlaybackSnapshot(false, "", "", true);
        if (_disposed) return false;

        long now = Environment.TickCount64;
        bool hwndAlive = _cachedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_cachedHwnd);
        bool periodicProcessRefresh = _lastProcessRefreshTickMs == 0 ||
                                      (now - _lastProcessRefreshTickMs) >= ProcessRefreshIntervalMs;

        if (!hwndAlive)
        {
            if (_cachedKuwoPids.Count > 0 || periodicProcessRefresh)
            {
                RefreshKuwoProcessesAndWindow(now);
            }
        }
        else if (periodicProcessRefresh)
        {
            RefreshKuwoProcessesAndWindow(now);
        }

        if (_cachedKuwoPids.Count == 0)
        {
            ResetPlaybackState();
            ReleaseCachedSessions();
            return true;
        }

        string? rawTitle = _cachedHwnd != IntPtr.Zero ? ReadWindowText(_cachedHwnd) : null;

        // Fallback: if cached HWND temporarily lost its title (e.g. minimized to tray),
        // rescan top-level windows owned by kwmusic PIDs with a cooldown.
        if (string.IsNullOrWhiteSpace(rawTitle) && (now - _lastWindowRescanTickMs) >= WindowRescanCooldownMs)
        {
            _lastWindowRescanTickMs = now;
            var (foundHwnd, foundTitle) = FindKuwoWindowByPids(_cachedKuwoPids);
            if (foundHwnd != IntPtr.Zero)
            {
                _cachedHwnd = foundHwnd;
                rawTitle = foundTitle;
            }
        }

        if (!TryParseKuwoWindowTitle(rawTitle, out string title, out string author))
        {
            ResetPlaybackState();
            return true;
        }

        string trackKey = $"{title}|{author}";
        bool trackChanged = !string.Equals(trackKey, _lastTrackKey, StringComparison.Ordinal);
        if (trackChanged)
        {
            _lastTrackKey = trackKey;
        }

        bool isPaused = DetectPausedState(_cachedAudioPids, trackChanged, now, out int pauseRollbackMs, out bool resetClockToZero);
        snapshot = new PlaybackSnapshot(
            true,
            title,
            author,
            isPaused,
            PauseRollbackMs: pauseRollbackMs,
            ResetClockToZero: resetClockToZero);
        return true;
    }

    private void ResetPlaybackState()
    {
        _lastTrackKey = "";
        _lastIsPaused = true;
        _waitingForFirstAudio = false;
        _lastAudibleTickMs = 0;
        _trackSwitchTickMs = 0;
        _silenceStartedTickMs = 0;
        _trackSwitchResetUsed = false;
    }

    private void RefreshKuwoProcessesAndWindow(long now)
    {
        _lastProcessRefreshTickMs = now;

        var newKuwoPids = new HashSet<uint>();
        IntPtr candidateMainHwnd = IntPtr.Zero;
        string? candidateMainTitle = null;

        var kwProcs = Process.GetProcessesByName("kwmusic");
        try
        {
            foreach (var p in kwProcs)
            {
                try
                {
                    newKuwoPids.Add((uint)p.Id);
                    if (candidateMainHwnd == IntPtr.Zero)
                    {
                        IntPtr h = p.MainWindowHandle;
                        if (h != IntPtr.Zero && NativeMethods.IsWindow(h))
                        {
                            string? t = ReadWindowText(h);
                            if (IsKuwoMainWindowTitle(t))
                            {
                                candidateMainHwnd = h;
                                candidateMainTitle = t;
                            }
                        }
                    }
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in kwProcs) p.Dispose();
        }

        if (newKuwoPids.Count == 0)
        {
            _cachedKuwoPids.Clear();
            _cachedAudioPids.Clear();
            _cachedHwnd = IntPtr.Zero;
            ReleaseCachedSessions();
            return;
        }

        var newAudioPids = new HashSet<uint>(newKuwoPids);
        var svcProcs = Process.GetProcessesByName("KwService");
        try
        {
            foreach (var p in svcProcs)
            {
                try { newAudioPids.Add((uint)p.Id); } catch { }
            }
        }
        finally
        {
            foreach (var p in svcProcs) p.Dispose();
        }

        bool audioPidsChanged = !_cachedAudioPids.SetEquals(newAudioPids);
        _cachedKuwoPids.Clear();
        foreach (uint pid in newKuwoPids) _cachedKuwoPids.Add(pid);
        _cachedAudioPids.Clear();
        foreach (uint pid in newAudioPids) _cachedAudioPids.Add(pid);

        if (audioPidsChanged)
        {
            ReleaseCachedSessions();
            _lastSessionRefreshTickMs = 0;
        }

        // Keep cached HWND if it is still alive, belongs to kwmusic, and holds a Kuwo title
        bool keepCachedHwnd = false;
        if (_cachedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_cachedHwnd))
        {
            NativeMethods.GetWindowThreadProcessId(_cachedHwnd, out uint ownerPid);
            if (_cachedKuwoPids.Contains(ownerPid))
            {
                string? existingTitle = ReadWindowText(_cachedHwnd);
                if (IsKuwoMainWindowTitle(existingTitle))
                {
                    keepCachedHwnd = true;
                }
            }
        }

        if (!keepCachedHwnd)
        {
            if (candidateMainHwnd != IntPtr.Zero && !string.IsNullOrWhiteSpace(candidateMainTitle))
            {
                _cachedHwnd = candidateMainHwnd;
            }
            else
            {
                _lastWindowRescanTickMs = now;
                var (foundHwnd, _) = FindKuwoWindowByPids(_cachedKuwoPids);
                _cachedHwnd = foundHwnd != IntPtr.Zero ? foundHwnd : candidateMainHwnd;
            }
        }
    }

    private string? ReadWindowText(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return null;
        try
        {
            _titleBuffer.Clear();
            int len = NativeMethods.GetWindowText(hWnd, _titleBuffer, _titleBuffer.Capacity);
            return len > 0 ? _titleBuffer.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsKuwoMainWindowTitle(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string clean = text.Replace("\r", "").Replace("\n", "");
        if (clean.Contains("酷我音乐", StringComparison.Ordinal) ||
            clean.Contains("KuwoMusic", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string doubled = clean + clean;
        foreach (string marker in KuwoTitleMarkers)
        {
            if (doubled.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    private bool DetectPausedState(
        HashSet<uint> targetPids,
        bool trackChanged,
        long now,
        out int pauseRollbackMs,
        out bool resetClockToZero)
    {
        pauseRollbackMs = 0;
        resetClockToZero = false;
        var (foundSession, anyActive, maxPeak) = ReadKuwoAudioSessionPeak(targetPids, now, trackChanged);

        // On track change, hold clock cleanly at 0ms until Kuwo actually outputs the first audible frame.
        // Prevents lyric lead during Kuwo's 0.3s-2.5s network/audio buffering window.
        if (trackChanged)
        {
            _waitingForFirstAudio = true;
            _trackSwitchTickMs = now;
            _lastAudibleTickMs = 0;
            _silenceStartedTickMs = 0;
            _trackSwitchResetUsed = false;
            _lastIsPaused = true;
            return true;
        }

        if (_waitingForFirstAudio)
        {
            if (maxPeak > AudiblePeakThreshold)
            {
                _waitingForFirstAudio = false;
                _lastAudibleTickMs = now;
                _silenceStartedTickMs = 0;
                _lastIsPaused = false;
                return false;
            }

            _lastIsPaused = true;
            return true;
        }

        if (maxPeak > AudiblePeakThreshold)
        {
            _lastAudibleTickMs = now;
            _silenceStartedTickMs = 0;
            _lastIsPaused = false;
            return false;
        }

        // Silent frame
        if (_silenceStartedTickMs == 0)
        {
            _silenceStartedTickMs = now;
        }

        // Guard against previous track's audio tail tricking _waitingForFirstAudio right after switching:
        // within the first 1.5s after trackChanged (at most once per track), if audio drops to silence
        // for >= 220ms (real buffering gap), reset clock back to 0ms and wait for the new track's first note.
        if (!_trackSwitchResetUsed && _trackSwitchTickMs > 0 && (now - _trackSwitchTickMs) <= TrackSwitchResetWindowMs)
        {
            if ((now - _silenceStartedTickMs) >= TrackSwitchBufferSilenceMs)
            {
                _waitingForFirstAudio = true;
                _lastAudibleTickMs = 0;
                _silenceStartedTickMs = 0;
                _trackSwitchResetUsed = true;
                _lastIsPaused = true;
                resetClockToZero = true;
                return true;
            }

            return _lastIsPaused;
        }

        long debounceMs = (!foundSession || !anyActive)
            ? InactiveSessionDebounceMs
            : SilencePauseDebounceMs;

        // Session is silent or inactive -> wait out debounce to survive quiet intros/breath gaps,
        // then roll back the silent debounce duration on transition to paused so resuming never runs ahead.
        if (_lastAudibleTickMs == 0 || (now - _lastAudibleTickMs) >= debounceMs)
        {
            if (!_lastIsPaused && _lastAudibleTickMs > 0)
            {
                pauseRollbackMs = (int)Math.Clamp(now - _lastAudibleTickMs, 0, MaxPauseRollbackMs);
            }
            _lastIsPaused = true;
        }

        return _lastIsPaused;
    }

    private (bool Found, bool AnyActive, float MaxPeak) ReadKuwoAudioSessionPeak(
        HashSet<uint> targetPids,
        long now,
        bool trackChanged)
    {
        if (_enumerator is null || targetPids.Count == 0)
            return (false, false, 0f);

        bool periodicSessionRefresh = _lastSessionRefreshTickMs == 0 ||
                                      (now - _lastSessionRefreshTickMs) >= SessionRefreshIntervalMs;

        // Fast path: read directly from cached IAudioSessionControl2 + IAudioMeterInformation pointers
        if (_cachedSessions.Count > 0 && !periodicSessionRefresh)
        {
            if (TryReadCachedSessions(out bool anyActive, out float maxPeak))
            {
                return (true, anyActive, maxPeak);
            }
            // Cached COM session returned non-zero HRESULT or expired -> fall through to immediate refresh
        }
        else if (_cachedSessions.Count == 0 && !trackChanged && !periodicSessionRefresh &&
                 (now - _lastSessionRefreshTickMs) < MissingSessionRetryMs)
        {
            return (false, false, 0f);
        }

        RefreshAudioSessions(targetPids, now);

        if (_cachedSessions.Count > 0 && TryReadCachedSessions(out bool refreshedActive, out float refreshedPeak))
        {
            return (true, refreshedActive, refreshedPeak);
        }

        return (false, false, 0f);
    }

    private bool TryReadCachedSessions(out bool anyActive, out float maxPeak)
    {
        anyActive = false;
        maxPeak = 0f;
        if (_cachedSessions.Count == 0) return false;

        try
        {
            for (int i = 0; i < _cachedSessions.Count; i++)
            {
                var s = _cachedSessions[i];
                int hrState = s.Control.GetState(out AudioSessionState state);
                if (hrState != 0 || state == AudioSessionState.Expired)
                {
                    return false;
                }

                if (state == AudioSessionState.Active)
                {
                    anyActive = true;
                }

                if (s.Meter is not null)
                {
                    int hrPeak = s.Meter.GetPeakValue(out float peak);
                    if (hrPeak != 0)
                    {
                        return false;
                    }
                    if (peak > maxPeak)
                    {
                        maxPeak = peak;
                    }
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RefreshAudioSessions(HashSet<uint> targetPids, long now)
    {
        ReleaseCachedSessions();
        _lastSessionRefreshTickMs = now;
        if (_enumerator is null || targetPids.Count == 0) return;

        // First check default render device; if not found, scan all active render endpoints.
        IMMDevice? defaultDev = null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out defaultDev) == 0 && defaultDev is not null)
            {
                CollectDeviceSessions(defaultDev, targetPids);
            }
        }
        catch { }
        finally
        {
            if (defaultDev is not null)
            {
                try { Marshal.ReleaseComObject(defaultDev); } catch { }
            }
        }

        if (_cachedSessions.Count > 0)
            return;

        IMMDeviceCollection? collection = null;
        try
        {
            if (_enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out collection) == 0 && collection is not null)
            {
                if (collection.GetCount(out uint count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? dev = null;
                        try
                        {
                            if (collection.Item(i, out dev) == 0 && dev is not null)
                            {
                                CollectDeviceSessions(dev, targetPids);
                            }
                        }
                        finally
                        {
                            if (dev is not null)
                            {
                                try { Marshal.ReleaseComObject(dev); } catch { }
                            }
                        }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (collection is not null)
            {
                try { Marshal.ReleaseComObject(collection); } catch { }
            }
        }
    }

    private void CollectDeviceSessions(IMMDevice device, HashSet<uint> targetPids)
    {
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            Guid iid = NativeMethods.IID_IAudioSessionManager2;
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object mgrObj) != 0 || mgrObj is null)
                return;

            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum is null)
                return;

            if (sessionEnum.GetCount(out int count) != 0 || count <= 0)
                return;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctl = null;
                bool kept = false;
                try
                {
                    if (sessionEnum.GetSession(i, out ctl) != 0 || ctl is null)
                        continue;

                    if (ctl is IAudioSessionControl2 ctl2 &&
                        ctl2.GetProcessId(out uint pid) == 0 &&
                        targetPids.Contains(pid) &&
                        ctl2.GetState(out AudioSessionState state) == 0 &&
                        state != AudioSessionState.Expired)
                    {
                        _cachedSessions.Add(new CachedAudioSession(ctl, ctl2, ctl as IAudioMeterInformation));
                        kept = true;
                    }
                }
                catch { }
                finally
                {
                    if (!kept && ctl is not null)
                    {
                        try { Marshal.ReleaseComObject(ctl); } catch { }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum is not null)
            {
                try { Marshal.ReleaseComObject(sessionEnum); } catch { }
            }
            if (mgr is not null)
            {
                try { Marshal.ReleaseComObject(mgr); } catch { }
            }
        }
    }

    private void ReleaseCachedSessions()
    {
        for (int i = 0; i < _cachedSessions.Count; i++)
        {
            try { Marshal.ReleaseComObject(_cachedSessions[i].Rcw); } catch { }
        }
        _cachedSessions.Clear();
    }

    private static readonly string[] KuwoTitleMarkers =
    {
        " - 酷我音乐",
        "-酷我音乐",
        " - KuwoMusic",
        "-KuwoMusic"
    };

    private static (IntPtr Hwnd, string? Title) FindKuwoWindowByPids(HashSet<uint> pids)
    {
        IntPtr bestHwnd = IntPtr.Zero;
        string? bestTitle = null;
        try
        {
            var sb = new StringBuilder(256);
            NativeMethods.EnumWindows((hWnd, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                if (!pids.Contains(pid)) return true;

                sb.Clear();
                if (NativeMethods.GetWindowText(hWnd, sb, sb.Capacity) <= 0)
                    return true;

                // Preserve leading/trailing boundary spaces for marquee rotation unwrapping
                string text = sb.ToString().Replace("\r", "").Replace("\n", "");
                if (string.IsNullOrWhiteSpace(text)) return true;

                string doubled = text + text;
                foreach (string marker in KuwoTitleMarkers)
                {
                    if (doubled.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        bestHwnd = hWnd;
                        bestTitle = text;
                        return false;
                    }
                }

                if (text.Contains("酷我音乐", StringComparison.Ordinal) ||
                    text.Contains("KuwoMusic", StringComparison.OrdinalIgnoreCase))
                {
                    if (bestHwnd == IntPtr.Zero)
                    {
                        bestHwnd = hWnd;
                        bestTitle = text;
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return (bestHwnd, bestTitle);
    }

    public static bool TryParseKuwoWindowTitle(string? rawTitle, out string title, out string author)
    {
        title = "";
        author = "";
        if (string.IsNullOrWhiteSpace(rawTitle)) return false;

        // Do NOT Trim() before unwrapping circular marquee rotation, otherwise spaces at the wrap boundary
        // (e.g. "China Blue-酷我音乐 挪威的森林-伍佰 & ") get eaten and corrupt the restored title.
        string raw = rawTitle.Replace("\r", "").Replace("\n", "");
        string trimmedCheck = raw.Trim();
        if (trimmedCheck.Length == 0 ||
            trimmedCheck.Equals("酷我音乐", StringComparison.OrdinalIgnoreCase) ||
            trimmedCheck.Equals("KuwoMusic", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? restored = null;
        string doubled = raw + raw;

        foreach (string marker in KuwoTitleMarkers)
        {
            if (raw.Length <= marker.Length) continue;
            int idx = doubled.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && idx < raw.Length)
            {
                restored = doubled.Substring(idx + marker.Length, raw.Length - marker.Length).Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(restored) ||
            restored.Equals("酷我音乐", StringComparison.OrdinalIgnoreCase) ||
            restored.Equals("KuwoMusic", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Prefer " - " delimiter if present; otherwise split on the LAST '-' so hyphenated song titles stay intact.
        int spacedDash = restored.LastIndexOf(" - ", StringComparison.Ordinal);
        if (spacedDash > 0 && spacedDash + 3 < restored.Length)
        {
            title = restored[..spacedDash].Trim();
            author = restored[(spacedDash + 3)..].Trim();
        }
        else
        {
            int lastDash = restored.LastIndexOf('-');
            if (lastDash > 0 && lastDash + 1 < restored.Length)
            {
                title = restored[..lastDash].Trim();
                author = restored[(lastDash + 1)..].Trim();
            }
            else
            {
                title = restored;
                author = "";
            }
        }

        return !string.IsNullOrWhiteSpace(title);
    }

    public MediaControlCapabilities GetCapabilities()
    {
        if (_disposed)
        {
            return new MediaControlCapabilities(false, false, false, false, false, false, Id);
        }

        IntPtr hwnd = _cachedHwnd;
        bool hasWindow = hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd);
        // Live test on Kuwo Music 9.3.9.0 confirmed targeted PostMessage(WM_APPCOMMAND) is ignored.
        // Strictly refuse global SendInput VK_MEDIA_* fallback; report read-only + focus-window capability.
        return new MediaControlCapabilities(
            CanControl: false,
            CanPlayPause: false,
            CanPrevious: false,
            CanNext: false,
            CanSeek: false,
            CanFocusPlayer: hasWindow,
            ActiveSource: Id);
    }

    public Task<bool> ExecuteControlAsync(MediaControlAction action)
    {
        return Task.FromResult(false);
    }

    public Task<bool> SeekAsync(int positionMs)
    {
        return Task.FromResult(false);
    }

    public bool TryFocusPlayerWindow()
    {
        if (_disposed) return false;
        IntPtr hwnd = _cachedHwnd;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        try
        {
            if (NativeMethods.IsIconic(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            }
            NativeMethods.SetForegroundWindow(hwnd);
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
        ReleaseCachedSessions();
        _cachedHwnd = IntPtr.Zero;
        _cachedKuwoPids.Clear();
        _cachedAudioPids.Clear();
        if (_enumerator is not null)
        {
            try { Marshal.ReleaseComObject(_enumerator); } catch { }
            _enumerator = null;
        }
    }
}
