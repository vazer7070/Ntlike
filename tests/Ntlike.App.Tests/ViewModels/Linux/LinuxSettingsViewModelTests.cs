using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Tuning;
using Ntlike.Core.Linux.Settings;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page « Réglages » d'une image Linux.</summary>
public sealed class LinuxSettingsViewModelTests : IDisposable
{
    private readonly LinuxPageBench<LinuxSettingsViewModel> _bench = new();

    private LinuxSettingsViewModel Page => _bench.Page;

    private LinuxSettingOptions Settings => _bench.Preset.Linux.Settings;

    public void Dispose() => _bench.Dispose();

    [Fact]
    public void Ticking_a_setting_writes_it_and_unticking_removes_it()
    {
        var row = Row("privacy.crash-reports", "bureau.inconnu");
        _bench.AssertWritten(() => row.IsApplied = true);
        Assert.Equal([row.Id], Settings.Apply);
        Assert.True(row.IsApplied);

        _bench.AssertWritten(() => row.IsApplied = false);
        Assert.Empty(Settings.Apply);
    }

    [Fact]
    public void Entering_a_value_applies_the_setting()
    {
        var row = Row("security.password-length");
        _bench.AssertWritten(() => row.Text = " 12 ");
        Assert.Equal(["security.password-length=12"], Settings.Apply);
        Assert.True(row.IsApplied);
        Assert.Equal(" 12 ", row.Text);

        _bench.AssertWritten(() => row.Text = string.Empty);
        Assert.Equal(["security.password-length"], Settings.Apply);
    }

    [Fact]
    public void Choosing_a_value_keeps_the_place_of_the_setting()
    {
        var row = Page.Rows.First(r => r.HasChoices);
        Settings.Apply.AddRange(["premier", row.Id, "dernier"]);
        var other = row.Choices.First(c => c.Value != row.SelectedChoice?.Value);

        _bench.AssertWritten(() => row.SelectedChoice = other);

        Assert.Equal(["premier", $"{row.Id}={other.Value}", "dernier"], Settings.Apply);
        Assert.Equal(other, row.SelectedChoice);
        _bench.Session.IsDirty = false;
        row.SelectedChoice = null;
        Assert.False(_bench.Session.IsDirty);
    }

    /// <summary>Une valeur écrite à la main reste visible ; une stratégie se trouve par son nom.</summary>
    [Fact]
    public void A_value_outside_the_choices_is_shown_and_policies_are_searched_by_name()
    {
        const string address = "https://recherche.exemple/?q={searchTerms}";
        _bench.Session.Preset.Linux.Settings.Apply.Add("browsers.search-engine=" + address);
        _bench.Session.LoadPreset(_bench.Session.Preset, @"C:\Presets\postes.ntlike.json");
        Page.SearchText = "DefaultSearchProviderSearchURL";

        Assert.Equal(["browsers.search-engine", "browsers.search-other"], Page.Rows.Select(r => r.Id));
        Assert.Equal((address, address), (Page.Rows[0].SelectedChoice?.Value, Page.Rows[0].Choices[^1].Label));
        _bench.AssertWritten(() => Page.Rows[0].SelectedChoice = Page.Rows[0].Choices[0]);
        Assert.DoesNotContain(Page.Rows[0].Choices, c => c.Value == address);
    }

    [Fact]
    public void The_state_in_the_image_is_shown() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();

