using System.Reflection;
using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

public class PostSetupAnalyzerTests
{
    [Theory]
    [InlineData(PostSetupIssueCodes.SourceNotFound, IssueSeverity.Error, "source-introuvable")]
    [InlineData(PostSetupIssueCodes.SourceNotFound, IssueSeverity.Error, "dossier-introuvable")]
    [InlineData(PostSetupIssueCodes.SourceNotHttps, IssueSeverity.Warning, "url-http")]
    [InlineData(PostSetupIssueCodes.SourceNotHttps, IssueSeverity.Error, "url-ftp")]
    [InlineData(PostSetupIssueCodes.SourceRequired, IssueSeverity.Error, "source-absente")]
    [InlineData(PostSetupIssueCodes.PackageIdRequired, IssueSeverity.Error, "paquet-sans-id")]
    [InlineData(PostSetupIssueCodes.SourceIgnored, IssueSeverity.Warning, "source-ignoree")]
    [InlineData(PostSetupIssueCodes.UnexpectedExtension, IssueSeverity.Warning, "extension")]
    [InlineData(PostSetupIssueCodes.ExeWithoutArguments, IssueSeverity.Warning, "exe-sans-arguments")]
    [InlineData(PostSetupIssueCodes.RedundantMsiArguments, IssueSeverity.Info, "msi-redondant")]
    [InlineData(PostSetupIssueCodes.NetworkWithoutWait, IssueSeverity.Warning, "reseau-sans-attente")]
    [InlineData(PostSetupIssueCodes.WingetAsSystem, IssueSeverity.Info, "winget-system")]
    [InlineData(PostSetupIssueCodes.CommandWithoutCommandLine, IssueSeverity.Error, "commande-vide")]
    [InlineData(PostSetupIssueCodes.ScriptWithoutContent, IssueSeverity.Error, "script-vide")]
    [InlineData(PostSetupIssueCodes.ScriptNotFound, IssueSeverity.Error, "script-introuvable")]
    [InlineData(PostSetupIssueCodes.ScriptPathAndContent, IssueSeverity.Warning, "script-chemin-et-contenu")]
    [InlineData(PostSetupIssueCodes.ScriptWithoutBom, IssueSeverity.Warning, "script-sans-bom")]
    [InlineData(PostSetupIssueCodes.CmdUtf8, IssueSeverity.Info, "cmd-utf8")]
    [InlineData(PostSetupIssueCodes.InvalidSha256, IssueSeverity.Error, "sha256")]
    [InlineData(PostSetupIssueCodes.CopyWholeFolderWithUrl, IssueSeverity.Warning, "dossier-entier-url")]
    [InlineData(PostSetupIssueCodes.InvalidLogDirectory, IssueSeverity.Warning, "journaux-unc")]
    [InlineData(PostSetupIssueCodes.InvalidLogDirectory, IssueSeverity.Warning, "journaux-relatif")]
    [InlineData(PostSetupIssueCodes.InvalidLogDirectory, IssueSeverity.Warning, "journaux-caracteres")]
    [InlineData(PostSetupIssueCodes.RunOnceFallback, IssueSeverity.Info, "runonce")]
    [InlineData(PostSetupIssueCodes.SecretForEveryUser, IssueSeverity.Warning, "secret-utilisateur")]
    [InlineData(PostSetupIssueCodes.SecretForEveryUser, IssueSeverity.Warning, "extrait-secret-utilisateur")]
    [InlineData(PostSetupIssueCodes.PackageManagerInUserContext, IssueSeverity.Warning, "winget-utilisateur")]
    [InlineData(PostSetupIssueCodes.PackageManagerInUserContext, IssueSeverity.Warning, "chocolatey-utilisateur")]
    [InlineData(PostSetupIssueCodes.MsixPerUser, IssueSeverity.Info, "msix-utilisateur")]
    [InlineData(PostSetupIssueCodes.EmptySuccessExitCodes, IssueSeverity.Warning, "codes-vides")]
    [InlineData(PostSetupIssueCodes.MissingName, IssueSeverity.Info, "sans-nom")]
    [InlineData(PostSetupIssueCodes.MissingName, IssueSeverity.Info, "script-sans-nom")]
    [InlineData(PostSetupIssueCodes.ArgumentsIgnored, IssueSeverity.Warning, "arguments-msix")]
    [InlineData(PostSetupIssueCodes.ArgumentsIgnored, IssueSeverity.Warning, "packageid-exe")]
    [InlineData(PostSetupIssueCodes.ArgumentsIgnored, IssueSeverity.Warning, "sha256-paquet")]
    [InlineData(PostSetupIssueCodes.VersionIgnored, IssueSeverity.Warning, "version-exe")]
    [InlineData(PostSetupIssueCodes.InvalidPackageId, IssueSeverity.Error, "id-invalide")]
    [InlineData(PostSetupIssueCodes.MsStoreId, IssueSeverity.Warning, "msstore")]
    [InlineData(PostSetupIssueCodes.InvalidVersion, IssueSeverity.Error, "version-invalide")]
    [InlineData(PostSetupIssueCodes.UnlimitedTimeout, IssueSeverity.Warning, "delai-illimite")]
    [InlineData(PostSetupIssueCodes.UnlimitedTimeout, IssueSeverity.Warning, "script-delai-illimite")]
    [InlineData(PostSetupIssueCodes.AnswerFileCleanupDeferred, IssueSeverity.Info, "nettoyage-reporte")]
    [InlineData(PostSetupIssueCodes.AnswerFileCleanupDeferred, IssueSeverity.Info, "nettoyage-autologon")]
    [InlineData(PostSetupIssueCodes.FirstLogonCommandsCut, IssueSeverity.Warning, "commandes-session")]
    [InlineData(PostSetupIssueCodes.OemKeySkipsSetupComplete, IssueSeverity.Warning, "cle-oem")]
    [InlineData(PostSetupIssueCodes.BeforeOobeNetwork, IssueSeverity.Warning, "avant-oobe-reseau")]
    [InlineData(PostSetupIssueCodes.WaitsForLogon, IssueSeverity.Warning, "lancement-session")]
    [InlineData(PostSetupIssueCodes.EmptyHook, IssueSeverity.Warning, "extrait-vide")]
    [InlineData(PostSetupIssueCodes.ChocolateyBootstrapNotHttps, IssueSeverity.Warning, "chocolatey-http")]
    [InlineData(PostSetupIssueCodes.WingetUnsupportedBuild, IssueSeverity.Warning, "winget-2022")]
    [InlineData(PostSetupIssueCodes.WingetUnsupportedBuild, IssueSeverity.Warning, "winget-1803")]
    [InlineData(PostSetupIssueCodes.PowerShellTooOld, IssueSeverity.Warning, "server-2012")]
    [InlineData(PostSetupIssueCodes.ElevationRequiredForEveryUser, IssueSeverity.Warning, "installation-machine-utilisateur")]
    [InlineData(PostSetupIssueCodes.PerUserBeforeSession, IssueSeverity.Warning, "msi-utilisateur")]
    [InlineData(PostSetupIssueCodes.UrlWithCredentials, IssueSeverity.Error, "url-identifiants")]
    [InlineData(PostSetupIssueCodes.ScriptKindMismatch, IssueSeverity.Warning, "script-extension")]
    [InlineData(PostSetupIssueCodes.FirstLogonContext, IssueSeverity.Info, "premiere-session")]
    [InlineData(PostSetupIssueCodes.CopyWholeFolderRoot, IssueSeverity.Error, "racine")]
    [InlineData(PostSetupIssueCodes.CopyWholeFolderRoot, IssueSeverity.Error, "racine-unc")]
    [InlineData(PostSetupIssueCodes.SysprepAsSystem, IssueSeverity.Warning, "sysprep-systeme")]
    [InlineData(PostSetupIssueCodes.SysprepAsSystem, IssueSeverity.Warning, "sysprep-fichier")]
    [InlineData(PostSetupIssueCodes.SysprepAsSystem, IssueSeverity.Warning, "sysprep-fichier-utf16")]
    [InlineData(PostSetupIssueCodes.SysprepAsSystem, IssueSeverity.Warning, "sysprep-commande")]
    [InlineData(PostSetupIssueCodes.SysprepAsSystem, IssueSeverity.Warning, "sysprep-logiciel-fichier")]
    [InlineData(PostSetupIssueCodes.RegistryHiveContext, IssueSeverity.Warning, "reg-utilisateur-systeme")]
    [InlineData(PostSetupIssueCodes.RegistryHiveContext, IssueSeverity.Warning, "reg-machine-utilisateur")]
    [InlineData(PostSetupIssueCodes.InvalidWorkingDirectory, IssueSeverity.Error, "dossier-travail")]
    [InlineData(PostSetupIssueCodes.InvalidDetection, IssueSeverity.Error, "detection-msi")]
    [InlineData(PostSetupIssueCodes.InvalidDetection, IssueSeverity.Error, "detection-fichier")]
    [InlineData(PostSetupIssueCodes.InvalidDetection, IssueSeverity.Error, "detection-registre")]
    [InlineData(PostSetupIssueCodes.InvalidDetection, IssueSeverity.Error, "detection-script")]
    [InlineData(PostSetupIssueCodes.InvalidDetection, IssueSeverity.Error, "detection-version")]
    [InlineData(PostSetupIssueCodes.InvalidRegFile, IssueSeverity.Warning, "reg-sans-entete")]
    [InlineData(PostSetupIssueCodes.SecretInPackageManagerLog, IssueSeverity.Warning, "secret-chocolatey")]
    [InlineData(PostSetupIssueCodes.EmbeddedWingetArguments, IssueSeverity.Warning, "winget-integre-options")]
    [InlineData(PostSetupIssueCodes.SecretForEveryUser, IssueSeverity.Warning, "arguments-secrets-utilisateur")]
    public void Scenario_ReportsIssue(string code, IssueSeverity severity, string scenario)
    {
        var issues = Scenario(scenario);

        var issue = Assert.Single(issues, i => i.Code == code);
        Assert.Equal(severity, issue.Severity);
        Assert.False(string.IsNullOrWhiteSpace(issue.Message));
        Assert.Matches(@"^NTL-POST-\d{3}$", issue.Code);
        Assert.All(issues, i =>
        {
            Assert.InRange(i.Message.Length, 1, 120);
            Assert.DoesNotContain('\n', i.Message);
        });
    }

