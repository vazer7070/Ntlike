using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Units;
using Ntlike.Core.Linux.Services;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page « Services » d'une image Linux.</summary>
public sealed class LinuxServicesViewModelTests : IDisposable
{
    private readonly LinuxPageBench<LinuxServicesViewModel> _bench = new();

    private LinuxServicesViewModel Page => _bench.Page;

    private LinuxServiceOptions Services => _bench.Preset.Linux.Services;

    public void Dispose() => _bench.Dispose();

    [Fact]
    public void The_units_of_the_image_and_their_state_are_shown() => UiThread.Run(async () =>
    {
        Assert.False(Page.HasImage);
        await _bench.OpenImageAsync();
        Page.Filter = LinuxUnitFilter.All;

        Assert.True(Page.HasImage);
        Assert.Equal("Activé", Row("cron.service").ImageLabel);
        Assert.Equal("Désactivé", Row("cups.service").ImageLabel);
        Assert.Equal("Bloqué", Row("apport.service").ImageLabel);
        Assert.Equal("À la demande", Row("systemd-tmpfiles-clean.timer").ImageLabel);
        Page.Filter = LinuxUnitFilter.Started;
        Assert.All(Page.Rows, r => Assert.True(r.IsStarted));

        Services.Enable.AddRange(["cron.service", "cups.service"]);
        _bench.Session.LoadPreset(_bench.Preset, null);
        await _bench.SettleAsync();
        Page.Filter = LinuxUnitFilter.Modified;
        Assert.Equal(["cron.service", "cups.service"], Page.Rows.Select(r => r.Unit).Order(StringComparer.Ordinal));
        Page.Filter = LinuxUnitFilter.Different;
        Assert.Equal("cups.service", Assert.Single(Page.Rows).Unit);
    });

    [Theory]
    [InlineData(LinuxUnitChoice.Enable)]
    [InlineData(LinuxUnitChoice.Disable)]
    [InlineData(LinuxUnitChoice.Mask)]
    [InlineData(LinuxUnitChoice.Unmask)]
    public void A_choice_goes_to_its_list_only(LinuxUnitChoice choice) => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        var row = Row("cron.service");
        Services.Disable.Add("cron");

        _bench.AssertWritten(() => row.SelectedChoice = LinuxUnitRow.AllChoices.Single(c => c.Value == (choice == LinuxUnitChoice.Disable ? LinuxUnitChoice.Mask : choice)));
        _bench.AssertWritten(() => row.SelectedChoice = LinuxUnitRow.AllChoices.Single(c => c.Value == (choice == LinuxUnitChoice.Disable ? choice : LinuxUnitChoice.None)));
        if (choice != LinuxUnitChoice.Disable)
        {
            Assert.Empty(LinuxUnitChoices.Names(Services));
            row.SelectedChoice = LinuxUnitRow.AllChoices.Single(c => c.Value == choice);
        }

