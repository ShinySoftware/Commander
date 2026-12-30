using ShinyCommander.Core.Git;

namespace ShinyCommander.ViewModels;

/// <summary>What a row of the Changes list is: a section's heading, a changed file in it, or a stash.</summary>
public enum ChangesRowKind
{
    Header,
    File,
    Stash
}

/// <summary>The sections a changed file can be in.</summary>
public enum ChangesSection
{
    Conflicts,
    Staged,
    Unstaged,
    Stashes
}

/// <summary>A row of the Changes list - a heading (with its "all" button), a file, or a stash.</summary>
public sealed partial class ChangesRow : ObservableObject
{
    ChangesRow(ChangesRowKind kind, ChangesSection section)
    {
        this.Kind = kind;
        this.Section = section;
    }

    public ChangesRowKind Kind { get; }
    public ChangesSection Section { get; }
    public GitWorkChange? Change { get; private init; }
    public GitStash? Stash { get; private init; }

    public bool IsHeader => this.Kind == ChangesRowKind.Header;
    public bool IsItem => this.Kind != ChangesRowKind.Header;

    public string Title { get; private init; } = String.Empty;
    public string Subtitle { get; private init; } = String.Empty;
    public bool HasSubtitle => this.Subtitle.Length > 0;
    public string Letter { get; private init; } = String.Empty;
    public Color LetterColor { get; private init; } = Colors.Transparent;

    /// <summary>The row's own button: + stages a file, − unstages it; on a heading, all of the section.</summary>
    public string ButtonText { get; private init; } = String.Empty;
    public bool HasButton => this.ButtonText.Length > 0;
    public string ButtonTip { get; private init; } = String.Empty;

    /// <summary>For the UI tests: "Change-staged-a.txt", "Header-Unstaged", "Stash-0".</summary>
    public string AutomationKey { get; private init; } = String.Empty;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public static ChangesRow Header(ChangesSection section, int count) => new(ChangesRowKind.Header, section)
    {
        Title = section switch
        {
            ChangesSection.Conflicts => L.Changes_ConflictsFormat(count),
            ChangesSection.Staged => L.Changes_StagedFormat(count),
            ChangesSection.Unstaged => L.Changes_UnstagedFormat(count),
            _ => L.Changes_StashesFormat(count)
        },
        ButtonText = section switch
        {
            ChangesSection.Staged => L.Changes_UnstageAll,
            ChangesSection.Unstaged => L.Changes_StageAll,
            _ => String.Empty
        },
        AutomationKey = "Header-" + section
    };

    public static ChangesRow File(GitWorkChange change, ChangesSection section)
    {
        var state = section switch
        {
            ChangesSection.Conflicts => GitFileState.Conflicted,
            ChangesSection.Staged => change.Index,
            _ => change.WorkTree
        };
        var name = System.IO.Path.GetFileName(change.Path);
        var folder = System.IO.Path.GetDirectoryName(change.Path)?.Replace('\\', '/') ?? String.Empty;
        return new(ChangesRowKind.File, section)
        {
            Change = change,
            Title = change.OldPath != null && section == ChangesSection.Staged ? $"{System.IO.Path.GetFileName(change.OldPath)} → {name}" : name,
            Subtitle = folder,
            Letter = GitBadges.Letter(state),
            LetterColor = GitBadges.Tint(state),
            ButtonText = section switch
            {
                ChangesSection.Staged => "−",
                ChangesSection.Unstaged => "+",
                _ => String.Empty
            },
            ButtonTip = section == ChangesSection.Staged ? L.Changes_Unstage : L.Changes_Stage,
            AutomationKey = $"Change-{section.ToString().ToLowerInvariant()}-{change.Path}"
        };
    }

    public static ChangesRow ForStash(GitStash stash) => new(ChangesRowKind.Stash, ChangesSection.Stashes)
    {
        Stash = stash,
        Title = stash.Message,
        Subtitle = $"{stash.Name} · {ForgeViewModel.Ago(stash.Date.UtcDateTime)}",
        Letter = "≡",
        LetterColor = GitHistoryViewModel.Neutral,
        AutomationKey = "Stash-" + stash.Index
    };
}

