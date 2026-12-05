using Avalonia.Data.Converters;
using Avalonia.Media;
using GymLocker.Core;

namespace GymLocker.Views;

public static class Converters
{
    private static readonly IBrush Done = new SolidColorBrush(Color.Parse("#22c55e"));
    private static readonly IBrush Active = new SolidColorBrush(Color.Parse("#3b82f6"));
    private static readonly IBrush Busy = new SolidColorBrush(Color.Parse("#f59e0b"));
    private static readonly IBrush Failed = new SolidColorBrush(Color.Parse("#ef4444"));
    private static readonly IBrush Idle = new SolidColorBrush(Color.Parse("#a1a1aa"));

    public static readonly FuncValueConverter<JobState, IBrush> StateBrush = new(s => s switch
    {
        JobState.Done => Done,
        JobState.Downloading => Active,
        JobState.Resolving => Busy,
        JobState.Error => Failed,
        _ => Idle,
    });

    public static readonly FuncValueConverter<bool, string> PauseLabel = new(paused => paused ? "Resume all" : "Pause all");
}
