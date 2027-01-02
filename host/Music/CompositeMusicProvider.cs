using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music;

/// <summary>
/// Dual-engine music provider combining the universal Windows SMTC engine (NetEase, QQ Music, KuGou,
/// Soda Music, Apple Music, Spotify, LX Music, Kuwo new, etc.) and legacy Kuwo Music (native window +
/// CoreAudio meter). Automatically switches to whichever player is actively playing; if new Kuwo exposes
/// both SMTC and legacy window simultaneously, unconditionally prefers the SMTC session for timeline and
/// media control support.
/// </summary>
public sealed class CompositeMusicProvider : IMusicProvider, IMediaControlProvider
{
    private enum ActiveEngine
    {
        None = 0,
        Smtc = 1,
        Kuwo = 2
    }

    private readonly SmtcMusicProvider _smtc;
    private readonly KuwoMusicProvider _kuwo;
    private readonly Func<string>? _providerModeGetter;

    private volatile string? _activeSourceId;
    private ActiveEngine _activeEngine;
    private ActiveEngine _lastPlayingEngine;
    private bool _wasSmtcPlaying;
    private bool _wasKuwoPlaying;
    private bool _disposed;

    public string Id => "composite";

    public CompositeMusicProvider(
        string? coversDirectory = null,
        Func<string>? providerModeGetter = null,
        Func<bool>? allowBrowserSmtcGetter = null)
    {
        _smtc = new SmtcMusicProvider(coversDirectory, allowBrowserSmtcGetter);
        _kuwo = new KuwoMusicProvider();
        _providerModeGetter = providerModeGetter;
    }

    public IReadOnlyList<SmtcSessionSnapshot> GetDetectedSmtcSessionsSnapshot()
        => _disposed ? Array.Empty<SmtcSessionSnapshot>() : _smtc.GetDetectedSessionsSnapshot();

    public Task<IReadOnlyList<SmtcSessionSnapshot>> GetDetectedSmtcSessionsSnapshotAsync(CancellationToken ct = default)
        => _disposed
            ? Task.FromResult<IReadOnlyList<SmtcSessionSnapshot>>(Array.Empty<SmtcSessionSnapshot>())
            : _smtc.GetDetectedSessionsSnapshotAsync(ct);

    public bool TryPoll(out PlaybackSnapshot snapshot)
    {
        string mode = (_providerModeGetter?.Invoke() ?? "auto").Trim().ToLowerInvariant();
        bool enableSmtc = mode != "kuwo";
        // Retain backward compatibility with legacy "spotify" config value alongside new "smtc"
        bool enableKuwo = mode != "smtc" && mode != "spotify";

        snapshot = new PlaybackSnapshot(false, "", "", true, SourceId: _activeSourceId ?? (enableSmtc ? _smtc.Id : _kuwo.Id));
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

        string smtcSourceId = string.IsNullOrWhiteSpace(smtcSnap.SourceId) ? _smtc.Id : smtcSnap.SourceId;
        // If newer Kuwo exposes both SMTC and legacy desktop window, always prefer SMTC for timeline & controls
        bool smtcIsNewKuwo = smtcHas && string.Equals(smtcSourceId, "kuwo_smtc", StringComparison.OrdinalIgnoreCase);

        if (smtcIsNewKuwo)
        {
            _activeEngine = ActiveEngine.Smtc;
            _activeSourceId = smtcSourceId;
            if (smtcPlaying) _lastPlayingEngine = ActiveEngine.Smtc;
            snapshot = smtcSnap;
        }
        else if (smtcPlaying && kuwoPlaying)
        {
            // Both actively playing: prefer whichever just started playing, else last active (defaulting to SMTC)
            bool smtcJustStarted = !_wasSmtcPlaying;
            bool kuwoJustStarted = !_wasKuwoPlaying;

            if (smtcJustStarted && !kuwoJustStarted)
            {
                _activeEngine = ActiveEngine.Smtc;
                _activeSourceId = smtcSourceId;
                _lastPlayingEngine = ActiveEngine.Smtc;
                snapshot = smtcSnap;
            }
            else if (kuwoJustStarted && !smtcJustStarted)
            {
                _activeEngine = ActiveEngine.Kuwo;
                _activeSourceId = _kuwo.Id;
                _lastPlayingEngine = ActiveEngine.Kuwo;
                snapshot = kuwoSnap;
            }
            else if (_lastPlayingEngine == ActiveEngine.Kuwo)
            {
                _activeEngine = ActiveEngine.Kuwo;
                _activeSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else
            {
                _activeEngine = ActiveEngine.Smtc;
                _activeSourceId = smtcSourceId;
                _lastPlayingEngine = ActiveEngine.Smtc;
                snapshot = smtcSnap;
            }
        }
        else if (smtcPlaying)
        {
            _activeEngine = ActiveEngine.Smtc;
            _activeSourceId = smtcSourceId;
            _lastPlayingEngine = ActiveEngine.Smtc;
            snapshot = smtcSnap;
        }
        else if (kuwoPlaying)
        {
            _activeEngine = ActiveEngine.Kuwo;
            _activeSourceId = _kuwo.Id;
            _lastPlayingEngine = ActiveEngine.Kuwo;
            snapshot = kuwoSnap;
        }
        else
        {
            // Neither playing: retain last active player's snapshot if it still has a track
            if (_activeEngine == ActiveEngine.Smtc && smtcHas)
            {
                _activeSourceId = smtcSourceId;
                snapshot = smtcSnap;
            }
            else if (_activeEngine == ActiveEngine.Kuwo && kuwoHas)
            {
                _activeSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else if (smtcHas)
            {
                _activeEngine = ActiveEngine.Smtc;
                _activeSourceId = smtcSourceId;
                snapshot = smtcSnap;
            }
            else if (kuwoHas)
            {
                _activeEngine = ActiveEngine.Kuwo;
                _activeSourceId = _kuwo.Id;
                snapshot = kuwoSnap;
            }
            else
            {
                _activeEngine = ActiveEngine.None;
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
        if (string.IsNullOrEmpty(active)) return null;
        if (string.Equals(active, _kuwo.Id, StringComparison.OrdinalIgnoreCase)) return _kuwo;
        return _smtc;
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
