using ShinyCommander.Core.FileSystem;
using ShinyCommander.Core.Models;
using ShinyCommander.Core.Remote;
using ShinyCommander.Core.Search;

namespace ShinyCommander.Core.Compare;

public enum CompareState
{
    Equal,
    LeftNewer,
    RightNewer,
    LeftOnly,
    RightOnly,
    Different
}

public enum SyncAction
{
    None,
    CopyToRight,
    CopyToLeft
}

public sealed record CompareOptions
{
    public bool Recursive { get; init; } = true;
    public bool CompareContent { get; init; }
    public bool IgnoreDate { get; init; }
    public bool IncludeHidden { get; init; }
    public string Mask { get; init; } = "*";
    public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(2); // FAT has 2 second resolution
}

public sealed record CompareItem(string RelativePath, bool IsDirectory, FileEntry? Left, FileEntry? Right, CompareState State)
{
    public SyncAction DefaultAction => this.State switch
    {
        CompareState.LeftOnly or CompareState.LeftNewer => SyncAction.CopyToRight,
        CompareState.RightOnly or CompareState.RightNewer => SyncAction.CopyToLeft,
        _ => SyncAction.None
    };
}

/// <summary>
/// "Synchronize directories" - compares two folder trees. On disk it reads the folders directly; given the panels'
/// <see cref="VirtualFileSystem"/> either side may be anywhere a panel can be - a server, an archive, a commit.
/// </summary>
public static class DirectoryComparer
{
    public static Task<IReadOnlyList<CompareItem>> CompareAsync(string left, string right, CompareOptions options, CancellationToken ct = default)
        => CompareAsync(left, right, options, null, ct);

    public static Task<IReadOnlyList<CompareItem>> CompareAsync(string left, string right, CompareOptions options, VirtualFileSystem? vfs, CancellationToken ct = default)
        => Task.Run(async () =>
        {
            var mask = new WildcardMask(options.Mask);
            var results = new List<CompareItem>();
            await Walk(new Side(left, vfs), new Side(right, vfs), String.Empty, mask, options, results, ct).ConfigureAwait(false);
            return (IReadOnlyList<CompareItem>)results;
        }, ct);

    /// <summary>A path below <paramref name="root"/>: <paramref name="relative"/> uses the platform's separator, a URI "/".</summary>
    public static string Join(string root, string relative)
    {
        if (relative.Length == 0)
            return root;
        return RemotePath.IsRemote(root) ? RemotePath.Combine(root, relative.Replace('\\', '/')) : Path.Combine(root, relative);
    }

    /// <summary>One side of the comparison: a folder on disk, or anywhere the panels' file system reaches.</summary>
    sealed record Side(string Root, VirtualFileSystem? Vfs)
    {
        public bool IsLocal => this.Vfs == null || !RemotePath.IsRemote(this.Root) && Directory.Exists(this.Root);
    }

    static async Task Walk(Side left, Side right, string rel, WildcardMask mask, CompareOptions o, List<CompareItem> results, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var l = await List(left, rel, o, ct).ConfigureAwait(false);
        var r = await List(right, rel, o, ct).ConfigureAwait(false);
        var names = l.Keys.Union(r.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);

        // folders the mask leaves out, and files it doesn't match, aren't compared at all
        var wanted = names.Where(name =>
        {
            var isDir = (l.GetValueOrDefault(name) ?? r.GetValueOrDefault(name))!.IsDirectory;
            return isDir ? !mask.IsDirectoryExcluded(name) : mask.IsMatch(name);
        });

        foreach (var name in wanted)
        {
            ct.ThrowIfCancellationRequested();
            l.TryGetValue(name, out var le);
            r.TryGetValue(name, out var re);
            var childRel = rel.Length == 0 ? name : Path.Combine(rel, name);

            if ((le ?? re)!.IsDirectory)
            {
                if (le != null && re != null)
                {
                    if (o.Recursive)
                        await Walk(left, right, childRel, mask, o, results, ct).ConfigureAwait(false);
                }
                else
                {
                    results.Add(new CompareItem(childRel, true, le, re, le != null ? CompareState.LeftOnly : CompareState.RightOnly));
                }
            }
            else
            {
                CompareState state;
                if (le == null)
                    state = CompareState.RightOnly;
                else if (re == null)
                    state = CompareState.LeftOnly;
                else
                    state = await CompareFiles(le, re, left, right, o, ct).ConfigureAwait(false);

                results.Add(new CompareItem(childRel, false, le, re, state));
            }
        }
    }

