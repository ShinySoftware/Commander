using System.Text;
using Shiny.Mediator;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.ViewModels;

/// <summary>One row of the GitHub page's list: a pull request, an issue, a notification or a workflow run.</summary>
public sealed class GitHubRow
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Icon { get; init; }
    public required Color IconColor { get; init; }
    public string Pill { get; init; } = String.Empty;
    public Color? PillColor { get; init; }
    public bool HasPill => this.Pill.Length > 0;
    public bool IsUnread { get; init; }
    public FontAttributes TitleFont => this.IsUnread ? FontAttributes.Bold : FontAttributes.None;

    /// <summary>"owner/repo" and number for PRs and issues (notifications that point at one too).</summary>
    public string Repo { get; init; } = String.Empty;
    public int Number { get; init; }
    public bool IsPullRequest { get; init; }

    public GitHubNotification? Notification { get; init; }
    public GitHubWorkflowRun? Run { get; init; }
    public string HtmlUrl { get; init; } = String.Empty;
}

/// <summary>A changed file of the pull request being shown.</summary>
public sealed class GitHubFileRow(GitHubPullFile file)
{
    public GitHubPullFile File { get; } = file;
    public string Name => this.File.Filename;
    public string Counts => $"+{this.File.Additions} −{this.File.Deletions}";
    public string Status => this.File.Status;
}

/// <summary>A check run on the pull request's head commit.</summary>
public sealed class GitHubCheckRow(GitHubCheckRun run)
{
    public string Name => run.Name;
    public string State => run.Conclusion ?? run.Status;
    public string Icon => GitHubViewModel.RunIcon(run.Status, run.Conclusion);
    public Color IconColor => GitHubViewModel.RunColor(run.Status, run.Conclusion);
    public string? HtmlUrl => run.HtmlUrl;
}

/// <summary>
/// GitHub without leaving the file manager: pull requests to review and your own, issues, notifications and Actions
/// runs - for one repository (the one the panel was in) or across everything you're part of. A pull request shows its
/// conversation, changed files with their diffs and its checks, and can be commented on, reviewed and merged.
/// </summary>
[ShellMap<GitHubPage>("GitHub")]
public partial class GitHubViewModel(GitHubAccounts accounts, INavigator navigator, IAppDialogs dialogs, IMediator mediator) : ObservableObject, IPageLifecycleAware
{
    public const int PullsTab = 0, IssuesTab = 1, NotificationsTab = 2, ActionsTab = 3;
    static readonly string[] PullFilters = ["review", "mine", "involved", "all"];
    static readonly string[] IssueFilters = ["assigned", "mine", "mentioned", "all"];

    static readonly Color Open = Color.FromArgb("#2DA44E");
    static readonly Color Merged = Color.FromArgb("#8957E5");
    static readonly Color Closed = Color.FromArgb("#E5534B");
    static readonly Color Pending = Color.FromArgb("#D29922");
    static readonly Color Neutral = Color.FromArgb("#8B949E");

    IReadOnlyList<RemoteConnection> accountList = [];
    GitHubClient? client;
    CancellationTokenSource? loadCts;
    CancellationTokenSource? detailCts;
    bool started;

    public ObservableCollection<GitHubRow> Rows { get; } = [];
    public ObservableCollection<GitHubFileRow> Files { get; } = [];
    public ObservableCollection<GitHubCheckRow> Checks { get; } = [];
    public ObservableCollection<string> Accounts { get; } = [];

