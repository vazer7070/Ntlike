using System.Collections.Concurrent;
using System.Net;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetAnonymizerTests
{
    /// <summary>Marque reconnaissable, absente de tout nom public.</summary>
    private const string Mark = "Zyxwvut";

    [Fact]
    public void EveryText_IsReplacedOrKnownToBePublicOrListedForReview()
    {
        var problems = new ConcurrentBag<string>();
        Parallel.ForEach(PresetFiller.Paths, path =>
        {
            var result = PresetAnonymizer.Anonymize(PresetFiller.With(path, text: _ => Mark));
            if (!PresetSerializer.Save(result.Preset).Contains(Mark, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var plain = PrivacyMap.WithoutIndexes(path);
            if (PrivacyMap.Of(path) != PrivacyKind.Public && !result.ToReview.Any(r => PrivacyMap.WithoutIndexes(r) == plain))
            {
                problems.Add($"{path} : gardé sans le dire");
            }
        });
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Order()));
    }

    [Fact]
    public void PropertyMissingFromTheMap_IsReplaced()
    {
        Assert.Equal(PrivacyKind.Unknown, PrivacyMap.Of("linux.packages.nouveau"));
        Assert.Equal(PrivacyKind.Unknown, PrivacyMap.Of("nouvelleSection.liste[3].nom"));
        Assert.All(PrivacyMap.Paths, p => Assert.NotNull(PresetTree.Normalize(p.Split('.')[0])));
        var existing = PresetFiller.Paths.Select(PrivacyMap.WithoutIndexes).ToList();
        Assert.All(PrivacyMap.Paths, p => Assert.Contains(existing, e => PresetParts.IsWithin(e, p)));
    }

    [Fact]
    public void EverySecret_IsAskedForInstead()
    {
        var result = PresetAnonymizer.Anonymize(PresetFiller.Full(text: p => p.EndsWith(".data", StringComparison.Ordinal) ? "Tr3sSecret" : Mark));
        var secrets = PresetSecrets.Find(result.Preset);
        Assert.True(secrets.Count > 15);
        Assert.All(secrets, s => Assert.Equal((SecretStorage.Prompt, null), (s.Secret.Storage, s.Secret.Data)));
        Assert.All(secrets, s => Assert.Contains(result.Changes, c => c.Path == s.Path && c.Before == "•••"));
        Assert.DoesNotContain("Tr3sSecret", string.Join('\n', result.Changes) + PresetSerializer.Save(result.Preset).Replace("\"data\": \"Tr3sSecret\"", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Preset_KeepsItsMeaningAndLosesItsNames()
    {
        var preset = PrivatePreset();
        var before = PresetSerializer.Save(preset);
        var result = PresetAnonymizer.Anonymize(preset);
        Assert.Equal(before, PresetSerializer.Save(preset));

        var text = PresetSerializer.Save(result.Preset);
        foreach (var leak in new[] { "contoso", "dupont", "jdupont", "srv-fog", "10.20.", "192.168.", "Secret1", "Secret2", "abcSecret", "Compta", "WiFi-Interne", "VK7JG", "00:11:22", "Mot2passe", "S4XYZ", "Accueil" })
        {
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
        }

        // Un même nom garde le même remplacement, partout.
        var anonymous = result.Preset;
        Assert.Equal(anonymous.Domain.Domain, anonymous.Deployment.Fog.ServerUrl.Split('/')[2].Split('.', 2)[1]);
        Assert.Contains(anonymous.Domain.Domain!, anonymous.PostSetup.Scripts[0].Content, StringComparison.Ordinal);
        Assert.Equal(anonymous.Unattend.LocalAccounts[0].Name, anonymous.Additions.NetworkDrives[0].Account!.Split('\\')[1]);
        Assert.EndsWith(".msi", anonymous.PostSetup.Software[0].Source, StringComparison.Ordinal);
        Assert.Equal("PC-{SERIAL}", anonymous.Unattend.ComputerName);
        Assert.Contains("KB5043080", anonymous.Updates.Packages[0].Path, StringComparison.Ordinal);
        Assert.Equal(["Microsoft.BingNews"], anonymous.Components.RemoveAppx);

        // Le réseau garde sa forme : la plage reste dans le sous-réseau.
        Assert.True(IPAddress.TryParse(anonymous.Deployment.Pxe.RangeStart, out var start));
        Assert.Equal(anonymous.Deployment.Pxe.Subnet![..^1], start.ToString()[..(start.ToString().LastIndexOf('.') + 1)]);

        // Refaire l'opération ne change plus rien.
        Assert.Equal(text, PresetSerializer.Save(PresetAnonymizer.Anonymize(anonymous).Preset));
        Assert.Contains("postSetup.scripts[0].content", result.ToReview);
    }

    /// <summary>Un jeton de dossier n'est pas un nom : il reste la racine du chemin.</summary>
    [Fact]
    public void FolderToken_StaysTheRootOfThePath()
    {
        var preset = new Preset
        {
            Output = { IsoPath = @"{output}\Contoso.iso" },
            Drivers = { Sources = [new() { Path = @"{preset}\Contoso\Pilotes" }, new() { Path = "{workspace}/Contoso" }] },
            Linux = { Output = { Iso = { Path = "{output}/contoso.iso" } } },
            Settings = { OemFolder = "{preset}" },
        };
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        Assert.Matches(@"^\{output\}\\fichier\d+\.iso$", result.Output.IsoPath);
        Assert.Matches(@"^\{preset\}\\fichiers\\dossier\d+$", result.Drivers.Sources[0].Path);
        Assert.Matches(@"^\{workspace\}/dossier\d+$", result.Drivers.Sources[1].Path);
        Assert.Matches(@"^\{output\}/fichier\d+\.iso$", result.Linux.Output.Iso.Path);
        Assert.Equal("{preset}", result.Settings.OemFolder);
        Assert.Equal(PresetSerializer.Save(result), PresetSerializer.Save(PresetAnonymizer.Anonymize(result).Preset));
    }

    /// <summary>Un domaine qui porte le nom d'une ville ou d'un service ne déforme pas ce que Windows et Linux nomment.</summary>
    [Fact]
    public void KnownNames_AreNotTakenForTheOrganization()
    {
        var preset = new Preset
        {
            Name = "paris",
            Domain = { Mode = DomainJoinMode.Unattend, Domain = "paris.fr", Username = "jonction" },
            Unattend = { RegisteredOrganization = "Spooler Romance Hyper", TimeZone = "Romance Standard Time" },
            Components = { DisableFeatures = ["Microsoft-Hyper-V-All"], RemoveAppx = ["Microsoft.BingNews", "Paris.Application"] },
            Services = { Changes = [new() { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] },
            Linux =
            {
                Identity = { TimeZone = "Europe/Paris", KeyboardLayout = "fr" },
                Packages = { Install = ["nginx", "paris-agent"] },
            },
        };
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        Assert.Equal(("Europe/Paris", "fr"), (result.Linux.Identity.TimeZone, result.Linux.Identity.KeyboardLayout));
        Assert.Equal(("Romance Standard Time", "Spooler", "Microsoft-Hyper-V-All"), (result.Unattend.TimeZone, result.Services.Changes[0].Name, result.Components.DisableFeatures[0]));
        Assert.Equal("Microsoft.BingNews", result.Components.RemoveAppx[0]);
        Assert.DoesNotContain("paris", result.Components.RemoveAppx[1] + result.Linux.Packages.Install[1] + result.Name + result.Domain.Domain, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Result_HasNoNewError()
    {
        var presets = PresetTemplates.List().Select(t => PresetTemplates.Create(t.Id)).Append(PrivatePreset());
        Assert.All(presets, preset =>
        {
            var known = Codes(preset);
            var added = Codes(PresetAnonymizer.Anonymize(preset).Preset).Except(known).ToList();
            Assert.True(added.Count == 0, $"{preset.Name} : {string.Join(" | ", added)}");
        });

        static HashSet<string> Codes(Preset preset) =>
            PresetValidator.Validate(preset).Where(i => i.Severity == IssueSeverity.Error).Select(i => $"{i.Code} {i.Path}").ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Un fragment est lu comme NTLike le lit : plusieurs composants, préfixes de Windows non déclarés, clés en minuscules.</summary>
    [Theory]
    [InlineData("""<component name="A" wcm:action="add"><UserData><ProductKey><Key>abcde-fghij-klmno-pqrst-uvwxy</Key></ProductKey></UserData><AutoLogon><Password><Value>Mot2passe!</Value></Password></AutoLogon></component><component name="B"><UserAccounts><DomainAccounts/></UserAccounts></component>""")]
    [InlineData("""<component name="A"><AdministratorPassword>Mot2passe!</AdministratorPassword></component><component name="B"><AccountData>Mot2passe!</AccountData></component>""")]
    [InlineData("""<component name="A"><AccountData>Mot2passe!</AccountData></component>""")]
    [InlineData("""<component name="A"><LocalAccount wcm:action="add"><Password><Value>Mot2passe!</Value><PlainText>true</PlainText></Password></LocalAccount></component>""")]
    [InlineData("""<component name="A"><WLANProfile><keyMaterial>Mot2passe!</keyMaterial></WLANProfile></component>""")]
    [InlineData("""<component name="A"><LocalAccount autre:action="add"><Password><Value>Mot2passe!</Value><PlainText>true</PlainText></Password></LocalAccount><AccountData>Mot2passe!</AccountData>""")]
    [InlineData("""<component name="A"><Password>Mot2passe!""")]
    [InlineData("""<component name="A"><!-- <Password>Mot2passe!</Password> --><Path>a &lt; b</Path></component>""")]
    public void Fragments_LoseTheirPasswords(string xml)
    {
        var preset = new Preset { Unattend = { Fragments = [new() { Name = "A", Xml = xml }] } };
        var isValid = UnattendFragments.Parse(preset.Unattend.Fragments[0], out _, out _) is not null;
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        var fragment = result.Unattend.Fragments[0];
        Assert.DoesNotContain("Mot2passe", fragment.Xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abcde-", fragment.Xml, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(isValid, UnattendFragments.Parse(fragment, out _, out _) is not null);
        Assert.StartsWith("<component name=\"A\"", fragment.Xml, StringComparison.Ordinal);
        Assert.Equal(PresetSerializer.Save(result), PresetSerializer.Save(PresetAnonymizer.Anonymize(result).Preset));
    }

    /// <summary>Secrets que le preset dit secrets, ou qu'une commande connue porte.</summary>
    [Fact]
    public void SecretsOutsideTheirFields_AreEmptied()
    {
        string[] commands =
        [
            "net user martin Mot2passe! /add", "net.exe user \"martin\" \"Mot2passe!\"", @"net use Z: \\srv\p Mot2passe! /user:martin", @"net use Z: \\srv\p /user:martin Mot2passe!",
            "schtasks /create /tn a /ru martin /rp Mot2passe!", "cmdkey /add:srv /user:martin /pass:Mot2passe!", "wpa_psk=Mot2passe!", "psk=\"Mot2passe!\"",
            "chpasswd <<FIN\nmartin:Mot2passe!\nroot:Mot2passe!\nFIN\necho fin", "chpasswd <<< \"martin:Mot2passe!\"", "$xml = '<keyMaterial>Mot2passe!</keyMaterial>'",
            "echo 'martin:Mot2passe!' | chpasswd", "echo root:Mot2passe! | sudo chpasswd", "curl -u martin:Mot2passe! https://exemple.test/", "curl --user 'martin:Mot2passe!' https://exemple.test/",
        ];
        var preset = new Preset
        {
            Registry =
            {
                Operations =
                [
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "Licence", Type = RegistryValueType.String, Data = "Mot2passe!", Sensitive = true },
                    new() { Key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", Name = "DefaultPassword", Type = RegistryValueType.String, Data = "Mot2passe!" },
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "Couleur", Type = RegistryValueType.String, Data = "bleu" },
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "DisablePasswordReveal", Data = "1" },
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "Code", Data = "4321", Sensitive = true },
                ],
            },
            Additions = { EnvironmentVariables = [new() { Name = "API_TOKEN", Value = "Mot2passe!" }, new() { Name = "EDITOR", Value = "notepad" }] },
            Linux =
            {
                Settings =
                {
                    Environment = [new() { Name = "API_TOKEN", Value = "Mot2passe!" }, new() { Name = "EDITOR", Value = "nano" }],
                    Values =
                    [
                        new() { File = "/etc/app.conf", Key = "password", Value = "Mot2passe!" }, new() { File = "/etc/ssh/sshd_config", Key = "PasswordAuthentication", Value = "no" },
                        new() { File = "/etc/app.conf", Key = "token" },
                    ],
                },
                Desktop = { Dconf = [new() { Key = "/system/proxy/http/authentication-password", Value = "'Mot2passe!'" }] },
            },
            PostSetup =
            {
                Scripts =
                [
                    new() { Name = "Secret", Content = "inscrire Mot2passe!", Arguments = "-x Mot2passe!", ContainsSecret = true },
                    .. commands.Select((c, i) => new ScriptItem { Name = "Commande " + i, Content = c }),
                    new() { Name = "Rien", Content = "net user martin /delete\nnet use Z: /delete\nnet user\ncurl -u $u:$p\nnet user martin $p\nnet user martin * /add\ncurl -u" },
                ],
            },
        };
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        var text = PresetSerializer.Save(result);
        Assert.True(!text.Contains("Mot2passe", StringComparison.Ordinal), string.Join('\n', result.PostSetup.Scripts.Select(s => s.Content).Where(c => c?.Contains("Mot2passe", StringComparison.Ordinal) == true)));
        Assert.Equal(["********", "********", "bleu", "1", "0"], result.Registry.Operations.Select(o => o.Data));
        Assert.Contains(PresetAnonymizer.Anonymize(preset).Changes, c => c is { Path: "registry.operations[1].data", Before: "•••" });
        Assert.Equal(["********", "nano"], result.Linux.Settings.Environment.Select(v => v.Value));
        Assert.Equal(["********", "no", null], result.Linux.Settings.Values.Select(v => v.Value));
        Assert.Equal("'********'", result.Linux.Desktop.Dconf[0].Value);
        Assert.DoesNotContain(PresetAnonymizer.Anonymize(preset).Changes, c => $"{c} {c.Before} {c.After}".Contains("Mot2passe", StringComparison.Ordinal));
        Assert.Equal(("bleu", "notepad"), (result.Registry.Operations[2].Data, result.Additions.EnvironmentVariables[1].Value));
        Assert.Equal("net user martin /delete\nnet use Z: /delete\nnet user\ncurl -u $u:$p\nnet user martin $p\nnet user martin * /add\ncurl -u", result.PostSetup.Scripts[^1].Content);
        Assert.Equal(text, PresetSerializer.Save(PresetAnonymizer.Anonymize(result).Preset));
    }

    /// <summary>Noms écrits dans un fragment et nulle part ailleurs.</summary>
    [Fact]
    public void Fragments_LoseTheirNames()
    {
        const string xml = """
            <component name="A"><Credentials><Domain>zyxcorp</Domain><Username>zyxmartin</Username></Credentials><Path>\\zyxserveur\zyxpartage\a.wim</Path>
            <OEMInformation><SupportPhone>01 23 45 67 89</SupportPhone><Manufacturer>Dell</Manufacturer></OEMInformation></component>
            """;
        var preset = new Preset { Unattend = { Fragments = [new() { Name = "A", Xml = xml }] } };
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        var text = result.Unattend.Fragments[0].Xml;
        Assert.DoesNotContain("zyx", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("01 23", text, StringComparison.Ordinal);
        Assert.Contains("<Manufacturer>Dell</Manufacturer>", text, StringComparison.Ordinal);
        Assert.Equal(text, PresetAnonymizer.Anonymize(result).Preset.Unattend.Fragments[0].Xml);
    }

    [Fact]
    public void SerialNumbersAndNames_OfLinux_AreReplaced()
    {
        var preset = new Preset
        {
            System = PresetSystem.Linux,
            Linux =
            {
                Install =
                {
                    Disk = "/dev/disk/by-id/ata-Samsung_SSD_870_EVO_1TB_S64DNL0T123456", MoreDisks = ["/dev/disk/by-id/ata-WDC_WD40EFRX-68N32N0_WD-WCC4J1234567", "/dev/sda"],
                    Profiles = [new() { HostName = "poste1", Disk = "WCC4J1234567" }, new() { HostName = "poste2", Disk = "largest" }],
                },
                Output = { Archive = { Wsl = { Name = "Martin-Ubuntu" } } },
            },
        };
        var result = PresetAnonymizer.Anonymize(preset).Preset;
        var text = PresetSerializer.Save(result);
        Assert.DoesNotContain("S64DNL0T123456", text, StringComparison.Ordinal);
        Assert.DoesNotContain("WCC4J1234567", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Martin", text, StringComparison.Ordinal);
        Assert.StartsWith("/dev/disk/by-id/ata-Samsung_SSD_870_EVO_1TB_", result.Linux.Install.Disk, StringComparison.Ordinal);
        Assert.Equal(("/dev/sda", "largest"), (result.Linux.Install.MoreDisks[1], result.Linux.Install.Profiles[1].Disk));
        Assert.EndsWith("-" + result.Linux.Install.Profiles[0].Disk, result.Linux.Install.MoreDisks[0], StringComparison.Ordinal);
        Assert.Equal(text, PresetSerializer.Save(PresetAnonymizer.Anonymize(result).Preset));
    }

    private static Preset PrivatePreset() => new()
    {
        Name = "Postes Contoso Accueil",
        Author = "Jean Dupont",
        Description = "Salle de réunion",
        Components = { RemoveAppx = ["Microsoft.BingNews"] },
        Updates = { Packages = [new() { Path = @"D:\Contoso\windows11.0-kb5043080-x64_1234.msu".Replace("kb5043080", "KB5043080", StringComparison.Ordinal) }] },
        Additions =
        {
            WifiProfiles = [new() { Ssid = "WiFi-Interne", Key = SecretValue.FromPlain("Mot2passe!") }],
            NetworkDrives = [new() { Letter = "S", Path = @"\\srv-fichiers\compta", Account = @"CONTOSO\jdupont" }],
            NetworkAdapters = [new() { Match = "Ethernet", Addresses = ["10.20.3.4/24"], Gateways = ["10.20.3.1"], DnsServers = ["10.20.3.2"], DnsSuffix = "contoso.local" }],
            Printers = [new() { Name = "Accueil Contoso", Host = "10.20.3.9", DriverName = "Microsoft IPP Class Driver" }],
        },
        Unattend =
        {
            ComputerNameMode = ComputerNameMode.Pattern,
            ComputerName = "CONTOSO-{SERIAL}",
            RegisteredOwner = "Jean Dupont",
            RegisteredOrganization = "Contoso France SAS",
            ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T",
            LocalAccounts = [new() { Name = "jdupont", DisplayName = "Jean Dupont", Password = SecretValue.FromPlain("Secret1!") }],
            Fragments = [new() { Name = "Reseau", Pass = UnattendPass.Specialize, Xml = "<component name=\"Microsoft-Windows-UnattendedJoin\"><Identification><Credentials><Domain>contoso.local</Domain><Password>Secret1!</Password><Username>jdupont</Username></Credentials></Identification></component>" }],
        },
        Domain =
        {
            Mode = DomainJoinMode.Unattend, Domain = "contoso.local", OrganizationalUnit = "OU=Compta,DC=contoso,DC=local", Username = "svc-jonction", Password = SecretValue.FromPlain("Secret1!"),
        },
        PostSetup =
        {
            Software = [new() { Name = "Agent Contoso", Kind = SoftwareKind.Msi, Source = @"\\srv-fichiers\logiciels\Contoso Agent.msi", Arguments = "SERVER=srv-fog.contoso.local TOKEN=abcSecret" }],
            Scripts = [new() { Name = "Partage", Content = "net use X: \\\\srv-fichiers\\commun /user:CONTOSO\\jdupont Secret1!\nping 192.168.7.8 # contoso.local 00:11:22:33:44:55 jean.dupont@contoso.fr".Replace("jdupont Secret1!", "jdupont /password:Secret1!", StringComparison.Ordinal) }],
        },
        Deployment =
        {
            Fog = { Enabled = true, ServerUrl = "http://srv-fog.contoso.local/fog", ApiToken = SecretValue.FromPlain("Secret2"), ImageName = "Contoso-W11" },
            Pxe = { ServerAddress = "10.20.3.5", Subnet = "10.20.3.0", SubnetMask = "255.255.255.0", RangeStart = "10.20.3.100", RangeEnd = "10.20.3.200", Gateway = "10.20.3.1" },
        },
    };
}
