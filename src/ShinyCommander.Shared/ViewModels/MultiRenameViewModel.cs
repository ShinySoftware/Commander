using System.ComponentModel;
using ShinyCommander.Core.Rename;
using Shiny.Mediator;

namespace ShinyCommander.ViewModels;

public sealed class RenamePreviewRow(RenamePreview preview)
{
    public RenamePreview Preview { get; } = preview;
    public string OldName => this.Preview.Source.Name;
    public string NewName => this.Preview.NewName;
    public string Status => this.Preview.Error ?? (this.Preview.Changed ? "✓" : L.Rename_Unchanged);
}

/// <summary>Ctrl+M multi-rename tool with TC's placeholder syntax and live preview.</summary>
[ShellMap<MultiRenamePage>("MultiRename")]
public partial class MultiRenameViewModel(IAppDialogs dialogs, INavigator navigator, IMediator mediator, AppSettings settings, CommanderMetrics metrics) : ObservableObject, IPageLifecycleAware, IRefreshBindings
{
    /// <summary>Every binding reads its value again (an empty property name is "all of them").</summary>
    public void RefreshBindings() => this.OnPropertyChanged(String.Empty);

    // a Picker that loses its items for a moment (its ItemsSource re-set while the page binds) reports -1 - nothing in
    // these lists is ever "no choice", so the last real one is kept
    partial void OnCaseIndexChanged(int oldValue, int newValue)
    {
        if (newValue < 0)
            this.CaseIndex = Math.Max(0, oldValue);
    }

    IReadOnlyList<RenameUndoStep> lastUndo = [];

    [ShellProperty]
    public List<FileEntry> Items { get; set; } = [];

    [ObservableProperty] public partial string NameMask { get; set; } = "[N]";
    [ObservableProperty] public partial string ExtensionMask { get; set; } = "[E]";
    [ObservableProperty] public partial string Search { get; set; } = String.Empty;
    [ObservableProperty] public partial string Replace { get; set; } = String.Empty;
    [ObservableProperty] public partial bool UseRegex { get; set; }
    [ObservableProperty] public partial int CaseIndex { get; set; }
    [ObservableProperty] public partial string CounterStart { get; set; } = "1";
    [ObservableProperty] public partial string CounterStep { get; set; } = "1";
    [ObservableProperty] public partial string CounterDigits { get; set; } = "1";
    [ObservableProperty] public partial ObservableCollection<RenamePreviewRow> Preview { get; set; } = [];
    [ObservableProperty] public partial string Status { get; set; } = String.Empty;
    [ObservableProperty] public partial bool CanUndo { get; set; }

    public IReadOnlyList<string> CaseOptions { get; } = [L.Rename_CaseUnchanged, L.Rename_CaseLower, L.Rename_CaseUpper, L.Rename_CaseFirstUpper, L.Rename_CaseTitle];

