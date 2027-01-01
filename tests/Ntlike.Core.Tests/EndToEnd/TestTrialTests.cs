using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Conversion;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>
/// <c>tests/EndToEnd/Test-Trial.ps1</c> ne se lance que sur un vrai Windows avec Hyper-V : ce qu'il tient du programme et des fichiers
/// communs est contrôlé ici.
/// </summary>
public sealed class TestTrialTests
{
    /// <summary>Commandes de Windows que le script appelle, sur l'ordinateur ou dans la machine : absentes des autres systèmes.</summary>
    private const string WindowsCommands =
        "Add-PartitionAccessPath Confirm-SecureBootUEFI Dismount-DiskImage Get-AppxPackage Get-AppxProvisionedPackage Get-CimInstance Get-DiskImage Get-NetAdapter Get-Partition " +
        "Get-Service Get-Tpm Get-VHD Get-VM Get-VMDvdDrive Get-VMFirmware Get-VMHardDiskDrive Get-VMNetworkAdapter Get-VMSecurity Get-VMSwitch Get-Volume Get-WindowsImage Mount-DiskImage " +
        "New-VHD New-VM New-VMSwitch Remove-VM Remove-VMSwitch Set-VM Start-VM Stop-VM";

    private static readonly string Folder = PresetTestFiles.InRepo("tests", "EndToEnd");

    private static string Script => File.ReadAllText(Path.Combine(Folder, "Test-Trial.ps1"));

