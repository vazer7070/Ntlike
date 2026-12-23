using Ntlike.Core.Execution;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Imprimantes et partages : adresses, étapes, options de montage, fonctions exécutées avec de faux outils.</summary>
public sealed class LinuxDeviceTests
{
    private const string Password = "p@ss:w/rd é";

    [Theory]
    [InlineData("192.0.2.20", true, "ipp://192.0.2.20/ipp/print")]
    [InlineData("imprimante.local:8631", true, "ipp://imprimante.local:8631/ipp/print")]
    [InlineData("192.0.2.20", false, "socket://192.0.2.20:9100")]
    [InlineData("hall:9101", false, "socket://hall:9101")]
    [InlineData("[2001:db8::5]", true, "ipp://[2001:db8::5]/ipp/print")]
    [InlineData("ipps://hall", true, "ipps://hall/ipp/print")]
    [InlineData("IPP://hall/", true, "ipp://hall/ipp/print")]
    [InlineData("ipp://srv/printers/hall", true, "ipp://srv/printers/hall")]
    [InlineData(@"\\srv\Couleur étage 1", false, "smb://srv/Couleur%20%C3%A9tage%201")]
    [InlineData("smb://srv/Couleur étage", false, "smb://srv/Couleur%20étage")]
    [InlineData("usb://HP/LaserJet?serial=1", false, "usb://HP/LaserJet?serial=1")]
    [InlineData("hp:/usb/Laser", false, "hp:/usb/Laser")]
    [InlineData("socket://", false, null)]
    [InlineData("mon imprimante", true, null)]
    [InlineData("lpd://srv", false, null)]
    [InlineData(" ", true, null)]
    public void Printer_address_is_completed(string text, bool isAutomatic, string? expected) =>
        Assert.Equal(expected, LinuxPrinterAddress.Complete(text, isAutomatic));

    [Theory]
    [InlineData(@"\\srv\Mes docs\2026", LinuxShareKind.Smb, "//srv/Mes docs/2026", "smb://srv/Mes%20docs/2026", "2026")]
    [InlineData("smb://srv/Mes%20docs", LinuxShareKind.Smb, "//srv/Mes docs", "smb://srv/Mes%20docs", "Mes docs")]
    [InlineData("nas:/export/a", LinuxShareKind.Nfs, "nas:/export/a", "nfs://nas/export/a", "a")]
    [InlineData("nfs://nas/export/a", LinuxShareKind.Nfs, "nas:/export/a", "nfs://nas/export/a", "a")]
    [InlineData("[2001:db8::5]:/", LinuxShareKind.Nfs, "[2001:db8::5]:/", "nfs://[2001:db8::5]/", "2001:db8::5")]
    [InlineData("smb://srv", LinuxShareKind.Other, "smb://srv", "smb://srv", "srv")]
    [InlineData("sftp://srv/docs", LinuxShareKind.Other, "sftp://srv/docs", "sftp://srv/docs", "docs")]
    public void Share_is_read(string text, LinuxShareKind kind, string device, string address, string name) =>
        Assert.Equal(new LinuxShareSource(kind, device, address, name), LinuxShareSource.Parse(text));

    [Theory]
    [InlineData("//srv")]
    [InlineData("nfs://nas")]
    [InlineData("nfs://")]
    [InlineData("smb://")]
    [InlineData("srv/docs")]
    [InlineData("")]
    public void Share_without_a_path_is_refused(string text) => Assert.Null(LinuxShareSource.Parse(text));

