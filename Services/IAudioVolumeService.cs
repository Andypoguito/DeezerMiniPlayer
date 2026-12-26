using System;

namespace DeezerMiniPlayer.Services;

public interface IAudioVolumeService : IDisposable
{
    event Action<float, bool, bool>? VolumeChanged;

    float Volume { get; }
    bool IsMuted { get; }
    bool IsAvailable { get; }

    void RefreshSession();
    void SetVolume(float volume);
    void SetMuted(bool muted);
    void ToggleMute();
}
