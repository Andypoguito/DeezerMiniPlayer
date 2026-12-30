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
using DeezerMiniPlayer.Services;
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

    private const uint WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect lpRect);

    private MainWindowViewModel? _viewModel;
    private readonly DispatcherTimer _hideControlsTimer;
    private readonly DispatcherTimer _volumeCloseTimer;
    private readonly DispatcherTimer _inactivityTimer;
    private readonly DispatcherTimer _smoothScrollTimer;
    private readonly DispatcherTimer _backdropCommitTimer;

    private readonly ScaleTransform _progressScaleTransform = new(0.0, 1.0);
    private readonly ScaleTransform _volumeScaleTransform = new(1.0, 1.0);
    private readonly TranslateTransform _volumeThumbTranslate = new(0.0, 0.0);

    private double _scrollStartY;
    private double _scrollTargetY;
    private DateTime _scrollStartTime;
    private readonly TimeSpan _scrollDuration = TimeSpan.FromMilliseconds(380);
    private DateTime _manualScrollSuppressUntil = DateTime.MinValue;

    private Bitmap? _displayedBaseBackdrop;
    private Bitmap? _pendingTopBackdrop;

    private bool _isPointerOverVolumeBtn;
    private bool _isPointerOverVolumeFlyout;
    private bool _isScrubbingVolume;
    private bool _isIdleHidden;
    private bool _pendingWindowDrag;
    private Point _dragStartPoint;
    private Point _lastPointerPosition;

    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(this, CustomWndProc);
        }

        if (ProgressFillBar is not null)
        {
            ProgressFillBar.RenderTransform = _progressScaleTransform;
        }
        if (VolumeFillBar is not null)
        {
            VolumeFillBar.RenderTransform = _volumeScaleTransform;
        }
        if (VolumeThumb is not null)
        {
            VolumeThumb.RenderTransform = _volumeThumbTranslate;
        }

        Resources["LyricFontSize"] = 16.0;
        Resources["PlainLyricFontSize"] = 13.5;

        _hideControlsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _hideControlsTimer.Tick += OnHideControlsTick;

        _volumeCloseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _volumeCloseTimer.Tick += OnVolumeCloseTick;

        // Auto-hide all persistent overlays (progress bar, controls, title) after 7s of mouse inactivity
        _inactivityTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(7)
        };
        _inactivityTimer.Tick += OnInactivityTick;

        _smoothScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _smoothScrollTimer.Tick += OnSmoothScrollTick;

        _backdropCommitTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(700)
        };
        _backdropCommitTimer.Tick += OnBackdropCommitTick;

        PointerEntered += OnWindowPointerEntered;
        PointerExited += OnWindowPointerExited;
        PointerMoved += OnWindowPointerMoved;
        PointerReleased += OnWindowPointerReleased;
        KeyDown += OnWindowKeyDown;
        PropertyChanged += OnWindowPropertyChanged;
    }

    /// <summary>
    /// Native Win32 WM_NCHITTEST hook: provides effortless 8-direction native Windows edge/corner resizing
    /// while preserving full Windows Aero Snap / Windows 11 Snap Layouts recognition.
    /// </summary>
    private IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest && WindowState == WindowState.Normal)
        {
            if (GetWindowRect(hWnd, out var rect))
            {
                long lp = lParam.ToInt64();
                int screenX = (short)(lp & 0xFFFF);
                int screenY = (short)((lp >> 16) & 0xFFFF);

                double scale = RenderScaling > 0 ? RenderScaling : 1.0;
                int edge = (int)Math.Round(7 * scale);
                int corner = (int)Math.Round(14 * scale);

                bool left = screenX >= rect.Left && screenX < rect.Left + edge;
                bool right = screenX <= rect.Right && screenX > rect.Right - edge;
                bool top = screenY >= rect.Top && screenY < rect.Top + edge;
                bool bottom = screenY <= rect.Bottom && screenY > rect.Bottom - edge;

                bool cLeft = screenX >= rect.Left && screenX < rect.Left + corner;
                bool cRight = screenX <= rect.Right && screenX > rect.Right - corner;
                bool cTop = screenY >= rect.Top && screenY < rect.Top + corner;
                bool cBottom = screenY <= rect.Bottom && screenY > rect.Bottom - corner;

                if ((top && cLeft) || (left && cTop)) { handled = true; return (IntPtr)HtTopLeft; }
                if ((top && cRight) || (right && cTop)) { handled = true; return (IntPtr)HtTopRight; }
                if ((bottom && cLeft) || (left && cBottom)) { handled = true; return (IntPtr)HtBottomLeft; }
                if ((bottom && cRight) || (right && cBottom)) { handled = true; return (IntPtr)HtBottomRight; }
                if (left) { handled = true; return (IntPtr)HtLeft; }
                if (right) { handled = true; return (IntPtr)HtRight; }
                if (top) { handled = true; return (IntPtr)HtTop; }
                if (bottom) { handled = true; return (IntPtr)HtBottom; }
            }
        }

        return IntPtr.Zero;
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
            UpdateVolumeBarVisual();
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNativeWindowCornerPreference(WindowState == WindowState.FullScreen || WindowState == WindowState.Maximized);
        UpdateResponsiveLayout();
        ApplyVisualStates();
        UpdateProgressBarWidth();
        UpdateVolumeBarVisual();
        ResetInactivityTimerAndWake(showHoverControls: IsPointerOver);
    }

    protected override void OnClosed(EventArgs e)
    {
        _hideControlsTimer.Stop();
        _volumeCloseTimer.Stop();
        _inactivityTimer.Stop();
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
            ApplyNativeWindowCornerPreference(isFs || WindowState == WindowState.Maximized);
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

            case nameof(MainWindowViewModel.Volume):
            case nameof(MainWindowViewModel.IsMuted):
                UpdateVolumeBarVisual();
                break;

            case nameof(MainWindowViewModel.IsControlsVisible):
            case nameof(MainWindowViewModel.IsVolumeOpen):
            case nameof(MainWindowViewModel.ShowLyricsTrackInfo):
                ApplyVisualStates();
                break;

            case nameof(MainWindowViewModel.IsFullScreen):
                WindowState = _viewModel.IsFullScreen ? WindowState.FullScreen : WindowState.Normal;
                ApplyNativeWindowCornerPreference(_viewModel.IsFullScreen);
                if (!_viewModel.IsFullScreen && _isIdleHidden)
                {
                    Cursor = Cursor.Default;
                }
                break;
        }
    }

    // GPU-Composited Dithered Apple Music Mesh Crossfade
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

    private void ApplyNativeWindowCornerPreference(bool squareCorners)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
            {
                int pref = squareCorners ? DwmwcpDoNotRound : DwmwcpRound;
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

        double maxArtW = isLyrics ? w * 0.34 : w * 0.54;
        double maxArtH = isLyrics ? h * 0.52 : h * 0.62;
        double artSize = Math.Clamp(Math.Min(maxArtW, maxArtH), 106, 430);

        AlbumArtFrame.Width = artSize;
        AlbumArtFrame.Height = artSize;

        double artCorner = Math.Clamp(artSize * 0.065, 9, 22);
        AlbumArtFrame.CornerRadius = new CornerRadius(artCorner);
        AlbumShadowHost.CornerRadius = new CornerRadius(artCorner);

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

        double lyricFont = Math.Clamp(h * 0.052, 14, 34);
        Resources["LyricFontSize"] = lyricFont;
        Resources["PlainLyricFontSize"] = Math.Clamp(h * 0.042, 13, 24);

        LyricsTitleText.FontSize = Math.Clamp(h * 0.036, 13, 24);
        LyricsArtistText.FontSize = Math.Clamp(h * 0.028, 11.5, 18);
        LyricsTrackInfoPanel.MaxWidth = Math.Max(artSize + 40, 180);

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

    private void UpdateVolumeBarVisual()
    {
        if (VolumeTrackBar is null || VolumeThumb is null)
            return;

        double ratio = (_viewModel is null || _viewModel.IsMuted)
            ? 0.0
            : Math.Clamp(_viewModel.Volume / 100.0, 0.0, 1.0);

        _volumeScaleTransform.ScaleX = 1.0;
        _volumeScaleTransform.ScaleY = ratio;

        double trackHeight = VolumeTrackBar.Height > 1 ? VolumeTrackBar.Height : 104.0;
        double thumbSize = VolumeThumb.Height > 1 ? VolumeThumb.Height : 12.0;
        _volumeThumbTranslate.X = 0.0;
        _volumeThumbTranslate.Y = (trackHeight - thumbSize) * (1.0 - ratio);
    }

    private void OnProgressBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetInactivityTimerAndWake(showHoverControls: true);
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

    // Hover Volume Icon & Interactive Scrub Bar
    private void OnVolumeButtonPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerOverVolumeBtn = true;
        _volumeCloseTimer.Stop();
        _viewModel?.OpenVolumeOnHover();
    }

    private void OnVolumeButtonPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerOverVolumeBtn = false;
        ScheduleVolumeFlyoutClose();
    }

    private void OnVolumeFlyoutPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerOverVolumeFlyout = true;
        _volumeCloseTimer.Stop();
    }

    private void OnVolumeFlyoutPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerOverVolumeFlyout = false;
        ScheduleVolumeFlyoutClose();
    }

    private void ScheduleVolumeFlyoutClose()
    {
        if (_isScrubbingVolume || _isPointerOverVolumeBtn || _isPointerOverVolumeFlyout)
            return;

        _volumeCloseTimer.Stop();
        _volumeCloseTimer.Start();
    }

    private void OnVolumeCloseTick(object? sender, EventArgs e)
    {
        _volumeCloseTimer.Stop();
        if (_isScrubbingVolume || _isPointerOverVolumeBtn || _isPointerOverVolumeFlyout)
            return;

        if (_viewModel is not null)
        {
            _viewModel.IsVolumeOpen = false;
        }
    }

    private void OnVolumeScrubPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetInactivityTimerAndWake(showHoverControls: true);
        if (_viewModel is null || VolumeScrubHitBox is null)
            return;

        if (e.GetCurrentPoint(VolumeScrubHitBox).Properties.IsLeftButtonPressed)
        {
            _isScrubbingVolume = true;
            _volumeCloseTimer.Stop();
            e.Pointer.Capture(VolumeScrubHitBox);
            UpdateVolumeFromPointer(e);
            e.Handled = true;
        }
    }

    private void OnVolumeScrubPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isScrubbingVolume)
            return;

        ResetInactivityTimerAndWake(showHoverControls: true);
        UpdateVolumeFromPointer(e);
        e.Handled = true;
    }

    private void OnVolumeScrubPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isScrubbingVolume)
            return;

        _isScrubbingVolume = false;
        e.Pointer.Capture(null);
        ScheduleVolumeFlyoutClose();
        e.Handled = true;
    }

    private void OnVolumeScrubCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isScrubbingVolume = false;
        ScheduleVolumeFlyoutClose();
    }

    private void UpdateVolumeFromPointer(PointerEventArgs e)
    {
        if (_viewModel is null || VolumeTrackBar is null)
            return;

        double h = VolumeTrackBar.Bounds.Height > 1 ? VolumeTrackBar.Bounds.Height : VolumeTrackBar.Height;
        if (h <= 1)
            return;

        var pt = e.GetPosition(VolumeTrackBar);
        double ratio = Math.Clamp(1.0 - (pt.Y / h), 0.0, 1.0);
        _viewModel.SetVolumeFromRatio(ratio);
    }

    private void ApplyVisualStates()
    {
        if (_viewModel is null)
            return;

        ApplyAlbumTransform();

        if (LyricsPanel is not null)
        {
            LyricsPanel.Opacity = _viewModel.IsLyricsMode ? 1.0 : 0.0;
            LyricsPanel.RenderTransform = TransformOperations.Parse(
                _viewModel.IsLyricsMode ? "translateX(0px)" : "translateX(26px)");
        }

        if (HoverOverlay is not null)
        {
            HoverOverlay.Opacity = _viewModel.IsControlsVisible ? 1.0 : 0.0;
            HoverOverlay.RenderTransform = TransformOperations.Parse(
                _viewModel.IsControlsVisible ? "translateY(0px)" : "translateY(10px)");
        }

        if (WindowControlsOverlay is not null)
        {
            WindowControlsOverlay.Opacity = _viewModel.IsControlsVisible ? 1.0 : 0.0;
            WindowControlsOverlay.RenderTransform = TransformOperations.Parse(
                _viewModel.IsControlsVisible ? "translateY(0px)" : "translateY(-6px)");
        }

        if (VolumeFlyout is not null)
        {
            VolumeFlyout.Opacity = _viewModel.IsVolumeOpen ? 1.0 : 0.0;
            VolumeFlyout.RenderTransform = TransformOperations.Parse(
                _viewModel.IsVolumeOpen ? "translateY(0px)" : "translateY(8px)");
        }

        if (LyricsTrackInfoPanel is not null)
        {
            LyricsTrackInfoPanel.Opacity = (_viewModel.ShowLyricsTrackInfo && !_isIdleHidden) ? 1.0 : 0.0;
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

    // Hover & 7-Second Mouse Inactivity Management
    private void ResetInactivityTimerAndWake(bool showHoverControls)
    {
        _inactivityTimer.Stop();
        _inactivityTimer.Start();

        if (_isIdleHidden)
        {
            _isIdleHidden = false;
            Cursor = Cursor.Default;

            if (ProgressTrackHitBox is not null)
            {
                ProgressTrackHitBox.Opacity = 1.0;
                ProgressTrackHitBox.IsHitTestVisible = true;
            }
            if (LyricsTrackInfoPanel is not null && _viewModel?.ShowLyricsTrackInfo == true)
            {
                LyricsTrackInfoPanel.Opacity = 1.0;
            }
        }

        if (showHoverControls && _viewModel is not null && !_viewModel.IsControlsVisible)
        {
            _viewModel.IsControlsVisible = true;
        }
    }

    private void OnInactivityTick(object? sender, EventArgs e)
    {
        _inactivityTimer.Stop();

        if (_isScrubbingVolume || _viewModel?.IsUpdatePanelOpen == true || ContextMenu?.IsOpen == true)
        {
            _inactivityTimer.Start();
            return;
        }

        _isIdleHidden = true;

        if (_viewModel is not null)
        {
            _viewModel.IsVolumeOpen = false;
            _viewModel.IsControlsVisible = false;
        }

        if (ProgressTrackHitBox is not null)
        {
            ProgressTrackHitBox.Opacity = 0.0;
            ProgressTrackHitBox.IsHitTestVisible = false;
        }

        if (LyricsTrackInfoPanel is not null)
        {
            LyricsTrackInfoPanel.Opacity = 0.0;
        }

        if (_viewModel?.IsFullScreen == true && IsPointerOver)
        {
            Cursor = new Cursor(StandardCursorType.None);
        }
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        var pos = e.GetPosition(this);

        if (_pendingWindowDrag)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _pendingWindowDrag = false;
            }
            else if (Math.Abs(pos.X - _dragStartPoint.X) >= 3.0 || Math.Abs(pos.Y - _dragStartPoint.Y) >= 3.0)
            {
                _pendingWindowDrag = false;
                if (WindowState != WindowState.FullScreen)
                {
                    if (OperatingSystem.IsWindows())
                    {
                        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                        if (hwnd != IntPtr.Zero)
                        {
                            // Native Win32 HTCAPTION drag: activates Windows 10/11 Aero Snap on screen corners, edges & top!
                            ReleaseCapture();
                            SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
                            return;
                        }
                    }

                    // Fallback on non-Windows platforms
                }
            }
        }

        if (Math.Abs(pos.X - _lastPointerPosition.X) < 1.5 &&
            Math.Abs(pos.Y - _lastPointerPosition.Y) < 1.5)
        {
            return;
        }

        _lastPointerPosition = pos;
        _hideControlsTimer.Stop();
        ResetInactivityTimerAndWake(showHoverControls: true);
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pendingWindowDrag = false;
    }

    private void OnWindowPointerEntered(object? sender, PointerEventArgs e)
    {
        _hideControlsTimer.Stop();
        _lastPointerPosition = e.GetPosition(this);
        ResetInactivityTimerAndWake(showHoverControls: true);
    }

    private void OnWindowPointerExited(object? sender, PointerEventArgs e)
    {
        if (ContextMenu?.IsOpen == true || _isScrubbingVolume)
            return;

        _hideControlsTimer.Stop();
        _hideControlsTimer.Start();
    }

    private void OnHideControlsTick(object? sender, EventArgs e)
    {
        _hideControlsTimer.Stop();
        if (IsPointerOver || ContextMenu?.IsOpen == true || _isScrubbingVolume)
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
        ResetInactivityTimerAndWake(showHoverControls: true);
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

    // Native Windows Aero Snap Drag, Double-Click Fullscreen, Volume Wheel & Shortcuts
    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetInactivityTimerAndWake(showHoverControls: true);

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (IsInteractiveSource(e.Source as Visual))
                return;

            if (_viewModel is not null && _viewModel.IsVolumeOpen)
            {
                _viewModel.IsVolumeOpen = false;
            }

            if (WindowState != WindowState.FullScreen && e.ClickCount == 1)
            {
                _pendingWindowDrag = true;
                _dragStartPoint = e.GetPosition(this);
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
            if (current is Button or Slider or ScrollViewer or TextBox ||
                ReferenceEquals(current, ProgressTrackHitBox) ||
                ReferenceEquals(current, VolumeScrubHitBox) ||
                ReferenceEquals(current, VolumeFlyout))
            {
                return true;
            }
            current = current.GetVisualParent();
        }
        return false;
    }

    private void OnVolumeWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        ResetInactivityTimerAndWake(showHoverControls: true);
        if (_viewModel is null)
            return;

        _viewModel.OpenVolumeOnHover();
        _viewModel.AdjustVolumeByDelta(e.Delta.Y * 5.0);
        e.Handled = true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        ResetInactivityTimerAndWake(showHoverControls: IsPointerOver);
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
                Title = AppStrings.PickExeDialogTitle,
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(AppStrings.ExeFileFilterName)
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
        }
    }

    private void OnQuitMenuClick(object? sender, RoutedEventArgs e) => Close();

    private void OnMinimizeButtonClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e) => Close();
}
