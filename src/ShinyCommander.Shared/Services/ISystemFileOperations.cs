namespace ShinyCommander.Services;

/// <summary>
/// Copy and move handed to the operating system's file manager (Finder, Explorer). It runs in a process of its own with
/// the system's progress window and questions, and keeps going if ShinyCommander quits. Optional: a head registers one,
/// and only then does Settings offer it. Only for files and folders on this machine going into a folder as they are.
/// Archives, servers and renames always run here as jobs.
/// </summary>
public interface ISystemFileOperations
{
    /// <summary>Who does the work ("Finder", "Explorer"), shown in Settings.</summary>
    string Name { get; }

    /// <summary>
    /// Copies (or moves) <paramref name="sources"/> into <paramref name="targetDir"/>, completing once the other process
    /// is done. <paramref name="onConflict"/> is asked about clashes the system wouldn't ask about itself. Throws
    /// <see cref="OperationCanceledException"/> when it was stopped, whether here or in the system's window.
    /// </summary>
    Task<OperationResult> TransferAsync(IReadOnlyList<string> sources, string targetDir, bool move, ConflictResolver onConflict);
}
