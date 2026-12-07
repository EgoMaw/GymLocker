using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using GymLocker.Core.Downloads;
using GymLocker.ViewModels;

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
                JobState.Failed => "StateFailedBrush",
                _ => "StateIdleBrush",
            }
        )
    );

    /// <summary>
    /// Like <see cref="StateBrush"/>, but a paused file stays blue: the file squares draw a pause mark on it.
    /// </summary>
    public static readonly FuncValueConverter<JobState, IBrush?> SquareBrush = new(s =>
        Brush(
            s switch
            {
                JobState.Done => "StateDoneBrush",
                JobState.InAria2 => "StateActiveBrush",
                JobState.Resolving => "StateBusyBrush",
                JobState.Failed => "StateFailedBrush",
                _ => "StateIdleBrush",
            }
        )
    );

    private static IBrush? Brush(string key) =>
        Application.Current?.TryFindResource(key, out var b) == true ? b as IBrush : null;

    /// <summary>
    /// Checklist row state → its mark and colour (same brushes as file states).
    /// </summary>
    public static readonly FuncValueConverter<RowState, string> RowGlyph = new(s =>
        s switch
        {
            RowState.Ok => "✓",
            RowState.Warn => "!",
            RowState.Bad => "✗",
            _ => "…",
        }
    );

    public static readonly FuncValueConverter<RowState, IBrush?> RowBrush = new(s =>
        Brush(
            s switch
            {
                RowState.Ok => "StateDoneBrush",
                RowState.Warn => "StateBusyBrush",
                RowState.Bad => "StateFailedBrush",
                _ => "StateIdleBrush",
            }
        )
    );

    public static readonly FuncValueConverter<bool, string> PauseLabel = new(paused =>
        paused ? "Resume all" : "Pause all"
    );
}
