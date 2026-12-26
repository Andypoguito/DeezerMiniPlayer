using DeezerMiniPlayer.Models;
using System;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.Services;

public interface IMediaService : IDisposable
{
    event Action<MediaTrackInfo?>? TrackChanged;
    event Action<bool>? PlaybackStateChanged;
    event Action<TimeSpan, TimeSpan>? PositionChanged;
    event Action<bool, bool>? SessionAvailabilityChanged;

    MediaTrackInfo? CurrentTrack { get; }
    bool IsPlaying { get; }
    bool HasActiveSession { get; }
    bool IsDeezerSession { get; }
    TimeSpan CurrentPosition { get; }
    TimeSpan CurrentDuration { get; }

    Task InitializeAsync();
    Task TogglePlayPauseAsync();
    Task NextAsync();
    Task PreviousAsync();
    Task<bool> TrySeekAsync(TimeSpan position);
    void SetFallbackDuration(TimeSpan duration);
    Task<bool> TryToggleShuffleAsync();
}