/// <summary>
/// A work tree's changes in a panel: what's staged for the next commit and what isn't, file by file and hunk by hunk;
/// throwing changes away; committing (amending the last one, signing it); stashes; and - when a merge, rebase,
/// cherry-pick or revert stopped on conflicts - each conflicted file settled with one side, compared, or marked fixed,
/// then the operation continued or abandoned.
/// </summary>
public partial class GitChangesViewModel(IAppDialogs dialogs) : ObservableObject, IPanelMode
{
    // ---- as a panel mode ----------------------------------------------------------------------------

    public IPanelModeHost? Host { get; set; }

    public string ModeTitle => this.RepoName.Length > 0 ? L.Changes_TitleFormat(this.RepoName) : L.Changes_Title;
    public string ModeIcon => "edit";

    public Task ReloadAsync() => this.Reload();

    /// <summary>F5 copies the picked file (as it is in the work tree) to the other panel.</summary>
    public IReadOnlyList<string> SelectedPaths
        => this.selected?.Change is { } change && System.IO.File.Exists(this.FullPath(change.Path)) ? [this.FullPath(change.Path)] : [];

    public void OnAppearing()
    {
        this.Diff.WhitespaceChanged -= this.OnWhitespaceChanged;
        this.Diff.WhitespaceChanged += this.OnWhitespaceChanged;
        this.Diff.HunkAction = this.OnHunkAction;
        if (!this.started)
        {
            this.started = true;
            _ = this.Reload();
        }
    }

    public void OnDisappearing()
    {
        this.Diff.WhitespaceChanged -= this.OnWhitespaceChanged;
        this.Diff.HunkAction = null;
    }

    void OnWhitespaceChanged(object? sender, EventArgs e)
    {
        if (this.selected is { } row)
            _ = this.ShowRow(row);
    }

    bool started;
    string root = String.Empty;

