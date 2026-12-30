namespace ShinyCommander.ViewModels;

[ShellMap<SettingsPage>("Settings")]
public partial class SettingsViewModel(AppSettings settings, KeepAwakeService keepAwake, UpdateService updates, INavigator navigator, IAppDialogs dialogs, FilePreviewers previewers, PreviewPaneViewModel preview, FileColumns fileColumns, FolderSetups folderSetups, ISystemFileOperations? systemOps = null) : ObservableObject
{
    /// <summary>The folders with their own columns, sort and view mode; tapping one offers to forget it.</summary>
    public ObservableCollection<FolderSetupItem> FolderSetupItems => this.folderSetupItems ??= new(folderSetups.All.Select(x => new FolderSetupItem(x, fileColumns, this.ForgetFolderSetupCommand)));
    ObservableCollection<FolderSetupItem>? folderSetupItems;

    [RelayCommand]
    async Task ForgetFolderSetup(FolderSetupItem item)
    {
        if (!await dialogs.Confirm(L.Settings_ForgetFolderSetupFormat(item.Title), item.Path, L.Settings_Forget, L.Common_Cancel))
            return;
        folderSetups.Remove(item.Setup);
        this.FolderSetupItems.Remove(item);
    }

    /// <summary>"Right" or "Bottom" - moves the open panel at once.</summary>
    public string PreviewPosition
    {
        get => preview.Position.ToString();
        set
        {
            if (!Enum.TryParse<PreviewPosition>(value, out var position))
                return;
            preview.Position = position;
            this.OnPropertyChanged();
        }
    }

    /// <summary>One switch per preview plugin; a type whose previewer is off shows as text / hex.</summary>
    public IReadOnlyList<PreviewerToggle> Previewers { get; } = previewers.All.Select(x => new PreviewerToggle(previewers, x)).ToList();

    /// <summary>One switch per column set: on, a folder that's mostly its kind of file shows its columns.</summary>
    public IReadOnlyList<ColumnSetToggle> ColumnSets { get; } = fileColumns.Sets.Select(x => new ColumnSetToggle(fileColumns, x)).ToList();

    /// <summary>Pick a column set, then its columns; both lists stay open until Done.</summary>
    [RelayCommand]
    async Task EditColumnSets()
    {
        var done = L.Common_Done;
        while (true)
        {
            var sets = fileColumns.Sets.Select(x => x.Title).ToList();
            var pick = await dialogs.Choose(L.Settings_ColumnSetsEdit, sets, done);
            var set = fileColumns.Sets.FirstOrDefault(x => x.Title == pick);
            if (set == null)
                break;

            while (true)
            {
                var chosen = fileColumns.ColumnsOf(set);
                var candidates = fileColumns.CandidatesFor(set);
                var options = candidates.Select(x => (chosen.Contains(x) ? "✓  " : "     ") + x.Title).ToList();
                var choice = await dialogs.Choose(L.Settings_ColumnSetColumnsFormat(set.Title), options, done);
                var index = choice == null ? -1 : options.IndexOf(choice);
                if (index < 0)
                    break;
                fileColumns.Toggle(set, candidates[index]);
                this.ColumnSets.First(x => x.Key == set.Key).Refresh();
            }
        }
    }

    /// <summary>Which detail columns show, and their order - the Columns screen.</summary>
    [RelayCommand]
    Task ChooseColumns() => navigator.NavigateTo<ColumnsViewModel>();

