using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GymLocker.Core;

/// Plain file log with simple rotation, so users can attach it to bug reports.
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(AppInfo.LogDir, "gymlocker.log");

    public static string Environment =>
        $"GymLocker {AppInfo.Version} | {RuntimeInformation.OSDescription} | .NET {System.Environment.Version}";

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}\n{e}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {level,-5}  {msg}\n";
        Console.Error.Write(line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppInfo.LogDir);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes) File.Move(FilePath, FilePath + ".1", true);
                File.AppendAllText(FilePath, line);
            }
            catch (IOException)
            {
                // Logging must never take the app down.
            }
        }
    }

    public static string Tail(int lines = 50)
    {
        try
        {
            lock (Gate) return string.Join('\n', File.ReadLines(FilePath).TakeLast(lines));
        }
        catch (IOException)
        {
            return "(no log file yet)";
        }
    }
}
