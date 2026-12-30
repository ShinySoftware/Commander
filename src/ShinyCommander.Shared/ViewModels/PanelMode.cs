using System.ComponentModel;

namespace ShinyCommander.ViewModels;

/// <summary>
/// Something a panel tab shows in place of its file list - code hosting, cloning, the connections - with the other
/// panel still a file panel beside it, so what it points at copies straight across. The tab keeps its folder
/// underneath, and leaving the mode (Esc, Backspace, its ✕, or going anywhere) goes back to it.
/// </summary>
/// <remarks>
/// On a phone the same view models are pages of their own: <see cref="Host"/> is null there, and they go back
/// instead.
/// </remarks>
public interface IPanelMode : IPageLifecycleAware, INotifyPropertyChanged
{
    /// <summary>The tab's title while it's shown.</summary>
    string ModeTitle { get; }

    /// <summary>The tab's icon while it's shown (a motion icon name).</summary>
    string ModeIcon { get; }

    /// <summary>The panel it's in, set while it's shown in one.</summary>
    IPanelModeHost? Host { get; set; }

    /// <summary>Primary+R.</summary>
    Task ReloadAsync();

    /// <summary>What F5, F6 and Primary+C take from it, as panel paths - empty when nothing in it is a file.</summary>
    IReadOnlyList<string> SelectedPaths { get; }
}

/// <summary>
/// A mode whose picks aren't files on disk but can be made into one - a file as it was in a commit: F5 writes it into
/// the other panel's folder instead of copying.
/// </summary>
public interface IPanelModeExport
{
    /// <summary>Saves what's picked into the other panel; false when nothing is picked (F5 then does nothing).</summary>
    Task<bool> ExportAsync();
}

/// <summary>The panel a mode is shown in: how it leaves, and how it sends the panels somewhere.</summary>
public interface IPanelModeHost
{
    /// <summary>Back to the tab's folder.</summary>
    Task LeaveAsync();

    /// <summary>Leaves the mode for <paramref name="path"/>, in the same tab.</summary>
    Task OpenAsync(string path, string? focusName = null);

    /// <summary>The other panel goes to <paramref name="path"/>, the mode stays.</summary>
    Task OpenInOtherPanelAsync(string path, string? focusName = null);

    /// <summary>The other panel's folder - where something made here (a clone, a download) would go.</summary>
    string OtherPanelPath { get; }

    /// <summary>The panel takes the keyboard (something in the mode was used).</summary>
    void Activate();

    /// <summary>F5 from the mode: what's picked in it, copied to the other panel (with the usual prompt).</summary>
    Task CopySelectedAsync();

    /// <summary>A text box in the mode has the keyboard - the panel keys leave it alone until it's false again.</summary>
    void SetEditing(bool editing);

    /// <summary>Both panels read their folders again (the mode changed what's on disk - switched a branch).</summary>
    Task RefreshFilesAsync();

    /// <summary>This panel shows the work tree's changes instead (a merge stopped on conflicts: resolve them there).</summary>
    void ShowGitChanges(string root);

    /// <summary>This panel shows the repository's history instead - of one file, when a path is given.</summary>
    void ShowGitHistory(string root, string? path = null, bool pathIsFile = false);
}

/// <summary>The host for one tab of one panel.</summary>
sealed class PanelModeHost(MainViewModel main, PanelViewModel panel, PanelTabViewModel tab) : IPanelModeHost
{
    public Task LeaveAsync()
    {
        tab.LeaveMode();
        main.RequestCommandLineFocus();
        return Task.CompletedTask;
    }

    public async Task OpenAsync(string path, string? focusName = null)
    {
        main.Activate(panel);
        await tab.NavigateAsync(path, focusName);
        main.RequestCommandLineFocus();
    }

    public Task OpenInOtherPanelAsync(string path, string? focusName = null) => main.OtherPanel(panel).NavigateAsync(path, focusName);

    public string OtherPanelPath => main.OtherPanel(panel).Path;

    public void Activate() => main.Activate(panel);

    public Task CopySelectedAsync()
    {
        main.Activate(panel);
        return main.CopyCommand.ExecuteAsync(null);
    }

    public void SetEditing(bool editing)
    {
        if (editing)
            main.Activate(panel);
        main.IsModeEditing = editing;
    }

    public Task RefreshFilesAsync() => main.RefreshFoldersAsync();

    public void ShowGitChanges(string root) => main.ShowModeIn<GitChangesViewModel>(panel, tab, vm => vm.Start(root));

    public void ShowGitHistory(string root, string? path = null, bool pathIsFile = false)
        => main.ShowModeIn<GitHistoryViewModel>(panel, tab, vm => vm.Start(root, 0, path, pathIsFile));
}
