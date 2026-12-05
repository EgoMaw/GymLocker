using Avalonia.Controls;
using Avalonia.Interactivity;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

/// <summary>
/// Progress for the first-run browser download. Cancel or closing the window raises `CancelRequested`.
/// </summary>
public partial class SetupDialog : Window
{
    public SetupDialog()
    {
        InitializeComponent();
        Closing += (_, _) => CancelRequested?.Invoke();
    }

    public event Action? CancelRequested;

    public IProgress<(long Done, long Total)> Progress =>
        new Progress<(long Done, long Total)>(p =>
        {
            Bar.IsIndeterminate = p.Total == 0;
            Bar.Maximum = Math.Max(1, p.Total);
            Bar.Value = p.Done;
            Count.Text =
                p.Total > 0
                    ? $"{Format.Bytes(p.Done)} of {Format.Bytes(p.Total)}"
                    : Format.Bytes(p.Done);
        });

    private void OnCancel(object? sender, RoutedEventArgs e) => CancelRequested?.Invoke();
}
