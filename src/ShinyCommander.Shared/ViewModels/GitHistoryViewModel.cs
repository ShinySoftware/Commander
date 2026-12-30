using ShinyCommander.Core.Git;

namespace ShinyCommander.ViewModels;

/// <summary>A commit in the history list, with its slice of the branch graph.</summary>
public sealed partial class GitCommitRow(GitCommit commit, GraphRow graph) : ObservableObject
{
    public GitCommit Commit { get; } = commit;
    public GraphRow Graph { get; } = graph;
    public string Subject => this.Commit.Subject;
    public string Meta => $"{this.Commit.ShortSha} · {this.Commit.Author} · {ForgeViewModel.Ago(this.Commit.Date.UtcDateTime)}";
    public string RefsText => String.Join(", ", this.Commit.Refs.Where(x => x != "HEAD").Select(x => x.StartsWith("tag: ", StringComparison.Ordinal) ? x[5..] : x));
    public bool HasRefs => this.RefsText.Length > 0;
    public FontAttributes SubjectFont => this.Commit.Refs.Contains("HEAD") ? FontAttributes.Bold : FontAttributes.None;

    /// <summary>The graph column's width - the same on every row, so the subjects line up.</summary>
    [ObservableProperty]
    public partial double GraphWidth { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A branch or tag in the Branches list.</summary>
public sealed partial class GitRefRow(GitRef gitRef) : ObservableObject
{
    public GitRef Ref { get; } = gitRef;
    public string Icon => this.Ref.Kind switch
    {
        GitRefKind.Remote => "cloud",
        GitRefKind.Tag => "tag",
        GitRefKind.Worktree => "folder",
        GitRefKind.Submodule => "link",
        _ => "shuffle"
    };
    public string Title => this.Ref.Kind == GitRefKind.Worktree ? System.IO.Path.GetFileName(this.Ref.Name.TrimEnd(System.IO.Path.DirectorySeparatorChar)) : this.Ref.Name;
    public string Subtitle => String.Join(" · ", new[]
    {
        this.Ref.Subject,
        this.Ref.Date is { } date ? ForgeViewModel.Ago(date.UtcDateTime) : null
    }.Where(x => !String.IsNullOrWhiteSpace(x)));
    public string Pill => this.Ref switch
    {
        { Kind: GitRefKind.Worktree, IsCurrent: true } => L.History_ThisWorktree,
        { Kind: GitRefKind.Worktree or GitRefKind.Submodule } => String.Empty,
        { IsCurrent: true } => L.History_Current,
        { UpstreamGone: true } => L.History_Gone,
        { Ahead: > 0 } or { Behind: > 0 } => GitHistoryViewModel.Track(this.Ref.Ahead, this.Ref.Behind),
        _ => String.Empty
    };
    public bool HasPill => this.Pill.Length > 0;
    public Color PillColor => this.Ref.IsCurrent ? GitHistoryViewModel.Accent : GitHistoryViewModel.Neutral;
    public FontAttributes TitleFont => this.Ref.IsCurrent ? FontAttributes.Bold : FontAttributes.None;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A file a commit (or a range) changed.</summary>
public sealed partial class GitChangeRow(GitChange change) : ObservableObject
{
    public GitChange Change { get; } = change;
    public string Letter => this.Change.Letter;
    public string Name => this.Change.OldPath == null ? this.Change.Path : $"{this.Change.OldPath} → {this.Change.Path}";
    public Color LetterColor => this.Change.State switch
    {
        GitFileState.Added => GitHistoryViewModel.Added,
        GitFileState.Deleted => GitHistoryViewModel.Deleted,
        GitFileState.Renamed => GitHistoryViewModel.Accent,
        _ => GitHistoryViewModel.Modified
    };

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A line of a file with the commit that last changed it; the commit shows on the first line of its run.</summary>
public sealed partial class GitBlameRow(GitBlameLine line, bool isRunStart) : ObservableObject
{
    public GitBlameLine Line { get; } = line;
    public string Number => this.Line.Number.ToString();
    public string Text => this.Line.Text.Length == 0 ? " " : this.Line.Text.Replace("\t", "    ");
    public string Who => !isRunStart
        ? String.Empty
        : this.Line.IsUncommitted
            ? L.History_NotCommitted
            : $"{this.Line.ShortSha} {this.Line.Author} · {ForgeViewModel.Ago(this.Line.Date.UtcDateTime)}";
    public bool IsRunStart => isRunStart;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// A repository's history in a panel: the commits with their branch and merge graph, the branches and tags (and the
/// other work trees and submodules), what's incoming from and outgoing to the upstream, and any two refs compared -
/// with each commit's files and diffs. It narrows to one file or folder (that file's history, or who changed each of its
/// lines) and searches messages, authors and code. A file as it was in a commit saves to the other panel (F5); a whole
/// commit opens there as a read-only folder; commits and branches have their actions - cherry-pick, revert, reset,
/// merge, rebase, branch and tag here, rename and delete.
/// </summary>
public partial class GitHistoryViewModel(IAppDialogs dialogs, VirtualFileSystem vfs, INavigator navigator) : ObservableObject, IPanelMode, IPanelModeExport
{
    public static readonly Color Accent = Color.FromArgb("#4C8EDA");
    public static readonly Color Neutral = Color.FromArgb("#8B949E");
    public static readonly Color Added = Color.FromArgb("#2DA44E");
    public static readonly Color Deleted = Color.FromArgb("#E5534B");
    public static readonly Color Modified = Color.FromArgb("#D29922");

    const int Page = 300;
    const double LaneWidth = 12;

    // ---- as a panel mode ----------------------------------------------------------------------------

    public IPanelModeHost? Host { get; set; }

    public string ModeTitle => this.PathFilter is { Length: > 0 } path
        ? L.History_TitleFormat(System.IO.Path.GetFileName(path))
        : this.RepoName.Length > 0 ? L.History_TitleFormat(this.RepoName) : L.History_Title;
    public string ModeIcon => "clock";

    public Task ReloadAsync() => this.Reload();

    // the versions here aren't files on disk: F5 saves the picked one instead (ExportAsync)
    public IReadOnlyList<string> SelectedPaths => [];

    public void OnAppearing()
    {
        this.Diff.WhitespaceChanged -= this.OnWhitespaceChanged;
        this.Diff.WhitespaceChanged += this.OnWhitespaceChanged;
        if (!this.started)
        {
            this.started = true;
            _ = this.Reload();
        }
    }

    public void OnDisappearing()
    {
        this.cts?.Cancel();
        this.Diff.WhitespaceChanged -= this.OnWhitespaceChanged;
    }

    void OnWhitespaceChanged(object? sender, EventArgs e)
    {
        if (this.selectedChange is { } change)
            _ = this.SelectChange(change);
    }

    bool started;
    CancellationTokenSource? cts;
    string root = String.Empty;

    /// <summary>
    /// Opens on <paramref name="view"/> (0 history, 1 branches, 2 incoming, 3 outgoing, 4 compare) of the work tree at
    /// <paramref name="workTree"/> - narrowed to <paramref name="path"/> (relative to it) when one is given, a single
    /// file's (<paramref name="pathIsFile"/>) on its commits or, with <paramref name="blame"/>, its lines.
    /// </summary>
    public void Start(string workTree, int view = 0, string? path = null, bool pathIsFile = false, bool blame = false)
    {
        this.root = workTree;
        this.RepoName = System.IO.Path.GetFileName(workTree.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        this.started = false;
        this.PathFilter = String.IsNullOrEmpty(path) ? null : path;
        this.PathIsFile = pathIsFile && this.PathFilter != null;
        this.FileModeIndex = blame && this.PathIsFile ? 1 : 0;
        this.ViewIndex = view;
    }

    /// <summary>Another view of the same repository, while it's shown.</summary>
    public void Show(int view) => this.ViewIndex = view;

    public string Root => this.root;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeTitle))]
    public partial string RepoName { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadText), nameof(HasUpstream), nameof(NoUpstream))]
    public partial GitRef? Head { get; set; }

    /// <summary>"main → origin/main" under the title.</summary>
    public string HeadText => this.Head switch
    {
        null => L.Git_Detached,
        { HasUpstream: true } h => $"{h.Name} → {h.Upstream}",
        { } h => h.Name
    };

    public bool HasUpstream => this.Head?.HasUpstream == true;
    public bool NoUpstream => !this.HasUpstream;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCommits), nameof(ShowBranches), nameof(ShowHistoryFilter), nameof(ShowCompare), nameof(ShowSync), nameof(ShowNoUpstream), nameof(ShowFileModes), nameof(ShowBlame))]
    public partial int ViewIndex { get; set; } = -1;

    partial void OnViewIndexChanged(int value)
    {
        if (this.started)
            _ = this.LoadView();
    }

    public bool ShowCommits => this.ViewIndex != 1 && !this.ShowNoUpstream && !this.ShowBlame;
    public bool ShowBranches => this.ViewIndex == 1;
    public bool ShowHistoryFilter => this.ViewIndex == 0;
    public bool ShowCompare => this.ViewIndex == 4;
    public bool ShowSync => this.ViewIndex is 2 or 3;
    public bool ShowNoUpstream => this.ViewIndex is 2 or 3 && this.NoUpstream;

    [ObservableProperty]
    public partial string IncomingLabel { get; set; } = L.History_Incoming;

    [ObservableProperty]
    public partial string OutgoingLabel { get; set; } = L.History_Outgoing;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string Message { get; set; } = String.Empty;

    public bool ShowMessage => this.Message.Length > 0;

    partial void OnMessageChanged(string value) => this.OnPropertyChanged(nameof(this.ShowMessage));

    // ---- narrowing: one file or folder, and a search ------------------------------------------------

    /// <summary>The file or folder (relative to the root) the history is narrowed to, or null for all of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPathFilter), nameof(PathLabel), nameof(ModeTitle))]
    public partial string? PathFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFileModes), nameof(ShowBlame), nameof(ShowCommits))]
    public partial bool PathIsFile { get; set; }

    public bool HasPathFilter => this.PathFilter != null;
    public string PathLabel => this.PathFilter == null ? String.Empty : L.History_OnlyFormat(this.PathFilter);

    /// <summary>A single file's history: 0 its commits, 1 who changed each line (blame).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBlame), nameof(ShowCommits))]
    public partial int FileModeIndex { get; set; }

    partial void OnFileModeIndexChanged(int value)
    {
        if (this.started && this.ViewIndex == 0)
            _ = this.LoadView();
    }

    public bool ShowFileModes => this.ViewIndex == 0 && this.PathIsFile;
    public bool ShowBlame => this.ShowFileModes && this.FileModeIndex == 1;

    [RelayCommand]
    async Task ClearPath()
    {
        this.PathFilter = null;
        this.PathIsFile = false;
        this.FileModeIndex = 0;
        await this.LoadView();
    }

    /// <summary>What the search box looks in: 0 messages, 1 authors, 2 the code itself.</summary>
    public IReadOnlyList<string> SearchKinds { get; } = [L.History_SearchMessage, L.History_SearchAuthor, L.History_SearchCode];

    [ObservableProperty]
    public partial int SearchKindIndex { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = String.Empty;

    partial void OnSearchKindIndexChanged(int value)
    {
        if (this.started && this.SearchText.Trim().Length > 0)
            _ = this.LoadView();
    }

    [RelayCommand]
    Task Search() => this.LoadView();

    [RelayCommand]
    Task ClearSearch()
    {
        this.SearchText = String.Empty;
        return this.LoadView();
    }

    GitLogFilter? Filter()
    {
        var text = this.SearchText.Trim();
        var filter = new GitLogFilter
        {
            Path = this.PathFilter,
            PathIsFile = this.PathIsFile,
            Message = this.SearchKindIndex == 0 && text.Length > 0 ? text : null,
            Author = this.SearchKindIndex == 1 && text.Length > 0 ? text : null,
            Content = this.SearchKindIndex == 2 && text.Length > 0 ? text : null
        };
        return filter.IsEmpty ? null : filter;
    }

    bool IsSearching => this.SearchText.Trim().Length > 0;

    // ---- refs: the history filter and the compare pickers -------------------------------------------

    IReadOnlyList<GitRef> refs = [];

    /// <summary>The history filter: everything, or one branch or tag.</summary>
    public ObservableCollection<string> Filters { get; } = [];

    [ObservableProperty]
    public partial int FilterIndex { get; set; }

    partial void OnFilterIndexChanged(int value)
    {
        if (this.started && this.ViewIndex == 0 && value >= 0)
            _ = this.LoadView();
    }

    /// <summary>Every branch and tag (and HEAD) to compare.</summary>
    public ObservableCollection<string> RefNames { get; } = [];

    [ObservableProperty]
    public partial int BaseIndex { get; set; } = -1;

    [ObservableProperty]
    public partial int CompareIndex { get; set; } = -1;

    partial void OnBaseIndexChanged(int value) => this.CompareChanged();
    partial void OnCompareIndexChanged(int value) => this.CompareChanged();

    void CompareChanged()
    {
        if (this.started && this.ViewIndex == 4 && this.BaseIndex >= 0 && this.CompareIndex >= 0)
            _ = this.LoadView();
    }

    /// <summary>Which side of the comparison is listed: 0 the compared ref's own commits, 1 the base's.</summary>
    [ObservableProperty]
    public partial int SideIndex { get; set; }

    partial void OnSideIndexChanged(int value)
    {
        if (this.started && this.ViewIndex == 4)
            _ = this.LoadView();
    }

    [ObservableProperty]
    public partial string AheadLabel { get; set; } = L.History_Ahead;

    [ObservableProperty]
    public partial string BehindLabel { get; set; } = L.History_Behind;

    [ObservableProperty]
    public partial string CompareSummary { get; set; } = String.Empty;

    string? BaseRef => this.BaseIndex >= 0 && this.BaseIndex < this.RefNames.Count ? this.RefNames[this.BaseIndex] : null;
    string? CompareRef => this.CompareIndex >= 0 && this.CompareIndex < this.RefNames.Count ? this.RefNames[this.CompareIndex] : null;

    /// <summary>Opens Compare with <paramref name="baseRef"/> against <paramref name="head"/>.</summary>
    public void CompareRefs(string baseRef, string head)
    {
        var started = this.started;
        this.started = false;
        this.BaseIndex = this.RefNames.IndexOf(baseRef);
        this.CompareIndex = this.RefNames.IndexOf(head);
        this.SideIndex = 0;
        this.ViewIndex = 4;
        this.started = started;
        if (started)
            _ = this.LoadView();
    }

    /// <summary>Both compared refs as folders, side by side in Sync Dirs - what differs, file by file.</summary>
    [RelayCommand]
    async Task CompareAsFolders()
    {
        if (this.BaseRef is { } baseRef && this.CompareRef is { } head)
            await this.OpenFolderComparison(head, baseRef);
    }

    // ---- loading ------------------------------------------------------------------------------------

    [RelayCommand]
    async Task Reload()
    {
        if (this.root.Length == 0)
            return;

        this.started = true;
        var ct = this.Restart();
        IReadOnlyList<GitWorktree> worktrees;
        IReadOnlyList<GitSubmodule> submodules;
        try
        {
            this.refs = await Task.Run(() => GitHistory.GetRefsAsync(this.root, ct), ct);
            worktrees = await Task.Run(() => GitManage.GetWorktreesAsync(this.root, ct), ct);
            submodules = await Task.Run(() => GitManage.GetSubmodulesAsync(this.root, ct), ct);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Message = ex.Message;
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        this.Head = this.refs.FirstOrDefault(x => x.IsCurrent);
        this.IncomingLabel = this.HasUpstream && this.Head!.Behind > 0 ? L.History_IncomingFormat(this.Head.Behind) : L.History_Incoming;
        this.OutgoingLabel = this.HasUpstream && this.Head!.Ahead > 0 ? L.History_OutgoingFormat(this.Head.Ahead) : L.History_Outgoing;
        this.OnPropertyChanged(nameof(this.ShowCommits));
        this.OnPropertyChanged(nameof(this.ShowNoUpstream));

        // filling the pickers mustn't load each time one moves: once, below
        this.started = false;
        var filter = this.FilterIndex;
        this.Filters.Clear();
        this.Filters.Add(L.History_AllBranches);
        foreach (var r in this.refs)
            this.Filters.Add(r.Name);
        this.FilterIndex = filter >= 0 && filter < this.Filters.Count ? filter : 0;

        var (baseRef, head) = (this.BaseRef, this.CompareRef);
        this.RefNames.Clear();
        this.RefNames.Add("HEAD");
        foreach (var r in this.refs)
            this.RefNames.Add(r.Name);
        // compare the branch with its upstream to begin with - or with main
        var defaultBase = this.Head?.Upstream ?? this.refs.FirstOrDefault(x => x.Name is "main" or "master" or "origin/main" or "origin/master" && !x.IsCurrent)?.Name ?? "HEAD";
        this.BaseIndex = this.RefNames.IndexOf(baseRef ?? defaultBase);
        this.CompareIndex = this.RefNames.IndexOf(head ?? "HEAD");

        this.started = true;

        this.BranchRows.Clear();
        foreach (var r in this.refs)
            this.BranchRows.Add(new GitRefRow(r));
        // the other work trees (the first one is the main one), then the submodules
        var here = System.IO.Path.GetFullPath(this.root).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        var trees = worktrees.Count > 1 ? worktrees : [];
        foreach (var tree in trees)
        {
            var isHere = String.Equals(System.IO.Path.GetFullPath(tree.Path).TrimEnd(System.IO.Path.DirectorySeparatorChar), here, StringComparison.Ordinal);
            this.BranchRows.Add(new GitRefRow(new GitRef(tree.Path, GitRefKind.Worktree, isHere, tree.Sha, null, 0, 0, false, null, tree.Branch ?? L.Git_Detached)));
        }
        foreach (var sub in submodules)
        {
            var state = !sub.IsInitialized ? L.History_SubmoduleNotCheckedOut : sub.IsModified ? L.History_SubmoduleMoved : sub.Sha[..Math.Min(8, sub.Sha.Length)];
            this.BranchRows.Add(new GitRefRow(new GitRef(sub.Path, GitRefKind.Submodule, false, sub.Sha, null, 0, 0, false, null, state)));
        }

        await this.LoadView();
    }

    CancellationToken Restart()
    {
        this.cts?.Cancel();
        this.cts = new CancellationTokenSource();
        return this.cts.Token;
    }

    // what the commit list holds now: the revisions it was asked for, how many came, and the range "All changes" diffs
    IReadOnlyList<string> revisions = [];
    (string Base, string Head)? range;

    async Task LoadView()
    {
        this.ClearDetail();
        this.Message = String.Empty;
        this.HasMore = false;
        this.Commits.Clear();
        this.BlameRows.Clear();
        this.range = null;
        this.OnPropertyChanged(nameof(this.ShowAllChanges));

        switch (this.ViewIndex)
        {
            case 0 when this.ShowBlame:
                await this.LoadBlame();
                return;

            case 0:
                var filter = this.FilterIndex <= 0 || this.FilterIndex >= this.Filters.Count ? null : this.Filters[this.FilterIndex];
                // one file's history follows that file along the branch checked out, unless a branch is picked
                this.revisions = filter != null ? [filter] : this.PathIsFile ? ["HEAD"] : GitHistory.AllRefs;
                break;

            case 1:
                return;

            case 2 or 3 when !this.HasUpstream:
                return;

            case 2:
                // what the upstream has that this branch doesn't - and together, what it changed since they parted
                this.revisions = ["HEAD.." + this.Head!.Upstream];
                this.range = ("HEAD", this.Head.Upstream!);
                break;

            case 3:
                this.revisions = [this.Head!.Upstream + "..HEAD"];
                this.range = (this.Head.Upstream!, "HEAD");
                break;

            default:
                if (this.BaseRef is not { } baseRef || this.CompareRef is not { } head)
                    return;
                await this.LoadComparison(baseRef, head);
                var (from, to) = this.SideIndex == 0 ? (baseRef, head) : (head, baseRef);
                this.revisions = [$"{from}..{to}"];
                this.range = (from, to);
                break;
        }
        this.OnPropertyChanged(nameof(this.ShowAllChanges));
        await this.LoadCommits(0);
    }

    async Task LoadComparison(string baseRef, string head)
    {
        try
        {
            var counts = await Task.Run(() => GitHistory.GetAheadBehindAsync(this.root, baseRef, head));
            this.AheadLabel = L.History_AheadFormat(head, counts.Ahead);
            this.BehindLabel = L.History_BehindFormat(baseRef, counts.Behind);
            this.CompareSummary = counts is { Ahead: 0, Behind: 0 }
                ? L.History_SameFormat(head, baseRef)
                : L.History_CompareSummaryFormat(head, counts.Ahead, counts.Behind, baseRef);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.CompareSummary = ex.Message;
        }
    }

    [ObservableProperty]
    public partial bool HasMore { get; set; }

    [RelayCommand]
    Task LoadMore() => this.LoadCommits(this.Commits.Count);

    async Task LoadCommits(int skip)
    {
        var ct = this.Restart();
        this.IsLoading = true;
        try
        {
            // the graph needs the whole list laid out from the top: lay out again with what's already there
            var filter = this.Filter();
            var more = await Task.Run(() => GitHistory.GetLogAsync(this.root, this.revisions, filter, Page, skip, ct), ct);
            var all = this.Commits.Select(x => x.Commit).Concat(more).ToList();
            // a narrowed list skips commits in between: its lines would join the wrong ones - no graph then
            var graph = filter == null ? GitGraph.Layout(all) : all.Select(_ => new GraphRow(0, 0, [], 1, false)).ToList();
            var width = Math.Min(graph.Count == 0 ? 1 : graph.Max(x => x.Width), 10) * LaneWidth + 6;

            var rows = all.Select((commit, i) => new GitCommitRow(commit, graph[i]) { GraphWidth = width }).ToList();
            var selected = this.selectedCommit?.Commit.Sha;
            this.Commits.Clear();
            foreach (var row in rows)
            {
                row.IsSelected = row.Commit.Sha == selected;
                this.Commits.Add(row);
            }
            this.HasMore = more.Count == Page;
            this.OnPropertyChanged(nameof(this.ShowAllChanges));
            if (this.Commits.Count == 0)
            {
                this.Message = this.ViewIndex switch
                {
                    _ when this.IsSearching => L.History_NothingFound,
                    2 => L.History_NothingIncoming,
                    3 => L.History_NothingOutgoing,
                    4 => L.History_NothingThatSide,
                    _ => L.History_NoCommits
                };
            }
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Message = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            this.IsLoading = false;
        }
    }

    public ObservableCollection<GitCommitRow> Commits { get; } = [];
    public ObservableCollection<GitRefRow> BranchRows { get; } = [];
    public ObservableCollection<GitBlameRow> BlameRows { get; } = [];

    /// <summary>"All changes" above the list: the range's commits together, as one diff.</summary>
    public bool ShowAllChanges => this.range != null && this.ViewIndex != 0 && this.Commits.Count > 0;

    async Task LoadBlame()
    {
        if (this.PathFilter is not { } path)
            return;
        var ct = this.Restart();
        this.IsLoading = true;
        try
        {
            var lines = await Task.Run(() => GitHistory.BlameAsync(this.root, path, null, ct), ct);
            string? previous = null;
            foreach (var line in lines)
            {
                this.BlameRows.Add(new GitBlameRow(line, line.Sha != previous));
                previous = line.Sha;
            }
            if (this.BlameRows.Count == 0)
                this.Message = L.History_EmptyFile;
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Message = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            this.IsLoading = false;
        }
    }

    /// <summary>A line in the blame: the commit that last changed it, in the detail.</summary>
    [RelayCommand]
    async Task SelectBlame(GitBlameRow row)
    {
        this.Host?.Activate();
        foreach (var other in this.BlameRows.Where(x => x.IsSelected))
            other.IsSelected = false;
        // the whole run of lines from that commit lights up
        foreach (var same in this.BlameRows.Where(x => x.Line.Sha == row.Line.Sha))
            same.IsSelected = true;

        if (row.Line.IsUncommitted)
        {
            this.ClearDetail(keepBlame: true);
            this.DetailTitle = L.History_NotCommitted;
            this.DetailBody = L.History_NotCommittedBody;
            return;
        }
        var commit = await Task.Run(() => GitHistory.GetCommitRowAsync(this.root, row.Line.Sha));
        if (commit != null)
            await this.ShowCommit(commit, null, keepBlame: true);
    }

    // ---- the detail: a commit, a range, or a branch -------------------------------------------------

    GitCommit? shownCommit;
    GitCommitRow? selectedCommit;
    GitRefRow? selectedRef;
    GitChangeRow? selectedChange;
    // the revision the listed files are at - a commit, or the range's head - and, for a range, its base
    string? detailRevision;
    string? detailBase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(NoSelection))]
    public partial string DetailTitle { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string DetailMeta { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBody))]
    public partial string DetailBody { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefActions), nameof(ShowFileDetail), nameof(HasPlaceActions))]
    public partial bool IsRefDetail { get; set; }

    public bool ShowFileDetail => !this.IsRefDetail;

    public bool HasSelection => this.DetailTitle.Length > 0;
    public bool NoSelection => !this.HasSelection;
    public bool HasBody => this.DetailBody.Length > 0;

    /// <summary>A branch or tag: its history, compared, switched to, and the rest under More.</summary>
    public bool HasRefActions => this.IsRefDetail && this.selectedRef?.Ref.Kind is GitRefKind.Local or GitRefKind.Remote or GitRefKind.Tag;

    /// <summary>A work tree or submodule: opened in the other panel.</summary>
    public bool HasPlaceActions => this.IsRefDetail && this.selectedRef?.Ref.Kind is GitRefKind.Worktree or GitRefKind.Submodule;

    public bool CanSwitch => this.selectedRef is { Ref: { IsCurrent: false, Kind: GitRefKind.Local or GitRefKind.Remote } };

    [ObservableProperty]
    public partial bool IsDetailLoading { get; set; }

    /// <summary>A single commit is picked (not a range or a branch): it has a SHA to copy, and its actions.</summary>
    [ObservableProperty]
    public partial bool IsCommitDetail { get; set; }

    public ObservableCollection<GitChangeRow> Changes { get; } = [];

    /// <summary>The file list as tall as its files, up to four - the diff below gets the rest.</summary>
    public double FilesHeight => Math.Clamp(this.Changes.Count, 1, 4) * 22;

    public DiffModel Diff { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveFile))]
    public partial bool HasChange { get; set; }

    /// <summary>A picked file that's still there at the revision (not deleted by it) - it can be saved.</summary>
    public bool CanSaveFile => this.HasChange && this.selectedChange?.Change.State != GitFileState.Deleted;

    /// <summary>The revision whose files "Browse files" opens: the commit, or the range's head.</summary>
    public bool CanBrowse => this.detailRevision != null;

    void ClearDetail(bool keepBlame = false)
    {
        this.shownCommit = null;
        this.selectedCommit = null;
        this.selectedRef = null;
        this.selectedChange = null;
        this.detailRevision = null;
        this.detailBase = null;
        this.DetailTitle = String.Empty;
        this.DetailMeta = String.Empty;
        this.DetailBody = String.Empty;
        this.IsRefDetail = false;
        this.IsCommitDetail = false;
        this.HasChange = false;
        this.Changes.Clear();
        this.OnPropertyChanged(nameof(this.FilesHeight));
        this.OnPropertyChanged(nameof(this.CanBrowse));
        this.Diff.Clear();
        foreach (var row in this.Commits.Where(x => x.IsSelected))
            row.IsSelected = false;
        foreach (var row in this.BranchRows.Where(x => x.IsSelected))
            row.IsSelected = false;
        if (!keepBlame)
        {
            foreach (var row in this.BlameRows.Where(x => x.IsSelected))
                row.IsSelected = false;
        }
    }

    [RelayCommand]
    Task SelectCommit(GitCommitRow row) => this.ShowCommit(row.Commit, row);

    async Task ShowCommit(GitCommit commit, GitCommitRow? row, bool keepBlame = false)
    {
        this.Host?.Activate();
        this.ClearDetail(keepBlame);
        this.shownCommit = commit;
        this.selectedCommit = row;
        if (row != null)
            row.IsSelected = true;
        this.IsCommitDetail = true;
        this.detailRevision = commit.Sha;
        this.OnPropertyChanged(nameof(this.CanBrowse));
        this.DetailTitle = commit.Subject;
        this.DetailMeta = $"{commit.ShortSha} · {commit.Author} <{commit.Email}> · {commit.Date.ToLocalTime():g}";

        this.IsDetailLoading = true;
        try
        {
            var detail = await Task.Run(() => GitHistory.GetCommitAsync(this.root, commit.Sha));
            var changes = await Task.Run(() => GitHistory.GetChangesAsync(this.root, commit));
            if (this.shownCommit != commit)
                return;

            var body = detail.Message.Length > commit.Subject.Length ? detail.Message[commit.Subject.Length..].Trim() : String.Empty;
            var extra = new List<string>();
            if (commit.IsMerge)
                extra.Add(L.History_MergeOfFormat(String.Join(", ", commit.Parents.Select(x => x[..Math.Min(8, x.Length)]))));
            if (detail.Committer != commit.Author)
                extra.Add(L.History_CommittedByFormat(detail.Committer));
            this.DetailBody = String.Join("\n\n", new[] { body, String.Join(" · ", extra) }.Where(x => x.Length > 0));
            // a file's history picks that file's change first
            this.ShowChanges(changes, this.PathIsFile ? this.PathFilter : null);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.DetailBody = ex.Message;
        }
        finally
        {
            this.IsDetailLoading = false;
        }
    }

    /// <summary>The range's commits as one: what the compared side changed since the two parted.</summary>
    [RelayCommand]
    async Task SelectAllChanges()
    {
        if (this.range is not { } r)
            return;

        this.Host?.Activate();
        this.ClearDetail();
        this.detailBase = r.Base;
        this.detailRevision = r.Head;
        this.OnPropertyChanged(nameof(this.CanBrowse));
        this.DetailTitle = L.History_AllChangesTitleFormat(r.Base, r.Head);
        this.IsDetailLoading = true;
        try
        {
            var changes = await Task.Run(() => GitHistory.GetRangeChangesAsync(this.root, r.Base, r.Head));
            this.DetailMeta = L.History_FilesFormat(changes.Count, this.Commits.Count);
            this.ShowChanges(changes, null);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.DetailBody = ex.Message;
        }
        finally
        {
            this.IsDetailLoading = false;
        }
    }

    void ShowChanges(IReadOnlyList<GitChange> changes, string? prefer)
    {
        this.Changes.Clear();
        foreach (var change in changes)
            this.Changes.Add(new GitChangeRow(change));
        this.OnPropertyChanged(nameof(this.FilesHeight));
        var first = this.Changes.FirstOrDefault(x => x.Change.Path == prefer) ?? this.Changes.FirstOrDefault();
        if (first != null)
            _ = this.SelectChange(first);
    }

    [RelayCommand]
    async Task SelectChange(GitChangeRow row)
    {
        this.Host?.Activate();
        foreach (var other in this.Changes.Where(x => x.IsSelected))
            other.IsSelected = false;
        row.IsSelected = true;
        this.selectedChange = row;
        this.HasChange = true;
        var ws = this.Diff.IgnoreWhitespace;
        try
        {
            var patch = this.detailBase != null
                ? await Task.Run(() => GitHistory.GetRangePatchAsync(this.root, this.detailBase, this.detailRevision!, row.Change, ws))
                : this.shownCommit is { } commit
                    ? await Task.Run(() => GitHistory.GetPatchAsync(this.root, commit, row.Change, ws))
                    : String.Empty;
            if (this.selectedChange != row)
                return;
            this.Diff.Show(patch);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Diff.ShowMessage(ex.Message);
        }
    }

    [RelayCommand]
    async Task SelectRef(GitRefRow row)
    {
        this.Host?.Activate();
        this.ClearDetail();
        this.selectedRef = row;
        row.IsSelected = true;
        this.IsRefDetail = true;
        this.OnPropertyChanged(nameof(this.CanSwitch));
        this.OnPropertyChanged(nameof(this.HasRefActions));
        this.OnPropertyChanged(nameof(this.HasPlaceActions));
        var r = row.Ref;
        this.DetailTitle = r.Kind == GitRefKind.Worktree ? row.Title : r.Name;

        if (r.Kind is GitRefKind.Worktree or GitRefKind.Submodule)
        {
            this.DetailMeta = r.Kind == GitRefKind.Worktree ? r.Name : L.History_SubmoduleAtFormat(r.Sha[..Math.Min(8, r.Sha.Length)]);
            this.DetailBody = r.Kind == GitRefKind.Worktree ? L.History_WorktreeOnFormat(r.Subject) : r.Subject;
            return;
        }

        this.DetailMeta = String.Join(" · ", new[]
        {
            r.Sha[..Math.Min(8, r.Sha.Length)],
            r.Upstream is { } upstream ? (r.UpstreamGone ? L.History_UpstreamGoneFormat(upstream) : L.History_TracksFormat(upstream, Track(r.Ahead, r.Behind))) : null,
            r.Date is { } date ? date.ToLocalTime().ToString("g") : null
        }.Where(x => !String.IsNullOrEmpty(x)));
        this.DetailBody = r.Subject;

        if (r.IsCurrent || this.Head == null)
            return;
        try
        {
            var counts = await Task.Run(() => GitHistory.GetAheadBehindAsync(this.root, "HEAD", r.Name));
            if (this.selectedRef == row)
                this.DetailBody = $"{r.Subject}\n\n{L.History_CompareSummaryFormat(r.Name, counts.Ahead, counts.Behind, this.Head.Name)}";
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            // the counts are extra: the branch still shows
        }
    }

    /// <summary>The picked branch's own history.</summary>
    [RelayCommand]
    void ShowRefHistory()
    {
        if (this.selectedRef is not { } row)
            return;
        var started = this.started;
        this.started = false;
        this.FilterIndex = this.Filters.IndexOf(row.Ref.Name);
        this.ViewIndex = 0;
        this.started = started;
        _ = this.LoadView();
    }

    /// <summary>The picked branch compared with the one checked out.</summary>
    [RelayCommand]
    void CompareRefWithHead()
    {
        if (this.selectedRef is { } row)
            this.CompareRefs("HEAD", row.Ref.Name);
    }

    [RelayCommand]
    async Task SwitchToRef()
    {
        if (this.selectedRef is not { Ref: var r } || !this.CanSwitch)
            return;
        await this.RunAndReload(() => GitRepository.SwitchAsync(this.root, new GitBranch(r.Name, r.Kind == GitRefKind.Remote, false)));
    }

    [ObservableProperty]
    public partial bool IsFetching { get; set; }

    /// <summary>Asks the remotes what's new, so Incoming is up to date.</summary>
    [RelayCommand]
    async Task Fetch()
    {
        if (this.IsFetching)
            return;
        this.IsFetching = true;
        try
        {
            await Task.Run(() => GitRepository.FetchAsync(this.root, null));
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            await dialogs.Alert(L.Git_FailedTitle, ex.Message);
        }
        finally
        {
            this.IsFetching = false;
        }
        await this.Reload();
    }

    [RelayCommand]
    async Task CopySha()
    {
        if (this.shownCommit is { } commit)
        {
            await Clipboard.Default.SetTextAsync(commit.Sha);
            await dialogs.Toast(L.History_CopiedShaFormat(commit.ShortSha), ToastKind.Success);
        }
    }

    // ---- a whole commit as a folder -----------------------------------------------------------------

    /// <summary>The picked commit's files - all of them, as they were - as a read-only folder in the other panel.</summary>
    [RelayCommand]
    async Task BrowseFiles()
    {
        if (this.detailRevision is not { } revision || this.Host is not { } host)
            return;
        var label = this.shownCommit?.ShortSha ?? revision;
        var folder = this.PathFilter is { } path ? (this.PathIsFile ? System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') : path) : null;
        var target = await this.Try(() => GitRevisions.OpenAsync(vfs.Remote, this.root, revision, label, folder));
        if (target != null)
            await host.OpenInOtherPanelAsync(target, this.PathIsFile ? System.IO.Path.GetFileName(this.PathFilter) : null);
    }

    /// <summary>The work tree as it is now against the picked commit, folder by folder, in Sync Dirs.</summary>
    [RelayCommand]
    async Task CompareWithWorkTree()
    {
        if (this.detailRevision is not { } revision)
            return;
        var label = this.shownCommit?.ShortSha ?? revision;
        var then = await this.Try(() => GitRevisions.OpenAsync(vfs.Remote, this.root, revision, label));
        if (then == null)
            return;
        await navigator.NavigateTo<CompareViewModel>(vm =>
        {
            vm.LeftPath = this.root;
            vm.RightPath = then;
            vm.StartOnAppearing = true;
        });
    }

    async Task OpenFolderComparison(string left, string right)
    {
        var a = await this.Try(() => GitRevisions.OpenAsync(vfs.Remote, this.root, left, left));
        var b = a == null ? null : await this.Try(() => GitRevisions.OpenAsync(vfs.Remote, this.root, right, right));
        if (a == null || b == null)
            return;
        await navigator.NavigateTo<CompareViewModel>(vm =>
        {
            vm.LeftPath = a;
            vm.RightPath = b;
            vm.StartOnAppearing = true;
        });
    }

    // ---- what can be done with a commit -------------------------------------------------------------

    /// <summary>Cherry-pick, revert, branch or tag here, reset to here, and its page on the code host.</summary>
    [RelayCommand]
    async Task CommitActions()
    {
        if (this.shownCommit is not { } commit)
            return;

        var branch = this.Head?.Name ?? L.Git_Detached;
        var actions = new List<(string Label, Func<Task> Run)>
        {
            (L.History_CherryPickFormat(branch), () => this.RunAndReload(() => GitWorkTree.CherryPickAsync(this.root, commit.Sha))),
            (L.History_Revert, () => this.RunAndReload(() => GitWorkTree.RevertAsync(this.root, commit.Sha, commit.IsMerge))),
            (L.History_BranchHere, () => this.NewBranchAt(commit.Sha, commit.ShortSha)),
            (L.History_TagHere, () => this.NewTagAt(commit.Sha, commit.ShortSha)),
            (L.History_ResetHereFormat(branch), () => this.ResetTo(commit)),
            (L.History_OpenOnWeb, () => this.OpenCommitOnWeb(commit, copy: false)),
            (L.History_CopyLink, () => this.OpenCommitOnWeb(commit, copy: true))
        };
        await this.Pick(L.History_CommitActionsFormat(commit.ShortSha), actions);
    }

    async Task Pick(string title, IReadOnlyList<(string Label, Func<Task> Run)> actions)
    {
        var picked = await dialogs.Choose(title, actions.Select(x => x.Label).ToList());
        var action = actions.FirstOrDefault(x => x.Label == picked);
        if (action.Run != null)
            await action.Run();
    }

    async Task NewBranchAt(string at, string label)
    {
        var name = await dialogs.Prompt(L.History_BranchHereTitleFormat(label), L.Git_NewBranchMessage, null, L.Common_Add, "feature/my-change");
        if (String.IsNullOrWhiteSpace(name))
            return;
        var switchToIt = await dialogs.Confirm(L.History_BranchHereTitleFormat(label), L.History_SwitchToNewFormat(name.Trim()), L.History_Switch, L.History_JustCreate);
        await this.RunAndReload(() => GitManage.CreateBranchAsync(this.root, name.Trim(), at, switchToIt));
    }

    async Task NewTagAt(string at, string label)
    {
        var name = await dialogs.Prompt(L.History_TagHereTitleFormat(label), L.History_TagName, null, L.Common_Add, "v1.0.0");
        if (String.IsNullOrWhiteSpace(name))
            return;
        var message = await dialogs.Prompt(L.History_TagHereTitleFormat(label), L.History_TagMessage, null, L.Common_Add, L.History_TagMessagePlaceholder);
        if (message == null)
            return;
        await this.RunAndReload(() => GitManage.CreateTagAsync(this.root, name.Trim(), at, message.Trim()));
    }

    async Task ResetTo(GitCommit commit)
    {
        var branch = this.Head?.Name ?? L.Git_Detached;
        var soft = L.History_ResetSoft;
        var mixed = L.History_ResetMixed;
        var hard = L.History_ResetHard;
        var picked = await dialogs.Choose(L.History_ResetHereFormat(branch) + $" ({commit.ShortSha})", [soft, mixed, hard], destructive: hard);
        if (picked == null)
            return;
        var mode = picked == soft ? GitResetMode.Soft : picked == mixed ? GitResetMode.Mixed : GitResetMode.Hard;
        if (mode == GitResetMode.Hard && !await dialogs.Confirm(L.History_ResetHard, L.History_ResetHardConfirmFormat(branch, commit.ShortSha), L.History_ResetHardOk))
            return;
        await this.RunAndReload(() => GitWorkTree.ResetAsync(this.root, commit.Sha, mode));
    }

    async Task OpenCommitOnWeb(GitCommit commit, bool copy)
    {
        var remote = await Task.Run(() => GitRepository.GetRemoteUrlAsync(this.root));
        if (GitManage.CommitWebUrl(remote, commit.Sha) is not { } url)
        {
            await dialogs.Toast(L.History_NoWebPage, ToastKind.Warning);
            return;
        }
        if (copy)
        {
            await Clipboard.Default.SetTextAsync(url.ToString());
            await dialogs.Toast(L.History_CopiedLink, ToastKind.Success);
        }
        else
        {
            await Launcher.Default.OpenAsync(url);
        }
    }

    // ---- what can be done with a branch or tag ------------------------------------------------------

    [RelayCommand]
    async Task RefActions()
    {
        if (this.selectedRef is not { Ref: var r })
            return;

        var current = this.Head?.Name ?? L.Git_Detached;
        var actions = new List<(string Label, Func<Task> Run)>();
        if (!r.IsCurrent && r.Kind is GitRefKind.Local or GitRefKind.Remote && this.Head != null)
        {
            actions.Add((L.History_MergeIntoFormat(r.Name, current), () => this.RunAndReload(() => GitWorkTree.MergeAsync(this.root, r.Name))));
            actions.Add((L.History_RebaseOntoFormat(current, r.Name), () => this.RunAndReload(() => GitWorkTree.RebaseAsync(this.root, r.Name))));
        }
        actions.Add((L.History_BrowseFiles, () => this.BrowseRef(r.Name)));
        if (!r.IsCurrent)
            actions.Add((L.History_CompareAsFoldersWithFormat(current), () => this.OpenFolderComparison(this.Head?.Name ?? "HEAD", r.Name)));
        actions.Add((L.History_BranchHere, () => this.NewBranchAt(r.Name, r.Name)));

        switch (r.Kind)
        {
            case GitRefKind.Local:
                actions.Add((L.History_Rename, () => this.RenameBranch(r)));
                if (!r.IsCurrent)
                {
                    actions.Add((L.History_NewWorktree, () => this.NewWorktree(r)));
                    actions.Add((L.History_DeleteBranch, () => this.DeleteBranch(r)));
                }
                break;

            case GitRefKind.Remote:
                actions.Add((L.History_DeleteOnServerFormat(GitManage.SplitRemote(r.Name).Remote), () => this.DeleteRemoteBranch(r)));
                break;

            case GitRefKind.Tag:
                actions.Add((L.History_PushTag, () => this.RunAndReload(() => GitManage.PushTagsAsync(this.root, r.Name, null))));
                actions.Add((L.History_DeleteTag, () => this.DeleteTag(r, remote: false)));
                actions.Add((L.History_DeleteOnServerFormat("origin"), () => this.DeleteTag(r, remote: true)));
                break;
        }
        await this.Pick(r.Name, actions);
    }

    async Task BrowseRef(string name)
    {
        if (this.Host is not { } host)
            return;
        var target = await this.Try(() => GitRevisions.OpenAsync(vfs.Remote, this.root, name, name));
        if (target != null)
            await host.OpenInOtherPanelAsync(target);
    }

    async Task RenameBranch(GitRef r)
    {
        var name = await dialogs.Prompt(L.History_Rename, L.History_RenameBranchFormat(r.Name), r.Name, L.History_Rename);
        if (!String.IsNullOrWhiteSpace(name) && name.Trim() != r.Name)
            await this.RunAndReload(() => GitManage.RenameBranchAsync(this.root, r.Name, name.Trim()));
    }

    async Task DeleteBranch(GitRef r)
    {
        if (!await dialogs.Confirm(L.History_DeleteBranch, L.History_DeleteBranchConfirmFormat(r.Name), L.Common_Delete))
            return;
        try
        {
            await Task.Run(() => GitManage.DeleteBranchAsync(this.root, r.Name, force: false));
        }
        catch (GitException)
        {
            // not merged anywhere: its commits would be lost - only on a second yes
            if (!await dialogs.Confirm(L.History_DeleteBranch, L.History_DeleteUnmergedFormat(r.Name), L.History_DeleteAnyway))
                return;
            await this.RunAndReload(() => GitManage.DeleteBranchAsync(this.root, r.Name, force: true));
            return;
        }
        await this.Reload();
    }

    async Task DeleteRemoteBranch(GitRef r)
    {
        var (remote, branch) = GitManage.SplitRemote(r.Name);
        if (await dialogs.Confirm(L.History_DeleteOnServerFormat(remote), L.History_DeleteRemoteConfirmFormat(branch, remote), L.Common_Delete))
            await this.RunAndReload(() => GitManage.DeleteRemoteBranchAsync(this.root, r.Name));
    }

    async Task DeleteTag(GitRef r, bool remote)
    {
        var message = remote ? L.History_DeleteRemoteConfirmFormat(r.Name, "origin") : L.History_DeleteTagConfirmFormat(r.Name);
        if (!await dialogs.Confirm(L.History_DeleteTag, message, L.Common_Delete))
            return;
        await this.RunAndReload(() => remote ? GitManage.DeleteRemoteTagAsync(this.root, r.Name) : GitManage.DeleteTagAsync(this.root, r.Name));
    }

    async Task NewWorktree(GitRef r)
    {
        var parent = System.IO.Path.GetDirectoryName(this.root.TrimEnd(System.IO.Path.DirectorySeparatorChar))!;
        var suggested = System.IO.Path.Combine(parent, $"{this.RepoName}-{r.Name.Replace('/', '-')}");
        var path = await dialogs.Prompt(L.History_NewWorktree, L.History_NewWorktreeMessageFormat(r.Name), suggested, L.Common_Add);
        if (String.IsNullOrWhiteSpace(path))
            return;
        var ok = await this.RunAndReload(() => GitManage.AddWorktreeAsync(this.root, path.Trim(), r.Name, create: false));
        if (ok && this.Host is { } host)
            await host.OpenInOtherPanelAsync(path.Trim());
    }

    /// <summary>A work tree or submodule, in the other panel.</summary>
    [RelayCommand]
    async Task OpenPlace()
    {
        if (this.selectedRef is not { Ref: var r } || this.Host is not { } host)
            return;
        var path = r.Kind == GitRefKind.Submodule ? System.IO.Path.Combine(this.root, r.Name.Replace('/', System.IO.Path.DirectorySeparatorChar)) : r.Name;
        if (!Directory.Exists(path))
        {
            await dialogs.Toast(L.History_GoneNow, ToastKind.Warning);
            return;
        }
        await host.OpenInOtherPanelAsync(path);
    }

    /// <summary>A submodule: every one checked out at its pinned commit. A work tree (not the main one): removed.</summary>
    [RelayCommand]
    async Task PlaceAction()
    {
        if (this.selectedRef is not { Ref: var r })
            return;
        if (r.Kind == GitRefKind.Submodule)
        {
            await this.RunAndReload(() => GitManage.UpdateSubmodulesAsync(this.root, null));
            return;
        }
        if (r.IsCurrent || !await dialogs.Confirm(L.History_RemoveWorktree, L.History_RemoveWorktreeConfirmFormat(r.Name), L.Common_Delete))
            return;
        await this.RunAndReload(() => GitManage.RemoveWorktreeAsync(this.root, r.Name));
    }

    public string PlaceActionText => this.selectedRef?.Ref.Kind == GitRefKind.Submodule ? L.History_UpdateSubmodules : L.History_RemoveWorktree;
    public bool HasPlaceAction => this.selectedRef?.Ref is { Kind: GitRefKind.Submodule } or { Kind: GitRefKind.Worktree, IsCurrent: false };

    partial void OnIsRefDetailChanged(bool value)
    {
        this.OnPropertyChanged(nameof(this.PlaceActionText));
        this.OnPropertyChanged(nameof(this.HasPlaceAction));
    }

    /// <summary>
    /// A git command that changes the repository, then everything read again. One that stopped on a conflict (a merge,
    /// rebase, cherry-pick or revert) opens the work tree's changes in this panel, where the conflicts are resolved.
    /// </summary>
    async Task<bool> RunAndReload(Func<Task> call)
    {
        try
        {
            await Task.Run(call);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            var operation = await Task.Run(() => GitWorkTree.GetOperationAsync(this.root));
            await (this.Host?.RefreshFilesAsync() ?? Task.CompletedTask);
            if (operation != GitOperation.None && this.Host is { } host)
            {
                await dialogs.Toast(L.Changes_StoppedOnConflicts, ToastKind.Warning);
                host.ShowGitChanges(this.root);
                return false;
            }
            await dialogs.Alert(L.Git_FailedTitle, ex.Message);
            return false;
        }
        await (this.Host?.RefreshFilesAsync() ?? Task.CompletedTask);
        await this.Reload();
        return true;
    }

    async Task<T?> Try<T>(Func<Task<T>> call) where T : class
    {
        try
        {
            return await Task.Run(call);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            await dialogs.Alert(L.Git_FailedTitle, ex.Message);
            return null;
        }
    }

    // ---- the picked file to the other panel, or in the work tree ------------------------------------

    /// <summary>F5: the picked file as it is at this revision, saved into the other panel's folder.</summary>
    public async Task<bool> ExportAsync()
    {
        if (!this.CanSaveFile || this.selectedChange is not { } change || this.detailRevision is not { } revision || this.Host is not { } host)
            return false;

        var folder = host.OtherPanelPath;
        if (RemotePath.IsRemote(folder) || !Directory.Exists(folder))
        {
            await dialogs.Toast(L.History_SaveLocalOnly, ToastKind.Warning);
            return true;
        }

        var name = System.IO.Path.GetFileName(change.Change.Path);
        var target = System.IO.Path.Combine(folder, name);
        if (File.Exists(target) || Directory.Exists(target))
        {
            // keep both: "name (abc12345).ext"
            var shortRev = revision.Length > 8 && !revision.Contains('/') && revision != "HEAD" ? revision[..8] : revision.Replace('/', '-');
            name = $"{System.IO.Path.GetFileNameWithoutExtension(name)} ({shortRev}){System.IO.Path.GetExtension(name)}";
            target = System.IO.Path.Combine(folder, name);
        }

        try
        {
            await Task.Run(() => GitHistory.SaveFileAtAsync(this.root, revision, change.Change.Path, target));
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
        {
            await dialogs.Alert(L.Git_FailedTitle, ex.Message);
            return true;
        }
        await host.OpenInOtherPanelAsync(folder, name);
        await dialogs.Toast(L.History_SavedFormat(name), ToastKind.Success);
        return true;
    }

    [RelayCommand]
    Task SaveToOtherPanel() => this.ExportAsync();

    /// <summary>The picked file where it is now, in the work tree - leaving the history.</summary>
    [RelayCommand]
    async Task ShowInFolder()
    {
        if (this.selectedChange is not { } change || this.Host is not { } host)
            return;
        var full = System.IO.Path.Combine(this.root, change.Change.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var folder = System.IO.Path.GetDirectoryName(full)!;
        if (!Directory.Exists(folder))
        {
            await dialogs.Toast(L.History_GoneNow, ToastKind.Warning);
            return;
        }
        await host.OpenAsync(folder, File.Exists(full) ? System.IO.Path.GetFileName(full) : null);
    }

    /// <summary>The picked file's own history - this view, narrowed to it.</summary>
    [RelayCommand]
    async Task FileHistory()
    {
        if (this.selectedChange is not { } change)
            return;
        this.started = false;
        this.PathFilter = change.Change.Path;
        this.PathIsFile = true;
        this.FileModeIndex = 0;
        this.SearchText = String.Empty;
        this.FilterIndex = 0;
        this.ViewIndex = 0;
        this.started = true;
        await this.LoadView();
    }

    [RelayCommand]
    Task Close() => this.Host?.LeaveAsync() ?? Task.CompletedTask;

    internal static string Track(int ahead, int behind) => (ahead, behind) switch
    {
        (> 0, > 0) => $"↑{ahead} ↓{behind}",
        (> 0, _) => $"↑{ahead}",
        (_, > 0) => $"↓{behind}",
        _ => L.History_UpToDate
    };
}
