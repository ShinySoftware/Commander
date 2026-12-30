namespace ShinyCommander.ViewModels;

/// <summary>
/// One line of a diff, coloured by what it is: add, del, hunk (an "@@" header), meta (git's own words), ctx (unchanged),
/// and moved-del / moved-add for a line that only moved. <see cref="Hunk"/> counts the "@@" headers from 0.
/// </summary>
public sealed record DiffLine(string Text, string Kind, int Hunk = -1)
{
    public bool IsHunk => this.Kind == "hunk";

    public static IReadOnlyList<DiffLine> Parse(string patch, int max = 4000)
    {
        // git's header (diff --git, index, ---/+++) says what the file list already does: from the first hunk on -
        // or, for a binary file, git's word that it changed
        var all = patch.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var firstHunk = Array.FindIndex(all, x => x.StartsWith("@@", StringComparison.Ordinal));
        var lines = firstHunk >= 0 ? all[firstHunk..] : all.Where(x => x.StartsWith("Binary", StringComparison.Ordinal)).ToArray();

        // a line taken out in one place and put back in another moved - it isn't new
        var removed = lines.Where(x => x.StartsWith('-')).Select(x => x[1..].Trim()).Where(x => x.Length >= 8).ToHashSet(StringComparer.Ordinal);
        var added = lines.Where(x => x.StartsWith('+')).Select(x => x[1..].Trim()).Where(x => x.Length >= 8).ToHashSet(StringComparer.Ordinal);

        var list = new List<DiffLine>(Math.Min(lines.Length, max) + 1);
        var hunk = -1;
        foreach (var line in lines.Take(max))
        {
            var kind = KindOf(line);
            if (kind == "hunk")
                hunk++;
            else if (kind == "del" && added.Contains(line[1..].Trim()))
                kind = "moved-del";
            else if (kind == "add" && removed.Contains(line[1..].Trim()))
                kind = "moved-add";
            list.Add(new DiffLine(line.Length == 0 ? " " : line, kind, hunk));
        }
        if (lines.Length > max)
            list.Add(new DiffLine(L.History_DiffTruncatedFormat(lines.Length - max), "meta"));
        return list;
    }

    static string KindOf(string line) => line switch
    {
        _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal) => "meta",
        _ when line.StartsWith("diff ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal)
            || line.StartsWith("new file", StringComparison.Ordinal) || line.StartsWith("deleted file", StringComparison.Ordinal)
            || line.StartsWith("similarity", StringComparison.Ordinal) || line.StartsWith("rename ", StringComparison.Ordinal)
            || line.StartsWith('\\') => "meta",
        _ when line.StartsWith("@@", StringComparison.Ordinal) => "hunk",
        _ when line.StartsWith('+') => "add",
        _ when line.StartsWith('-') => "del",
        _ => "ctx"
    };
}

/// <summary>A row of the side-by-side diff: the old line on the left, the new one on the right, with their numbers.</summary>
public sealed record DiffSideRow(string LeftNumber, string LeftText, string LeftKind, string RightNumber, string RightText, string RightKind, int Hunk)
{
    public bool IsHunk => this.LeftKind == "hunk";

    /// <summary>Pairs a unified diff's lines: unchanged on both sides, a removed run against the added run after it.</summary>
    public static IReadOnlyList<DiffSideRow> Pair(IReadOnlyList<DiffLine> lines)
    {
        var rows = new List<DiffSideRow>(lines.Count);
        int left = 0, right = 0;
        var removed = new List<DiffLine>();
        var added = new List<DiffLine>();

        void Flush()
        {
            for (var i = 0; i < Math.Max(removed.Count, added.Count); i++)
            {
                var l = i < removed.Count ? removed[i] : null;
                var r = i < added.Count ? added[i] : null;
                rows.Add(new DiffSideRow(
                    l == null ? String.Empty : (++left).ToString(),
                    l?.Text[1..] ?? String.Empty,
                    l?.Kind ?? "empty",
                    r == null ? String.Empty : (++right).ToString(),
                    r?.Text[1..] ?? String.Empty,
                    r?.Kind ?? "empty",
                    (l ?? r)!.Hunk));
            }
            removed.Clear();
            added.Clear();
        }

        foreach (var line in lines)
        {
            if (line.Kind is "del" or "moved-del")
            {
                if (added.Count > 0)
                    Flush();
                removed.Add(line);
            }
            else if (line.Kind is "add" or "moved-add")
            {
                added.Add(line);
            }
            else
            {
                Flush();
                if (line.IsHunk)
                {
                    (left, right) = HunkStarts(line.Text);
                    rows.Add(new DiffSideRow(String.Empty, line.Text, "hunk", String.Empty, String.Empty, "hunk", line.Hunk));
                }
                else if (line.Kind == "ctx")
                {
                    var text = line.Text.Length > 0 ? line.Text[1..] : String.Empty;
                    rows.Add(new DiffSideRow((++left).ToString(), text, "ctx", (++right).ToString(), text, "ctx", line.Hunk));
                }
                else
                {
                    rows.Add(new DiffSideRow(String.Empty, line.Text, "meta", String.Empty, String.Empty, "meta", line.Hunk));
                }
            }
        }
        Flush();
        return rows;
    }

