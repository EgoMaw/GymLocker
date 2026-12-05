using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GymLocker.Core;

namespace GymLocker.Views;

/// Small modal windows built in code: confirm, info, error report, help, first-run setup.
public static class Dialogs
{
    private static Window Frame(string title, double width, Control body, params Control[] buttons)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) bar.Children.Add(b);
        var root = new DockPanel { Margin = new Thickness(22) };
        DockPanel.SetDock(bar, Dock.Bottom);
        bar.Margin = new Thickness(0, 16, 0, 0);
        root.Children.Add(bar);
        root.Children.Add(body);
        return new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = root,
        };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    private static TextBlock Text(string text, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };

    private static Button Btn(string label, Action click, bool accent = false)
    {
        var b = new Button { Content = label, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message)
    {
        Window w = null!;
        w = Frame(title, 420, new StackPanel { Children = { Heading(title), Text(message) } },
            Btn("No", () => w.Close(false)), Btn("Yes", () => w.Close(true), true));
        return await w.ShowDialog<bool?>(owner) == true;
    }

    public static Task InfoAsync(Window owner, string title, string message)
    {
        Window w = null!;
        w = Frame(title, 460, new StackPanel { Children = { Heading(title), Text(message) } }, Btn("OK", () => w.Close(), true));
        return w.ShowDialog(owner);
    }

    /// Plain explanation plus a copyable block for a GitHub issue.
    public static Task ErrorReportAsync(Window owner, string doing, string message, string details)
    {
        var report = $"{Log.Environment}\n\nWhat I was doing: {doing}\n\n{message}\n\n" +
                     $"--- technical details ---\n{(details.Length > 0 ? details : "(none)")}\n\n--- recent log ---\n{Log.Tail()}";
        var box = new TextBox
        {
            Text = report, IsReadOnly = true, AcceptsReturn = true, Height = 240, FontSize = 11,
            FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.NoWrap,
        };
        Window w = null!;
        var copy = new Button { Content = "Copy details", MinWidth = 120 };
        copy.Click += async (_, _) =>
        {
            if (w.Clipboard is { } c) await c.SetTextAsync(report);
            copy.Content = "Copied ✓";
        };
        var github = Btn("Report on GitHub", async () =>
        {
            if (w.Clipboard is { } c) await c.SetTextAsync(report);
            Open(w, AppInfo.IssuesUrl);
        });
        w = Frame("GymLocker — something went wrong", 640, new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Something went wrong"), Text(message),
                Text("If this keeps happening, click Copy details, then Report on GitHub, and paste into the box that opens.", 0.7),
                box,
            },
        }, copy, github, Btn("Close", () => w.Close(), true));
        return w.ShowDialog(owner);
    }

    public static Task HelpAsync(Window owner)
    {
        Window w = null!;
        w = Frame("GymLocker — help", 560, new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("GymLocker"),
                Text($"Version {AppInfo.Version}", 0.6),
                Text("1.  Paste a FitGirl game page and click Fetch links (or paste fuckingfast.co links in the Links tab)."),
                Text("2.  Choose where to save it. GymLocker makes a folder named after the game there."),
                Text("3.  Click Add to downloads. You can add more games while others download."),
                Text("When a game finishes, it is unzipped and ready to install. Hover any setting for a short explanation."),
                Text("The first launch downloads a hidden browser once (about 1.3 GB). That is normal."),
                Text("Not affiliated with FitGirl or fuckingfast.co. Use at your own discretion.", 0.6),
            },
        }, Btn("Open log folder", () => Open(w, AppInfo.LogDir)), Btn("Report a problem", () => Open(w, AppInfo.IssuesUrl)),
           Btn("Close", () => w.Close(), true));
        return w.ShowDialog(owner);
    }

    /// Modal progress while `install` runs. Returns false when it failed or was cancelled.
    public static async Task<bool> SetupAsync(Window owner, Func<IProgress<(long Done, long Total)>, CancellationToken, Task> install)
    {
        using var cts = new CancellationTokenSource();
        var status = Text("Downloading the hidden browser GymLocker uses to get download links. This happens once.");
        var bar = new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 10, 0, 0) };
        var count = Text("", 0.7);
        Window w = null!;
        w = Frame("GymLocker — first-time setup", 460, new StackPanel { Children = { Heading("Setting up"), status, bar, count } },
            Btn("Cancel", () => cts.Cancel()));
        w.Closing += (_, _) => cts.Cancel();

        var progress = new Progress<(long Done, long Total)>(p =>
        {
            bar.IsIndeterminate = p.Total == 0;
            bar.Maximum = Math.Max(1, p.Total);
            bar.Value = p.Done;
            count.Text = p.Total > 0 ? $"{Format.Bytes(p.Done)} of {Format.Bytes(p.Total)}" : Format.Bytes(p.Done);
        });
        var shown = w.ShowDialog(owner);
        var ok = false;
        try
        {
            await install(progress, cts.Token);
            ok = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or InvalidDataException)
        {
            Log.Error("First-time setup failed", e);
            Dispatcher.UIThread.Post(() => _ = InfoAsync(owner, "Setup failed",
                $"Couldn't download the browser: {e.Message}\n\nCheck your connection and try again."));
        }
        w.Close();
        await shown;
        return ok;
    }

    public static async void Open(TopLevel from, string pathOrUrl)
    {
        if (from.Launcher is not { } l) return;
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) && uri.Scheme.StartsWith("http"))
            await l.LaunchUriAsync(uri);
        else
            await l.LaunchDirectoryInfoAsync(new DirectoryInfo(pathOrUrl));
    }
}
