using FileProvider;
using Foundation;

namespace ShinyCommander.FileProvider;

/// <summary>
/// A folder's children, listed from the server in one page. Changes are found by listing again (the Files app asks
/// when it shows the folder), so the change enumeration reports nothing between visits.
/// </summary>
public sealed class FileProviderEnumerator(FileProviderExtension extension, string? path) : NSObject, INSFileProviderEnumerator
{
    static readonly NSData Anchor = NSData.FromString("1");

    [Export("invalidate")]
    public void Invalidate()
    {
    }

    [Export("enumerateItemsForObserver:startingAtPage:")]
    public void EnumerateItems(INSFileProviderEnumerationObserver observer, NSData startPage)
    {
        if (path == null)
        {
            observer.FinishEnumerating((NSData?)null);
            return;
        }

        Task.Run(async () =>
        {
            try
            {
                var (fs, inner) = await extension.ConnectAsync(path);
                var items = (await fs.ListAsync(inner))
                    .Select(x => (INSFileProviderItem)extension.ItemFor(Core.Remote.RemotePath.Combine(path, x.Name), x))
                    .ToArray();
                observer.DidEnumerateItems(items);
                observer.FinishEnumerating((NSData?)null);
            }
            catch (Exception ex)
            {
                observer.FinishEnumerating(new NSError(FileProviderErrors.Domain, (nint)(long)NSFileProviderError.ServerUnreachable,
                    NSDictionary.FromObjectAndKey(new NSString(ex.Message), NSError.LocalizedDescriptionKey)));
            }
        });
    }

    [Export("enumerateChangesForObserver:fromSyncAnchor:")]
    public void EnumerateChanges(INSFileProviderChangeObserver observer, NSData syncAnchor) => observer.FinishEnumeratingChanges(Anchor, false);

    [Export("currentSyncAnchorWithCompletionHandler:")]
    public void CurrentSyncAnchor(Action<NSData> completionHandler) => completionHandler(Anchor);
}
