using DeezerMiniPlayer.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.Services;

public sealed partial class LyricsService : ILyricsService
{
    private const int MaxCacheEntries = 16;

    private readonly ConcurrentDictionary<string, LyricsResult> _cache = new(StringComparer.Ordinal);
    private bool _disposed;

    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex LrcTimestampRegex();

    public LyricsService()
    {
    }

    public async Task<LyricsResult> GetLyricsAsync(
        string artist,
        string title,
        string? album,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(title))
            return LyricsResult.Empty;

        var cleanArtist = artist?.Trim() ?? string.Empty;
        var cleanTitle = title.Trim();
        var cleanAlbum = album?.Trim() ?? string.Empty;

        var cacheKey = $"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}|{cleanAlbum.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var result = await FetchExactAsync(cleanArtist, cleanTitle, cleanAlbum, duration, cancellationToken)
                     ?? await FetchSearchFallbackAsync(cleanArtist, cleanTitle, duration, cancellationToken)
                     ?? LyricsResult.Empty;

        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }
        _cache[cacheKey] = result;

        return result;
    }

    private async Task<LyricsResult?> FetchExactAsync(
        string artist,
        string title,
        string album,
        TimeSpan duration,
        CancellationToken ct)
    {
        try
        {
            var queryParts = new List<string>
            {
                $"track_name={Uri.EscapeDataString(title)}"
            };

            if (!string.IsNullOrWhiteSpace(artist))
                queryParts.Add($"artist_name={Uri.EscapeDataString(artist)}");

            if (!string.IsNullOrWhiteSpace(album))
                queryParts.Add($"album_name={Uri.EscapeDataString(album)}");

            if (duration.TotalSeconds >= 1)
                queryParts.Add($"duration={((int)Math.Round(duration.TotalSeconds)).ToString(CultureInfo.InvariantCulture)}");

            var url = "https://lrclib.net/api/get?" + string.Join("&", queryParts);
            using var response = await AppInfo.SharedHttpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var dto = await JsonSerializer.DeserializeAsync<LrcLibResponse>(stream, cancellationToken: ct);
            return dto is null ? null : MapResponse(dto);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<LyricsResult?> FetchSearchFallbackAsync(
        string artist,
        string title,
        TimeSpan duration,
        CancellationToken ct)
    {
        try
        {
            var queryParts = new List<string>
            {
                $"track_name={Uri.EscapeDataString(title)}"
            };

            if (!string.IsNullOrWhiteSpace(artist))
                queryParts.Add($"artist_name={Uri.EscapeDataString(artist)}");

            var url = "https://lrclib.net/api/search?" + string.Join("&", queryParts);
            using var response = await AppInfo.SharedHttpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var candidates = await JsonSerializer.DeserializeAsync<List<LrcLibResponse>>(stream, cancellationToken: ct);
            if (candidates is null || candidates.Count == 0)
                return null;

            // Prefer candidates with synced lyrics, then closest duration match
            var best = candidates
                .OrderByDescending(c => !string.IsNullOrWhiteSpace(c.SyncedLyrics))
                .ThenBy(c => duration.TotalSeconds >= 1 && c.Duration.HasValue
                    ? Math.Abs(c.Duration.Value - duration.TotalSeconds)
                    : 0.0)
                .FirstOrDefault();

            return best is null ? null : MapResponse(best);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static LyricsResult MapResponse(LrcLibResponse dto)
    {
        var synced = ParseLrc(dto.SyncedLyrics);
        return new LyricsResult(
            synced,
            string.IsNullOrWhiteSpace(dto.PlainLyrics) ? null : dto.PlainLyrics.Trim(),
            dto.Instrumental);
    }

    public static IReadOnlyList<LyricLine> ParseLrc(string? lrcContent)
    {
        if (string.IsNullOrWhiteSpace(lrcContent))
            return Array.Empty<LyricLine>();

        var entries = new List<(TimeSpan Timestamp, string Text)>();
        var rawLines = lrcContent.Split('\n');

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            var matches = LrcTimestampRegex().Matches(line);
            if (matches.Count == 0)
                continue;

            var text = LrcTimestampRegex().Replace(line, string.Empty).Trim();
            if (string.IsNullOrEmpty(text))
                continue;

            foreach (Match match in matches)
            {
                if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
                    !int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                {
                    continue;
                }

                int milliseconds = 0;
                if (match.Groups[3].Success)
                {
                    var frac = match.Groups[3].Value;
                    milliseconds = frac.Length switch
                    {
                        1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                        2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                        _ => int.Parse(frac[..3], CultureInfo.InvariantCulture)
                    };
                }

                var ts = new TimeSpan(0, 0, minutes, seconds, milliseconds);
                entries.Add((ts, text));
            }
        }

        entries.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

        var result = new List<LyricLine>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            result.Add(new LyricLine(entries[i].Timestamp, entries[i].Text, i));
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cache.Clear();
    }

    private sealed class LrcLibResponse
    {
        [JsonPropertyName("syncedLyrics")]
        public string? SyncedLyrics { get; set; }

        [JsonPropertyName("plainLyrics")]
        public string? PlainLyrics { get; set; }

        [JsonPropertyName("instrumental")]
        public bool Instrumental { get; set; }

        [JsonPropertyName("duration")]
        public double? Duration { get; set; }
    }
}
