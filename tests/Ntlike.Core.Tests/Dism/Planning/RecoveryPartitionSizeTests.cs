using Ntlike.Core.Catalog;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Deployment;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>Partition de récupération demandée, comparée avec Winre.wim tel qu'il sort de la construction.</summary>
public sealed class RecoveryPartitionSizeTests
{
    private const string Marker = "$NtlPartitionMb = ";

    private static PowerShellAction? Comparison(Action<Preset> change)
    {
        var preset = new Preset { BootImage = { ServiceWinRE = true } };
        change(preset);
        var context = TestContexts.Create(preset, kind: ImageTargetKind.WinRE);
        return ImagePlanner.Unmount(context).Last().Actions.OfType<PowerShellAction>().SingleOrDefault(a => a.Script.Contains(Marker, StringComparison.Ordinal));
    }

    private static void Answers(Preset preset, DiskLayoutKind layout, int? size = null)
    {
        preset.Unattend.Enabled = true;
        preset.Unattend.DiskLayout = layout;
        preset.Unattend.RecoveryPartitionSizeMb = size ?? preset.Unattend.RecoveryPartitionSizeMb;
    }

    [Fact]
    public void Plan_ComparesOnlyWhenARecoveryPartitionIsAskedFor()
    {
        Assert.Null(Comparison(p => p.BootImage.ServiceWinRE = false));
        Assert.Equal("0", Comparison(_ => { })!.Variable("NtlPartitionMb"));
        Assert.Equal("0", Comparison(p => Answers(p, DiskLayoutKind.UefiGpt))!.Variable("NtlPartitionMb"));
        Assert.Equal("0", Comparison(p => { Answers(p, DiskLayoutKind.UefiGptWithRecovery); p.Unattend.Enabled = false; })!.Variable("NtlPartitionMb"));

        var answers = Comparison(p => Answers(p, DiskLayoutKind.UefiGptWithRecovery))!;
        Assert.Equal(
            ("1024", "'fichier de réponses'", @"'C:\NTLike\Temp\global\recovery-size.txt'"),
            (answers.Variable("NtlPartitionMb"), answers.Variable("NtlPlaces"), answers.Variable("NtlSizeFile")));

        var both = Comparison(p =>
        {
            Answers(p, DiskLayoutKind.BiosMbrWithRecovery, 700);
            p.Deployment.Network.Enabled = true;
            p.Deployment.Network.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        })!;
        Assert.Equal(("700", "'fichier de réponses, kit réseau'"), (both.Variable("NtlPartitionMb"), both.Variable("NtlPlaces")));
    }

    [Fact]
    public void VirtualDisk_ReadsTheSizeOfTheServicedWinRE()
    {
        static string? File(bool service)
        {
            var preset = new Preset { BootImage = { ServiceWinRE = service }, Output = { VirtualDisk = { Enabled = true } } };
            var context = TestContexts.Create(preset, kind: null);
            var script = VirtualDiskPlanner.Create(context).SelectMany(s => s.Actions).OfType<PowerShellAction>().Single(a => a.Script.Contains("$NtlSizeMb = ", StringComparison.Ordinal));
            Assert.Equal("1024", script.Variable("NtlRecoveryMb"));
            return script.Variable("NtlRecoverySizeFile");
        }

        Assert.Equal(@"'C:\NTLike\Temp\global\recovery-size.txt'", File(service: true));
        Assert.Equal("$null", File(service: false));

        var context = TestContexts.Create(new Preset { BootImage = { ServiceWinRE = true }, Output = { VirtualDisk = { Enabled = true } } }, kind: null);
        Assert.Contains(@"C:\NTLike\Temp\global\recovery-size.txt", ImagePlanner.PrepareInstallImage(context).SelectMany(s => s.Actions).OfType<DeletePathAction>().Select(a => a.Path));
    }

    [Fact]
    public void Script_GivesTheTwoNumbersAndKeepsTheLargestSize()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var winre = ps.PathOf("Winre.wim");
        PowerShellRun Run(int megabytes, int partition)
        {
            using (var file = File.Create(winre))
            {
                file.SetLength((megabytes * 1024L * 1024L) - 10);
            }

            return ps.Run(
                EmbeddedTemplates.ReadText("Dism/RecoverySize.ps1") + "\nWrite-Output 'R:ok'",
                variables: new Dictionary<string, object?>
                {
                    ["NtlWinRe"] = winre,
                    ["NtlFreeMb"] = 250,
                    ["NtlPartitionMb"] = partition,
                    ["NtlPlaces"] = "fichier de réponses",
                    ["NtlSizeFile"] = ps.PathOf("global", "size.txt"),
                });
        }

        // Aucune étape n'a créé ce dossier quand le support contient déjà un install.wim.
        Assert.False(Directory.Exists(ps.PathOf("global")));
        var small = Run(900, 1024);
        small.AssertSucceeded();
        Assert.Contains("Partition de récupération de 1024 Mo (fichier de réponses) : indiquez 1150 Mo, WinRE en fait 900.", small.Output, StringComparison.Ordinal);
        var entry = Assert.Single(small.Output.Split('\n').Select(l => ReportEntry.TryParse(l.Trim())).OfType<ReportEntry>());
        Assert.Equal((ReportSections.Deployment, "Partition de récupération trop petite : 1024 Mo"), (entry.Section, entry.Name));
        Assert.Equal("1150 Mo nécessaires : Winre.wim en fait 900, et ses mises à jour demandent 250 Mo libres", entry.Detail);
        Assert.Equal("1150", File.ReadAllText(ps.PathOf("global", "size.txt")));

        var enough = Run(774, 1024);
        enough.AssertSucceeded();
        Assert.DoesNotContain("WARNING", enough.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("##ntlike", enough.Output, StringComparison.Ordinal);
        Assert.Equal("1150", File.ReadAllText(ps.PathOf("global", "size.txt")));
    }
}
