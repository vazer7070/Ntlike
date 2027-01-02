using System.Text.Json.Nodes;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Media;

namespace Ntlike.Core.Tests.Installed;

/// <summary>
/// Windows éteint : un disque ou un disque virtuel. DISM charge lui-même ses ruches et refuse tant qu'un autre programme les tient ; aucune
/// commande n'agit sur le Windows démarré.
/// </summary>
public sealed class InstalledOffScriptTests
{
    private const string Packages = InstalledLanguageScriptTests.Packages;

    private const string LongPaths = @"SYSTEM\ControlSet001\Control\FileSystem";

    /// <summary>Un disque qui diffère du preset sur chaque section, et le preset.</summary>
    private static Preset Fill(InstalledSandbox pc)
    {
        pc.Add("provisioned", "Clipchamp.Clipchamp_4.0_neutral_~_yxz26nhyzhsrt");
        pc.Add("provisioned", "Microsoft.WindowsCalculator_11_neutral_~_8wekyb3d8bbwe");
        pc.Add("capabilities", State("Name", "App.StepsRecorder~~~~0.0.1.0", "Installed"));
        pc.Add("capabilities", State("Name", "OpenSSH.Server~~~~0.0.1.0", "NotPresent"));
        pc.Add("features", State("FeatureName", "SMB1Protocol", "Enabled"));
        pc.Add("features", State("FeatureName", "TelnetClient", "Disabled"));
        pc.Add("drivers", new JsonObject { ["Driver"] = "oem3.inf", ["OriginalFileName"] = @"E:\Windows\System32\DriverStore\FileRepository\jeu.inf_amd64_1\jeu.inf" });
        pc.Number(Packages + "Microsoft-Windows-Kernel-LA57-FoD-Package~31bf3856ad364e35~amd64~~10.0.1", "CurrentState", 112);
        foreach (var tag in new[] { "fr-FR", "es-ES" })
        {
            pc.Number($"{Packages}Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~{tag}~10.0.26100.1", "CurrentState", 112);
        }

        pc.Number(@"SYSTEM\ControlSet001\Services\DiagTrack", "Start", 2);
        pc.Number(@"SYSTEM\ControlSet001\Services\DiagTrack", "Type", 16);
        pc.Number(@"SYSTEM\ControlSet001\Services\Spooler", "Start", 2);
        pc.Number(LongPaths, "LongPathsEnabled", 0);
        pc.CreateFile(@"Program Files\Jeu\jeu.exe");
        pc.CreateFile(@"Windows\System32\Tasks\Jeu\Maj");
        pc.SwitchOff();
        var preset = new Preset
        {
            Name = "Poste",
            Components = new ComponentOptions
            {
                RemoveAppx = ["Clipchamp.Clipchamp"],
                RemoveCapabilities = ["App.StepsRecorder*"],
                DisableFeatures = ["SMB1Protocol"],
                RemovePackages = ["Microsoft-Windows-Kernel-LA57-FoD*"],
                RemovePaths = [@"Program Files\Jeu"],
                RemoveTasks = [@"\Jeu\*"],
            },
            Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"], EnableFeatures = ["TelnetClient"] },
            Services = new ServiceOptions { Remove = ["DiagTrack"], Changes = [new ServiceChange { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] },
            Registry = new RegistryOptions { Tweaks = ["system.enable-long-paths"] },
        };
        preset.Languages.Remove = ["es-ES"];
        preset.Drivers.RemoveDrivers = ["jeu.inf"];
        return preset;
    }

    private static JsonObject State(string key, string name, string state) => new() { [key] = name, ["State"] = state };

    private static string[] Lines(InstalledComparison comparison) =>
        [.. comparison.Differences.Select(d => $"{d.Kind.ToString().ToLowerInvariant()} {d.Name.Replace('/', '\\')}")];

    [UnixPowerShellFact]
    public void EverySection_IsCompared_ThenCorrected()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);

        var before = pc.Compare(preset);

        Assert.Empty(before.Notes);
        Assert.False(before.Incomplete);
        Assert.Equal(("PC-12", "26200.6584"), (before.Computer.Name, before.Computer.Version));
        Assert.Equal(
            [
                "present Clipchamp.Clipchamp",
                "present App.StepsRecorder~~~~0.0.1.0",
                "missing OpenSSH.Server~~~~0.0.1.0",
                "different SMB1Protocol",
                "different TelnetClient",
                "present Espagnol (Espagne) (es-ES)",
                "present Microsoft-Windows-Kernel-LA57-FoD-Package~31bf3856ad364e35~amd64~~10.0.1",
                "present Program Files\\Jeu",
                "present \\Jeu\\Maj",
                "present DiagTrack",
                "different Spooler",
                "present jeu.inf (oem3.inf)",
                "different Activer les chemins longs",
            ],
            Lines(before));
        Assert.True(pc.Exists(@"Program Files\Jeu\jeu.exe"));

