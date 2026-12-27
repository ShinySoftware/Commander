using System.Collections.ObjectModel;

namespace ShinyCommander.ViewModels;

/// <summary>One row of the command palette: a command, or "find files named …" for what was typed.</summary>
public sealed partial class PaletteItem : ObservableObject
{
    public required string Title { get; init; }
    public required string Group { get; init; }
    public required string Icon { get; init; }
    public string Shortcut { get; init; } = String.Empty;
    public bool HasShortcut => this.Shortcut.Length > 0;

    /// <summary>The command's catalog key, or null for the file search.</summary>
    public string? CommandKey { get; init; }

    /// <summary>The file search's text.</summary>
    public string? FindText { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
