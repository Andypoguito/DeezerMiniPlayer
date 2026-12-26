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
                OverlayPopups = true,
                // Native OpenGL (Wgl) -> AngleEgl -> Software fallback, with RedirectionSurface (60 Hz render timer)
                // Avoids Windows.UI.Composition uncapped 144/240Hz swapchains & multi-hundred-MB DWM staging buffers!
                RenderingMode = new[]
                {
                    Win32RenderingMode.AngleEgl,
                    Win32RenderingMode.Software
                },
                CompositionMode = new[]
                {
                    // RedirectionSurface uses Avalonia's 60 Hz render timer (strictly capped at 60 FPS, 0 FPS when idle)
                    // and avoids Windows.UI.Composition high-refresh multi-buffer swapchain bloat
                    Win32CompositionMode.RedirectionSurface
                }
            })
            .With(new SkiaOptions
            {
                // Hard 4 MB cap on Skia GPU texture/FBO cache
                MaxGpuResourceSizeBytes = 4 * 1024 * 1024
            });
}