    public bool ShowHidden { get => settings.ShowHidden; set { settings.ShowHidden = value; this.OnPropertyChanged(); } }
    public bool ShowTabs { get => !settings.HideTabs; set { settings.HideTabs = !value; this.OnPropertyChanged(); } }
    public bool ConfirmDelete { get => settings.ConfirmDelete; set { settings.ConfirmDelete = value; this.OnPropertyChanged(); } }
    public bool UseTrash { get => settings.UseTrash; set { settings.UseTrash = value; this.OnPropertyChanged(); } }
    /// <summary>"Copy and move with Finder" - the cell is only there when the head registered ISystemFileOperations.</summary>
    public string SystemFileOperationsTitle => L.Settings_SystemFileOpsFormat(systemOps?.Name ?? String.Empty);
    public bool SystemFileOperations { get => settings.SystemFileOperations; set { settings.SystemFileOperations = value; this.OnPropertyChanged(); } }
    public bool FriendlySizes { get => settings.FriendlySizes; set { settings.FriendlySizes = value; this.OnPropertyChanged(); } }
    public bool MotionFileIcons { get => settings.MotionFileIcons; set { settings.MotionFileIcons = value; this.OnPropertyChanged(); } }
    public bool ExtractToFolderPerArchive { get => settings.ExtractToFolderPerArchive; set { settings.ExtractToFolderPerArchive = value; this.OnPropertyChanged(); } }
    public string ExternalEditor { get => settings.ExternalEditor ?? String.Empty; set { settings.ExternalEditor = value; this.OnPropertyChanged(); } }

    public string Theme
    {
        get => settings.Theme ?? "System";
        set
        {
            if (value == null)
                return;
            settings.Theme = value;
            ApplyTheme(value);
            this.OnPropertyChanged();
        }
    }

    /// <summary>"System" or a culture name. The pages take their text when they're built, so it applies on the next launch.</summary>
    public string Language
    {
        get => settings.Language ?? "System";
        set
        {
            if (value == null || value == this.Language)
                return;
            settings.Language = value;
            this.OnPropertyChanged();
            _ = dialogs.Toast(L.Settings_LanguageRestart);
        }
    }

    public string PanelFontSize
    {
        get => settings.PanelFontSize.ToString();
        set
        {
            if (Int32.TryParse(value, out var v))
                settings.PanelFontSize = v;
            this.OnPropertyChanged();
        }
    }

    public string ViewerFontSize
    {
        get => settings.ViewerFontSize.ToString();
        set
        {
            if (Int32.TryParse(value, out var v))
                settings.ViewerFontSize = v;
            this.OnPropertyChanged();
        }
    }

    /// <summary>A GitPullMode name - the radio group's value.</summary>
    public string GitPullMode
    {
        get => settings.GitPullMode ?? nameof(ShinyCommander.Core.Git.GitPullMode.Merge);
        set
        {
            settings.GitPullMode = value;
            this.OnPropertyChanged();
        }
    }

    /// <summary>Minutes between background fetches, as the radio group's value ("0" is off).</summary>
    public string GitAutoFetch
    {
        get => settings.GitAutoFetchMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (Int32.TryParse(value, out var minutes))
                settings.GitAutoFetchMinutes = minutes;
            this.OnPropertyChanged();
        }
    }

    /// <summary>A KeepAwakePolicy name - the radio group's value.</summary>
    public string KeepAwake
    {
        get => keepAwake.Policy.ToString();
        set
        {
            if (!Enum.TryParse<KeepAwakePolicy>(value, out var policy))
                return;
            keepAwake.Policy = policy;
            this.OnPropertyChanged();
        }
    }

    /// <summary>Crash and error reports go to Shiny Software (on unless turned off).</summary>
    public bool SendCrashReports { get => !settings.NoCrashReports; set { settings.NoCrashReports = !value; this.OnPropertyChanged(); } }

    /// <summary>Usage statistics go to Shiny Software (off until turned on).</summary>
    public bool ShareUsage { get => settings.ShareUsage; set { settings.ShareUsage = value; this.OnPropertyChanged(); } }

    public string AppVersion => updates.CurrentVersion;
    public bool IsUpdateSupported => updates.IsSupported;

    [ObservableProperty]
    public partial string UpdateStatus { get; set; } = updates.Available is { } release ? L.Settings_UpdateAvailableFormat(release.DisplayVersion) : String.Empty;

    public string UpdateButtonText => updates.Available is not { } release
        ? L.Settings_CheckForUpdates
        : updates.InstallsInPlace ? L.Settings_InstallUpdateFormat(release.DisplayVersion) : L.Settings_DownloadUpdateFormat(release.DisplayVersion);

    /// <summary>Checks GitHub - or, once a newer release is known, opens its notes with Install (or Download).</summary>
    [RelayCommand]
    async Task Update()
    {
        if (updates.Available == null)
            this.UpdateStatus = L.Settings_Checking;

        var result = await updates.CheckByHandAsync();
        this.UpdateStatus = result switch
        {
            UpdateCheck.Unreachable => L.Settings_UpdateUnreachable,
            UpdateCheck.UpToDate => L.Settings_UpToDate,
            _ => L.Settings_UpdateAvailableFormat(updates.Available!.DisplayVersion)
        };
        this.OnPropertyChanged(nameof(this.UpdateButtonText));
    }

    public string RuntimeInfo => $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} • {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";

    public static void ApplyTheme(string? theme)
    {
        if (Application.Current == null)
            return;

        Application.Current.UserAppTheme = theme switch
        {
            "Light" => AppTheme.Light,
            "Dark" => AppTheme.Dark,
            _ => AppTheme.Unspecified
        };
    }

    [RelayCommand]
    Task CustomizeToolbar() => navigator.NavigateTo<CustomizeToolbarViewModel>();

    [RelayCommand]
    Task Close() => navigator.GoBack();
}

