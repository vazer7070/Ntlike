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
    [InlineData("smb://alice@srv:4450/q", "//srv/q", "smb://alice@srv:4450/q", "alice", 4450)]
    [InlineData("smb://EX;alice@srv/q", "//srv/q", "smb://EX;alice@srv/q", @"EX\alice", null)]
    [InlineData("cifs://alice%40ex.local@srv/q", "//srv/q", "smb://alice%40ex.local@srv/q", "alice@ex.local", null)]
    [InlineData("//srv:4450/q", "//srv/q", "smb://srv:4450/q", null, 4450)]
    [InlineData(@"//EX\alice@srv/a/b", "//srv/a/b", "smb://EX;alice@srv/a/b", @"EX\alice", null)]
    [InlineData(@"\\alice@srv\a@b", "//srv/a@b", "smb://alice@srv/a%40b", "alice", null)]
    [InlineData("smb://[2001:db8::5]:4450/q", "//2001:db8::5/q", "smb://[2001:db8::5]:4450/q", null, 4450)]
    [InlineData("//2001:db8::5/q", "//2001:db8::5/q", "smb://[2001:db8::5]/q", null, null)]
    [InlineData("nfs://nas:2050/export", "nas:/export", "nfs://nas:2050/export", null, 2050)]
    [InlineData("nfs://[2001:db8::5]:2050/export", "[2001:db8::5]:/export", "nfs://[2001:db8::5]:2050/export", null, 2050)]
    [InlineData("sftp://alice@srv:2222/docs", "sftp://alice@srv:2222/docs", "sftp://alice@srv:2222/docs", "alice", 2222)]
    [InlineData("mtp://[usb:001,005]/", "mtp://[usb:001,005]/", "mtp://[usb:001,005]/", null, null)]
    public void Share_server_has_a_user_and_a_port(string text, string device, string address, string? user, int? port)
    {
        var source = LinuxShareSource.Parse(text)!;
        Assert.Equal((device, address, user, port, false), (source.Device, source.Address, source.User, source.Port, source.HasPassword));
    }

    [Theory]
    [InlineData("smb://bob:s3cret@srv/q")]
    [InlineData("//bob:s3cret@srv/q")]
    [InlineData(@"\\EX;bob:s3cret@srv\q")]
    [InlineData(@"//EX\bob:s3cret@srv:445/q")]
    [InlineData("nfs://bob:s3cret@srv/q")]
    [InlineData("sftp://bob@ex.local:s3cret@srv/q")]
    [InlineData("smb://bob:s3/cret@srv/q")]
    [InlineData("smb://bob:s3 cret@srv/q")]
    public void Password_of_an_address_is_never_kept(string text)
    {
        Assert.NotEqual(false, LinuxShareSource.Parse(text)?.HasPassword);
        var plan = LinuxStepTrial.Plan(l => l.Shares.AddRange([new LinuxShareOptions { Source = text }, new LinuxShareOptions { Source = text, Opening = LinuxShareOpening.Bookmark }]));
        Assert.Equal(2, plan.Issues.Count(i => i.Code is "NTL-LDEV-121" or "NTL-LDEV-132"));
        Assert.DoesNotContain("cret", PlanTextRenderer.Render(plan) + string.Join('\n', plan.Issues), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("smb://bob:s3cret@srv/hall")]
    [InlineData(@"\\bob:s3cret@srv\hall")]
    [InlineData("//bob:s3cret@srv/hall")]
    [InlineData("ipp://bob@ex.local:s3cret@srv/printers/hall")]
    [InlineData("smb://bob:s3cret@srv")]
    public void Password_of_a_printer_is_never_shown(string text)
    {
        var plan = LinuxStepTrial.Plan(l => l.Printers.Add(new LinuxPrinterOptions { Name = "Hall", Address = text, Model = "raw" }));
        Assert.Contains(plan.Issues, i => i.Code == "NTL-LDEV-104");
        Assert.DoesNotContain("s3cret", PlanTextRenderer.Render(plan) + string.Join('\n', plan.Issues), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("//srv")]
    [InlineData("//srv:abc/q")]
    [InlineData("smb://srv:70000/q")]
    [InlineData("smb://@/q")]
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
            ntl_printer_later 'name=Auto' 'uri=ipp://192.0.2.20/ipp/print' 'model=everywhere' 'default=1' 'shared=1'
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
            "rw,credentials=/etc/ntlike-shares/mnt-docs-8b4f35d4,file_mode=0777,dir_mode=0777,nosuid,nodev,nofail,_netdev,x-systemd.automount,x-systemd.mount-timeout=30,x-gvfs-show,x-gvfs-name=Mes%20documents",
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
        // « user » de fstab ne remplace pas le compte ; « user=… », si.
        Assert.Contains(",credentials=", Options("//srv/docs", s => { s.SignIn = LinuxShareSignIn.Account; s.Options = "noauto,user"; }), StringComparison.Ordinal);
        Assert.Contains(",guest,", Options("//srv/docs", s => s.Options = "noauto,user"), StringComparison.Ordinal);
        Assert.DoesNotContain("guest", Options("//srv/docs", s => s.Options = "user=alice"), StringComparison.Ordinal);
        Assert.Contains(",port=4450,", Options("smb://srv:4450/docs", _ => { }), StringComparison.Ordinal);
        Assert.DoesNotContain("port=2050", Options("nfs://srv:2050/docs", s => s.Options = "port=2049"), StringComparison.Ordinal);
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
        Assert.Equal(["smb", "nfs", "kerberos", "files-smb"], steps[0].Arguments);
        Assert.Equal(
            """
            ntl_share_account '/etc/ntlike-shares/mnt-docs-8b4f35d4' 'alice' 'EX' SHARE_1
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
    public void Each_share_has_its_own_account_file()
    {
        string[] folders = ["/mnt/a b", "/mnt/a-b", "/mnt/a/b", "/mnt/é", "/mnt/è", "/computer", "/mnt/" + new string('x', 70), "/mnt/" + new string('x', 71)];
        var steps = LinuxPlans.Steps(new LinuxShareModule(), l => l.Shares.AddRange(folders.Select(f => new LinuxShareOptions
        {
            Source = "//srv/docs", Folder = f, SignIn = LinuxShareSignIn.Account, Account = "alice", Password = SecretValue.FromPlain(Password),
        })));

        var files = steps[1].Body.Split('\n').Where(l => l.StartsWith("ntl_share_account", StringComparison.Ordinal)).Select(l => l.Split('\'')[1]).ToList();
        Assert.Equal(folders.Length, files.Append(LinuxShareMount.Computer).Distinct(StringComparer.Ordinal).Count() - 1);
        Assert.All(files, f => Assert.Contains($"credentials={f},", steps[1].Body, StringComparison.Ordinal));
    }

    [Fact]
    public void Account_of_the_address_opens_the_share()
    {
        var steps = LinuxPlans.Steps(new LinuxShareModule(), l => l.Shares.Add(new LinuxShareOptions { Source = "smb://EX;alice@srv:4450/docs", Password = SecretValue.FromPlain(Password) }));

        Assert.Contains("'alice' 'EX' SHARE_1\nntl_share cifs '//srv/docs' '/mnt/docs' 'rw,credentials=", steps[1].Body, StringComparison.Ordinal);
        Assert.Equal(Password, steps[1].Secrets["SHARE_1"]);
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
            ntl_printer_names '@EX\Domain Users'; echo
            ntl_printer_choice ' None DuplexNoTumble DuplexTumble ' 'LongEdge duplexnotumble'; echo
            ntl_xml '<a & "b">'; echo
            """);
        Assert.Equal(["p%40ss%3Aw%2Frd%20%C3%A9", @"//srv/a\040b\043c\134d", @"alice,@Domain\ Users,EX\\bob", @"@EX\Domain Users", "DuplexNoTumble", "&lt;a &amp; &quot;b&quot;&gt;"], text.TrimEnd().Split('\n'));
    }

    [Fact]
    public void Shares_replace_only_their_own_line_and_account()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/ntlike-shares/ancien").WithFile("/etc/ntlike-shares/commun").WithFile("/srv/a/fichier");
        trial.WithFile("/etc/fstab", $"""
            /dev/sda1 / ext4 defaults 0 1
            //srv/a {trial.In("/srv/a")} cifs rw,credentials=/etc/ntlike-shares/ancien,nofail 0 0
            //srv/b {trial.In("/srv/b")} cifs rw,credentials=/etc/ntlike-shares/commun 0 0
            //srv/c {trial.In("/srv/c")} cifs rw,credentials=/etc/ntlike-shares/commun 0 0
            """.Replace("credentials=", "credentials=" + trial.Root, StringComparison.Ordinal));
        string Shares(string moment) => trial.InRoot("chown() { :; }; ls() { echo \"lu : $3\" >&2; command ls \"$@\"; }", $"""
            NTL_MOMENT={moment}
            ntl_share cifs //srv/a '{trial.In("/srv/a")}' rw,guest
            ntl_share cifs //srv/b '{trial.In("/srv/b")}' rw,guest
            """);

        Assert.Equal("lu : /srv/a\n##ntlike warning /srv/a contient déjà des fichiers : le partage les cachera.\n", Shares("image"));
        var fstab = trial.Read("/etc/fstab");
        // Un montage à la demande est déjà prêt sur le poste : lire son dossier attendrait le serveur.
        Assert.Empty(Shares("firstboot"));
        Assert.Equal(fstab.Split('\n').Order(), trial.Read("/etc/fstab").Split('\n').Order());
        Assert.Equal(["commun"], Directory.GetFiles(trial.In("/etc/ntlike-shares")).Select(Path.GetFileName));
    }

    [Fact]
    public void Bookmarks_ask_for_the_package_of_their_protocol()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        string Request(string family, string arguments) => LinuxStepTrial.Functions(
            "nautilus() { :; }; ntl_installed() { return 1; }; ntl_packages_install() { echo \"$*\"; }", $"NTL_FAMILY={family}; ntl_shares_packages {arguments}").Trim();
        Assert.Equal("group gvfs-nfs", Request("redhat", "files-nfs"));
        Assert.Equal("group gvfs-smb group gvfs-nfs", Request("arch", "files-smb files-nfs"));
        Assert.Equal("group gvfs", Request("redhat", "files"));
        Assert.Equal("group gvfs-backends", Request("debian", "files-nfs"));
        Assert.Equal(["files-nfs", "files"], LinuxPlans.Steps(new LinuxShareModule(), l => l.Shares.AddRange(
        [
            new LinuxShareOptions { Source = "nas:/export", Opening = LinuxShareOpening.Bookmark },
            new LinuxShareOptions { Source = "sftp://nas/export", Opening = LinuxShareOpening.Bookmark },
        ]))[0].Arguments);
    }

    [Fact]
    public void Waiting_printers_of_an_earlier_build_stay()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        // Comme CUPS, qui ne rapproche que les lettres sans accent : « ÉTAGE » est « Étage », pas « étage ».
        using var trial = new LinuxStepTrial();
        trial.WithFile("/later/1.printer", "name=B\nuri=ipp://ancien/ipp/print\n").WithFile("/later/1.secret");
        LinuxStepTrial.Functions($"NTL_CUPS_LATER={trial.In("/later")}; P=secret", """
            ntl_printer_later name=A uri=ipp://a/ipp/print secret=P
            ntl_printer_later name=b uri=ipp://b/ipp/print
            ntl_printer_later name=Étage uri=ipp://c/ipp/print secret=P
            ntl_printer_later name=étage uri=ipp://d/ipp/print
            ntl_printer_forget ÉTAGE
            ntl_printer_later name=a uri=ipp://e/ipp/print
            """);

        Assert.Equal(["%C3%A9tage.printer", "a.printer", "b.printer"], Directory.GetFiles(trial.In("/later")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Equal("name=a\nuri=ipp://e/ipp/print\n", trial.Read("/later/a.printer"));
    }

    [Fact]
    public void Classic_driver_keeps_its_usb_printer()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        const string commands = "ntl_printer_usb 'usb://HP/LaserJet%20Pro%20M404dn?serial=X'; ntl_printer_usb usb://Unknown/Printer; ntl_printer_usb usb://HP/LaserJet%20Pro%20M404dn";
        trial.InRoot("[() { case $2 in */ipp-usb) false ;; *) builtin [ \"$@\" ;; esac; }", commands);
        Assert.False(File.Exists(trial.In("/etc/ipp-usb/quirks/ntlike.conf")));
        trial.InRoot("[() { case $2 in */ipp-usb) true ;; *) builtin [ \"$@\" ;; esac; }", commands);
        Assert.Equal("[*LaserJet Pro M404dn]\n  blacklist = true\n", trial.Read("/etc/ipp-usb/quirks/ntlike.conf"));
    }

    [Fact]
    public void Account_follows_the_spelling_of_the_queue()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/cups/printers.conf", "<DefaultPrinter existant>\nDeviceURI ipp://srv/x\n</DefaultPrinter>\n<Printer autre>\nDeviceURI ipp://srv/y\n</Printer>\n");
        Assert.Equal(
            "##ntlike warning Absente : compte non enregistré.\n",
            trial.InRoot("P=secret", "NTL_CUPS_LOGINS=('Existant=P=EX\\imp' 'Absente=P=imp'); ntl_printers_logins"));
        Assert.Equal("<DefaultPrinter existant>\nDeviceURI ipp://EX%5Cimp:secret@srv/x\n</DefaultPrinter>\n<Printer autre>\nDeviceURI ipp://srv/y\n</Printer>\n", trial.Read("/etc/cups/printers.conf"));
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

    /// <summary>CUPS tel qu'il est dans une distribution, sans réseau : <c>NTLIKE_CUPS_ROOT</c> donne ses dossiers racine (<c>couche2:couche1</c>).</summary>
    [Fact]
    public void Cups_keeps_what_the_preset_says()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_CUPS_ROOT") is not { Length: > 0 } root || !Hosts.LinuxMachine.IsUsable)
        {
            return;
        }

        var directory = Hosts.LinuxMachine.CreateDirectory();
        try
        {
            File.WriteAllText(directory + "/common.sh", LinuxShell.Common());
            File.WriteAllText(directory + "/step.sh", """
                set -euo pipefail
                export NTL_DIR=/essai NTL_MOMENT=image; . /essai/common.sh
                ntl_printers_begin
                ntl_printer name=un uri=socket://192.0.2.1:9100 model=raw 'allow=EXEMPLE\alice'
                ntl_printer name=deux uri=socket://192.0.2.1:9100 model=raw 'allow=EXEMPLE\alice' 'allow=@a b'
                ntl_printer name=refus uri=socket://192.0.2.1:9100 model=raw 'deny=@a b'
                ntl_printer name=existant uri=socket://192.0.2.1:9100 model=raw
                ntl_printers_stop
                ntl_printers_begin; P=secret
                ntl_printer name=Existant uri=ipp://srv/printers/x model=raw 'account=EX\imp' secret=P
                ntl_printers_stop
                grep -E '^<(Default)?Printer|User|DeviceURI ipp' /etc/cups/printers.conf
                """);
            File.WriteAllText(directory + "/start.sh", """
                set -e
                cd "$(dirname "$0")"
                mkdir haut travail racine essai
                mount -t overlay essai -o "lowerdir=$NTLIKE_CUPS_ROOT,upperdir=$PWD/haut,workdir=$PWD/travail" racine
                mkdir -p racine/essai; mount --bind . racine/essai; mount -t proc proc racine/proc; mount --rbind /dev racine/dev
                exec env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin chroot racine /bin/bash /essai/step.sh
                """);
            var (code, text) = Hosts.LinuxMachine.Run($"NTLIKE_CUPS_ROOT='{root}' unshare --mount --net --pid --fork --kill-child --propagation private -- bash {directory}/start.sh");
            Assert.True(code == 0, text);
            Assert.EndsWith(
                """
                <Printer deux>
                AllowUser @a b
                AllowUser EXEMPLE\alice
                <Printer existant>
                DeviceURI ipp://EX%5Cimp:secret@srv/printers/x
                <Printer refus>
                DenyUser @a b
                <Printer un>
                AllowUser EXEMPLE\alice

                """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
