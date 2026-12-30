using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeezerMiniPlayer.Models;
using DeezerMiniPlayer.Services;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IMediaService _mediaService;
    private readonly IAudioVolumeService _volumeService;
    private readonly ILyricsService _lyricsService;
    private readonly AlbumArtService _albumArtService;
    private readonly UpdateService _updateService;

    private CancellationTokenSource? _trackFetchCts;
    private string? _loadedTrackKey;
    private string? _pendingUpdateDownloadUrl;
    private string? _pendingUpdateReleaseUrl;
    private bool _updatingVolumeFromService;
    private bool _disposed;

    public event Action<int>? ActiveLyricIndexChanged;
    public event Action<Bitmap>? BackdropChanged;
    public event Action? RequestCloseApplication;

    // Localized static UI labels (auto-detected from PC language)
    public string AppCreditText => AppStrings.FormatAppCredit(AppInfo.VersionDisplay, AppInfo.Developer);
    public string MenuLyricsModeText => AppStrings.MenuLyricsMode;
    public string MenuAlwaysOnTopText => AppStrings.MenuAlwaysOnTop;
    public string MenuFullScreenText => AppStrings.MenuFullScreen;
    public string MenuUpdatesText => AppStrings.MenuUpdates;
    public string MenuUpdateFromExeText => AppStrings.MenuUpdateFromExe;
    public string MenuQuitText => AppStrings.MenuQuit;

    public string TipLyricsText => AppStrings.TipLyrics;
    public string TipPreviousText => AppStrings.TipPrevious;
    public string TipPlayPauseText => AppStrings.TipPlayPause;
    public string TipNextText => AppStrings.TipNext;
    public string TipMuteText => AppStrings.TipMute;
    public string TipMinimizeText => AppStrings.TipMinimize;
    public string TipFullScreenText => AppStrings.TipFullScreen;
    public string TipCloseText => AppStrings.TipClose;
    public string TipUpdateAvailableText => AppStrings.TipUpdateAvailable;

    public string SearchingLyricsText => AppStrings.SearchingLyrics;
    public string UpdatesTitleText => AppStrings.UpdatesTitle;
    public string GitHubRepoLabelText => AppStrings.GitHubRepoLabel;
    public string CheckGitHubBtnText => AppStrings.CheckGitHubBtn;
    public string FromExeBtnText => AppStrings.FromExeBtn;
    public string InstallUpdateBtnText => AppStrings.FormatInstallNow(LatestUpdateVersion);
    public string VolumeDisplayText => IsMuted ? "0%" : $"{Math.Round(Volume):0}%";

    [ObservableProperty]
    private string _trackTitle = string.Empty;

    [ObservableProperty]
    private string _trackArtist = string.Empty;

    [ObservableProperty]
    private string _trackAlbum = string.Empty;

    [ObservableProperty]
    private Bitmap? _albumArt;

    public Bitmap CurrentBackdrop { get; private set; } = AlbumArtService.CreateMeshBackdropBitmap(null);

    [ObservableProperty]
    private bool _hasTrack;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private double _progressRatio;

    [ObservableProperty]
    private bool _isLyricsMode;

    [ObservableProperty]
    private bool _isControlsVisible;

    [ObservableProperty]
    private bool _isVolumeOpen;

    [ObservableProperty]
    private bool _isAlwaysOnTop;

    [ObservableProperty]
    private bool _isFullScreen;

    [ObservableProperty]
    private double _volume = 100.0;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isVolumeAvailable;

    [ObservableProperty]
    private bool _isLoadingLyrics;

    [ObservableProperty]
    private bool _hasSyncedLyrics;

    [ObservableProperty]
    private bool _hasPlainLyrics;

    [ObservableProperty]
    private string? _plainLyrics;

    [ObservableProperty]
    private string _lyricsStatusMessage = string.Empty;

    [ObservableProperty]
    private int _activeLyricIndex = -1;

    // Update UI State
    [ObservableProperty]
    private bool _isUpdatePanelOpen;

    [ObservableProperty]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    private bool _isBusyUpdating;

    [ObservableProperty]
    private string _latestUpdateVersion = AppInfo.VersionDisplay;

    [ObservableProperty]
    private string _gitHubRepoInput = AppInfo.DefaultGitHubRepo;

    [ObservableProperty]
    private string _updateStatusText = AppStrings.FormatCurrentVersion(AppInfo.VersionDisplay, AppInfo.Developer);

    public ObservableCollection<LyricLineViewModel> SyncedLyrics { get; } = new();

    public bool ShowEmptyLyricsStatus => !IsLoadingLyrics && !HasSyncedLyrics && !HasPlainLyrics && !string.IsNullOrEmpty(LyricsStatusMessage);

    public bool ShowHoverTrackInfo => HasTrack && IsControlsVisible && !IsLyricsMode;

    public bool ShowLyricsTrackInfo => HasTrack && IsLyricsMode;

    public MainWindowViewModel(
        IMediaService mediaService,
        IAudioVolumeService volumeService,
        ILyricsService lyricsService,
        AlbumArtService albumArtService,
        UpdateService updateService)
    {
        _mediaService = mediaService;
        _volumeService = volumeService;
        _lyricsService = lyricsService;
        _albumArtService = albumArtService;
        _updateService = updateService;

        _mediaService.TrackChanged += OnTrackChanged;
        _mediaService.PlaybackStateChanged += OnPlaybackStateChanged;
        _mediaService.PositionChanged += OnPositionChanged;
        _mediaService.SessionAvailabilityChanged += OnSessionAvailabilityChanged;

        _volumeService.VolumeChanged += OnVolumeChanged;

        ApplyVolumeFromService(_volumeService.Volume, _volumeService.IsMuted, _volumeService.IsAvailable);

        _ = InitializeStartupAsync();
    }

    private async Task InitializeStartupAsync()
    {
        await _mediaService.InitializeAsync();

        // Silent one-shot GitHub release check in background
        await Task.Delay(1500);
        if (_disposed)
            return;

        await CheckGitHubSilentAsync();

        // Trim cold startup JIT & TLS buffers once initial network/SMTC setup has settled
        await Task.Delay(1000);
        if (!_disposed)
        {
            MemoryOptimizer.CompactManagedHeap(trimOsWorkingSet: true);
        }
    }

    partial void OnHasTrackChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHoverTrackInfo));
        OnPropertyChanged(nameof(ShowLyricsTrackInfo));
    }

    partial void OnIsControlsVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHoverTrackInfo));
        if (!value)
        {
            IsVolumeOpen = false;
        }
    }

    partial void OnIsLyricsModeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHoverTrackInfo));
        OnPropertyChanged(nameof(ShowLyricsTrackInfo));
    }

    partial void OnIsLoadingLyricsChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyLyricsStatus));
    partial void OnHasSyncedLyricsChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyLyricsStatus));
    partial void OnHasPlainLyricsChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyLyricsStatus));
    partial void OnLyricsStatusMessageChanged(string value) => OnPropertyChanged(nameof(ShowEmptyLyricsStatus));

    partial void OnVolumeChanged(double value)
    {
        OnPropertyChanged(nameof(VolumeDisplayText));
        if (_updatingVolumeFromService)
            return;

        _volumeService.SetVolume((float)(value / 100.0));
    }

    partial void OnIsMutedChanged(bool value) => OnPropertyChanged(nameof(VolumeDisplayText));

    partial void OnLatestUpdateVersionChanged(string value) => OnPropertyChanged(nameof(InstallUpdateBtnText));

    [RelayCommand]
    private Task TogglePlayPauseAsync() => _mediaService.TogglePlayPauseAsync();

    [RelayCommand]
    private Task NextTrackAsync() => _mediaService.NextAsync();

    [RelayCommand]
    private Task PreviousTrackAsync() => _mediaService.PreviousAsync();

    [RelayCommand]
    private void ToggleLyricsMode() => IsLyricsMode = !IsLyricsMode;

    public void OpenVolumeOnHover()
    {
        if (!IsVolumeAvailable)
        {
            _volumeService.RefreshSession();
        }
        IsVolumeOpen = true;
    }

    public void SetVolumeFromRatio(double ratio)
    {
        if (!IsVolumeAvailable)
        {
            _volumeService.RefreshSession();
        }
        Volume = Math.Round(Math.Clamp(ratio, 0.0, 1.0) * 100.0, 1);
    }

    [RelayCommand]
    private void ToggleVolumePopup()
    {
        if (!IsVolumeAvailable)
        {
            _volumeService.RefreshSession();
        }
        IsVolumeOpen = !IsVolumeOpen;
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (!IsVolumeAvailable)
        {
            _volumeService.RefreshSession();
        }
        _volumeService.ToggleMute();
    }

    [RelayCommand]
    private void ToggleAlwaysOnTop() => IsAlwaysOnTop = !IsAlwaysOnTop;

    [RelayCommand]
    private void ToggleFullScreen() => IsFullScreen = !IsFullScreen;

    [RelayCommand]
    private void OpenUpdatePanel()
    {
        IsVolumeOpen = false;
        IsUpdatePanelOpen = true;
    }

    [RelayCommand]
    private void CloseUpdatePanel()
    {
        IsUpdatePanelOpen = false;
    }

    [RelayCommand]
    private async Task CheckGitHubUpdatesAsync()
    {
        if (IsBusyUpdating)
            return;

        var normalized = UpdateService.NormalizeRepoInput(GitHubRepoInput);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            UpdateStatusText = AppStrings.RepoFormatError;
            return;
        }

        _updateService.GitHubRepo = normalized;
        GitHubRepoInput = normalized;
        IsBusyUpdating = true;
        UpdateStatusText = AppStrings.FormatCheckingRepo(normalized);

        try
        {
            var res = await _updateService.CheckGitHubUpdateAsync();
            ApplyUpdateCheckResult(res, showUpToDateMessage: true);
        }
        finally
        {
            IsBusyUpdating = false;
        }
    }

    [RelayCommand]
    private async Task InstallGitHubUpdateAsync()
    {
        if (IsBusyUpdating)
            return;

        if (!string.IsNullOrWhiteSpace(_pendingUpdateDownloadUrl))
        {
            IsBusyUpdating = true;
            UpdateStatusText = AppStrings.FormatDownloadingVersion(LatestUpdateVersion);
            try
            {
                var (ok, err) = await _updateService.DownloadAndApplyGitHubUpdateAsync(_pendingUpdateDownloadUrl);
                if (ok)
                {
                    UpdateStatusText = AppStrings.UpdateRestarting;
                    RequestCloseApplication?.Invoke();
                }
                else
                {
                    UpdateStatusText = err ?? AppStrings.UpdateFailed;
                }
            }
            finally
            {
                IsBusyUpdating = false;
            }
            return;
        }

        if (!string.IsNullOrWhiteSpace(_pendingUpdateReleaseUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _pendingUpdateReleaseUrl,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    public void ApplyLocalExeUpdate(string exeFilePath)
    {
        var (ok, err) = _updateService.ApplyUpdateFromLocalExe(exeFilePath);
        if (ok)
        {
            UpdateStatusText = AppStrings.ApplyingNewVersion;
            RequestCloseApplication?.Invoke();
        }
        else
        {
            IsUpdatePanelOpen = true;
            UpdateStatusText = err ?? AppStrings.InvalidExeFile;
        }
    }

    private async Task CheckGitHubSilentAsync()
    {
        try
        {
            var res = await _updateService.CheckGitHubUpdateAsync();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                    ApplyUpdateCheckResult(res, showUpToDateMessage: false);
            });
        }
        catch
        {
            // Silent check never disturbs user on network failure
        }
    }

    private void ApplyUpdateCheckResult(UpdateCheckResult res, bool showUpToDateMessage)
    {
        if (res.ErrorMessage is not null)
        {
            if (showUpToDateMessage)
                UpdateStatusText = res.ErrorMessage;
            return;
        }

        if (res.IsUpdateAvailable)
        {
            IsUpdateAvailable = true;
            LatestUpdateVersion = res.LatestVersion;
            _pendingUpdateDownloadUrl = res.DownloadUrl;
            _pendingUpdateReleaseUrl = res.ReleasePageUrl;
            UpdateStatusText = AppStrings.FormatNewVersionAvailable(res.LatestVersion);
        }
        else
        {
            IsUpdateAvailable = false;
            if (showUpToDateMessage)
            {
                UpdateStatusText = AppStrings.FormatUpToDate(AppInfo.VersionDisplay);
            }
        }
    }

    public void AdjustVolumeByDelta(double deltaPercent)
    {
        if (!IsVolumeAvailable)
        {
            _volumeService.RefreshSession();
        }

        Volume = Math.Clamp(Volume + deltaPercent, 0.0, 100.0);
    }

    public void SeekToRatio(double ratio)
    {
        var dur = _mediaService.CurrentDuration;
        if (dur <= TimeSpan.Zero)
            return;

        var clampedRatio = Math.Clamp(ratio, 0.0, 1.0);
        var target = TimeSpan.FromTicks((long)(dur.Ticks * clampedRatio));
        _ = _mediaService.TrySeekAsync(target);
    }

    private void OnSessionAvailabilityChanged(bool hasSession, bool isDeezer)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            if (hasSession && !IsVolumeAvailable)
            {
                _volumeService.RefreshSession();
            }
        });
    }

    private void OnPlaybackStateChanged(bool playing)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            IsPlaying = playing;
            if (playing && !IsVolumeAvailable)
            {
                _volumeService.RefreshSession();
            }
        });
    }

    private void OnTrackChanged(MediaTrackInfo? track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            if (track is null)
            {
                HasTrack = false;
                TrackTitle = string.Empty;
                TrackArtist = string.Empty;
                TrackAlbum = string.Empty;
                ProgressRatio = 0.0;
                ReplaceAlbumArt(null, updatePalette: true);
                ClearLyrics(string.Empty);
                _loadedTrackKey = null;
                return;
            }

            HasTrack = true;
            TrackTitle = track.Title;
            TrackArtist = track.Artist;
            TrackAlbum = track.Album;

            _volumeService.SetActiveMediaAppHint(track.SourceAppId);

            bool isNewTrack = !string.Equals(_loadedTrackKey, track.TrackKey, StringComparison.Ordinal);

            if (isNewTrack)
            {
                _loadedTrackKey = track.TrackKey;
                ProgressRatio = 0.0;

                ReplaceAlbumArt(track.ThumbnailBytes, updatePalette: true);
                _ = LoadTrackExtrasAsync(track);
            }
            else if (AlbumArt is null && track.ThumbnailBytes is { Length: > 0 })
            {
                ReplaceAlbumArt(track.ThumbnailBytes, updatePalette: true);
            }
        });
    }

    private void ReplaceAlbumArt(byte[]? imageBytes, bool updatePalette)
    {
        var previous = AlbumArt;

        if (imageBytes is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(imageBytes, writable: false);
                // Decode directly to 380px width (only ~560 KB RGBA instead of 4 MB, MediumQuality avoids Skia cubic mipmap bloat)
                AlbumArt = Bitmap.DecodeToWidth(ms, 380, BitmapInterpolationMode.MediumQuality);
            }
            catch
            {
                AlbumArt = null;
            }
        }
        else
        {
            AlbumArt = null;
        }

        if (updatePalette)
        {
            var nextBackdrop = AlbumArtService.CreateMeshBackdropBitmap(AlbumArt);
            CurrentBackdrop = nextBackdrop;
            BackdropChanged?.Invoke(nextBackdrop);
        }

        if (previous is not null && !ReferenceEquals(previous, AlbumArt))
        {
            previous.Dispose();
            MemoryOptimizer.CompactManagedHeap(trimOsWorkingSet: false);
        }
    }

    private async Task LoadTrackExtrasAsync(MediaTrackInfo track)
    {
        _trackFetchCts?.Cancel();
        _trackFetchCts?.Dispose();
        _trackFetchCts = new CancellationTokenSource();
        var ct = _trackFetchCts.Token;

        var hdCoverTask = FetchAndApplyHdCoverAsync(track, ct);
        var lyricsTask = LoadLyricsForTrackAsync(track, ct);

        await Task.WhenAll(hdCoverTask, lyricsTask);
    }

    private async Task FetchAndApplyHdCoverAsync(MediaTrackInfo track, CancellationToken ct)
    {
        try
        {
            var hd = await _albumArtService.FetchHighResCoverAsync(track.Artist, track.Title, track.Album, ct);
            if (ct.IsCancellationRequested || _disposed || hd is null)
                return;

            if (hd.Duration > TimeSpan.Zero)
            {
                _mediaService.SetFallbackDuration(hd.Duration);
            }

            if (hd.CoverBytes is { Length: > 0 })
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!ct.IsCancellationRequested && !_disposed &&
                        string.Equals(_loadedTrackKey, track.TrackKey, StringComparison.Ordinal))
                    {
                        ReplaceAlbumArt(hd.CoverBytes, updatePalette: true);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private async Task LoadLyricsForTrackAsync(MediaTrackInfo track, CancellationToken ct)
    {
        IsLoadingLyrics = true;
        HasSyncedLyrics = false;
        HasPlainLyrics = false;
        PlainLyrics = null;
        SyncedLyrics.Clear();
        ActiveLyricIndex = -1;
        LyricsStatusMessage = string.Empty;

        try
        {
            var result = await _lyricsService.GetLyricsAsync(
                track.Artist,
                track.Title,
                track.Album,
                track.Duration,
                ct);

            if (ct.IsCancellationRequested || _disposed)
                return;

            IsLoadingLyrics = false;

            if (result.HasSyncedLyrics)
            {
                SyncedLyrics.Clear();
                foreach (var line in result.SyncedLines)
                {
                    SyncedLyrics.Add(new LyricLineViewModel(line.Timestamp, line.Text, line.Index));
                }

                HasSyncedLyrics = true;
                HasPlainLyrics = false;
                UpdateActiveLyricLine(_mediaService.CurrentPosition);
            }
            else if (result.HasPlainLyrics)
            {
                HasSyncedLyrics = false;
                HasPlainLyrics = true;
                PlainLyrics = result.PlainLyrics;
            }
            else if (result.IsInstrumental)
            {
                ClearLyrics(AppStrings.InstrumentalTrack);
            }
            else
            {
                ClearLyrics(AppStrings.LyricsUnavailable);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!ct.IsCancellationRequested && !_disposed)
            {
                IsLoadingLyrics = false;
                ClearLyrics(AppStrings.LyricsUnavailable);
            }
        }
    }

    private void ClearLyrics(string message)
    {
        SyncedLyrics.Clear();
        HasSyncedLyrics = false;
        HasPlainLyrics = false;
        PlainLyrics = null;
        ActiveLyricIndex = -1;
        LyricsStatusMessage = message;
    }

    private void OnPositionChanged(TimeSpan position, TimeSpan duration)
    {
        if (_disposed)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            if (duration > TimeSpan.Zero)
            {
                ProgressRatio = Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0.0, 1.0);
            }
            else
            {
                ProgressRatio = 0.0;
            }

            if (HasSyncedLyrics)
            {
                UpdateActiveLyricLine(position);
            }
        }, DispatcherPriority.Background);
    }

    private void UpdateActiveLyricLine(TimeSpan position)
    {
        if (SyncedLyrics.Count == 0)
            return;

        var adjustedPos = position + TimeSpan.FromMilliseconds(250);
        int targetIndex = -1;

        for (int i = 0; i < SyncedLyrics.Count; i++)
        {
            if (SyncedLyrics[i].Timestamp <= adjustedPos)
                targetIndex = i;
            else
                break;
        }

        if (targetIndex == ActiveLyricIndex)
            return;

        ActiveLyricIndex = targetIndex;

        for (int i = 0; i < SyncedLyrics.Count; i++)
        {
            SyncedLyrics[i].IsActive = i == targetIndex;
            SyncedLyrics[i].IsPast = targetIndex >= 0 && i < targetIndex;
        }

        if (targetIndex >= 0)
        {
            ActiveLyricIndexChanged?.Invoke(targetIndex);
        }
    }

    private void OnVolumeChanged(float volume, bool isMuted, bool isAvailable)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            ApplyVolumeFromService(volume, isMuted, isAvailable);
        });
    }

    private void ApplyVolumeFromService(float volume, bool isMuted, bool isAvailable)
    {
        _updatingVolumeFromService = true;
        try
        {
            Volume = Math.Round(Math.Clamp(volume, 0f, 1f) * 100.0, 1);
            IsMuted = isMuted;
            IsVolumeAvailable = isAvailable;
        }
        finally
        {
            _updatingVolumeFromService = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        _trackFetchCts?.Cancel();
        _trackFetchCts?.Dispose();

        _mediaService.TrackChanged -= OnTrackChanged;
        _mediaService.PlaybackStateChanged -= OnPlaybackStateChanged;
        _mediaService.PositionChanged -= OnPositionChanged;
        _mediaService.SessionAvailabilityChanged -= OnSessionAvailabilityChanged;

        _volumeService.VolumeChanged -= OnVolumeChanged;

        AlbumArt?.Dispose();
        AlbumArt = null;
        CurrentBackdrop?.Dispose();

        _mediaService.Dispose();
        _volumeService.Dispose();
        _lyricsService.Dispose();
        _albumArtService.Dispose();
    }
}
