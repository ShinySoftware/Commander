using ShinyCommander.Core.Search;
using Shiny.Mediator;

namespace ShinyCommander.ViewModels;

public sealed class SearchResultItem(FileEntry entry, string startPath)
{
    public FileEntry Entry { get; } = entry;
    public string Icon => FileIcons.For(this.Entry);
    public string MotionIcon => FileIcons.Motion(this.Entry).Icon;
    public Color IconColor => ThemeColors.Get(FileIcons.Motion(this.Entry).Color);
    public ImageSource? SystemIcon { get; } = SystemIcons.Get(entry, 16);
    public bool HasSystemIcon => this.SystemIcon != null;
    public bool ShowMotionIcon => this.SystemIcon == null;
    public string Name => this.Entry.Name;
    public string Folder { get; } = Path.GetRelativePath(startPath, Path.GetDirectoryName(entry.FullPath) ?? startPath);
    public string SizeText => this.Entry.IsDirectory ? "<DIR>" : SizeFormatter.Friendly(this.Entry.Size);
    public long Size => this.Entry.Size;
    public DateTime Modified => this.Entry.Modified;
}

/// <summary>A search kept by name: what it looks for and how (not where - it runs in the folder the page opens on).</summary>
public sealed record SavedSearch(string Name, string NameMask, string ContainingText, bool CaseSensitive, bool Recursive, bool IncludeHidden, bool FoldersOnly, string MinSizeKb)
{
    const char Sep = '\x1f';

    public string Format() => String.Join(Sep, this.Name, this.NameMask, this.ContainingText, Flag(this.CaseSensitive), Flag(this.Recursive), Flag(this.IncludeHidden), Flag(this.FoldersOnly), this.MinSizeKb);

    public static SavedSearch? Parse(string line)
    {
        var x = line.Split(Sep);
        return x.Length < 8 ? null : new SavedSearch(x[0], x[1], x[2], x[3] == "1", x[4] == "1", x[5] == "1", x[6] == "1", x[7]);
    }

    static string Flag(bool value) => value ? "1" : "0";
}

/// <summary>
/// Alt+F7 "Find files". A search can be kept by name and run again; its results open in the panel as a folder of the
/// files found, to copy, view, rename or delete like any others.
/// </summary>
[ShellMap<SearchPage>("Search")]
public partial class SearchViewModel(IMediator mediator, INavigator navigator, IAppDialogs dialogs, AppSettings settings, VirtualFileSystem vfs, CommanderMetrics metrics) : ObservableObject, IPageLifecycleAware
{
    CancellationTokenSource? cts;

