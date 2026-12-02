using FileProvider;
using Foundation;
using ShinyCommander.Core.Remote;
using ShinyCommander.Remote;
using UniformTypeIdentifiers;

namespace ShinyCommander.FileProvider;

/// <summary>
/// One saved connection in the Files app (a File Provider domain per connection - the app adds them). The connection's
/// start folder is the root; every other item's identifier is its remote path (sftp://me@host/var/www/index.html).
/// Listing, opening, saving, new files and folders, rename, move within the connection and delete all go through the
/// same IRemoteFileSystem the app's panes use. Only saved passwords are used: nothing can be asked from here.
/// </summary>
static class FileProviderErrors
{
    public static NSString Domain { get; } = NSFileProviderError.NoSuchItem.GetDomain()!;
}

[Register("ShinyCommanderFileProviderExtension")]
public sealed class FileProviderExtension : NSObject, INSFileProviderReplicatedExtension, INSFileProviderEnumerating
{
    const string AppGroup = "group.org.shiny.commander";

    readonly RemoteConnection? connection;
    readonly RemoteSessions sessions;

    [Export("initWithDomain:")]
    public FileProviderExtension(NSFileProviderDomain domain)
    {
        this.sessions = new RemoteSessions(new KeychainSecretStore(), RemoteProviders.All());
        using var shared = new NSUserDefaults(AppGroup, NSUserDefaultsType.SuiteName);
        var all = RemoteConnection.Deserialize(shared.StringForKey("connections"));
        this.sessions.SetConnections(all);
        this.connection = all.FirstOrDefault(x => x.Id == domain.Identifier);
    }

    string RootPath => this.connection?.StartUri ?? throw new FileNotFoundException("the connection was removed in the app");

    // the root container is the connection's start folder; anything else is named by its remote path
    internal string PathOf(string identifier) => identifier == NSFileProviderItemIdentifier.RootContainer ? this.RootPath : identifier;

    internal string IdentifierOf(string path)
        => String.Equals(RemotePath.Normalize(path), RemotePath.Normalize(this.RootPath), StringComparison.Ordinal) ? NSFileProviderItemIdentifier.RootContainer : path;

    internal string ParentOf(string path)
        => this.IdentifierOf(path) == NSFileProviderItemIdentifier.RootContainer
            ? NSFileProviderItemIdentifier.RootContainer
            : this.IdentifierOf(RemotePath.GetParent(path) ?? this.RootPath);

    internal Task<(IRemoteFileSystem Fs, string Inner)> ConnectAsync(string path) => this.sessions.GetAsync(path);

    internal FileProviderItem ItemFor(string path, RemoteItem item)
        => new(this.IdentifierOf(path), this.ParentOf(path), this.IdentifierOf(path) == NSFileProviderItemIdentifier.RootContainer ? this.connection!.Name : item.Name, item);

    static NSError NotFound() => new(FileProviderErrors.Domain, (nint)(long)NSFileProviderError.NoSuchItem);

    static NSError Failed(Exception ex) => ex switch
    {
        DirectoryNotFoundException or FileNotFoundException => NotFound(),
        RemoteAuthenticationException => new NSError(FileProviderErrors.Domain, (nint)(long)NSFileProviderError.NotAuthenticated),
        _ => new NSError(FileProviderErrors.Domain, (nint)(long)NSFileProviderError.ServerUnreachable,
            NSDictionary.FromObjectAndKey(new NSString(ex.Message), NSError.LocalizedDescriptionKey))
    };

    // runs the work off the calling thread and reports through the handler; the progress is a one-unit stand-in
    static NSProgress Run(Func<Task> work, Action<NSError?> done)
    {
        var progress = NSProgress.FromTotalUnitCount(1);
        Task.Run(async () =>
        {
            try
            {
                await work();
                progress.CompletedUnitCount = 1;
                done(null);
            }
            catch (Exception ex)
            {
                done(Failed(ex));
            }
        });
        return progress;
    }

    [Export("invalidate")]
    public void Invalidate() => _ = this.sessions.DisposeAsync().AsTask();

    [Export("itemForIdentifier:request:completionHandler:")]
    public NSProgress GetItem(string identifier, NSFileProviderRequest request, Action<INSFileProviderItem, NSError> completionHandler)
    {
        INSFileProviderItem? result = null;
        return Run(async () =>
        {
            var path = this.PathOf(identifier);
            var (fs, inner) = await this.ConnectAsync(path);
            var item = await fs.GetItemAsync(inner) ?? throw new FileNotFoundException(path);
            result = this.ItemFor(path, item);
        }, error => completionHandler(result!, error!));
    }

