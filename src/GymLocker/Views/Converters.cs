using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using GymLocker.Core;

namespace GymLocker.Views;

public static class Converters
{
    /// <summary>
    /// File state → one of the State*Brush resources in Styles/AppStyles.axaml.
    /// </summary>
    public static readonly FuncValueConverter<JobState, IBrush?> StateBrush = new(s =>
        Brush(
            s switch
            {
                JobState.Done => "StateDoneBrush",
                JobState.Downloading => "StateActiveBrush",
                JobState.Resolving => "StateBusyBrush",
                JobState.Error => "StateFailedBrush",
                _ => "StateIdleBrush",
            }
        )
    );

    private static IBrush? Brush(string key) =>
        Application.Current?.TryFindResource(key, out var b) == true ? b as IBrush : null;

    public static readonly FuncValueConverter<bool, string> PauseLabel = new(paused =>
        paused ? "Resume all" : "Pause all"
    );
}
