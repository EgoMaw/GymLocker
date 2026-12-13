using System.Runtime.InteropServices;

namespace GymLocker.Core;

/// <summary>
/// Plain file log with simple rotation, so users can attach it to bug reports.
/// </summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    private static StreamWriter? _writer;

    public static string FilePath => Path.Combine(AppInfo.LogDir, "gymlocker.log");

    public static string Environment =>
        $"{AppInfo.Name} {AppInfo.FullVersion} | {RuntimeInformation.OSDescription} | .NET {System.Environment.Version}";

    public static void Info(string msg) => Write("INFO", msg);

    public static void Warn(string msg) => Write("WARN", msg);

    public static void Error(string msg, Exception? e = null) =>
        Write("ERROR", e is null ? msg : $"{msg}\n{e}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {level, -5}  {msg}";
#if DEBUG
        Console.Error.WriteLine(line);
#endif
        lock (Gate)
        {
            try
            {
                if (_writer is null)
                {
                    Directory.CreateDirectory(AppInfo.LogDir);
                    _writer = Open();
                }
                else if (_writer.BaseStream.Length > MaxBytes)
                {
                    _writer.Dispose();
                    _writer = null; // stays null if the reopen below fails, so the next line retries
                    File.Move(FilePath, FilePath + ".1", true);
                    _writer = Open();
                }
                _writer.WriteLine(line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
    }

    private static StreamWriter Open() =>
        new(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };

    /// <summary>Closes the file. A later line opens it again.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    public static string Tail(int lines = 50)
    {
        try
        {
            lock (Gate)
            {
                using var reader = new StreamReader(
                    new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                );
                return string.Join(
                    '\n',
                    reader.ReadToEnd().TrimEnd('\n').Split('\n').TakeLast(lines)
                );
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "(no log file yet)";
        }
    }
}
