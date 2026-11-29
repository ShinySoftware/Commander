namespace ShinyCommander.Services;

/// <summary>
/// Files on the system clipboard, both ways: copied (or cut) in Finder, Explorer or a Linux file manager for Primary+V
/// to paste into a panel, and copied (or cut) here with Primary+C / Primary+X for them to paste. Optional - a head
/// registers one, and without it Primary+V only ever pastes text into the command line.
/// </summary>
public interface IFileClipboard
{
    /// <summary>Whether the clipboard holds files. Asked as the key is pressed, so it has to be quick. Called on the UI thread.</summary>
    bool HasFiles { get; }

    /// <summary>Whether files can be cut, to be moved where they're pasted. Explorer and Linux file managers do; Finder doesn't (it moves with ⌥⌘V).</summary>
    bool CanCut { get; }

    /// <summary>Their full paths, and whether they were cut - empty when there are none. Called on the UI thread.</summary>
    Task<ClipboardFiles> GetFilesAsync();

    /// <summary>Puts these files (full local paths) on the clipboard in place of whatever was there, copied or cut. Called on the UI thread.</summary>
    Task SetFilesAsync(IReadOnlyList<string> paths, bool cut);

    /// <summary>Empties the clipboard - cut files once they've been pasted (moved), as Explorer does. Called on the UI thread.</summary>
    void Clear();
}

/// <summary>Files on the clipboard: <see cref="Cut"/> ones are moved where they're pasted, the others copied.</summary>
public sealed record ClipboardFiles(IReadOnlyList<string> Paths, bool Cut)
{
    public static ClipboardFiles None { get; } = new([], false);
}
