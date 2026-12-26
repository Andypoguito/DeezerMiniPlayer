using Avalonia;
using System;

namespace DeezerMiniPlayer;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                // Hardware GPU acceleration + DirectComposition for locked 60/120/144 FPS animations
                RenderingMode = new[]
                {
                    Win32RenderingMode.AngleEgl,
                    Win32RenderingMode.Wgl,
                    Win32RenderingMode.Software
                },
                CompositionMode = new[]
                {
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface
                }
            })
            .With(new SkiaOptions
            {
                // 12 MB GPU cache: butter-smooth GPU transitions without Avalonia's 96 MB default bloat
                MaxGpuResourceSizeBytes = 12 * 1024 * 1024
            });
}
