using System.Text.Json;
using System.Text.Json.Serialization;

namespace GymLocker.Core.Downloads;

/// <summary>
/// The download list on disk, so games survive a restart. Unfinished files come back stopped;
/// re-queuing them resumes from aria2's .aria2 files.
/// </summary>
internal static class QueueStore
{
    internal sealed record JobRecord(string Url, string FileName, bool Done, long Total);

    internal sealed record BatchRecord(
        string Name,
        string Folder,
        bool AutoExtract,
        bool DeleteAfter,
        bool Settled,
        string? ExtractStatus,
        List<JobRecord> Jobs,
        string? Hook = null,
        bool HookWindow = false,
        List<string>? Skipped = null
    );

    public static string FilePath => Path.Combine(AppInfo.ConfigDir, "queue.json");

    public static List<BatchRecord> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(
                    File.ReadAllText(FilePath),
                    QueueJson.Default.ListBatchRecord
                ) ?? []
                : [];
        }
        catch (JsonException e)
        {
            // Keep the damaged file: the next save would otherwise overwrite the whole list.
            Log.Warn($"Queue file unreadable, moved to queue.json.bad: {e.Message}");
            File.Move(FilePath, FilePath + ".bad", true);
            return [];
        }
        catch (IOException e)
        {
            Log.Warn($"Queue file unreadable, starting empty: {e.Message}");
            return [];
        }
    }

    public static string Serialize(List<BatchRecord> batches) =>
        JsonSerializer.Serialize(batches, QueueJson.Default.ListBatchRecord);

    public static void Save(List<BatchRecord> batches) => Write(Serialize(batches));

    public static void Write(string json)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.ConfigDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true); // never leave a half-written queue behind
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Saving the queue failed: {e.Message}");
        }
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower
)]
[JsonSerializable(typeof(List<QueueStore.BatchRecord>))]
internal sealed partial class QueueJson : JsonSerializerContext;
