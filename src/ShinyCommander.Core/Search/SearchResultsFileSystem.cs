using ShinyCommander.Core.Models;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Search;

/// <summary>
/// A search's hits as a folder in a panel (<c>found://report-1/</c>): each row is the real file, so copying, viewing,
/// editing, deleting or renaming one acts on it where it lives. The folder itself holds nothing of its own - nothing
/// can be made or copied into it.
/// </summary>
public sealed class SearchResultsFileSystem(IReadOnlyList<FileEntry> entries) : IRemoteFileSystem, IEntryListing
{
    public IReadOnlyList<FileEntry> Entries => entries;

    /// <summary>The hits that are still there - one deleted (or moved) from this list is gone from it next time.</summary>
    public Task<IReadOnlyList<FileEntry>> ListEntriesAsync(string path, CancellationToken ct = default)
        => path.Trim('/').Length == 0
            ? Task.FromResult<IReadOnlyList<FileEntry>>(entries.Where(x => File.Exists(x.FullPath) || Directory.Exists(x.FullPath)).ToList())
            : throw new DirectoryNotFoundException(path);

    public Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RemoteItem>>([]);

    public Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
        => Task.FromResult(path.Trim('/').Length == 0 ? new RemoteItem("/", true, 0, DateTime.Now) : null);

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => throw new FileNotFoundException(path);

    public Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default) => throw ReadOnly();

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default) => throw ReadOnly();

    static IOException ReadOnly() => new("Search results are a list of files found elsewhere - nothing can be put here");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    static int opened;

    /// <summary>Registers the hits as a folder the panels can open; its panel path.</summary>
    public static string Open(RemoteSessions sessions, string title, IReadOnlyList<FileEntry> entries)
    {
        var n = Interlocked.Increment(ref opened);
        var authority = $"{RemoteConnection.Slug(title)}-{n}";
        var connection = new RemoteConnection { Id = "found:" + authority, Name = title, Protocol = RemoteProtocol.SearchResults, Host = authority };
        sessions.AddTransient(connection, new SearchResultsFileSystem(entries));
        return connection.Root + "/";
    }
}
