namespace ShinyCommander.Core.Operations;

/// <summary>
/// Asks a <see cref="ConflictResolver"/> about one clash at a time and remembers the "…all" answers, so the rest of the
/// operation isn't asked again - for work that checks its clashes up front instead of inside <see cref="FileOperationService"/>.
/// </summary>
public sealed class ConflictAnswers(ConflictResolver resolver)
{
    ConflictAction? sticky;

    /// <summary>Overwrite, Skip or KeepBoth - never an "…all" answer. Cancel throws <see cref="OperationCanceledException"/>.</summary>
    public async Task<ConflictAction> AskAsync(FileConflict conflict, CancellationToken ct = default)
    {
        if (this.sticky is { } remembered)
            return Apply(remembered, conflict);

        var action = await resolver(conflict, ct).ConfigureAwait(false);
        switch (action)
        {
            case ConflictAction.OverwriteAll:
                this.sticky = ConflictAction.Overwrite;
                break;

            case ConflictAction.SkipAll:
                this.sticky = ConflictAction.Skip;
                break;

            case ConflictAction.OverwriteAllOlder:
                this.sticky = ConflictAction.OverwriteAllOlder;
                break;

            case ConflictAction.Cancel:
                throw new OperationCanceledException(ct);
        }
        return Apply(this.sticky ?? action, conflict);
    }

    static ConflictAction Apply(ConflictAction action, FileConflict conflict) => action switch
    {
        ConflictAction.OverwriteAllOlder => conflict.TargetModified < conflict.SourceModified ? ConflictAction.Overwrite : ConflictAction.Skip,
        ConflictAction.OverwriteAll => ConflictAction.Overwrite,
        ConflictAction.SkipAll => ConflictAction.Skip,
        _ => action
    };

    /// <summary>The clash between <paramref name="source"/> and an existing <paramref name="target"/>, or null when there is none.</summary>
    public static FileConflict? Between(string source, string target)
    {
        if (!Path.Exists(target))
            return null;

        var src = Info(source);
        var dst = Info(target);
        return new FileConflict(source, Size(src), src.LastWriteTime, target, Size(dst), dst.LastWriteTime);
    }

    static FileSystemInfo Info(string path) => Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

    static long Size(FileSystemInfo info) => info is FileInfo file ? file.Length : 0;
}
