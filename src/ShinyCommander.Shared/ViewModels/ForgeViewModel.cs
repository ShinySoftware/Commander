using System.Text;
using Shiny.Mediator;
using ShinyCommander.Core.Forges;

namespace ShinyCommander.ViewModels;

/// <summary>One row of the page's list: a pull request, an issue, a notification or a CI run.</summary>
public sealed class ForgeRow(ForgeItem item, string subtitle, string icon, Color iconColor, string pill, Color? pillColor)
{
    public ForgeItem Item { get; } = item;
    public string Title => this.Item.Title;
    public string Subtitle { get; } = subtitle;
    public string Icon { get; } = icon;
    public Color IconColor { get; } = iconColor;
    public string Pill { get; } = pill;
    public Color? PillColor { get; } = pillColor;
    public bool HasPill => this.Pill.Length > 0;
    public FontAttributes TitleFont => this.Item.Unread ? FontAttributes.Bold : FontAttributes.None;
}

/// <summary>A changed file of the pull request being shown.</summary>
public sealed class ForgeFileRow(ForgeFile file)
{
    public ForgeFile File { get; } = file;
    public string Name => this.File.Name;
    public string Counts => this.File.Additions == 0 && this.File.Deletions == 0 ? String.Empty : $"+{this.File.Additions} −{this.File.Deletions}";
}

/// <summary>A check (or pipeline job) on the pull request.</summary>
public sealed class ForgeCheckRow(ForgeCheck check)
{
    public string Name => check.Name;
    public string State => check.Conclusion ?? check.Status;
    public string Icon => ForgeViewModel.StateIcon(ForgeViewModel.CheckState(check));
    public Color IconColor => ForgeViewModel.StateColor(ForgeViewModel.CheckState(check));
    public string? Url => check.Url;
}

/// <summary>
/// Code review without leaving the file manager, for any saved forge account - GitHub, GitLab, Gitea or Azure DevOps:
/// pull (merge) requests to review and your own, issues (work items), notifications (to-dos) and CI runs, for one
/// repository (the one the panel was in) or across everything you're part of. A pull request shows its conversation,
/// changed files with their diffs and its checks, and can be commented on, reviewed and merged.
/// </summary>
[ShellMap<ForgePage>("Forge")]
public partial class ForgeViewModel(ForgeAccounts accounts, INavigator navigator, IAppDialogs dialogs, IMediator mediator) : ObservableObject, IPanelMode
{
    public const int PullsTab = 0, IssuesTab = 1, NotificationsTab = 2, RunsTab = 3;
    static readonly string[] PullFilters = [ForgeFilters.Review, ForgeFilters.Mine, ForgeFilters.Involved, ForgeFilters.All];
    static readonly string[] IssueFilters = [ForgeFilters.Assigned, ForgeFilters.Mine, ForgeFilters.Mentioned, ForgeFilters.All];

    static readonly Color Open = Color.FromArgb("#2DA44E");
    static readonly Color Merged = Color.FromArgb("#8957E5");
    static readonly Color Closed = Color.FromArgb("#E5534B");
    static readonly Color Pending = Color.FromArgb("#D29922");
    static readonly Color Neutral = Color.FromArgb("#8B949E");
    static readonly Color Unread = Color.FromArgb("#4C8EDA");

    IReadOnlyList<RemoteConnection> accountList = [];
    IForgeService? forge;
    CancellationTokenSource? loadCts;
    CancellationTokenSource? detailCts;
    ForgeTarget? startTarget;
    bool started;

    // ---- as a panel mode (the desktop) or a page of its own (a phone) -------------------------------

    public IPanelModeHost? Host
    {
        get => this.host;
        set
        {
            this.host = value;
            this.OnPropertyChanged(nameof(this.IsInPanel));
        }
    }
    IPanelModeHost? host;

    /// <summary>Shown in a panel (its own header, the other panel to copy to), rather than as a page.</summary>
    public bool IsInPanel => this.host != null;

    public string ModeTitle => this.Title;
    public string ModeIcon => "book";
    public Task ReloadAsync() => this.Reload();

    /// <summary>The changed file picked on a pull request's Files - on its branch, as a panel path - for F5 to copy.</summary>
    public IReadOnlyList<string> SelectedPaths => this.SelectedFilePath is { } path ? [path] : [];