    /// <summary>
    /// Un paquet fait pour un seul utilisateur ne fixe pas <c>ALLUSERS</c> et se dit installable sans élévation (bit 3 du « Word Count ») ;
    /// un paquet à deux usages (<c>ALLUSERS=2</c>) sert aussi à tous. Les arguments l'emportent sur le paquet.
    /// </summary>
    [Theory]
    [InlineData(10, null, null, null, true, true)]
    [InlineData(2, null, null, null, false, false)]
    [InlineData(2, null, "1", null, false, false)]
    [InlineData(10, "1", null, null, false, false)]
    [InlineData(2, "2", "1", null, true, false)]
    [InlineData(2, "2", null, null, false, false)]
    [InlineData(10, null, null, "/qn ALLUSERS=1", false, false)]
    [InlineData(2, "2", "1", "allusers=\"1\"", false, false)]
    [InlineData(2, null, null, "ALLUSERS=2 MSIINSTALLPERUSER=1", true, true)]
    [InlineData(2, "2", null, "MSIINSTALLPERUSER=1", true, true)]
    [InlineData(2, null, null, "SERVER=srv ALLUSERS=\"\"", true, true)]
    public void Msi_ForOneUser_IsReadFromThePackageAndItsArguments(int wordCount, string? allUsers, string? perUser, string? arguments, bool perUserHere, bool onlyPerUser)
    {
        var properties = new Dictionary<string, string>();
        if (perUser is not null)
        {
            properties["MSIINSTALLPERUSER"] = perUser;
        }

        if (allUsers is not null)
        {
            properties["ALLUSERS"] = allUsers;
        }

        var package = new MsiPackage(properties, wordCount);
        Assert.Equal((perUserHere, onlyPerUser), (package.IsPerUser(arguments), package.IsOnlyPerUser(arguments)));
    }

