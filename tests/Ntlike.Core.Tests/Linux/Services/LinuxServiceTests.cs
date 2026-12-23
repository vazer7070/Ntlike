using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Services;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Services;

public sealed class LinuxServiceTests
{
    private static readonly LinuxServiceModule Module = new();

    [Fact]
    public void Empty_options_plan_nothing() => Assert.Empty(LinuxPlans.Steps(Module, _ => { }));

    [Fact]
    public void Units_are_written_early_and_their_state_is_set_after_the_software()
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Services.Disable.AddRange(["cups", "snap*"]);
            l.Services.Mask.Add("whoopsie.path");
            l.Services.Enable.Add("user/pipewire.socket");
            l.Services.Add.Add(new() { Name = "essai", Content = "[Service]\r\nExecStart=/bin/true" });
            l.Services.Add.Add(new() { Name = "autre.socket", Content = "[Socket]\nListenStream=9\n", Enabled = false });
            l.Services.Tasks.Add(new() { Name = "sauvegarde", Schedule = "0 3 * * 1-5", Command = "echo a\necho b", User = "backup" });
            l.Services.DefaultTarget = "multi-user.target";
        });

        Assert.Equal([LinuxStage.Services, LinuxStage.Scripts], steps.Select(s => s.Stage));
        Assert.Equal(
            """
            ntl_service_write 'essai.service' '[Service]
            ExecStart=/bin/true
            '
            ntl_service_write 'autre.socket' '[Socket]
            ListenStream=9
            '
            ntl_service_task 'sauvegarde' 'backup' true 'OnCalendar=Mon,Tue,Wed,Thu,Fri *-*-* 03:00:00
            ' '#!/bin/bash
            echo a
            echo b
            '
            """.ReplaceLineEndings("\n"),
            steps[0].Body);
        Assert.Equal(
            """
            ntl_service_apply disable 'cups.service' 'snap*' 'autre.socket'
            ntl_service_apply mask 'whoopsie.path'
            ntl_service_apply enable 'essai.service' 'sauvegarde.timer' 'user/pipewire.socket'
            ntl_service_default 'multi-user.target'
            """.ReplaceLineEndings("\n"),
            steps[1].Body);
    }

    [Fact]
    public void Complements_of_one_unit_form_one_file()
    {
        var step = Assert.Single(LinuxPlans.Steps(Module, l => l.Services.Override.AddRange(
            [new() { Name = "ssh", Content = "[Service]\nNice=5" }, new() { Name = "ssh.service", Content = "[Unit]\nAfter=x.service\n" }])));

        Assert.Equal("ntl_service_override 'ssh.service' '[Service]\nNice=5\n[Unit]\nAfter=x.service\n'", step.Body);
    }

    /// <summary>Résultats acceptés par « systemd-analyze calendar » (systemd 255 et 259).</summary>
    [Theory]
    [InlineData("daily", "OnCalendar=daily")]
    [InlineData("@midnight", "OnCalendar=daily")]
    [InlineData("@reboot", "OnBootSec=1min")]
    [InlineData("Mon *-*-* 03:00", "OnCalendar=Mon *-*-* 03:00")]
    [InlineData("*:0/15", "OnCalendar=*:0/15")]
    [InlineData("2027-01-01 08:00", "OnCalendar=2027-01-01 08:00")]
    [InlineData("0 3 * * *", "OnCalendar=*-*-* 03:00:00")]
    [InlineData("*/15 8-18 * * 1-5", "OnCalendar=Mon,Tue,Wed,Thu,Fri *-*-* 08..18:00/15:00")]
    [InlineData("30 4 1,15 * *", "OnCalendar=*-*-01,15 04:30:00")]
    [InlineData("0 0 1 jan-jun/2 *", "OnCalendar=*-01..06/2-01 00:00:00")]
    [InlineData("5 5 * * fri-sun", "OnCalendar=Fri,Sat,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 0-6", "OnCalendar=*-*-* 05:05:00")]
    [InlineData("5 5 * * 0", "OnCalendar=Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 7", "OnCalendar=Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * sun", "OnCalendar=Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * SUN", "OnCalendar=Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 0-0", "OnCalendar=Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 0,3", "OnCalendar=Wed,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 5-7", "OnCalendar=Fri,Sat,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 5-0", "OnCalendar=Fri,Sat,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * Fri-Sun", "OnCalendar=Fri,Sat,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * sun-tue", "OnCalendar=Mon,Tue,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * */2", "OnCalendar=Tue,Thu,Sat,Sun *-*-* 05:05:00")]
    [InlineData("5 5 * * 1-5/2", "OnCalendar=Mon,Wed,Fri *-*-* 05:05:00")]
    [InlineData("5 5 * * 0-7", "OnCalendar=*-*-* 05:05:00")]
    [InlineData("5 5 * * */1", "OnCalendar=*-*-* 05:05:00")]
    [InlineData("0 0 13 * 5", "OnCalendar=*-*-13 00:00:00\nOnCalendar=Fri *-*-* 00:00:00")]
    public void Schedules(string text, string expected) => Assert.Equal(expected, string.Join('\n', LinuxSchedule.Timer(text) ?? []));

    [Theory]
    [InlineData("")]
    [InlineData("bientôt")]
    [InlineData("@noon")]
    [InlineData("60 * * * *")]
    [InlineData("* * * * lun")]
    [InlineData("0 5-3 * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("daily\nweekly")]
    public void Impossible_schedules(string text) => Assert.Null(LinuxSchedule.Timer(text));

    [Fact]
    public void Catalogue_finds_the_service_of_a_unit()
    {
        var catalog = LinuxServiceCatalog.Default;

        Assert.Equal("cups", catalog.Find("cups")?.Id);
        Assert.Equal("cups", catalog.Find("cups.socket")?.Id);
        Assert.Equal("getty", catalog.Find("getty@tty3.service")?.Id);
        Assert.Equal("pipewire", catalog.Find("user/pipewire")?.Id);
        Assert.Null(catalog.Find("pipewire"));
        Assert.True(catalog.Find("dbus.socket")!.IsEssential);
        Assert.All(catalog.Services, s => Assert.InRange(s.Name.Length, 1, 60));
    }

    [Fact]
    public void Inventory_reads_states_from_the_links()
    {
        using var root = LinuxRootSamples.Services();

        var inventory = LinuxServiceInventory.Read(root);

        Assert.Equal("graphical.target", inventory.DefaultTarget);
        Assert.Equal(
            """
            apport.service Masked
            cron.service Enabled
            cups.path Enabled
            cups.service Disabled
            cups.socket Enabled
            getty@.service Enabled
            networkd-dispatcher.service Disabled
            systemd-timesyncd.service Enabled
            systemd-tmpfiles-clean.service Static
            systemd-tmpfiles-clean.timer Static
            user/pipewire.service Disabled
            user/pipewire.socket Enabled
            """.ReplaceLineEndings("\n"),
            string.Join('\n', inventory.Units.Select(u => $"{u.Name} {u.State}")));
        var cups = inventory.Find("cups")!;
        Assert.Equal(("CUPS Scheduler", "cups-daemon", true), (cups.Description, cups.Package, cups.IsModified));
        Assert.Equal(["cups.path", "cups.socket"], cups.StartedBy);
        Assert.Equal("systemd-timesyncd.service", inventory.Find("dbus-org.freedesktop.timesync1.service")?.Name);
        Assert.Equal(["dbus:org.freedesktop.timesync1", "sysinit.target"], inventory.Find("systemd-timesyncd")!.StartedBy);
        Assert.Equal("getty@.service", inventory.Find("getty@tty1.service")?.Name);
        Assert.Equal(3, inventory.Match("cups*").Count());
        Assert.Equal(["user/pipewire.service", "user/pipewire.socket"], inventory.Match("user/*").Select(u => u.Name));
        Assert.Empty(inventory.Match("absent"));
    }

    /// <summary>NTLIKE_LINUX_ROOT : dossier d'un système racine ; compare avec « systemctl --root ».</summary>
    [Fact]
    public void Inventory_agrees_with_systemctl()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ROOT") is not { Length: > 0 } folder)
        {
            return;
        }

        using var root = new Core.Linux.Images.LinuxDirectoryRoot(folder);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var inventory = LinuxServiceInventory.Read(root);
        var elapsed = watch.ElapsedMilliseconds;
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("systemctl", [$"--root={folder}", "list-unit-files", "--no-legend", "--no-pager"]) { RedirectStandardOutput = true })!;
        var differences = new List<string>();
        var count = 0;
        foreach (var line in process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        {
            count++;
            var state = line[1] switch { "enabled" or "enabled-runtime" => "Enabled", "disabled" or "indirect" => "Disabled", "masked" => "Masked", "alias" => "alias", "static" => "Static", var other => other };
            var unit = inventory.Units.FirstOrDefault(u => u.Name == line[0]);
            if (state != "alias" && unit?.State.ToString() != state)
            {
                differences.Add($"{line[0]} : {state} / {unit?.State.ToString() ?? "absente"}");
            }
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "ntlike-units.txt"), $"{count} unités, {inventory.Units.Count} lues en {elapsed} ms, {inventory.Units.Count(u => u.Package is not null)} avec leur paquet\n{string.Join('\n', differences)}\n");
        Assert.True(differences.Count * 50 <= count, string.Join('\n', differences));
    }
}
