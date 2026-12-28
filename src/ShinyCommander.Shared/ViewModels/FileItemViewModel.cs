namespace ShinyCommander.ViewModels;

public enum CursorState
{
    None,
    Active,
    Inactive
}

public partial class FileItemViewModel(FileEntry entry, bool friendlySizes) : ObservableObject
{
    public FileEntry Entry { get; } = entry;

    public string Icon => FileIcons.For(this.Entry);
    public string MotionIcon => FileIcons.Motion(this.Entry).Icon;
#if MOBILE
    // a phone has no cursor bar (rows are tapped, and marked rows are tinted), so no row takes the cursor's colours
    public Color IconColor => ThemeColors.Get(FileIcons.Motion(this.Entry).Color);
#else
    public Color IconColor => ThemeColors.Get(this.Cursor == CursorState.Active ? "CursorText" : FileIcons.Motion(this.Entry).Color);
#endif

    /// <summary>The icon under the active cursor gently animates.</summary>
    public bool IsActiveCursor => this.Cursor == CursorState.Active;

    ImageSource? systemIcon;
    bool systemIconLoaded;

    /// <summary>The row's icon: a tiny picture for a local image, else the system's icon (SystemIcons) - null shows the motion icon instead.</summary>
    public ImageSource? SystemIcon
    {
        get
        {
            if (!this.systemIconLoaded)
            {
                this.systemIcon = this.HasThumbnail ? SystemIcons.Thumbnail(this.Entry.FullPath, 16) : SystemIcons.Get(this.Entry, 16);
                this.systemIconLoaded = true;
            }
            return this.systemIcon;
        }
    }
    public bool HasSystemIcon => this.SystemIcon != null;
    public bool ShowMotionIcon => !this.HasSystemIcon;

    /// <summary>A hidden motion icon doesn't animate.</summary>
    public bool IsMotionPlaying => this.IsActiveCursor && this.ShowMotionIcon;
    public string Name => this.Entry.IsDirectory || this.Entry.IsParentLink ? this.Entry.Name : this.Entry.NameWithoutExtension;
    public string Extension => this.Entry.Extension;
    public string DateText => this.Entry.IsParentLink || this.Entry.Modified == DateTime.MinValue ? String.Empty : this.Entry.Modified.ToString("yyyy-MM-dd HH:mm");
    public string CreatedText => this.Entry.IsParentLink || this.Entry.Created == DateTime.MinValue ? String.Empty : this.Entry.Created.ToString("yyyy-MM-dd HH:mm");

    /// <summary>Shared column visibility - the row's ColumnDefinitions bind their widths to it.</summary>
    public required ColumnLayout Columns { get; init; }

    /// <summary>The full file name - thumbnails show it under the picture.</summary>
    public string FullName => this.Entry.Name;

    // a cloud-only picture would download just to draw its thumbnail; a remote one has no local file
    public bool HasThumbnail => !this.Entry.IsDirectory && !this.Entry.IsInArchive && !this.Entry.IsRemote && !this.Entry.IsCloudOnly && FileIcons.IsImage(this.Entry.Extension);

    ImageSource? thumbnail;
    ImageSource? systemTile;
    bool systemTileLoaded;

    /// <summary>Thumbnail view: local images load lazily as the cell binds; everything else shows its system or motion icon.</summary>
    public ImageSource? Thumbnail => this.HasThumbnail ? this.thumbnail ??= ImageSource.FromFile(this.Entry.FullPath) : null;

    public ImageSource? SystemTile
    {
        get
        {
            if (!this.systemTileLoaded)
            {
                this.systemTile = this.HasThumbnail ? null : SystemIcons.Get(this.Entry, 54);
                this.systemTileLoaded = true;
            }
            return this.systemTile;
        }
    }
    public bool HasSystemTile => this.SystemTile != null;
    public bool ShowIconTile => !this.HasThumbnail && !this.HasSystemTile;
    public bool IsTilePlaying => this.IsActiveCursor && this.ShowIconTile;
    public string AttributeText => this.Entry.AttributeText;
    public bool IsDirectory => this.Entry.IsDirectory;
    public bool IsHidden => this.Entry.IsHidden;

    /// <summary>Only in the cloud (a sync client's placeholder) - the row shows a cloud.</summary>
    public bool IsCloudOnly => this.Entry.IsCloudOnly;

    /// <summary>Relative path shown in branch view (Ctrl+B) where the list contains files from many folders.</summary>
    public string? Location { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial long? CalculatedSize { get; set; }

    /// <summary>What the custom columns show - read in the background once the folder has a column set.</summary>
    [ObservableProperty]
    public partial FileMetadata? Metadata { get; set; }

    /// <summary>The row's text in a custom column; blank until its metadata is read, and for files the column isn't for.</summary>
    public string CustomText(IFileColumn column)
        => this.Metadata is { } m && column.Kinds.Contains(FileKinds.Of(this.Entry)) ? column.Format(m) : String.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState))]
    public partial bool IsMarked { get; set; }

    /// <summary>Inside a git work tree: what git says about this file (a folder: about what's under it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GitText), nameof(GitColor), nameof(HasGitState), nameof(GitTooltip))]
    public partial ShinyCommander.Core.Git.GitFileState GitState { get; set; }

    public bool HasGitState => this.GitState != ShinyCommander.Core.Git.GitFileState.None;

    /// <summary>The badge: a letter for a file, a dot for a folder with changes inside.</summary>
    public string GitText => this.GitState == ShinyCommander.Core.Git.GitFileState.None ? String.Empty
        : this.Entry.IsDirectory ? "\u25CF"
        : GitBadges.Letter(this.GitState);

    public Color GitColor => GitBadges.Tint(this.GitState);

    public string GitTooltip => GitBadges.Describe(this.GitState);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState), nameof(IsActiveCursor), nameof(IsMotionPlaying), nameof(IsTilePlaying), nameof(IconColor))]
    public partial CursorState Cursor { get; set; }

    /// <summary>A folder row that files dragged over it would drop into.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState))]
    public partial bool IsDropTarget { get; set; }

    /// <summary>One mutually exclusive value for the row's DataTriggers (cursor x marked, or a drop target).</summary>
#if MOBILE
    public string RowState => this.IsMarked ? "Marked" : "Normal";
#else
    public string RowState => this.IsDropTarget ? "DropTarget" : (this.Cursor, this.IsMarked) switch
    {
        (CursorState.Active, true) => "ActiveMarked",
        (CursorState.Active, false) => "Active",
        (CursorState.Inactive, true) => "InactiveMarked",
        (CursorState.Inactive, false) => "Inactive",
        (_, true) => "Marked",
        _ => "Normal"
    };
#endif

    public long EffectiveSize => this.Entry.IsDirectory ? this.CalculatedSize ?? 0 : this.Entry.Size;

    public string SizeText
    {
        get
        {
            if (this.Entry.IsParentLink)
                return "<UP>";

            if (this.Entry.IsDirectory)
                return this.CalculatedSize is { } calc ? SizeFormatter.Format(calc, friendlySizes) : "<DIR>";

            return SizeFormatter.Format(this.Entry.Size, friendlySizes);
        }
    }
}
