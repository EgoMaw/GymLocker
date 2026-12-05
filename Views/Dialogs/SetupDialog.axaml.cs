using Avalonia.Controls;
using Avalonia.Interactivity;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

/// Progress for the first-run browser download. Closing or Cancel cancels `Token`.
public partial class SetupDialog : Window
{
    private readonly CancellationTokenSource _cts = new();

    public SetupDialog()
    {
        InitializeComponent();
        Closing += (_, _) => _cts.Cancel();
        Closed += (_, _) => _cts.Dispose();
    }

    public CancellationToken Token => _cts.Token;

    public IProgress<(long Done, long Total)> Progress => new Progress<(long Done, long Total)>(p =>
    {
        Bar.IsIndeterminate = p.Total == 0;
        Bar.Maximum = Math.Max(1, p.Total);
        Bar.Value = p.Done;
        Count.Text = p.Total > 0 ? $"{Format.Bytes(p.Done)} of {Format.Bytes(p.Total)}" : Format.Bytes(p.Done);
    });

    private void OnCancel(object? sender, RoutedEventArgs e) => _cts.Cancel();
}
