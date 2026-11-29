using Shiny;
using ShinyCommander.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
// MAUI's own Clipboard (text only) is imported everywhere too
using WinClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;
// and MAUI's drag and drop has a DataPackage / DataPackageOperation of its own
using WinDataPackage = Windows.ApplicationModel.DataTransfer.DataPackage;
using WinDataPackageOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation;

namespace ShinyCommander;

/// <summary>The clipboard's storage items - what Explorer's Copy (Ctrl+C) reads and writes.</summary>
[Singleton]
sealed class WindowsFileClipboard : IFileClipboard
{
    public bool HasFiles => WinClipboard.GetContent().Contains(StandardDataFormats.StorageItems);

    public bool CanCut => true;

    public async Task<ClipboardFiles> GetFilesAsync()
    {
        var content = WinClipboard.GetContent();
        if (!content.Contains(StandardDataFormats.StorageItems))
            return ClipboardFiles.None;

        var items = await content.GetStorageItemsAsync();
        var paths = items
            .Select(x => x.Path)
            .Where(x => !String.IsNullOrEmpty(x))
            .ToList();

        // Explorer's Cut (Ctrl+X) asks for a move
        return new ClipboardFiles(paths, content.RequestedOperation.HasFlag(WinDataPackageOperation.Move));
    }

    public async Task SetFilesAsync(IReadOnlyList<string> paths, bool cut)
    {
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            IStorageItem item = Directory.Exists(path)
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
            items.Add(item);
        }

        var package = new WinDataPackage { RequestedOperation = cut ? WinDataPackageOperation.Move : WinDataPackageOperation.Copy };
        package.SetStorageItems(items);
        WinClipboard.SetContent(package);
        // still there for Explorer after ShinyCommander quits
        WinClipboard.Flush();
    }

    public void Clear() => WinClipboard.Clear();
}
