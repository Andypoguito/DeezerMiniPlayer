using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace DeezerMiniPlayer.ViewModels;

public partial class LyricLineViewModel : ObservableObject
{
    public TimeSpan Timestamp { get; }
    public string Text { get; }
    public int Index { get; }

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isPast;

    public LyricLineViewModel(TimeSpan timestamp, string text, int index)
    {
        Timestamp = timestamp;
        Text = text;
        Index = index;
    }
}