    [Export("enumeratorForContainerItemIdentifier:request:error:")]
    public INSFileProviderEnumerator? GetEnumerator(string containerItemIdentifier, NSFileProviderRequest request, out NSError? error)
    {
        error = null;
        // nothing is kept in a trash or a working set - both enumerate empty
        var path = containerItemIdentifier == NSFileProviderItemIdentifier.TrashContainer || containerItemIdentifier == NSFileProviderItemIdentifier.WorkingSetContainer
            ? null
            : this.PathOf(containerItemIdentifier);
        return new FileProviderEnumerator(this, path);
    }

    [Export("fetchContentsForItemWithIdentifier:version:request:completionHandler:")]
    public NSProgress FetchContents(string itemIdentifier, NSFileProviderItemVersion? requestedVersion, NSFileProviderRequest request, NSFileProviderFetchContentsCompletionHandler completionHandler)
    {
        NSUrl? local = null;
        INSFileProviderItem? result = null;
        return Run(async () =>
        {
            var path = this.PathOf(itemIdentifier);
            var (fs, inner) = await this.ConnectAsync(path);
            var item = await fs.GetItemAsync(inner) ?? throw new FileNotFoundException(path);
            var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            await using (var remote = await fs.OpenReadAsync(inner))
            await using (var output = File.Create(file))
                await remote.CopyToAsync(output);
            local = NSUrl.CreateFileUrl(file, false, null);
            result = this.ItemFor(path, item);
        }, error => completionHandler(local, result, error));
    }

    [Export("createItemBasedOnTemplate:fields:contents:options:request:completionHandler:")]
    public NSProgress CreateItem(INSFileProviderItem itemTemplate, NSFileProviderItemFields fields, NSUrl? url, NSFileProviderCreateItemOptions options, NSFileProviderRequest request, NSFileProviderCreateOrModifyItemCompletionHandler completionHandler)
    {
        INSFileProviderItem? result = null;
        return Run(async () =>
        {
            var path = RemotePath.Combine(this.PathOf(itemTemplate.ParentIdentifier), itemTemplate.Filename);
            var (fs, inner) = await this.ConnectAsync(path);
            if (itemTemplate.GetContentType().ConformsTo(UTTypes.Folder))
            {
                await fs.CreateDirectoryAsync(inner);
            }
            else
            {
                await using var content = url?.Path is { } source ? File.OpenRead(source) : (Stream)new MemoryStream();
                await fs.WriteAsync(inner, content, content.Length, DateTime.Now);
            }
            var item = await fs.GetItemAsync(inner) ?? throw new FileNotFoundException(path);
            result = this.ItemFor(path, item);
        }, error => completionHandler(result, 0, false, error));
    }

    [Export("modifyItem:baseVersion:changedFields:contents:options:request:completionHandler:")]
    public NSProgress ModifyItem(INSFileProviderItem item, NSFileProviderItemVersion version, NSFileProviderItemFields changedFields, NSUrl? newContents, NSFileProviderModifyItemOptions options, NSFileProviderRequest request, NSFileProviderCreateOrModifyItemCompletionHandler completionHandler)
    {
        INSFileProviderItem? result = null;
        return Run(async () =>
        {
            var path = this.PathOf(item.Identifier);
            var (fs, inner) = await this.ConnectAsync(path);

            // renamed or moved (within the connection)
            if (changedFields.HasFlag(NSFileProviderItemFields.Filename) || changedFields.HasFlag(NSFileProviderItemFields.ParentItemIdentifier))
            {
                var target = RemotePath.Combine(this.PathOf(item.ParentIdentifier), item.Filename);
                var current = await fs.GetItemAsync(inner) ?? throw new FileNotFoundException(path);
                await fs.RenameAsync(inner, RemotePath.Split(target).Inner, current.IsDirectory);
                path = target;
                inner = RemotePath.Split(target).Inner;
            }

            // saved by the app that had it open
            if (changedFields.HasFlag(NSFileProviderItemFields.Contents) && newContents?.Path is { } source)
            {
                await using var content = File.OpenRead(source);
                await fs.WriteAsync(inner, content, content.Length, DateTime.Now);
            }

            var updated = await fs.GetItemAsync(inner) ?? throw new FileNotFoundException(path);
            result = this.ItemFor(path, updated);
        }, error => completionHandler(result, 0, false, error));
    }

    [Export("deleteItemWithIdentifier:baseVersion:options:request:completionHandler:")]
    public NSProgress DeleteItem(string identifier, NSFileProviderItemVersion version, NSFileProviderDeleteItemOptions options, NSFileProviderRequest request, Action<NSError> completionHandler)
        => Run(async () =>
        {
            var path = this.PathOf(identifier);
            var (fs, inner) = await this.ConnectAsync(path);
            var item = await fs.GetItemAsync(inner);
            if (item?.IsDirectory == true)
                await fs.DeleteDirectoryAsync(inner);
            else if (item != null)
                await fs.DeleteFileAsync(inner);
        }, error => completionHandler(error!));
}
