using System.IO.Compression;
using System.Text.Json;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.Commands;

public sealed class ArtifactCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Fog_WritesTheSameFilesAsABuild()
    {
        var preset = FogPreset();
        preset.Deployment.Fog.GenerateIpxeMenu = true;
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\serveur\deploiement$";

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var plan = new PlanBuilder(BuildHostToolLocator.Instance, NoPlanInputs.Instance).Build(
            preset,
            new BuildRequest { SourcePath = @"C:\NTLike\source.iso", WorkspaceRoot = @"C:\NTLike", Timestamp = _host.Host.Now },
            SecretResolver.Basic,
            PresetValidationContexts.FromCatalogs());
        var expected = plan.AllActions.OfType<WriteTextFileAction>().Where(a => a.Path.StartsWith(@"C:\NTLike\Output\FOG\", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, expected.Count);
        foreach (var file in expected)
        {
            var relative = file.Path[@"C:\NTLike\Output\FOG\".Length..].Replace('\\', Path.DirectorySeparatorChar);
            Assert.Equal(TextFileEncodings.GetBytes(file.Content, file.Encoding), File.ReadAllBytes(OutputFile(relative)));
            Assert.Contains(relative, result.Output);
        }

        Assert.Equal(expected.Count, Directory.EnumerateFiles(OutputFile("."), "*", SearchOption.AllDirectories).Count());
        AssertNoSecret(result);
    }

    [Fact]
    public void Fog_OnlySelectsTheArtifacts()
    {
        var preset = TestPresets.Simple();

        var disabled = Run("fog", "artifacts", preset, "--only", "IPXE");
        var none = Run("fog", "artifacts", FogPreset(captureKit: false));
        var unknown = Run("fog", "artifacts", preset, "--only", "iso");

        Assert.Equal(ExitCodes.Success, disabled.ExitCode);
        Assert.Equal([DeploymentLayout.ReadmeFileName, DeploymentLayout.IpxeScriptFileName, DeploymentLayout.PxeMenuEntryFileName], Files().Select(Path.GetFileName));
        Assert.Contains("NTL-FOG-022", disabled.Output);
        Assert.Equal(ExitCodes.InvalidArguments, none.ExitCode);
        Assert.Contains("--only", none.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, unknown.ExitCode);
        Assert.Contains("capture-kit, ipxe, snapins, registration", unknown.Errors);
    }

    /// <summary>Sans accès SSH, l'extension d'inscription s'installe à la main : ses fichiers s'obtiennent sans image ni construction.</summary>
    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void Fog_WritesTheInstallerOfTheRegistrationPlugin(PresetSystem system)
    {
        var preset = FogPreset();
        preset.System = system;
        var registration = preset.Deployment.Fog.Registration;
        (registration.Enabled, registration.NameMask, registration.Plugin.Enabled) = (true, "UC{MAC:12}", true);
        preset.Deployment.Fog.Publish.Enabled = true;

        var result = Run("fog", "artifacts", preset, "--only", " Registration");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Equal(["NtlikeRegistration.php", "install.sh", "plugin.config.php", "rule.php"], Names());
        Assert.Contains("UC{MAC:12}", File.ReadAllText(OutputFile("Registration/rule.php")), StringComparison.Ordinal);
        AssertNoSecret(result);

        // --only ne garde que ce qu'il nomme ; sans lui, l'installateur accompagne le reste, même seul.
        Directory.Delete(OutputFile("."), recursive: true);
        Assert.Equal(system == PresetSystem.Windows ? ExitCodes.Success : ExitCodes.InvalidArguments, Run("fog", "artifacts", preset, "--only", "ipxe").ExitCode);
        Assert.False(Directory.Exists(OutputFile("Registration")));
        (preset.Deployment.Fog.GenerateCaptureKit, preset.Deployment.Fog.GenerateSnapins) = (false, false);
        Assert.Equal(ExitCodes.Success, Run("fog", "artifacts", preset).ExitCode);
        Assert.True(File.Exists(OutputFile("Registration/install.sh")));

        registration.Plugin.Enabled = false;
        var refused = Run("fog", "artifacts", preset, "--only", "registration");
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("registration.plugin.enabled", refused.Errors, StringComparison.Ordinal);

        IEnumerable<string?> Names() => Files().Select(Path.GetFileName);
    }

    /// <summary>Le script de la fiche de l'hôte se lance lui aussi à la main sur un serveur sans accès SSH.</summary>
    [Fact]
    public void Fog_WritesTheHostScript_WhenNothingElseIsAsked()
    {
        var preset = FogPreset(captureKit: false);
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{MAC:6}";
        preset.Unattend.ComputerNameAddress = ComputerNameAddress.FogHost;

        var result = Run("fog", "artifacts", preset);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains(Files(), f => f.EndsWith("install.sh", StringComparison.Ordinal));
    }

    [Fact]
    public void Fog_PackagesSnapinsWithoutPowerShell()
    {
        _directory.Write("logiciels/outil.msi", "contenu du paquet");
        var preset = FogPreset(captureKit: false);
        preset.Deployment.Fog.GenerateSnapins = true;
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil maison", Kind = SoftwareKind.Msi, Source = @"{preset}\logiciels\outil.msi", Arguments = "ALLUSERS=1" });

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using (var package = ZipFile.OpenRead(OutputFile("Snapins/Outil-maison.zip")))
        {
            Assert.Equal(["Files/outil.msi", "ntlike-install.cmd", "ntlike-install.ps1"], package.Entries.Select(e => e.FullName));
        }

        using var manifest = JsonDocument.Parse(File.ReadAllText(OutputFile("Snapins/" + DeploymentLayout.SnapinManifestFileName)));
        Assert.Equal("Outil-maison.zip", manifest.RootElement[0].GetProperty("file").GetString());
        Assert.Empty(_host.Runner.Requests);

        // Une seconde génération remplace le paquet.
        Assert.Equal(ExitCodes.Success, Run("fog", "artifacts", preset).ExitCode);
    }

    /// <summary>Un preset Linux donne ses snapins sans image ni machine Linux.</summary>
    [Fact]
    public void Fog_WritesTheSnapinsOfALinuxPreset()
    {
        var preset = FogPreset(captureKit: false);
        preset.System = PresetSystem.Linux;
        preset.Linux.Software.Items.Add(new() { Name = "Premier", Source = _directory.Write("premier.deb", "1") });
        preset.Linux.Software.Items.Add(new() { Name = "Second", Source = _directory.Write("second.sh", "exit 0") });

        var none = Run("fog", "artifacts", preset);
        var second = Run("fog", "artifacts", preset, "--item", "2");
        var absent = Run("fog", "artifacts", preset, "--item", "3");

        Assert.Equal(ExitCodes.InvalidArguments, none.ExitCode);
        Assert.Contains("aucun snapin", none.Errors);
        Assert.True(second.ExitCode == ExitCodes.Success, second.All);
        using var package = ZipFile.OpenRead(Assert.Single(Files(), f => f.EndsWith(".zip", StringComparison.Ordinal)));
        Assert.Contains(package.Entries, e => e.Name == "ntlike-install.sh");
        Assert.Contains(package.Entries, e => e.FullName == "files/001-software-second/logiciel");
        Assert.Equal(ExitCodes.InvalidArguments, absent.ExitCode);
    }

    [Fact]
    public void Fog_MissingSnapinFile_IsAnError()
    {
        var preset = FogPreset(captureKit: false);
        preset.Deployment.Fog.GenerateSnapins = true;
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"{preset}\absent.msi" });

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("fichier source introuvable", result.Output);
        Assert.False(Directory.Exists(OutputFile(".")));
    }

    [Fact]
    public void Fog_WritesOneSnapin_WithItsSecretOnly()
    {
        var preset = FogPreset();
        foreach (var name in new[] { "Premier", "Second", "Troisième" })
        {
            preset.PostSetup.Software.Add(new SoftwareItem
            {
                Name = name,
                Kind = SoftwareKind.Msi,
                Source = _directory.Write($"logiciels/{name}.msi", name),
                SecretArguments = SecretValue.FromEnvironment("CLE_" + name.ToUpperInvariant()),
            });
        }

        _host.Host.Variables["CLE_SECOND"] = "CLE=1234-abcd";

        // Commande d'un script exporté : les autres secrets ne sont pas demandés.
        var result = Run("fog", "artifacts", preset, "--only", "snapins", "--item", "2");

        Assert.True(result.ExitCode == ExitCodes.Success, result.Errors);
        Assert.DoesNotContain("1234-abcd", result.Output + result.Errors);
        Assert.Equal(["Second.zip"], Files().Select(Path.GetFileName));
        using var package = ZipFile.OpenRead(OutputFile("Snapins/Second.zip"));
        using var secret = new StreamReader(Assert.Single(package.Entries, e => e.FullName.StartsWith("Scripts/Secrets/", StringComparison.Ordinal)).Open());
        Assert.Equal("CLE=1234-abcd", secret.ReadToEnd());

        Assert.Equal(ExitCodes.InvalidArguments, Run("fog", "artifacts", preset, "--item", "4").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, Run("fog", "artifacts", preset, "--item", "0").ExitCode);
    }

    [Fact]
    public void OnlyTheSecretsOfTheArtifactsAreRead()
    {
        // Jeton d'API et mot de passe de jonction demandés à la construction : inutiles ici, donc jamais demandés.
        var preset = FogPreset();
        preset.Deployment.Fog.ApiToken = SecretValue.PromptAtBuild("Jeton d'API");
        preset.Deployment.Fog.AgentEnrollmentToken = SecretValue.FromEnvironment("JETON_ABSENT");
        preset.Domain.Password = SecretValue.PromptAtBuild("Mot de passe de jonction");
        preset.Unattend.LocalAccounts[0].Password = SecretValue.FromEnvironment("MDP_COMPTE");
        _host.Host.Variables["MDP_COMPTE"] = TestPresets.AccountPassword;

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(UnattendPassword.Encode(TestPresets.AccountPassword), File.ReadAllText(OutputFile("CaptureKit/" + DeploymentLayout.SysprepAnswerFileName)));
        Assert.Contains("(secrets)", result.Output);
        AssertNoSecret(result);
    }

    [Fact]
    public void UnresolvedSecret_IsAnErrorAndNothingIsWritten()
    {
        var preset = FogPreset();
        preset.Unattend.LocalAccounts[0].Password = SecretValue.FromEnvironment("MDP_ABSENT");

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-SECRET-001", result.Output);
        Assert.Contains("MDP_ABSENT", result.Output);
        Assert.False(Directory.Exists(OutputFile(".")));
    }

    [Fact]
    public void NoSecrets_WritesPlaceholders()
    {
        var preset = FogPreset();
        preset.Unattend.LocalAccounts[0].Password = SecretValue.FromEnvironment("MDP_ABSENT");

        var result = Run("fog", "artifacts", preset, "--no-secrets");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("(secrets fictifs)", result.Output);
        var answer = File.ReadAllText(OutputFile("CaptureKit/" + DeploymentLayout.SysprepAnswerFileName));
        Assert.Contains(Enumerable.Range(1, 9), n => answer.Contains(UnattendPassword.Encode($"Secret-non-resolu-{n:D4}"), StringComparison.Ordinal));
    }

    [Fact]
    public void Wds_ScriptsUseTheTargetDirectory()
    {
        var preset = WdsPreset();
        preset.Deployment.Wds.RunImport = true;

        var byDefault = Run("wds", "scripts", preset);
        var script = File.ReadAllText(OutputFile(DeploymentLayout.WdsInstallImageScriptFileName));
        var moved = Run("wds", "scripts", preset, "--target-dir", @"D:\L'atelier\WDS\");
        var movedScript = File.ReadAllText(OutputFile(DeploymentLayout.WdsInstallImageScriptFileName));

        Assert.Equal(ExitCodes.Success, byDefault.ExitCode);
        Assert.Contains(@"$UnattendFile = 'C:\NTLike\Output\WDS\NTLike-ImageUnattend.xml'", script);
        Assert.Equal(ExitCodes.Success, moved.ExitCode);
        Assert.Contains(@"$UnattendFile = 'D:\L''atelier\WDS\NTLike-ImageUnattend.xml'", movedScript);
        Assert.DoesNotContain(@"C:\NTLike\Output\WDS", movedScript);
        Assert.Equal(0xEF, File.ReadAllBytes(OutputFile(DeploymentLayout.WdsInstallImageScriptFileName))[0]);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void Wds_WritesPasswordsOnlyInTheImageAnswerFile()
    {
        var preset = WdsPreset();
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(TestPresets.AccountPassword) });
        preset.Deployment.Wds.ConfigureClientUnattend = true;
        preset.Deployment.Wds.ClientUsername = "wds";
        preset.Deployment.Wds.ClientPassword = SecretValue.FromPlain(TestPresets.JoinPassword);
        preset.Deployment.Wds.AttachUnattendSecrets = true;

        var result = Run("wds", "scripts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("NTL-WDS-005", result.Output);
        Assert.Contains("(secrets)", result.Output);
        Assert.True(File.Exists(OutputFile(DeploymentLayout.WdsClientUnattendFileName)));
        Assert.Contains(UnattendPassword.Encode(TestPresets.AccountPassword), File.ReadAllText(OutputFile("NTLike-ImageUnattend.xml")));
        Assert.All(Files().Where(f => !f.EndsWith("NTLike-ImageUnattend.xml", StringComparison.Ordinal)), f =>
        {
            var text = File.ReadAllText(f);
            Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, text));
            Assert.DoesNotContain(UnattendPassword.Encode(TestPresets.AccountPassword), text);
        });
        AssertNoSecret(result);
    }

    [Fact]
    public void Wds_LeavesOutAnAnswerFileWithPasswordsByDefault()
    {
        var preset = WdsPreset();
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(TestPresets.AccountPassword) });

        var result = Run("wds", "scripts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("NTL-WDS-005", result.Output);
        Assert.False(File.Exists(OutputFile("NTLike-ImageUnattend.xml")));
        Assert.All(Files(), f => Assert.DoesNotContain(UnattendPassword.Encode(TestPresets.AccountPassword), File.ReadAllText(f)));
        AssertNoSecret(result);
    }

    [Fact]
    public void Wds_BootImageIsTheOneBuiltFromTheAdk()
    {
        var preset = WdsPreset();
        preset.Deployment.Wds.ImportBootImage = true;
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.KitImageSource = NetworkKitImageSource.Adk;

        var result = Run("wds", "scripts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(@"$ImagePath = 'C:\NTLike\Output\NetworkKit\Media\sources\boot.wim'", File.ReadAllText(OutputFile(DeploymentLayout.WdsBootImageScriptFileName)));
        Assert.DoesNotContain("NTL-WDS-006", result.Output);
        Assert.DoesNotContain("NTL-NET-", result.Output);
    }

    [Fact]
    public void NetworkKit_WritesTheShareAndTheScripts()
    {
        var preset = NetworkPreset();
        preset.Deployment.Network.PublishToShare = true;
        preset.Deployment.Network.WinPEOptionalComponents.Add("WinPE-WMI");
        preset.Output.SplitImage = true;

        var result = Run("network-kit", "generate", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(File.Exists(OutputFile("Share/Scripts/" + DeploymentLayout.DeployScriptFileName)));
        Assert.True(File.Exists(OutputFile("WinPE/" + DeploymentLayout.StartnetFileName)));
        Assert.True(Directory.Exists(OutputFile("Share/Images")));
        Assert.Contains("copype", File.ReadAllText(OutputFile(DeploymentLayout.ReadmeFileName)));
        Assert.Contains(@"Images\install.swm", File.ReadAllText(OutputFile("Share/Scripts/" + DeploymentLayout.DeployScriptFileName)));
        Assert.Contains("construit par « ntlike build »", result.Output);
        Assert.DoesNotContain("NTL-NET-008", result.Output);
        Assert.DoesNotContain("NTL-NET-026", result.Output);
    }

    [Fact]
    public void NetworkKit_EmbeddedPasswordIsWrittenButNeverPrinted()
    {
        var preset = NetworkPreset();
        preset.Deployment.Network.ShareUser = @"DOMAINE\deploiement";
        preset.Deployment.Network.EmbedSharePassword = true;
        preset.Deployment.Network.SharePassword = SecretValue.FromPlain(TestPresets.JoinPassword);

        var result = Run("network-kit", "generate", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(TestPresets.JoinPassword, File.ReadAllText(OutputFile("WinPE/" + DeploymentLayout.StartnetFileName)));
        Assert.Contains("NTL-NET-004", result.Output);
        AssertNoSecret(result);
    }

    [Fact]
    public void NetworkKit_InvalidShare_IsAnError()
    {
        var preset = NetworkPreset();
        preset.Deployment.Network.SharePath = @"C:\Partage";

        var result = Run("network-kit", "generate", preset);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-NET-001", result.Output);
        Assert.Contains("aucun fichier écrit", result.Errors);
    }

    [Fact]
    public void Strict_RefusesWarnings()
    {
        var preset = FogPreset();
        Assert.Equal(ExitCodes.Success, Run("fog", "artifacts", preset).ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, Run("fog", "artifacts", preset, "--strict").ExitCode);
    }

    [Fact]
    public void CustomAnswerFile_IsCopiedNextToTheKit()
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"/>";
        _directory.Write("reponses.xml", xml);
        var preset = FogPreset();
        preset.Unattend.CustomAnswerFile = @"{preset}\reponses.xml";

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(xml, File.ReadAllText(OutputFile("CaptureKit/" + DeploymentLayout.SysprepAnswerFileName)));
    }

    [Fact]
    public void OfflineBlob_IsInTheAnswerFile()
    {
        _directory.Write("blob.txt", Convert.ToBase64String([.. Enumerable.Range(0, 96).Select(i => (byte)i)]));
        var preset = FogPreset();
        preset.Domain = new DomainJoinOptions { Mode = DomainJoinMode.OfflineBlob, BlobMethod = OfflineBlobMethod.Unattend, OfflineBlobFile = @"{preset}\blob.txt" };

        var result = Run("fog", "artifacts", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("NTL-DOM-026", result.Output);
        Assert.Contains("<AccountData>", File.ReadAllText(OutputFile("CaptureKit/" + DeploymentLayout.SysprepAnswerFileName)));
    }

    /// <summary>WDS n'importe que des .wim : l'édition d'une image .esd est exportée, ou la commande DISM est donnée.</summary>
    [Fact]
    public void Wds_EsdImage_IsExportedOrTheCommandIsGiven()
    {
        var preset = WdsPreset();
        preset.Output.Compression = CompressionKind.Recovery;

        var elsewhere = Run("wds", "scripts", preset, "--target-dir", @"D:\WDS");

        Assert.Equal(ExitCodes.Error, elsewhere.ExitCode);
        Assert.True(File.Exists(OutputFile(DeploymentLayout.WdsInstallImageScriptFileName)));
        Assert.Matches(@"dism\.exe /Export-Image /SourceImageFile:""[^""]+\.esd"" /SourceIndex:1 /DestinationImageFile:""D:\\WDS\\[^""]+\.wim""", elsewhere.Errors);

        // L'image déjà exportée à côté des scripts : plus rien à faire.
        var name = System.Text.RegularExpressions.Regex.Match(elsewhere.Errors, @"DestinationImageFile:""D:\\WDS\\([^""]+)""").Groups[1].Value;
        File.WriteAllText(OutputFile(name), "wim");
        Assert.Equal(ExitCodes.Success, Run("wds", "scripts", preset, "--target-dir", @"D:\WDS").ExitCode);
    }

    [Theory]
    [InlineData("fog", "artifacts")]
    [InlineData("wds", "scripts")]
    [InlineData("network-kit", "generate")]
    public void OutputIsRequired(string group, string command)
    {
        var result = _host.Run(group, command, _directory.Save(TestPresets.Simple()));

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("--output", result.Errors);
    }

    [Fact]
    public void Wds_TargetDirectoryMustBeAWindowsPath()
    {
        var result = Run("wds", "scripts", WdsPreset(), "--target-dir", "relatif");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("chemin Windows absolu", result.Errors);
    }

    [Fact]
    public void Plan_ReportsASecretMissingFromTheArtifactsOnly()
    {
        // Le fichier de réponses n'est utilisé que par le kit de capture : un mot de passe vide y passerait inaperçu.
        var preset = FogPreset();
        preset.Unattend.WriteToMedia = false;
        preset.Unattend.LocalAccounts[0].Password = SecretValue.FromEnvironment("MDP_ABSENT");

        var result = _host.Run("plan", _directory.Save(preset), "--source", @"D:\Win11.iso", "--resolve-secrets");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-SECRET-001", result.Output);
    }

    private static Preset FogPreset(bool captureKit = true)
    {
        var preset = TestPresets.WithSecrets();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.InstallClient = false;
        preset.Deployment.Fog.ServerUrl = "https://fog.exemple.local/fog";
        preset.Deployment.Fog.GenerateCaptureKit = captureKit;
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(TestPresets.FogToken);
        return preset;
    }

    private static Preset WdsPreset()
    {
        var preset = TestPresets.Simple();
        preset.Unattend.Enabled = true;
        preset.Deployment.Wds.Enabled = true;
        return preset;
    }

    private static Preset NetworkPreset()
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\serveur\deploiement$";
        preset.Deployment.Network.ShareUser = "deploiement";
        return preset;
    }

    private static void AssertNoSecret(CliResult result) => Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, result.All));

    private CliResult Run(string group, string command, Preset preset, params string[] options) =>
        _host.Run([group, command, _directory.Save(preset), "-o", _directory.File("sortie"), .. options]);

    private string OutputFile(string relative) => Path.Combine(_directory.File("sortie"), relative.Replace('/', Path.DirectorySeparatorChar));

    private IEnumerable<string> Files() => Directory.EnumerateFiles(_directory.File("sortie"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
}