    string? SelectedFilePath
        => this.ShowFiles && this.SelectedFile is { } file && this.Detail is { SourceBranch: { Length: > 0 } branch } detail && this.Account is { } account
            ? accounts.PathFor(account, new ForgeLocation(detail.Repo, branch, file.Name))
            : null;

    public ObservableCollection<ForgeRow> Rows { get; } = [];
    public ObservableCollection<ForgeFileRow> Files { get; } = [];
    public ObservableCollection<ForgeCheckRow> Checks { get; } = [];
    public ObservableCollection<string> Accounts { get; } = [];

    /// <summary>Opens on a repository (from a panel) with its account, or across everything on the first account.</summary>
    public void Start(ForgeTarget? target)
    {
        this.startTarget = target;
        this.accountList = accounts.All;
        this.Accounts.Clear();
        foreach (var a in this.accountList)
            this.Accounts.Add($"{a.Name} ({a.UserName})");
        var index = target?.Connection == null ? 0 : Math.Max(0, this.accountList.ToList().FindIndex(x => x.Id == target.Connection.Id));
        this.AccountIndex = this.accountList.Count == 0 ? -1 : index;
        this.Repo = target?.Connection != null ? target.Repo ?? String.Empty : String.Empty;
        this.appliedRepo = this.Repo;
        this.FilterIndex = this.HasRepo ? 3 : 0;
        this.TabIndex = PullsTab;
        this.OnPropertyChanged(nameof(this.HasAccount));
        this.OnPropertyChanged(nameof(this.NoAccount));
        this.OnPropertyChanged(nameof(this.ShowAccounts));
        this.OnPropertyChanged(nameof(this.Title));
        this.OnForgeChanged();
    }

    public void OnAppearing()
    {
        // back from adding (or removing) an account in the editor
        if (this.started && accounts.All.Count != this.accountList.Count)
            this.Start(this.startTarget);
        else if (this.started)
            return;
        this.started = true;
        _ = this.Reload();
    }

    public void OnDisappearing()
    {
    }

    RemoteConnection? Account => this.AccountIndex >= 0 && this.AccountIndex < this.accountList.Count ? this.accountList[this.AccountIndex] : null;

    ForgeKind Kind => this.forge?.Kind ?? (this.Account is { } a ? ForgeHosts.KindOf(a.Protocol) ?? ForgeKind.GitHub : ForgeKind.GitHub);

    ForgeFeatures Features => this.forge?.Features ?? ForgeFeatures.None;

    /// <summary>The page's title: the account's forge, or a neutral name before there's one.</summary>
    public string Title => this.Account == null ? L.Forge_Title : ForgeHosts.Name(this.Kind);

    // the forges call things by different names
    public string PullsLabel => this.Kind == ForgeKind.GitLab ? L.Forge_TabMergeRequests : L.Forge_TabPulls;
    public string IssuesLabel => this.Kind == ForgeKind.AzureDevOps ? L.Forge_TabWorkItems : L.Forge_TabIssues;
    public string NotificationsLabel => this.Kind == ForgeKind.GitLab ? L.Forge_TabTodos : L.Forge_TabNotifications;
    public string RunsLabel => this.Kind is ForgeKind.GitLab or ForgeKind.AzureDevOps ? L.Forge_TabPipelines : L.Forge_TabActions;
    public string RepoPlaceholder => L.Forge_RepoPlaceholderFormat(this.forge?.RepoHint ?? "owner/repo");

    void OnForgeChanged()
    {
        foreach (var name in new[] { nameof(this.Title), nameof(this.PullsLabel), nameof(this.IssuesLabel), nameof(this.NotificationsLabel), nameof(this.RunsLabel), nameof(this.RepoPlaceholder), nameof(this.CanApprove), nameof(this.CanRequestChanges), nameof(this.CanRerun), nameof(this.CanCancelRun), nameof(this.CanOpenLogs) })
            this.OnPropertyChanged(name);
    }

    // ---- what's listed ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFilters), nameof(ShowUnreadToggle), nameof(Filter0), nameof(Filter2))]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial int FilterIndex { get; set; }

