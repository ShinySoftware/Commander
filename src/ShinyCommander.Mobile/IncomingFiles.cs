namespace ShinyCommander;

/// <summary>
/// Files another app hands over - iOS "Open in / Copy to ShinyCommander", Android Share and Open with. They're copied
/// into a Received folder (the app's Documents on iOS, Download/ShinyCommander on Android) and the active pane opens
/// there. Anything that arrives before the main page is up waits for it.
/// </summary>
public static class IncomingFiles
{
    static string? pendingFolder;

    /// <summary>Raised on the UI thread with the folder files landed in, once something can show it.</summary>
    public static event EventHandler<string>? Arrived;

    public static string Folder
    {
        get
        {
#if ANDROID
            if (StorageAccess.IsGranted)
                return Path.Combine("/storage/emulated/0", "Download", "ShinyCommander");
            return Path.Combine(Android.App.Application.Context.GetExternalFilesDir(null)?.AbsolutePath ?? FileSystem.AppDataDirectory, "Received");
#else
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Received");
#endif
        }
    }

    /// <summary>Copies each (name, content) into the Received folder under a free name. The streams are disposed.</summary>
    public static async Task AcceptAsync(IReadOnlyList<(string Name, Stream Content)> files)
    {
        if (files.Count == 0)
            return;

        var folder = Folder;
        Directory.CreateDirectory(folder);
        foreach (var (name, content) in files)
        {
            await using (content)
            {
                var target = FreeName(folder, Path.GetFileName(name) is { Length: > 0 } n ? n : "file");
                await using var output = File.Create(target);
                await content.CopyToAsync(output);
            }
        }

        MainThread.BeginInvokeOnMainThread(() => Announce(folder));
    }

    static void Announce(string folder)
    {
        if (Arrived == null)
            pendingFolder = folder;
        else
            Arrived(null, folder);
    }

    /// <summary>The main page is up: shows what arrived before it.</summary>
    public static void Flush()
    {
        if (pendingFolder is { } folder && Arrived != null)
        {
            pendingFolder = null;
            Arrived(null, folder);
        }
    }

    // "photo.jpg", "photo (2).jpg", ...
    static string FreeName(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; File.Exists(target) || Directory.Exists(target); i++)
            target = Path.Combine(folder, $"{stem} ({i}){ext}");
        return target;
    }
}
