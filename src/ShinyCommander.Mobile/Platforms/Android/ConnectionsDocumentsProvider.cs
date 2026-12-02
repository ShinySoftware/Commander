using Android.App;
using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;
using Android.Webkit;
using ShinyCommander.Core.Remote;
using Document = Android.Provider.DocumentsContract.Document;
using Root = Android.Provider.DocumentsContract.Root;

namespace ShinyCommander;

/// <summary>
/// The saved servers and storage accounts (SFTP, FTP, WebDAV, SMB, S3, Azure) as locations in Android's own file picker
/// and Files app - any app can open, save, create, rename and delete files on them. A document's id is its remote
/// path (sftp://me@host/var/www/index.html); each connection is a root at its start folder. Only saved passwords are
/// used - nothing can be asked from here - so a connection that wants a password must have been opened in the app once.
/// </summary>
[ContentProvider([Authority], Exported = true, GrantUriPermissions = true, Permission = "android.permission.MANAGE_DOCUMENTS")]
[IntentFilter(["android.content.action.DOCUMENTS_PROVIDER"])]
public sealed class ConnectionsDocumentsProvider : DocumentsProvider
{
    public const string Authority = "org.shiny.commander.documents";

    static readonly string[] RootColumns = [Root.ColumnRootId, Root.ColumnDocumentId, Root.ColumnTitle, Root.ColumnSummary, Root.ColumnFlags, Root.ColumnIcon];
    static readonly string[] DocumentColumns = [Document.ColumnDocumentId, Document.ColumnDisplayName, Document.ColumnMimeType, Document.ColumnSize, Document.ColumnLastModified, Document.ColumnFlags];

    // the app's services - providers are created before the application, so they're looked up when first needed
    static RemoteSessions? Sessions
    {
        get
        {
            var services = IPlatformApplication.Current?.Services;
            // building RemoteConnections loads the saved connections into the sessions
            services?.GetService<RemoteConnections>();
            return services?.GetService<RemoteSessions>();
        }
    }

    public override bool OnCreate() => true;

    /// <summary>The connections changed - the pickers reread the roots.</summary>
    public static void NotifyRootsChanged()
        => Platform.AppContext.ContentResolver?.NotifyChange(DocumentsContract.BuildRootsUri(Authority)!, null);

    public override ICursor? QueryRoots(string[]? projection)
    {
        var cursor = new MatrixCursor(projection ?? RootColumns);
        foreach (var connection in Sessions?.Connections ?? [])
        {
            var row = cursor.NewRow()!;
            row.Add(Root.ColumnRootId, connection.Id);
            row.Add(Root.ColumnDocumentId, connection.StartUri);
            row.Add(Root.ColumnTitle, connection.Name);
            row.Add(Root.ColumnSummary, $"{PanelTabViewModel.RemoteProtocolText(connection.Protocol)} - {connection.Host}");
            row.Add(Root.ColumnFlags, (int)(DocumentRootFlags.SupportsCreate | DocumentRootFlags.SupportsIsChild));
            row.Add(Root.ColumnIcon, Resource.Mipmap.appicon);
        }
        return cursor;
    }

    public override ICursor? QueryDocument(string? documentId, string[]? projection)
    {
        var cursor = new MatrixCursor(projection ?? DocumentColumns);
        if (documentId == null)
            return cursor;

        var (fs, inner) = Connect(documentId);
        var item = Wait(fs.GetItemAsync(inner)) ?? throw new Java.IO.FileNotFoundException(documentId);
        AddRow(cursor, documentId, RemotePath.Split(documentId).Inner == "/" ? Name(documentId) : item.Name, item);
        return cursor;
    }

    public override ICursor? QueryChildDocuments(string? parentDocumentId, string[]? projection, string? sortOrder)
    {
        var cursor = new MatrixCursor(projection ?? DocumentColumns);
        if (parentDocumentId == null)
            return cursor;

        var (fs, inner) = Connect(parentDocumentId);
        foreach (var item in Wait(fs.ListAsync(inner)))
            AddRow(cursor, RemotePath.Combine(parentDocumentId, item.Name), item.Name, item);
        return cursor;
    }

    public override ParcelFileDescriptor? OpenDocument(string? documentId, string? mode, CancellationSignal? signal)
    {
        ArgumentNullException.ThrowIfNull(documentId);
        var (fs, inner) = Connect(documentId);
        var writing = mode?.Contains('w') == true;
        var local = Path.Combine(this.Context!.CacheDir!.AbsolutePath, "documents", Guid.NewGuid().ToString("N"), Name(documentId));
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);