    [Fact]
    public void Known_drivers_enter_the_image_and_automatic_printers_wait_for_the_start()
    {
        var steps = LinuxPlans.Steps(new LinuxPrinterModule(), l => l.Printers.AddRange(
        [
            new LinuxPrinterOptions
            {
                Name = "Hall", Address = @"\\srv\hall", Model = "HP LaserJet 4250", Location = "Étage 2", PaperSize = "A4", TwoSided = LinuxPrinterSides.LongEdge, Color = false,
                Allow = { "@Domain Users" }, SignIn = LinuxPrinterSignIn.Account, Account = @"EX\imp", Password = SecretValue.FromPlain(Password),
            },
            new LinuxPrinterOptions { Name = "Auto", Address = "192.0.2.20", IsDefault = true, Shared = true },
        ]));

        Assert.Equal(["printers-packages", "printers"], steps.Select(s => s.Name));
        Assert.Equal(["smb", "mdns"], steps[0].Arguments);
        Assert.True(steps[0].NeedsNetwork);
        Assert.False(steps[1].NeedsNetwork);
        Assert.Equal(
            """
            ntl_printers_begin
            ntl_printer 'name=Hall' 'uri=smb://srv/hall' 'model=HP LaserJet 4250' 'location=Étage 2' 'paper=A4' 'sides=long' 'color=0' 'allow=@Domain Users' 'account=EX\imp' 'secret=PRINTER_1'
            ntl_printers_stop
            ntl_printers_share
            ntl_printers_enable
            ntl_printer_later 2 'name=Auto' 'uri=ipp://192.0.2.20/ipp/print' 'model=everywhere' 'default=1' 'shared=1'
            ntl_printers_later
            """.ReplaceLineEndings("\n"), steps[1].Body);
        Assert.Equal(Password, steps[1].Secrets["PRINTER_1"]);
        Assert.DoesNotContain(steps.SelectMany(s => s.Lines), l => l.Contains(Password, StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_ppd_file_is_an_input()
    {
        var step = LinuxPlans.Steps(new LinuxPrinterModule(), l => l.Printers.Add(new LinuxPrinterOptions { Name = "Hall", Address = "hall", PpdFile = @"C:\Pilotes\hall.ppd" }))[1];

        Assert.Equal(new LinuxInput("printer-1.ppd", @"C:\Pilotes\hall.ppd"), Assert.Single(step.Inputs));
        Assert.Contains("'uri=socket://hall:9100' 'ppd=printer-1.ppd'", step.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Mount_options_never_hold_the_start_and_yield_to_the_user()
    {
        Assert.Equal(
            "rw,credentials=/etc/ntlike-shares/mnt-docs,file_mode=0777,dir_mode=0777,nosuid,nodev,nofail,_netdev,x-systemd.automount,x-systemd.mount-timeout=30,x-gvfs-show,x-gvfs-name=Mes%20documents",
            Options("//srv/docs", s => { s.SignIn = LinuxShareSignIn.Account; s.Name = "Mes documents"; }));
        Assert.Equal(
            "ro,guest,gid=compta,file_mode=0750,dir_mode=0750,vers=2.1,nosuid,nodev,nofail,_netdev,x-systemd.mount-timeout=90,x-gvfs-show",
            Options("//srv/docs", s => { s.ReadOnly = true; s.Group = "compta"; s.Version = "2.1"; s.OnDemand = false; }));
        Assert.Equal(
            "rw,sec=krb5,multiuser,credentials=/etc/ntlike-shares/computer,nosuid,nodev,nofail,_netdev,x-systemd.automount,x-systemd.mount-timeout=30,x-gvfs-show",
            Options("//srv/docs", s => s.SignIn = LinuxShareSignIn.Kerberos));
        Assert.Equal(
            "nodev,_netdev,x-systemd.automount,x-gvfs-show,sec=krb5i,suid,fail,ro,x-systemd.mount-timeout=5",
            Options("nas:/export", s => { s.SignIn = LinuxShareSignIn.Kerberos; s.Options = "sec=krb5i, suid,fail,ro,x-systemd.mount-timeout=5"; }));
    }

    [Fact]
    public void Mounts_are_written_again_after_the_installer()
    {
        void Change(LinuxOptions l)
        {
            l.Shares.Add(new LinuxShareOptions { Source = "//srv/docs", SignIn = LinuxShareSignIn.Account, Account = @"EX\alice", Password = SecretValue.FromPlain(Password) });
            l.Shares.Add(new LinuxShareOptions { Source = "nas:/export", SignIn = LinuxShareSignIn.Kerberos, Folder = "/srv/export/" });
            l.Shares.Add(new LinuxShareOptions { Source = "//srv/perso", Opening = LinuxShareOpening.Bookmark, Name = "Mon \"dossier\"" });
        }

        var steps = LinuxPlans.Steps(new LinuxShareModule(), Change);
        Assert.Equal(["smb", "nfs", "kerberos", "files"], steps[0].Arguments);
        Assert.Equal(
            """
            ntl_share_account '/etc/ntlike-shares/mnt-docs' 'alice' 'EX' SHARE_1
            ntl_share cifs '//srv/docs' '/mnt/docs' 'OPTIONS'
            ntl_share nfs 'nas:/export' '/srv/export' 'OPTIONS'
            ntl_shares_end
            ntl_share_bookmark 'smb://srv/perso' 'Mon "dossier"'
            """.ReplaceLineEndings("\n"),
            System.Text.RegularExpressions.Regex.Replace(steps[1].Body, "'rw,[^']*'", "'OPTIONS'"));
        Assert.Equal(Password, steps[1].Secrets["SHARE_1"]);
        Assert.Equal([LinuxMoment.Install, LinuxMoment.FirstBoot, LinuxMoment.FirstBoot], steps.Skip(2).Select(s => s.Moment));
        Assert.All(steps.Skip(2), s => Assert.Empty(s.Secrets));
        Assert.Equal("ntl_share_computer /etc/ntlike-shares/computer", steps[^1].Body);

        steps = LinuxPlans.Steps(new LinuxShareModule(), l => { l.Install = new LinuxInstallOptions { Enabled = true }; Change(l); });
        Assert.Equal([LinuxMoment.Install, LinuxMoment.FirstBoot], steps.Skip(2).Select(s => s.Moment));
    }

    [Fact]
    public void Secrets_never_reach_the_preview()
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            l.Printers.Add(new LinuxPrinterOptions { Name = "Hall", Address = "//srv/hall", Model = "raw", SignIn = LinuxPrinterSignIn.Account, Account = "imp", Password = SecretValue.FromPlain(Password) });
            l.Shares.Add(new LinuxShareOptions { Source = "//srv/docs", SignIn = LinuxShareSignIn.Account, Account = "alice", Password = SecretValue.FromPlain(Password) });
        });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        Assert.DoesNotContain(Password, PlanTextRenderer.Render(plan), StringComparison.Ordinal);
        Assert.All(LinuxStepTrial.Scripts(plan), s => Assert.DoesNotContain(Password, s.Text(), StringComparison.Ordinal));
    }

    [Fact]
    public void Shell_escapes_what_users_write()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = LinuxStepTrial.Functions(string.Empty, """
            ntl_url_encode 'p@ss:w/rd é'; echo
            ntl_fstab_field '//srv/a b#c\d'; echo
            ntl_printer_names alice '@Domain Users' 'EX\bob'; echo
            ntl_printer_choice ' None DuplexNoTumble DuplexTumble ' 'LongEdge duplexnotumble'; echo
            ntl_xml '<a & "b">'; echo
            """);
        Assert.Equal(["p%40ss%3Aw%2Frd%20%C3%A9", @"//srv/a\040b\043c\134d", @"alice,@Domain\ Users,EX\\bob", "DuplexNoTumble", "&lt;a &amp; &quot;b&quot;&gt;"], text.TrimEnd().Split('\n'));
    }

    [Fact]
    public void Model_names_choose_the_recommended_driver()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = LinuxStepTrial.Functions(
            """
            lpinfo() { printf '%s\n' 'a:0/x-hpijs.ppd HP LaserJet 4250 Foomatic/hpijs' 'a:0/x-pcl.ppd HP LaserJet 4250 Foomatic/Postscript (recommended)' 'b/42500.ppd HP LaserJet 42500' 'c/exact.ppd Brother HL-1110'; }
            """,
            """
            ntl_printer_model 'hp laserjet 4250'; ntl_printer_model 'Brother HL-1110'; ntl_printer_model drv:///sample.drv/generic.ppd; ntl_printer_model raw
            ntl_printer_model 'Inconnue' || echo absente
            """);
        Assert.Equal(["a:0/x-pcl.ppd", "c/exact.ppd", "drv:///sample.drv/generic.ppd", "raw", "absente"], text.TrimEnd().Split('\n'));
    }