    [ObservableProperty]
    public partial int AccountIndex { get; set; } = -1;

    /// <summary>Notifications: unread only (0) or all (1).</summary>
    [ObservableProperty]
    public partial int UnreadIndex { get; set; }

    /// <summary>A repository to narrow the lists to - typed, or the panel's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepo))]
    public partial string Repo { get; set; } = String.Empty;

    string appliedRepo = String.Empty;

    public bool HasRepo => this.Repo.Trim().Contains('/');
    public bool HasAccount => this.accountList.Count > 0;
    public bool NoAccount => !this.HasAccount;
    public bool ShowAccounts => this.accountList.Count > 1;
    public bool ShowFilters => this.TabIndex is PullsTab or IssuesTab;
    public bool ShowUnreadToggle => this.TabIndex == NotificationsTab;

    public string Filter0 => this.TabIndex == IssuesTab ? L.Forge_FilterAssigned : L.Forge_FilterReview;
    public string Filter1 => L.Forge_FilterMine;
    public string Filter2 => this.TabIndex == IssuesTab ? L.Forge_FilterMentioned : L.Forge_FilterInvolved;
    public string Filter3 => L.Forge_FilterRepo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial string Message { get; set; } = String.Empty;

    public bool ShowEmpty => !this.IsLoading && this.Message.Length > 0;

    partial void OnTabIndexChanged(int value) => _ = this.Reload();
    partial void OnFilterIndexChanged(int value) => _ = this.Reload();
    partial void OnUnreadIndexChanged(int value) => _ = this.Reload();

    partial void OnAccountIndexChanged(int oldValue, int newValue)
    {
        // a picker re-binding its items reports -1 for a moment - keep the last real choice (as ConnectionEdit does)
        if (newValue < 0 && oldValue >= 0 && this.accountList.Count > 0)
        {
            this.AccountIndex = oldValue;
            return;
        }
        this.forge = null;
        this.OnForgeChanged();
        _ = this.Reload();
    }

    async Task<IForgeService?> Forge()
    {
        if (this.forge != null)
            return this.forge;
        if (this.Account is not { } account)
            return null;

        this.forge = await accounts.OpenAsync(account);
        this.OnForgeChanged();
        return this.forge;
    }

    [RelayCommand]
    Task ApplyRepo()
    {
        this.appliedRepo = this.Repo.Trim();
        if (this.HasRepo && this.ShowFilters)
            this.FilterIndex = 3;
        return this.Reload();
    }