    /// <summary>"@@ -12,5 +14,6 @@" -> the numbers before each side's first line (11, 13).</summary>
    static (int Left, int Right) HunkStarts(string header)
    {
        var parts = header.Split(' ');
        static int Start(string part)
        {
            var digits = part.TrimStart('-', '+').Split(',')[0];
            return Int32.TryParse(digits, out var n) ? Math.Max(0, n - 1) : 0;
        }
        return parts.Length >= 3 ? (Start(parts[1]), Start(parts[2])) : (0, 0);
    }
}

/// <summary>
/// A diff on screen - as one column or side by side, with or without whitespace changes - and, where the owner allows
/// it, a hunk's own Stage / Unstage / Discard buttons on its header.
/// </summary>
public partial class DiffModel : ObservableObject
{
    string patch = String.Empty;

    /// <summary>The diff as git gave it - what a hunk action cuts its patch from.</summary>
    public string Patch => this.patch;

    public ObservableCollection<DiffLine> Lines { get; } = [];
    public ObservableCollection<DiffSideRow> SideRows { get; } = [];

    /// <summary>0 one column, 1 side by side.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnified), nameof(ShowSideBySide))]
    public partial int LayoutIndex { get; set; }

    public bool ShowUnified => this.LayoutIndex == 0 && this.HasLines;
    public bool ShowSideBySide => this.LayoutIndex == 1 && this.HasLines;

    partial void OnLayoutIndexChanged(int value)
    {
        this.OnPropertyChanged(nameof(this.SideBySide));
        this.Render();
    }

    /// <summary>The layout as a check box: two columns, old and new, instead of one.</summary>
    public bool SideBySide
    {
        get => this.LayoutIndex == 1;
        set => this.LayoutIndex = value ? 1 : 0;
    }

    /// <summary>Lines that only changed their spacing are left out (git diff -w): the owner asks git again.</summary>
    [ObservableProperty]
    public partial bool IgnoreWhitespace { get; set; }

    partial void OnIgnoreWhitespaceChanged(bool value) => this.WhitespaceChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>The owner should fetch the diff again, with <see cref="IgnoreWhitespace"/> as it is now.</summary>
    public event EventHandler? WhitespaceChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnified), nameof(ShowSideBySide))]
    public partial bool HasLines { get; set; }

    /// <summary>A hunk can be staged (an unstaged diff), unstaged (a staged one), or thrown away (unstaged, in the work tree).</summary>
    [ObservableProperty]
    public partial bool CanStageHunks { get; set; }

    [ObservableProperty]
    public partial bool CanUnstageHunks { get; set; }

    [ObservableProperty]
    public partial bool CanDiscardHunks { get; set; }

    /// <summary>Runs a hunk action: the hunk's number, and what to do with it ("stage", "unstage", "discard").</summary>
    public Func<int, string, Task>? HunkAction { get; set; }

    public void Show(string patch)
    {
        this.patch = patch;
        this.parsed = DiffLine.Parse(patch);
        this.Render();
    }

    /// <summary>A note in place of a diff - an error, or "nothing changed".</summary>
    public void ShowMessage(string message)
    {
        this.patch = String.Empty;
        this.parsed = [new DiffLine(message, "meta")];
        this.Render();
    }

    public void Clear()
    {
        this.patch = String.Empty;
        this.parsed = [];
        this.Render();
    }

    IReadOnlyList<DiffLine> parsed = [];

    void Render()
    {
        this.Lines.Clear();
        this.SideRows.Clear();
        if (this.LayoutIndex == 1)
        {
            foreach (var row in DiffSideRow.Pair(this.parsed))
                this.SideRows.Add(row);
        }
        else
        {
            foreach (var line in this.parsed)
                this.Lines.Add(line);
        }
        this.HasLines = this.parsed.Count > 0;
    }

    [RelayCommand]
    Task StageHunk(int hunk) => this.HunkAction?.Invoke(hunk, "stage") ?? Task.CompletedTask;

    [RelayCommand]
    Task UnstageHunk(int hunk) => this.HunkAction?.Invoke(hunk, "unstage") ?? Task.CompletedTask;

    [RelayCommand]
    Task DiscardHunk(int hunk) => this.HunkAction?.Invoke(hunk, "discard") ?? Task.CompletedTask;
}
