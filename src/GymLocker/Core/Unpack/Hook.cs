using GymLocker.Core.Downloads;

namespace GymLocker.Core.Unpack;

/// <summary>
/// The program a game runs once every file is downloaded. Fire and forget: it outlives the app,
/// and only an exit seen while the app runs is reported.
/// </summary>
internal static class Hook
{
    /// <param name="unzip">"ok", "failed" or "off".</param>
    public static void Start(
        Batch batch,
        string path,
        string unzip,
        Action<NoticeKind, string> report
    ) => _ = RunAsync(batch, path, unzip, report);

    private static async Task RunAsync(
        Batch batch,
        string path,
        string unzip,
        Action<NoticeKind, string> report
    )
    {
        var psi = new System.Diagnostics.ProcessStartInfo(path)
        {
            WorkingDirectory = batch.Folder,
            UseShellExecute = false,
            CreateNoWindow = !batch.HookWindow,
            ArgumentList = { batch.Folder, batch.Name },
            Environment =
            {
                ["GYMLOCKER_FOLDER"] = batch.Folder,
                ["GYMLOCKER_NAME"] = batch.Name,
                ["GYMLOCKER_UNZIP"] = unzip,
            },
        };
        int code;
        try
        {
            using var p = System.Diagnostics.Process.Start(psi)!;
            Log.Info($"Hook for {batch.Name} started: {path} (unzip {unzip})");
            await p.WaitForExitAsync();
            code = p.ExitCode;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warn($"Hook for {batch.Name} couldn't start: {e.Message}");
            report(NoticeKind.Error, $"{batch.Name}: couldn't run the hook. {e.Message}");
            return;
        }
        Log.Info($"Hook for {batch.Name} exited with {code}");
        report(
            code == 0 ? NoticeKind.Success : NoticeKind.Error,
            code == 0
                ? $"{batch.Name}: hook finished."
                : $"{batch.Name}: hook failed (exit code {code}). See the log."
        );
    }
}
