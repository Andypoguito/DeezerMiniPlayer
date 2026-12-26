using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeezerMiniPlayer.ViewModels;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DeezerMiniPlayer.Views;

public partial class MainWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private MainWindowViewModel? _viewModel;
    private readonly DispatcherTimer _hideControlsTimer;
    private readonly DispatcherTimer _smoothScrollTimer;
    private readonly DispatcherTimer _backdropCommitTimer;
    private readonly ScaleTransform _progressScaleTransform = new(0.0, 1.0);

    private double _scrollStartY;
    private double _scrollTargetY;
    private DateTime _scrollStartTime;
    private readonly TimeSpan _scrollDuration = TimeSpan.FromMilliseconds(380);
    private DateTime _manualScrollSuppressUntil = DateTime.MinValue;

    private Bitmap? _displayedBaseBackdrop;
    private Bitmap? _pendingTopBackdrop;

    public MainWindow()
    {
        InitializeComponent();

        if (ProgressFillBar is not null)
        {
            ProgressFillBar.RenderTransform = _progressScaleTransform;
        }

        Resources["LyricFontSize"] = 16.0;
        Resources["PlainLyricFontSize"] = 13.5;

        _hideControlsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _hideControlsTimer.Tick += OnHideControlsTick;

        _smoothScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _smoothScrollTimer.Tick += OnSmoothScrollTick;

        _backdropCommitTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(730)
        };
        _backdropCommitTimer.Tick += OnBackdropCommitTick;

        PointerEntered += OnWindowPointerEntered;
        PointerExited += OnWindowPointerExited;
        KeyDown += OnWindowKeyDown;
        PropertyChanged += OnWindowPropertyChanged;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ActiveLyricIndexChanged -= OnActiveLyricIndexChanged;
            _viewModel.BackdropChanged -= OnBackdropChanged;
            _viewModel.RequestCloseApplication -= Close;
        }

        _viewModel = DataContext as MainWindowViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.ActiveLyricIndexChanged += OnActiveLyricIndexChanged;
            _viewModel.BackdropChanged += OnBackdropChanged;
            _viewModel.RequestCloseApplication += Close;

            ApplyBackdropImmediate(_viewModel.CurrentBackdrop);
            ApplyVisualStates();
            UpdateProgressBarWidth();
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNativeWindowCornerPreference(WindowState == WindowState.FullScreen);
        UpdateResponsiveLayout();
        ApplyVisualStates();
        UpdateProgressBarWidth();
    }

    protected override void OnClosed(EventArgs e)
    {
        _hideControlsTimer.Stop();
        _smoothScrollTimer.Stop();
        _backdropCommitTimer.Stop();

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ActiveLyricIndexChanged -= OnActiveLyricIndexChanged;
            _viewModel.BackdropChanged -= OnBackdropChanged;
            _viewModel.RequestCloseApplication -= Close;
        }

        base.OnClosed(e);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty)
        {
            UpdateResponsiveLayout();
        }
        else if (e.Property == WindowStateProperty && _viewModel is not null)
        {
            var isFs = WindowState == WindowState.FullScreen;
            if (_viewModel.IsFullScreen != isFs)
            {
                _viewModel.IsFullScreen = isFs;
            }
            UpdateWindowChromeForState(isFs);
            UpdateResponsiveLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.IsLyricsMode):
                UpdateResponsiveLayout();
                ApplyVisualStates();
                if (_viewModel.IsLyricsMode && _viewModel.ActiveLyricIndex >= 0)
                {
                    Dispatcher.UIThread.Post(
                        () => ScrollToLyricIndex(_viewModel.ActiveLyricIndex, immediate: false),
                        DispatcherPriority.Loaded);
                }
                break;

            case nameof(MainWindowViewModel.ProgressRatio):
                UpdateProgressBarWidth();
                break;

            case nameof(MainWindowViewModel.IsControlsVisible):
            case nameof(MainWindowViewModel.IsVolumeOpen):
                ApplyVisualStates();
                break;

            case nameof(MainWindowViewModel.IsFullScreen):
                WindowState = _viewModel.IsFullScreen ? WindowState.FullScreen : WindowState.Normal;
                UpdateWindowChromeForState(_viewModel.IsFullScreen);
                break;
        }
    }

    // GPU-Composited Dithered Apple Music Mesh Crossfade (zero CPU per-frame work!)
    private void ApplyBackdropImmediate(Bitmap backdrop)
    {
        _backdropCommitTimer.Stop();
        _displayedBaseBackdrop = backdrop;
        _pendingTopBackdrop = null;

        if (BackdropImageBase is not null)
        {
            BackdropImageBase.Source = backdrop;
        }
        if (BackdropImageTop is not null)
        {
            BackdropImageTop.Opacity = 0.0;
            BackdropImageTop.Source = null;
        }
    }

    private void OnBackdropChanged(Bitmap nextBackdrop)
    {
        if (BackdropImageBase is null || BackdropImageTop is null)
            return;

        // If a previous transition was mid-flight, promote it to base and dispose the older one
        if (_pendingTopBackdrop is not null && !ReferenceEquals(_pendingTopBackdrop, nextBackdrop))
        {
            var retired = _displayedBaseBackdrop;
            _displayedBaseBackdrop = _pendingTopBackdrop;
            BackdropImageBase.Source = _displayedBaseBackdrop;

            if (retired is not null && !ReferenceEquals(retired, _displayedBaseBackdrop) && !ReferenceEquals(retired, _viewModel?.CurrentBackdrop))
            {
                retired.Dispose();
            }
        }

        _backdropCommitTimer.Stop();
        _pendingTopBackdrop = nextBackdrop;
        BackdropImageTop.Source = nextBackdrop;
        BackdropImageTop.Opacity = 1.0;
        _backdropCommitTimer.Start();
    }

    private void OnBackdropCommitTick(object? sender, EventArgs e)
    {
        _backdropCommitTimer.Stop();
        if (_pendingTopBackdrop is null || BackdropImageBase is null || BackdropImageTop is null)
            return;

        var retired = _displayedBaseBackdrop;
        _displayedBaseBackdrop = _pendingTopBackdrop;
        _pendingTopBackdrop = null;

        BackdropImageBase.Source = _displayedBaseBackdrop;

        // Snap top layer back to transparent without visual flash since base now holds the exact same texture
        var savedTransitions = BackdropImageTop.Transitions;
        BackdropImageTop.Transitions = null;
        BackdropImageTop.Opacity = 0.0;
        BackdropImageTop.Source = null;
        BackdropImageTop.Transitions = savedTransitions;

        if (retired is not null && !ReferenceEquals(retired, _displayedBaseBackdrop) && !ReferenceEquals(retired, _viewModel?.CurrentBackdrop))
        {
            retired.Dispose();
        }
    }

    private void UpdateWindowChromeForState(bool isFullScreen)
    {
        ApplyNativeWindowCornerPreference(isFullScreen);
    }

    private void ApplyNativeWindowCornerPreference(bool isFullScreen)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
            {
                int pref = isFullScreen ? DwmwcpDoNotRound : DwmwcpRound;
                _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
            }
        }
        catch
        {
        }
    }

    private void UpdateResponsiveLayout()
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 10 || h <= 10 || AlbumArtFrame is null || LyricsPanel is null)
            return;

        bool isLyrics = _viewModel?.IsLyricsMode == true;

        // Scale artwork cleanly from compact mini-player up to fullscreen Apple Music view
        double maxArtW = isLyrics ? w * 0.34 : w * 0.54;
        double maxArtH = isLyrics ? h * 0.52 : h * 0.62;
        double artSize = Math.Clamp(Math.Min(maxArtW, maxArtH), 106, 430);

        AlbumArtFrame.Width = artSize;
        AlbumArtFrame.Height = artSize;

        double artCorner = Math.Clamp(artSize * 0.065, 9, 22);
        AlbumArtFrame.CornerRadius = new CornerRadius(artCorner);
        AlbumShadowHost.CornerRadius = new CornerRadius(artCorner);

        // Progress bar width: wider than artwork in centered mode (like user's sketch), aligned to artwork width in lyrics mode
        if (ProgressTrackBar is not null)
        {
            double barWidth = isLyrics
                ? artSize
                : Math.Clamp(artSize * 1.48, 145, Math.Min(w * 0.66, 620));

            double barHeight = Math.Clamp(h * 0.007, 3.5, 5.5);
            ProgressTrackBar.Width = barWidth;
            ProgressTrackBar.Height = barHeight;
            ProgressTrackBar.CornerRadius = new CornerRadius(barHeight * 0.5);
            UpdateProgressBarWidth();
        }

        // Scale transport glyphs proportionally on large / fullscreen windows
        double playSize = Math.Clamp(h * 0.045, 23, 32);
        double skipSize = Math.Clamp(h * 0.036, 18, 25);
        double sideIconSize = Math.Clamp(h * 0.032, 17, 22);

        if (PlayIcon is not null && PauseIcon is not null)
        {
            PlayIcon.Width = PlayIcon.Height = playSize;
            PauseIcon.Width = PauseIcon.Height = playSize;
        }
        if (PrevIcon is not null && NextIcon is not null)
        {
            PrevIcon.Width = PrevIcon.Height = skipSize;
            NextIcon.Width = NextIcon.Height = skipSize;
        }
        if (LyricsIcon is not null && VolActiveIcon is not null && VolMutedIcon is not null)
        {
            LyricsIcon.Width = LyricsIcon.Height = sideIconSize;
            VolActiveIcon.Width = VolActiveIcon.Height = sideIconSize;
            VolMutedIcon.Width = VolMutedIcon.Height = sideIconSize;
        }

        // Scale metadata & lyrics typography smoothly with window size
        double lyricFont = Math.Clamp(h * 0.052, 14, 34);
        Resources["LyricFontSize"] = lyricFont;
        Resources["PlainLyricFontSize"] = Math.Clamp(h * 0.042, 13, 24);

        LyricsTitleText.FontSize = Math.Clamp(h * 0.036, 13, 24);
        LyricsArtistText.FontSize = Math.Clamp(h * 0.028, 11.5, 18);
        LyricsTrackInfoPanel.MaxWidth = Math.Max(artSize + 40, 180);

        // Size right-hand lyrics column
        double lyricsWidth = Math.Clamp(w * 0.50, 160, w * 0.56);
        LyricsPanel.Width = lyricsWidth;
        LyricsPanel.Margin = new Thickness(0, Math.Clamp(h * 0.05, 14, 48), Math.Clamp(w * 0.04, 16, 64), 60);

        ApplyAlbumTransform();
    }

    private void UpdateProgressBarWidth()
    {
        double ratio = Math.Clamp(_viewModel?.ProgressRatio ?? 0.0, 0.0, 1.0);
        if (Math.Abs(_progressScaleTransform.ScaleX - ratio) >= 0.001)
        {
            _progressScaleTransform.ScaleX = ratio;
        }
    }

    private void OnProgressBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || ProgressTrackBar is null)
            return;

        if (e.GetCurrentPoint(ProgressTrackBar).Properties.IsLeftButtonPressed && ProgressTrackBar.Width > 1)
        {
            var pt = e.GetPosition(ProgressTrackBar);
            double ratio = Math.Clamp(pt.X / ProgressTrackBar.Width, 0.0, 1.0);
            _viewModel.SeekToRatio(ratio);
            e.Handled = true;
        }
    }

    private void ApplyVisualStates()
    {
        if (_viewModel is null)
            return;

        ApplyAlbumTransform();

        // State 2: Lyrics panel fade + slide
        if (LyricsPanel is not null)
        {
            LyricsPanel.Opacity = _viewModel.IsLyricsMode ? 1.0 : 0.0;
            LyricsPanel.RenderTransform = TransformOperations.Parse(
                _viewModel.IsLyricsMode ? "translateX(0px)" : "translateX(26px)");
        }

        // State 3: Bottom hover controls
        if (HoverOverlay is not null)
        {
            HoverOverlay.Opacity = _viewModel.IsControlsVisible ? 1.0 : 0.0;
            HoverOverlay.RenderTransform = TransformOperations.Parse(
                _viewModel.IsControlsVisible ? "translateY(0px)" : "translateY(10px)");
        }

        // Top-right minimalist window controls (visible on hover)
        if (WindowControlsOverlay is not null)
        {
            WindowControlsOverlay.Opacity = _viewModel.IsControlsVisible ? 1.0 : 0.0;
            WindowControlsOverlay.RenderTransform = TransformOperations.Parse(
                _viewModel.IsControlsVisible ? "translateY(0px)" : "translateY(-6px)");
        }

        // Volume flyout pill
        if (VolumeFlyout is not null)
        {
            VolumeFlyout.Opacity = _viewModel.IsVolumeOpen ? 1.0 : 0.0;
            VolumeFlyout.RenderTransform = TransformOperations.Parse(
                _viewModel.IsVolumeOpen ? "translateY(0px)" : "translateY(8px)");
        }
    }

    private void ApplyAlbumTransform()
    {
        if (AlbumContainer is null || Bounds.Width <= 10)
            return;

        bool isLyrics = _viewModel?.IsLyricsMode == true;
        bool isHover = _viewModel?.IsControlsVisible == true;

        double shiftX = isLyrics ? -(Bounds.Width * 0.24) : 0.0;
        double shiftY = (!isLyrics && isHover) ? -Math.Clamp(Bounds.Height * 0.045, 7, 18) : 0.0;

        AlbumContainer.RenderTransform = TransformOperations.Parse(
            string.Format(CultureInfo.InvariantCulture, "translate({0:0.##}px, {1:0.##}px)", shiftX, shiftY));
    }

    // Hover state management
    private void OnWindowPointerEntered(object? sender, PointerEventArgs e)
    {
        _hideControlsTimer.Stop();
        if (_viewModel is not null)
        {
            _viewModel.IsControlsVisible = true;
        }
    }

    private void OnWindowPointerExited(object? sender, PointerEventArgs e)
    {
        if (ContextMenu?.IsOpen == true)
            return;

        _hideControlsTimer.Stop();
        _hideControlsTimer.Start();
    }

    private void OnHideControlsTick(object? sender, EventArgs e)
    {
        _hideControlsTimer.Stop();
        if (IsPointerOver || ContextMenu?.IsOpen == true)
            return;

        if (_viewModel is not null)
        {
            _viewModel.IsControlsVisible = false;
        }
    }

    // Smooth auto-scrolling for synced lyrics
    private void OnActiveLyricIndexChanged(int index)
    {
        if (_viewModel?.IsLyricsMode != true)
            return;

        if (DateTime.UtcNow < _manualScrollSuppressUntil)
            return;

        Dispatcher.UIThread.Post(() => ScrollToLyricIndex(index, immediate: false), DispatcherPriority.Background);
    }

    private void OnLyricsManualScroll(object? sender, PointerWheelEventArgs e)
    {
        _smoothScrollTimer.Stop();
        _manualScrollSuppressUntil = DateTime.UtcNow.AddSeconds(4);
    }

    private void ScrollToLyricIndex(int index, bool immediate)
    {
        if (LyricsScrollViewer is null || LyricsItemsControl is null || index < 0)
            return;

        var container = LyricsItemsControl.ContainerFromIndex(index);
        if (container is null)
            return;

        var pos = container.TranslatePoint(new Point(0, 0), LyricsItemsControl);
        if (pos is null)
            return;

        double viewportH = LyricsScrollViewer.Viewport.Height;
        double targetY = pos.Value.Y + LyricsItemsControl.Margin.Top - (viewportH * 0.42) + (container.Bounds.Height * 0.5);
        double maxScrollY = Math.Max(0, LyricsScrollViewer.Extent.Height - viewportH);
        targetY = Math.Clamp(targetY, 0, maxScrollY);

        if (immediate || Math.Abs(targetY - LyricsScrollViewer.Offset.Y) < 1.5)
        {
            _smoothScrollTimer.Stop();
            LyricsScrollViewer.Offset = new Vector(0, targetY);
            return;
        }

        _scrollStartY = LyricsScrollViewer.Offset.Y;
        _scrollTargetY = targetY;
        _scrollStartTime = DateTime.UtcNow;

        if (!_smoothScrollTimer.IsEnabled)
        {
            _smoothScrollTimer.Start();
        }
    }

    private void OnSmoothScrollTick(object? sender, EventArgs e)
    {
        if (LyricsScrollViewer is null)
        {
            _smoothScrollTimer.Stop();
            return;
        }

        var elapsed = DateTime.UtcNow - _scrollStartTime;
        double t = Math.Clamp(elapsed.TotalMilliseconds / _scrollDuration.TotalMilliseconds, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
        double currentY = _scrollStartY + ((_scrollTargetY - _scrollStartY) * eased);

        LyricsScrollViewer.Offset = new Vector(0, currentY);

        if (t >= 1.0)
        {
            _smoothScrollTimer.Stop();
        }
    }

    // Drag, double-click fullscreen, volume wheel & keyboard shortcuts
    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (IsInteractiveSource(e.Source as Visual))
                return;

            if (_viewModel is not null && _viewModel.IsVolumeOpen)
            {
                _viewModel.IsVolumeOpen = false;
            }

            if (WindowState == WindowState.Normal)
            {
                BeginMoveDrag(e);
            }
        }
    }

    private void OnRootDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInteractiveSource(e.Source as Visual))
            return;

        if (_viewModel is not null)
        {
            _viewModel.ToggleFullScreenCommand.Execute(null);
        }
    }

    private bool IsInteractiveSource(Visual? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Button or Slider or ScrollViewer or TextBox || ReferenceEquals(current, ProgressTrackHitBox))
                return true;
            current = current.GetVisualParent();
        }
        return false;
    }

    private void OnVolumeWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel is null)
            return;

        _viewModel.AdjustVolumeByDelta(e.Delta.Y * 5.0);
        e.Handled = true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
            return;

        if (e.Source is TextBox)
        {
            if (e.Key == Key.Escape && _viewModel.IsUpdatePanelOpen)
            {
                _viewModel.IsUpdatePanelOpen = false;
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape && _viewModel.IsUpdatePanelOpen)
        {
            _viewModel.IsUpdatePanelOpen = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F11)
        {
            _viewModel.ToggleFullScreenCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsFullScreen)
        {
            _viewModel.IsFullScreen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.L)
        {
            _viewModel.ToggleLyricsModeCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            _viewModel.TogglePlayPauseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.T && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _viewModel.ToggleAlwaysOnTopCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void OnPickLocalExeUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || StorageProvider is null)
            return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Sélectionner la nouvelle version (.exe)",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Exécutable Windows (.exe)")
                    {
                        Patterns = new[] { "*.exe" }
                    }
                }
            });

            if (files.Count > 0)
            {
                var localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(localPath))
                {
                    _viewModel.ApplyLocalExeUpdate(localPath);
                }
            }
        }
        catch
        {
            // Ignore picker cancellation
        }
    }

    private void OnQuitMenuClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnMinimizeButtonClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    // Frameless resize handlers
    private void OnResizeNorth(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.North, e);
    private void OnResizeSouth(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.South, e);
    private void OnResizeWest(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.West, e);
    private void OnResizeEast(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.East, e);
    private void OnResizeNorthWest(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.NorthWest, e);
    private void OnResizeNorthEast(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.NorthEast, e);
    private void OnResizeSouthWest(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.SouthWest, e);
    private void OnResizeSouthEast(object? sender, PointerPressedEventArgs e) => StartResize(WindowEdge.SouthEast, e);

    private void StartResize(WindowEdge edge, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Normal && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginResizeDrag(edge, e);
            e.Handled = true;
        }
    }
}
