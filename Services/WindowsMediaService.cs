using DeezerMiniPlayer.Models;
using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace DeezerMiniPlayer.Services;

[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsMediaService : IMediaService
{
    private readonly object _syncLock = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private Timer? _positionTimer;

    private string? _lastTrackKey;
    private bool _lastTrackHadThumbnail;
    private TimeSpan _anchorPosition = TimeSpan.Zero;
    private DateTimeOffset _anchorUtc = DateTimeOffset.UtcNow;
    private TimeSpan _duration = TimeSpan.Zero;
    private bool _isPlaying;
    private bool _hasActiveSession;
    private bool _isDeezerSession;
    private MediaTrackInfo? _currentTrack;
    private bool _disposed;

    public event Action<MediaTrackInfo?>? TrackChanged;
    public event Action<bool>? PlaybackStateChanged;
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    public event Action<bool, bool>? SessionAvailabilityChanged;

    public MediaTrackInfo? CurrentTrack => _currentTrack;
    public bool IsPlaying => _isPlaying;
    public bool HasActiveSession => _hasActiveSession;
    public bool IsDeezerSession => _isDeezerSession;
    public TimeSpan CurrentDuration => _duration;
    public TimeSpan CurrentPosition => ComputeInterpolatedPosition();

    public async Task InitializeAsync()
    {
        if (_disposed)
            return;

        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_sessionManager is null)
                return;

            _sessionManager.SessionsChanged += OnSessionsChanged;
            _sessionManager.CurrentSessionChanged += OnCurrentSessionChanged;

            _positionTimer = new Timer(OnPositionTimerTick, null, Timeout.Infinite, Timeout.Infinite);

            await SelectBestSessionAsync();
        }
        catch
        {
            UpdateSessionAvailability(false, false);
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        var session = _activeSession;
        if (session is null)
            return;

        try
        {
            await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            // Ignore transient WinRT errors
        }
    }

    public async Task NextAsync()
    {
        var session = _activeSession;
        if (session is null)
            return;

        try
        {
            await session.TrySkipNextAsync();
        }
        catch
        {
            // Ignore transient WinRT errors
        }
    }

    public async Task PreviousAsync()
    {
        var session = _activeSession;
        if (session is null)
            return;

        try
        {
            await session.TrySkipPreviousAsync();
        }
        catch
        {
            // Ignore transient WinRT errors
        }
    }

    public async Task<bool> TrySeekAsync(TimeSpan position)
    {
        var session = _activeSession;
        if (session is null)
            return false;

        var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        TimeSpan dur;
        lock (_syncLock)
        {
            if (_duration > TimeSpan.Zero && clamped > _duration)
                clamped = _duration;

            _anchorPosition = clamped;
            _anchorUtc = DateTimeOffset.UtcNow;
            dur = _duration;
        }

        PositionChanged?.Invoke(clamped, dur);

        try
        {
            return await session.TryChangePlaybackPositionAsync(clamped.Ticks);
        }
        catch
        {
            return false;
        }
    }

    public void SetFallbackDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            return;

        TimeSpan pos;
        TimeSpan dur;
        bool updated = false;

        lock (_syncLock)
        {
            if (_duration <= TimeSpan.Zero)
            {
                _duration = duration;
                updated = true;
            }
            pos = ComputeInterpolatedPositionLocked();
            dur = _duration;
        }

        if (updated)
        {
            PositionChanged?.Invoke(pos, dur);
        }
    }

    public async Task<bool> TryToggleShuffleAsync()
    {
        var session = _activeSession;
        if (session is null)
            return false;

        try
        {
            var info = session.GetPlaybackInfo();
            var current = info.IsShuffleActive ?? false;
            return await session.TryChangeShuffleActiveAsync(!current);
        }
        catch
        {
            return false;
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        _ = SelectBestSessionAsync();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        _ = SelectBestSessionAsync();
    }

    private async Task SelectBestSessionAsync()
    {
        if (_disposed || _sessionManager is null)
            return;

        GlobalSystemMediaTransportControlsSession? targetSession = null;
        bool isDeezer = false;

        try
        {
            var sessions = _sessionManager.GetSessions();
            if (sessions is not null && sessions.Count > 0)
            {
                // Priority 1: Deezer session
                targetSession = sessions.FirstOrDefault(s =>
                    s.SourceAppUserModelId?.Contains("deezer", StringComparison.OrdinalIgnoreCase) == true);

                if (targetSession is not null)
                {
                    isDeezer = true;
                }
                else
                {
                    // Priority 2: Current system session fallback
                    targetSession = _sessionManager.GetCurrentSession() ?? sessions.FirstOrDefault();
                }
            }
        }
        catch
        {
            targetSession = null;
        }

        bool sessionChanged;
        lock (_syncLock)
        {
            sessionChanged = !AreSameSession(_activeSession, targetSession);
            if (sessionChanged)
            {
                DetachSession(_activeSession);
                _activeSession = targetSession;
                AttachSession(_activeSession);
            }
        }

        UpdateSessionAvailability(targetSession is not null, isDeezer);

        if (targetSession is null)
        {
            SetPlayingState(false);
            lock (_syncLock)
            {
                _lastTrackKey = null;
                _lastTrackHadThumbnail = false;
                _currentTrack = null;
                _anchorPosition = TimeSpan.Zero;
                _duration = TimeSpan.Zero;
            }
            TrackChanged?.Invoke(null);
            PositionChanged?.Invoke(TimeSpan.Zero, TimeSpan.Zero);
            return;
        }

        if (sessionChanged || _currentTrack is null)
        {
            await RefreshMediaPropertiesAsync(targetSession);
            RefreshPlaybackInfo(targetSession);
            RefreshTimeline(targetSession, forceEmit: true);
        }
    }

    private static bool AreSameSession(
        GlobalSystemMediaTransportControlsSession? a,
        GlobalSystemMediaTransportControlsSession? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;

        try
        {
            return string.Equals(a.SourceAppUserModelId, b.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
            return;

        try
        {
            session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
        catch
        {
            // Ignore if session closed immediately
        }
    }

    private void DetachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
            return;

        try
        {
            session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }
        catch
        {
            // Ignore if session already disposed
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (_disposed || !ReferenceEquals(sender, _activeSession))
            return;

        _ = RefreshMediaPropertiesAsync(sender);
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed || !ReferenceEquals(sender, _activeSession))
            return;

        RefreshPlaybackInfo(sender);
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (_disposed || !ReferenceEquals(sender, _activeSession))
            return;

        RefreshTimeline(sender, forceEmit: true);
    }

    private async Task RefreshMediaPropertiesAsync(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props is null || _disposed)
                return;

            var title = props.Title?.Trim() ?? string.Empty;
            var artist = props.Artist?.Trim() ?? string.Empty;
            var album = props.AlbumTitle?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(artist))
                return;

            var candidateKey = $"{artist.ToLowerInvariant()}|{title.ToLowerInvariant()}|{album.ToLowerInvariant()}";

            bool needThumbnail;
            lock (_syncLock)
            {
                bool sameTrack = string.Equals(_lastTrackKey, candidateKey, StringComparison.Ordinal);
                if (sameTrack && (_lastTrackHadThumbnail || props.Thumbnail is null))
                {
                    // Skip redundant WinRT stream allocations when Deezer re-emits unchanged MediaProperties
                    return;
                }
                needThumbnail = props.Thumbnail is not null;
            }

            byte[]? thumbnailBytes = null;
            if (needThumbnail && props.Thumbnail is not null)
            {
                try
                {
                    using var ras = await props.Thumbnail.OpenReadAsync();
                    using var stream = ras.AsStreamForRead();
                    using var ms = new MemoryStream((int)Math.Min(ras.Size, 262144));
                    await stream.CopyToAsync(ms, _disposeCts.Token);
                    thumbnailBytes = ms.ToArray();
                }
                catch
                {
                    thumbnailBytes = null;
                }
            }

            var timeline = TryGetTimeline(session);
            var duration = timeline?.EndTime ?? TimeSpan.Zero;
            var appId = session.SourceAppUserModelId ?? string.Empty;
            var isDeezer = appId.Contains("deezer", StringComparison.OrdinalIgnoreCase);

            var track = new MediaTrackInfo(
                title,
                artist,
                album,
                duration,
                appId,
                isDeezer,
                thumbnailBytes);

            bool isNewTrack;
            lock (_syncLock)
            {
                isNewTrack = !string.Equals(_lastTrackKey, track.TrackKey, StringComparison.Ordinal);
                _lastTrackKey = track.TrackKey;
                _lastTrackHadThumbnail = thumbnailBytes is { Length: > 0 };
                // Do not retain raw ThumbnailBytes long-term in _currentTrack after dispatching to UI
                _currentTrack = track with { ThumbnailBytes = null };

                if (isNewTrack)
                {
                    _anchorPosition = TimeSpan.Zero;
                    _anchorUtc = DateTimeOffset.UtcNow;
                    _duration = duration;
                }
            }

            if (isNewTrack)
            {
                RefreshTimeline(session, forceEmit: true);
            }

            TrackChanged?.Invoke(track);
        }
        catch
        {
            // Ignore transient WinRT errors
        }
    }

    private void RefreshPlaybackInfo(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            var playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            SetPlayingState(playing);
            RefreshTimeline(session, forceEmit: false);
        }
        catch
        {
            // Ignore
        }
    }

    private void RefreshTimeline(GlobalSystemMediaTransportControlsSession session, bool forceEmit)
    {
        var timeline = TryGetTimeline(session);
        if (timeline is null)
            return;

        TimeSpan emittedPos;
        TimeSpan emittedDur;

        lock (_syncLock)
        {
            if (timeline.EndTime > TimeSpan.Zero)
            {
                _duration = timeline.EndTime;
            }

            // Only override our local anchor when SMTC reports a meaningful position or updated timestamp
            bool hasValidTimestamp = timeline.LastUpdatedTime > DateTimeOffset.MinValue;
            if (timeline.Position > TimeSpan.Zero || (hasValidTimestamp && timeline.EndTime > TimeSpan.Zero))
            {
                _anchorPosition = timeline.Position;
                _anchorUtc = hasValidTimestamp && timeline.LastUpdatedTime <= DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2)
                    ? timeline.LastUpdatedTime
                    : DateTimeOffset.UtcNow;
            }

            emittedPos = ComputeInterpolatedPositionLocked();
            emittedDur = _duration;
        }

        if (forceEmit)
        {
            PositionChanged?.Invoke(emittedPos, emittedDur);
        }
    }

    private static GlobalSystemMediaTransportControlsSessionTimelineProperties? TryGetTimeline(
        GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetTimelineProperties();
        }
        catch
        {
            return null;
        }
    }

    private void SetPlayingState(bool playing)
    {
        bool changed;
        lock (_syncLock)
        {
            changed = _isPlaying != playing;
            if (changed)
            {
                if (!playing)
                {
                    // Freeze interpolated position when pausing
                    _anchorPosition = ComputeInterpolatedPositionLocked();
                    _anchorUtc = DateTimeOffset.UtcNow;
                }
                else
                {
                    // Resume from frozen position
                    _anchorUtc = DateTimeOffset.UtcNow;
                }

                _isPlaying = playing;
                UpdateTimerStateLocked();
            }
        }

        if (changed)
        {
            PlaybackStateChanged?.Invoke(playing);
        }
    }

    private void UpdateSessionAvailability(bool hasSession, bool isDeezer)
    {
        bool changed;
        lock (_syncLock)
        {
            changed = _hasActiveSession != hasSession || _isDeezerSession != isDeezer;
            _hasActiveSession = hasSession;
            _isDeezerSession = isDeezer;
        }

        if (changed)
        {
            SessionAvailabilityChanged?.Invoke(hasSession, isDeezer);
        }
    }

    private void UpdateTimerStateLocked()
    {
        if (_disposed || _positionTimer is null)
            return;

        if (_isPlaying)
        {
            _positionTimer.Change(0, 250);
        }
        else
        {
            _positionTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void OnPositionTimerTick(object? state)
    {
        if (_disposed)
            return;

        TimeSpan pos;
        TimeSpan dur;
        lock (_syncLock)
        {
            if (!_isPlaying)
                return;

            pos = ComputeInterpolatedPositionLocked();
            dur = _duration;
        }

        PositionChanged?.Invoke(pos, dur);
    }

    private TimeSpan ComputeInterpolatedPosition()
    {
        lock (_syncLock)
        {
            return ComputeInterpolatedPositionLocked();
        }
    }

    private TimeSpan ComputeInterpolatedPositionLocked()
    {
        var pos = _anchorPosition;
        if (_isPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - _anchorUtc;
            if (elapsed > TimeSpan.Zero)
            {
                pos += elapsed;
            }
        }

        if (pos < TimeSpan.Zero)
            pos = TimeSpan.Zero;

        if (_duration > TimeSpan.Zero && pos > _duration)
            pos = _duration;

        return pos;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _disposeCts.Cancel();

        lock (_syncLock)
        {
            _positionTimer?.Dispose();
            _positionTimer = null;

            DetachSession(_activeSession);
            _activeSession = null;

            if (_sessionManager is not null)
            {
                try
                {
                    _sessionManager.SessionsChanged -= OnSessionsChanged;
                    _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged;
                }
                catch
                {
                    // Ignore
                }
                _sessionManager = null;
            }
        }

        _disposeCts.Dispose();
    }
}
