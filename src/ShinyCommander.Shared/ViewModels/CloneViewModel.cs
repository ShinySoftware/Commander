using Shiny.Mediator;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Git;

namespace ShinyCommander.ViewModels;

/// <summary>A saved code hosting account in the Clone page's list.</summary>
public sealed partial class CloneAccountRow(RemoteConnection connection) : ObservableObject
{
    public RemoteConnection Connection { get; } = connection;
    public string Title => this.Connection.Name;
    public string Subtitle => $"{ForgeHosts.Name(ForgeHosts.KindOf(this.Connection.Protocol) ?? ForgeKind.GitHub)} · {this.Connection.UserName}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A repository the selected account can clone.</summary>
public sealed partial class CloneRepoRow(ForgeRepo repo) : ObservableObject
{
    public ForgeRepo Repo { get; } = repo;
    public string Title => this.Repo.Repo;
    public string Subtitle => String.Join(" · ", new[]
    {
        this.Repo.Description,
        this.Repo.Updated is { } updated ? L.Clone_UpdatedFormat(updated.ToLocalTime().ToString("d")) : null
    }.Where(x => !String.IsNullOrWhiteSpace(x)));
    public string Icon => this.Repo.Private ? "lock" : "book";
    public string Pill => this.Repo.Archived ? L.Clone_Archived : this.Repo.Fork ? L.Clone_Fork : String.Empty;
    public bool HasPill => this.Pill.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// Clone out of your code hosting accounts: pick an account (or add one - GitHub, GitLab, Gitea or Azure DevOps),
/// filter its repositories and clone one into a local folder with that account's token. A URL can be typed instead.
/// </summary>
[ShellMap<ClonePage>("Clone")]
public partial class CloneViewModel(ForgeAccounts accounts, INavigator navigator, IAppDialogs dialogs, IMediator mediator) : ObservableObject, IPanelMode
{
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

    /// <summary>Shown in a panel (with its own header), rather than as a page.</summary>
    public bool IsInPanel => this.host != null;

    public string ModeTitle => L.Clone_Title;
    public string ModeIcon => "copy";
    public Task ReloadAsync() => this.Reload();

    // a repository isn't a file to copy - Clone is
    public IReadOnlyList<string> SelectedPaths => [];

    // every account's list, fetched once per visit to the page
    readonly Dictionary<string, IReadOnlyList<ForgeRepo>> cache = [];
    IReadOnlyList<ForgeRepo> repos = [];
    CancellationTokenSource? loadCts;
    string? selectedId;
    int knownAccounts = -1;

    public ObservableCollection<CloneAccountRow> Accounts { get; } = [];
    public ObservableCollection<CloneRepoRow> Repos { get; } = [];

    /// <summary>Opens with the folder a clone lands in.</summary>
    public void Start(string destination)
    {
        this.Destination = destination;
        this.cache.Clear();
        this.knownAccounts = -1;
    }

    public void OnAppearing() => this.LoadAccounts();

    public void OnDisappearing()
    {
    }

    /// <summary>The saved accounts - again on every visit, so one just added in the editor shows up (and is picked).</summary>
    void LoadAccounts()
    {
        var all = accounts.All;
        var added = this.knownAccounts >= 0 && all.Count > this.knownAccounts
            ? all.FirstOrDefault(x => this.Accounts.All(r => r.Connection.Id != x.Id))
            : null;
        this.knownAccounts = all.Count;

        this.Accounts.Clear();
        foreach (var connection in all)
            this.Accounts.Add(new CloneAccountRow(connection));
        this.OnPropertyChanged(nameof(this.HasAccounts));
        this.OnPropertyChanged(nameof(this.NoAccounts));

        var pick = added
            ?? this.Accounts.Select(x => x.Connection).FirstOrDefault(x => x.Id == this.selectedId)
            ?? all.FirstOrDefault();
        var row = pick == null ? null : this.Accounts.First(x => x.Connection.Id == pick.Id);
        this.SelectAccount(row);
    }

    public bool HasAccounts => this.Accounts.Count > 0;
    public bool NoAccounts => this.Accounts.Count == 0;

    CloneAccountRow? Account => this.Accounts.FirstOrDefault(x => x.IsSelected);

    // ---- the account and its repositories ---------------------------------------------------------