    static async Task<Dictionary<string, FileEntry>> List(Side side, string rel, CompareOptions o, CancellationToken ct)
    {
        var dict = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        var path = Join(side.Root, rel);
        if (side.IsLocal)
        {
            if (!Directory.Exists(path))
                return dict;

            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts)
                .Select(FileEntry.FromInfo)
                .Where(e => o.IncludeHidden || !e.IsHidden);
            foreach (var e in entries)
                dict[e.Name] = e;
            return dict;
        }

        IReadOnlyList<FileEntry> listed;
        try
        {
            listed = await side.Vfs!.ListAsync(path, o.IncludeHidden, ct).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException)
        {
            return dict;
        }
        foreach (var e in listed.Where(x => !x.IsParentLink))
            dict[e.Name] = e;
        return dict;
    }

    static async Task<CompareState> CompareFiles(FileEntry l, FileEntry r, Side left, Side right, CompareOptions o, CancellationToken ct)
    {
        var sameSize = l.Size == r.Size;
        var diff = l.Modified - r.Modified;
        var sameTime = o.IgnoreDate || diff.Duration() <= o.TimeTolerance;

        if (o.CompareContent)
        {
            if (!sameSize)
                return o.IgnoreDate ? CompareState.Different : TimeState(diff, o);

            var equal = left.IsLocal && right.IsLocal
                ? await ContentEqualAsync(l.FullPath, r.FullPath, ct).ConfigureAwait(false)
                : await StreamsEqualAsync(left.Vfs!, l.FullPath, r.FullPath, ct).ConfigureAwait(false);
            if (equal)
                return CompareState.Equal;

            return o.IgnoreDate || sameTime ? CompareState.Different : TimeState(diff, o);
        }

        if (sameSize && sameTime)
            return CompareState.Equal;

        if (o.IgnoreDate || sameTime)
            return CompareState.Different;

        return TimeState(diff, o);
    }

    static CompareState TimeState(TimeSpan diff, CompareOptions o)
        => diff.Duration() <= o.TimeTolerance ? CompareState.Different : diff > TimeSpan.Zero ? CompareState.LeftNewer : CompareState.RightNewer;

    public static async Task<bool> ContentEqualAsync(string a, string b, CancellationToken ct)
    {
        const int size = 64 * 1024;
        await using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, size, true);
        await using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, size, true);
        if (fa.Length != fb.Length)
            return false;
        return await StreamsEqualAsync(fa, fb, ct).ConfigureAwait(false);
    }

    /// <summary>Two files anywhere the panels reach - read side by side, a block at a time.</summary>
    static async Task<bool> StreamsEqualAsync(VirtualFileSystem vfs, string a, string b, CancellationToken ct)
    {
        await using var fa = await vfs.OpenReadAsync(a, ct).ConfigureAwait(false);
        await using var fb = await vfs.OpenReadAsync(b, ct).ConfigureAwait(false);
        return await StreamsEqualAsync(fa, fb, ct).ConfigureAwait(false);
    }

    static async Task<bool> StreamsEqualAsync(Stream fa, Stream fb, CancellationToken ct)
    {
        const int size = 64 * 1024;

        var ba = new byte[size];
        var bb = new byte[size];
        while (true)
        {
            var ra = await fa.ReadAtLeastAsync(ba, size, false, ct).ConfigureAwait(false);
            var rb = await fb.ReadAtLeastAsync(bb, size, false, ct).ConfigureAwait(false);
            if (ra != rb)
                return false;
            if (ra == 0)
                return true;
            if (!ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, rb)))
                return false;
        }
    }
}
