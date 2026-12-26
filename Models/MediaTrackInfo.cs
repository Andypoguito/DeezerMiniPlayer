using System;

namespace DeezerMiniPlayer.Models;

public sealed record MediaTrackInfo(
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    string SourceAppId,
    bool IsDeezer,
    byte[]? ThumbnailBytes)
{
    public string TrackKey =>
        $"{Artist.Trim().ToLowerInvariant()}|{Title.Trim().ToLowerInvariant()}|{Album.Trim().ToLowerInvariant()}";
}