    /// <summary>Opens on a repository (from a panel) or across all of them (null).</summary>
    public void Start(GitHubTarget? target)
    {
        this.accountList = accounts.All;
        this.Accounts.Clear();
        foreach (var a in this.accountList)
            this.Accounts.Add($"{a.Name} ({a.UserName})");
        var index = target?.Connection == null ? 0 : Math.Max(0, this.accountList.ToList().FindIndex(x => x.Id == target.Connection.Id));
        this.AccountIndex = this.accountList.Count == 0 ? -1 : index;
        this.Repo = target?.Repo ?? String.Empty;
        this.appliedRepo = this.Repo;
        this.FilterIndex = this.HasRepo ? 3 : 0;
        this.TabIndex = PullsTab;
        this.OnPropertyChanged(nameof(this.HasAccount));
        this.OnPropertyChanged(nameof(this.NoAccount));
        this.OnPropertyChanged(nameof(this.ShowAccounts));
    }

    public void OnAppearing()
    {
        if (this.started)
            return;
        this.started = true;
        _ = this.Reload();
    }

    public void OnDisappearing()
    {
    }

    // ---- what's listed ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFilters), nameof(ShowUnreadToggle), nameof(Filter0), nameof(Filter1), nameof(Filter2), nameof(Filter3))]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial int FilterIndex { get; set; }

    [ObservableProperty]
    public partial int AccountIndex { get; set; } = -1;

    /// <summary>Notifications: unread only (0) or all (1).</summary>
    [ObservableProperty]
    public partial int UnreadIndex { get; set; }

    /// <summary>"owner/repo" to narrow the lists to - typed, or the panel's repository.</summary>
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