        Assert.Equal(["cron.service"], LinuxUnitChoices.ListOf(Services, choice));
        Assert.Equal(["cron.service"], LinuxUnitChoices.Names(Services));
        Assert.Equal(choice, row.Choice);
        _bench.Session.IsDirty = false;
        row.SelectedChoice = null;
        Assert.False(_bench.Session.IsDirty);
    });

    [Fact]
    public void An_alias_or_a_short_name_designates_the_unit() => UiThread.Run(async () =>
    {
        _bench.Load(p => p.Linux.Services.Disable.AddRange(["cups", "dbus-org.freedesktop.timesync1.service"]));
        await _bench.OpenImageAsync();

        Assert.Equal(LinuxUnitChoice.Disable, Row("cups.service").Choice);
        Assert.Equal(LinuxUnitChoice.Disable, Row("systemd-timesyncd.service").Choice);
        Row("systemd-timesyncd.service").SelectedChoice = LinuxUnitRow.AllChoices[0];
        Assert.Equal(["cups"], Services.Disable);
    });

    [Fact]
    public void Changing_one_unit_of_a_pattern_keeps_the_others() => UiThread.Run(async () =>
    {
        _bench.Load(p => p.Linux.Services.Mask.Add("cups.*"));
        await _bench.OpenImageAsync();
        Assert.Equal("cups.*", Row("cups.socket").Pattern);

        Row("cups.path").SelectedChoice = LinuxUnitRow.AllChoices[0];

        Assert.Equal(["cups.service", "cups.socket"], Services.Mask.Order(StringComparer.Ordinal));
        Assert.Equal(LinuxUnitChoice.None, Row("cups.path").Choice);
        Assert.DoesNotContain(Page.Rows, r => r.Unit == "cups.*");
    });

    [Fact]
    public void What_still_starts_a_disabled_service_is_said_and_can_be_disabled() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        var row = Row("cups.service");
        row.SelectedChoice = LinuxUnitRow.AllChoices.Single(c => c.Value == LinuxUnitChoice.Disable);
        Assert.Contains("cups.socket", row.Warning, StringComparison.Ordinal);

        Page.Selection = [row];
        Assert.True(Page.HasStarters);
        Page.DisableStartersCommand.Execute(null);

        Assert.Equal(["cups.path", "cups.service", "cups.socket"], Services.Disable.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Encore démarré", row.Warning ?? string.Empty, StringComparison.Ordinal);
    });

    [Fact]
    public void An_essential_unit_is_disabled_with_a_warning() => UiThread.Run(async () =>
    {
        _bench.Load(p => p.Linux.Services.Disable.Add("dbus"));
        await _bench.OpenImageAsync();

        var row = Row("dbus.service");
        Assert.Equal(LinuxUnitChoice.Disable, row.Choice);
        Assert.NotNull(row.Warning);
    });

    [Fact]
    public void Any_unit_or_pattern_can_be_typed() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        Page.SearchText = "cron";
        Assert.False(Page.AddUnitCommand.CanExecute(null));
        Page.SearchText = "agent interdit";
        Assert.False(Page.AddUnitCommand.CanExecute(null));

        Page.SearchText = "agent-*";
        _bench.AssertWritten(() => Page.AddUnitCommand.Execute(null));
        Assert.Equal([LinuxUnitName.Full("agent-*")], Services.Disable);
        Assert.Equal(LinuxUnitName.Full("agent-*"), Page.SelectedRow?.Unit);
        Assert.Equal(string.Empty, Page.SearchText);
    });

    [Fact]
    public void Commands_change_the_selection() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        Assert.False(Page.MaskCommand.CanExecute(null));
        Page.Selection = [Row("cron.service"), Row("cups.path")];
        _bench.AssertWritten(() => Page.MaskCommand.Execute(null));
        Assert.Equal(2, Services.Mask.Count);
        Page.EnableCommand.Execute(null);
        Assert.Equal((0, 2), (Services.Mask.Count, Services.Enable.Count));
        Page.DisableCommand.Execute(null);
        Assert.Equal((0, 2), (Services.Enable.Count, Services.Disable.Count));
        Page.ResetCommand.Execute(null);
        Assert.Empty(Services.Disable);
    });

    [Fact]
    public void The_advice_of_the_catalogue_spares_the_choices_already_made() => UiThread.Run(async () =>
    {
        _bench.Load(p => p.Linux.Services.Enable.Add("cups.service"));
        await _bench.OpenImageAsync();
        Page.Filter = LinuxUnitFilter.Unneeded;
        var advised = Page.Rows.Where(r => !r.IsChosen).ToList();

        Page.ApplyAdviceCommand.Execute(null);

        Assert.Equal(["cups.service"], Services.Enable);
        Assert.All(advised, r => Assert.Equal(r.Entry!.Mask ? LinuxUnitChoice.Mask : LinuxUnitChoice.Disable, r.Choice));
    });

    [Fact]
    public void Units_overrides_tasks_and_the_target_are_written()
    {
        _bench.AssertWritten(() => Page.DefaultTarget.Field.Text = "multi-user.target");
        _bench.AssertWritten(() => Page.Added.Actions[0].Command.Execute(null));
        var unit = (LinuxUnitFileViewModel)Page.Added.Selected!;
        _bench.AssertWritten(() => unit.UnitName.Text = "agent.service");
        _bench.AssertWritten(() => unit.Content.Text = "[Service]\nExecStart=/opt/agent");
        _bench.AssertWritten(() => unit.Starts = !unit.Starts);
        _bench.AssertWritten(() => Page.Overrides.Actions[0].Command.Execute(null));
        var addition = (LinuxUnitFileViewModel)Page.Overrides.Selected!;
        _bench.AssertWritten(() => addition.UnitName.Text = "cron.service");
        _bench.AssertWritten(() => addition.Content.Text = "[Service]\nNice=5");
        _bench.AssertWritten(() => Page.Tasks.Actions[0].Command.Execute(null));
        var task = (LinuxTaskViewModel)Page.Tasks.Selected!;
        _bench.AssertWritten(() => task.TaskName.Text = "sauvegarde");
        _bench.AssertWritten(() => task.Schedule.Field.Text = "0 3 * * 1");
        _bench.AssertWritten(() => task.Command.Text = "/opt/sauvegarde");
        _bench.AssertWritten(() => task.User.Text = "backup");
        _bench.AssertWritten(() => task.Persistent = !task.Persistent);
        _bench.AssertWritten(() => task.Starts = !task.Starts);

        Assert.Equal("multi-user.target", Services.DefaultTarget);
        Assert.Equal(("agent.service", "[Service]\nExecStart=/opt/agent", !new LinuxUnitFile().Enabled), (Services.Add[0].Name, Services.Add[0].Content.ReplaceLineEndings("\n").TrimEnd('\n'), Services.Add[0].Enabled));
        Assert.Equal(("cron.service", "[Service]\nNice=5"), (Services.Override[0].Name, Services.Override[0].Content.ReplaceLineEndings("\n").TrimEnd('\n')));
        var written = Services.Tasks[0];
        Assert.Equal(("sauvegarde", "0 3 * * 1", "/opt/sauvegarde", "backup"), (written.Name, written.Schedule, written.Command, written.User));
        Assert.Equal((!new LinuxTask().Persistent, !new LinuxTask().Enabled), (written.Persistent, written.Enabled));
    }

    [Fact]
    public void An_unreadable_image_leaves_the_catalogue_usable() => UiThread.Run(async () =>
    {
        using var bench = new LinuxPageBench<LinuxServicesViewModel>(_ => throw new IOException("squashfs abîmé"));
        await bench.OpenImageAsync();

        Assert.Contains("squashfs abîmé", bench.Page.Reading.Error, StringComparison.Ordinal);
        Assert.False(bench.Page.HasImage);
        Assert.NotEmpty(bench.Page.Rows);
    });

    [Fact]
    public void Another_preset_replaces_every_choice() => UiThread.Run(async () =>
    {
        await _bench.OpenImageAsync();
        Page.Selection = [Row("cron.service")];
        Page.DisableCommand.Execute(null);

        _bench.Load(p => p.Linux.Services.Tasks.Add(new LinuxTask { Name = "a" }));

        Assert.Equal(LinuxUnitChoice.None, Row("cron.service").Choice);
        Assert.Single(Page.Tasks.Rows);
        Assert.False(_bench.Session.IsDirty);
    });

    private LinuxUnitRow Row(string unit)
    {
        Page.Filter = LinuxUnitFilter.All;
        return Page.Rows.Single(r => r.Unit == unit);
    }
}
