using System.Threading;
using System.Threading.Tasks;

namespace AwaDesk.Music.Lyrics;

public interface ILyricSource
{
    string Name { get; }
    Task<LyricSearchResult?> FetchAsync(string title, string author, int? targetDurationMs, CancellationToken cancellationToken);
}
