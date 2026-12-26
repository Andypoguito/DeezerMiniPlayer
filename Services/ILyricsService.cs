using DeezerMiniPlayer.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.Services;

public interface ILyricsService : IDisposable
{
    Task<LyricsResult> GetLyricsAsync(
        string artist,
        string title,
        string? album,
        TimeSpan duration,
        CancellationToken cancellationToken = default);
}
