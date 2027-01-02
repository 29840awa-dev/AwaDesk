using System.Threading.Tasks;

namespace AwaDesk.Music;

public enum MediaControlAction
{
    TogglePlayPause,
    Previous,
    Next
}

public sealed record MediaControlCapabilities(
    bool CanControl,
    bool CanPlayPause,
    bool CanPrevious,
    bool CanNext,
    bool CanSeek,
    bool CanFocusPlayer,
    string ActiveSource);

public interface IMediaControlProvider
{
    MediaControlCapabilities GetCapabilities();
    Task<bool> ExecuteControlAsync(MediaControlAction action);
    Task<bool> SeekAsync(int positionMs);
    bool TryFocusPlayerWindow();
}
