using Foundation;

namespace ShinyCommander;

/// <summary>
/// Delete to the Files app's Recently Deleted (NSFileManager.TrashItem) - for the app's own folder and for folders
/// picked with Add Folder (iCloud Drive, On My iPhone, cloud apps), so a delete can be taken back as on desktop.
/// </summary>
public sealed class IosTrashService : ITrashService
{
    public bool TryMoveToTrash(string path)
    {
        var url = NSUrl.CreateFileUrl(path.TrimEnd('/'), Directory.Exists(path), null);
        return NSFileManager.DefaultManager.TrashItem(url, out _, out var error) && error == null;
    }
}
