using System;
using System.Net;
using System.Net.Http;

namespace DeezerMiniPlayer;

public static class AppInfo
{
    public const string AppName = "Deezer Mini Player";
    public const string Developer = "Andypoguito";
    public const string VersionDisplay = "0.1";
    public const string AssemblyVersionString = "0.1.0.0";
    public const string DefaultGitHubRepo = "Andypoguito/DeezerMiniPlayer";

    public static Version CurrentVersion { get; } = new(0, 1, 0, 0);

    /// <summary>
    /// Single shared low-footprint HttpClient across Lyrics, AlbumArt, and Update services
    /// to avoid duplicate socket pools, SSL sessions, and buffer allocations.
    /// </summary>
    public static HttpClient SharedHttpClient { get; } = CreateCompactHttpClient();

    private static HttpClient CreateCompactHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DeezerMiniPlayer/{VersionDisplay} ({Developer})");
        return client;
    }
}