    [RelayCommand]
    void SelectAccount(CloneAccountRow? row)
    {
        foreach (var r in this.Accounts)
            r.IsSelected = r == row;

        var changed = row?.Connection.Id != this.selectedId;
        this.selectedId = row?.Connection.Id;
        this.OnPropertyChanged(nameof(this.AccountTitle));
        if (changed || this.repos.Count == 0)
            _ = this.LoadRepos(fresh: false);
    }

    public string AccountTitle => this.Account?.Title ?? String.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMessage))]
    public partial string Message { get; set; } = String.Empty;

    public bool ShowMessage => this.Message.Length > 0;

    [ObservableProperty]
    public partial string Search { get; set; } = String.Empty;

    partial void OnSearchChanged(string value) => this.Filter();

    [RelayCommand]
    Task Reload() => this.LoadRepos(fresh: true);

    async Task LoadRepos(bool fresh)
    {
        this.loadCts?.Cancel();
        this.Repos.Clear();
        this.repos = [];
        this.Selected = null;
        this.Message = String.Empty;

        var connection = this.Account?.Connection;
        if (connection == null)
            return;

        if (!fresh && this.cache.TryGetValue(connection.Id, out var cached))
        {
            this.repos = cached;
            this.Filter();
            return;
        }

        var cts = this.loadCts = new CancellationTokenSource();
        this.IsLoading = true;
        try
        {
            var forge = await accounts.OpenAsync(connection, cts.Token);
            var list = await forge.ListReposAsync(cts.Token);
            if (cts.IsCancellationRequested)
                return;
            this.cache[connection.Id] = list;
            this.repos = list;
            this.Filter();
        }
        catch (OperationCanceledException)
        {
            // another account was picked, or sign-in was cancelled
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or RemoteAuthenticationException or NotSupportedException)
        {
            if (!cts.IsCancellationRequested)
                this.Message = ex.Message;
        }
        finally
        {
            if (this.loadCts == cts)
                this.IsLoading = false;
        }
    }

    /// <summary>The repositories whose name or description has every word of the search in it.</summary>
    void Filter()
    {
        var words = this.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = this.repos
            .Where(r => words.All(w => r.Repo.Contains(w, StringComparison.OrdinalIgnoreCase) || (r.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();

        this.Repos.Clear();
        foreach (var r in matches)
            this.Repos.Add(new CloneRepoRow(r));

        if (this.Selected != null && matches.Contains(this.Selected.Repo))
            this.Selected = this.Repos.First(x => x.Repo == this.Selected.Repo);
        else
            this.Selected = this.Repos.Count == 1 ? this.Repos[0] : null;

        this.Message = this.IsLoading || this.repos.Count == 0 && this.Account == null ? String.Empty
            : this.repos.Count == 0 ? L.Clone_NoRepos
            : matches.Count == 0 ? L.Clone_NoMatchFormat(this.Search.Trim())
            : String.Empty;
    }

    // ---- the one to clone ---------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClone), nameof(Folder))]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial CloneRepoRow? Selected { get; set; }

    partial void OnSelectedChanged(CloneRepoRow? oldValue, CloneRepoRow? newValue)
    {
        if (oldValue != null)
            oldValue.IsSelected = false;
        if (newValue != null)
            newValue.IsSelected = true;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClone))]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial string Destination { get; set; } = String.Empty;

    /// <summary>The folder the selected repository lands in, under <see cref="Destination"/>.</summary>
    public string Folder => this.Selected == null ? String.Empty : System.IO.Path.Combine(this.Destination.Trim(), this.Selected.Repo.Name);

    public bool CanClone => this.Selected != null && this.Destination.Trim().Length > 0;

    [RelayCommand]
    void Select(CloneRepoRow row) => this.Selected = row;

    /// <summary>A second click on the selected row clones it.</summary>
    [RelayCommand]
    async Task Pick(CloneRepoRow row)
    {
        if (this.Selected == row)
        {
            await this.Clone();
            return;
        }
        this.Selected = row;
    }

    [RelayCommand(CanExecute = nameof(CanClone))]
    async Task Clone()
    {
        if (this.Selected is not { } row || this.Account?.Connection is not { } connection)
            return;

        string url;
        try
        {
            url = (await accounts.OpenAsync(connection)).CloneUrl(row.Repo.Repo);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await this.Run(url, row.Repo.Name, connection);
    }

    /// <summary>Any git URL - a saved account on its server lends its token.</summary>
    [RelayCommand]
    async Task CloneFromUrl()
    {
        var clip = Clipboard.Default.HasText ? (await Clipboard.Default.GetTextAsync())?.Trim() : null;
        var suggestion = clip != null && GitRemoteUrl.Parse(clip) != null && clip.Contains("://") ? clip : null;
        var url = (await dialogs.Prompt(L.Git_CloneTitle, L.Git_CloneMessage, suggestion, L.Git_Clone, "https://github.com/owner/repo.git"))?.Trim();
        if (String.IsNullOrEmpty(url))
            return;
        await this.Run(url, GitRepository.CloneFolderName(url), accounts.ForRemote(url)?.Connection);
    }

    async Task Run(string url, string folder, RemoteConnection? account)
    {
        var parent = this.Destination.Trim();
        if (!Directory.Exists(parent))
        {
            await dialogs.Alert(L.Git_CloneTitle, L.Clone_NoFolderFormat(parent));
            return;
        }
        await this.Close();
        await mediator.Publish(new CloneRepoEvent(url, folder, parent, account));
    }

    // ---- accounts -----------------------------------------------------------------------------------

    static readonly (RemoteProtocol Protocol, ForgeKind Kind)[] Providers =
    [
        (RemoteProtocol.GitHub, ForgeKind.GitHub),
        (RemoteProtocol.GitLab, ForgeKind.GitLab),
        (RemoteProtocol.Gitea, ForgeKind.Gitea),
        (RemoteProtocol.AzureDevOps, ForgeKind.AzureDevOps)
    ];

    [RelayCommand]
    async Task AddAccount()
    {
        var names = Providers.Select(x => ForgeHosts.Name(x.Kind)).ToList();
        var choice = await dialogs.Choose(L.Clone_WhichHost, names);
        var index = choice == null ? -1 : names.IndexOf(choice);
        if (index < 0)
            return;

        var provider = Providers[index];
        await navigator.NavigateTo<ConnectionEditViewModel>(vm => vm.Load(new RemoteConnection { Name = names[index], Protocol = provider.Protocol }, isNew: true));
    }

    [RelayCommand]
    async Task EditAccount()
    {
        if (this.Account?.Connection is not { } connection)
            return;
        // a changed token or server lists afresh
        this.cache.Remove(connection.Id);
        this.repos = [];
        await navigator.NavigateTo<ConnectionEditViewModel>(vm => vm.Load(connection));
    }

    [RelayCommand]
    Task Close() => this.Host?.LeaveAsync() ?? navigator.GoBack();

#if DEBUG
    /// <summary>UI tests: made-up accounts and repositories, so the page's layout can be looked at offline.</summary>
    public void ShowSample()
    {
        this.loadCts?.Cancel();
        this.IsLoading = false;
        RemoteConnection Conn(string name, RemoteProtocol protocol, string user) => new() { Name = name, Protocol = protocol, UserName = user };
        this.Accounts.Clear();
        this.Accounts.Add(new CloneAccountRow(Conn("GitHub", RemoteProtocol.GitHub, "octo")) { IsSelected = true });
        this.Accounts.Add(new CloneAccountRow(Conn("Work GitLab", RemoteProtocol.GitLab, "alice")));
        this.Accounts.Add(new CloneAccountRow(Conn("Contoso", RemoteProtocol.AzureDevOps, "alice@contoso.com")));
        this.OnPropertyChanged(nameof(this.HasAccounts));
        this.OnPropertyChanged(nameof(this.NoAccounts));
        this.OnPropertyChanged(nameof(this.AccountTitle));
        var now = DateTime.UtcNow;
        this.repos =
        [
            new("shinyorg/commander", "commander", "Dual panel file manager", false, false, false, now.AddHours(-2)),
            new("shinyorg/shiny", "shiny", "Device services for .NET", false, false, false, now.AddDays(-1)),
            new("octo/dotfiles", "dotfiles", null, true, false, false, now.AddDays(-3)),
            new("octo/maui", "maui", ".NET MAUI", false, true, false, now.AddDays(-9)),
            new("octo/old-site", "old-site", "The old website", true, false, true, now.AddDays(-400))
        ];
        this.Filter();
        this.Selected = this.Repos[0];
    }
#endif
}
