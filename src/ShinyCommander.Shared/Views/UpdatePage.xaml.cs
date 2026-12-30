using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using Shiny.Maui.Controls.Markdown;

namespace ShinyCommander.Views;

/// <summary>
/// "A new version is available": a header with the app's icon, the new version and its title, the notes of every
/// release since the one running, and Install and Later. Shown in a window of its own when a check finds a release,
/// and from Settings.
/// </summary>
/// <remarks>
/// <para>
/// Where the app can't install its own updates (Windows, Linux) the button is Download: it opens the release's
/// installer in the browser and closes the window.
/// </para>
/// <para>
/// "Don't show again" skips this release only, and takes effect however the window closes (Later, Install failing,
/// the close button).
/// </para>
/// </remarks>
public partial class UpdatePage : ContentPage
{
    /// <summary>The footer with the progress bar and the status line over the buttons.</summary>
    const double InstallingFooterHeight = 120;

    readonly UpdateService updates;
    readonly AppRelease release;

    public UpdatePage(UpdateService updates, AppRelease release)
    {
        this.updates = updates;
        this.release = release;
        this.InitializeComponent();

        this.Icon.Source = ImageSource.FromStream(() => typeof(UpdatePage).Assembly.GetManifestResourceStream("ShinyCommander.AppIcon.png")!);
        this.AvailableLabel.Text = L.Update_Available.ToUpper(CultureInfo.CurrentCulture);
        this.TitleLabel.Text = $"ShinyCommander {ShortVersion(release.Version)}";
        this.HeadlineLabel.Text = release.Headline;
        this.HeadlineLabel.IsVisible = release.Headline.Length > 0;
        this.NewVersionLabel.Text = release.DisplayVersion;
        this.YouHaveLabel.Text = L.Update_YouHaveFormat(updates.CurrentVersion);
        this.ReleasedLabel.Text = L.Update_ReleasedFormat(release.PublishedAt.LocalDateTime.ToString("D"));
        if (!updates.InstallsInPlace)
            this.InstallButton.Text = L.Update_Download;

        var missed = release.Missed.Count > 0
            ? release.Missed
            : [new ReleaseNotes(release.Version, release.Headline, release.Notes, release.PublishedAt)];
        var caption = missed.Count > 1 ? L.Update_WhatsNewSinceFormat(updates.CurrentVersion) : L.Update_WhatsNew;
        this.WhatsNewLabel.Text = caption.ToUpper(CultureInfo.CurrentCulture);
        foreach (var notes in missed)
            this.NotesStack.Children.Add(this.NotesCard(notes, missed.Count > 1));
    }

    /// <summary>One release's notes in a card - under its version and title when there are several.</summary>
    Border NotesCard(ReleaseNotes notes, bool withHeading)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        if (withHeading)
        {
            var current = notes.Version == this.release.Version;
            var heading = new HorizontalStackLayout { Spacing = 8, Children = { Pill(notes.Version, current) } };
            if (notes.Headline.Length > 0)
                heading.Children.Add(new Label { Text = notes.Headline, FontSize = 14, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
            body.Children.Add(heading);
        }

        var markdown = new MarkdownView
        {
            Markdown = notes.Notes.Length > 0 ? notes.Notes : $"_{L.Update_NoNotes}_",
            IsScrollEnabled = false
        };
        markdown.SetAppTheme(MarkdownView.ThemeProperty, Resource("MarkdownLight"), Resource("MarkdownDark"));
        body.Children.Add(markdown);

        var card = new Border { Padding = new Thickness(18, 14), Content = body };
        card.Style = (Style)Resource("Card");
        return card;
    }

    /// <summary>A version in a pill: the accent for the release being offered, quieter for the ones before it.</summary>
    Border Pill(string text, bool current)
    {
        var label = new Label { Text = text, Style = (Style)this.Resources["PillText"] };
        var pill = new Border { Style = (Style)this.Resources["Pill"], Content = label };
        if (current)
        {
            pill.BackgroundColor = (Color)Resource("Accent");
            label.TextColor = Colors.White;
        }
        else
        {
            pill.SetAppTheme(BackgroundColorProperty, Resource("HeaderLight"), Resource("HeaderDark"));
            label.SetAppTheme(Label.TextColorProperty, Resource("TextLight"), Resource("TextDark"));
        }
        return pill;
    }

    static object Resource(string key) => Application.Current!.Resources[key];

    /// <summary>"1.2" for 1.2.0, the whole version otherwise: the big title reads like the release, not the tag.</summary>
    static string ShortVersion(string version) => version.EndsWith(".0", StringComparison.Ordinal) && version.Count(c => c == '.') == 2 ? version[..^2] : version;

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (this.DontShow.IsChecked)
            this.updates.Skip(this.release);
    }

    void OnGitHubTapped(object? sender, TappedEventArgs e) => _ = Launcher.OpenAsync(this.release.Page);

    void OnDontShowTapped(object? sender, TappedEventArgs e) => this.DontShow.IsChecked = !this.DontShow.IsChecked;

    void OnLaterClicked(object? sender, EventArgs e) => this.Close();

    async void OnInstallClicked(object? sender, EventArgs e)
    {
        if (!this.updates.InstallsInPlace)
        {
            await this.DownloadAsync();
            return;
        }

        this.InstallButton.IsEnabled = this.LaterButton.IsEnabled = false;
        this.FooterRow.Height = new GridLength(InstallingFooterHeight);
        this.Progress.Value = 0;
        this.Progress.IsVisible = true;
        this.Status.ClearValue(Label.TextColorProperty);
        this.Status.Text = L.Update_Downloading;
        this.Status.IsVisible = true;
        try
        {
            await this.updates.InstallAsync(new Progress<double>(p =>
            {
                this.Progress.Value = p;
                if (p >= 1)
                    this.Status.Text = L.Update_Installing;
            }));
            // installed: the app is quitting to come back as the new version
        }
        catch (Exception ex)
        {
            this.Progress.IsVisible = false;
            this.Status.TextColor = Colors.IndianRed;
            this.Status.Text = L.Update_InstallFailedFormat(ex.Message);
            this.InstallButton.IsEnabled = this.LaterButton.IsEnabled = true;
        }
    }

    /// <summary>Opens the installer in the browser and closes; the user runs it from there.</summary>
    async Task DownloadAsync()
    {
        try
        {
            await this.updates.InstallAsync(new Progress<double>());
            this.Close();
        }
        catch (Exception ex)
        {
            this.Status.TextColor = Colors.IndianRed;
            this.Status.Text = L.Update_InstallFailedFormat(ex.Message);
            this.FooterRow.Height = new GridLength(InstallingFooterHeight);
            this.Status.IsVisible = true;
        }
    }

    void Close()
    {
        if (this.Window is { } window)
            Application.Current?.CloseWindow(window);
    }
}
