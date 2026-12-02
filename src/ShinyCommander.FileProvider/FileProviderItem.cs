using FileProvider;
using Foundation;
using ShinyCommander.Core.Remote;
using UniformTypeIdentifiers;

namespace ShinyCommander.FileProvider;

/// <summary>A file or folder on the connection, as the Files app sees it.</summary>
public sealed class FileProviderItem(string identifier, string parent, string name, RemoteItem item) : NSObject, INSFileProviderItem
{
    [Export("itemIdentifier")]
    public string Identifier => identifier;

    [Export("parentItemIdentifier")]
    public string ParentIdentifier => parent;

    [Export("filename")]
    public string Filename => name;

    [Export("contentType")]
    public UTType GetContentType()
        => item.IsDirectory
            ? UTTypes.Folder
            : UTType.CreateFromExtension(Path.GetExtension(name).TrimStart('.')) ?? UTTypes.Data;

    [Export("capabilities")]
    public NSFileProviderItemCapabilities GetCapabilities()
        => item.IsDirectory
            ? NSFileProviderItemCapabilities.Reading | NSFileProviderItemCapabilities.ContentEnumerating | NSFileProviderItemCapabilities.AddingSubItems
              | NSFileProviderItemCapabilities.Renaming | NSFileProviderItemCapabilities.Reparenting | NSFileProviderItemCapabilities.Deleting
            : NSFileProviderItemCapabilities.Reading | NSFileProviderItemCapabilities.Writing | NSFileProviderItemCapabilities.Renaming
              | NSFileProviderItemCapabilities.Reparenting | NSFileProviderItemCapabilities.Deleting;

    [Export("documentSize")]
    public NSNumber? GetDocumentSize() => item.IsDirectory ? null : NSNumber.FromInt64(item.Size);

    [Export("contentModificationDate")]
    public NSDate? GetContentModificationDate() => item.Modified == DateTime.MinValue ? null : (NSDate)DateTime.SpecifyKind(item.Modified.ToUniversalTime(), DateTimeKind.Utc);

    // the size and time as the version: a change on the server shows as a new version
    [Export("itemVersion")]
    public NSFileProviderItemVersion ItemVersion
    {
        get
        {
            var stamp = NSData.FromString($"{item.Size}:{item.Modified.Ticks}");
            return new NSFileProviderItemVersion(stamp, stamp);
        }
    }
}
