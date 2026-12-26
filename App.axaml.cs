using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DeezerMiniPlayer.Services;
using DeezerMiniPlayer.ViewModels;
using DeezerMiniPlayer.Views;
using System;

namespace DeezerMiniPlayer;

public partial class App : Application
{
    private MainWindowViewModel? _mainViewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            IMediaService mediaService = OperatingSystem.IsWindows()
                ? new WindowsMediaService()
                : throw new PlatformNotSupportedException("Seul Windows est implémenté en V1 (architecture prête pour macOS).");

            IAudioVolumeService volumeService = OperatingSystem.IsWindows()
                ? new WindowsDeezerVolumeService()
                : throw new PlatformNotSupportedException("Seul Windows est implémenté en V1.");

            ILyricsService lyricsService = new LyricsService();
            AlbumArtService albumArtService = new AlbumArtService();
            UpdateService updateService = new UpdateService();

            _mainViewModel = new MainWindowViewModel(mediaService, volumeService, lyricsService, albumArtService, updateService);

            desktop.MainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.Exit += (_, _) => _mainViewModel?.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
