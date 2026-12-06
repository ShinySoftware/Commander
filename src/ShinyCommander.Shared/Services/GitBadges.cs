using ShinyCommander.Core.Git;

namespace ShinyCommander.Services;

/// <summary>How a git state looks on a row: the letter editors use (M, A, D, R, U, !) in GitHub's colours.</summary>
public static class GitBadges
{
    public static string Letter(GitFileState state) => state switch
    {
        GitFileState.Modified => "M",
        GitFileState.Added => "A",
        GitFileState.Deleted => "D",
        GitFileState.Renamed => "R",
        GitFileState.Untracked => "U",
        GitFileState.Conflicted => "!",
        _ => String.Empty
    };

    // readable on both the light and the dark panel
    public static Color Tint(GitFileState state) => state switch
    {
        GitFileState.Modified => Microsoft.Maui.Graphics.Color.FromArgb("#D29922"),
        GitFileState.Added or GitFileState.Untracked => Microsoft.Maui.Graphics.Color.FromArgb("#2DA44E"),
        GitFileState.Deleted or GitFileState.Conflicted => Microsoft.Maui.Graphics.Color.FromArgb("#E5534B"),
        GitFileState.Renamed => Microsoft.Maui.Graphics.Color.FromArgb("#4C8EDA"),
        _ => Colors.Transparent
    };

    public static string Describe(GitFileState state) => state switch
    {
        GitFileState.Modified => L.Git_StateModified,
        GitFileState.Added => L.Git_StateAdded,
        GitFileState.Deleted => L.Git_StateDeleted,
        GitFileState.Renamed => L.Git_StateRenamed,
        GitFileState.Untracked => L.Git_StateUntracked,
        GitFileState.Conflicted => L.Git_StateConflicted,
        _ => String.Empty
    };

    /// <summary>The panel's pill: "main ↑1 ↓2 · 3".</summary>
    public static string Branch(GitStatus status)
    {
        var parts = new List<string> { status.Branch ?? L.Git_Detached };
        if (status.Ahead > 0)
            parts.Add("\u2191" + status.Ahead);
        if (status.Behind > 0)
            parts.Add("\u2193" + status.Behind);
        if (!status.IsClean)
            parts.Add("\u00B7 " + status.Changes.Count);
        return String.Join(' ', parts);
    }
}
