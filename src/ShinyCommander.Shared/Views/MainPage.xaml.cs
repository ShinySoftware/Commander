namespace ShinyCommander.Views;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        this.InitializeComponent();
        this.Loaded += this.OnPageLoaded;
        // in the tree only while open: a hidden layer with tap recognizers still takes clicks on AppKit
        ((Grid)this.PaletteLayer.Parent).Children.Remove(this.PaletteLayer);
#if MACOS_APPKIT
        // Shiny's Ribbon builds its tab bodies after its native view exists, which the AppKit head never
        // lays out - use the ribbon-styled bar generated from the same command table (tools/ribbon.py).
        ((Grid)this.MainRibbon.Parent).Children.Remove(this.MainRibbon);
        this.AppKitRibbon.IsVisible = true;
#endif
    }

    MainViewModel? ViewModel => this.BindingContext as MainViewModel;

    /// <summary>Side by side (two columns) or stacked (two rows), with the splitter between them.</summary>
    void ArrangePanels(bool stacked)
    {
        var grid = this.PanelsGrid;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        if (stacked)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(SplitterSize)));
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(SplitterSize)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        }
        foreach (var (view, index) in new View[] { this.LeftPanel, this.PanelSplitter, this.RightPanel }.Select((x, i) => (x, i)))
        {
            Grid.SetRow(view, stacked ? index : 0);
            Grid.SetColumn(view, stacked ? 0 : index);
        }
        this.PanelGrip.WidthRequest = stacked ? 28 : 3;
        this.PanelGrip.HeightRequest = stacked ? 3 : 28;
        this.ApplyPanelSplit();
    }

    /// <summary>The split as the two panels' star sizes - the splitter's strip stays fixed between them.</summary>
    void ApplyPanelSplit()
    {
        if (this.ViewModel is not { } vm)
            return;
        var first = new GridLength(vm.PanelSplit, GridUnitType.Star);
        var second = new GridLength(1 - vm.PanelSplit, GridUnitType.Star);
        if (vm.StackPanels && this.PanelsGrid.RowDefinitions.Count == 3)
        {
            this.PanelsGrid.RowDefinitions[0].Height = first;
            this.PanelsGrid.RowDefinitions[2].Height = second;
        }
        else if (!vm.StackPanels && this.PanelsGrid.ColumnDefinitions.Count == 3)
        {
            this.PanelsGrid.ColumnDefinitions[0].Width = first;
            this.PanelsGrid.ColumnDefinitions[2].Width = second;
        }
    }

    double panelSplitStart;

    void OnPanelSplitterPan(object? sender, PanUpdatedEventArgs e)
    {
        if (this.ViewModel is not { } vm)
            return;

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                this.panelSplitStart = vm.PanelSplit;
                break;

            case GestureStatus.Running:
                var room = (vm.StackPanels ? this.PanelsGrid.Height : this.PanelsGrid.Width) - SplitterSize;
                if (room <= 0)
                    break;
                var moved = vm.StackPanels ? e.TotalY : e.TotalX;
                vm.PanelSplit = SplitWithin(this.panelSplitStart + moved / room, room);
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                vm.SavePanelSplit();
                break;
        }
    }

    /// <summary>
    /// A share both panels can live with: no less than a fifth each, and no fewer than MinPanelSize pixels each while
    /// the window is wide enough for two of them (in a narrow one, half each is the most either can give).
    /// </summary>
    static double SplitWithin(double share, double room)
    {
        var minShare = Math.Max(MainViewModel.MinPanelShare, Math.Min(0.5, MainViewModel.MinPanelSize / room));
        return Math.Clamp(share, minShare, 1 - minShare);
    }

    /// <summary>
    /// The panels alone, or with the preview right of them or under them. A closed preview and its splitter leave the
    /// tree: on AppKit a hidden view with gesture recognizers still takes clicks meant for the panels under it.
    /// </summary>
    void ArrangePreview(PreviewPaneViewModel preview)
    {
        var grid = this.WorkArea;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        if (!preview.IsOpen)
        {
            grid.Children.Remove(this.PreviewSplitter);
            grid.Children.Remove(this.PreviewPane);
            return;
        }

        if (!grid.Children.Contains(this.PreviewPane))
        {
            grid.Children.Add(this.PreviewSplitter);
            grid.Children.Add(this.PreviewPane);
        }
        this.PreviewSplitter.IsVisible = true;
        this.PreviewPane.IsVisible = true;

        var bottom = preview.IsBottom;
        if (bottom)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(SplitterSize)));
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(preview.Size)));
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(SplitterSize)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(preview.Size)));
        }
        foreach (var (view, index) in new View[] { this.PanelsGrid, this.PreviewSplitter, this.PreviewPane }.Select((x, i) => (x, i)))
        {
            Grid.SetRow(view, bottom ? index : 0);
            Grid.SetColumn(view, bottom ? 0 : index);
        }
        this.PreviewGrip.WidthRequest = bottom ? 28 : 3;
        this.PreviewGrip.HeightRequest = bottom ? 3 : 28;
    }

    const double SplitterSize = 8;
    double previewSplitterStart;

    void OnPreviewSplitterPan(object? sender, PanUpdatedEventArgs e)
    {
        if (this.ViewModel?.Preview is not { } preview)
            return;

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                this.previewSplitterStart = preview.Size;
                break;

            case GestureStatus.Running:
                // dragging toward the panels grows the preview; the panels keep at least a usable strip
                var room = preview.IsBottom ? this.WorkArea.Height : this.WorkArea.Width;
                var max = Math.Max(PreviewPaneViewModel.MinSize, room - 240);
                preview.Size = Math.Clamp(this.previewSplitterStart - (preview.IsBottom ? e.TotalY : e.TotalX), PreviewPaneViewModel.MinSize, max);
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                preview.SaveSize();
                break;
        }
    }

    void OnPreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not PreviewPaneViewModel preview)
            return;

        switch (e.PropertyName)
        {
            case nameof(PreviewPaneViewModel.IsOpen):
            case nameof(PreviewPaneViewModel.Position):
                this.ArrangePreview(preview);
                break;

            // while dragging: just the one definition, not a rebuild
            case nameof(PreviewPaneViewModel.Size) when preview.IsOpen:
                if (preview.IsBottom && this.WorkArea.RowDefinitions.Count == 3)
                    this.WorkArea.RowDefinitions[2].Height = new GridLength(preview.Size);
                else if (!preview.IsBottom && this.WorkArea.ColumnDefinitions.Count == 3)
                    this.WorkArea.ColumnDefinitions[2].Width = new GridLength(preview.Size);
                break;
        }
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        // the page can appear before it has its view model or window - whichever comes last attaches
        this.AttachDragDrop();
        if (this.ViewModel is { } vm)
        {
            vm.FocusCommandLineRequested -= this.OnFocusCommandLine;
            vm.FocusCommandLineRequested += this.OnFocusCommandLine;
            vm.PropertyChanged -= this.OnViewModelPropertyChanged;
            vm.PropertyChanged += this.OnViewModelPropertyChanged;
            vm.Preview.PropertyChanged -= this.OnPreviewPropertyChanged;
            vm.Preview.PropertyChanged += this.OnPreviewPropertyChanged;
            this.ArrangePanels(vm.StackPanels);
            this.ArrangePreview(vm.Preview);
        }
    }


    void OnRibbonSizeChanged(object? sender, EventArgs e) => this.FitRibbonRow();

    /// <summary>
    /// The chosen tab's command row with every name showing, if it fits the window; otherwise the small commands
    /// (RibbonCompactLabel) lose their names from the right, one at a time, until it does - they keep their icons,
    /// and their names stay in the tooltips.
    /// </summary>
    void FitRibbonRow()
    {
        // by the tab, not by which row shows - this runs as the tab changes, maybe before its row's binding has
        var key = "RibbonRow-" + this.ViewModel?.RibbonTab;
        var row = this.RibbonRows.Children.OfType<HorizontalStackLayout>().FirstOrDefault(r => r.ClassId == key);
        var room = this.RibbonRows.Width - this.RibbonRows.Padding.HorizontalThickness;
        if (row == null || room <= 0)
            return;

        var labels = row.Children
            .OfType<Border>()
            .Select(b => b.Content)
            .OfType<Grid>()
            .SelectMany(g => g.Children.OfType<HorizontalStackLayout>())
            .SelectMany(h => h.Children.OfType<Label>())
            .Where(l => l.ClassId == "RibbonCompactLabel")
            .ToList();

        foreach (var label in labels)
            label.IsVisible = true;

        var i = labels.Count - 1;
        while (i >= 0 && RowWidth(row, this.RibbonRows.Height) > room)
        {
            labels[i].IsVisible = false;
            i--;
        }
    }

    /// <summary>
    /// How wide a stack lays out its shown children - added up from them, as the row itself may not be showing yet
    /// (its tab has only just been chosen) and a hidden view measures empty.
    /// </summary>
    static double RowWidth(HorizontalStackLayout row, double height)
    {
        var shown = row.Children.OfType<View>().Where(v => v.IsVisible).ToList();
        var children = shown.Sum(v => ((IView)v).Measure(Double.PositiveInfinity, height).Width + v.Margin.HorizontalThickness);
        return children + row.Spacing * Math.Max(0, shown.Count - 1) + row.Padding.HorizontalThickness;
    }

    /// <summary>Opens the palette over the page with the keyboard in its field, or closes it and hands the keyboard back.</summary>
    void ShowPaletteLayer(bool show)
    {
        var root = (Grid)this.WorkArea.Parent;
        if (show)
        {
            if (!root.Children.Contains(this.PaletteLayer))
                root.Children.Add(this.PaletteLayer);
            this.Dispatcher.Dispatch(this.FocusPaletteEntry);
        }
        else
        {
            root.Children.Remove(this.PaletteLayer);
            this.ViewModel?.RequestCommandLineFocus();
        }
    }

    void FocusPaletteEntry() => this.PaletteEntry.Focus();

    void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.StackPanels) && this.ViewModel is { } vm)
            this.ArrangePanels(vm.StackPanels);
        else if (e.PropertyName == nameof(MainViewModel.PanelSplit))
            this.ApplyPanelSplit();
        else if (e.PropertyName == nameof(MainViewModel.ShowPalette) && this.ViewModel is { } palette)
            this.ShowPaletteLayer(palette.ShowPalette);
        else if (e.PropertyName == nameof(MainViewModel.SelectedPaletteItem) && this.ViewModel?.SelectedPaletteItem is { } selected && this.PaletteLayer.Parent != null)
            this.PaletteList.ScrollTo(selected, position: ScrollToPosition.MakeVisible, animate: false);
        else if (e.PropertyName is nameof(MainViewModel.RibbonTab) or nameof(MainViewModel.InGitRepo))
        {
            // a new tab, or the Git tab's commands coming and going with the repository
            // now, so the row lays out once at its fitted width, and again once its binding has shown it
            this.FitRibbonRow();
            this.Dispatcher.Dispatch(this.FitRibbonRow);
        }
        else if (e.PropertyName == nameof(MainViewModel.CommandOutput))
            this.Dispatcher.Dispatch(async () =>
            {
                // scroll so the last line shows - ScrollToAsync(0, Double.MaxValue) overshoots on AppKit and leaves the
                // pane looking empty
                try
                {
                    await Task.Yield();
                    var bottom = Math.Max(0, this.OutputLabel.Height - this.OutputScroll.Height + this.OutputScroll.Padding.VerticalThickness);
                    await this.OutputScroll.ScrollToAsync(0, bottom, false);
                }
                catch { }
            });
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        this.OnFocusCommandLine(this, EventArgs.Empty);
        this.AttachDragDrop();
    }

    // --- file drag and drop (where the head has it) ----------------------------------------------

    IDisposable? dragDrop;
    Window? dragDropWindow;

    void OnPageLoaded(object? sender, EventArgs e) => this.AttachDragDrop();

    void AttachDragDrop()
    {
        if (this.dragDrop != null || this.Window is not { } window || this.ViewModel is not { } vm)
            return;

        var platform = IPlatformApplication.Current?.Services.GetService<IFileDragDrop>();
        if (platform == null)
            return;

        var handler = new PanelDragDrop(platform, vm, this.LeftPanel, this.RightPanel);
#if DEBUG
        handler.Register();
#endif
        this.dragDrop = platform.Attach(window, handler);
        this.dragDropWindow = window;
        window.Destroying += this.OnWindowDestroying;
    }

    void OnWindowDestroying(object? sender, EventArgs e)
    {
        this.Loaded -= this.OnPageLoaded;
        if (this.dragDropWindow != null)
            this.dragDropWindow.Destroying -= this.OnWindowDestroying;
        this.dragDrop?.Dispose();
        this.dragDrop = null;
        this.dragDropWindow = null;
    }

    // TC keeps typing going to the command line; arrow/enter/F-keys are claimed by shortcuts first. Not while a name is
    // edited in place: taking the keyboard from its editor would end the edit (AppKit completes a field that loses it)
    void OnFocusCommandLine(object? sender, EventArgs e)
        => this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), () =>
        {
            if (this.ViewModel?.IsInlineEditing == true)
                return;

            this.CommandEntry.Focus();
            // put the caret at the end
            this.CommandEntry.CursorPosition = this.CommandEntry.Text?.Length ?? 0;
        });
}
