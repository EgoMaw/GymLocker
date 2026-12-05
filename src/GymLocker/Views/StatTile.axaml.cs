using Avalonia;
using Avalonia.Controls;

namespace GymLocker.Views;

/// <summary>
/// One dashboard tile: a small label, a big value and an optional note under it.
/// </summary>
public partial class StatTile : UserControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<
        StatTile,
        string?
    >(nameof(Label));

    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<
        StatTile,
        string?
    >(nameof(Value));

    public static readonly StyledProperty<string?> NoteProperty = AvaloniaProperty.Register<
        StatTile,
        string?
    >(nameof(Note));

    public StatTile() => InitializeComponent();

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string? Note
    {
        get => GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }
}
