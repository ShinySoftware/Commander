using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShinyCommander.UITests.Driver;

/// <summary>What the app's <c>state</c> tool returns (Shared/Testing/UiTestHooks.cs) - the whole observable app.</summary>
public sealed record AppState
{
    /// <summary>Files Enter / double-click opened in their app - recorded, not opened, in test mode.</summary>
    public List<string> Opened { get; init; } = [];

    public string? Page { get; init; }
    public string ActiveSide { get; init; } = "";
    public bool StackPanels { get; init; }
    public double PanelSplit { get; init; }
    public string CommandText { get; init; } = "";
    public string CommandOutput { get; init; } = "";
    public bool ShowOutput { get; init; }
    public bool IsOperationRunning { get; init; }
    public bool ShowJobs { get; init; }
    public List<JobRecord> Jobs { get; init; } = [];
    public string? RibbonTab { get; init; }

    /// <summary>The active panel is in a git work tree (the Git tab lit, its commands shown).</summary>
    public bool InGitRepo { get; init; }

    /// <summary>The ribbon's toggle buttons drawn pressed in, by AutomationId (ribbon-ToggleTree...).</summary>
    public List<string> RibbonPressed { get; init; } = [];
    public List<string> Columns { get; init; } = [];
    public PanelState Left { get; init; } = new();
    public PanelState Right { get; init; } = new();
    public PreviewState Preview { get; init; } = new();
    public List<DialogRecord> Dialogs { get; init; } = [];
    public int PendingAnswers { get; init; }

    /// <summary>The Entry that really has the keyboard (native first responder): an AutomationId, "dialog", "(other)" or null.</summary>
    public string? Focus { get; init; }

    /// <summary>NSViews under the window (macOS) - page changes cost time in proportion to this.</summary>
    public int NativeViews { get; init; }
    public string? NativeViewTypes { get; init; }
    public int Shortcuts { get; init; }
    public long ManagedMb { get; init; }

    [JsonIgnore]
    public PanelState Active => this.ActiveSide == "left" ? this.Left : this.Right;

    /// <summary>The main page shows <paramref name="mode"/> ("Forge", "Clone", "Connections") in the active panel.</summary>
    public bool ModeShown(string mode) => this.Page == "MainPage" && this.Active.Mode == mode;

    [JsonIgnore]
    public PanelState Inactive => this.ActiveSide == "left" ? this.Right : this.Left;

    public PanelState Side(string side) => side == "left" ? this.Left : this.Right;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record PanelState
{
    public bool IsActive { get; init; }
    public string Path { get; init; } = "";

    /// <summary>What the active tab shows in place of its files - "Forge", "Clone", "Connections" - or null for files.</summary>
    public string? Mode { get; init; }
    public string ViewMode { get; init; } = "";
    public bool ShowTree { get; init; }
    public string? TreePath { get; init; }
    public double TreeWidth { get; init; }
    public bool ShowQuickFilter { get; init; }
    public int ThumbnailSpan { get; init; }
    public List<string> Tabs { get; init; } = [];
    public List<bool> LockedTabs { get; init; } = [];
    public List<string> TabTitles { get; init; } = [];
    public List<string?> TabColors { get; init; } = [];
    public List<string?> TabIcons { get; init; } = [];
    public bool ShowTabs { get; init; }
    public int ActiveTab { get; init; }
    public int Cursor { get; init; }
    public string? CursorName { get; init; }
    public int MarkedCount { get; init; }
    public string? Status { get; init; }
    public string? Error { get; init; }
    public bool IsArchive { get; init; }
    public bool IsReadOnlyArchive { get; init; }
    public string? ArchiveBadge { get; init; }
    public string? QuickFilter { get; init; }
    public bool IsBranchView { get; init; }
    public string? Sort { get; init; }

    /// <summary>The folder setup it shows (the folder it was saved on), or null for the global settings.</summary>
    public string? Setup { get; init; }
    public bool SetupSubfolders { get; init; }

    /// <summary>The built-in columns on in this panel - a folder setup's, or the global ones.</summary>
    public List<string> PanelColumns { get; init; } = [];

    /// <summary>The folder's column set (photos, music...), or null.</summary>
    public string? ColumnSet { get; init; }
    public List<string>? CustomColumns { get; init; }

    /// <summary>The custom column headers that fit, with the sort arrow.</summary>
    public List<string> CustomHeaders { get; init; } = [];

    /// <summary>Every detail column's header, left to right, by key: PanelColumn names and custom column keys.</summary>
    public List<string> Headers { get; init; } = [];
    public bool IsReadingMetadata { get; init; }
    public bool CanGoBack { get; init; }
    public List<ItemState> Items { get; init; } = [];

    /// <summary>Names in display order, without the ".." row.</summary>
    [JsonIgnore]
    public List<string> Names => this.Items.Where(x => !x.Parent).Select(x => x.Name).ToList();

    [JsonIgnore]
    public List<string> Marked => this.Items.Where(x => x.Marked).Select(x => x.Name).ToList();

    public ItemState Item(string name) => this.Items.FirstOrDefault(x => x.Name == name)
        ?? throw new ShouldAssertException($"'{name}' is not listed in {this.Path} (has: {String.Join(", ", this.Names)})");
}

public sealed record PreviewState
{
    public bool IsOpen { get; init; }
    public string Position { get; init; } = "";
    public double Size { get; init; }
    public string Title { get; init; } = "";

    /// <summary>The built-in view ("Text" / "Hex"), or null while a previewer or the summary shows.</summary>
    public string? Kind { get; init; }

    /// <summary>The IFilePreviewer.Key showing the file ("image", "markdown", "html", "pdf", "sqlite").</summary>
    public string? Previewer { get; init; }
    public string? ViewType { get; init; }
    public string Info { get; init; } = "";
    public string Text { get; init; } = "";
}

public sealed record ItemState
{
    public string Name { get; init; } = "";
    public bool Dir { get; init; }
    public bool Parent { get; init; }
    public bool Marked { get; init; }
    public long Size { get; init; }
    public string SizeText { get; init; } = "";

    /// <summary>The row's text in each custom column, in <see cref="PanelState.CustomColumns"/> order.</summary>
    public List<string>? Custom { get; init; }
}

public sealed record JobRecord
{
    public string Title { get; init; } = "";
    public string State { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool CanGoTo { get; init; }
    public string? Destination { get; init; }
    public List<string> Errors { get; init; } = [];

    public override string ToString() => $"{this.Title} [{this.State}] {this.Subtitle}";
}

public sealed record DialogRecord
{
    public string Kind { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Message { get; init; }
    public string? Initial { get; init; }
    public List<string>? Options { get; init; }
    public string? Answer { get; init; }

    public override string ToString() => $"{this.Kind} '{this.Title}' {this.Message} → {this.Answer ?? "(unanswered)"}";
}
