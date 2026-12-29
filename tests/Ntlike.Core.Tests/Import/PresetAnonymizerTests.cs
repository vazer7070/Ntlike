using System.Collections.Concurrent;
using System.Net;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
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
