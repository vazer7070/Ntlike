using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Tests.Linux.Files;

/// <summary>Fichiers d'une image Linux, posés pour de vrai dans un dossier.</summary>
public sealed class LinuxFileModuleTests
{
    /// <summary>Fonctions que d'autres domaines appellent.</summary>
    [Fact]
    public void Files_of_other_modules_are_written_and_copied()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/source/a", "copie");
        var script = LinuxFileScript.For(
            [new LinuxFile { Path = "etc/écrit", Content = "l'accent\n", Mode = "0600" }, new LinuxFile { Path = "opt/dossier", Source = trial.In("/source") }], string.Empty, "essai");
        var (code, text) = trial.Run(new LinuxScript { Name = "001-essai", Body = $"NTL_TARGET={LinuxShell.Quote(trial.In("/image"))}\n{script.Body}", Inputs = script.Inputs, Secrets = script.Secrets });

        Assert.True(code == 0, text);
        Assert.Equal("l'accent\n", trial.Read("/image/etc/écrit"));
        Assert.Equal("600", trial.Mode("/image/etc/écrit"));
        Assert.Equal("copie", trial.Read("/image/opt/dossier/a"));
    }

    [Theory]
    [InlineData("a.b=1\nab=1\n", "a.b", "x&/\\1", false, "x&/\\1=1\nab=1\n")]
    [InlineData("a=1\r\nb=2\r\n", "^a=(.*)$", "a=[\\1]", true, "a=[1]\r\nb=2\r\n")]
    [InlineData("a=1\nb=2\nc", "a=1\nb", "x\ny", false, "x\ny=2\nc")]
    [InlineData("a=1\r\nb=2\r\n", "a=1\r\nb", "x\r\ny", false, "x\r\ny=2\r\n")]
    [InlineData("[s]\nk=1\n[t]\nk=1\n", @"^\[t\]\nk=.*$", "[t]\\nk=2", true, "[s]\nk=1\n[t]\nk=2\n")]
    [InlineData("/etc/x /etc/y", "/etc/([^/ ]+)", "/opt/&/\\1", true, "/opt//etc/x/x /opt//etc/y/y")]
    [InlineData("é [[:space:]] ~", "[[:space:]]+[~]", "|", true, "é [[:space:]]|")]
    [InlineData("tab\there", "\t", " ", false, "tab here")]
    public void Texts_are_replaced(string before, string find, string replace, bool regex, string after)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/fichier.conf", before);
        LinuxStepTrial.Bash($"chmod 4640 '{trial.In("/etc/fichier.conf")}'");
        trial.Run(LinuxStepTrial.Plan(l => l.Files.Edit.Add(new() { Path = trial.In("/etc/*.conf"), Find = find, Replace = replace, Regex = regex })));

        Assert.Equal(after, trial.Read("/etc/fichier.conf"));

        // Sans root, le noyau retire le bit « setuid » d'un fichier modifié.
        Assert.Equal(Environment.IsPrivilegedProcess ? "4640" : "640", trial.Mode("/etc/fichier.conf"));
    }

    [Fact]
    public void Absent_texts_warn_and_change_nothing()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/f", "un\n");
        var text = trial.Run(LinuxStepTrial.Plan(l =>
        {
            l.Files.Edit.Add(new() { Path = trial.In("/f"), Find = "deux", Replace = "trois" });
            l.Files.Edit.Add(new() { Path = trial.In("/g"), Find = "deux", Replace = "trois" });
        }));

        Assert.Contains("Texte introuvable dans " + trial.In("/f"), text);
        Assert.Contains("Introuvable : " + trial.In("/g"), text);
        Assert.Equal("un\n", trial.Read("/f"));
    }

    [Fact]
    public void Folders_are_merged_with_their_links_and_modes()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/source/outil", "#!/bin/sh\n").WithFile("/source/sous dossier/texte", "nouveau").WithFile("/image/opt/sous dossier/déjà là", "gardé").WithFile("/image/opt/sous dossier/texte", "ancien");
        File.CreateSymbolicLink(trial.In("/source/lien"), "outil");
        LinuxStepTrial.Bash($"chmod 750 '{trial.In("/image/opt/sous dossier")}'");
        trial.Run(LinuxStepTrial.Plan(l => l.Files.Copy.Add(new() { Source = trial.In("/source"), Path = trial.In("/image/opt"), Owner = LinuxStepTrial.Owner })));

        Assert.Equal("nouveau", trial.Read("/image/opt/sous dossier/texte"));
        Assert.Equal("gardé", trial.Read("/image/opt/sous dossier/déjà là"));
        Assert.Equal("outil", new FileInfo(trial.In("/image/opt/lien")).LinkTarget);
        Assert.Equal(["755", "644", "750"], new[] { "/outil", "/sous dossier/texte", "/sous dossier" }.Select(p => trial.Mode("/image/opt" + p)));
    }

    [Fact]
    public void Removed_then_copied_folders_are_replaced()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/source/neuf").WithFile("/image/app/vieux").WithFile("/image/app/garde/x").WithFile("/image/autre/y");
        var text = trial.Run(LinuxStepTrial.Plan(l =>
        {
            l.Files.Remove.AddRange([trial.In("/image/*"), "!" + trial.In("/image/app/garde")]);
            l.Files.Copy.Add(new() { Source = trial.In("/source"), Path = trial.In("/image/app"), Owner = LinuxStepTrial.Owner });
        }));

        Assert.Equal(["/image", "/image/app", "/image/app/garde", "/image/app/garde/x", "/image/app/neuf"], trial.All().Where(p => p.StartsWith("/image", StringComparison.Ordinal)));
        Assert.DoesNotContain("Introuvable", text);
    }

    /// <summary>Comme « cp » : le fichier garde son nom, et non celui de l'entrée qui le montre à l'étape.</summary>
    [Fact]
    public void Files_copied_onto_a_folder_go_into_it()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/source/logo.png", "neuf").WithFile("/image/pixmaps/autre.png", "autre").WithFile("/image/pixmaps/logo.png", "vieux");
        var text = trial.Run(LinuxStepTrial.Plan(l =>
        {
            l.Files.Copy.Add(new() { Source = trial.In("/source/logo.png"), Path = trial.In("/image/pixmaps"), Owner = LinuxStepTrial.Owner });
            l.Files.Copy.Add(new() { Source = trial.In("/source/logo.png"), Path = trial.In("/image/neuf"), Owner = LinuxStepTrial.Owner });
        }));

        Assert.Equal(
            ["/image", "/image/neuf", "/image/pixmaps", "/image/pixmaps/autre.png", "/image/pixmaps/logo.png"],
            trial.All().Where(p => p.StartsWith("/image", StringComparison.Ordinal)));
        Assert.Equal(("neuf", "autre", "neuf"), (trial.Read("/image/pixmaps/logo.png"), trial.Read("/image/pixmaps/autre.png"), trial.Read("/image/neuf")));
        Assert.DoesNotContain("Un dossier", text);
    }

    /// <summary>Un fichier d'une autre partie du preset ne prend jamais la place d'un dossier, ni un nom interne dans celui-ci.</summary>
    [Fact]
    public void Files_of_other_modules_never_land_in_a_folder()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/source", "copie").WithFile("/image/opt/logo/x");
        var script = LinuxFileScript.For([new LinuxFile { Path = "opt/logo", Source = trial.In("/source") }], string.Empty, "essai");
        var (code, text) = trial.Run(new LinuxScript { Name = "001-essai", Body = $"NTL_TARGET={LinuxShell.Quote(trial.In("/image"))}\n{script.Body}", Inputs = script.Inputs });

        Assert.NotEqual(0, code);
        Assert.Contains("Un dossier porte ce nom : /opt/logo", text);
        Assert.Equal(["/image", "/image/opt", "/image/opt/logo", "/image/opt/logo/x"], trial.All().Where(p => p.StartsWith("/image", StringComparison.Ordinal)));
    }

    [Fact]
    public void Lines_are_added_once()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/hosts", "127.0.0.1 localhost\r\nfin\r\nsans fin");
        var plan = LinuxStepTrial.Plan(l => l.Files.Write.Add(new() { Path = trial.In("/hosts"), Content = "10.0.0.1 srv\n", Append = true, Owner = LinuxStepTrial.Owner }));
        trial.Run(plan);
        trial.Run(plan);
        Assert.Equal("127.0.0.1 localhost\r\nfin\r\nsans fin\r\n10.0.0.1 srv\r\n", trial.Read("/hosts"));
    }

    [Fact]
    public void Links_and_permissions_are_applied()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/opt/d/s/f").WithFile("/opt/plein/f").WithFile("/opt/un").WithFile("/opt/deux");
        var text = trial.Run(LinuxStepTrial.Plan(l =>
        {
            l.Files.Links.AddRange([new() { Path = trial.In("/bin/x"), Target = "../opt/un" }, new() { Path = trial.In("/opt/plein"), Target = "un" }]);
            l.Files.Permissions.AddRange(
            [
                new() { Path = trial.In("/opt/d"), Mode = "0640", Recursive = true, Owner = LinuxStepTrial.Owner },
                new() { Path = trial.In("/opt/u*"), Mode = "u+x,go=" },
                new() { Path = trial.In("/opt/deux"), Mode = "2755" },
            ]);
        }));

        Assert.Equal("../opt/un", new FileInfo(trial.In("/bin/x")).LinkTarget);
        Assert.Contains("un dossier porte ce nom : " + trial.In("/opt/plein"), text);
        Assert.Equal(["750", "750", "640", "700", "2755"], new[] { "/opt/d", "/opt/d/s", "/opt/d/s/f", "/opt/un", "/opt/deux" }.Select(trial.Mode));
    }

    [Theory]
    [InlineData("0644", true)]
    [InlineData("4755", true)]
    [InlineData("u+rwX,o-w", true)]
    [InlineData("a=r", true)]
    [InlineData("g=u", true)]
    [InlineData("0888", false)]
    [InlineData("", false)]
    [InlineData("rwx", false)]
    public void Modes(string mode, bool valid) => Assert.Equal(valid, LinuxFileModule.IsMode(mode));

    [Theory]
    [InlineData("root:root", true)]
    [InlineData("1000", true)]
    [InlineData(":mail", true)]
    [InlineData("www-data:", false)]
    [InlineData("-R", false)]
    [InlineData("a b", false)]
    public void Owners(string owner, bool valid) => Assert.Equal(valid, LinuxFileModule.IsOwner(owner));

    [Theory]
    [InlineData(@"C:\source\app.conf", "/etc/", "/etc/app.conf")]
    [InlineData("/source/app/", "/opt/", "/opt/app")]
    [InlineData("/source/app", "/", "/")]
    [InlineData("/source/app", "/opt/app", "/opt/app")]
    public void Destinations(string source, string path, string expected) => Assert.Equal(expected, LinuxFileModule.Destination(new() { Source = source, Path = path }));
}