    [RelayCommand]
    async Task Reload()
    {
        if (!this.started || !this.HasAccount)
            return;

        this.loadCts?.Cancel();
        var cts = this.loadCts = new CancellationTokenSource();
        this.IsLoading = true;
        this.Message = String.Empty;
        try
        {
            var service = await this.Forge();
            if (service == null || cts.IsCancellationRequested)
                return;

            var rows = await this.LoadRows(service, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            this.Rows.Clear();
            foreach (var row in rows)
                this.Rows.Add(row);
            if (this.Message.Length == 0 && rows.Count == 0)
                this.Message = L.Forge_NothingHere;
            this.ClearDetail();
        }
        catch (OperationCanceledException)
        {
            // a newer load took over, or the sign-in was dismissed
        }
        catch (Exception ex)
        {
            this.Rows.Clear();
            this.Message = ex.Message;
        }
        finally
        {
            if (this.loadCts == cts)
                this.IsLoading = false;
        }
    }

    string? ScopeRepo => this.appliedRepo.Contains('/') ? this.appliedRepo : null;

    async Task<List<ForgeRow>> LoadRows(IForgeService service, CancellationToken ct)
    {
        ForgeQuery query;
        switch (this.TabIndex)
        {
            case PullsTab:
            case IssuesTab:
                var filters = this.TabIndex == PullsTab ? PullFilters : IssueFilters;
                var filter = filters[Math.Clamp(this.FilterIndex, 0, 3)];
                if (filter == ForgeFilters.All && this.ScopeRepo == null)
                    filter = this.TabIndex == PullsTab ? ForgeFilters.Involved : ForgeFilters.Mentioned;
                query = new ForgeQuery(this.TabIndex == PullsTab ? ForgeList.Pulls : ForgeList.Issues, filter, this.ScopeRepo);
                break;

            case NotificationsTab:
                if (!service.Features.HasFlag(ForgeFeatures.Notifications))
                {
                    this.Message = L.Forge_NoNotificationsFormat(ForgeHosts.Name(service.Kind));
                    return [];
                }
                query = new ForgeQuery(ForgeList.Notifications, String.Empty, this.ScopeRepo, this.UnreadIndex == 1);
                break;

            default:
                if (!service.Features.HasFlag(ForgeFeatures.Runs) || this.ScopeRepo == null)
                {
                    this.Message = service.Features.HasFlag(ForgeFeatures.Runs) ? L.Forge_RunsNeedRepoFormat(service.RepoHint) : L.Forge_NoRunsFormat(ForgeHosts.Name(service.Kind));
                    return [];
                }
                query = new ForgeQuery(ForgeList.Runs, String.Empty, this.ScopeRepo);
                break;
        }

        var items = await service.ListAsync(query, ct);
        return items.Select(ToRow).ToList();
    }

    static ForgeRow ToRow(ForgeItem i)
    {
        if (i.IsRun)
            return new ForgeRow(i, Join(i.Workflow, i.Branch, i.Event, Ago(i.Updated)), StateIcon(i.State), StateColor(i.State), StateLabel(i.State), StateColor(i.State));
        if (i.IsNotification)
            return new ForgeRow(i, Join(i.Repo, Reason(i.Reason), Ago(i.Updated)), i.TargetKind == "pull" ? "share" : i.TargetKind == "issue" ? "info" : "bell", i.Unread ? Unread : Neutral, String.Empty, null);

        var subtitle = Join($"{i.Repo} #{i.Number}", i.Author, Ago(i.Updated), i.Comments > 0 ? L.Forge_CommentsFormat(i.Comments) : null);
        return new ForgeRow(i, subtitle, i.IsPull ? "share" : "info", StateColor(i.State), StateLabel(i.State), StateColor(i.State));
    }

    static string Join(params string?[] parts) => String.Join(" · ", parts.Where(x => !String.IsNullOrEmpty(x)));

    /// <summary>A check's status and conclusion as one forge state.</summary>
    public static string CheckState(ForgeCheck check) => check.Status switch
    {
        "queued" or "pending" or "waiting" => "queued",
        "completed" => check.Conclusion switch
        {
            "success" or "succeeded" => "success",
            "cancelled" or "canceled" => "cancelled",
            "skipped" or "neutral" => "skipped",
            _ => "failure"
        },
        _ => "running"
    };

    public static string StateIcon(string state) => state switch
    {
        "queued" or "running" => "loader",
        "success" => "check-circle",
        "failure" => "x-circle",
        _ => "info"
    };

    public static Color StateColor(string state) => state switch
    {
        "open" or "success" => Open,
        "merged" => Merged,
        "closed" or "failure" => Closed,
        "queued" or "running" => Pending,
        _ => Neutral
    };

    static string StateLabel(string state) => state switch
    {
        "open" => L.Forge_Open,
        "closed" => L.Forge_Closed,
        "merged" => L.Forge_Merged,
        "draft" => L.Forge_Draft,
        "queued" => L.Forge_Queued,
        "running" => L.Forge_Running,
        "success" => L.Forge_Succeeded,
        "failure" => L.Forge_Failed,
        "cancelled" => L.Forge_Cancelled,
        _ => state
    };

    static string? Reason(string? reason) => reason switch
    {
        null => null,
        "review_requested" => L.Forge_ReasonReview,
        "mention" or "team_mention" or "mentioned" or "directly_addressed" => L.Forge_ReasonMention,
        "assign" or "assigned" => L.Forge_ReasonAssign,
        "author" => L.Forge_ReasonAuthor,
        "ci_activity" or "build_failed" => L.Forge_ReasonCi,
        _ => reason.Replace('_', ' ')
    };

    internal static string Ago(DateTime when)
    {
        if (when == default)
            return String.Empty;
        var span = DateTime.UtcNow - when.ToUniversalTime();
        return span.TotalMinutes < 1 ? L.Forge_JustNow
            : span.TotalHours < 1 ? L.Forge_MinutesAgoFormat((int)span.TotalMinutes)
            : span.TotalDays < 1 ? L.Forge_HoursAgoFormat((int)span.TotalHours)
            : span.TotalDays < 30 ? L.Forge_DaysAgoFormat((int)span.TotalDays)
            : when.ToLocalTime().ToString("d");
    }

    // ---- the selected one ---------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(NoSelection), nameof(IsIssueOrPull), nameof(IsRun), nameof(CanRerun), nameof(CanCancelRun), nameof(CanOpenLogs))]
    public partial ForgeRow? Selected { get; set; }

    public bool HasSelection => this.Selected != null;
    public bool NoSelection => this.Selected == null;
    public bool IsRun => this.Selected?.Item.IsRun == true;

    /// <summary>The pull or issue on show (a notification's target once opened).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIssueOrPull), nameof(IsPull), nameof(CanMerge), nameof(CanApprove), nameof(CanRequestChanges), nameof(CloseText), nameof(ShowConversation), nameof(ShowFiles), nameof(ShowChecks), nameof(ShowReply))]
    public partial ForgeDetail? Detail { get; set; }

    ForgeItem? Shown => this.Detail == null ? null : this.Selected?.Item.Target;

    public bool IsIssueOrPull => this.Detail != null;
    public bool IsPull => this.Detail?.IsPull == true;
    public bool CanMerge => this.Detail?.CanMerge == true;
    public bool CanApprove => this.Detail?.CanReview == true && this.Features.HasFlag(ForgeFeatures.Approve);
    public bool CanRequestChanges => this.Detail?.CanReview == true && this.Features.HasFlag(ForgeFeatures.RequestChanges);
    public bool CanRerun => this.IsRun && this.Features.HasFlag(ForgeFeatures.Rerun);
    public bool CanCancelRun => this.IsRun && this.Features.HasFlag(ForgeFeatures.CancelRun) && this.Selected?.Item.State is "queued" or "running";
    public bool CanOpenLogs => this.IsRun && this.Features.HasFlag(ForgeFeatures.RunLogs);
    public string CloseText => this.Detail?.State == "open" ? L.Forge_Close : L.Forge_Reopen;

    [ObservableProperty]
    public partial string DetailTitle { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string DetailMeta { get; set; } = String.Empty;

    /// <summary>The description and the comments, as one Markdown document.</summary>
    [ObservableProperty]
    public partial string Conversation { get; set; } = String.Empty;

    /// <summary>The pull request view: 0 conversation, 1 files, 2 checks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConversation), nameof(ShowFiles), nameof(ShowChecks), nameof(ShowReply))]
    public partial int DetailIndex { get; set; }

    public bool ShowConversation => this.DetailIndex == 0 || !this.IsPull;
    public bool ShowFiles => this.DetailIndex == 1 && this.IsPull;
    public bool ShowChecks => this.DetailIndex == 2 && this.IsPull;

    // the reply box goes with the conversation - the files and checks get its room
    public bool ShowReply => this.IsIssueOrPull && this.ShowConversation;

    [ObservableProperty]
    public partial ForgeFileRow? SelectedFile { get; set; }

    [ObservableProperty]
    public partial string Patch { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string CommentText { get; set; } = String.Empty;

    [ObservableProperty]
    public partial bool IsDetailLoading { get; set; }

    partial void OnSelectedFileChanged(ForgeFileRow? value)
        => this.Patch = value == null ? String.Empty : value.File.Patch ?? L.Forge_NoPatch;

    void ClearDetail()
    {
        this.detailCts?.Cancel();
        this.Selected = null;
        this.Detail = null;
        this.Conversation = String.Empty;
        this.Files.Clear();
        this.Checks.Clear();
        this.Patch = String.Empty;
    }

    [RelayCommand]
    async Task Select(ForgeRow row)
    {
        this.detailCts?.Cancel();
        var cts = this.detailCts = new CancellationTokenSource();
        this.Selected = row;
        this.Detail = null;
        this.DetailTitle = row.Title;
        this.DetailMeta = row.Subtitle;
        this.Conversation = String.Empty;
        this.Files.Clear();
        this.Checks.Clear();
        this.Patch = String.Empty;
        this.DetailIndex = 0;

        var service = await this.Forge();
        if (service == null)
            return;

        this.IsDetailLoading = true;
        try
        {
            if (row.Item is { IsNotification: true, Unread: true })
                await service.MarkReadAsync(row.Item, cts.Token);

            if (row.Item.IsRun)
                this.Conversation = RunMarkdown(row.Item);
            else if (row.Item.Target is { } target)
                this.Show(await service.GetDetailAsync(target, cts.Token), cts.Token);
            else
                this.Conversation = L.Forge_OpenInBrowserHint;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                this.Conversation = ex.Message;
        }
        finally
        {
            if (this.detailCts == cts)
                this.IsDetailLoading = false;
        }
    }

    void Show(ForgeDetail detail, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return;

        foreach (var f in detail.Files)
            this.Files.Add(new ForgeFileRow(f));
        foreach (var c in detail.Checks)
            this.Checks.Add(new ForgeCheckRow(c));
        this.Detail = detail;
        this.DetailTitle = $"{detail.Title} #{detail.Number}";
        this.DetailMeta = detail.IsPull
            ? Join(detail.Repo, StateLabel(detail.IsDraft && detail.State == "open" ? "draft" : detail.State), detail.Author,
                $"{detail.SourceBranch} → {detail.TargetBranch}",
                detail.Additions + detail.Deletions > 0 ? $"+{detail.Additions} −{detail.Deletions}" : null,
                detail.ChangedFiles > 0 ? L.Forge_FilesFormat(detail.ChangedFiles) : null,
                this.ChecksSummary())
            : Join(detail.Repo, StateLabel(detail.State), detail.Author);
        this.Conversation = ConversationMarkdown(detail);
        this.SelectedFile = this.Files.FirstOrDefault();
    }

    string? ChecksSummary()
    {
        if (this.Checks.Count == 0)
            return null;
        var states = this.Checks.Select(x => x.Icon).ToList();
        var failed = states.Count(x => x == "x-circle");
        var running = states.Count(x => x == "loader");
        return failed > 0 ? L.Forge_ChecksFailedFormat(failed)
            : running > 0 ? L.Forge_ChecksRunningFormat(running)
            : L.Forge_ChecksPassed;
    }

    static string ConversationMarkdown(ForgeDetail detail)
    {
        var md = new StringBuilder();
        md.Append("**").Append(detail.Author).Append("** · ").AppendLine(detail.Created.ToLocalTime().ToString("g")).AppendLine();
        md.AppendLine(String.IsNullOrWhiteSpace(detail.Body) ? "_" + L.Forge_NoDescription + "_" : detail.Body).AppendLine();
        foreach (var c in detail.Comments)
        {
            md.AppendLine("---").AppendLine();
            md.Append("**").Append(c.Author).Append("** · ").AppendLine(c.Created.ToLocalTime().ToString("g")).AppendLine();
            md.AppendLine(c.Body).AppendLine();
        }
        return md.ToString();
    }

    static string RunMarkdown(ForgeItem r) => $"""
        **{r.Title}**

        | | |
        |---|---|
        | {L.Forge_RunWorkflow} | {r.Workflow ?? "-"} |
        | {L.Forge_RunStatus} | {StateLabel(r.State)} |
        | {L.Forge_RunBranch} | {r.Branch ?? "-"} |
        | {L.Forge_RunEvent} | {r.Event ?? "-"} |
        | {L.Forge_RunActor} | {(r.Author.Length == 0 ? "-" : r.Author)} |
        | {L.Forge_RunStarted} | {r.Updated.ToLocalTime():g} |
        """;

    // ---- doing things -------------------------------------------------------------------------------

    /// <summary>Runs an action against the forge, says how it went, and shows the item again.</summary>
    async Task Act(Func<IForgeService, Task> action, string done)
    {
        var service = await this.Forge();
        if (service == null || this.Selected is not { } row)
            return;

        this.IsDetailLoading = true;
        try
        {
            await action(service);
            await dialogs.Toast(done, ToastKind.Success);
        }
        catch (Exception ex)
        {
            await dialogs.Alert(L.Forge_ActionFailed, ex.Message);
        }
        finally
        {
            this.IsDetailLoading = false;
        }
        await this.Select(row);
    }

    [RelayCommand]
    async Task OpenInBrowser()
    {
        var url = this.Detail?.HtmlUrl is { Length: > 0 } d ? d : this.Selected?.Item.HtmlUrl;
        if (!String.IsNullOrEmpty(url))
            await Launcher.Default.OpenAsync(new Uri(url));
    }

    [RelayCommand]
    async Task Comment()
    {
        var text = this.CommentText.Trim();
        if (text.Length == 0 || this.Shown is not { } item)
            return;
        await this.Act(f => f.CommentAsync(item, text), L.Forge_Commented);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task Approve()
    {
        if (this.Shown is not { } item)
            return;
        var body = this.CommentText.Trim();
        await this.Act(f => f.ReviewAsync(item, ForgeReview.Approve, body.Length == 0 ? null : body), L.Forge_Approved);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task RequestChanges()
    {
        if (this.Shown is not { } item)
            return;
        var body = this.CommentText.Trim();
        if (body.Length == 0)
            body = (await dialogs.Prompt(L.Forge_RequestChanges, L.Forge_RequestChangesMessage, null, L.Forge_RequestChanges) ?? String.Empty).Trim();
        if (body.Length == 0)
            return;
        await this.Act(f => f.ReviewAsync(item, ForgeReview.RequestChanges, body), L.Forge_ChangesRequested);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task Merge()
    {
        if (this.Shown is not { } item || this.Detail is not { } detail)
            return;

        var methods = new List<(string Text, ForgeMerge Method)> { (L.Forge_MergeCommit, ForgeMerge.Merge) };
        if (this.Features.HasFlag(ForgeFeatures.SquashMerge))
            methods.Add((L.Forge_MergeSquash, ForgeMerge.Squash));
        if (this.Features.HasFlag(ForgeFeatures.RebaseMerge))
            methods.Add((L.Forge_MergeRebase, ForgeMerge.Rebase));

        var picked = await dialogs.Choose(L.Forge_MergeTitleFormat(detail.Number, detail.TargetBranch ?? String.Empty), methods.Select(x => x.Text).ToList());
        var choice = methods.FindIndex(x => x.Text == picked);
        if (choice < 0)
            return;
        await this.Act(f => f.MergeAsync(item, methods[choice].Method), L.Forge_MergedFormat(detail.Number));
    }

    [RelayCommand]
    async Task ToggleState()
    {
        if (this.Shown is not { } item || this.Detail is not { } detail)
            return;
        var open = detail.State != "open";
        await this.Act(f => f.SetOpenAsync(item, open), open ? L.Forge_Reopened : L.Forge_Closed);
    }

    [RelayCommand]
    async Task Rerun()
    {
        if (this.Selected?.Item is { IsRun: true } run)
            await this.Act(f => f.RerunAsync(run), L.Forge_RerunStarted);
    }

    [RelayCommand]
    async Task CancelRun()
    {
        if (this.Selected?.Item is { IsRun: true } run)
            await this.Act(f => f.CancelRunAsync(run), L.Forge_RunCancelled);
    }

    /// <summary>Downloads the run's logs and opens them: a zip in the active panel (archives browse like folders), text in the viewer.</summary>
    [RelayCommand]
    async Task DownloadLogs()
    {
        var service = await this.Forge();
        if (service == null || this.Selected?.Item is not { IsRun: true } run)
            return;

        this.IsDetailLoading = true;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ShinyCommander", "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{run.Repo.Replace('/', '-')}-run-{run.Number}{service.LogsExtension}");
            await using (var source = await service.OpenRunLogsAsync(run))
            await using (var target = File.Create(file))
                await source.CopyToAsync(target);

            if (service.LogsExtension == ".zip")
                await this.OpenPath(file, null);
            else
            {
                await navigator.NavigateTo<ViewerViewModel>(vm => vm.FilePath = file);
            }
        }
        catch (Exception ex)
        {
            await dialogs.Alert(L.Forge_ActionFailed, ex.Message);
        }
        finally
        {
            this.IsDetailLoading = false;
        }
    }

    [RelayCommand]
    Task OpenCheck(ForgeCheckRow check)
        => check.Url == null ? Task.CompletedTask : Launcher.Default.OpenAsync(new Uri(check.Url));

    [RelayCommand]
    void SelectFile(ForgeFileRow file) => this.SelectedFile = file;

    [RelayCommand]
    Task AddAccount() => navigator.NavigateTo<ConnectionEditViewModel>(vm => vm.Load(new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub }, isNew: true));

    [RelayCommand]
    Task Close() => this.Host?.LeaveAsync() ?? navigator.GoBack();

    /// <summary>The picked changed file, from the pull request's branch to the other panel (F5's prompt).</summary>
    [RelayCommand]
    Task CopyToOtherPanel() => this.Host?.CopySelectedAsync() ?? Task.CompletedTask;

    /// <summary>The picked changed file in the other panel, in its folder on the pull request's branch.</summary>
    [RelayCommand]
    async Task ShowInOtherPanel()
    {
        if (this.SelectedFilePath is not { } path)
            return;

        var folder = RemotePath.GetParent(path) ?? path;
        var name = RemotePath.GetName(path);
        if (this.Host is { } host)
        {
            await host.OpenInOtherPanelAsync(folder, name);
            return;
        }
        await this.OpenPath(folder, name);
    }

    // in a panel it goes there; on a page of its own, back to the files and there
    async Task OpenPath(string path, string? focusName)
    {
        if (this.Host is { } host)
        {
            await host.OpenAsync(path, focusName);
            return;
        }
        await navigator.GoBack();
        await mediator.Publish(new GoToPathEvent(path, focusName));
    }

#if DEBUG
    /// <summary>UI tests: made-up rows and a selected pull request, so the page's layout can be looked at offline.</summary>
    public void ShowSample(int detail)
    {
        this.accountList = [new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = "octo" }];
        this.OnPropertyChanged(nameof(this.HasAccount));
        this.OnPropertyChanged(nameof(this.NoAccount));
        this.loadCts?.Cancel();
        this.IsLoading = false;
        this.Message = String.Empty;
        this.Rows.Clear();
        var now = DateTime.UtcNow;
        ForgeItem Item(int n, string title, string state, bool pr, int hours) => new()
        {
            Kind = pr ? "pull" : "issue", Repo = "shinyorg/commander", Number = n.ToString(), Title = title, Author = n % 2 == 0 ? "octo" : "hubot",
            Updated = now.AddHours(-hours), State = state, Comments = n % 4, HtmlUrl = $"https://github.com/shinyorg/commander/pull/{n}"
        };
        foreach (var item in new[]
        {
            Item(142, "Code hosting: GitHub, GitLab, Gitea and Azure DevOps", "open", true, 1),
            Item(139, "Side-by-side diff for Compare Files", "draft", true, 5),
            Item(137, "Faster folder listings on Windows", "closed", true, 26),
            Item(131, "Crash when an SMB share goes away mid-copy", "open", false, 50),
            Item(128, "Remember the sort per folder", "merged", true, 90)
        })
        {
            this.Rows.Add(ToRow(item));
        }

        this.Selected = this.Rows[0];
        this.Show(new ForgeDetail
        {
            Title = this.Rows[0].Title, Repo = "shinyorg/commander", Number = "142", Author = "octo", Created = now, State = "open", IsPull = true,
            SourceBranch = "github-client", TargetBranch = "main", Additions = 2340, Deletions = 1, ChangedFiles = 19,
            Body = "Adds code hosting to the file manager:\n\n- forge connections - repositories, branches and releases as folders\n- git status in local panels, and a **Git** ribbon tab\n- this page",
            Comments = [new ForgeComment("hubot", now, "Looks great - works against our GitLab too.")],
            Files = [new ForgeFile("src/ShinyCommander.Core/Forges/Forge.cs", 420, 0, "@@ -0,0 +1,3 @@\n+namespace ShinyCommander.Core.Forges;\n+\n+public interface IForgeService"), new ForgeFile("src/ShinyCommander.Core/Git/GitRepository.cs", 310, 0, null)],
            Checks = [new ForgeCheck("build (macos)", "completed", "success", null), new ForgeCheck("build (windows)", "completed", "success", null), new ForgeCheck("ui-tests", "in_progress", null, null)]
        }, CancellationToken.None);
        this.DetailIndex = detail;
    }
#endif
}