public sealed class PreviewerToggle(FilePreviewers previewers, IFilePreviewer previewer) : ObservableObject
{
    public string Title => previewer.Title;
    public string Key => previewer.Key;

    public bool IsEnabled
    {
        get => previewers.IsEnabled(previewer);
        set
        {
            previewers.SetEnabled(previewer, value);
            this.OnPropertyChanged();
        }
    }
}

// no subscription to FileColumns.Changed: the registry outlives the page, and would keep every visit's toggles
public sealed class ColumnSetToggle(FileColumns columns, FileColumnSet columnSet) : ObservableObject
{
    public string Title => columnSet.Title;
    public string Key => columnSet.Key;

    /// <summary>Its columns were picked again.</summary>
    public void Refresh() => this.OnPropertyChanged(nameof(this.Description));

    /// <summary>Its columns, in order.</summary>
    public string Description => columns.ColumnsOf(columnSet) is { Count: > 0 } chosen ? String.Join(" · ", chosen.Select(x => x.Title)) : L.Settings_ColumnSetEmpty;

    public bool IsEnabled
    {
        get => columns.IsEnabled(columnSet);
        set
        {
            columns.SetEnabled(columnSet, value);
            this.OnPropertyChanged();
        }
    }
}

public sealed class FolderSetupItem(FolderSetup setup, FileColumns columns, System.Windows.Input.ICommand forget)
{
    public System.Windows.Input.ICommand Forget => forget;
    public FolderSetup Setup => setup;
    public string Path => setup.Path;
    public string Title => VirtualFileSystem.GetName(setup.Path) is { Length: > 0 } name ? name : setup.Path;

    /// <summary>"Thumbnails · Duration ▼ · and its subfolders" under the folder's path.</summary>
    public string Description
    {
        get
        {
            var view = setup.ViewMode == nameof(PanelViewMode.Thumbnails) ? L.Cmd_ThumbnailView : L.Cmd_DetailsView;
            var sort = (setup.Sort switch
            {
                SortColumn.Custom => columns.Find(setup.SortKey)?.Title ?? L.Column_Name,
                SortColumn.Extension => L.Column_Ext,
                SortColumn.Size => L.Column_Size,
                SortColumn.Modified => L.Column_Date,
                SortColumn.Created => L.Column_Created,
                SortColumn.Attributes => L.Column_Attr,
                _ => L.Column_Name
            }) + (setup.Descending ? " ▼" : " ▲");
            var parts = new[] { view, sort, setup.IncludeSubfolders ? L.FolderSetup_Subfolders : null }.Where(x => x != null);
            return setup.Path + "\n" + String.Join("  ·  ", parts);
        }
    }
}
