namespace ShinyCommander.Services;

/// <summary>
/// Primary+C / Primary+X / Primary+V for files anywhere a panel can be - on disk, inside an archive, on a server or in
/// a repository - so a file copied in an SFTP panel pastes into an S3 bucket, a zip or the desktop.
/// </summary>
/// <remarks>
/// The system clipboard can only carry files on this machine. Those still go on it (Finder, Explorer and the Linux
/// file managers paste them), and everything else goes on it as text - its paths, one a line - so pasting into an
/// editor gives them too. The paths themselves are kept here, and what's on the system clipboard says whether they
/// still count: once another app (or a copy of text) has replaced it, the files copied here are gone, the way they
/// would be from any clipboard.
/// </remarks>
[Singleton]
public sealed class PanelClipboard(IFileClipboard? system = null, IClipboardText? clipboardText = null)
{
    readonly IClipboardText textClipboard = clipboardText ?? new SystemClipboardText();

    // what was copied here last, and what it left on the system clipboard
    IReadOnlyList<string> paths = [];
    bool cut;
    bool onSystem;
    string? text;

    /// <summary>Files on the clipboard as far as can be told without waiting: ours, or another app's. Called on the UI thread.</summary>
    public bool HasFiles => this.paths.Count > 0 || system?.HasFiles == true;

    /// <summary>Puts files on the clipboard - any panel path - copied, or cut to be moved where they're pasted.</summary>
    public async Task SetAsync(IReadOnlyList<string> items, bool cutting)
    {
        this.paths = items.ToList();
        this.cut = cutting;
        this.onSystem = items.All(IsLocalFile) && system != null;
        this.text = null;

        if (this.onSystem)
        {
            // Finder has no cut: it gets a copy and the move happens when it's pasted here
            await system!.SetFilesAsync(this.paths, cutting && system.CanCut);
            return;
        }

        this.text = String.Join(Environment.NewLine, this.paths);
        try
        {
            await this.textClipboard.SetAsync(this.text);
        }
        catch (Exception ex) when (ex is NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            // no system clipboard on this head - the files are still here to paste
            this.text = null;
        }
    }

    /// <summary>
    /// What a paste would bring: the files copied here while they're still what the system clipboard holds,
    /// otherwise the files another app put there. Empty when there are none. Called on the UI thread.
    /// </summary>
    public async Task<ClipboardFiles> GetAsync()
    {
        if (this.paths.Count > 0 && await this.StillOursAsync())
            return new ClipboardFiles(this.paths, this.cut);

        this.Forget();
        return system is { HasFiles: true } ? await system.GetFilesAsync() : ClipboardFiles.None;
    }

    async Task<bool> StillOursAsync()
    {
        if (this.onSystem)
        {
            // the same files, in another app's hands or still ours
            var files = system!.HasFiles ? await system.GetFilesAsync() : ClipboardFiles.None;
            return files.Paths.Order(StringComparer.Ordinal).SequenceEqual(this.paths.Order(StringComparer.Ordinal), PathComparer);
        }

        if (this.text == null)
            return true;

        try
        {
            var now = await this.textClipboard.GetAsync();
            return now != null && Normalize(now) == Normalize(this.text);
        }
        catch (Exception ex) when (ex is NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>Cut files once they've moved: pasting them again would find nothing where they were.</summary>
    public void Clear()
    {
        var wasOnSystem = this.onSystem;
        this.Forget();
        if (wasOnSystem)
            system?.Clear();
        else
            _ = this.ClearTextAsync();
    }

    /// <summary>The text on the clipboard, or null - what a paste brings when there are no files.</summary>
    public async Task<string?> GetTextAsync()
    {
        try
        {
            return await this.textClipboard.GetAsync();
        }
        catch (Exception ex) when (ex is NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    void Forget()
    {
        this.paths = [];
        this.cut = false;
        this.onSystem = false;
        this.text = null;
    }

    async Task ClearTextAsync()
    {
        try
        {
            await this.textClipboard.SetAsync(null);
        }
        catch (Exception ex) when (ex is NotImplementedException or NotSupportedException or InvalidOperationException)
        {
        }
    }

    static bool IsLocalFile(string path) => !RemotePath.IsRemote(path) && Path.Exists(path);

    // some clipboards turn "\n" into "\r\n" (or drop the last one) on the way through
    static string Normalize(string value) => value.Replace("\r\n", "\n").Trim();

    static IEqualityComparer<string> PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}

/// <summary>The system clipboard's text - MAUI's Clipboard, or one of a test's.</summary>
public interface IClipboardText
{
    /// <summary>The text there, or null.</summary>
    Task<string?> GetAsync();

    Task SetAsync(string? text);
}

sealed class SystemClipboardText : IClipboardText
{
    public async Task<string?> GetAsync() => Clipboard.Default.HasText ? await Clipboard.Default.GetTextAsync() : null;

    public Task SetAsync(string? text) => Clipboard.Default.SetTextAsync(text);
}
