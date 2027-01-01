using System.Text;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetImporterTests
{
    private const string Rules = """
        [Settings]
        Priority=MacAddress, Default
        Properties=MyCustomProperty

        [Default]
        ; Parc de l'école
        OSInstall=YES
        SkipAdminPassword=YES
        OSDComputerName=PC-%SerialNumber%
        OrgName=Woodgrove Bank
        FullName=Accueil
        KeyboardLocale=040c:0000040c;0409:00000409
        UserLocale=fr-FR
        UILanguage=fr-FR
        TimeZoneName=Romance Standard Time
        AdminPassword=Mot2passe
        JoinWorkgroup=ATELIER
        JoinDomain=woodgrove.example
        DomainAdmin=jonction
        DomainAdminDomain=WOODGROVE
        DomainAdminPassword=Mot3passe
        MachineObjectOU=OU=Postes,DC=woodgrove,DC=example
        Administrators001=WOODGROVE\Support
        Administrators002=WOODGROVE\Atelier
        WSUSServer=http://wsus.woodgrove.example:8530
        Applications001={7c04b2ed-0b4b-4e9b-8c1e-0e0a1b2c3d4e}
        TPMOwnerPassword=Mot4passe
        SLShare=\\srv\Logs$

        [00:15:5D:85:6B:00]
        OSDComputerName=PC00075
        """;

    private static PresetImport Read(string text, string name = "fichier") => PresetImporter.Read(Encoding.UTF8.GetBytes(text), name);

    [Fact]
    public void Content_DecidesTheKind()
    {
        Assert.Equal(PresetImportKind.AnswerFile, PresetImporter.Recognize(AnswerFileReaderTests.Wsim));
        Assert.Equal(PresetImportKind.DeploymentToolkit, PresetImporter.Recognize(Rules));
        Assert.Equal(PresetImportKind.RegistryFile, PresetImporter.Recognize("\uFEFFWindows Registry Editor Version 5.00\r\n"));
        Assert.Equal(PresetImportKind.RegistryFile, PresetImporter.Recognize("REGEDIT4\n"));
        Assert.Equal(PresetImportKind.WingetExport, PresetImporter.Recognize("{ \"Sources\": [] }"));
        Assert.Equal(PresetImportKind.ChocolateyPackages, PresetImporter.Recognize("<?xml version=\"1.0\"?><packages/>"));
        Assert.Equal(PresetImportKind.NtlitePreset, PresetImporter.Recognize("<Preset xmlns=\"urn:schemas-nliteos-com:pn.v1\"/>"));
        Assert.Equal(PresetImportKind.Preset, PresetImporter.Recognize(PresetSerializer.Save(new Preset())));
        Assert.All(new[] { "", "bonjour", "<html/>", "[Section]\nCle=1", "[]", "{ \"autre\": 1 }", "nom;mac\nPC1;00:11:22:33:44:55" }, t => Assert.Null(PresetImporter.Recognize(t)));

        // Une DTD ou un fichier externe ne se lit pas.
        Assert.Throws<ImportException>(() => Read("<!DOCTYPE unattend [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><unattend xmlns=\"urn:schemas-microsoft-com:unattend\">&x;</unattend>"));
        Assert.Contains("Contenu non reconnu", Assert.Throws<ImportException>(() => Read("bonjour")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeploymentToolkitRules_BecomeSettings()
    {
        var import = PresetImporter.Read(Encoding.UTF8.GetBytes(Rules), "CustomSettings.ini", new PresetImportOptions { Secret = t => SecretValue.FromProtected("x", t.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
        var (unattend, domain) = (import.Preset.Unattend, import.Preset.Domain);
        Assert.Equal((ComputerNameMode.Pattern, "PC-{SERIAL}"), (unattend.ComputerNameMode, unattend.ComputerName));
        Assert.Equal(("Woodgrove Bank", "Accueil", "fr-FR", "Romance Standard Time"), (unattend.RegisteredOrganization, unattend.RegisteredOwner, unattend.UserLocale, unattend.TimeZone));
        Assert.Equal((SecretStorage.Protected, "9"), (unattend.AdministratorPassword!.Storage, unattend.AdministratorPassword.Data));
        Assert.Equal((DomainJoinMode.Unattend, "woodgrove.example", "jonction", "WOODGROVE"), (domain.Mode, domain.Domain, domain.Username, domain.CredentialDomain));
        Assert.Equal([@"WOODGROVE\Support", @"WOODGROVE\Atelier"], domain.LocalAdministrators);
        Assert.Equal(["WUServer", "WUStatusServer", "UseWUServer"], import.Preset.Registry.Operations.Select(o => o.Name));

        Assert.Equal(["[Default] OSInstall", "[Default] SkipAdminPassword", "[Default] Applications001", "[Default] TPMOwnerPassword", "[Default] SLShare", "[00:15:5D:85:6B:00] OSDComputerName"], import.NotImported.Select(i => i.Path));
        Assert.DoesNotContain("Mot4passe", string.Join('\n', import.NotImported), StringComparison.Ordinal);
        Assert.Equal(PresetMergeMode.Complete, import.DefaultMode("domain"));
    }

    /// <summary>Les réglages du fichier de réponses ne servent que s'il est produit ; un serveur de mises à jour n'en demande pas.</summary>
    [Fact]
    public void DeploymentToolkitRules_TurnTheAnswerFileOn()
    {
        var import = Read(Rules);
        Assert.True(import.Preset.Unattend.Enabled);
        Assert.DoesNotContain(PresetValidator.Validate(import.Preset), i => i.Code == "NTL-DOM-109");
        Assert.True(Read("[Settings]\nPriority=Default\n[Default]\nJoinDomain=woodgrove.example\n").Preset.Unattend.Enabled);
        Assert.False(Read("[Settings]\nPriority=Default\n[Default]\nWSUSServer=http://wsus.woodgrove.example\n").Preset.Unattend.Enabled);
    }

    /// <summary>L'écran du nom de MDT, avec le nom qu'il propose.</summary>
    [Theory]
    [InlineData("SkipComputerName=NO\nOSDComputerName=PC-%SerialNumber%", ComputerNameMode.Prompt, "PC-{SERIAL}")]
    [InlineData("OSDComputerName=PC-01\nSkipComputerName=no", ComputerNameMode.Prompt, "PC-01")]
    [InlineData("SkipComputerName=NO", ComputerNameMode.Prompt, null)]
    [InlineData("SkipComputerName=YES\nOSDComputerName=PC-01", ComputerNameMode.Fixed, "PC-01")]
    public void DeploymentToolkitRules_ThatAskTheName(string rules, ComputerNameMode mode, string? name)
    {
        var import = Read("[Settings]\nPriority=Default\n[Default]\n" + rules + "\n");

        Assert.Equal((true, mode, name), (import.Preset.Unattend.Enabled, import.Preset.Unattend.ComputerNameMode, import.Preset.Unattend.ComputerName));
        Assert.Equal(mode == ComputerNameMode.Prompt, import.NotImported.Count == 0);
    }

    /// <summary>Nom demandé et domaine : une seule jonction, après l'installation.</summary>
    [Fact]
    public void DeploymentToolkitRules_ThatAskTheName_JoinTheDomainOnce()
    {
        var preset = Read("[Settings]\nPriority=Default\n[Default]\nSkipComputerName=NO\nJoinDomain=corp.local\nDomainAdmin=svc-join\nDomainAdminPassword=Jonction1!\n").Preset;

        Assert.Equal(DomainJoinMode.PostSetup, Ntlike.Core.Domain.DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain).Mode);
        Assert.DoesNotContain("UnattendedJoin", Unattend.UnattendTestData.Generate(Ntlike.Core.Unattend.UnattendScenario.ImageEmbedded, preset.Unattend, preset.Domain).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputedRules_AreListedAndNotGuessed()
    {
        var import = Read("[Settings]\nPriority=Default\n[Default]\nOSDComputerName=PC-#Left(\"%SerialNumber%\",12)#\nOrgName=%Client%\n");
        Assert.Null(import.Preset.Unattend.ComputerName);
        Assert.Equal(2, import.NotImported.Count);
        Assert.Empty(import.Parts);
    }

    /// <summary>MDT calcule ce qui est entre deux <c>#</c> et ce qui est entre deux <c>%</c>, dans toute propriété.</summary>
    [Fact]
    public void ComputedValues_AreRecognisedEverywhere()
    {
        var import = Read("[Settings]\nPriority=Default\n[Default]\nAdminPassword=Mot#passe\nJoinWorkgroup=%Atelier%\nAdministrators1=%UserDomain%\\%UserID%\nAdministrators2=WOODGROVE\\Support\n");
        Assert.Equal("Mot#passe", import.Preset.Unattend.AdministratorPassword?.Data);
        Assert.Equal([@"WOODGROVE\Support"], import.Preset.Domain.LocalAdministrators);
        Assert.Equal(DomainJoinMode.None, import.Preset.Domain.Mode);
        Assert.Equal(["[Default] JoinWorkgroup", "[Default] Administrators1"], import.NotImported.Select(i => i.Path));
    }

    [Fact]
    public void WingetExport_FindsTheCatalogEntries()
    {
        var import = Read("""
            {
              "$schema": "https://aka.ms/winget-packages.schema.2.0.json",
              "CreationDate": "2026-12-01T10:00:00.000-00:00",
              "Sources": [
                { "Packages": [ { "PackageIdentifier": "7zip.7zip" }, { "PackageIdentifier": "Exemple.Outil", "Version": "1.2.3" }, { "PackageIdentifier": "Autre.Outil", "Scope": "user" } ], "SourceDetails": { "Argument": "https://cdn.winget.microsoft.com/cache", "Identifier": "Microsoft.Winget.Source_8wekyb3d8bbwe", "Name": "winget", "Type": "Microsoft.PreIndexed.Package" } },
                { "Packages": [ { "PackageIdentifier": "9WZDNCRFJ3PZ" } ], "SourceDetails": { "Name": "msstore" } },
                { "Packages": [ { "PackageIdentifier": "Interne.Outil" } ], "SourceDetails": { "Name": "interne", "Argument": "https://paquets.exemple/api" } }
              ],
              "WinGetVersion": "1.9.0"
            }
            """);
        var software = import.Preset.PostSetup.Software;
        Assert.Equal(["7zip.7zip", "Exemple.Outil", "Autre.Outil"], software.Select(s => s.PackageId));
        Assert.All(software, s => Assert.Equal(SoftwareKind.Winget, s.Kind));
        Assert.NotNull(software[0].CatalogId);
        Assert.NotEqual("7zip.7zip", software[0].Name);
        Assert.Equal("1.2.3", software[1].Version);
        Assert.Equal(PostSetupPhase.EveryUserFirstLogon, software[2].Phase);
        Assert.Equal([("Sources/msstore", "9WZDNCRFJ3PZ"), ("Sources/interne", "Interne.Outil")], import.NotImported.Select(i => (i.Path, i.Value)));
    }

    /// <summary>winget nomme parfois deux fois le même paquet ; deux versions d'un paquet restent deux logiciels.</summary>
    [Fact]
    public void WingetExport_TakesAPackageOnce()
    {
        var import = Read("""
            { "Sources": [ { "Packages": [ { "PackageIdentifier": "Microsoft.DotNet.DesktopRuntime.7" }, { "PackageIdentifier": "Git.Git" }, { "PackageIdentifier": "microsoft.dotnet.desktopruntime.7" },
              { "PackageIdentifier": "Exemple.Outil", "Version": "1.0" }, { "PackageIdentifier": "Exemple.Outil", "Version": "2.0" } ], "SourceDetails": { "Name": "winget" } } ], "WinGetVersion": "1.9.0" }
            """);
        Assert.Equal(["Microsoft.DotNet.DesktopRuntime.7", "Git.Git", "Exemple.Outil", "Exemple.Outil"], import.Preset.PostSetup.Software.Select(s => s.PackageId));
        Assert.Empty(import.NotImported);
    }

    [Fact]
    public void ChocolateyPackages_KeepTheirOptions()
    {
        var import = Read("""
            <?xml version="1.0" encoding="utf-8"?>
            <packages>
              <package id="7zip" />
              <package id="outil" version="1.2.3" source="https://depot.exemple/nuget" installArguments="/S /D=&quot;C:\Mon outil&quot;" packageParameters="/Lang:fr" forceX86="true" ignoreDependencies="false" executionTimeout="3600" />
              <package id="ancien" disabled="true" optionInconnue="oui" />
              <package version="1" />
            </packages>
            """);
        var software = import.Preset.PostSetup.Software;
        Assert.Equal(["7zip", "outil", "ancien"], software.Select(s => s.PackageId));
        Assert.NotNull(software[0].CatalogId);
        Assert.Equal(""""--source="https://depot.exemple/nuget" --install-arguments="/S /D=""C:\Mon outil""" --package-parameters="/Lang:fr" --execution-timeout="3600" --x86"""", software[1].Arguments);
        Assert.Equal(60, software[1].TimeoutMinutes);
        Assert.False(software[2].Enabled);
        Assert.Equal(["ancien/optionInconnue", "package"], import.NotImported.Select(i => i.Path));
    }

    /// <summary>Le même nom écrit deux fois avec une autre casse : le fichier est refusé avec une explication.</summary>
    [Theory]
    [InlineData("""<packages><package id="7zip" ID="git" /></packages>""")]
    [InlineData("""{ "Sources": [], "sources": [] }""")]
    [InlineData("""{ "Sources": [], "Sources": [] }""")]
    [InlineData("""{ "schemaVersion": 1, "schemaVersion": 1 }""")]
    [InlineData("""{ "Sources": [ { "Packages": [], "packages": [] } ] }""")]
    public void NamesGivenTwice_AreExplained(string text) => Assert.Contains("illisible", Assert.Throws<ImportException>(() => Read(text)).Message, StringComparison.Ordinal);

    [Fact]
    public void Secrets_AreNotListed()
    {
        var ntlite = Read("""
            <Preset xmlns="urn:schemas-nliteos-com:pn.v1">
              <Unattended><Comptes><AdminPassword>TopSecret1</AdminPassword><Password><Value>TopSecret2</Value></Password></Comptes></Unattended>
              <Commandes><Item>cmd /c outil.exe /password:TopSecret3 /quiet</Item><Item Password="TopSecret4" /></Commandes>
              <Jetons><Item name="ApiToken">TopSecret5</Item><Item name="UserPIN">2468</Item><Item name="ProductKey">AAAAA-BBBBB</Item></Jetons>
              <Tweaks><Item name="KeyboardDelay">31</Item></Tweaks>
            </Preset>
            """);
        var text = string.Join('\n', ntlite.NotImported);
        Assert.DoesNotContain("TopSecret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2468", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAAA", text, StringComparison.Ordinal);
        Assert.Contains("/quiet", text, StringComparison.Ordinal);
        Assert.Contains("KeyboardDelay] = 31", text, StringComparison.Ordinal);

        var chocolatey = Read("""<packages><package id="git" password="ChocoPw1" /><package password="ChocoPw2" /></packages>""");
        Assert.DoesNotContain("ChocoPw", string.Join('\n', chocolatey.NotImported), StringComparison.Ordinal);
        Assert.Equal(["git/password", "package"], chocolatey.NotImported.Select(i => i.Path));
    }

    [Fact]
    public void RegistryFile_BecomesOperations()
    {
        var import = PresetImporter.Read([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Exemple]\r\n\"Nom\"=\"été\"\r\n\"N\"=dword:00000002\r\nn'importe quoi\r\n[-HKEY_CURRENT_USER\\Software\\Vieux]\r\n")], "a.txt");
        Assert.Equal(["Nom", "N", null], import.Preset.Registry.Operations.Select(o => o.Name));
        Assert.Equal(RegistryOperationKind.DeleteKey, import.Preset.Registry.Operations[2].Kind);
        Assert.Equal("ligne 6", Assert.Single(import.NotImported).Path);
    }

    /// <summary>La ruche chargée « HKU\Default » est le profil par défaut ; le profil d'un compte n'est pas dans une image.</summary>
    [Fact]
    public void RegistryFile_OfALoadedProfile_GoesToEveryAccount()
    {
        var import = Read("Windows Registry Editor Version 5.00\r\n\r\n[hkey_users\\default\\Software\\Exemple]\r\n\"A\"=dword:1\r\n[HKEY_USERS\\.DEFAULT\\Software\\Exemple]\r\n\"B\"=dword:1\r\n[HKEY_USERS\\S-1-5-20\\Software\\Exemple]\r\n\"C\"=dword:1\r\n");
        Assert.Equal([@"HKEY_CURRENT_USER\Software\Exemple", @"HKEY_USERS\.DEFAULT\Software\Exemple"], import.Preset.Registry.Operations.Select(o => o.Key));
        Assert.Equal("C", Assert.Single(import.NotImported).Value);
    }

    [Fact]
    public void NtlitePreset_KeepsOnlyNamesOfWindows()
    {
        // Formes relevées sur le forum de NTLite : aucun fichier réel complet n'a pu être obtenu.
        var import = Read("""
            <?xml version="1.0" encoding="utf-8"?>
            <Preset xmlns="urn:schemas-nliteos-com:pn.v1">
              <AppInfo><Version>2.3.5</Version></AppInfo>
              <Compatibility protectHidden="true"><ComponentFeatures><Feature enabled="no">Netflix</Feature></ComponentFeatures><MachineDrivers /></Compatibility>
              <Components><c>langime 'Input Method Editor (IME)'</c><c>Microsoft.BingNews 'News'</c></Components>
              <Features><Feature name="NetFx3">true</Feature><Feature name="Fonction inventée">true</Feature></Features>
              <Packages><File>D:\WinUpdates\Windows11.0-KB5043080-x64.msu</File><File>D:\Outils\agent.exe</File><File>D:\WinUpdates\securityhealthsetup.exe</File></Packages>
              <Drivers><File>D:\Pilotes\net\e1d.inf</File></Drivers>
              <Tweaks><Settings><TweakGroup name="Compte"><Tweak name="System\\EnableLUA">1</Tweak></TweakGroup></Settings></Tweaks>
              <Unattended mode="1"><unattend xmlns="urn:schemas-microsoft-com:unattend"><settings pass="specialize"><component name="Microsoft-Windows-Shell-Setup"><ComputerName>PC-1</ComputerName></component></settings></unattend></Unattended>
            </Preset>
            """);
        var preset = import.Preset;
        Assert.Equal(["Microsoft.BingNews"], preset.Components.RemoveAppx);
        Assert.Equal(["NetFx3"], preset.Features.EnableFeatures);
        Assert.Equal([@"D:\WinUpdates\Windows11.0-KB5043080-x64.msu", @"D:\WinUpdates\securityhealthsetup.exe"], preset.Updates.Packages.Select(p => p.Path));
        Assert.Equal([@"D:\Pilotes\net\e1d.inf"], preset.Drivers.Sources.Select(p => p.Path));
        Assert.Equal("PC-1", preset.Unattend.ComputerName);
        Assert.Equal(
            [
                "Preset/Compatibility/ComponentFeatures/Feature", "Preset/Components/c", "Preset/Features/Feature[Fonction inventée]", "Preset/Packages/File",
                @"Preset/Tweaks/Settings/TweakGroup[Compte]/Tweak[System\\EnableLUA]",
            ],
            import.NotImported.Select(i => i.Path));
    }

    /// <summary>Un nom complet de capacité suffit à la reconnaître ; une fonctionnalité que le catalogue n'a pas garde son nom.</summary>
    [Fact]
    public void NtlitePreset_TakesWindowsNamesOutsideTheCatalog()
    {
        var preset = Read("""
            <Preset xmlns="urn:schemas-nliteos-com:pn.v1">
              <Components><c>App.StepsRecorder~~~~0.0.1.0 'Enregistreur'</c><c>OpenSSH.Client~~~~0.0.1.0</c><c>Language.Basic~~~fr-FR~0.0.1.0</c><c>telemetrie~interne</c><c>Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1</c></Components>
              <Features><Feature name="TelnetClient">true</Feature><Feature name="WorkFolders-Client">false</Feature><Feature name="Nom avec espaces">true</Feature></Features>
            </Preset>
            """);
        Assert.Equal(["App.StepsRecorder~~~~0.0.1.0", "OpenSSH.Client~~~~0.0.1.0", "Language.Basic~~~fr-FR~0.0.1.0"], preset.Preset.Components.RemoveCapabilities);
        Assert.Equal(["TelnetClient"], preset.Preset.Features.EnableFeatures);
        Assert.Equal(["WorkFolders-Client"], preset.Preset.Components.DisableFeatures);
        Assert.Equal(["Preset/Components/c", "Preset/Components/c", "Preset/Features/Feature[Nom avec espaces]"], preset.NotImported.Select(i => i.Path));
    }

    /// <summary>Le fichier de réponses d'un preset NTLite a les mêmes remarques qu'un fichier de réponses seul.</summary>
    [Fact]
    public void NtlitePreset_GivesTheRemarksOfItsAnswerFile()
    {
        const string file = """<unattend xmlns="urn:schemas-microsoft-com:unattend"><!-- Parc --><settings pass="specialize"><component name="Microsoft-Windows-Fictif"><Reglage>1</Reglage></component></settings></unattend>""";
        var expected = Read(file).Issues;
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Select(i => i.Code), Read($"""<Preset xmlns="urn:schemas-nliteos-com:pn.v1"><Unattended>{file}</Unattended></Preset>""").Issues.Select(i => i.Code));
    }

    [Fact]
    public void UpdateFolder_IsReadWithItsSubfolders()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-maj-").FullName;
        try
        {
            foreach (var file in new[] { "w100-x64/glb/windows10.0-kb5044273-x64_abc.msu", "w100-x64/glb/windows10.0-kb5043130-x64.cab", "w100-x64/glb/windows10.0-kb5043130-x64-express.cab", "wsus/wsusscn2.cab", "cpp/vcredist2019_x64.exe", "wsus/securityhealthsetup_ee65.exe", "lisezmoi.txt" })
            {
                var path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, string.Empty);
            }

            var import = PresetImporter.Read(root);
            Assert.Equal(["windows10.0-kb5043130-x64.cab", "windows10.0-kb5044273-x64_abc.msu", "securityhealthsetup_ee65.exe"], import.Preset.Updates.Packages.Select(p => Path.GetFileName(p.Path)));
            Assert.Equal(3, import.NotImported.Count);
            Assert.Throws<ImportException>(() => PresetImporter.Read(Directory.CreateDirectory(Path.Combine(root, "vide")).FullName));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UpdateFolder_CountsOnlyUpdates()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-maj-").FullName;
        try
        {
            void Write(string prefix, string extension)
            {
                for (var i = 0; i < 5003; i++)
                {
                    File.WriteAllText(Path.Combine(root, $"{prefix}{i:D4}{extension}"), string.Empty);
                }
            }

            Write("a", ".txt");
            File.WriteAllText(Path.Combine(root, "windows11.0-kb5043080-x64.msu"), string.Empty);
            var import = PresetImporter.Read(root);
            Assert.Single(import.Preset.Updates.Packages);
            Assert.Empty(import.NotImported);

            Write("b", ".msu");
            import = PresetImporter.Read(root);
            Assert.Equal(5000, import.Preset.Updates.Packages.Count);
            Assert.Contains("4 fichiers", Assert.Single(import.NotImported).ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AnswerFile_ReplacesItsPartsOfThePreset()
    {
        var import = Read(AnswerFileReaderTests.Wsim);
        Assert.Contains(import.Parts, p => p.Id == "unattend");
        var current = new Preset { Name = "Atelier", Unattend = { ComputerName = "ANCIEN", ComputerNameMode = ComputerNameMode.Fixed, RegisteredOwner = "Avant" }, Components = { RemoveAppx = ["A"] } };
        var merged = PresetMerger.Merge(current, import.Preset, new PresetMergeOptions { Mode = import.DefaultMode }).Preset;
        Assert.Equal(("Atelier", "PC-42", null), (merged.Name, merged.Unattend.ComputerName, merged.Unattend.RegisteredOwner));
        Assert.Equal(["A"], merged.Components.RemoveAppx);
        Assert.NotNull(import.AnswerFile);
    }

    /// <summary>Ce qu'un fichier écrit compte même s'il vaut le réglage d'un preset neuf ; ce qu'il n'écrit pas ne dit rien.</summary>
    [Fact]
    public void GivenSettings_ComeFromTheFile()
    {
        const string file = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <TimeZone>Romance Standard Time</TimeZone>
                  <OOBE><HideEULAPage>true</HideEULAPage></OOBE>
                </component>
              </settings>
            </unattend>
            """;
        var import = Read(file);
        Assert.Equal(["unattend.timeZone", "unattend.hideEulaPage"], import.Given);
        Assert.Equal(import.Given, Read($"""<Preset xmlns="urn:schemas-nliteos-com:pn.v1"><Unattended>{file}</Unattended></Preset>""").Given);
        Assert.Equal(import.Given, import.With([new NotImportedItem("a", null, "b")]).Given);
        var current = new Preset { Unattend = { TimeZone = "UTC", HideEulaPage = false, HideOemRegistration = false } };
        Assert.Contains("unattend.hideEulaPage", PresetMerger.Merge(current, import.Preset, new PresetMergeOptions { Given = import.Given }).Conflicts.Select(c => c.Path));
        Assert.DoesNotContain("unattend.hideEulaPage", PresetMerger.Merge(current, import.Preset).Conflicts.Select(c => c.Path));
    }

    /// <summary>Un fichier qui laisse Windows choisir la langue ou le fuseau donne un preset sans erreur.</summary>
    [Fact]
    public void SettingsAbsentFromTheFile_AreNotErrors()
    {
        var import = Read("""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <ComputerName>PC-42</ComputerName>
                </component>
              </settings>
            </unattend>
            """);
        Assert.Equal((string.Empty, string.Empty), (import.Preset.Unattend.TimeZone, import.Preset.Unattend.UILanguage));
        Assert.DoesNotContain(PresetValidator.Validate(import.Preset), i => i.Severity == IssueSeverity.Error);
    }
}