    public void Start(string workTree)
    {
        this.root = workTree;
        this.RepoName = System.IO.Path.GetFileName(workTree.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        this.started = false;
    }

    public string Root => this.root;

    string FullPath(string relative) => System.IO.Path.Combine(this.root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeTitle))]
    public partial string RepoName { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string BranchText { get; set; } = String.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string Message { get; set; } = String.Empty;

    public bool ShowMessage => this.Message.Length > 0;

    partial void OnMessageChanged(string value) => this.OnPropertyChanged(nameof(this.ShowMessage));

    public ObservableCollection<ChangesRow> Rows { get; } = [];

    GitWorkState? state;

    // ---- the operation that stopped part way --------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOperation))]
    [NotifyPropertyChangedFor(nameof(ShowCommitBox))]
    public partial GitOperation Operation { get; set; }

    public bool ShowOperation => this.Operation != GitOperation.None;

    // a merge (or rebase...) that stopped is finished with Continue, not a commit of its own
    public bool ShowCommitBox => this.Operation == GitOperation.None;

    [ObservableProperty]
    public partial string OperationText { get; set; } = String.Empty;

    // ---- loading ------------------------------------------------------------------------------------

    [RelayCommand]
    async Task Reload()
    {
        if (this.root.Length == 0)
            return;
        this.started = true;
        this.IsLoading = true;
        IReadOnlyList<GitStash> stashes;
        try
        {
            this.state = await Task.Run(() => GitWorkTree.GetStateAsync(this.root));
            stashes = await Task.Run(() => GitWorkTree.GetStashesAsync(this.root));
            var signing = await Task.Run(() => GitWorkTree.GetSigningAsync(this.root));
            if (!this.signingRead)
            {
                this.signingRead = true;
                this.Sign = signing.SignByDefault;
            }
            this.hasSigningKey = signing.HasKey;
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Message = ex.Message;
            return;
        }
        finally
        {
            this.IsLoading = false;
        }

        var s = this.state;
        this.Message = String.Empty;
        this.BranchText = s.Branch ?? L.Git_Detached;
        this.Operation = s.Operation;
        var conflicts = s.Conflicts.ToList();
        this.OperationText = s.Operation switch
        {
            GitOperation.None => String.Empty,
            _ when conflicts.Count > 0 => L.Changes_OperationConflictsFormat(OperationName(s.Operation), conflicts.Count),
            _ => L.Changes_OperationReadyFormat(OperationName(s.Operation))
        };

        var keep = this.selected is { } old ? (old.Section, old.Change?.Path, old.Stash?.Sha) : default;
        this.Rows.Clear();
        void Section(ChangesSection section, IReadOnlyList<GitWorkChange> changes)
        {
            if (changes.Count == 0)
                return;
            this.Rows.Add(ChangesRow.Header(section, changes.Count));
            foreach (var change in changes)
                this.Rows.Add(ChangesRow.File(change, section));
        }
        Section(ChangesSection.Conflicts, conflicts);
        Section(ChangesSection.Staged, s.Staged.ToList());
        Section(ChangesSection.Unstaged, s.Unstaged.ToList());
        if (stashes.Count > 0)
        {
            this.Rows.Add(ChangesRow.Header(ChangesSection.Stashes, stashes.Count));
            foreach (var stash in stashes)
                this.Rows.Add(ChangesRow.ForStash(stash));
        }

        if (s.Changes.Count == 0 && stashes.Count == 0)
            this.Message = L.Changes_Clean;

        this.StagedCount = s.Staged.Count();
        this.UnstagedCount = s.Unstaged.Count();
        this.OnPropertyChanged(nameof(this.CommitText));

        // the same file (or stash) stays picked - in its new section if it moved
        var again = this.Rows.FirstOrDefault(x => x.IsItem && x.Section == keep.Section && x.Change?.Path == keep.Path && x.Stash?.Sha == keep.Sha)
            ?? this.Rows.FirstOrDefault(x => x.Kind == ChangesRowKind.File && keep.Path != null && x.Change?.Path == keep.Path);
        if (again != null)
            await this.Select(again);
        else
            this.ClearDetail();
    }

    static string OperationName(GitOperation operation) => operation switch
    {
        GitOperation.Merge => L.Changes_OpMerge,
        GitOperation.Rebase => L.Changes_OpRebase,
        GitOperation.CherryPick => L.Changes_OpCherryPick,
        _ => L.Changes_OpRevert
    };

    [ObservableProperty]
    public partial int StagedCount { get; set; }

    [ObservableProperty]
    public partial int UnstagedCount { get; set; }

    // ---- the picked row -----------------------------------------------------------------------------

    ChangesRow? selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(NoSelection))]
    public partial string DetailTitle { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string DetailMeta { get; set; } = String.Empty;

    public bool HasSelection => this.DetailTitle.Length > 0;
    public bool NoSelection => !this.HasSelection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileDetail))]
    public partial ChangesSection? DetailSection { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileDetail))]
    public partial bool IsStashDetail { get; set; }

    public bool IsFileDetail => this.DetailSection is ChangesSection.Staged or ChangesSection.Unstaged && !this.IsStashDetail;
    public bool IsConflictDetail => this.DetailSection == ChangesSection.Conflicts;
    public bool IsStagedDetail => this.DetailSection == ChangesSection.Staged;
    public bool IsUnstagedDetail => this.DetailSection == ChangesSection.Unstaged;

    partial void OnDetailSectionChanged(ChangesSection? value)
    {
        this.OnPropertyChanged(nameof(this.IsConflictDetail));
        this.OnPropertyChanged(nameof(this.IsStagedDetail));
        this.OnPropertyChanged(nameof(this.IsUnstagedDetail));
    }

    /// <summary>A stash's files - picking one shows its diff.</summary>
    public ObservableCollection<GitChangeRow> StashFiles { get; } = [];
    public double StashFilesHeight => Math.Clamp(this.StashFiles.Count, 1, 4) * 22;

    public DiffModel Diff { get; } = new();

    void ClearDetail()
    {
        this.selected = null;
        this.DetailTitle = String.Empty;
        this.DetailMeta = String.Empty;
        this.DetailSection = null;
        this.IsStashDetail = false;
        this.StashFiles.Clear();
        this.OnPropertyChanged(nameof(this.StashFilesHeight));
        this.Diff.Clear();
        this.Diff.CanStageHunks = false;
        this.Diff.CanUnstageHunks = false;
        this.Diff.CanDiscardHunks = false;
        foreach (var row in this.Rows.Where(x => x.IsSelected))
            row.IsSelected = false;
    }

    [RelayCommand]
    Task Select(ChangesRow row)
    {
        this.Host?.Activate();
        if (row.IsHeader)
            return Task.CompletedTask;
        this.ClearDetail();
        this.selected = row;
        row.IsSelected = true;
        return this.ShowRow(row);
    }

    async Task ShowRow(ChangesRow row)
    {
        if (row.Stash is { } stash)
        {
            this.IsStashDetail = true;
            this.DetailSection = ChangesSection.Stashes;
            this.DetailTitle = stash.Message;
            this.DetailMeta = row.Subtitle;
            try
            {
                var files = await Task.Run(() => GitWorkTree.GetStashChangesAsync(this.root, stash));
                if (this.selected != row)
                    return;
                this.StashFiles.Clear();
                foreach (var file in files)
                    this.StashFiles.Add(new GitChangeRow(file));
                this.OnPropertyChanged(nameof(this.StashFilesHeight));
                if (this.StashFiles.Count > 0)
                    await this.SelectStashFile(this.StashFiles[0]);
            }
            catch (Exception ex) when (ex is GitException or IOException)
            {
                this.Diff.ShowMessage(ex.Message);
            }
            return;
        }

        if (row.Change is not { } change)
            return;
        this.DetailSection = row.Section;
        this.DetailTitle = change.Path;
        this.DetailMeta = row.Section switch
        {
            ChangesSection.Conflicts => L.Changes_ConflictMeta,
            ChangesSection.Staged => L.Changes_StagedMetaFormat(GitBadges.Describe(change.Index)),
            _ => GitBadges.Describe(change.WorkTree)
        };
        // a staged diff's hunks can be taken back out; an unstaged one's put in, or thrown away
        this.Diff.CanStageHunks = row.Section == ChangesSection.Unstaged && !change.IsUntracked;
        this.Diff.CanDiscardHunks = row.Section == ChangesSection.Unstaged && !change.IsUntracked;
        this.Diff.CanUnstageHunks = row.Section == ChangesSection.Staged;
        var ws = this.Diff.IgnoreWhitespace;
        try
        {
            var patch = await Task.Run(() => GitWorkTree.GetDiffAsync(this.root, change, row.Section == ChangesSection.Staged, ws));
            if (this.selected != row)
                return;
            if (patch.Trim().Length == 0)
                this.Diff.ShowMessage(L.Changes_NoTextChanges);
            else
                this.Diff.Show(patch);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Diff.ShowMessage(ex.Message);
        }
    }

    [RelayCommand]
    async Task SelectStashFile(GitChangeRow file)
    {
        if (this.selected?.Stash is not { } stash)
            return;
        foreach (var other in this.StashFiles.Where(x => x.IsSelected))
            other.IsSelected = false;
        file.IsSelected = true;
        try
        {
            var patch = await Task.Run(() => GitWorkTree.GetStashPatchAsync(this.root, stash, file.Change));
            this.Diff.Show(patch);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            this.Diff.ShowMessage(ex.Message);
        }
    }

    // ---- staging ------------------------------------------------------------------------------------

    /// <summary>A row's own button: stage or unstage the file - or, on a heading, the whole section.</summary>
    [RelayCommand]
    async Task RowButton(ChangesRow row)
    {
        this.Host?.Activate();
        var changes = row.IsHeader
            ? this.Rows.Where(x => x.Kind == ChangesRowKind.File && x.Section == row.Section).Select(x => x.Change!).ToList()
            : row.Change is { } one ? [one] : [];
        if (changes.Count == 0)
            return;
        var paths = changes.SelectMany(x => x.OldPath == null ? [x.Path] : new[] { x.Path, x.OldPath }).Distinct().ToList();
        if (row.Section == ChangesSection.Staged)
            await this.Run(() => GitWorkTree.UnstageAsync(this.root, paths));
        else if (row.Section == ChangesSection.Unstaged)
            await this.Run(() => GitWorkTree.StageAsync(this.root, paths));
    }

    [RelayCommand]
    Task Stage() => this.selected is { Section: ChangesSection.Unstaged } row ? this.RowButton(row) : Task.CompletedTask;

    [RelayCommand]
    Task Unstage() => this.selected is { Section: ChangesSection.Staged } row ? this.RowButton(row) : Task.CompletedTask;

    async Task OnHunkAction(int hunk, string action)
    {
        var patch = this.Diff.Patch;
        if (patch.Length == 0)
            return;
        if (action == "discard" && !await dialogs.Confirm(L.Changes_DiscardHunk, L.Changes_DiscardHunkConfirm, L.Changes_Discard))
            return;
        await this.Run(() => action switch
        {
            "stage" => GitWorkTree.StageHunkAsync(this.root, patch, hunk, reverse: false),
            "unstage" => GitWorkTree.StageHunkAsync(this.root, patch, hunk, reverse: true),
            _ => GitWorkTree.DiscardHunkAsync(this.root, patch, hunk)
        });
    }

    /// <summary>Throws the picked file's changes away - staged ones too; a new file is deleted.</summary>
    [RelayCommand]
    async Task Discard()
    {
        if (this.selected?.Change is not { } change)
            return;
        var message = change.IsUntracked || change.Index == GitFileState.Added
            ? L.Changes_DiscardNewConfirmFormat(change.Path)
            : L.Changes_DiscardConfirmFormat(change.Path);
        if (await dialogs.Confirm(L.Changes_Discard, message, L.Changes_Discard))
            await this.Run(() => GitWorkTree.DiscardAsync(this.root, [change]));
    }

    /// <summary>Everything not staged, thrown away (new files deleted).</summary>
    [RelayCommand]
    async Task DiscardAll()
    {
        var changes = this.state?.Unstaged.ToList() ?? [];
        if (changes.Count == 0)
            return;
        if (await dialogs.Confirm(L.Changes_DiscardAll, L.Changes_DiscardAllConfirmFormat(changes.Count), L.Changes_Discard))
        {
            // only what isn't staged: a file that's part staged keeps its staged half
            var whole = changes.Where(x => !x.IsStaged).ToList();
            var part = changes.Where(x => x.IsStaged).Select(x => x.Path).ToList();
            await this.Run(async () =>
            {
                if (whole.Count > 0)
                    await GitWorkTree.DiscardAsync(this.root, whole);
                if (part.Count > 0)
                    await GitCli.RunCheckedAsync(this.root, ["restore", "--worktree", "--", .. part]);
            });
        }
    }

    // ---- committing ---------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitText))]
    public partial string CommitMessage { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitText))]
    public partial bool Amend { get; set; }

    async partial void OnAmendChanged(bool value)
    {
        // amending starts from the last commit's message
        if (value && this.CommitMessage.Trim().Length == 0)
            this.CommitMessage = await Task.Run(() => GitWorkTree.GetLastMessageAsync(this.root)) ?? String.Empty;
    }

    [ObservableProperty]
    public partial bool Sign { get; set; }

    bool signingRead;
    bool hasSigningKey;

    async partial void OnSignChanged(bool value)
    {
        if (!value || this.hasSigningKey || !this.signingRead)
            return;
        // no key to sign with yet: an SSH key's public half does it (git 2.34+)
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var suggested = new[] { "id_ed25519.pub", "id_ecdsa.pub", "id_rsa.pub" }.Select(x => System.IO.Path.Combine(home, ".ssh", x)).FirstOrDefault(System.IO.File.Exists);
        var key = await dialogs.Prompt(L.Changes_SigningTitle, L.Changes_SigningMessage, suggested, L.Common_Save, "~/.ssh/id_ed25519.pub");
        if (String.IsNullOrWhiteSpace(key))
        {
            this.Sign = false;
            return;
        }
        var path = key.Trim().StartsWith('~') ? home + key.Trim()[1..] : key.Trim();
        if (await this.Run(() => GitWorkTree.SetSshSigningKeyAsync(this.root, path), reload: false))
            this.hasSigningKey = true;
        else
            this.Sign = false;
    }

    public string CommitText => this.Amend
        ? L.Changes_AmendCommit
        : this.StagedCount > 0 ? L.Changes_CommitFilesFormat(this.StagedCount) : L.Changes_CommitAll;

    partial void OnStagedCountChanged(int value) => this.OnPropertyChanged(nameof(this.CommitText));

    [RelayCommand]
    async Task Commit()
    {
        var message = this.CommitMessage.Trim();
        if (message.Length == 0)
        {
            await dialogs.Toast(L.Changes_NeedMessage, ToastKind.Warning);
            return;
        }
        if (this.state is not { } s)
            return;
        if (s.Conflicts.Any())
        {
            await dialogs.Toast(L.Changes_ResolveFirst, ToastKind.Warning);
            return;
        }

        // nothing staged: everything goes in, as Commit… does
        var stageAll = !this.Amend && this.StagedCount == 0;
        if (stageAll && this.UnstagedCount == 0)
        {
            await dialogs.Toast(L.Git_NothingToCommit);
            return;
        }

        if (!await this.EnsureIdentity())
            return;

        var amend = this.Amend;
        var sign = this.Sign;
        var ok = await this.Run(async () =>
        {
            if (stageAll)
                await GitWorkTree.StageAsync(this.root, ["."]);
            await GitWorkTree.CommitAsync(this.root, message, amend, sign);
        });
        if (!ok)
            return;
        this.CommitMessage = String.Empty;
        this.Amend = false;
        await dialogs.Toast(L.Git_CommittedFormat(message.Split('\n')[0]), ToastKind.Success);
    }

    /// <summary>git needs a name and email to commit with: asked once, kept for every repository.</summary>
    async Task<bool> EnsureIdentity()
    {
        var who = await Task.Run(() => GitWorkTree.GetIdentityAsync(this.root));
        if (who.IsComplete)
            return true;
        var name = await dialogs.Prompt(L.Changes_IdentityTitle, L.Changes_IdentityName, who.Name, L.Common_Next, "Ada Lovelace");
        if (String.IsNullOrWhiteSpace(name))
            return false;
        var email = await dialogs.Prompt(L.Changes_IdentityTitle, L.Changes_IdentityEmail, who.Email, L.Common_Save, "ada@example.com");
        if (String.IsNullOrWhiteSpace(email))
            return false;
        return await this.Run(() => GitWorkTree.SetIdentityAsync(this.root, name.Trim(), email.Trim()), reload: false);
    }

    /// <summary>The last commit undone - its changes come back, staged, to commit again.</summary>
    [RelayCommand]
    async Task UndoLastCommit()
    {
        var last = await Task.Run(() => GitWorkTree.GetLastMessageAsync(this.root));
        if (last == null)
        {
            await dialogs.Toast(L.Changes_NoCommitYet);
            return;
        }
        if (await dialogs.Confirm(L.Changes_UndoCommit, L.Changes_UndoCommitConfirmFormat(last.Split('\n')[0]), L.Changes_UndoCommit))
            await this.Run(() => GitWorkTree.UndoLastCommitAsync(this.root));
    }

    // ---- stashes ------------------------------------------------------------------------------------

    [RelayCommand]
    async Task StashChanges()
    {
        if (this.state is not { } s || s.Changes.Count == 0)
        {
            await dialogs.Toast(L.Changes_NothingToStash);
            return;
        }
        var message = await dialogs.Prompt(L.Changes_Stash, L.Changes_StashMessage, null, L.Changes_Stash, L.Changes_StashPlaceholder);
        if (message != null)
            await this.Run(() => GitWorkTree.StashAsync(this.root, message.Trim()));
    }

    [RelayCommand]
    Task ApplyStash() => this.selected?.Stash is { } stash ? this.Run(() => GitWorkTree.ApplyStashAsync(this.root, stash, drop: false)) : Task.CompletedTask;

    [RelayCommand]
    Task PopStash() => this.selected?.Stash is { } stash ? this.Run(() => GitWorkTree.ApplyStashAsync(this.root, stash, drop: true)) : Task.CompletedTask;

    [RelayCommand]
    async Task DropStash()
    {
        if (this.selected?.Stash is { } stash && await dialogs.Confirm(L.Changes_DropStash, L.Changes_DropStashConfirmFormat(stash.Message), L.Common_Delete))
            await this.Run(() => GitWorkTree.DropStashAsync(this.root, stash));
    }

    // ---- conflicts ----------------------------------------------------------------------------------

    /// <summary>"Mine" is the branch you're on - except in a rebase, where that's the one being rebased onto.</summary>
    public string KeepMineText => this.Operation == GitOperation.Rebase ? L.Changes_KeepUpstream : L.Changes_KeepMine;
    public string KeepTheirsText => this.Operation == GitOperation.Rebase ? L.Changes_KeepCommit : L.Changes_KeepTheirs;

    partial void OnOperationChanged(GitOperation value)
    {
        this.OnPropertyChanged(nameof(this.KeepMineText));
        this.OnPropertyChanged(nameof(this.KeepTheirsText));
    }

    [RelayCommand]
    Task KeepMine() => this.selected?.Change is { IsConflicted: true } c ? this.Run(() => GitWorkTree.ResolveWithAsync(this.root, c.Path, ours: true)) : Task.CompletedTask;

    [RelayCommand]
    Task KeepTheirs() => this.selected?.Change is { IsConflicted: true } c ? this.Run(() => GitWorkTree.ResolveWithAsync(this.root, c.Path, ours: false)) : Task.CompletedTask;

    [RelayCommand]
    Task MarkResolved() => this.selected?.Change is { IsConflicted: true } c ? this.Run(() => GitWorkTree.MarkResolvedAsync(this.root, c.Path)) : Task.CompletedTask;

    /// <summary>The two sides of a conflicted file, as a diff here - and as files in the other panel, to open side by side.</summary>
    [RelayCommand]
    async Task CompareSides()
    {
        if (this.selected?.Change is not { IsConflicted: true } c || this.Host is not { } host)
            return;
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ShinyCommander", "conflict-" + Guid.NewGuid().ToString("N")[..8]);
        var (ours, theirs) = await Task.Run(() => GitWorkTree.SaveConflictSidesAsync(this.root, c.Path, folder));
        if (ours == null || theirs == null)
        {
            await dialogs.Toast(L.Changes_OneSideDeleted, ToastKind.Warning);
            return;
        }
        var result = await Task.Run(() => GitCli.RunAsync(folder, ["diff", "--no-index", "--", System.IO.Path.GetFileName(ours), System.IO.Path.GetFileName(theirs)]));
        this.Diff.CanStageHunks = false;
        this.Diff.CanUnstageHunks = false;
        this.Diff.CanDiscardHunks = false;
        this.Diff.Show(result.Output);
        this.DetailMeta = L.Changes_SidesFormat(System.IO.Path.GetFileName(ours), System.IO.Path.GetFileName(theirs));
        await host.OpenInOtherPanelAsync(folder, System.IO.Path.GetFileName(ours));
    }

    [RelayCommand]
    async Task ContinueOperation()
    {
        if (this.state?.Conflicts.Any() == true)
        {
            await dialogs.Toast(L.Changes_ResolveFirst, ToastKind.Warning);
            return;
        }
        var operation = this.Operation;
        if (await this.Run(() => GitWorkTree.ContinueAsync(this.root, operation)))
            await dialogs.Toast(L.Changes_OperationDoneFormat(OperationName(operation)), ToastKind.Success);
    }

    [RelayCommand]
    async Task AbortOperation()
    {
        var operation = this.Operation;
        if (await dialogs.Confirm(L.Changes_AbortTitleFormat(OperationName(operation)), L.Changes_AbortConfirm, L.Changes_Abort))
            await this.Run(() => GitWorkTree.AbortAsync(this.root, operation));
    }

    // ---- the picked file elsewhere ------------------------------------------------------------------

    /// <summary>The file in the panel's folder - leaving the changes.</summary>
    [RelayCommand]
    async Task ShowInFolder()
    {
        if (this.selected?.Change is not { } change || this.Host is not { } host)
            return;
        var full = this.FullPath(change.Path);
        var folder = System.IO.Path.GetDirectoryName(full)!;
        if (!Directory.Exists(folder))
        {
            await dialogs.Toast(L.History_GoneNow, ToastKind.Warning);
            return;
        }
        await host.OpenAsync(folder, System.IO.File.Exists(full) ? System.IO.Path.GetFileName(full) : null);
    }

    [RelayCommand]
    void FileHistory()
    {
        if (this.selected?.Change is { IsUntracked: false } change)
            this.Host?.ShowGitHistory(this.root, change.Path, pathIsFile: true);
    }

    /// <summary>Into .gitignore: the file itself, every file with its extension, or the name anywhere.</summary>
    [RelayCommand]
    async Task Ignore()
    {
        if (this.selected?.Change is not { } change)
            return;
        var patterns = GitManage.IgnorePatterns(change.Path, Directory.Exists(this.FullPath(change.Path)));
        var picked = await dialogs.Choose(L.Changes_IgnoreTitle, patterns);
        if (picked == null)
            return;
        var untrack = change.IsUntracked ? null : change.Path;
        await this.Run(() => GitManage.IgnoreAsync(this.root, picked, untrack));
        await dialogs.Toast(L.Changes_IgnoredFormat(picked), ToastKind.Success);
    }

    [RelayCommand]
    Task Close() => this.Host?.LeaveAsync() ?? Task.CompletedTask;

    /// <summary>A git command, its complaint shown if it fails; then the list (and the panels) read again.</summary>
    async Task<bool> Run(Func<Task> call, bool reload = true)
    {
        var ok = true;
        try
        {
            await Task.Run(call);
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            await dialogs.Alert(L.Git_FailedTitle, ex.Message);
            ok = false;
        }
        if (reload)
        {
            await (this.Host?.RefreshFilesAsync() ?? Task.CompletedTask);
            await this.Reload();
        }
        return ok;
    }
}