    [Fact]
    public void Script_is_valid_in_powershell_51()
    {
        Assert.True(File.ReadAllBytes(Path.Combine(Folder, "Test-Trial.ps1")) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(Script);
    }

    /// <summary>
    /// PowerShell ne distingue pas les majuscules : « $checks = … » dans le script remplaçait la liste des contrôles de Common.ps1, et le
    /// premier contrôle arrêtait tout.
    /// </summary>
    [Fact]
    public void Script_ReplacesNoVariableOfTheSharedFiles()
    {
        var shared = new[] { "Common.ps1", "Images.ps1" }
            .SelectMany(f => Regex.Matches(File.ReadAllText(Path.Combine(Folder, f)), @"\$script:(\w+)").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var written = Regex.Matches(Script, @"(?<![\w:`])\$(?:script:)?(\w+)[ \t]*(?:[-+*/]|\?\?)?=(?!=)|\bforeach[ \t]*\([ \t]*\$(\w+)[ \t]+in\b|\]\s*\$(\w+)\s*[,)=]", RegexOptions.IgnoreCase)
            .Select(m => m.Groups.Values.Skip(1).First(g => g.Success).Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("Checks", shared);
        Assert.Contains("awaited", written);
        Assert.Contains("WorkDirectory", written);
        Assert.Empty(written.Intersect(shared, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Une fonction appelée par une seule branche, et jamais écrite, n'arrête le script que le jour où cette branche est prise.</summary>
    [PowerShellFact]
    public void Script_CallsOnlyCommandsThatExist()
    {
        var run = PwshRunner.RunSeven("""
            $known = @{}
            $called = @{}
            foreach ($file in 'Test-Trial.ps1', 'Common.ps1', 'Images.ps1') {
                $tokens = $null
                $errors = $null
                $tree = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS $file), [ref] $tokens, [ref] $errors)
                foreach ($function in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) { $known[$function.Name] = $true }
                if ($file -eq 'Test-Trial.ps1') { foreach ($command in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] }, $true)) { $called["$($command.GetCommandName())"] = $true } }
            }
            foreach ($name in $env:WINDOWS -split ' ') { $known[$name] = $true }
            foreach ($name in $called.Keys | Sort-Object) { if ($name -and -not $known[$name] -and -not (Get-Command -Name $name -ErrorAction SilentlyContinue)) { "inconnue : $name" } }
            "appels : $($called.Count)"
            """, new Dictionary<string, string> { ["SCRIPTS"] = Folder, ["WINDOWS"] = WindowsCommands });

        Assert.True(run.Succeeded, run.Output);
        Assert.DoesNotContain("inconnue", run.Output);
        Assert.Matches(@"appels : \d{2,}", run.Output);
    }

    /// <summary>
    /// Ce que le script attend mot pour mot de NTLike (un moment de l'essai, un contrôle, un fichier de la machine) est encore écrit ainsi
    /// par le programme. Sinon il attendrait une phrase qui ne vient plus, ou chercherait un fichier sous un autre nom.
    /// </summary>
    [Theory]
    [InlineData("Trials/TrialRunner.cs", "Machine démarrée")]
    [InlineData("Trials/TrialRunner.cs", "Windows se prépare")]
    [InlineData("Trials/TrialRunner.cs", "Courant coupé pendant la post-installation")]
    [InlineData("Trials/TrialRunner.cs", "dans la machine")]
    [InlineData("Trials/TrialRunner.cs", "Contrôle dans la machine")]
    [InlineData("Trials/TrialRunner.cs", "Installation finie")]
    [InlineData("Trials/TrialRunner.cs", "Coupure de courant")]
    [InlineData("Trials/TrialRunner.cs", "Réinstallation")]
    [InlineData("Trials/TrialRunner.cs", "Machine virtuelle")]
    [InlineData("Trials/TrialChecks.cs", "Second disque intact")]
    [InlineData("Trials/TrialPlan.cs", "Second disque avec un fichier témoin")]
    [InlineData("Trials/TrialPlan.cs", "sur un second lecteur")]
    [InlineData("Trials/TrialIssues.cs", "NTL-VM-013")]
    [InlineData("Trials/ITrialHost.cs", "systeme.vhdx")]
    [InlineData("Trials/ITrialHost.cs", "donnees.vhdx")]
    [InlineData("Trials/ITrialHost.cs", "reponses.iso")]
    [InlineData("Trials/HyperVTrialHost.cs", "essai.json")]
    [InlineData("Templates/Trials/HyperV.ps1", "temoin.bin")]
    [InlineData("Templates/Trials/HyperV.ps1", "Sans puce TPM")]
    [InlineData("Templates/Trials/HyperV.ps1", "##ntlike-trial ")]
    [InlineData("Templates/Trials/HyperV.ps1", @"C:\Windows\Temp\NTLike-Essai-")]
    [InlineData("Reports/BuildIdentity.cs", @"\SOFTWARE\NTLike\Build")]
    public void Script_AwaitsOnlyWordsTheProgramWrites(string file, string words)
    {
        var script = Script;
        Assert.True(script.Contains(words, StringComparison.Ordinal) || script.Contains(Regex.Escape(words), StringComparison.Ordinal), $"Le script n'attend plus « {words} ».");
        Assert.Contains(words, File.ReadAllText(PresetTestFiles.InRepo(["src", "Ntlike.Core", .. file.Split('/')])), StringComparison.Ordinal);
    }

    /// <summary>
    /// DISM montre le nom traduit d'une édition, et l'image en porte un autre : le script lit les deux dans l'image, et celui de NTLike, le même
    /// que DISM, doit en être.
    /// </summary>
    [PowerShellFact]
    public void Script_ReadsInTheImageTheNameNtlikePlans_BesideTheOneDismShows()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-essai-");
        try
        {
            // Image faite avec wimtools : le nom que porte sa deuxième édition devient autre que celui qu'elle montre, à longueur égale.
            // Sa description est cherchée où l'en-tête la dit : le fichier en garde une ancienne copie.
            const string Shown = "Windows 11 Professionnel", Carried = "Windows 11 Pro (English)";
            var bytes = File.ReadAllBytes(ConversionTestKit.Data("install.wim"));
            var start = (int)BitConverter.ToInt64(bytes, 80);
            var at = start + bytes.AsSpan(start).IndexOf(Encoding.Unicode.GetBytes($"<NAME>{Shown}</NAME>"));
            Assert.True(at > start && Shown.Length == Carried.Length);
            Encoding.Unicode.GetBytes($"<NAME>{Carried}</NAME>").CopyTo(bytes, at);
            var image = Path.Combine(folder.FullName, "install.wim");
            File.WriteAllBytes(image, bytes);

            var run = PwshRunner.RunSeven("""
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $tokens = $null
                $errors = $null
                $tree = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-Trial.ps1'), [ref] $tokens, [ref] $errors)
                foreach ($part in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Read-WimName' }, $false)) { . ([scriptblock]::Create($part.Extent.Text)) }
                foreach ($Index in 2, 3, 4) { "$Index : $(@(Read-WimName $env:IMAGE) -join ' | ')" }
                """, new Dictionary<string, string> { ["SCRIPTS"] = Folder, ["IMAGE"] = image });

            Assert.True(run.Succeeded, run.Output);
            Assert.Equal([$"2 : {Carried} | {Shown}", "3 : Windows 11 Entreprise", "4 :"], run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()));
            var planned = Assert.Single(WimEditions.Read(image)!, e => e.Index == 2);
            Assert.Equal((Shown, Carried), (planned.Name, planned.ImageName));
            Assert.Contains("$script:edition.Names -contains", Script, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Les presets que le script écrit se chargent sans propriété inconnue, le plan de celui qu'il construit tient les étapes qu'il y
    /// cherche, et une machine conforme donne les contrôles qu'il attend, sous les noms qu'il leur donne.
    /// </summary>
    [PowerShellFact]
    public void Presets_AreLoaded_Planned_AndCheckedUnderTheNamesTheScriptAwaits()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-essai-");
        try
        {
            var run = PwshRunner.RunSeven("""
                Set-StrictMode -Version Latest
                . (Join-Path $env:SCRIPTS 'Common.ps1')
                . (Join-Path $env:SCRIPTS 'Images.ps1')
                $tokens = $null
                $errors = $null
                $tree = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-Trial.ps1'), [ref] $tokens, [ref] $errors)
                $Index = 1
                $Quick = $false
                $WorkDirectory = $env:PRESETS
                $script:language = 'fr-FR'
                $script:memory = 4096
                $script:hasTpm = $true
                foreach ($part in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($args[0].Left)" -eq '$keyboards' }, $false)) { . ([scriptblock]::Create($part.Extent.Text)) }
                foreach ($part in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -in 'New-TrialPreset', 'New-ImagePart' }, $false)) { . ([scriptblock]::Create($part.Extent.Text)) }
                foreach ($call in $tree.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] -and $args[0].GetCommandName() -eq 'New-TrialPreset' }, $true)) { $null = . ([scriptblock]::Create($call.Extent.Text)) }
                """, new Dictionary<string, string> { ["SCRIPTS"] = Folder, ["PRESETS"] = folder.FullName });
            Assert.True(run.Succeeded, run.Output);

            var presets = folder.GetFiles("*.ntlike.json").ToDictionary(f => f.Name[..^".ntlike.json".Length], f => PresetSerializer.LoadFile(f.FullName));
            Assert.Equal(["autre", "petit", "poste", "poste-reseau"], presets.Keys.Order(StringComparer.Ordinal));
            Assert.All(presets.Values, loaded =>
            {
                Assert.DoesNotContain(loaded.Issues, i => i.Code is PresetIssueCodes.UnknownProperty or "NTL-PRESET-011");
                Assert.DoesNotContain(PresetValidator.Validate(loaded.Preset), i => i.Severity == IssueSeverity.Error);
            });

            var script = Script;
            IReadOnlyList<string> List(string name) => [.. Regex.Matches(Regex.Match(script, $@"(?m)^\s*\${name} = ((?:.*,\r?\n)*.+)").Groups[1].Value, "'((?:[^']|'')+)'").Select(m => m.Groups[1].Value.Replace("''", "'"))];
            var request = TestContexts.IsoRequest(1);
            request.IsoOutputPath = @"D:\essai\poste.iso";
            var steps = new PlanBuilder().Build(presets["poste"].Preset, request).Steps;
            Assert.Equal(6, List("awaitedSteps").Count);
            Assert.All(List("awaitedSteps"), name => Assert.Contains(steps, s => s.Id.Split(':')[1] == name));

            const string Iso = @"D:\essai\poste.iso", Disk = @"D:\essai\systeme.vhdx";
            var inputs = new InMemoryPlanInputs().AddFile(Iso, 5L << 30).AddFile(Disk, 5L << 30)
                .SetEditions(Iso, new Ntlike.Core.Imaging.WimImageInfo { Index = 1, Name = "Windows 11 Entreprise", EditionId = "EnterpriseEval", Languages = ["fr-FR"], DefaultLanguage = "fr-FR" });
            IEnumerable<TrialCheck> Checks(string preset, string image, TrialScenario scenario) => TrialChecks.Windows(
                TrialPlanner.Create(new TrialRequest { Image = image, Preset = presets[preset].Preset, Build = image == Iso ? new BuildJournal { Workspace = @"D:\essai\travail", Id = "B1" } : null, User = image == Iso ? null : "Testeur", Layout = new WorkspaceLayout(@"D:\essai\travail") }, inputs),
                scenario,
                new TrialFacts
                {
                    Name = "ESSAI-VM",
                    Edition = "EnterpriseEval",
                    BuildId = "B1",
                    Size = 80L << 30,
                    Free = 60L << 30,
                    SystemLocale = "fr-FR",
                    UserLocale = "fr-FR",
                    TimeZone = "Romance Standard Time",
                    Languages = ["fr-FR"],
                    Accounts = [new("Testeur", true, true)],
                    SecretsSearched = 1,
                    Report = """{"format":1,"kind":"ntlike-computer","verdict":"right","name":{"current":"ESSAI-VM","expected":"ESSAI-VM"},"software":[{"name":"Commande","state":"succeeded","seconds":8}],"phases":[{"name":"PostSetup","seconds":60}]}""",
                    Comparison = """{"kind":"ntlike-installed"}""",
                });
            string Key(TrialCheck check) => $"{check.Section} / {check.Name}";

            var right = Checks("poste", Iso, TrialScenario.TwoDisks).Where(c => c.State == TrialCheckState.Right).Select(Key).ToList();
            Assert.Equal(10, List("awaited").Count);
            Assert.Equal(2, List("awaitedOfBuild").Count);
            Assert.All([.. List("awaited"), .. List("awaitedOfBuild")], name => Assert.Contains(name, right));
            Assert.Equal(["Nom et domaine / Nom"], Checks("autre", Disk, TrialScenario.Normal).Where(c => c.State == TrialCheckState.Failed).Select(Key));
            Assert.Equal("Disques / Second disque intact", Key(TrialChecks.DataDisk("a", "a")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
