using System;
using System.Threading.Tasks;

namespace AwaDesk.Music;

/// <summary>
/// Dual-engine music provider combining Spotify (Windows SMTC) and Kuwo Music (native window + CoreAudio meter).
/// Automatically switches to whichever player is actively playing; if both play simultaneously, prefers the most
/// recently active one (defaulting to Spotify); if both are paused, preserves the last active player's snapshot.
/// </summary>
public sealed class CompositeMusicProvider : IMusicProvider, IMediaControlProvider
{
    private readonly SmtcMusicProvider _smtc;
    private readonly KuwoMusicProvider _kuwo;
    private readonly Func<string>? _providerModeGetter;

    private volatile string? _activeSourceId;
    private string? _lastPlayingSourceId;
    private bool _wasSmtcPlaying;
    private bool _wasKuwoPlaying;
    private bool _disposed;

    public string Id => "composite";

    public CompositeMusicProvider(string? coversDirectory = null, Func<string>? providerModeGetter = null)
    {
        _smtc = new SmtcMusicProvider(coversDirectory);
        _kuwo = new KuwoMusicProvider();
        _providerModeGetter = providerModeGetter;
    }

    public bool TryPoll(out PlaybackSnapshot snapshot)
    {
        string mode = (_providerModeGetter?.Invoke() ?? "auto").Trim().ToLowerInvariant();
        bool enableSmtc = mode != "kuwo";
        bool enableKuwo = mode != "spotify";

        snapshot = new PlaybackSnapshot(false, "", "", true, SourceId: _activeSourceId ?? (enableSmtc ? "spotify" : "kuwo"));
        if (_disposed) return false;

        bool smtcOk = false;
        PlaybackSnapshot smtcSnap = new(false, "", "", true, SourceId: _smtc.Id);
        if (enableSmtc)
        {
            try { smtcOk = _smtc.TryPoll(out smtcSnap); } catch { }
        }

        bool kuwoOk = false;
        PlaybackSnapshot kuwoSnap = new(false, "", "", true, SourceId: _kuwo.Id);
        if (enableKuwo)
        {
            try { kuwoOk = _kuwo.TryPoll(out kuwoSnap); } catch { }
        }

        bool smtcHas = smtcOk && smtcSnap.HasSong;
        bool kuwoHas = kuwoOk && kuwoSnap.HasSong;
        bool smtcPlaying = smtcHas && !smtcSnap.IsPaused;
        bool kuwoPlaying = kuwoHas && !kuwoSnap.IsPaused;

        if (smtcPlaying && kuwoPlaying)
        {
            // Both actively playing: prefer whichever just started playing, else last active (defaulting to Spotify)
            bool smtcJustStarted = !_wasSmtcPlaying;
            bool kuwoJustStarted = !_wasKuwoPlaying;

            if (smtcJustStarted && !kuwoJustStarted)
            {
                _activeSourceId = _smtc.Id;
                _lastPlayingSourceId = _smtc.Id;
                snapshot = smtcSnap;
            }
            else if (kuwoJustStarted && !smtcJustStarted)
            {
                _activeSourceId = _kuwo.Id;
                _lastPlayingSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else if (string.Equals(_lastPlayingSourceId, _kuwo.Id, StringComparison.Ordinal))
            {
                _activeSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else
            {
                _activeSourceId = _smtc.Id;
                _lastPlayingSourceId = _smtc.Id;
                snapshot = smtcSnap;
            }
        }
        else if (smtcPlaying)
        {
            _activeSourceId = _smtc.Id;
            _lastPlayingSourceId = _smtc.Id;
            snapshot = smtcSnap;
        }
        else if (kuwoPlaying)
        {
            _activeSourceId = _kuwo.Id;
            _lastPlayingSourceId = _kuwo.Id;
            snapshot = kuwoSnap;
        }
        else
        {
            // Neither playing: retain last active player's snapshot if it still has a track
            if (string.Equals(_activeSourceId, _smtc.Id, StringComparison.Ordinal) && smtcHas)
            {
                snapshot = smtcSnap;
            }
            else if (string.Equals(_activeSourceId, _kuwo.Id, StringComparison.Ordinal) && kuwoHas)
            {
                snapshot = kuwoSnap;
            }
            else if (smtcHas)
            {
                _activeSourceId = _smtc.Id;
                snapshot = smtcSnap;
            }
            else if (kuwoHas)
            {
                _activeSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else
            {
                _activeSourceId = null;
            }
        }

        _wasSmtcPlaying = smtcPlaying;
        _wasKuwoPlaying = kuwoPlaying;
        return true;
    }

    private IMediaControlProvider? ResolveActiveControlProvider()
    {
        if (_disposed) return null;
        string? active = _activeSourceId;
        if (string.Equals(active, _smtc.Id, StringComparison.Ordinal)) return _smtc;
        if (string.Equals(active, _kuwo.Id, StringComparison.Ordinal)) return _kuwo;
        return null;
    }

    public MediaControlCapabilities GetCapabilities()
    {
        var active = ResolveActiveControlProvider();
        return active is not null
            ? active.GetCapabilities()
            : new MediaControlCapabilities(false, false, false, false, false, false, "");
    }

    public Task<bool> ExecuteControlAsync(MediaControlAction action)
    {
        var active = ResolveActiveControlProvider();
        return active is not null
            ? active.ExecuteControlAsync(action)
            : Task.FromResult(false);
    }

    public Task<bool> SeekAsync(int positionMs)
    {
        var active = ResolveActiveControlProvider();
        return active is not null
            ? active.SeekAsync(positionMs)
            : Task.FromResult(false);
    }

    public bool TryFocusPlayerWindow()
    {
        var active = ResolveActiveControlProvider();
        return active is not null && active.TryFocusPlayerWindow();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _smtc.Dispose(); } catch { }
        try { _kuwo.Dispose(); } catch { }
    }
}
