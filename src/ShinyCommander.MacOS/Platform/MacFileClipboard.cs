using AppKit;
using Foundation;
using ObjCRuntime;
using Shiny;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>The general pasteboard's file URLs - what Finder's Copy (⌘C) reads and writes.</summary>
[Singleton]
sealed class MacFileClipboard : IFileClipboard
{
    static readonly Class[] Urls = [new(typeof(NSUrl))];

    // only file:// URLs - a link copied in a browser stays text
    static readonly string[] FileUrl = [NSPasteboard.NSPasteboardTypeFileUrl];

    public bool HasFiles => NSPasteboard.GeneralPasteboard.CanReadItemWithDataConformingToTypes(FileUrl);

    // Finder has no cut for files - it moves what was copied with ⌥⌘V
    public bool CanCut => false;

    public Task<ClipboardFiles> GetFilesAsync()
    {
        var urls = NSPasteboard.GeneralPasteboard.ReadObjectsForClasses(Urls, new NSDictionary()) ?? [];
        IReadOnlyList<string> paths = urls
            .OfType<NSUrl>()
            .Where(x => x.IsFileUrl)
            .Select(x => x.Path)
            .Where(x => !String.IsNullOrEmpty(x))
            .Select(x => x!)
            .ToList();
        return Task.FromResult(new ClipboardFiles(paths, false));
    }

    public Task SetFilesAsync(IReadOnlyList<string> paths, bool cut)
    {
        // file URLs, as Finder writes them - Finder pastes them (⌘V copies, ⌥⌘V moves), and other apps read them too
        var urls = paths.Select(x => (INSPasteboardWriting)NSUrl.CreateFileUrl(x, Directory.Exists(x), null)).ToArray();
        var pasteboard = NSPasteboard.GeneralPasteboard;
        pasteboard.ClearContents();
        pasteboard.WriteObjects(urls);
        return Task.CompletedTask;
    }

    public void Clear() => NSPasteboard.GeneralPasteboard.ClearContents();
}