    [ShellProperty]
    [ObservableProperty]
    public partial string StartPath { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string NameMask { get; set; } = "*";

    [ObservableProperty]
    public partial string ContainingText { get; set; } = String.Empty;

    [ObservableProperty]
    public partial bool CaseSensitive { get; set; }

    [ObservableProperty]
    public partial bool Recursive { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeHidden { get; set; }

    [ObservableProperty]
    public partial bool FoldersOnly { get; set; }

    [ObservableProperty]
    public partial string MinSizeKb { get; set; } = String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartText))]
    public partial bool IsSearching { get; set; }

    public string StartText => this.IsSearching ? L.Common_Stop : L.Common_Start;

    [ObservableProperty]
    public partial string Status { get; set; } = L.Search_Prompt;

    [ObservableProperty]
    public partial object? SelectedResult { get; set; }

    const int MaxShown = 5000;
    readonly List<SearchResultItem> found = [];

    /// <summary>
    /// Replaced wholesale in batches rather than Add-ed to: each collection change makes the DataGrid
    /// rebuild its rows, which is quadratic when thousands of hits stream in.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<SearchResultItem> Results { get; set; } = [];

    /// <summary>Search as soon as the page shows - the command palette's "find files named …".</summary>
    public bool StartOnAppearing { get; set; }

    public void OnAppearing()
    {
        if (!this.StartOnAppearing)
            return;

        this.StartOnAppearing = false;
        this.StartCommand.Execute(null);
    }

    public void OnDisappearing() => this.cts?.Cancel();

    [RelayCommand]
    async Task Start()
    {
        if (this.IsSearching)
        {
            this.cts?.Cancel();
            return;
        }
        if (!Directory.Exists(this.StartPath))
        {
            await dialogs.Alert(L.Search_Title, L.Search_FolderNotFoundFormat(this.StartPath));
            return;
        }

        this.found.Clear();
        this.Results = [];
        var cts = this.cts = new CancellationTokenSource();
        this.IsSearching = true;

        var options = new SearchOptions
        {
            StartPath = this.StartPath,
            NameMask = this.NameMask,
            ContainingText = String.IsNullOrEmpty(this.ContainingText) ? null : this.ContainingText,
            CaseSensitive = this.CaseSensitive,
            Recursive = this.Recursive,
            IncludeHidden = this.IncludeHidden,
            DirectoriesOnly = this.FoldersOnly,
            MinSize = Int64.TryParse(this.MinSizeKb, out var kb) ? kb * 1024 : null
        };

        var progress = new Progress<SearchStatus>(s =>
        {
            if (!this.IsSearching)
                return; // a late report must not overwrite the final summary
            this.Status = String.IsNullOrEmpty(s.CurrentDirectory)
            ? L.Search_ProgressFormat(s.Scanned.ToString("N0"), s.Found.ToString("N0"))
            : L.Search_ProgressInFormat(s.Scanned.ToString("N0"), s.Found.ToString("N0"), s.CurrentDirectory);
        });

        var started = DateTime.Now;
        // names or contents, and how it ended - never the folder, the mask or the text looked for
        var kind = options.ContainingText == null ? "names" : "contents";
        using var span = CommanderTelemetry.Span("search")?.SetTag("kind", kind).SetTag("recursive", options.Recursive);
        Exception? failure = null;
        try
        {
            var lastFlush = Environment.TickCount64;
            await foreach (var entry in FileSearcher.SearchAsync(options, progress, cts.Token))
            {
                this.found.Add(new SearchResultItem(entry, this.StartPath));
                if (Environment.TickCount64 - lastFlush > 500 && this.found.Count <= MaxShown)
                {
                    lastFlush = Environment.TickCount64;
                    this.Results = this.found.ToList();
                }
            }
            this.Results = this.found.Take(MaxShown).ToList();

            var count = this.found.Count.ToString("N0");
            var seconds = (DateTime.Now - started).TotalSeconds.ToString("0.0");
            this.Status = this.found.Count > MaxShown
                ? L.Search_DoneTruncatedFormat(count, seconds, MaxShown.ToString("N0"))
                : L.Search_DoneFormat(count, seconds);
        }
        catch (OperationCanceledException ex)
        {
            failure = ex;
            this.Results = this.found.Take(MaxShown).ToList();
            this.Status = L.Search_StoppedFormat(this.found.Count.ToString("N0"));
        }
        catch (Exception ex)
        {
            failure = ex;
            this.Status = ex.Message;
        }
        finally
        {
            this.IsSearching = false;
            this.Measure(span, kind, started, failure);
        }
    }

    void Measure(System.Diagnostics.Activity? span, string kind, DateTime started, Exception? failure)
    {
        var outcome = CommanderTelemetry.Outcome(failure);
        span?.SetTag("results", this.found.Count);
        span.End(outcome, failure is OperationCanceledException ? null : failure);
        var tags = new System.Diagnostics.TagList { { "kind", kind }, { "outcome", outcome } };
        metrics.Searches.Add(1, tags);
        metrics.SearchDuration.Record((DateTime.Now - started).TotalSeconds, tags);
        metrics.SearchResults.Record(this.found.Count, tags);
        CommanderTelemetry.Action("Find Files", CommanderTelemetry.Tag("kind", kind), CommanderTelemetry.Tag("outcome", outcome), CommanderTelemetry.Tag("results", this.found.Count));
    }

    SearchResultItem? Current => this.SelectedResult as SearchResultItem ?? this.Results.FirstOrDefault();

    [RelayCommand]
    async Task GoToFile()
    {
        if (this.Current is not { } item)
            return;

        this.cts?.Cancel();
        await navigator.GoBack();
        await mediator.Publish(new GoToPathEvent(Path.GetDirectoryName(item.Entry.FullPath)!, item.Entry.Name));
    }

    [RelayCommand]
    Task ViewFile()
        => this.Current is { Entry.IsDirectory: false } item
            ? navigator.NavigateTo<ViewerViewModel>(vm => vm.FilePath = item.Entry.FullPath)
            : Task.CompletedTask;

    [RelayCommand]
    Task Close()
    {
        this.cts?.Cancel();
        return navigator.GoBack();
    }

    // ---- the results as a folder --------------------------------------------------------------------

    /// <summary>Every file found, as a folder in the active panel - copy them all to the other one with F5.</summary>
    [RelayCommand]
    async Task ShowInPanel()
    {
        if (this.found.Count == 0)
        {
            await dialogs.Toast(L.Search_NothingToShow, ToastKind.Warning);
            return;
        }
        this.cts?.Cancel();
        var title = L.Search_ResultsTitleFormat(this.NameMask.Length > 0 ? this.NameMask : "*");
        var path = ShinyCommander.Core.Search.SearchResultsFileSystem.Open(vfs.Remote, title, this.found.Select(x => x.Entry).ToList());
        await navigator.GoBack();
        await mediator.Publish(new GoToPathEvent(path));
    }

    // ---- saved searches -----------------------------------------------------------------------------

    IReadOnlyList<SavedSearch> Saved => AppSettings.SplitLines(settings.SavedSearches).Select(SavedSearch.Parse).OfType<SavedSearch>().ToList();

    void Keep(IEnumerable<SavedSearch> list) => settings.SavedSearches = AppSettings.JoinLines(list.Select(x => x.Format()));

    [RelayCommand]
    async Task SaveSearch()
    {
        var name = await dialogs.Prompt(L.Search_SaveTitle, L.Search_SaveMessage, this.NameMask, L.Common_Save);
        if (String.IsNullOrWhiteSpace(name))
            return;
        var search = new SavedSearch(name.Trim(), this.NameMask, this.ContainingText, this.CaseSensitive, this.Recursive, this.IncludeHidden, this.FoldersOnly, this.MinSizeKb);
        // the same name again replaces it
        this.Keep(this.Saved.Where(x => x.Name != search.Name).Append(search).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase));
        await dialogs.Toast(L.Search_SavedFormat(search.Name), ToastKind.Success);
    }

    [RelayCommand]
    async Task LoadSearch()
    {
        var saved = this.Saved;
        if (saved.Count == 0)
        {
            await dialogs.Toast(L.Search_NoneSaved);
            return;
        }
        var picked = await dialogs.Choose(L.Search_Saved, [.. saved.Select(x => x.Name), L.Search_ForgetOne]);
        if (picked == L.Search_ForgetOne)
        {
            var forget = await dialogs.Choose(L.Search_ForgetOne, saved.Select(x => x.Name).ToList(), destructive: null);
            if (forget != null)
                this.Keep(saved.Where(x => x.Name != forget));
            return;
        }
        if (saved.FirstOrDefault(x => x.Name == picked) is not { } search)
            return;
        this.NameMask = search.NameMask;
        this.ContainingText = search.ContainingText;
        this.CaseSensitive = search.CaseSensitive;
        this.Recursive = search.Recursive;
        this.IncludeHidden = search.IncludeHidden;
        this.FoldersOnly = search.FoldersOnly;
        this.MinSizeKb = search.MinSizeKb;
        await this.Start();
    }
}
