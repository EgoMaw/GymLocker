namespace GymLocker.Core.Downloads;

public enum JobState
{
    Queued,
    Resolving,
    Downloading,
    Paused,
    Done,
    Error,
    Cancelled,
}

public sealed class Batch(
    string name,
    string folder,
    bool autoExtract,
    bool deleteAfter,
    string? hook = null
)
{
    public string Name { get; } = name;
    public string Folder { get; } = folder;
    public bool AutoExtract { get; } = autoExtract;
    public bool DeleteAfter { get; } = deleteAfter;

    /// <summary>
    /// Program run once every file is downloaded; copied from the default hook when added.
    /// </summary>
    public string? Hook { get; set; } = hook;

    /// <summary>
    /// Set once the batch has been handed to the extractor (or skipped), so it runs once.
    /// </summary>
    internal bool Settled;
    public string? ExtractStatus { get; internal set; }
    internal bool Removed;
}

public sealed record JobView(
    int Id,
    Batch Batch,
    string FileName,
    JobState State,
    string Status,
    long Total,
    long Completed,
    long Speed,
    string? Error
);

public sealed record Snapshot(
    IReadOnlyList<JobView> Jobs,
    bool Running,
    bool Paused,
    long Speed,
    long PeakSpeed,
    long Downloaded,
    int Done,
    int Failed,
    int Resolved
);

public enum NoticeKind
{
    Info,
    Success,
    Error,
}
