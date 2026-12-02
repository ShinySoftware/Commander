using System.Text.Json;
using ShinyCommander.Core.Models;
using ShinyCommander.Core.Platform;
#if IOS
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
#endif

namespace ShinyCommander;

/// <summary>
/// Folders picked with Add Folder (iOS): iCloud Drive, On My iPhone, a OneDrive / Dropbox / Google Drive folder, a
/// USB drive or a server added in the Files app. iOS hands out a security-scoped URL - kept as a bookmark so it opens
/// again next launch - and while access is held it's an ordinary folder path, so the panes, copy, move, archives and
/// the share server all work on it unchanged. They show up as places (DriveService.ExtraPlaces): in the flyout, the
/// copy / move destinations and the folder tree.
/// </summary>
public static class FolderBookmarks
{
    const string StoreKey = "mobile.folderBookmarks";

    sealed record Saved(string Name, string Bookmark);

    // path -> name, for the folders resolved (and being accessed) this run
    static readonly Dictionary<string, string> open = new(StringComparer.Ordinal);

#if IOS
    public static bool IsSupported => true;
#else
    // Android browses shared storage directly (All files access); its picker (SAF) comes with content:// support
    public static bool IsSupported => false;
#endif

    public static bool Contains(string path) => open.ContainsKey(path);

    /// <summary>Resolves the saved bookmarks and takes access - once, at startup, before anything lists places.</summary>
    public static void Load()
    {
        DriveService.ExtraPlaces = Places;
#if IOS
        foreach (var saved in Read())
        {
            var path = Resolve(saved.Bookmark);
            if (path != null)
                open[path] = saved.Name;
        }
#endif
    }

    static IEnumerable<DriveEntry> Places() => open.Select(x => DriveService.FromPath(x.Value, x.Key, x.Value, DriveKind.Cloud));

    static List<Saved> Read()
    {
        try
        {
            var json = Preferences.Default.Get(StoreKey, String.Empty);
            return json.Length == 0 ? [] : JsonSerializer.Deserialize<List<Saved>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    static void Write(List<Saved> saved) => Preferences.Default.Set(StoreKey, JsonSerializer.Serialize(saved));

    public static void Remove(string path)
    {
        if (!open.Remove(path, out var name))
            return;

        Write(Read().Where(x => x.Name != name).ToList());
#if IOS
        new NSUrl(path, true).StopAccessingSecurityScopedResource();
#endif
    }

    /// <summary>The system folder picker; the folder picked (now accessible and saved), or null.</summary>
    public static Task<string?> PickAsync()
    {
#if IOS
        return PickIos();
#else
        return Task.FromResult<string?>(null);
#endif
    }

#if IOS
    static string? Resolve(string bookmark)
    {
        try
        {
            var data = new NSData(bookmark, NSDataBase64DecodingOptions.None);
            var url = NSUrl.FromBookmarkData(data, NSUrlBookmarkResolutionOptions.WithoutUI, null, out _, out var error);
            if (error != null || url?.Path == null || !url.StartAccessingSecurityScopedResource())
                return null;

            return url.Path;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShinyCommander] bookmark didn't resolve: {ex.Message}");
            return null;
        }
    }

    static Task<string?> PickIos()
    {
        var tcs = new TaskCompletionSource<string?>();
        var picker = new UIDocumentPickerViewController([UTTypes.Folder], false)
        {
            AllowsMultipleSelection = false,
            Delegate = new PickerDelegate(tcs)
        };
        var presenter = Platform.GetCurrentUIViewController();
        if (presenter == null)
            return Task.FromResult<string?>(null);

        presenter.PresentViewController(picker, true, null);
        return tcs.Task;
    }

    static string? Keep(NSUrl url)
    {
        if (url.Path == null || !url.StartAccessingSecurityScopedResource())
            return null;

        var data = url.CreateBookmarkData(NSUrlBookmarkCreationOptions.MinimalBookmark, null, null, out var error);
        var name = url.LastPathComponent ?? url.Path;
        if (error == null && data != null)
        {
            var saved = Read().Where(x => x.Name != name).ToList();
            saved.Add(new Saved(name, data.GetBase64EncodedString(NSDataBase64EncodingOptions.None)));
            Write(saved);
        }
        open[url.Path] = name;
        return url.Path;
    }

    sealed class PickerDelegate(TaskCompletionSource<string?> tcs) : UIDocumentPickerDelegate
    {
        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls)
            => tcs.TrySetResult(urls.Length > 0 ? Keep(urls[0]) : null);

        public override void WasCancelled(UIDocumentPickerViewController controller) => tcs.TrySetResult(null);
    }
#endif
}