    public void OnAppearing() => this.Refresh();
    public void OnDisappearing() { }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(this.Preview) or nameof(this.Status) or nameof(this.CanUndo)))
            this.Refresh();
    }

    MultiRenameOptions Options => new()
    {
        NameMask = this.NameMask,
        ExtensionMask = this.ExtensionMask,
        Search = this.Search,
        Replace = this.Replace,
        UseRegex = this.UseRegex,
        Case = (RenameCase)this.CaseIndex,
        CounterStart = Int32.TryParse(this.CounterStart, out var s) ? s : 1,
        CounterStep = Int32.TryParse(this.CounterStep, out var st) ? st : 1,
        CounterDigits = Int32.TryParse(this.CounterDigits, out var d) ? Math.Clamp(d, 1, 10) : 1
    };

    void Refresh()
    {
        if (this.Items.Count == 0)
            return;

        var preview = MultiRenameEngine.Preview(this.Items, this.Options);
        this.Preview = new ObservableCollection<RenamePreviewRow>(preview.Select(x => new RenamePreviewRow(x)));
        var errors = preview.Count(x => x.Error != null);
        var changed = preview.Count(x => x.Changed);
        this.Status = errors > 0
            ? L.Rename_StatusProblemsFormat(changed, preview.Count, errors)
            : L.Rename_StatusFormat(changed, preview.Count);
    }

    [RelayCommand]
    void InsertPlaceholder(string token) => this.NameMask += token;

    [RelayCommand]
    async Task Execute()
    {
        var preview = MultiRenameEngine.Preview(this.Items, this.Options);
        if (preview.Any(x => x.Error != null))
        {
            await dialogs.Alert(L.Rename_AlertTitle, L.Rename_FixProblems);
            return;
        }

        // how many and which tools were used - never the names or the masks
        using var span = CommanderTelemetry.Span("multi-rename")?.SetTag("items", preview.Count).SetTag("regex", this.UseRegex);
        try
        {
            this.lastUndo = await MultiRenameEngine.ExecuteAsync(preview);
            this.CanUndo = this.lastUndo.Count > 0;
            span.End("ok");
            metrics.Renames.Add(this.lastUndo.Count);
            CommanderTelemetry.Action("Multi-Rename", CommanderTelemetry.Tag("items", this.lastUndo.Count), CommanderTelemetry.Tag("regex", this.UseRegex));
            await dialogs.Toast(L.Rename_DoneFormat(this.lastUndo.Count), ToastKind.Success);

            // continue editing against the new names
            var map = this.lastUndo.ToDictionary(x => x.ToPath, x => x.FromPath);
            this.Items = this.Items.Select(e => map.FirstOrDefault(kv => kv.Value == e.FullPath).Key is { } newPath ? Moved(e, newPath) : e).ToList();
            this.NameMask = "[N]";
            this.Search = String.Empty;
            await this.Publish();
        }
        catch (Exception ex)
        {
            span.End("failed", ex);
            await dialogs.Alert(L.Rename_AlertTitle, ex.Message);
        }
    }

    [RelayCommand]
    async Task Undo()
    {
        await MultiRenameEngine.UndoAsync(this.lastUndo);
        var map = this.lastUndo.ToDictionary(x => x.FromPath, x => x.ToPath);
        this.Items = this.Items.Select(e => map.TryGetValue(e.FullPath, out var original) ? Moved(e, original) : e).ToList();
        this.lastUndo = [];
        this.CanUndo = false;
        this.Refresh();
        await this.Publish();
    }

    // the entry under its new name - read from disk, or (inside an archive) the same entry renamed
    static FileEntry Moved(FileEntry entry, string path) => entry.IsInArchive
        ? entry with { FullPath = path, Name = Path.GetFileName(path) }
        : FileEntry.FromInfo(entry.IsDirectory ? new DirectoryInfo(path) : new FileInfo(path));

    Task Publish() => mediator.Publish(new FileSystemChangedEvent(this.Items.Select(x => Path.GetDirectoryName(x.FullPath)!).Distinct().ToList()));

    [RelayCommand]
    Task Close() => navigator.GoBack();

    // ---- presets: the masks, search and replace, case and counter, kept by name ---------------------

    const char Sep = '\x1f';

    IReadOnlyList<string[]> SavedPresets => AppSettings.SplitLines(settings.RenamePresets).Select(x => x.Split(Sep)).Where(x => x.Length >= 10).ToList();

    void KeepPresets(IEnumerable<string[]> presets) => settings.RenamePresets = AppSettings.JoinLines(presets.Select(x => String.Join(Sep, x)));

    /// <summary>Apply a kept preset, keep these settings as one, or forget one.</summary>
    [RelayCommand]
    async Task Presets()
    {
        var presets = this.SavedPresets;
        var picked = await dialogs.Choose(L.Rename_Presets, [.. presets.Select(x => x[0]), L.Rename_SavePreset, .. presets.Count > 0 ? new[] { L.Rename_ForgetPreset } : []]);
        if (picked == null)
            return;

        if (picked == L.Rename_SavePreset)
        {
            var name = await dialogs.Prompt(L.Rename_SavePreset, L.Rename_PresetName, null, L.Common_Save);
            if (String.IsNullOrWhiteSpace(name))
                return;
            string[] preset = [name.Trim(), this.NameMask, this.ExtensionMask, this.Search, this.Replace, this.UseRegex ? "1" : "0", this.CaseIndex.ToString(), this.CounterStart, this.CounterStep, this.CounterDigits];
            this.KeepPresets(presets.Where(x => x[0] != preset[0]).Append(preset).OrderBy(x => x[0], StringComparer.CurrentCultureIgnoreCase));
            await dialogs.Toast(L.Rename_PresetSavedFormat(preset[0]), ToastKind.Success);
            return;
        }
        if (picked == L.Rename_ForgetPreset)
        {
            var forget = await dialogs.Choose(L.Rename_ForgetPreset, presets.Select(x => x[0]).ToList());
            if (forget != null)
                this.KeepPresets(presets.Where(x => x[0] != forget));
            return;
        }

        if (presets.FirstOrDefault(x => x[0] == picked) is not { } p)
            return;
        this.NameMask = p[1];
        this.ExtensionMask = p[2];
        this.Search = p[3];
        this.Replace = p[4];
        this.UseRegex = p[5] == "1";
        this.CaseIndex = Int32.TryParse(p[6], out var c) ? c : 0;
        this.CounterStart = p[7];
        this.CounterStep = p[8];
        this.CounterDigits = p[9];
    }
}
