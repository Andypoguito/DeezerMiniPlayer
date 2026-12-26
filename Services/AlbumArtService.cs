using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.Services;

public sealed record HighResCoverResult(byte[]? CoverBytes, TimeSpan Duration);

public sealed class AlbumArtService : IDisposable
{
    private const int MaxCacheEntries = 2;
    private const int MeshW = 160;
    private const int MeshH = 100;
    private const int MeshCount = MeshW * MeshH;
    private const int SampleSize = 48;

    // Reusable scratch buffers so mesh generation allocates 0 temporary arrays on the heap
    private static readonly object MeshBufferLock = new();
    private static readonly float[] BufR = new float[MeshCount];
    private static readonly float[] BufG = new float[MeshCount];
    private static readonly float[] BufB = new float[MeshCount];
    private static readonly float[] TmpR = new float[MeshCount];
    private static readonly float[] TmpG = new float[MeshCount];
    private static readonly float[] TmpB = new float[MeshCount];
    private static readonly float[] SrcR = new float[SampleSize * SampleSize];
    private static readonly float[] SrcG = new float[SampleSize * SampleSize];
    private static readonly float[] SrcB = new float[SampleSize * SampleSize];
    private static readonly byte[] SrcBytes = new byte[SampleSize * SampleSize * 4];
    private static readonly byte[] OutBytes = new byte[MeshCount * 4];

    private readonly ConcurrentDictionary<string, HighResCoverResult> _hdCache = new(StringComparer.Ordinal);
    private bool _disposed;

    public async Task<HighResCoverResult?> FetchHighResCoverAsync(
        string artist,
        string title,
        string? album,
        CancellationToken ct = default)
    {
        if (_disposed || (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(album)))
            return null;

        var cleanArtist = artist?.Trim() ?? string.Empty;
        var cleanTitle = title?.Trim() ?? string.Empty;
        var cleanAlbum = album?.Trim() ?? string.Empty;

        var cacheKey = $"{cleanArtist.ToLowerInvariant()}|{cleanAlbum.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}";
        if (_hdCache.TryGetValue(cacheKey, out var cached))
            return cached;

        try
        {
            string query = !string.IsNullOrWhiteSpace(cleanArtist) && !string.IsNullOrWhiteSpace(cleanTitle)
                ? $"artist:\"{cleanArtist}\" track:\"{cleanTitle}\""
                : $"{cleanArtist} {cleanTitle} {cleanAlbum}".Trim();

            var items = await QueryDeezerSearchAsync(query, ct);

            if ((items is null || items.Count == 0) && !string.IsNullOrWhiteSpace(cleanTitle))
            {
                var fallbackQuery = $"{cleanArtist} {cleanTitle}".Trim();
                items = await QueryDeezerSearchAsync(fallbackQuery, ct);
            }

            if (items is null || items.Count == 0)
                return null;

            var best = items
                .OrderByDescending(item =>
                    !string.IsNullOrWhiteSpace(cleanAlbum) &&
                    item.Album?.Title?.Contains(cleanAlbum, StringComparison.OrdinalIgnoreCase) == true)
                .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Album?.CoverXl ?? item.Album?.CoverBig))
                ?? items[0];

            var duration = best.Duration > 0 ? TimeSpan.FromSeconds(best.Duration) : TimeSpan.Zero;
            var coverUrl = best.Album?.CoverBig ?? best.Album?.CoverXl;

