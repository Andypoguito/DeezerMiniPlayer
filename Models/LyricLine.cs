using System;
using System.Collections.Generic;

namespace DeezerMiniPlayer.Models;

public sealed record LyricLine(TimeSpan Timestamp, string Text, int Index);

public sealed record LyricsResult(
    IReadOnlyList<LyricLine> SyncedLines,
    string? PlainLyrics,
    bool IsInstrumental)
{
    public bool HasSyncedLyrics => SyncedLines.Count > 0;
    public bool HasPlainLyrics => !string.IsNullOrWhiteSpace(PlainLyrics);

    public static LyricsResult Empty { get; } = new(Array.Empty<LyricLine>(), null, false);
}
