using System.Text.Json.Nodes;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Édition et clé d'un ordinateur simulé : vérification avant écriture, compte SYSTEM, secret.</summary>
public sealed class InstalledEditionScriptTests
{
    private const string Private = "ABCDE-FGHJK-MNPQR-TVWXY-23467";

    private static readonly string Education = ProductKeyCatalog.FindGvlk("Education", 26200)!.Key;

    private static Preset Preset(string? edition, string? key = null) => new() { Name = "Poste", Settings = new SystemSettingsOptions { Edition = edition, ProductKey = key } };

    private static InstalledSandbox Pc(string[] keys, bool throws = false, int status = 4, params int[] after)
    {
        var pc = new InstalledSandbox();
        pc.State["licensing"] = new JsonObject
        {
            ["status"] = status,
            ["throws"] = throws,
            ["keys"] = new JsonArray([.. keys.Select(k => JsonValue.Create(k))]),
            ["next"] = new JsonArray(),
            ["after"] = new JsonArray([.. after.Select(a => JsonValue.Create(a))]),
        };
        return pc;
    }

    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheEditionChanges_AfterWindowsAcceptedTheKey(bool throws)
    {
        using var pc = Pc([Education], throws, 4, 1, 2, 3);

        var difference = Assert.Single(pc.Compare(Preset("Education")).Differences);
        Assert.Equal(("Édition", "Education", "Professional"), (difference.Name, difference.Expected, difference.Actual));
        Assert.DoesNotContain("Method", pc.Calls, StringComparison.Ordinal);

        var run = pc.Run(Preset("Education"), "Apply", "-Section edition -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Equal("Professional vers Education ; Windows redémarre dans les deux heures", Assert.Single(InstalledSandbox.ReportOf(run)).Detail);
        Assert.Equal(["CheckApplicabilityMethod", "CheckApplicabilityMethod", "UpgradeEditionWithProductKeyMethod"], Methods(pc));
    }

    [UnixPowerShellTheory]
    [InlineData(true, "La clé ne convient pas")]
    [InlineData(false, "réponse 0")]
    public void AKeyThatDoesNotFit_ChangesNothing(bool throws, string reason)
    {
        using var pc = Pc([], throws);

        var run = pc.Run(Preset("Education"), "Apply", "-Section edition -Report");

        Assert.Equal($"Windows refuse cette clé pour changer d'édition ({reason})", Assert.Single(InstalledSandbox.ReportOf(run), r => r.Status == ReportStatus.Refused).Detail);
        Assert.DoesNotContain("UpgradeEditionWithProductKeyMethod", Methods(pc));
    }

    /// <summary>« edition-check », lancé par SYSTEM (Test-Host.ps1) : la réponse de Windows, sans rien changer.</summary>
    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheKeyCanBeCheckedAlone(bool applicable)
    {
        using var pc = Pc(applicable ? [Education] : []);
        pc.State["isSystem"] = true;
        var output = pc.PathOf("reponse.json");

        var run = pc.Run(Preset("Education"), "System", $"-Section edition-check -Output \"{output}\"");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(applicable, JsonNode.Parse(File.ReadAllText(output))!["applicable"]!.GetValue<bool>());
        Assert.Equal(["CheckApplicabilityMethod", "CheckApplicabilityMethod"], Methods(pc));
    }

    [UnixPowerShellFact]
    public void AChangeAlreadyRunning_IsLeftAlone_AndAFailure_IsSaid()
    {
        using (var pc = Pc([Education], status: 2))
        {
            var run = pc.Run(Preset("Education"), "Apply", "-Section edition -Report");
            Assert.True(run.ExitCode == 0, run.Output + run.Error);
            Assert.Contains("en cours : ne redémarrez pas", run.Output, StringComparison.Ordinal);
            Assert.Empty(Methods(pc));
        }

        using (var pc = Pc([Education], false, 0, 0, 1, 0))
        {
            var run = pc.Run(Preset("Education"), "Apply", "-Section edition -Report");
            Assert.Equal("Windows n'a pas pu changer d'édition", Assert.Single(InstalledSandbox.ReportOf(run)).Detail);
        }
    }

    [UnixPowerShellFact]
    public void APrivateKey_ReachesSystem_AndIsNeverShown()
    {
        using var pc = Pc([Private], false, 4, 3);
        var preset = Preset("Education", Private);
        Assert.DoesNotContain(Private, InstalledScript.Generate(preset), StringComparison.Ordinal);
        var secret = pc.Write("cle.secrets", $"productKey={Private}\r\n");

        var run = pc.Run(preset, "Apply", $"-Section edition -Report -SecretFile '{secret}'");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("UpgradeEditionWithProductKeyMethod 23467", pc.Calls, StringComparison.Ordinal);
        Assert.DoesNotContain(Private, run.Output + run.Error + pc.Calls, StringComparison.Ordinal);
        Assert.False(File.Exists(secret));
        Assert.DoesNotContain(Directory.GetFiles(pc.PathOf(), "*", SearchOption.AllDirectories), f => Path.GetFileName(f) != "etat.json" && File.ReadAllText(f).Contains(Private, StringComparison.Ordinal));
    }

    /// <summary>La clé du fichier de réponses remplace celle de l'image : le rapport d'un poste installé ne compare pas l'autre.</summary>
    [Fact]
    public void AnImageWhoseAnswerFileHasAnotherKey_DoesNotCompareItsOwn()
    {
        var professional = ProductKeyCatalog.FindGvlk("Professional", 26200)!.Key;
        var preset = Preset("Professional", professional);
        preset.Unattend.Enabled = true;
        const string installs = "\"installs\":true";
        Assert.Contains(installs, InstalledScript.ForImage(preset), StringComparison.Ordinal);
        preset.Unattend.ProductKey = professional.ToLowerInvariant();
        Assert.Contains(installs, InstalledScript.ForImage(preset), StringComparison.Ordinal);

        preset.Unattend.ProductKey = Private;
        Assert.DoesNotContain(installs, InstalledScript.ForImage(preset), StringComparison.Ordinal);
        Assert.Contains("\"edition\":{\"id\":\"Professional\"", InstalledScript.ForImage(preset), StringComparison.Ordinal);
        Assert.Contains(installs, InstalledScript.Generate(preset), StringComparison.Ordinal);
        preset.Unattend.Enabled = false;
        Assert.Contains(installs, InstalledScript.ForImage(preset), StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void TheScriptAlone_NamesWhatItDoesNotDo()
    {
        // Sans la clé de l'organisation, puis sur Windows Server.
        using (var pc = Pc([Private]))
        {
            var run = pc.Run(Preset("Education", Private), "Apply");
            Assert.Contains("Non fait par ce script : Édition Education.", run.Output, StringComparison.Ordinal);
            Assert.Equal(10, run.ExitCode);
            Assert.Contains("Non fait par ce script : Clé de produit.", pc.Run(Preset(null, Private), "Apply").Output, StringComparison.Ordinal);
            Assert.Empty(Methods(pc));
        }

        using (var pc = new InstalledSandbox())
        {
            pc.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", "Server");
            pc.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "ServerStandard");
            Assert.Contains("Non fait par ce script : Édition ServerDatacenter.", pc.Run(Preset("ServerDatacenter"), "Apply").Output, StringComparison.Ordinal);
            Assert.Empty(Methods(pc));
        }
    }

    [UnixPowerShellFact]
    public void AKeyAlone_IsInstalled_ThenRecognizedByItsLastCharacters()
    {
        using var pc = new InstalledSandbox();
        var key = ProductKeyCatalog.FindGvlk("Professional", 26200)!.Key;
        var preset = Preset("Professional", key);
        Assert.Equal(("Clé de produit", "aucune"), pc.Compare(preset).Differences.Select(d => (d.Name, d.Actual)).Single());

        var run = pc.Run(preset, "Apply", "-Section edition -Report");
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(["InstallProductKey"], Methods(pc));
        Assert.True(pc.Compare(preset).IsCompliant);

        // Une clé que Windows refuse.
        var other = ProductKeyCatalog.All.Single(e => e.Name == "Windows Server 2016 Essentials").Key;
        pc.State["refused"] = new JsonArray(other);
        var refused = Assert.Single(InstalledSandbox.ReportOf(pc.Run(Preset(null, other), "Apply", "-Section edition -Report")));
        Assert.Equal("clé refusée (0xC004F042)", refused.Detail);
        Assert.Equal("Professional", pc.Registry.Single(l => l.Contains("\tEditionID\t", StringComparison.Ordinal)).Split('\t')[3]);
    }

    /// <summary>Une clé publique est celle d'une édition : même seule, ou à côté d'une autre édition, elle passe par le changement contrôlé.</summary>
    [UnixPowerShellTheory]
    [InlineData(null)]
    [InlineData("Professional")]
    public void APublicKeyOfAnotherEdition_ChangesTheEdition_AfterTheCheck(string? edition)
    {
        using var pc = Pc([Education], false, 4, 3);
        var preset = Preset(edition, Education);
        Assert.Equal(("Édition", "Education", "Professional"), pc.Compare(preset).Differences.Select(d => (d.Name, d.Expected, d.Actual)).Single());

        var run = pc.Run(preset, "Apply", "-Section edition -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Equal(["CheckApplicabilityMethod", "CheckApplicabilityMethod", "UpgradeEditionWithProductKeyMethod"], Methods(pc));
    }

    [UnixPowerShellTheory]
    [InlineData("Enterprise", true)]
    [InlineData("Professional", false)]
    public void APrivateKeyThatChangedTheEdition_IsTold(string after, bool told)
    {
        using var pc = new InstalledSandbox();
        pc.State["keyEdition"] = after;
        var run = pc.Run(Preset(null, Private), "Apply", $"-Section edition -Report -SecretFile '{pc.Write("cle.secrets", $"productKey={Private}\r\n")}'");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(told, run.Output.Contains("La clé a changé l'édition de Windows : Professional vers Enterprise.", StringComparison.Ordinal));
    }

    /// <summary>Terminé et en attente du redémarrage : rien ne recommence. Un ancien changement affiche le même état, sans redémarrage en attente.</summary>
    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFinishedChange_WaitsForItsRestart(bool pending)
    {
        using var pc = Pc([Education], false, 3, 3);
        if (pending)
        {
            pc.Key(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        }

        var run = pc.Run(Preset("Education"), "Apply", "-Section edition -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Equal(pending ? 0 : 3, Methods(pc).Length);
    }

    /// <summary>Les mises à jour prolongées (ESU) ajoutent une clé à côté de celle de Windows.</summary>
    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheKeyOfAnAddOn_IsNotTheKeyOfWindows(bool addon)
    {
        using var pc = new InstalledSandbox();
        var key = ProductKeyCatalog.FindGvlk("Professional", 26200)!.Key;
        pc.State["cim"] = new JsonObject
        {
            ["SoftwareLicensingProduct"] = new JsonArray(new JsonObject { ["PartialProductKey"] = "ESU22", ["LicenseIsAddon"] = addon }, new JsonObject { ["PartialProductKey"] = key[24..], ["LicenseIsAddon"] = false }),
        };
        Assert.True(pc.Compare(Preset(null, key)).IsCompliant);
        Assert.Equal(addon ? "…" + key[24..] : "…ESU22", pc.Compare(Preset(null, ProductKeyCatalog.All.Single(e => e.Name == "Windows Server 2016 Essentials").Key)).Differences.Single().Actual);
    }

    /// <summary>
    /// Windows peut écrire dans ses journaux les paramètres des commandes (événement 4103) et le texte des scripts (4104) : aucune commande ne
    /// reçoit un secret, même celle d'une fonction de ce script.
    /// </summary>
    [UnixPowerShellFact]
    public void NoCommandReceivesASecret()
    {
        using var ps = new PowerShellHarness();
        var script = ps.CreateFile(InstalledScript.Generate(Preset("Education", Private)), "script.ps1");
        var run = ps.RunScript($$"""
            $errors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile('{{script}}', [ref]$null, [ref]$errors)
            if ($errors) { $errors }
            $names = @('script:NtlKey', 'NtlKey', 'NtlSecrets', 'bytes', 'secret')
            foreach ($command in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)) {
                foreach ($element in $command.CommandElements) {
                    if ($element -is [System.Management.Automation.Language.ScriptBlockExpressionAst]) { continue }
                    foreach ($v in $element.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {
                        if ($names -contains $v.VariablePath.UserPath) { $command.Extent.Text }
                    }
                }
            }
            """);
        Assert.Equal(string.Empty, run.Output.Trim());
    }

    private static string[] Methods(InstalledSandbox pc) => [.. pc.Calls.Split('\n').Select(l => l.Split(' ')[0]).Where(l => l.EndsWith("Method", StringComparison.Ordinal) || l == "InstallProductKey")];
}