    public string Filter0 => this.TabIndex == IssuesTab ? L.GitHub_FilterAssigned : L.GitHub_FilterReview;
    public string Filter1 => L.GitHub_FilterMine;
    public string Filter2 => this.TabIndex == IssuesTab ? L.GitHub_FilterMentioned : L.GitHub_FilterInvolved;
    public string Filter3 => L.GitHub_FilterRepo;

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
        this.client = null;
        _ = this.Reload();
    }

    async Task<GitHubClient?> Client()
    {
        if (this.client != null)
            return this.client;
        if (this.AccountIndex < 0 || this.AccountIndex >= this.accountList.Count)
            return null;

        var fs = await accounts.OpenAsync(this.accountList[this.AccountIndex]);
        return this.client = fs.Client;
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
            var gh = await this.Client();
            if (gh == null || cts.IsCancellationRequested)
                return;

            var rows = await this.LoadRows(gh, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            this.Rows.Clear();
            foreach (var row in rows)
                this.Rows.Add(row);
            this.Message = rows.Count == 0 ? L.GitHub_NothingHere : String.Empty;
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

    async Task<List<GitHubRow>> LoadRows(GitHubClient gh, CancellationToken ct)
    {
        switch (this.TabIndex)
        {
            case PullsTab:
            case IssuesTab:
                var pulls = this.TabIndex == PullsTab;
                var filters = pulls ? PullFilters : IssueFilters;
                var filter = filters[Math.Clamp(this.FilterIndex, 0, 3)];
                if (filter == "all" && this.ScopeRepo == null)
                    filter = pulls ? "involved" : "mentioned";
                var issues = await gh.SearchIssuesAsync(GitHubApi.Query(pulls, filter, this.ScopeRepo), ct);
                return issues.Select(this.IssueRow).ToList();

            case NotificationsTab:
                var notes = await gh.GetNotificationsAsync(this.UnreadIndex == 1, ct);
                return notes
                    .Where(x => this.ScopeRepo == null || String.Equals(x.Repository.FullName, this.ScopeRepo, StringComparison.OrdinalIgnoreCase))
                    .Select(NotificationRow)
                    .ToList();

            default:
                if (this.ScopeRepo is not { } repo)
                {
                    this.Message = L.GitHub_ActionsNeedRepo;
                    return [];
                }
                var runs = await gh.GetRunsAsync(repo, ct);
                return runs.Select(r => RunRow(repo, r)).ToList();
        }
    }

    GitHubRow IssueRow(GitHubIssue i)
    {
        var merged = i.PullRequest?.MergedAt != null;
        var (pill, color) = i.State == "open"
            ? (i.Draft == true ? (L.GitHub_Draft, Neutral) : (L.GitHub_Open, Open))
            : merged ? (L.GitHub_Merged, Merged) : (L.GitHub_Closed, Closed);
        return new GitHubRow
        {
            Title = i.Title,
            Subtitle = $"{i.Repo} #{i.Number} · {i.User.Login} · {Ago(i.UpdatedAt)}" + (i.Comments > 0 ? $" · {L.GitHub_CommentsFormat(i.Comments)}" : String.Empty),
            Icon = i.IsPullRequest ? "share" : "info",
            IconColor = color,
            Pill = pill,
            PillColor = color,
            Repo = i.Repo,
            Number = i.Number,
            IsPullRequest = i.IsPullRequest,
            HtmlUrl = i.HtmlUrl
        };
    }

    static GitHubRow NotificationRow(GitHubNotification n) => new()
    {
        Title = n.Subject.Title,
        Subtitle = $"{n.Repository.FullName} · {Reason(n.Reason)} · {Ago(n.UpdatedAt)}",
        Icon = n.Subject.Type == "PullRequest" ? "share" : n.Subject.Type == "Issue" ? "info" : "bell",
        IconColor = n.Unread ? Color.FromArgb("#4C8EDA") : Neutral,
        IsUnread = n.Unread,
        Repo = n.Repository.FullName,
        Number = n.Number ?? 0,
        IsPullRequest = n.Subject.Type == "PullRequest",
        Notification = n
    };

    static GitHubRow RunRow(string repo, GitHubWorkflowRun r) => new()
    {
        Title = r.DisplayTitle ?? r.Name ?? $"#{r.RunNumber}",
        Subtitle = $"{r.Name} #{r.RunNumber} · {r.HeadBranch} · {r.Event} · {Ago(r.CreatedAt)}",
        Icon = RunIcon(r.Status, r.Conclusion),
        IconColor = RunColor(r.Status, r.Conclusion),
        Pill = r.Conclusion ?? r.Status,
        PillColor = RunColor(r.Status, r.Conclusion),
        Repo = repo,
        Run = r,
        HtmlUrl = r.HtmlUrl
    };

    public static string RunIcon(string status, string? conclusion) => status != "completed" ? "loader"
        : conclusion == "success" ? "check-circle"
        : conclusion is "failure" or "timed_out" or "startup_failure" ? "x-circle"
        : "info";

    public static Color RunColor(string status, string? conclusion) => status != "completed" ? Pending
        : conclusion == "success" ? Open
        : conclusion is "failure" or "timed_out" or "startup_failure" ? Closed
        : Neutral;

    static string Reason(string reason) => reason switch
    {
        "review_requested" => L.GitHub_ReasonReview,
        "mention" or "team_mention" => L.GitHub_ReasonMention,
        "assign" => L.GitHub_ReasonAssign,
        "author" => L.GitHub_ReasonAuthor,
        "ci_activity" => L.GitHub_ReasonCi,
        _ => reason.Replace('_', ' ')
    };

    static string Ago(DateTime when)
    {
        var span = DateTime.UtcNow - when.ToUniversalTime();
        return span.TotalMinutes < 1 ? L.GitHub_JustNow
            : span.TotalHours < 1 ? L.GitHub_MinutesAgoFormat((int)span.TotalMinutes)
            : span.TotalDays < 1 ? L.GitHub_HoursAgoFormat((int)span.TotalHours)
            : span.TotalDays < 30 ? L.GitHub_DaysAgoFormat((int)span.TotalDays)
            : when.ToLocalTime().ToString("d");
    }

    // ---- the selected one ---------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(NoSelection), nameof(IsIssueOrPull), nameof(IsRun), nameof(IsNotification))]
    public partial GitHubRow? Selected { get; set; }

    public bool HasSelection => this.Selected != null;
    public bool NoSelection => this.Selected == null;
    public bool IsIssueOrPull => this.Selected is { Number: > 0, Run: null };
    public bool IsRun => this.Selected?.Run != null;
    public bool IsNotification => this.Selected?.Notification != null;

    [ObservableProperty]
    public partial string DetailTitle { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string DetailMeta { get; set; } = String.Empty;

    /// <summary>The description and the comments, as one Markdown document.</summary>
    [ObservableProperty]
    public partial string Conversation { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge), nameof(CanReview), nameof(CloseText), nameof(IsPull), nameof(ShowConversation), nameof(ShowFiles), nameof(ShowChecks))]
    public partial GitHubPull? Pull { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseText), nameof(CanMerge))]
    public partial string State { get; set; } = String.Empty;

    public bool IsPull => this.Pull != null;
    public bool CanReview => this.Pull is { State: "open", Merged: false };
    public bool CanMerge => this.Pull is { State: "open", Merged: false, Draft: false };
    public string CloseText => this.State == "open" ? L.GitHub_Close : L.GitHub_Reopen;

    /// <summary>The pull request view: 0 conversation, 1 files, 2 checks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConversation), nameof(ShowFiles), nameof(ShowChecks))]
    public partial int DetailIndex { get; set; }

    public bool ShowConversation => this.DetailIndex == 0 || !this.IsPull;
    public bool ShowFiles => this.DetailIndex == 1 && this.IsPull;
    public bool ShowChecks => this.DetailIndex == 2 && this.IsPull;

    [ObservableProperty]
    public partial GitHubFileRow? SelectedFile { get; set; }

    [ObservableProperty]
    public partial string Patch { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string CommentText { get; set; } = String.Empty;

    [ObservableProperty]
    public partial bool IsDetailLoading { get; set; }

    partial void OnSelectedFileChanged(GitHubFileRow? value)
        => this.Patch = value == null ? String.Empty : value.File.Patch ?? L.GitHub_NoPatch;

    void ClearDetail()
    {
        this.detailCts?.Cancel();
        this.Selected = null;
        this.Pull = null;
        this.State = String.Empty;
        this.Conversation = String.Empty;
        this.Files.Clear();
        this.Checks.Clear();
        this.Patch = String.Empty;
        this.OnPropertyChanged(nameof(this.IsPull));
    }

    [RelayCommand]
    async Task Select(GitHubRow row)
    {
        this.detailCts?.Cancel();
        var cts = this.detailCts = new CancellationTokenSource();
        this.Selected = row;
        this.DetailTitle = row.Title;
        this.DetailMeta = row.Subtitle;
        this.Pull = null;
        this.Conversation = String.Empty;
        this.Files.Clear();
        this.Checks.Clear();
        this.Patch = String.Empty;
        this.DetailIndex = 0;
        this.OnPropertyChanged(nameof(this.IsPull));
        this.OnPropertyChanged(nameof(this.ShowConversation));

        var gh = await this.Client();
        if (gh == null)
            return;

        this.IsDetailLoading = true;
        try
        {
            if (row.Notification is { Unread: true } note)
                await gh.MarkNotificationReadAsync(note.Id, cts.Token);

            if (row.Run is { } run)
                this.Conversation = RunMarkdown(run);
            else if (row.Number > 0)
                await this.LoadIssue(gh, row, cts.Token);
            else
                this.Conversation = L.GitHub_OpenInBrowserHint;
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

    async Task LoadIssue(GitHubClient gh, GitHubRow row, CancellationToken ct)
    {
        var issue = await gh.GetIssueAsync(row.Repo, row.Number, ct);
        var comments = await gh.GetCommentsAsync(row.Repo, row.Number, ct);
        GitHubPull? pull = null;
        if (issue.IsPullRequest)
        {
            pull = await gh.GetPullAsync(row.Repo, row.Number, ct);
            var files = await gh.GetPullFilesAsync(row.Repo, row.Number, ct);
            var checks = await gh.GetChecksAsync(row.Repo, pull.Head.Sha, ct);
            foreach (var f in files)
                this.Files.Add(new GitHubFileRow(f));
            foreach (var c in checks)
                this.Checks.Add(new GitHubCheckRow(c));
        }
        if (ct.IsCancellationRequested)
            return;

        this.Pull = pull;
        this.State = issue.State;
        this.OnPropertyChanged(nameof(this.IsPull));
        this.OnPropertyChanged(nameof(this.ShowConversation));
        this.DetailTitle = $"{issue.Title} #{issue.Number}";
        this.DetailMeta = pull == null
            ? $"{row.Repo} · {issue.State} · {issue.User.Login}"
            : $"{row.Repo} · {(pull.Merged ? L.GitHub_Merged : pull.State)} · {pull.User.Login} · {pull.Head.Ref} → {pull.Base.Ref} · +{pull.Additions} −{pull.Deletions} · {L.GitHub_FilesFormat(pull.ChangedFiles)}"
              + ChecksSummary();
        this.Conversation = ConversationMarkdown(issue, comments);
        this.SelectedFile = this.Files.FirstOrDefault();
    }

    string ChecksSummary()
    {
        if (this.Checks.Count == 0)
            return String.Empty;
        var failed = this.Checks.Count(x => x.State is "failure" or "timed_out");
        var running = this.Checks.Count(x => x.State is "queued" or "in_progress");
        return failed > 0 ? $" · {L.GitHub_ChecksFailedFormat(failed)}"
            : running > 0 ? $" · {L.GitHub_ChecksRunningFormat(running)}"
            : $" · {L.GitHub_ChecksPassed}";
    }

    static string ConversationMarkdown(GitHubIssue issue, List<GitHubComment> comments)
    {
        var md = new StringBuilder();
        md.Append("**").Append(issue.User.Login).Append("** · ").AppendLine(issue.CreatedAt.ToLocalTime().ToString("g")).AppendLine();
        md.AppendLine(String.IsNullOrWhiteSpace(issue.Body) ? "_" + L.GitHub_NoDescription + "_" : issue.Body).AppendLine();
        foreach (var c in comments)
        {
            md.AppendLine("---").AppendLine();
            md.Append("**").Append(c.User.Login).Append("** · ").AppendLine(c.CreatedAt.ToLocalTime().ToString("g")).AppendLine();
            md.AppendLine(c.Body ?? String.Empty).AppendLine();
        }
        return md.ToString();
    }

    static string RunMarkdown(GitHubWorkflowRun r) => $"""
        **{r.Name}** #{r.RunNumber}

        | | |
        |---|---|
        | {L.GitHub_RunStatus} | {r.Status} |
        | {L.GitHub_RunResult} | {r.Conclusion ?? "-"} |
        | {L.GitHub_RunBranch} | {r.HeadBranch} |
        | {L.GitHub_RunEvent} | {r.Event} |
        | {L.GitHub_RunActor} | {r.Actor?.Login ?? "-"} |
        | {L.GitHub_RunStarted} | {r.CreatedAt.ToLocalTime():g} |
        """;

    // ---- doing things -------------------------------------------------------------------------------

    /// <summary>Runs an action against GitHub, says how it went, and shows the item again.</summary>
    async Task Act(Func<GitHubClient, Task> action, string done)
    {
        var gh = await this.Client();
        if (gh == null || this.Selected is not { } row)
            return;

        this.IsDetailLoading = true;
        try
        {
            await action(gh);
            await dialogs.Toast(done, ToastKind.Success);
        }
        catch (Exception ex)
        {
            await dialogs.Alert(L.GitHub_ActionFailed, ex.Message);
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
        var url = this.Pull?.HtmlUrl ?? this.Selected?.HtmlUrl;
        if (String.IsNullOrEmpty(url) && this.Selected is { Number: > 0 } row && this.CurrentHost is { } host)
            url = GitHubClient.WebUrl(host, $"{row.Repo}/{(row.IsPullRequest ? "pull" : "issues")}/{row.Number}").ToString();
        if (!String.IsNullOrEmpty(url))
            await Launcher.Default.OpenAsync(new Uri(url));
    }

    string? CurrentHost => this.AccountIndex >= 0 && this.AccountIndex < this.accountList.Count ? GitHubClient.NormalizeHost(this.accountList[this.AccountIndex].Host) : null;

    [RelayCommand]
    async Task Comment()
    {
        var text = this.CommentText.Trim();
        if (text.Length == 0 || this.Selected is not { Number: > 0 } row)
            return;
        await this.Act(gh => gh.AddCommentAsync(row.Repo, row.Number, text), L.GitHub_Commented);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task Approve()
    {
        if (this.Selected is not { Number: > 0 } row)
            return;
        var body = this.CommentText.Trim();
        await this.Act(gh => gh.ReviewAsync(row.Repo, row.Number, "APPROVE", body.Length == 0 ? null : body), L.GitHub_Approved);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task RequestChanges()
    {
        if (this.Selected is not { Number: > 0 } row)
            return;
        var body = this.CommentText.Trim();
        if (body.Length == 0)
            body = await dialogs.Prompt(L.GitHub_RequestChanges, L.GitHub_RequestChangesMessage, null, L.GitHub_RequestChanges) ?? String.Empty;
        if (body.Trim().Length == 0)
            return;
        await this.Act(gh => gh.ReviewAsync(row.Repo, row.Number, "REQUEST_CHANGES", body.Trim()), L.GitHub_ChangesRequested);
        this.CommentText = String.Empty;
    }

    [RelayCommand]
    async Task Merge()
    {
        if (this.Selected is not { Number: > 0 } row || this.Pull is not { } pull)
            return;

        var methods = new[] { (L.GitHub_MergeCommit, "merge"), (L.GitHub_MergeSquash, "squash"), (L.GitHub_MergeRebase, "rebase") };
        var picked = await dialogs.Choose(L.GitHub_MergeTitleFormat(pull.Number, pull.Base.Ref), methods.Select(x => x.Item1).ToList());
        var method = methods.FirstOrDefault(x => x.Item1 == picked).Item2;
        if (method == null)
            return;
        await this.Act(gh => gh.MergeAsync(row.Repo, row.Number, method), L.GitHub_MergedFormat(pull.Number));
    }

    [RelayCommand]
    async Task ToggleState()
    {
        if (this.Selected is not { Number: > 0 } row)
            return;
        var next = this.State == "open" ? "closed" : "open";
        await this.Act(gh => gh.SetStateAsync(row.Repo, row.Number, next), next == "open" ? L.GitHub_Reopened : L.GitHub_Closed);
        await this.Reload();
    }

    [RelayCommand]
    async Task Rerun()
    {
        if (this.Selected is { Run: { } run } row)
            await this.Act(gh => gh.RerunAsync(row.Repo, run.Id, failedOnly: run.Conclusion == "failure"), L.GitHub_RerunStarted);
    }

    [RelayCommand]
    async Task CancelRun()
    {
        if (this.Selected is { Run: { } run } row)
            await this.Act(gh => gh.CancelRunAsync(row.Repo, run.Id), L.GitHub_RunCancelled);
    }

    /// <summary>Downloads the run's logs (a zip) and opens it in the active panel - archives browse like folders.</summary>
    [RelayCommand]
    async Task DownloadLogs()
    {
        var gh = await this.Client();
        if (gh == null || this.Selected is not { Run: { } run } row)
            return;

        this.IsDetailLoading = true;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ShinyCommander", "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{row.Repo.Replace('/', '-')}-run-{run.RunNumber}.zip");
            await using (var source = await gh.OpenRunLogsAsync(row.Repo, run.Id))
            await using (var target = File.Create(file))
                await source.CopyToAsync(target);
            await navigator.GoBack();
            await mediator.Publish(new GoToPathEvent(file));
        }
        catch (Exception ex)
        {
            await dialogs.Alert(L.GitHub_ActionFailed, ex.Message);
        }
        finally
        {
            this.IsDetailLoading = false;
        }
    }

    [RelayCommand]
    Task OpenCheck(GitHubCheckRow check)
        => check.HtmlUrl == null ? Task.CompletedTask : Launcher.Default.OpenAsync(new Uri(check.HtmlUrl));

    [RelayCommand]
    void SelectFile(GitHubFileRow file) => this.SelectedFile = file;

    [RelayCommand]
    Task AddAccount() => navigator.NavigateTo<ConnectionEditViewModel>(vm => vm.Load(new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub }, isNew: true));

    [RelayCommand]
    Task Close() => navigator.GoBack();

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
        GitHubIssue Issue(int n, string title, string state, bool pr, int hours, bool draft = false) => new(
            n, n, title, state, new GitHubUser(n % 2 == 0 ? "octo" : "hubot"), $"https://github.com/shinyorg/commander/pull/{n}",
            "https://api.github.com/repos/shinyorg/commander", now.AddHours(-hours - 30), now.AddHours(-hours), n % 4, "", null,
            pr ? new GitHubPullLink(state == "closed" && n % 2 == 0 ? now : null) : null, draft);
        foreach (var issue in new[]
        {
            Issue(142, "GitHub client: browse repositories as a remote", "open", true, 1),
            Issue(139, "Side-by-side diff for Compare Files", "open", true, 5, draft: true),
            Issue(137, "Faster folder listings on Windows", "closed", true, 26),
            Issue(131, "Crash when an SMB share goes away mid-copy", "open", false, 50),
            Issue(128, "Remember the sort per folder", "closed", true, 90)
        })
        {
            this.Rows.Add(this.IssueRow(issue));
        }

        var row = this.Rows[0];
        this.Selected = row;
        this.DetailTitle = row.Title + " #142";
        this.DetailMeta = "shinyorg/commander \u00B7 open \u00B7 octo \u00B7 github-client \u2192 main \u00B7 +2,340 \u22121 \u00B7 19 files \u00B7 checks passed";
        this.State = "open";
        this.Pull = new GitHubPull(142, row.Title, "open", null, new GitHubUser("octo"), new GitHubPullRef("github-client", "abc", null), new GitHubPullRef("main", "def", null),
            false, true, "clean", false, "https://github.com/shinyorg/commander/pull/142", 2340, 1, 19, now);
        this.Conversation = """
            **octo** · today

            Adds GitHub to the file manager:

            - `gh://` connections - repositories, branches and releases as folders
            - git status in local panels, and a **Git** ribbon tab
            - this page

            ---

            **hubot** · today

            Looks great - the device flow sign-in is smooth.
            """;
        this.Files.Clear();
        foreach (var (name, add, del) in new[] { ("src/ShinyCommander.Core/GitHub/GitHubFileSystem.cs", 420, 0), ("src/ShinyCommander.Core/Git/GitRepository.cs", 310, 0), ("src/ShinyCommander.Shared/Views/GitHubPage.xaml", 180, 0) })
            this.Files.Add(new GitHubFileRow(new GitHubPullFile(name, "added", add, del, "@@ -0,0 +1,3 @@\n+namespace ShinyCommander.Core.GitHub;\n+\n+public sealed class GitHubFileSystem")));
        this.Checks.Clear();
        this.Checks.Add(new GitHubCheckRow(new GitHubCheckRun("build (macos)", "completed", "success", null)));
        this.Checks.Add(new GitHubCheckRow(new GitHubCheckRun("build (windows)", "completed", "success", null)));
        this.Checks.Add(new GitHubCheckRow(new GitHubCheckRun("ui-tests", "in_progress", null, null)));
        this.SelectedFile = this.Files[0];
        this.DetailIndex = detail;
    }
#endif
}