            byte[]? bytes = null;
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                bytes = await AppInfo.SharedHttpClient.GetByteArrayAsync(coverUrl, ct);
            }

            var result = new HighResCoverResult(bytes, duration);
            if (bytes is { Length: > 0 })
            {
                if (_hdCache.Count >= MaxCacheEntries)
                    _hdCache.Clear();

                _hdCache[cacheKey] = result;
            }

            return result;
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

    private static async Task<List<DeezerTrackItem>?> QueryDeezerSearchAsync(string query, CancellationToken ct)
    {
        var searchUrl = $"https://api.deezer.com/search?q={Uri.EscapeDataString(query)}&limit=5";
        using var resp = await AppInfo.SharedHttpClient.GetAsync(searchUrl, ct);
        if (!resp.IsSuccessStatusCode)
            return null;

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var payload = await JsonSerializer.DeserializeAsync<DeezerSearchResponse>(stream, cancellationToken: ct);
        return payload?.Data;
    }

    /// <summary>
    /// Generates a studio-grade 32-bit float Gaussian-diffused + vibrancy-boosted + TPDF-dithered
    /// Apple Music mesh backdrop texture (160x100 = only 64 KB RAM, zero heap scratch allocations, zero 8-bit banding).
    /// </summary>
    public static Bitmap CreateMeshBackdropBitmap(Bitmap? albumArt)
    {
        lock (MeshBufferLock)
        {
            const int outW = MeshW;
            const int outH = MeshH;

            if (albumArt is null)
            {
                for (int y = 0; y < outH; y++)
                {
                    float ny = y / (float)(outH - 1);
                    for (int x = 0; x < outW; x++)
                    {
                        float nx = x / (float)(outW - 1);
                        float glow1 = MathF.Exp(-((nx - 0.22f) * (nx - 0.22f) + (ny - 0.24f) * (ny - 0.24f)) * 2.6f);
                        float glow2 = MathF.Exp(-((nx - 0.80f) * (nx - 0.80f) + (ny - 0.78f) * (ny - 0.78f)) * 2.4f);

                        int i = y * outW + x;
                        BufR[i] = 10f + 18f * glow1 + 12f * glow2;
                        BufG[i] = 11f + 20f * glow1 + 13f * glow2;
                        BufB[i] = 16f + 30f * glow1 + 22f * glow2;
                    }
                }

                return PackDitheredBitmapLocked(outW, outH);
            }

            const int srcSize = SampleSize;
            using var scaled = albumArt.CreateScaledBitmap(new PixelSize(srcSize, srcSize), BitmapInterpolationMode.LowQuality);
            int srcStride = srcSize * 4;
            var pin = GCHandle.Alloc(SrcBytes, GCHandleType.Pinned);
            try
            {
                scaled.CopyPixels(new PixelRect(0, 0, srcSize, srcSize), pin.AddrOfPinnedObject(), SrcBytes.Length, srcStride);
            }
            finally
            {
                pin.Free();
            }

            for (int i = 0; i < srcSize * srcSize; i++)
            {
                byte b = SrcBytes[i * 4];
                byte g = SrcBytes[i * 4 + 1];
                byte r = SrcBytes[i * 4 + 2];

                RgbToHsl(r, g, b, out double h, out double s, out double l);

                if (s >= 0.08)
                {
                    if (h >= 42.0 && h <= 74.0)
                        h -= 8.0;

                    s = Math.Clamp(Math.Pow(s, 0.72) * 1.25, 0.25, 0.92);
                }

                l = Math.Clamp(0.10 + (l * 0.42), 0.10, 0.50);

                HslToRgbFloat(h, s, l, out float rf, out float gf, out float bf);
                SrcR[i] = rf;
                SrcG[i] = gf;
                SrcB[i] = bf;
            }

            for (int y = 0; y < outH; y++)
            {
                float v = y / (float)(outH - 1);
                for (int x = 0; x < outW; x++)
                {
                    float u = x / (float)(outW - 1);

                    float warpU = u + 0.07f * MathF.Sin(v * MathF.PI * 1.5f);
                    float warpV = v + 0.07f * MathF.Cos(u * MathF.PI * 1.5f);

                    float su1 = 0.09f + Math.Clamp(warpU, 0f, 1f) * 0.82f;
                    float sv1 = 0.09f + Math.Clamp(warpV, 0f, 1f) * 0.82f;
                    SampleBilinear(SrcR, SrcG, SrcB, srcSize, su1, sv1, out float r1, out float g1, out float b1);

                    float su2 = 0.12f + Math.Clamp(1f - v, 0f, 1f) * 0.76f;
                    float sv2 = 0.12f + Math.Clamp(u, 0f, 1f) * 0.76f;
                    SampleBilinear(SrcR, SrcG, SrcB, srcSize, su2, sv2, out float r2, out float g2, out float b2);

                    int idx = y * outW + x;
                    BufR[idx] = (r1 * 0.70f) + (r2 * 0.30f);
                    BufG[idx] = (g1 * 0.70f) + (g2 * 0.30f);
                    BufB[idx] = (b1 * 0.70f) + (b2 * 0.30f);
                }
            }

            for (int pass = 0; pass < 3; pass++)
            {
                BoxBlurHorizontal(BufR, BufG, BufB, TmpR, TmpG, TmpB, outW, outH, radius: 17);
                BoxBlurVertical(TmpR, TmpG, TmpB, BufR, BufG, BufB, outW, outH, radius: 13);
            }

            for (int y = 0; y < outH; y++)
            {
                float ny = (y / (float)(outH - 1)) - 0.44f;
                float bottomShade = y > outH * 0.62f ? (y - outH * 0.62f) / (outH * 0.38f) : 0f;

                for (int x = 0; x < outW; x++)
                {
                    float nx = (x / (float)(outW - 1)) - 0.50f;
                    float dist2 = (nx * nx * 0.85f) + (ny * ny * 1.05f);
                    float vignette = Math.Clamp(1.04f - (dist2 * 0.55f) - (bottomShade * 0.16f), 0.58f, 1.04f);

                    int idx = y * outW + x;
                    BufR[idx] *= vignette;
                    BufG[idx] *= vignette;
                    BufB[idx] *= vignette;
                }
            }

            return PackDitheredBitmapLocked(outW, outH);
        }
    }

    private static void SampleBilinear(
        float[] rArr,
        float[] gArr,
        float[] bArr,
        int size,
        float u,
        float v,
        out float r,
        out float g,
        out float b)
    {
        float fx = Math.Clamp(u * (size - 1), 0f, size - 1.001f);
        float fy = Math.Clamp(v * (size - 1), 0f, size - 1.001f);
        int x0 = (int)fx;
        int y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, size - 1);
        int y1 = Math.Min(y0 + 1, size - 1);
        float tx = fx - x0;
        float ty = fy - y0;

        int i00 = y0 * size + x0;
        int i10 = y0 * size + x1;
        int i01 = y1 * size + x0;
        int i11 = y1 * size + x1;

        float w00 = (1f - tx) * (1f - ty);
        float w10 = tx * (1f - ty);
        float w01 = (1f - tx) * ty;
        float w11 = tx * ty;

        r = rArr[i00] * w00 + rArr[i10] * w10 + rArr[i01] * w01 + rArr[i11] * w11;
        g = gArr[i00] * w00 + gArr[i10] * w10 + gArr[i01] * w01 + gArr[i11] * w11;
        b = bArr[i00] * w00 + bArr[i10] * w10 + bArr[i01] * w01 + bArr[i11] * w11;
    }

    private static void BoxBlurHorizontal(
        float[] srcR, float[] srcG, float[] srcB,
        float[] dstR, float[] dstG, float[] dstB,
        int w, int h, int radius)
    {
        float inv = 1f / (radius * 2 + 1);
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            float sumR = 0, sumG = 0, sumB = 0;

            for (int rx = -radius; rx <= radius; rx++)
            {
                int cx = Math.Clamp(rx, 0, w - 1);
                sumR += srcR[row + cx];
                sumG += srcG[row + cx];
                sumB += srcB[row + cx];
            }

            for (int x = 0; x < w; x++)
            {
                dstR[row + x] = sumR * inv;
                dstG[row + x] = sumG * inv;
                dstB[row + x] = sumB * inv;

                int outIdx = Math.Clamp(x - radius, 0, w - 1);
                int inIdx = Math.Clamp(x + radius + 1, 0, w - 1);

                sumR += srcR[row + inIdx] - srcR[row + outIdx];
                sumG += srcG[row + inIdx] - srcG[row + outIdx];
                sumB += srcB[row + inIdx] - srcB[row + outIdx];
            }
        }
    }

    private static void BoxBlurVertical(
        float[] srcR, float[] srcG, float[] srcB,
        float[] dstR, float[] dstG, float[] dstB,
        int w, int h, int radius)
    {
        float inv = 1f / (radius * 2 + 1);
        for (int x = 0; x < w; x++)
        {
            float sumR = 0, sumG = 0, sumB = 0;

            for (int ry = -radius; ry <= radius; ry++)
            {
                int cy = Math.Clamp(ry, 0, h - 1);
                int idx = cy * w + x;
                sumR += srcR[idx];
                sumG += srcG[idx];
                sumB += srcB[idx];
            }

            for (int y = 0; y < h; y++)
            {
                int dstIdx = y * w + x;
                dstR[dstIdx] = sumR * inv;
                dstG[dstIdx] = sumG * inv;
                dstB[dstIdx] = sumB * inv;

                int outY = Math.Clamp(y - radius, 0, h - 1) * w + x;
                int inY = Math.Clamp(y + radius + 1, 0, h - 1) * w + x;

                sumR += srcR[inY] - srcR[outY];
                sumG += srcG[inY] - srcG[outY];
                sumB += srcB[inY] - srcB[outY];
            }
        }
    }

    private static Bitmap PackDitheredBitmapLocked(int w, int h)
    {
        var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var fb = wb.Lock();

        int count = w * h;

        uint state = 0x9E3779B9u;
        for (int i = 0; i < count; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            float u1 = (state & 0xFFFFu) / 65535f;

            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            float u2 = (state & 0xFFFFu) / 65535f;

            float dither = (u1 + u2 - 1.0f) * 1.15f;

            OutBytes[i * 4]     = (byte)Math.Clamp((int)MathF.Round(BufB[i] + dither), 0, 255);
            OutBytes[i * 4 + 1] = (byte)Math.Clamp((int)MathF.Round(BufG[i] + dither), 0, 255);
            OutBytes[i * 4 + 2] = (byte)Math.Clamp((int)MathF.Round(BufR[i] + dither), 0, 255);
            OutBytes[i * 4 + 3] = 255;
        }

        if (fb.RowBytes == w * 4)
        {
            Marshal.Copy(OutBytes, 0, fb.Address, OutBytes.Length);
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(OutBytes, y * w * 4, fb.Address + (y * fb.RowBytes), w * 4);
            }
        }

        return wb;
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;

        if (Math.Abs(max - min) < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / d) + (g < b ? 6.0 : 0.0);
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / d) + 2.0;
        else
            h = ((r - g) / d) + 4.0;

        h *= 60.0;
    }

    private static void HslToRgbFloat(double h, double s, double l, out float r, out float g, out float b)
    {
        if (s <= 1e-6)
        {
            float gray = (float)(l * 255.0);
            r = g = b = gray;
            return;
        }

        double q = l < 0.5 ? l * (1.0 + s) : (l + s) - (l * s);
        double p = (2.0 * l) - q;
        double hk = ((h % 360.0) + 360.0) % 360.0 / 360.0;

        r = (float)(HueToRgb(p, q, hk + (1.0 / 3.0)) * 255.0);
        g = (float)(HueToRgb(p, q, hk) * 255.0);
        b = (float)(HueToRgb(p, q, hk - (1.0 / 3.0)) * 255.0);
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0.0) t += 1.0;
        if (t > 1.0) t -= 1.0;
        if (t < 1.0 / 6.0) return p + ((q - p) * 6.0 * t);
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + ((q - p) * ((2.0 / 3.0) - t) * 6.0);
        return p;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _hdCache.Clear();
    }

    private sealed class DeezerSearchResponse
    {
        [JsonPropertyName("data")]
        public List<DeezerTrackItem>? Data { get; set; }
    }

    private sealed class DeezerTrackItem
    {
        [JsonPropertyName("duration")]
        public int Duration { get; set; }

        [JsonPropertyName("album")]
        public DeezerAlbumItem? Album { get; set; }
    }

    private sealed class DeezerAlbumItem
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("cover_xl")]
        public string? CoverXl { get; set; }

        [JsonPropertyName("cover_big")]
        public string? CoverBig { get; set; }
    }
}
