using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxDesktopViewModelTests
{
    [Fact]
    public void The_image_proposes_its_environments_sessions_themes_and_accounts() => UiThread.Run(async () =>
    {
        var preset = LinuxSystemSample.Preset();
        preset.Linux.Identity.Accounts.Add(new LinuxAccount { Name = "alice" });
        using var bench = new LinuxBench(preset);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();

        Assert.Equal("Dans l'image", page.Environment.Choices.Single(c => c.Value == "gnome").Description);
        Assert.Null(page.Environment.Choices.Single(c => c.Value == "kde").Description);
        Assert.Equal(["ubuntu", "ubuntu-xorg"], page.DefaultSession.Choices.Select(c => c.Value));
        Assert.Contains(page.Theme.Choices, c => c.Value == "Yaru-dark");
        Assert.DoesNotContain(page.IconTheme.Choices, c => c.Value == "DMZ-White");
        Assert.Equal(["alice"], page.AutoLogin.Choices.Select(c => c.Value));
        Assert.False(bench.TakeDirty());

        page.Environment.Field.Text = "kde";
        page.RemoveEnvironments.Add(["gnome", "kde"]);
        page.DefaultSession.Field.Text = "plasma";
        page.AutoLogin.Field.Text = "alice";
        page.SkipWelcome.IsChecked = true;
        page.Theme.Field.Text = "a/b";
        page.IconTheme.Field.Text = "Papirus";
        page.Appearance = 2;
        await page.Inspection;

        var desktop = bench.Linux.Desktop;
        Assert.Equal(("kde", "plasma", "alice", "Papirus", true, true), (desktop.Environment, desktop.Session, desktop.AutoLogin, desktop.IconTheme, desktop.Dark, desktop.SkipWelcome));
        Assert.Equal(IssueSeverity.Warning, page.RemoveEnvironments.Rows[1].Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, page.Theme.Field.Issue?.Severity);
        Assert.True(bench.TakeDirty());
        page.Appearance = 0;
        Assert.Null(desktop.Dark);
    });

    [Fact]
    public void Pictures_come_from_the_computer_or_from_the_image() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        bench.Inputs.AddBytes(@"C:\Presets\fond.bmp", [0x42, 0x4D, .. new byte[12], 40, 0, 0, 0, 0, 5, 0, 0, 0xD0, 2, 0, 0, 1, 0, 24, 0]);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        Assert.Equal("Image actuelle", page.Wallpaper.Caption);
        Assert.True(page.Wallpaper.HasPreview);
        Assert.False(page.Wallpaper.ClearCommand.CanExecute(null));
        Assert.False(page.LoginScreen.HasPreview);

        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\fond.bmp");
        page.Wallpaper.File.Field.ActionCommand!.Execute(null);
        await page.Inspection;
        Assert.Equal(@"{preset}\fond.bmp", bench.Linux.Desktop.Wallpaper);
        Assert.Equal("1280 × 720", page.Wallpaper.Caption);
        Assert.Null(page.Wallpaper.File.Field.Issue);

        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\fond.bmp");
        page.UserPicture.File.Field.ActionCommand!.Execute(null);
        await page.Inspection;
        Assert.Equal((@"{preset}\fond.bmp", "1280 × 720"), (bench.Linux.Desktop.UserPicture, page.UserPicture.Caption));

        Assert.Equal(2, page.LoginScreen.File.Choices.Count);
        page.LoginScreen.File.Field.Text = page.LoginScreen.File.Choices[0].Value;
        page.LockScreen.File.Field.Text = "/usr/share/backgrounds/absente.png";
        await page.Inspection;
        Assert.True(page.LoginScreen.HasPreview);
        Assert.Null(page.LoginScreen.File.Field.Issue);
        Assert.Equal("Absente de l'image", page.LockScreen.Caption);

        page.Wallpaper.File.Field.Text = @"D:\absent.png";
        await page.Inspection;
        Assert.Equal("Fichier introuvable.", page.Wallpaper.File.Field.Issue?.Message);
        page.Wallpaper.ClearCommand.Execute(null);
        Assert.Null(bench.Linux.Desktop.Wallpaper);
    });

    [Fact]
    public void Pinned_applications_start_from_those_of_the_distribution() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        Assert.False(page.Favorites.IsVisible);
        page.ReplaceFavorites.IsChecked = true;
        Assert.Equal(["org.gnome.Nautilus.desktop", "firefox_firefox.desktop"], bench.Linux.Desktop.Favorites);
        Assert.True(page.Favorites.IsVisible);
        Assert.Equal("Fichiers", page.Favorites.Rows[0].Caption);

        page.Favorites.MoveDownCommand.Execute(page.Favorites.Rows[0]);
        page.Favorites.MoveDownCommand.Execute(page.Favorites.Rows[1]);
        page.Favorites.Text = "terminal";
        Assert.Equal("org.gnome.Ptyxis.desktop", Assert.Single(page.Favorites.Matches).Value);
        page.Favorites.AddCommand.Execute(null);
        Assert.Equal(["firefox_firefox.desktop", "org.gnome.Nautilus.desktop", "terminal"], bench.Linux.Desktop.Favorites);
        page.ReplaceFavorites.IsChecked = false;
        Assert.Null(bench.Linux.Desktop.Favorites);
        Assert.False(page.Favorites.IsVisible);
        Assert.Empty(page.Favorites.Rows);
    });

    [Fact]
    public void Every_property_of_the_lists_is_editable() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        page.DefaultApplications.Add([new LinuxDefaultApplication()]);
        LinuxFilesViewModelTests.Fill(page.DefaultApplications.Items[0], "application/pdf", "org.gnome.Papers");
        Assert.Equal("Papers", page.DefaultApplications.Items[0].Kind);
        Assert.Contains(((LinuxRowViewModel)page.DefaultApplications.Items[0]).Fields.OfType<RowSuggestion>().First().Choices, c => c.Value == "image/vnd.djvu");

        page.Shortcuts.Add([new LinuxShortcut()]);
        await page.Inspection;
        Assert.NotNull(page.Shortcuts.Items[0].Attention);
        LinuxFilesViewModelTests.Fill(page.Shortcuts.Items[0], "Intranet", "https://intranet", "applications-internet");
        LinuxFilesViewModelTests.Checks(page.Shortcuts.Items[0]);
        await page.Inspection;
        var shortcut = bench.Linux.Desktop.Shortcuts[0];
        Assert.Equal(("Intranet", "https://intranet", "applications-internet", false, false, true, true), (shortcut.Name, shortcut.Target, shortcut.Icon, shortcut.OnDesktop, shortcut.InMenu, shortcut.AtLogin, shortcut.Terminal));
        Assert.Null(page.Shortcuts.Items[0].Attention);
        ((LinuxRowViewModel)page.Shortcuts.Items[0]).Fields.OfType<RowCheck>().Single(c => c.Label == "À l'ouverture de session").IsChecked = false;
        await page.Inspection;
        Assert.Equal(IssueSeverity.Warning, page.Shortcuts.Items[0].Attention?.Severity);

        page.Fonts.Add([@"D:\polices"]);
        await page.Inspection;
        Assert.Equal([@"D:\polices"], bench.Linux.Desktop.Fonts);
        Assert.Equal("Fichier introuvable.", page.Fonts.Rows[0].Issue?.Message);

        page.Dconf.Add([new LinuxDconfValue()]);
        LinuxFilesViewModelTests.Fill(page.Dconf.Items[0], "/org/gnome/desktop/interface/clock-format", "'12h'");
        LinuxFilesViewModelTests.Checks(page.Dconf.Items[0]);
        var key = bench.Linux.Desktop.Dconf[0];
        Assert.Equal(("/org/gnome/desktop/interface/clock-format", "'12h'", true, true), (key.Key, key.Value, key.Locked, key.LoginScreen));
        Assert.Equal(["'24h'", "'12h'"], ((LinuxRowViewModel)page.Dconf.Items[0]).Fields.OfType<RowSuggestion>().Single().Choices.Select(c => c.Value));
    });

    [Fact]
    public void Programs_that_the_image_starts_can_be_stopped() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        Assert.Equal("Programmes lancés par l'image", page.AutostartHeader);
        var row = page.Autostart.Rows.Single(r => r.Name == "update-notifier.desktop");
        Assert.Equal("Notificateur de mises à jour", row.Detail);

        row.IsRemoved = true;
        page.Autostart.SearchText = "a/b";
        page.Autostart.AddCommand.Execute(null);
        await page.Inspection;
        Assert.Equal(["update-notifier.desktop", "a/b.desktop"], bench.Linux.Desktop.RemoveAutostart);
        Assert.Equal("Programmes lancés par l'image (2 arrêtés)", page.AutostartHeader);
        Assert.Equal(IssueSeverity.Error, page.Autostart.Issue.Issue?.Severity);
        Assert.True(bench.TakeDirty());

        // Un preset peut taire « .desktop ».
        bench.Linux.Desktop.RemoveAutostart = ["update-notifier"];
        page.Autostart.SearchText = "update-notifier";
        row = Assert.Single(page.Autostart.Rows);
        Assert.True(row.IsRemoved);
        Assert.False(page.Autostart.AddCommand.CanExecute(null));
        row.IsRemoved = false;
        Assert.Empty(bench.Linux.Desktop.RemoveAutostart);
    });

    [Fact]
    public void A_dconf_dump_is_imported() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        bench.Inputs.AddBytes(@"C:\Presets\tout.dconf", System.Text.Encoding.UTF8.GetBytes("[org/gnome/desktop/interface]\nclock-format='12h'\nclock-show-seconds=true\nillisible\n"))
            .AddBytes(@"C:\Presets\partie.dconf", System.Text.Encoding.UTF8.GetBytes("[interface]\ngtk-theme='Été'\nclock-show-seconds=false\n"))
            .AddBytes(@"C:\Presets\vide.dconf", []);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        bench.Linux.Desktop.Dconf.AddRange([new() { Key = "/org/gnome/desktop/interface/clock-format", Value = "'24h'", Locked = true }, new() { Key = "/org/gnome/desktop/interface/clock-format", Value = "'24h'", LoginScreen = true }]);

        await ImportAsync("tout");
        Assert.Equal(
            [("/org/gnome/desktop/interface/clock-format", "'12h'", true), ("/org/gnome/desktop/interface/clock-format", "'24h'", false), ("/org/gnome/desktop/interface/clock-show-seconds", "true", false)],
            bench.Linux.Desktop.Dconf.Select(d => (d.Key, d.Value, d.Locked)));
        Assert.Contains("illisible", Assert.Single(bench.Host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Equal(3, page.Dconf.Items.Count);
        Assert.True(bench.TakeDirty());

        // Le chemin proposé vient des clés de l'image.
        await ImportAsync("partie");
        Assert.Equal([("/org/gnome/desktop/interface/clock-show-seconds", "false"), ("/org/gnome/desktop/interface/gtk-theme", "'Été'")], bench.Linux.Desktop.Dconf.Skip(2).Select(d => (d.Key, d.Value)));

        await ImportAsync("vide");
        Assert.Equal("Aucune clé dans ce fichier.", bench.Host.Dialogs.Messages[^1].Message);
        Assert.Equal(4, bench.Linux.Desktop.Dconf.Count);

        Task ImportAsync(string name)
        {
            bench.Host.Dialogs.FilesToOpen.Enqueue($@"C:\Presets\{name}.dconf");
            return page.ImportDconfCommand.ExecuteAsync(null);
        }
    });

    [Fact]
    public void Keys_of_the_image_are_searched_and_added_once() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        Assert.False(page.Catalog.AddCommand.CanExecute(null));
        page.Catalog.Query = "clock SECONDS";
        var row = Assert.Single(page.Catalog.Rows);
        page.Catalog.Selection = [row];
        page.Catalog.AddCommand.Execute(null);
        Assert.Equal(("/org/gnome/desktop/interface/clock-show-seconds", "false"), (bench.Linux.Desktop.Dconf[0].Key, bench.Linux.Desktop.Dconf[0].Value));
        Assert.True(row.IsInPreset);
        Assert.Equal(5, page.SelectedTab);
        page.SelectedTab = 6;
        page.Catalog.AddCommand.Execute(null);
        Assert.Single(bench.Linux.Desktop.Dconf);
        Assert.Equal(5, page.SelectedTab);
    });

    [Fact]
    public void A_new_preset_is_shown_and_the_page_works_without_an_image() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(withImage: false);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        Assert.True(page.Catalog.IsEmpty);
        Assert.Equal(7, page.Environment.Choices.Count);
        page.ReplaceFavorites.IsChecked = true;
        Assert.Empty(bench.Linux.Desktop.Favorites!);

        var preset = LinuxSystemSample.Preset();
        preset.Linux.Desktop.Dark = false;
        preset.Linux.Desktop.Wallpaper = "/usr/share/backgrounds/a.png";
        preset.Linux.Desktop.Favorites = ["a.desktop"];
        bench.Session.LoadPreset(preset, @"C:\Presets\autre.ntlike.json");
        await page.Inspection;
        Assert.Equal(1, page.Appearance);
        Assert.Equal("/usr/share/backgrounds/a.png", page.Wallpaper.File.Field.Text);
        Assert.Equal("a.desktop", Assert.Single(page.Favorites.Rows).Value);
        Assert.False(bench.Session.IsDirty);
    });
}