    [Fact]
    public void Msi_Summary_TellsWhetherThePackageNeedsElevation()
    {
        var user = MsiDatabase.Read(File.OpenRead(Sample));
        Assert.Equal((10, "Contoso Inventaire"), (user.WordCount, user.Properties["ProductName"]));
        Assert.True(user.IsOnlyPerUser(null));
        Assert.Equal(0, MsiDatabase.Read(new MemoryStream(new byte[2000])).WordCount);
    }

    /// <summary>À la session de chaque utilisateur, seul un paquet qui a besoin d'un administrateur est signalé.</summary>
    [Theory]
    [InlineData(true, null, false)]
    [InlineData(true, "ALLUSERS=1", true)]
    [InlineData(false, null, true)]
    [InlineData(false, "MSIINSTALLPERUSER=1", false)]
    public void Msi_ForEachUser_IsOnlyReportedWhenItNeedsElevation(bool readable, string? arguments, bool warned)
    {
        var preset = NewPreset();
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Notes", Kind = SoftwareKind.Msi, Source = @"D:\notes.msi", Arguments = arguments, Phase = PostSetupPhase.EveryUserFirstLogon });
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\notes.msi", readable ? File.ReadAllBytes(Sample) : [0]);

        var issues = PostSetupPlanner.Preview(Context(preset, inputs: inputs)).Issues;

        Assert.Equal(warned, issues.Any(i => i.Code == PostSetupIssueCodes.ElevationRequiredForEveryUser));
        Assert.DoesNotContain(issues, i => i.Code == PostSetupIssueCodes.PerUserBeforeSession);
    }

    private static string Sample => Path.Combine(AppContext.BaseDirectory, "TestData", "Software", "utilisateur.msi");

    [Fact]
    public void Scenario_CoversEveryIssueCode()
    {
        var method = typeof(PostSetupAnalyzerTests).GetMethod(nameof(Scenario_ReportsIssue))!;
        var covered = method.GetCustomAttributes<InlineDataAttribute>()
            .SelectMany(a => a.GetData(method))
            .Select(row => (string)row[0])
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(AllCodes(), code => Assert.Contains(code, covered));
    }