    [Fact]
    public void Driver_words_follow_the_printer()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = LinuxStepTrial.Functions(
            """
            lpoptions() { printf '%s\n' 'PageSize/Media Size: *Letter A4' 'Duplex/2-Sided: *None DuplexNoTumble DuplexTumble' 'Option1/Duplexer: *False True' 'ColorModel/Output Mode: *RGB Gray'; }
            lpadmin() { printf '%s\n' "$*"; }
            """,
            "ntl_printer_defaults Hall a4 long 0; ntl_printer_defaults Hall A3 '' ''");
        Assert.Equal(
        [
            "-p Hall -o PageSize=A4 -o Duplex=DuplexNoTumble -o Option1=True -o ColorModel=Gray -o sides-default=two-sided-long-edge -o print-color-mode-default=monochrome",
            "##ntlike warning Hall : papier A3 inconnu du pilote.",
            "-p Hall -o media-default=A3",
        ], text.TrimEnd().Split('\n'));
    }

    private static string Options(string source, Action<LinuxShareOptions> change)
    {
        var share = new LinuxShareOptions { Source = source };
        change(share);
        return string.Join(',', LinuxShareMount.Options(share, LinuxShareSource.Parse(source)!));
    }

    [Fact]
    public void TheImageNamesItsModels()
    {
        using var root = new FakeLinuxRoot()
            .File("/usr/share/cups/drv/a.drv", "// ModelName \"HP DeskJet 970c\"\nManufacturer \"HP\"\n{\n  ModelName \"HP LaserJet 4250\"\n  Attribute \"cupsModelName\" \"\" \"x\"\n}\n{\nManufacturer \"Brother\"\nModelName \"HL-1110\"\n}\n{\nManufacturer \"Eastman Kodak Company\"\nModelName \"ESP 9\"\n  Attribute NickName \"\" \"Kodak ESP 9 AiO, c2esp $Version\"\n}\n")
            .File("/usr/share/ppd/ricoh/mp.ppd", "*PPD-Adobe: \"4.3\"\n*NickName:   \"Ricoh MP C3003 PS\"\n")
            .File("/usr/share/ppd/lisez-moi.txt", "*NickName: \"rien\"\n");

        Assert.Equal([("Brother HL-1110", "a.drv"), ("HP LaserJet 4250", "a.drv"), ("Kodak ESP 9 AiO", "a.drv"), ("Ricoh MP C3003 PS", "mp.ppd")], LinuxPrinterInventory.Read(root).Select(m => (m.Id, m.Name)));
    }
}
