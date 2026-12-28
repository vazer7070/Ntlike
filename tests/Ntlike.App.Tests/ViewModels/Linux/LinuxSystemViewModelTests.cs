using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page « Système » d'une image Linux.</summary>
public sealed class LinuxSystemViewModelTests : IDisposable
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIHk0dGVzdGNsZWVkZXRlc3RudGxpa2UwMDAwMDAwMDAw technicien@contoso";

    private readonly LinuxPageBench<LinuxSystemViewModel> _bench = new();

    private LinuxSystemViewModel Page => _bench.Page;

    private LinuxIdentityOptions Identity => _bench.Preset.Linux.Identity;

    public void Dispose() => _bench.Dispose();

    [Fact]
    public void Every_general_field_is_written_in_the_preset()
    {
        _bench.AssertWritten(() => Page.HostName.Text = "pc-");
        _bench.AssertWritten(() => Page.AddTokenCommand.Execute("{SERIAL:8}"));
        _bench.AssertWritten(() => Page.Language.Field.Text = "fr_FR.UTF-8");
        _bench.AssertWritten(() => Page.Locales.Text = "en_US.UTF-8, de_DE.UTF-8");
        _bench.AssertWritten(() => Page.LanguagePacks = false);
        _bench.AssertWritten(() => Page.Keyboard.Field.Text = "fr,us");
        _bench.AssertWritten(() => Page.KeyboardVariant.Field.Text = "oss,");
        _bench.AssertWritten(() => Page.KeyboardOptions.Field.Text = "ctrl:nocaps");
        _bench.AssertWritten(() => Page.TimeZone.Field.Text = "Europe/Paris");
        _bench.AssertWritten(() => Page.TimeServers.Text = "ntp1.contoso.com ntp2.contoso.com");

        Assert.Equal("pc-{SERIAL:8}", Identity.HostName);
        Assert.Equal("fr_FR.UTF-8", Identity.Language);
        Assert.Equal(["en_US.UTF-8", "de_DE.UTF-8"], Identity.Locales);
        Assert.False(Identity.LanguagePacks);
        Assert.Equal(("fr,us", "oss,", "ctrl:nocaps"), (Identity.KeyboardLayout, Identity.KeyboardVariant, Identity.KeyboardOptions));
        Assert.Equal("Europe/Paris", Identity.TimeZone);
        Assert.Equal(["ntp1.contoso.com", "ntp2.contoso.com"], Identity.TimeServers);
    }

    [Fact]
    public void Every_field_of_an_account_is_written_in_the_preset()
    {
        _bench.AssertWritten(() => Page.Accounts.Actions[0].Command.Execute(null));
        var row = Assert.IsType<LinuxAccountViewModel>(Page.Accounts.Selected);
        _bench.AssertWritten(() => row.AccountName.Text = "technicien");
        _bench.AssertWritten(() => row.FullName.Text = "Technicien Contoso");
        _bench.AssertWritten(() => row.Password.Text = "Motdepasse!2");
        _bench.AssertWritten(() => row.PasswordlessSudo = true);
        _bench.AssertWritten(() => row.ChangePassword = true);
        _bench.AssertWritten(() => row.IsSystem = true);
        _bench.AssertWritten(() => row.Groups.Text = "docker, lpadmin");
        _bench.AssertWritten(() => row.SshKeys.Text = Key + "\r\n\r\n" + Key + "2");
        _bench.AssertWritten(() => row.Uid.Text = "1500");
        _bench.AssertWritten(() => row.Home.Text = "/srv/technicien");
        _bench.AssertWritten(() => row.Shell.Field.Text = "/usr/bin/zsh");
        _bench.AssertWritten(() => row.Picture.Text = "/usr/share/pixmaps/technicien.png");

        var account = Identity.Accounts.Single();
        Assert.Equal(("technicien", "Technicien Contoso", 1500, "/srv/technicien", "/usr/bin/zsh"), (account.Name, account.FullName, account.Uid, account.Home, account.Shell));
        Assert.Equal("/usr/share/pixmaps/technicien.png", account.Picture);
        Assert.True(account is { Administrator: true, PasswordlessSudo: true, ChangePassword: true, System: true });
        Assert.Equal(["docker", "lpadmin"], account.Groups);
        Assert.Equal([Key, Key + "2"], account.SshKeys);
        _bench.AssertWritten(() => row.Administrator = false);
        Assert.False(account.Administrator);
        Assert.Equal("Comptes (1)", Page.Accounts.Header);
    }

    [Fact]
    public void Only_the_first_account_added_is_an_administrator()
    {
        Page.Accounts.Actions[0].Command.Execute(null);
        Page.Accounts.Actions[0].Command.Execute(null);

        Assert.Equal([true, false], Identity.Accounts.Select(a => a.Administrator));
    }

    [Fact]
    public void Passwords_are_never_in_clear()
    {
        Page.Accounts.Add([new LinuxAccount { Name = "a" }]);
        ((LinuxAccountViewModel)Page.Accounts.Selected!).Password.Text = "Motdepasse!2";
        Page.RootPassword.Text = "Racine!2345";

        var json = PresetSerializer.Save(_bench.Preset);
        Assert.DoesNotContain("Motdepasse!2", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Racine!2345", json, StringComparison.Ordinal);
        Assert.Equal(SecretStorage.Protected, Identity.RootPassword?.Storage);
        _bench.Session.LoadPreset(_bench.Preset, null);
        Assert.Equal((string.Empty, true), (Page.RootPassword.Text, Page.RootPassword.IsStored));
    }

    [Fact]
    public void Groups_root_and_sudo_are_written_in_the_preset()
    {
        _bench.AssertWritten(() => Page.Groups.Actions[0].Command.Execute(null));
        var row = Assert.IsType<LinuxGroupViewModel>(Page.Groups.Selected);
        _bench.AssertWritten(() => row.GroupName.Text = "support");
        _bench.AssertWritten(() => row.Members.Text = "technicien; jean");
        _bench.AssertWritten(() => row.Gid.Text = "2000");
        _bench.AssertWritten(() => Page.RootState = Page.RootStates.Single(s => s.Value == false));
        _bench.AssertWritten(() => Page.RootSshKeys.Text = Key);
        _bench.AssertWritten(() => Page.SudoRules.Text = "Defaults insults\n%support ALL=(ALL) NOPASSWD: /usr/bin/apt");

        var group = Identity.Groups.Single();
        Assert.Equal(("support", 2000), (group.Name, group.Gid));
        Assert.Equal(["technicien", "jean"], group.Members);
        Assert.False(Identity.LockRoot);
        Assert.Equal([Key], Identity.RootSshKeys);
        Assert.Equal(["Defaults insults", "%support ALL=(ALL) NOPASSWD: /usr/bin/apt"], Identity.SudoRules);

        _bench.AssertWritten(() => Page.RootState = Page.RootStates[0]);
        Assert.Null(Identity.LockRoot);
    }

    [Fact]
    public void The_accounts_and_groups_of_the_image_can_be_removed() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();

        Assert.Equal(["ubuntu", "daemon", "games", "nobody", "root", "www-data"], Page.RemovedAccounts.Rows.Select(r => r.Name));
        Assert.Equal("1000, /home/ubuntu", Page.RemovedAccounts.Rows[0].Detail);
        Assert.Equal("4, syslog, ubuntu", Page.RemovedGroups.Rows.Single(r => r.Name == "adm").Detail);

        _bench.AssertWritten(() => Page.RemovedAccounts.Rows[0].IsRemoved = true);
        _bench.AssertWritten(() => Page.RemovedAccounts.Rows.Single(r => r.Name == "root").IsRemoved = true);
        _bench.AssertWritten(() => Page.RemovedGroups.Rows.Single(r => r.Name == "lxd").IsRemoved = true);
        Assert.Equal(["ubuntu", "root"], Identity.RemoveAccounts);
        Assert.Equal(["lxd"], Identity.RemoveGroups);
        Assert.Equal("Retraits (3)", Page.RemovalsHeader);
        await _bench.SettleAsync();
        Assert.Equal(IssueSeverity.Warning, Page.RemovedAccounts.Issue.Issue?.Severity);

        _bench.AssertWritten(() => Page.RemovedAccounts.Rows[0].IsRemoved = false);
        Assert.Equal(["root"], Identity.RemoveAccounts);
    });

    [Fact]
    public void Any_name_can_be_removed_even_without_an_image() => UiThread.Run(async () =>
    {
        var removals = Page.RemovedAccounts;
        Assert.Empty(removals.Rows);
        Assert.False(removals.AddCommand.CanExecute(null));

        removals.SearchText = "invité, pi";
        _bench.AssertWritten(() => removals.AddCommand.Execute(null));
        Assert.Equal(["invité", "pi"], Identity.RemoveAccounts);
        Assert.Equal(string.Empty, removals.SearchText);
        Assert.All(removals.Rows, r => Assert.True(r.IsRemoved));

        removals.SearchText = "pi";
        Assert.Equal("pi", Assert.Single(removals.Rows).Name);
        Assert.False(removals.AddCommand.CanExecute(null));

        // Les noms absents de l'image restent visibles.
        await _bench.OpenImageAsync();
        removals.SearchText = string.Empty;
        Assert.Contains(removals.Rows, r => r is { Name: "pi", IsRemoved: true });
    });

    [Fact]
    public void Problems_are_shown_on_the_fields() => UiThread.Run(async () =>
    {
        _bench.Load(p =>
        {
            p.Linux.Identity.HostName = "poste_de_travail";
            p.Linux.Identity.SudoRules.AddRange(["Defaults insults", "support tout"]);
            p.Linux.Identity.Accounts.Add(new LinuxAccount { Name = "Jean Dupont" });
        });
        await _bench.Page.OnActivatedAsync();
        await _bench.SettleAsync();

        Assert.Equal(IssueSeverity.Error, Page.HostName.Issue?.Severity);
        Assert.Equal(IssueSeverity.Warning, Page.SudoRules.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, ((LinuxAccountViewModel)Page.Accounts.Rows[0]).AccountName.Issue?.Severity);

        Page.HostName.Text = "poste";
        await _bench.SettleAsync();
        Assert.Null(Page.HostName.Issue);
    });

    [Fact]
    public void Another_preset_replaces_every_value()
    {
        Page.HostName.Text = "ancien";
        Page.Accounts.Add([new LinuxAccount { Name = "ancien" }]);

        _bench.Load(p => (p.Linux.Identity.HostName, p.Linux.Identity.LockRoot, p.Linux.Identity.LanguagePacks) = ("nouveau", true, false));

        Assert.Equal("nouveau", Page.HostName.Text);
        Assert.Empty(Page.Accounts.Rows);
        Assert.Equal("Verrouillé", Page.RootState.Label);
        Assert.False(Page.LanguagePacks);
        Assert.False(_bench.Session.IsDirty);
    }

    [Theory]
    [InlineData("fr-FR", "fr_FR.UTF-8")]
    [InlineData("fr", "fr_FR.UTF-8")]
    [InlineData("fr_CH", "fr_CH.UTF-8")]
    [InlineData("fr_FR.UTF-8", null)]
    [InlineData("français", null)]
    public void A_windows_language_is_turned_into_a_linux_one(string typed, string? expected) => Assert.Equal(expected, LinuxChoices.SuggestLanguage(typed)?.Value);

    [Theory]
    [InlineData("Paris", "Europe/Paris")]
    [InlineData("Bruxelles", "Europe/Brussels")]
    [InlineData("nouméa", "Pacific/Noumea")]
    [InlineData("New Delhi", "Asia/Kolkata")]
    [InlineData("los angeles", "America/Los_Angeles")]
    [InlineData("Europe/Paris", null)]
    [InlineData("nulle part", null)]
    public void A_city_gives_its_time_zone(string typed, string? expected) => Assert.Equal(expected, LinuxChoices.SuggestTimeZone(typed)?.Value);

    [Fact]
    public void Variants_follow_the_keyboard()
    {
        Page.KeyboardVariant.Field.Text = "personnelle";
        Page.Keyboard.Field.Text = "ch";
        Assert.Equal(["fr"], Page.KeyboardVariant.Choices.Select(c => c.Value));
        Page.Keyboard.Field.Text = "fr,us";
        Assert.Contains("oss,", Page.KeyboardVariant.Choices.Select(c => c.Value));
        Assert.DoesNotContain("intl,", Page.KeyboardVariant.Choices.Select(c => c.Value));
        Page.Keyboard.Field.Text = "xx";
        Assert.Equal(LinuxChoices.KeyboardVariants, Page.KeyboardVariant.Choices);

        // La saisie libre reste, même quand la liste vide le champ en changeant.
        Assert.Equal("personnelle", Identity.KeyboardVariant);
        Page.KeyboardVariant.PropertyChanged += (_, e) => Page.KeyboardVariant.Field.Text = e.PropertyName == "Choices" ? string.Empty : Page.KeyboardVariant.Field.Text;
        Page.Keyboard.Field.Text = "de";
        Assert.Equal(("personnelle", "personnelle"), (Identity.KeyboardVariant, Page.KeyboardVariant.Field.Text));
    }

    [Fact]
    public void Suggestions_are_valid_and_unique()
    {
        foreach (var choices in new[] { LinuxChoices.Languages, LinuxChoices.Keyboards, LinuxChoices.KeyboardVariants, LinuxChoices.KeyboardOptions, LinuxTimeZones.All })
        {
            Assert.Equal(choices.Count, choices.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count());
        }

        // Noms que Debian et Ubuntu ne fournissent plus sans « tzdata-legacy ».
        Assert.Empty(LinuxTimeZones.All.Select(z => z.Value).Intersect(["Asia/Calcutta", "Europe/Kiev", "America/Godthab", "Asia/Rangoon", "Asia/Katmandu"]));
        Assert.Contains(LinuxChoices.Languages, l => l.Value == "fr_FR.UTF-8");
        Assert.DoesNotContain(LinuxChoices.Languages, l => l.Value.StartsWith("fr_MA", StringComparison.Ordinal));
        Assert.Equal("Français, Américain", LinuxChoices.DescribeKeyboard("fr, us"));
        Assert.Null(LinuxChoices.DescribeKeyboard("fr,xx"));
    }
}
