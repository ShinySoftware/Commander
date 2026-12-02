using SMBLibrary;
using SMBLibrary.Client;
using ShinyCommander.Core.Remote;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace ShinyCommander.Remote;

/// <summary>
/// SMB 2/3 file shares (Windows, macOS, Samba, NAS boxes) through SMBLibrary - a client of its own, for the phones,
/// which have no OS-level SMB mounts. Paths are "/share/folder/file": the root lists the server's shares, like the
/// buckets of object storage. Port 445 (SMBLibrary dials no other).
/// </summary>
public sealed class SmbProvider : IRemoteProvider
{
    public IReadOnlyList<RemoteProtocol> Protocols { get; } = [RemoteProtocol.Smb];

    public Task<IRemoteFileSystem> ConnectAsync(RemoteConnection connection, string? secret, CancellationToken ct = default) => Task.Run<IRemoteFileSystem>(() =>
    {
        var client = new SMB2Client();
        // SMBLibrary's Connect(string) resolves through Dns.GetHostEntry, whose reverse lookup of an address can stall
        // indefinitely (Android) - the address is resolved here, forward only, and handed over as an IPAddress
        if (!client.Connect(Resolve(connection.Host), SMBTransportType.DirectTCPTransport))
            throw new IOException($"Could not reach {connection.Host} on port 445");

        // "DOMAIN\user" signs in to a domain; no user name is a guest
        var (domain, user) = SplitUser(connection.UserName);
        var status = client.Login(domain, user, secret ?? String.Empty);
        if (status != NTStatus.STATUS_SUCCESS)
        {
            client.Disconnect();
            throw status is NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_ACCESS_DENIED or NTStatus.STATUS_ACCOUNT_RESTRICTION
                ? new RemoteAuthenticationException($"{connection.Host} turned the sign-in down ({status})")
                : new IOException($"Signing in to {connection.Host} failed ({status})");
        }
        return new SmbFileSystem(client);
    }, ct);

    // an address as typed, else the name's first IPv4 address (SMBLibrary dials IPv4), else whatever it resolves to
    static System.Net.IPAddress Resolve(string host)
    {
        if (System.Net.IPAddress.TryParse(host, out var address))
            return address;

        var addresses = System.Net.Dns.GetHostAddresses(host);
        return addresses.FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new IOException($"Could not find {host}");
    }

    static (string Domain, string User) SplitUser(string userName)
    {
        var slash = userName.IndexOf('\\');
        return slash < 0 ? (String.Empty, userName) : (userName[..slash], userName[(slash + 1)..]);
    }
}

/// <summary>
/// One SMB session. SMBLibrary's client is synchronous and not meant for overlapping calls, so every call takes the
/// gate - a read stream takes it per chunk, which lets other calls in between (copying within one server).
/// </summary>
sealed class SmbFileSystem(SMB2Client client) : IRemoteFileSystem
{
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, ISMBFileStore> shares = new(StringComparer.OrdinalIgnoreCase);

    // "/share/a/b" -> ("share", @"a\b"); "/" -> ("", "")
    static (string Share, string Path) Split(string inner)
    {
        var trimmed = inner.Trim('/');
        var slash = trimmed.IndexOf('/');
        return slash < 0 ? (trimmed, String.Empty) : (trimmed[..slash], trimmed[(slash + 1)..].Replace('/', '\\'));
    }

