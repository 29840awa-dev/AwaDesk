using System;

namespace AwaDesk.Music;

/// <summary>
/// Abstraction for desktop music player drivers.
/// Stage 1 implements KuwoMusicProvider (Kuwo Music 9.3.9.0);
/// additional players (SMTC, NetEase, QQ) can plug in without touching MusicCoordinator.
/// </summary>
public interface IMusicProvider : IDisposable
{
    string Id { get; }
    bool TryPoll(out PlaybackSnapshot snapshot);
}
