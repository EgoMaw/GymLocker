namespace GymLocker.Core.Downloads;

/// <summary>
/// Where a file is. Only <see cref="InAria2"/> states carry an aria2 gid, so a gid can't outlive its download.
/// </summary>
public closed record JobState
{
    public bool Terminal => this is Done or Failed or Stopped;

    public sealed record Queued : JobState;

    /// <summary>
    /// Holds a slot and waits for (or has) a resolver. <paramref name="Again"/>: a re-resolve keeps the
    /// file name so aria2 resumes the partial file.
    /// </summary>
    public sealed record Resolving(string Note, bool Again, bool Busy) : JobState;

    public closed record InAria2(string Gid) : JobState;

    /// <summary><paramref name="Note"/> is empty while bytes flow.</summary>
    public sealed record Downloading(string Gid, string Note) : InAria2(Gid);

    public sealed record Paused(string Gid) : InAria2(Gid);

    public sealed record Done : JobState;

    public sealed record Failed(string Error) : JobState;

    /// <summary>Cancelled by the user, or unfinished when the app last closed. Partial files stay.</summary>
    public sealed record Stopped(string Note) : JobState;
}

/// <summary>
/// A game's options. Renaming never moves <see cref="Folder"/>.
/// </summary>
public sealed record Batch(
    string Name,
    string Folder,
    bool AutoExtract,
    bool DeleteAfter,
    string? Hook = null,
    bool HookWindow = false
);

public sealed record JobView(
    int Id,
    string Url,
    string FileName,
    JobState State,
    long Total,
    long Completed,
    long Speed
)
{
    public string Status =>
        State switch
        {
            JobState.Queued => "Queued",
            JobState.Resolving r => r.Note,
            JobState.Downloading { Note: "" } when Total > 0 => $"{100.0 * Completed / Total:0.0}%",
            JobState.Downloading { Note: "" } => "Starting…",
            JobState.Downloading d => d.Note,
            JobState.Paused => "Paused",
            JobState.Done => "Done",
            JobState.Failed => "Error",
            JobState.Stopped s => s.Note,
        };
}

public sealed record GameView(
    int Id,
    Batch Batch,
    bool Settled,
    string? ExtractStatus,
    IReadOnlyList<JobView> Files,
    IReadOnlyList<string> Skipped
);

public sealed record Snapshot(
    IReadOnlyList<GameView> Games,
    bool Running,
    bool Paused,
    string? Extracting,
    long PeakSpeed
)
{
    public IEnumerable<JobView> Jobs => Games.SelectMany(g => g.Files);
}

public enum NoticeKind
{
    Info,
    Success,
    Error,
}

/// <summary>Buttons a game notice offers; the desktop notification shows them.</summary>
[Flags]
public enum NoticeActions
{
    None = 0,
    Retry = 1,
    Install = 2,
    OpenFolder = 4,
}

/// <summary>
/// Something to tell the user. <paramref name="Game"/> and <paramref name="Title"/> (the game's name)
/// are set for notices about one game; only those reach the desktop.
/// </summary>
public sealed record Notice(
    NoticeKind Kind,
    string Text,
    int? Game = null,
    string? Title = null,
    NoticeActions Actions = NoticeActions.None
);