        var run = pc.Run(preset, "Apply", "-Report -Computer PC-12");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.DoesNotContain(InstalledSandbox.ReportOf(run), e => e.Status == ReportStatus.Refused);
        Assert.DoesNotContain("Clipchamp", pc.State["provisioned"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("WindowsCalculator", pc.State["provisioned"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("retire le pilote oem3.inf\n", pc.Calls, StringComparison.Ordinal);
        Assert.DoesNotContain("sc ", pc.Calls, StringComparison.Ordinal);
        Assert.False(pc.Exists(@"Program Files\Jeu"));
        Assert.Contains($"{LongPaths}\tLongPathsEnabled\td\t1", pc.Registry);

        var after = pc.Compare(preset);
        Assert.True(after.IsCompliant, string.Join('\n', Lines(after).Concat(after.Notes)));
    }

    /// <summary>DISM rend quelquefois les ruches un instant après avoir fini : elles sont demandées de nouveau.</summary>
    [UnixPowerShellFact]
    public void Hives_ThatDismGivesBackLate_AreWaitedFor()
    {
        using var pc = new InstalledSandbox();
        pc.Add("provisioned", "Clipchamp.Clipchamp_4.0_neutral_~_yxz26nhyzhsrt");
        pc.Number(@"SYSTEM\ControlSet001\Services\Spooler", "Start", 2);
        pc.SwitchOff(held: 2);

        var result = pc.Compare(Small());

        Assert.False(result.Incomplete);
        Assert.Equal(["present Clipchamp.Clipchamp", "different Spooler"], Lines(result));
    }

    /// <summary>Des ruches que Windows ne rend plus : ce qui se lit dans le registre est dit non lu, jamais conforme ni différent.</summary>
    [UnixPowerShellFact]
    public void Hives_ThatNeverComeBack_LeaveTheRestUnread()
    {
        using var pc = new InstalledSandbox();
        pc.Add("provisioned", "Clipchamp.Clipchamp_4.0_neutral_~_yxz26nhyzhsrt");
        pc.Number(@"SYSTEM\ControlSet001\Services\Spooler", "Start", 2);
        pc.SwitchOff(held: 1000);

        var result = pc.Compare(Small());

        Assert.True(result.Incomplete);
        Assert.Empty(result.Differences);
        Assert.Equal("PC-12", result.Computer.Name);
        Assert.Equal(2, result.Notes.Count);
        foreach (var section in new[] { "applications", "registre" })
        {
            Assert.Contains(result.Notes, n => n.StartsWith($"Non lu, {section} : ", StringComparison.Ordinal) && n.Contains("used by another process", StringComparison.Ordinal));
        }

        // Au rapport d'une correction, la partie est refusée : sans sa ligne, l'étape se dirait faite.
        var run = pc.Run(Small(), "Apply", "-Report");
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(
            [(ReportSections.Components, ReportStatus.Refused, "Applications"), (ReportSections.Settings, ReportStatus.Refused, "Registre")],
            InstalledSandbox.ReportOf(run).Select(e => (e.Section, e.Status, e.Name)));
    }

    private static Preset Small() => new()
    {
        Name = "Poste",
        Components = new ComponentOptions { RemoveAppx = ["Clipchamp.Clipchamp"] },
        Services = new ServiceOptions { Changes = [new ServiceChange { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] },
    };

    /// <summary>« /Get-Intl » lit aussi les ruches : sa réponse passe avant celle du registre, qui ne dit que la langue d'installation.</summary>
    [UnixPowerShellFact]
    public void TheLanguageOfTheSystem_IsReadByDism()
    {
        using var pc = new InstalledSandbox();
        pc.Text(@"SYSTEM\ControlSet001\Control\Nls\Language", "InstallLanguage", "0409");
        pc.SwitchOff();
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Default = "de-DE";

        var result = pc.Compare(preset);

        var difference = Assert.Single(result.Differences);
        Assert.Equal(("Langue du système", "de-DE", "fr-FR"), (difference.Name, difference.Expected, difference.Actual));
    }
}