        Assert.True(Page.HasImage);
        Assert.Equal("Déjà appliqué", Page.Rows.First(r => r.Image.State == LinuxSettingState.Applied && r.Entry?.Input is null).ImageLabel);
        Assert.All(Page.Rows, r => Assert.True(r.IsRelevant));
        var relevant = Page.Rows.Count;
        Page.Filter = LinuxSettingFilter.All;
        Assert.Equal(LinuxSettingCatalog.Default.Settings.Count, Page.Rows.Count);
        Assert.True(relevant < Page.Rows.Count);
    });

    [Fact]
    public void Settings_of_other_distributions_are_hidden() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync(LinuxSamples.AlmaLinux());
        Assert.DoesNotContain(Page.Rows, r => r.Entry!.Families.Count > 0 && !r.Entry.Concerns(["rhel"]) && r.Entry.Families.All(f => f is "ubuntu"));

        // Une recherche les montre quand même.
        var hidden = LinuxSettingCatalog.Default.Settings.First(s => Page.Rows.All(r => r.Id != s.Id));
        Page.SearchText = hidden.Id;
        Assert.Contains(Page.Rows, r => r.Id == hidden.Id);
    });

    [Fact]
    public void An_unreadable_image_leaves_the_catalogue_usable() => UiThread.Run(async () =>
    {
        using var bench = new LinuxPageBench<LinuxSettingsViewModel>(_ => throw new IOException("squashfs abîmé"));
        await bench.OpenImageAsync();

        Assert.Contains("squashfs abîmé", bench.Page.Reading.Error, StringComparison.Ordinal);
        Assert.False(bench.Page.HasImage);
        Assert.NotEmpty(bench.Page.Rows);
        bench.AssertWritten(() => bench.Page.Rows[0].IsApplied = true);
    });

    [Fact]
    public void Leaving_the_page_stops_the_reading_and_coming_back_starts_it_again() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        _bench.Page.OnDeactivated();
        _bench.Session.LinuxImage = LinuxSamples.AlmaLinux();
        Assert.False(Page.Reading.IsBusy);
        var opened = _bench.Reader.Opened.Count;

        await Page.OnActivatedAsync();
        await _bench.SettleAsync();
        Assert.Equal(opened + 1, _bench.Reader.Opened.Count);
    });

    [Fact]
    public void Commands_change_the_selection()
    {
        Page.Selection = [.. Page.Rows.Take(3)];
        _bench.AssertWritten(() => Page.ApplyCommand.Execute(null));
        Assert.Equal(3, Settings.Apply.Count);
        Assert.EndsWith("3 choisis", Page.Summary, StringComparison.Ordinal);
        Page.Filter = LinuxSettingFilter.Modified;
        Assert.Equal(3, Page.Rows.Count);

        Page.Selection = [.. Page.Rows];
        Page.ToggleSelectionCommand.Execute(null);
        Assert.Empty(Settings.Apply);
        Page.ToggleSelectionCommand.Execute(null);
        Assert.Equal(3, Settings.Apply.Count);
        Page.ResetCommand.Execute(null);
        Assert.Empty(Settings.Apply);
    }

    [Fact]
    public void Recommended_settings_are_added_without_changing_the_others()
    {
        var recommended = LinuxSettingCatalog.Default.Settings.Where(s => s.Recommended).Select(s => s.Id).ToList();
        Settings.Apply.Add("security.password-length=14");

        _bench.AssertWritten(() => Page.RecommendedCommand.Execute(null));

        Assert.Contains("security.password-length=14", Settings.Apply);
        Assert.All(recommended, id => Assert.Contains(Settings.Apply, a => LinuxSettingChoiceText.Parse(a).Id == id));
    }

    [Fact]
    public void Unknown_settings_stay_visible_and_can_be_removed()
    {
        _bench.Load(p => p.Linux.Settings.Apply.Add("ancien.reglage=3"));

        var row = Page.Rows[0];
        Assert.Equal(("ancien.reglage", "Hors catalogue", true), (row.Id, row.Category, row.IsApplied));
        Assert.NotNull(row.Warning);
        Page.SelectedRow = row;
        Assert.Empty(Page.Details!.Effects);

        row.IsApplied = false;
        Assert.Empty(Settings.Apply);
        Assert.DoesNotContain(Page.Rows, r => r.Id == "ancien.reglage");
    }

    [Fact]
    public void A_wrong_value_is_shown_on_its_row() => UiThread.Run(async () =>
    {
        Row("security.password-length").Text = "beaucoup";
        await _bench.SettleAsync();
        Assert.NotNull(Row("security.password-length").Warning);

        Row("security.password-length").Text = "12";
        await _bench.SettleAsync();
        Assert.Null(Row("security.password-length").Warning);
    });

    [Fact]
    public void The_details_show_what_is_written()
    {
        foreach (var row in Page.Rows)
        {
            Page.SelectedRow = row;
            Assert.NotEmpty(Page.Details!.Effects);
            Assert.All(Page.Details.Effects, e => Assert.False(string.IsNullOrWhiteSpace(e.Target) || string.IsNullOrWhiteSpace(e.Text), row.Id));
        }

        var length = Row("security.password-length");
        length.Text = "17";
        Page.SelectedRow = length;
        Assert.Contains(Page.Details!.Effects, e => e.Text.Contains("17", StringComparison.Ordinal));
    }

    [Fact]
    public void A_setting_can_become_free_values()
    {
        var row = Page.Rows.First(r => r.Entry!.Input is null && LinuxSettingPreview.TryExpand(r.Entry, null, [], out var e) && e.Values.Count > 0);
        row.IsApplied = true;
        Page.SelectedRow = row;
        Assert.True(Page.Details!.CanExpand);

        _bench.AssertWritten(() => Page.ExpandCommand.Execute(null));

        Assert.Empty(Settings.Apply);
        Assert.False(row.IsApplied);
        Assert.NotEmpty(Settings.Values);
        Assert.Equal(1, Page.SelectedTab);
        Assert.Same(Settings.Values[0], Page.Values.Selected?.Model);
    }

    [Fact]
    public void Every_field_of_a_value_is_written_in_the_preset() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        _bench.AssertWritten(() => Page.Values.Actions[0].Command.Execute(null));
        var row = Assert.IsType<LinuxConfigValueViewModel>(Page.Values.Selected);
        _bench.AssertWritten(() => row.File.Text = "/etc/systemd/logind.conf");
        _bench.AssertWritten(() => row.ConfigSection.Text = "Login");
        _bench.AssertWritten(() => row.Key.Text = "KillUserProcesses");
        _bench.AssertWritten(() => row.Value.Text = "yes");
        _bench.AssertWritten(() => row.Separator = " = ");
        await _bench.SettleAsync();

        var value = Settings.Values.Single();
        Assert.Equal(("/etc/systemd/logind.conf", "Login", "KillUserProcesses", "yes", " = "), (value.File, value.Section, value.Key, value.Value, value.Separator));
        Assert.Equal("Dans l'image : no", row.CurrentText);

        _bench.AssertWritten(() => row.IsRemoval = true);
        Assert.Null(value.Value);
        Assert.False(row.Value.IsVisible);
        _bench.AssertWritten(() => row.IsRemoval = false);
        Assert.Equal("yes", value.Value);

        // La valeur suivante commence dans le même fichier.
        Page.Values.Actions[0].Command.Execute(null);
        Assert.Equal(("/etc/systemd/logind.conf", "Login", " = "), (Settings.Values[1].File, Settings.Values[1].Section, Settings.Values[1].Separator));
    });

    [Fact]
    public void An_unusual_separator_is_kept()
    {
        _bench.Load(p => p.Linux.Settings.Values.Add(new() { File = "/etc/x", Key = "a", Value = "b", Separator = " := " }));

        var row = (LinuxConfigValueViewModel)Page.Values.Rows[0];
        Assert.Contains(row.Separators, s => s.Value == " := ");
        Assert.Equal(" := ", row.Separator);
    }

    [Fact]
    public void Kernel_variables_limits_and_temporary_files_are_written()
    {
        _bench.AssertWritten(() => Page.Sysctl.AddTemplateCommand.Execute(Page.Sysctl.Templates[0]));
        var sysctl = (LinuxSysctlViewModel)Page.Sysctl.Selected!;
        _bench.AssertWritten(() => sysctl.Parameter.Text = "vm.swappiness");
        _bench.AssertWritten(() => sysctl.Value.Text = "10");
        _bench.AssertWritten(() => Page.Variables.Actions[0].Command.Execute(null));
        var variable = (LinuxVariableViewModel)Page.Variables.Selected!;
        _bench.AssertWritten(() => variable.VariableName.Text = "EDITOR");
        _bench.AssertWritten(() => variable.Value.Text = "vim");
        _bench.AssertWritten(() => Page.Limits.Actions[0].Command.Execute(null));
        var limit = (LinuxLimitViewModel)Page.Limits.Selected!;
        _bench.AssertWritten(() => limit.Domain.Text = "@support");
        _bench.AssertWritten(() => limit.Resource.Field.Text = "nproc");
        _bench.AssertWritten(() => limit.Value.Text = "4096");
        _bench.AssertWritten(() => limit.Limit = LinuxLimitKind.Hard);
        _bench.AssertWritten(() => Page.TemporaryFiles.Text = "d /srv/a 1777 root root 7d\nR /tmp/b");

        Assert.Equal(("vm.swappiness", "10"), (Settings.Sysctl.Single().Name, Settings.Sysctl.Single().Value));
        Assert.Equal(("EDITOR", "vim"), (Settings.Environment.Single().Name, Settings.Environment.Single().Value));
        var written = Settings.Limits.Single();
        Assert.Equal(("@support", "nproc", "4096", LinuxLimitKind.Hard), (written.Domain, written.Item, written.Value, written.Kind));
        Assert.Equal(["d /srv/a 1777 root root 7d", "R /tmp/b"], Settings.TemporaryFiles);
        Assert.Equal("Fichiers temporaires (2)", Page.TemporaryFilesHeader);
    }

    [Fact]
    public void Another_preset_replaces_every_choice()
    {
        Row("security.password-length").Text = "12";

        _bench.Load(p => p.Linux.Settings.Sysctl.Add(new() { Name = "vm.swappiness", Value = "1" }));

        Assert.Equal((false, string.Empty), (Row("security.password-length").IsApplied, Row("security.password-length").Text));
        Assert.Single(Page.Sysctl.Rows);
        Assert.False(_bench.Session.IsDirty);
    }

    private LinuxSettingRow Row(params string[] ids) => Page.Rows.FirstOrDefault(r => ids.Contains(r.Id)) ?? Page.Rows.First(r => r.Entry is { Input: null });
}