        // "w"/"wt" start empty; reads and "rw" start from the server's copy
        if (!writing || mode!.Contains('r'))
        {
            using var remote = Wait(fs.OpenReadAsync(inner));
            using var file = File.Create(local);
            remote.CopyTo(file);
        }
        else
        {
            File.Create(local).Dispose();
        }

        var file2 = new Java.IO.File(local);
        if (!writing)
            return ParcelFileDescriptor.Open(file2, ParcelFileMode.ReadOnly);

        // written back to the server when the other app closes it
        var handler = new Handler(Looper.MainLooper!);
        return ParcelFileDescriptor.Open(file2, ParcelFileDescriptor.ParseMode(mode), handler, new UploadOnClose(fs, inner, local));
    }

    public override string? CreateDocument(string? parentDocumentId, string? mimeType, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(parentDocumentId);
        ArgumentNullException.ThrowIfNull(displayName);
        var id = RemotePath.Combine(parentDocumentId, displayName);
        var (fs, inner) = Connect(id);
        if (mimeType == Document.MimeTypeDir)
            Wait(fs.CreateDirectoryAsync(inner));
        else
            Wait(fs.WriteAsync(inner, new MemoryStream(), 0, DateTime.Now));
        return id;
    }

    public override void DeleteDocument(string? documentId)
    {
        ArgumentNullException.ThrowIfNull(documentId);
        var (fs, inner) = Connect(documentId);
        var item = Wait(fs.GetItemAsync(inner));
        if (item?.IsDirectory == true)
            Wait(fs.DeleteDirectoryAsync(inner));
        else
            Wait(fs.DeleteFileAsync(inner));
    }

    public override string? RenameDocument(string? documentId, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(documentId);
        ArgumentNullException.ThrowIfNull(displayName);
        var (fs, inner) = Connect(documentId);
        var item = Wait(fs.GetItemAsync(inner));
        var renamed = RemotePath.Combine(RemotePath.GetParent(documentId) ?? documentId, displayName);
        Wait(fs.RenameAsync(inner, RemotePath.Split(renamed).Inner, item?.IsDirectory == true));
        return renamed;
    }

    public override bool IsChildDocument(string? parentDocumentId, string? documentId)
        => parentDocumentId != null && documentId != null && documentId.StartsWith(parentDocumentId.TrimEnd('/') + "/", StringComparison.Ordinal);

    static (IRemoteFileSystem Fs, string Inner) Connect(string documentId)
        => (Sessions ?? throw new Java.IO.FileNotFoundException("ShinyCommander isn't ready")).Get(documentId);

    // provider calls arrive on binder threads, never the UI thread - waiting here is fine
    static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    static void Wait(Task task) => task.GetAwaiter().GetResult();

    static string Name(string documentId) => RemotePath.GetName(documentId) is { Length: > 0 } name ? name : documentId;

    static void AddRow(MatrixCursor cursor, string id, string name, RemoteItem item)
    {
        var row = cursor.NewRow()!;
        row.Add(Document.ColumnDocumentId, id);
        row.Add(Document.ColumnDisplayName, name);
        row.Add(Document.ColumnMimeType, item.IsDirectory ? Document.MimeTypeDir : MimeOf(name));
        row.Add(Document.ColumnSize, item.IsDirectory ? null : Java.Lang.Long.ValueOf(item.Size));
        row.Add(Document.ColumnLastModified, item.Modified == DateTime.MinValue ? null : Java.Lang.Long.ValueOf(new DateTimeOffset(item.Modified).ToUnixTimeMilliseconds()));
        var flags = item.IsDirectory
            ? DocumentContractFlags.DirSupportsCreate | DocumentContractFlags.SupportsDelete | DocumentContractFlags.SupportsRename
            : DocumentContractFlags.SupportsWrite | DocumentContractFlags.SupportsDelete | DocumentContractFlags.SupportsRename;
        row.Add(Document.ColumnFlags, (int)flags);
    }

    static string MimeOf(string name)
        => MimeTypeMap.Singleton?.GetMimeTypeFromExtension(Path.GetExtension(name).TrimStart('.').ToLowerInvariant()) ?? "application/octet-stream";

    sealed class UploadOnClose(IRemoteFileSystem fs, string inner, string local) : Java.Lang.Object, ParcelFileDescriptor.IOnCloseListener
    {
        public void OnClose(Java.IO.IOException? e)
        {
            if (e != null)
                return;

            // off the main thread: the upload can take a while
            Task.Run(async () =>
            {
                try
                {
                    await using var content = File.OpenRead(local);
                    await fs.WriteAsync(inner, content, content.Length, DateTime.Now);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[ShinyCommander] upload of {inner} failed: {ex.Message}");
                }
                finally
                {
                    File.Delete(local);
                }
            });
        }
    }
}