    async Task<T> Run<T>(Func<T> work, CancellationToken ct)
    {
        await this.gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            this.gate.Release();
        }
    }

    Task Run(Action work, CancellationToken ct) => this.Run(() =>
    {
        work();
        return true;
    }, ct);

    ISMBFileStore Share(string name)
    {
        if (this.shares.TryGetValue(name, out var store))
            return store;

        store = client.TreeConnect(name, out var status);
        Check(status, "/" + name);
        this.shares[name] = store;
        return store;
    }

    static void Check(NTStatus status, string path)
    {
        switch (status)
        {
            case NTStatus.STATUS_SUCCESS:
                return;
            case NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_BAD_NETWORK_NAME:
                throw new DirectoryNotFoundException($"Not found: {path}");
            case NTStatus.STATUS_ACCESS_DENIED:
                throw new UnauthorizedAccessException($"Access denied: {path}");
            case NTStatus.STATUS_OBJECT_NAME_COLLISION:
                throw new IOException($"Already exists: {path}");
            default:
                throw new IOException($"{status}: {path}");
        }
    }

    object Open(ISMBFileStore store, string path, AccessMask access, CreateDisposition disposition, CreateOptions options, string inner)
    {
        var status = store.CreateFile(out var handle, out _, path, access | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, disposition, options | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        Check(status, inner);
        return handle;
    }

    List<FileDirectoryInformation> Query(ISMBFileStore store, string path, string inner)
    {
        var handle = this.Open(store, path, AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, inner);
        try
        {
            var status = store.QueryDirectory(out var entries, handle, "*", FileInformationClass.FileDirectoryInformation);
            // an empty folder answers "no more files" rather than an empty list
            if (status != NTStatus.STATUS_NO_MORE_FILES)
                Check(status, inner);
            return (entries ?? []).OfType<FileDirectoryInformation>().Where(x => x.FileName is not ("." or "..")).ToList();
        }
        finally
        {
            store.CloseFile(handle);
        }
    }

    static RemoteItem ToItem(FileDirectoryInformation info) => new(
        info.FileName,
        info.FileAttributes.HasFlag(SmbAttributes.Directory),
        info.EndOfFile,
        info.LastWriteTime
    );

    public Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default) => this.Run<IReadOnlyList<RemoteItem>>(() =>
    {
        var (share, inner) = Split(path);
        if (share.Length == 0)
        {
            // the server's disk shares - IPC$ and admin shares (C$, ADMIN$) aren't browsable
            var names = client.ListShares(out var status);
            Check(status, "/");
            return names.Where(x => !x.EndsWith('$')).Select(x => new RemoteItem(x, true, 0, DateTime.MinValue)).ToList();
        }

        var store = this.Share(share);
        return this.Query(store, inner, path).Select(ToItem).ToList();
    }, ct);

    public Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(path);
        if (share.Length == 0)
            return new RemoteItem("/", true, 0, DateTime.MinValue);
        if (inner.Length == 0)
            return new RemoteItem(share, true, 0, DateTime.MinValue);

        var store = this.Share(share);
        var slash = inner.LastIndexOf('\\');
        var parent = slash < 0 ? String.Empty : inner[..slash];
        var name = inner[(slash + 1)..];
        try
        {
            var match = this.Query(store, parent, path).FirstOrDefault(x => String.Equals(x.FileName, name, StringComparison.OrdinalIgnoreCase));
            return match == null ? null : ToItem(match);
        }
        catch (DirectoryNotFoundException)
        {
            return (RemoteItem?)null;
        }
    }, ct);

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var (share, inner) = Split(path);
        var (store, handle) = await this.Run(() =>
        {
            var s = this.Share(share);
            return (s, this.Open(s, inner, AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE, path));
        }, ct).ConfigureAwait(false);
        return new SmbReadStream(this, store, handle, (int)Math.Min(client.MaxReadSize, 1024 * 1024));
    }

    public Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(path);
        var store = this.Share(share);
        var handle = this.Open(store, inner, AccessMask.GENERIC_WRITE, CreateDisposition.FILE_OVERWRITE_IF, CreateOptions.FILE_NON_DIRECTORY_FILE, path);
        try
        {
            var buffer = new byte[(int)Math.Min(client.MaxWriteSize, 1024 * 1024)];
            long offset = 0;
            int read;
            while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var chunk = read == buffer.Length ? buffer : buffer[..read];
                Check(store.WriteFile(out var written, handle, offset, chunk), path);
                offset += written;
            }

            if (modified is { } when)
            {
                // the time the file was last changed where it came from, as a copy elsewhere keeps it
                store.SetFileInformation(handle, new FileBasicInformation
                {
                    CreationTime = new SetFileTime(true),
                    LastAccessTime = new SetFileTime(true),
                    LastWriteTime = new SetFileTime(when.ToUniversalTime()),
                    ChangeTime = new SetFileTime(true)
                });
            }
        }
        finally
        {
            store.CloseFile(handle);
        }
    }, ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(path);
        if (inner.Length == 0)
            throw new NotSupportedException("Shares are created on the server, not over SMB");

        var store = this.Share(share);
        var handle = this.Open(store, inner, AccessMask.GENERIC_WRITE, CreateDisposition.FILE_CREATE, CreateOptions.FILE_DIRECTORY_FILE, path);
        store.CloseFile(handle);
    }, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(path);
        this.Delete(this.Share(share), inner, false, path);
    }, ct);

    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(path);
        if (inner.Length == 0)
            throw new NotSupportedException("Shares are removed on the server, not over SMB");

        this.DeleteTree(this.Share(share), inner, path);
    }, ct);

    void DeleteTree(ISMBFileStore store, string path, string inner)
    {
        foreach (var child in this.Query(store, path, inner))
        {
            var childPath = path + "\\" + child.FileName;
            if (child.FileAttributes.HasFlag(SmbAttributes.Directory))
                this.DeleteTree(store, childPath, inner + "/" + child.FileName);
            else
                this.Delete(store, childPath, false, inner + "/" + child.FileName);
        }
        this.Delete(store, path, true, inner);
    }

    void Delete(ISMBFileStore store, string path, bool directory, string inner)
    {
        var handle = this.Open(store, path, AccessMask.DELETE, CreateDisposition.FILE_OPEN,
            directory ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE, inner);
        try
        {
            Check(store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }), inner);
        }
        finally
        {
            store.CloseFile(handle);
        }
    }

    public Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default) => this.Run(() =>
    {
        var (share, inner) = Split(from);
        var (toShare, toInner) = Split(to);
        if (!String.Equals(share, toShare, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SMB renames stay on one share");

        var store = this.Share(share);
        var handle = this.Open(store, inner, AccessMask.DELETE | AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN,
            isDirectory ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE, from);
        try
        {
            Check(store.SetFileInformation(handle, new FileRenameInformationType2 { FileName = toInner, ReplaceIfExists = false }), to);
        }
        finally
        {
            store.CloseFile(handle);
        }
    }, ct);

    public async ValueTask DisposeAsync()
    {
        await this.gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var store in this.shares.Values)
                store.Disconnect();
            this.shares.Clear();
            client.Logoff();
            client.Disconnect();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            // the server went first
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>Reads a chunk at a time, each under the session's gate.</summary>
    sealed class SmbReadStream(SmbFileSystem fs, ISMBFileStore store, object handle, int chunk) : Stream
    {
        long position;
        bool closed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => this.position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => this.ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            if (this.closed)
                return 0;

            var data = await fs.Run(() =>
            {
                var status = store.ReadFile(out var bytes, handle, this.position, Math.Min(count, chunk));
                if (status == NTStatus.STATUS_END_OF_FILE)
                    return [];
                Check(status, "read");
                return bytes;
            }, ct).ConfigureAwait(false);

            data.CopyTo(buffer, offset);
            this.position += data.Length;
            return data.Length;
        }

        protected override void Dispose(bool disposing)
        {
            if (!this.closed)
            {
                this.closed = true;
                fs.Run(() => store.CloseFile(handle), CancellationToken.None).GetAwaiter().GetResult();
            }
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