    [Fact]
    public void Detection_ProductCodeIsNormalizedAndDocumentedCriteriaAreKept()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(With(Exe("Msi"), i => i.Detection = new SoftwareDetection { ProductCode = "11111111-2222-3333-4444-aaaaaaaaaaaa", MinimumVersion = "24.08" }));
            p.PostSetup.Software.Add(With(Exe("Registre"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.Registry, RegistryKey = @"HKLM\SOFTWARE\Contoso", ValueName = "L'état", ValueData = "1", RegistryView = RegistryBitness.Bits32 }));
        });

        var script = Preview(preset).FileContent("PostSetup.ps1");

        Assert.Contains("ProductCode = '{11111111-2222-3333-4444-AAAAAAAAAAAA}'", script);
        Assert.Contains("MinimumVersion = '24.08'", script);
        Assert.Contains("View = 32", script);
        Assert.Contains("Name = 'L''état'", script);
    }

    [Fact]
    public void IssueCodes_AreUniqueAndWellFormed()
    {
        var codes = AllCodes();

        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, c => Assert.Matches(@"^NTL-POST-\d{3}$", c));
    }

    [Theory]
    [InlineData("source-introuvable")]
    [InlineData("url-ftp")]
    [InlineData("paquet-sans-id")]
    [InlineData("sha256")]
    [InlineData("url-identifiants")]
    [InlineData("racine")]
    [InlineData("id-invalide")]
    [InlineData("dossier-travail")]
    [InlineData("detection-msi")]
    public void ErrorScenario_ExcludesTheItemFromTheScripts(string scenario)
    {
        var (preset, context) = Build(scenario);
        preset.PostSetup.Software.Add(Exe("Valide", @"D:\Installers\valide.exe"));
        (context.Inputs as InMemoryPlanInputs)?.AddBytes(@"D:\Installers\valide.exe", [0x4D, 0x5A]);

        var preview = PostSetupPlanner.Preview(context);

        var script = preview.FileContent("PostSetup.ps1");
        Assert.Contains("$script:NtlikeSoftware['02-valide'] = @{", script);
        Assert.DoesNotContain("$script:NtlikeSoftware['01-", script);
    }

    [Fact]
    public void SnapinOnlySoftware_IsNotInTheImage_ButItsProblemsAreKnown()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(Exe("Image", @"D:\Installers\image.exe"));
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Snapin", Kind = SoftwareKind.Msi, Snapin = SoftwareSnapin.Only });
        });

        var preview = PostSetupPlanner.Preview(Context(preset));

        Assert.DoesNotContain("snapin", preview.FileContent("PostSetup.ps1").Split("# ----- Exécution -----")[^1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains(preview.Issues, i => i.Path == "postSetup.software[1].source");

        // L'image seule ne le signale pas : elle ne l'installe pas.
        var context = Context(preset);
        _ = Apply(context);
        Assert.DoesNotContain(context.Issues, i => i.Path == "postSetup.software[1].source");
    }

    [Fact]
    public void Issues_CarryThePresetPath()
    {
        var issues = Scenario("sha256");

        Assert.Equal("postSetup.software[0].sha256", Assert.Single(issues, i => i.Code == PostSetupIssueCodes.InvalidSha256).Path);
        Assert.Equal("postSetup.scripts[0]", Assert.Single(Scenario("script-vide"), i => i.Code == PostSetupIssueCodes.ScriptWithoutContent).Path);
    }

    [Theory]
    [InlineData("Enterprise", "Client")]
    [InlineData("IoTEnterpriseS", "Client")]
    [InlineData("ServerStandard", "Server")]
    public void OemKeyNotice_IsOnlyForClientNonEnterpriseEditions(string editionId, string installationType)
    {
        var info = TestContexts.Windows11Pro();
        info.EditionId = editionId;
        info.InstallationType = installationType;

        // Lancement automatique : jamais d'avertissement, quelle que soit l'édition. Il faut SetupComplete.cmd seul pour l'essayer.
        var codes = Codes(
            NewPreset(p =>
            {
                p.PostSetup.Launch = PostSetupLaunch.SetupComplete;
                p.PostSetup.Software.Add(Exe("7-Zip"));
            }),
            info: info);

        Assert.DoesNotContain(PostSetupIssueCodes.OemKeySkipsSetupComplete, codes);
    }

    [Fact]
    public void WingetBuildWarning_IsNotRaisedOnSupportedBuilds()
    {
        var preset = NewPreset(p => p.PostSetup.Software.Add(Winget("7-Zip", "7zip.7zip")));

        Assert.DoesNotContain(PostSetupIssueCodes.WingetUnsupportedBuild, Codes(preset, build: 26200));
        Assert.DoesNotContain(PostSetupIssueCodes.WingetUnsupportedBuild, Codes(preset, build: 17763));
        Assert.DoesNotContain(PostSetupIssueCodes.WingetUnsupportedBuild, Codes(preset, build: null));
    }

    /// <summary>Windows Server 2012 R2 a PowerShell 4.0, qui suffit ; sans post-installation, rien n'est à dire.</summary>
    [Fact]
    public void PowerShellWarning_IsOnlyForWindowsBefore81()
    {
        var preset = NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip")));

        Assert.Contains(PostSetupIssueCodes.PowerShellTooOld, Codes(preset, build: 7601));
        Assert.DoesNotContain(PostSetupIssueCodes.PowerShellTooOld, Codes(preset, build: 9600));
        Assert.DoesNotContain(PostSetupIssueCodes.PowerShellTooOld, Codes(preset, build: 10240));
        Assert.DoesNotContain(PostSetupIssueCodes.PowerShellTooOld, Codes(preset, build: null));
        Assert.DoesNotContain(PostSetupIssueCodes.PowerShellTooOld, Codes(NewPreset(_ => { }), build: 7601));
    }

    /// <summary>winget n'est livré qu'avec Windows Server 2025, et seulement avec bureau.</summary>
    [Theory]
    [InlineData("Server", 17763, true)]
    [InlineData("Server", 25398, true)]
    [InlineData("Server Core", 26100, true)]
    [InlineData("Server", 26100, false)]
    [InlineData("Client", 17763, false)]
    public void WingetBuildWarning_KnowsWindowsServer(string installationType, int build, bool expected)
    {
        var info = TestContexts.Windows11Pro(build: build);
        info.InstallationType = installationType;

        var codes = Codes(NewPreset(p => p.PostSetup.Software.Add(Winget("7-Zip", "7zip.7zip"))), info: info);

        Assert.Equal(expected, codes.Contains(PostSetupIssueCodes.WingetUnsupportedBuild));
    }

    [Fact]
    public void ValidItems_RaiseNoWarningOrError()
    {
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\Installers\7z.exe", [0x4D, 0x5A])
            .AddBytes(@"D:\Installers\app.msi", [0xD0, 0xCF])
            .AddText(@"D:\Scripts\reglages.ps1", "Write-Output 'réglages'", new UTF8Encoding(true));
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z.exe"));
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Application", Kind = SoftwareKind.Msi, Source = @"D:\Installers\app.msi", Arguments = "ALLUSERS=1" });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Téléchargé", Kind = SoftwareKind.Msi, Source = "https://download.example.org/app.msi?token=1", Sha256 = new string('a', 64) });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command, Arguments = "echo ok" });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Path = @"D:\Scripts\reglages.ps1" });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Batch", Kind = ScriptKind.Cmd, Content = "@echo off\r\necho ok" });
        });

        var issues = Preview(preset, inputs: inputs).Issues;

        Assert.DoesNotContain(issues, i => i.Severity != IssueSeverity.Info);
    }

    [Fact]
    public void Url_IsKeptButOnlyItsPathIsDisplayed()
    {
        var preset = NewPreset(p => p.PostSetup.Software.Add(new SoftwareItem
        {
            Name = "Téléchargé",
            Kind = SoftwareKind.Msi,
            Source = "https://download.example.org/files/app%20x64.msi?signature=abc",
        }));

        var script = Preview(preset).FileContent("PostSetup.ps1");

        Assert.Contains("Url = 'https://download.example.org/files/app%20x64.msi?signature=abc'", script);
        Assert.Contains("DisplayUrl = 'https://download.example.org/files/app%20x64.msi'", script);
        Assert.Contains("File = 'app_x64.msi'", script);
    }

    [Fact]
    public void LogDirectory_IsMappedToEnvironmentVariables()
    {
        static string LogDir(string value)
        {
            var preset = NewPreset(p =>
            {
                p.PostSetup.LogDirectory = value;
                p.PostSetup.Software.Add(Exe("7-Zip"));
            });
            var script = Preview(preset).FileContent("PostSetup.ps1");
            return script.Split("\r\n").Single(l => l.StartsWith("$NtlikeLogDir = ", StringComparison.Ordinal));
        }

        Assert.Equal(@"$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables('%SystemRoot%\Logs\Deploy')", LogDir(@"C:\Windows\Logs\Deploy\"));
        Assert.Equal(@"$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables('%ProgramData%\NTLike')", LogDir(@"c:/programdata/NTLike"));
        Assert.Equal(@"$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables('D:\Logs\Deploy')", LogDir(@"D:\Logs\Deploy"));
        Assert.Equal(@"$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables('%SystemDrive%\Logs')", LogDir(@"%SystemDrive%\Logs"));
        Assert.Equal(@"$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables('%SystemRoot%\Logs\NTLike')", LogDir(@"\\serveur\journaux"));
    }

    [Fact]
    public void Items_AreOrderedByOrderThenListPosition()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Troisième", Kind = SoftwareKind.Winget, PackageId = "A.C", Order = 5 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Premier", Kind = SoftwareKind.Winget, PackageId = "A.A", Order = 1 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Désactivé", Kind = SoftwareKind.Winget, PackageId = "A.X", Enabled = false });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Second", Kind = SoftwareKind.Winget, PackageId = "A.B", Order = 1 });
        });

        var body = Body(Preview(preset).FileContent("PostSetup.ps1"));

        Assert.True(IndexOf(body, "'Logiciel 01 : Premier'") < IndexOf(body, "'Logiciel 02 : Second'"));
        Assert.True(IndexOf(body, "'Logiciel 02 : Second'") < IndexOf(body, "'Logiciel 03 : Troisième'"));
        Assert.DoesNotContain("Désactivé", body);
    }

    [Fact]
    public void Names_AreSingleLineAndKeysAreSlugs()
    {
        var preset = NewPreset(p => p.PostSetup.Software.Add(new SoftwareItem
        {
            Name = "Notepad++\r\n(64 bits)",
            Kind = SoftwareKind.Winget,
            PackageId = "Notepad++.Notepad++",
        }));

        var script = Preview(preset).FileContent("PostSetup.ps1");

        Assert.Contains("$script:NtlikeSoftware['01-notepad-plus-plus-64-bits'] = @{", script);
        Assert.Contains("Name = 'Notepad++ (64 bits)'", script);
        Assert.Contains("PackageId = 'Notepad++.Notepad++'", script);
    }

    [Theory]
    [InlineData("sysprep-premiere-session")]
    [InlineData("sysprep-mention")]
    [InlineData("sysprep-commande-session")]
    [InlineData("sysprep-dossier")]
    public void Sysprep_IsOnlyReportedWhenLaunchedInSetupComplete(string scenario)
    {
        Assert.DoesNotContain(Scenario(scenario), i => i.Code == PostSetupIssueCodes.SysprepAsSystem);
    }

    [Fact]
    public void OemNotice_OnlyBlamesOemKeysAndPointsToTheAutomaticChoice()
    {
        var issue = Assert.Single(Scenario("cle-oem"), i => i.Code == PostSetupIssueCodes.OemKeySkipsSetupComplete);

        Assert.Contains("avec une clé OEM", issue.Message);
        Assert.Equal("postSetup.launch", issue.Path);
        Assert.Contains("Le lancement automatique fonctionne avec toutes les clés", issue.Detail);
        Assert.Contains("will not run SetupComplete.cmd", issue.Detail);
    }

    /// <summary>Seul le choix qui ne compte que sur SetupComplete.cmd peut être ignoré par Windows, et pas sur toutes les éditions.</summary>
    [Theory]
    [InlineData(PostSetupLaunch.Automatic, "Professional", false)]
    [InlineData(PostSetupLaunch.AfterOobe, "Professional", false)]
    [InlineData(PostSetupLaunch.BeforeOobe, "Core", false)]
    [InlineData(PostSetupLaunch.FirstLogon, "Professional", false)]
    [InlineData(PostSetupLaunch.SetupComplete, "Professional", true)]
    [InlineData(PostSetupLaunch.SetupComplete, "Education", true)]
    [InlineData(PostSetupLaunch.SetupComplete, "Enterprise", false)]
    [InlineData(PostSetupLaunch.SetupComplete, "EnterpriseS", false)]
    [InlineData(PostSetupLaunch.SetupComplete, "ServerStandard", false)]
    public void OemNotice_DependsOnTheTriggerAndTheEdition(PostSetupLaunch launch, string edition, bool expected)
    {
        var info = TestContexts.Windows11Pro();
        info.EditionId = edition;
        var preset = NewPreset(p =>
        {
            p.PostSetup.Launch = launch;
            p.PostSetup.Software.Add(Exe("7-Zip"));
        });

        Assert.Equal(expected, Codes(preset, info: info).Contains(PostSetupIssueCodes.OemKeySkipsSetupComplete));
    }

    [Fact]
    public void CleanupNotice_DescribesTheWaitForFirstLogon()
    {
        var issue = Assert.Single(Scenario("nettoyage-autologon"), i => i.Code == PostSetupIssueCodes.AnswerFileCleanupDeferred);

        Assert.Contains("AutoLogon", issue.Message);
        Assert.Contains($"au plus {PostSetupPlanner.AnswerFileCleanupGraceHours} heures", issue.Detail);
        Assert.Contains(PostSetupPaths.DeferredTaskFullName, issue.Detail);
    }

    /// <summary>Problèmes de l'aperçu pour un scénario nommé.</summary>
    private static IReadOnlyList<ValidationIssue> Scenario(string name)
    {
        var (_, context) = Build(name);
        return PostSetupPlanner.Preview(context).Issues;
    }

    private static (Preset Preset, PlanContext Context) Build(string name)
    {
        var preset = NewPreset();
        var options = preset.PostSetup;
        InMemoryPlanInputs? inputs = null;
        BuildRequest? request = null;
        int? build = 26200;
        WimImageInfo? info = null;
        Action<PlanContext>? configure = null;

        void Add(SoftwareItem item) => options.Software.Add(item);
        void AddScript(ScriptItem item) => options.Scripts.Add(item);

        switch (name)
        {
            case "source-introuvable":
                inputs = new InMemoryPlanInputs();
                Add(Exe("Absent", @"D:\Installers\absent.exe"));
                break;
            case "dossier-introuvable":
                inputs = new InMemoryPlanInputs().AddBytes(@"D:\Autre\x.txt", [1]);
                Add(Folder(Exe("Pack", @"D:\Installers\Pack\setup.exe")));
                break;
            case "url-http":
                Add(Exe("HTTP", "http://download.example.org/setup.exe"));
                break;
            case "url-ftp":
                Add(Exe("FTP", "ftp://download.example.org/setup.exe"));
                break;
            case "source-absente":
                Add(new SoftwareItem { Name = "MSI", Kind = SoftwareKind.Msi });
                break;
            case "paquet-sans-id":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Winget });
                break;
            case "source-ignoree":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", Source = @"D:\Installers\7z.exe" });
                break;
            case "extension":
                Add(new SoftwareItem { Name = "MSI", Kind = SoftwareKind.Msi, Source = @"D:\Installers\setup.exe" });
                break;
            case "exe-sans-arguments":
                Add(new SoftwareItem { Name = "EXE", Kind = SoftwareKind.Exe, Source = @"D:\Installers\setup.exe" });
                break;
            case "msi-redondant":
                Add(new SoftwareItem { Name = "MSI", Kind = SoftwareKind.Msi, Source = @"D:\Installers\app.msi", Arguments = "/qn ALLUSERS=1" });
                break;
            case "reseau-sans-attente":
                options.WaitForNetwork = false;
                Add(Winget("Paquet", "7zip.7zip"));
                break;
            case "winget-system":
                Add(Winget("Paquet", "7zip.7zip"));
                break;
            case "commande-vide":
                Add(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command });
                break;
            case "script-vide":
                AddScript(new ScriptItem { Name = "Vide" });
                break;
            case "script-introuvable":
                inputs = new InMemoryPlanInputs();
                AddScript(new ScriptItem { Name = "Absent", Path = @"D:\Scripts\absent.ps1" });
                break;
            case "script-chemin-et-contenu":
                AddScript(new ScriptItem { Name = "Double", Path = @"D:\Scripts\x.ps1", Content = "Write-Output 'x'" });
                break;
            case "script-sans-bom":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\accents.ps1", "Write-Output 'été'");
                AddScript(new ScriptItem { Name = "Accents", Path = @"D:\Scripts\accents.ps1" });
                break;
            case "cmd-utf8":
                AddScript(new ScriptItem { Name = "Batch", Kind = ScriptKind.Cmd, Content = "echo été" });
                break;
            case "sha256":
                Add(With(Exe("Empreinte", @"D:\Installers\setup.exe"), i => i.Sha256 = "1234"));
                break;
            case "dossier-entier-url":
                Add(Folder(Exe("Téléchargé", "https://download.example.org/setup.exe")));
                break;
            case "journaux-unc":
                options.LogDirectory = @"\\serveur\journaux";
                Add(Exe("7-Zip"));
                break;
            case "journaux-relatif":
                options.LogDirectory = @"Logs\NTLike";
                Add(Exe("7-Zip"));
                break;
            case "journaux-caracteres":
                options.LogDirectory = @"C:\Logs & Co";
                Add(Exe("7-Zip"));
                break;
            case "runonce":
            case "premiere-session":
                AddScript(new ScriptItem { Name = "Session", Content = "Write-Output 'x'", Phase = PostSetupPhase.FirstLogon });
                break;
            case "secret-utilisateur":
                AddScript(new ScriptItem { Name = "Profil", Content = "Write-Output 'x'", Phase = PostSetupPhase.EveryUserFirstLogon, ContainsSecret = true });
                break;
            case "extrait-secret-utilisateur":
                configure = c => c.Contributions.UserFirstLogonHooks.Add(Hook("Lecteur", "Write-Output 'x'", secret: true));
                break;
            case "winget-utilisateur":
                Add(Winget("Paquet", "7zip.7zip", PostSetupPhase.FirstLogon));
                break;
            case "chocolatey-utilisateur":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Chocolatey, PackageId = "7zip", Phase = PostSetupPhase.EveryUserFirstLogon });
                break;
            case "msix-utilisateur":
                Add(new SoftwareItem { Name = "Application", Kind = SoftwareKind.Msix, Source = @"D:\Apps\app.msix", Phase = PostSetupPhase.FirstLogon });
                break;
            case "codes-vides":
                Add(With(Exe("7-Zip"), i => i.SuccessExitCodes = []));
                break;
            case "sans-nom":
                Add(Exe(string.Empty));
                break;
            case "script-sans-nom":
                AddScript(new ScriptItem { Content = "Write-Output 'x'" });
                break;
            case "arguments-msix":
                Add(new SoftwareItem { Name = "Application", Kind = SoftwareKind.Msix, Source = @"D:\Apps\app.msix", Arguments = "/quiet" });
                break;
            case "packageid-exe":
                Add(With(Exe("7-Zip"), i => i.PackageId = "7zip.7zip"));
                break;
            case "sha256-paquet":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", Sha256 = new string('0', 64) });
                break;
            case "version-exe":
                Add(With(Exe("7-Zip"), i => i.Version = "24.09"));
                break;
            case "id-invalide":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Winget, PackageId = "7zip 7zip; calc" });
                break;
            case "msstore":
                Add(Winget("Store", "9NBLGGH4NNS1"));
                break;
            case "version-invalide":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", Version = "24.09 beta" });
                break;
            case "delai-illimite":
                Add(With(Exe("7-Zip"), i => i.TimeoutMinutes = 0));
                break;
            case "script-delai-illimite":
                AddScript(new ScriptItem { Name = "Long", Content = "Write-Output 'x'", TimeoutMinutes = 0 });
                break;
            case "nettoyage-reporte":
                preset.Unattend.Enabled = true;
                preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 1, CommandLine = "cmd.exe /c echo ok" });
                break;
            case "nettoyage-autologon":
                preset.Unattend.Enabled = true;
                preset.Unattend.AutoLogon.Enabled = true;
                Add(Exe("7-Zip"));
                break;
            case "commandes-session":
                request = TestContexts.WimRequest(indexes: 1);
                preset.Unattend.Enabled = true;
                preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo x" });
                preset.PostSetup.RebootWhenDone = true;
                break;
            case "avant-oobe-reseau":
                options.Launch = PostSetupLaunch.BeforeOobe;
                Add(Winget("Git", "Git.Git"));
                break;
            case "lancement-session":
                options.Launch = PostSetupLaunch.FirstLogon;
                Add(Exe("7-Zip"));
                break;
            case "cle-oem":
                options.Launch = PostSetupLaunch.SetupComplete;
                info = TestContexts.Windows11Pro();
                Add(Exe("7-Zip"));
                break;
            case "extrait-vide":
                configure = c => c.Contributions.SetupCompleteHooks.Add(Hook("Vide", "  \r\n"));
                break;
            case "chocolatey-http":
                options.ChocolateyBootstrapUrl = "http://community.chocolatey.org/install.ps1";
                Add(new SoftwareItem { Name = "Git", Kind = SoftwareKind.Chocolatey, PackageId = "git" });
                break;
            case "winget-2022":
                build = 20348;
                Add(Winget("Paquet", "7zip.7zip"));
                break;
            case "server-2012":
                build = 9200;
                Add(Exe("7-Zip"));
                break;
            case "winget-1803":
                build = 17134;
                Add(Winget("Paquet", "7zip.7zip"));
                break;
            case "installation-machine-utilisateur":
                Add(Exe("7-Zip", phase: PostSetupPhase.EveryUserFirstLogon));
                break;
            case "msi-utilisateur":
                inputs = new InMemoryPlanInputs().AddBytes(@"D:\utilisateur.msi", File.ReadAllBytes(Sample));
                Add(new SoftwareItem { Name = "Notes", Kind = SoftwareKind.Msi, Source = @"D:\utilisateur.msi" });
                break;
            case "url-identifiants":
                Add(Exe("Privé", "https://utilisateur:motdepasse@download.example.org/setup.exe"));
                break;
            case "script-extension":
                AddScript(new ScriptItem { Name = "Batch", Path = @"D:\Scripts\outil.cmd", Kind = ScriptKind.PowerShell });
                break;
            case "racine":
                Add(Folder(Exe("Racine", @"D:\setup.exe")));
                break;
            case "racine-unc":
                Add(Folder(Exe("Partage", @"\\serveur\partage\setup.exe")));
                break;
            case "sysprep-systeme":
                AddScript(new ScriptItem { Name = "Généralisation", Content = "& \"$env:SystemRoot\\System32\\Sysprep\\Sysprep.exe\" /generalize /oobe /shutdown" });
                break;
            case "sysprep-fichier":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\fin.cmd", "@echo off\r\ncd /d %WINDIR%\\System32\\Sysprep\r\nsysprep /oobe /reboot\r\n");
                AddScript(new ScriptItem { Name = "Fin", Path = @"D:\Scripts\fin.cmd", Kind = ScriptKind.Cmd });
                break;
            case "sysprep-fichier-utf16":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\fin.ps1", "Start-Process -FilePath 'sysprep.exe' -ArgumentList '/generalize'", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
                AddScript(new ScriptItem { Name = "Fin", Path = @"D:\Scripts\fin.ps1" });
                break;
            case "sysprep-commande":
                Add(new SoftwareItem { Name = "Généralisation", Kind = SoftwareKind.Command, Arguments = "%WINDIR%\\System32\\Sysprep\\sysprep.exe /generalize /oobe /shutdown" });
                break;
            case "sysprep-logiciel-fichier":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\capture.cmd", "@echo off\r\nstart /wait %WINDIR%\\System32\\Sysprep\\sysprep.exe /oobe\r\n");
                Add(new SoftwareItem { Name = "Capture", Kind = SoftwareKind.Command, Source = @"D:\Scripts\capture.cmd" });
                break;
            case "sysprep-commande-session":
                Add(new SoftwareItem { Name = "Généralisation", Kind = SoftwareKind.Command, Arguments = "sysprep.exe /generalize /oobe", Phase = PostSetupPhase.FirstLogon });
                break;
            case "sysprep-dossier":
                Add(Exe("Outil", @"D:\Sysprep\outil.exe"));
                break;
            case "sysprep-premiere-session":
                AddScript(new ScriptItem { Name = "Admin", Content = "sysprep.exe /generalize /oobe", Phase = PostSetupPhase.FirstLogon });
                break;
            case "sysprep-mention":
                AddScript(new ScriptItem { Name = "Nettoyage", Content = "Remove-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\\Sysprep\\unattend.xml') -Force # pas de sysprep ici" });
                break;
            case "reg-utilisateur-systeme":
                AddScript(new ScriptItem { Name = "Clés", Kind = ScriptKind.Registry, Content = "[HKEY_CURRENT_USER\\Software\\Contoso]\n\"A\"=dword:1" });
                break;
            case "reg-machine-utilisateur":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\cles.reg", "Windows Registry Editor Version 5.00\r\n\r\n[-HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
                Add(new SoftwareItem { Name = "Clés", Kind = SoftwareKind.Registry, Source = @"D:\Scripts\cles.reg", Phase = PostSetupPhase.EveryUserFirstLogon });
                break;
            case "reg-sans-entete":
                inputs = new InMemoryPlanInputs().AddText(@"D:\Scripts\cles.reg", "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n");
                AddScript(new ScriptItem { Name = "Clés", Kind = ScriptKind.Registry, Path = @"D:\Scripts\cles.reg" });
                break;
            case "dossier-travail":
                Add(With(Exe("Outil"), i => i.WorkingDirectory = "C:\\Outils|x"));
                break;
            case "detection-msi":
                Add(With(Exe("Outil"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.Msi, ProductCode = "{1234}" }));
                break;
            case "detection-fichier":
                Add(With(Exe("Outil"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.File }));
                break;
            case "detection-registre":
                Add(With(Exe("Outil"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.Registry, RegistryKey = @"SOFTWARE\Contoso" }));
                break;
            case "detection-script":
                Add(With(Exe("Outil"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.Script, Script = " " }));
                break;
            case "detection-version":
                Add(With(Exe("Outil"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = @"%ProgramFiles%\Outil\outil.exe", MinimumVersion = "récente" }));
                break;
            case "secret-chocolatey":
                Add(new SoftwareItem { Name = "Paquet", Kind = SoftwareKind.Chocolatey, PackageId = "git", SecretArguments = SecretValue.FromPlain(Secret) });
                break;
            case "winget-integre-options":
                Add(With(Winget("Paquet", "7zip.7zip"), i => (i.Embed, i.Arguments) = (true, "--custom \"/x\" --force")));
                break;
            case "arguments-secrets-utilisateur":
                AddScript(new ScriptItem { Name = "Profil", Content = "Write-Output 'x'", Phase = PostSetupPhase.EveryUserFirstLogon, SecretArguments = SecretValue.FromPlain(Secret) });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "Scénario inconnu.");
        }

        var context = Context(preset, request, info, inputs, build);
        configure?.Invoke(context);
        return (preset, context);
    }

    private static SoftwareItem Folder(SoftwareItem item) => With(item, i => i.CopyWholeFolder = true);

    private static SoftwareItem With(SoftwareItem item, Action<SoftwareItem> change)
    {
        change(item);
        return item;
    }

    private static List<string> AllCodes() => typeof(PostSetupIssueCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToList();
}
