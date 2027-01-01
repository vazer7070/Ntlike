using System.Collections;
using System.Reflection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Chaque propriété de <c>deployment.fog</c> se modifie dans la page « FOG », sans connexion, et le preset est écrit tout de suite.</summary>
public class FogPresetEditingTests
{
    private static readonly Dictionary<string, Action<FogViewModel>> Edits = new(StringComparer.Ordinal)
    {
        ["ServerUrl"] = p => p.Server.ServerUrl = "https://fog.exemple.fr/fog",
        ["ApiToken"] = p => p.Server.ApiToken.Input = "jeton-api",
        ["UserToken"] = p => p.Server.UserToken.Input = "jeton-utilisateur",
        ["AuthMode"] = p => p.Server.AuthMode = FogAuthMode.LegacyTokens,
        ["OAuthClientId"] = p => p.Server.OAuthClientId = "ntlike",
        ["OAuthClientSecret"] = p => p.Server.OAuthClientSecret.Input = "secret-client",
        ["OAuthScope"] = p => p.Server.OAuthScope = "host:read task:write",
        ["IgnoreCertificateErrors"] = p => p.Server.IgnoreCertificateErrors = true,
        ["AllowInsecureHttp"] = p => p.Server.AllowInsecureHttp = true,
        ["CaFingerprint"] = p => p.Server.CaFingerprint = FakeFogAccess.Fingerprint,
        ["CaCertificatePath"] = p => p.Server.CaCertificatePath = @"D:\Certificats\fog.cer",
        ["Publish.UserName"] = p => p.Server.UserName = "fog",
        ["Publish.Password"] = p => p.Server.Password.Input = "mot-de-passe",
        ["Enabled"] = p => p.Image.Enabled = true,
        ["ImageName"] = p => p.Image.ImageName = "Windows 11 Accueil",
        ["ImagePath"] = p => p.Image.ImagePath = "windows-11-accueil",
        ["OsId"] = p => p.Image.System.Text = "Windows Server",
        ["ImageTypeId"] = p => p.Image.Type.Text = "77",
        ["PartitionTypeId"] = p => p.Image.Partitions.Text = "Partition 3 seulement",
        ["StorageGroupId"] = p => p.Image.StorageGroup.Text = "2",
        ["ImageCompression"] = p => p.Image.Compression = 19,
        ["Publish.Enabled"] = p => p.Image.PublishNow.Enabled = true,
        ["Publish.CreateImage"] = p => p.Image.PublishNow.CreateImage = false,
        ["Publish.UploadSnapins"] = p => p.Image.PublishNow.UploadSnapins = true,
        ["Publish.UploadWinPE"] = p => p.Image.PublishNow.UploadWinPE = true,
        ["Publish.ActiveDirectoryDefaults"] = p => p.Image.PublishNow.ActiveDirectoryDefaults = true,
        ["Publish.Groups"] = p => p.Image.PublishNow.Groups.Text = "Accueil; Salles",
        ["Publish.GroupKernelArguments"] = p => p.Image.PublishNow.GroupKernelArguments = "acpi=off",
        ["Publish.GroupActiveDirectory"] = p => p.Image.PublishNow.GroupActiveDirectory = true,
        ["Publish.TargetDisk.Choice"] = p => p.Image.PublishNow.TargetDisk.Choice = TargetDiskChoice.Largest,
        ["Publish.TargetDisk.Models"] = p => p.Image.PublishNow.TargetDisk.Models.Text = "Samsung*; Micron*",
        ["Publish.TargetDisk.SerialNumbers"] = p => p.Image.PublishNow.TargetDisk.SerialNumbers.Text = "S64D; ZN1",
        ["Publish.TargetDisk.MinSizeGb"] = p => p.Image.PublishNow.TargetDisk.MinSizeGb.Text = "200",
        ["Publish.TargetDisk.MaxSizeGb"] = p => p.Image.PublishNow.TargetDisk.MaxSizeGb.Text = "600",
        ["Publish.TargetDisk.AllowUsb"] = p => p.Image.PublishNow.TargetDisk.AllowUsb = true,
        ["Publish.TargetDisk.UsedDisk"] = p => p.Image.PublishNow.TargetDisk.UsedDisk = UsedDiskAction.Ask,
        ["Publish.TargetDisk.KeepOtherPartitions"] = p => p.Image.PublishNow.TargetDisk.KeepOtherPartitions = true,
        ["Registration.Enabled"] = p => p.Registration.Enabled = true,
        ["Registration.Slug"] = p => p.Registration.Slug = "accueil",
        ["Registration.Name"] = p => p.Registration.ProfileName = "Postes de l'accueil",
        ["Registration.NameMask"] = p => p.Registration.NameMask.Text = "ACC-***",
        ["Registration.NextNumber"] = p => p.Registration.NextNumber = 40,
        ["Registration.DeployImmediately"] = p => p.Registration.DeployImmediately = false,
        ["Registration.AddMenuEntry"] = p => p.Registration.AddMenuEntry = false,
        ["Registration.DefaultForUnknownHosts"] = p => p.Registration.DefaultForUnknownHosts = true,
        ["Registration.Groups"] = p => p.Registration.Groups.Text = "Accueil",
        ["Registration.UseFirmwareProductKey"] = p => p.Registration.UseFirmwareProductKey = true,
        ["Registration.ProductKey"] = p => p.Registration.ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T",
        ["Registration.SmbiosIdentity"] = p => p.Registration.Identity = FogSmbiosIdentity.Register,
        ["Registration.Plugin.Enabled"] = p => p.Registration.PluginEnabled = true,
        ["Registration.Plugin.JoinDomain"] = p => p.Registration.JoinDomain = false,
        ["Registration.Plugin.Enforce"] = p => p.Registration.Enforce = false,
        ["Registration.Plugin.PrimaryDisk"] = p => p.Registration.PrimaryDisk.Text = "/dev/nvme0n1",
        ["Registration.Plugin.Images"] = p => p.Registration.PluginImages.Text = "Windows 11 Salles",
        ["Registration.Plugin.Groups"] = p => p.Registration.PluginGroups.Text = "Salles; Accueil",
        ["Menu.Enabled"] = p => p.Menu.Enabled = true,
        ["Menu.TimeoutSeconds"] = p => p.Menu.TimeoutSeconds = 10,
        ["Menu.Hidden"] = p => p.Menu.Hidden = FogServerSwitch.No,
        ["Menu.HiddenTimeoutSeconds"] = p => p.Menu.HiddenTimeoutSeconds = 4,
        ["Menu.NoMenu"] = p => p.Menu.NoMenu = FogServerSwitch.Yes,
        ["Menu.BiosExitType"] = p => p.Menu.BiosExitType.Text = "grub",
        ["Menu.EfiExitType"] = p => p.Menu.EfiExitType.Text = "sortie-maison",
        ["Menu.DefaultEntry"] = p => p.Menu.DefaultEntry.Text = "fog.deployimage",
        ["Capture.Enabled"] = p => p.Capture.Enabled = true,
        ["Capture.VirtualSwitch"] = p => p.Capture.VirtualSwitch.Text = "Réseau de l'atelier",
        ["Capture.HostName"] = p => p.Capture.HostName = "CAPTURE-01",
        ["Capture.MemoryMb"] = p => p.Capture.MemoryMb = 8192,
        ["Capture.DiskSizeGb"] = p => p.Capture.DiskSizeGb = 64,
        ["Capture.EditionIndex"] = p => p.Capture.Edition.Text = "3",
        ["Capture.TimeoutMinutes"] = p => p.Capture.TimeoutMinutes = 240,
        ["Capture.RemoveWhenDone"] = p => p.Capture.RemoveWhenDone = false,
        ["Capture.Method"] = p => p.Capture.Method = FogCaptureMethod.Direct,
        ["Capture.Variant"] = p => p.Capture.Variant.Text = "Ubuntu Server (minimized)",
        ["Capture.FileSystem"] = p => p.Capture.FileSystem = "btrfs",
        ["Capture.SwapMb"] = p => p.Capture.SwapMb = 2048,
        ["Capture.Ssh.Enabled"] = p => p.Capture.NodeSsh.Enabled = true,
        ["Capture.Ssh.Host"] = p => p.Capture.NodeSsh.Host = "nas-b",
        ["Capture.Ssh.Port"] = p => p.Capture.NodeSsh.Port = 2022,
        ["Capture.Ssh.UserName"] = p => p.Capture.NodeSsh.UserName = "stockage",
        ["Capture.Ssh.Password"] = p => p.Capture.NodeSsh.Password.Input = "mot-de-passe-du-noeud",
        ["Capture.Ssh.KeyFile"] = p => p.Capture.NodeSsh.KeyFile = @"D:\Clés\nas",
        ["Capture.Ssh.HostKeyFingerprint"] = p => p.Capture.NodeSsh.Fingerprint = FakeFogAccess.SshKey,
        ["LinuxHostName"] = p => p.Image.LinuxHostName = false,
        ["ModelDrivers.Enabled"] = p => p.Drivers.Enabled = true,
        ["ModelDrivers.ServerDirectory"] = p => p.Drivers.ServerDirectory = "/srv/pilotes",
        ["ModelDrivers.Models"] = p =>
        {
            p.Drivers.AddCommand.Execute(null);
            var row = p.Drivers.Models[0];
            (row.Model, row.Match, row.Path, row.Enabled) = ("Latitude 5450", FogModelMatch.Prefix, @"D:\Pilotes\Latitude 5450", false);
        },
        ["Ssh.Enabled"] = p => p.Drivers.Ssh.Enabled = true,
        ["Ssh.Host"] = p => p.Drivers.Ssh.Host = "fog.exemple.fr",
        ["Ssh.Port"] = p => p.Drivers.Ssh.Port = 2222,
        ["Ssh.UserName"] = p => p.Drivers.Ssh.UserName = "deploiement",
        ["Ssh.Password"] = p => p.Drivers.Ssh.Password.Input = "mot-de-passe-ssh",
        ["Ssh.KeyFile"] = p => p.Drivers.Ssh.KeyFile = @"D:\Clés\fog",
        ["Ssh.HostKeyFingerprint"] = p => p.Drivers.Ssh.Fingerprint = FakeFogAccess.SshKey,
        ["InstallClient"] = p => p.Client.InstallClient = false,
        ["ClientKind"] = p => p.Client.Kind = FogClientKind.Legacy,
        ["ClientMsiPath"] = p => p.Client.MsiPath = @"D:\Logiciels\fog agent.msi",
        ["ClientDownloadUrl"] = p => p.Client.DownloadUrl = "https://fog.exemple.fr/agent.msi",
        ["ClientMsiSha256"] = p => p.Client.Sha256 = new string('a', 64),
        ["AgentEnrollmentToken"] = p => p.Client.EnrollmentToken.Input = "jeton-agent",
        ["ClientServerAddress"] = p => p.Client.ServerAddress = "192.168.1.20",
        ["ClientHttps"] = p => p.Client.Https = true,
        ["ClientTray"] = p => p.Client.Tray = true,
        ["DelayClientUntilSetupComplete"] = p => p.Client.DelayUntilSetupComplete = false,
        ["GenerateCaptureKit"] = p => p.Files.GenerateCaptureKit = false,
        ["GenerateSnapins"] = p => p.Files.GenerateSnapins = true,
        ["GenerateIpxeMenu"] = p => p.Files.GenerateIpxeMenu = true,
        ["IpxeMenuEntryName"] = p => p.Files.EntryName = "ntlike.accueil",
        ["IpxeMenuDescription"] = p => p.Files.EntryDescription = "Accueil",
        ["IpxeFilesBaseUrl"] = p => p.Files.FilesBaseUrl = "http://192.168.1.20/ntlike",
    };

    public static TheoryData<string> Paths => [.. PresetPaths.Of(typeof(FogOptions))];

    [Theory]
    [MemberData(nameof(Paths))]
    public void EveryFogProperty_IsWrittenAtOnce_AndAlone(string path)
    {
        Assert.True(Edits.ContainsKey(path), $"deployment.fog.{path} ne se modifie nulle part.");
        using var host = new FogHost();
        var page = host.Page;
        var before = PresetPaths.Read(host.Fog);
        Assert.False(host.Host.Session.IsDirty);

        Edits[path](page);

        var changed = PresetPaths.Read(host.Fog).Where(p => before[p.Key] != p.Value).Select(p => p.Key);
        Assert.Equal([path], changed);
        Assert.True(host.Host.Session.IsDirty);
    }

    /// <summary>Un autre preset ouvert : toutes les sections montrent ses valeurs, y compris les champs composés.</summary>
    [Fact]
    public void ReplacedPreset_IsShownEverywhere_AndStaysUntouched()
    {
        using var edited = new FogHost();
        foreach (var edit in Edits.Values)
        {
            edit(edited.Page);
        }

        var preset = PresetSerializer.Load(PresetSerializer.Save(edited.Host.Session.Preset)).Preset;
        using var other = new FogHost();
        var page = other.Page;
        var changes = new HashSet<string>();
        foreach (var section in page.Sections)
        {
            section.PropertyChanged += (sender, e) => changes.Add(sender!.GetType().Name + "." + e.PropertyName);
        }

        other.Host.Session.LoadPreset(preset, @"C:\Presets\autre.ntlike.json");

        Assert.Equal(PresetPaths.Read(edited.Fog), PresetPaths.Read(other.Fog));
        Assert.False(other.Host.Session.IsDirty);
        Assert.All(page.Sections, s => Assert.Contains(s.GetType().Name + ".", changes));
        edited.Page.Registration.OnVisibleChanged(true); // Montre la règle du disque, changée dans une autre section.
        foreach (var (shown, expected) in page.Sections.Zip(edited.Page.Sections))
        {
            Assert.Equal(Shown(expected), Shown(shown));
        }

        Assert.Equal(["Latitude 5450"], page.Drivers.Models.Select(m => m.Model));
        Assert.True(page.Server.ApiToken.IsStored);
        Assert.Empty(page.Server.ApiToken.Input);
    }

    [Fact]
    public void Names_KeepTheSpaceBeingTyped_AndEmptyTextMeansNoValue()
    {
        using var host = new FogHost();
        host.Page.Image.ImageName = "Windows ";
        Assert.Equal("Windows ", host.Fog.ImageName);

        host.Page.Image.ImageName = "  ";
        Assert.Null(host.Fog.ImageName);

        host.Page.Client.DownloadUrl = " https://fog.exemple.fr/agent.msi ";
        Assert.Equal("https://fog.exemple.fr/agent.msi", host.Fog.ClientDownloadUrl);
    }

    [Fact]
    public void NumberFields_AcceptAListNameOrAnyNumber_AndKeepTheValueOnATypo()
    {
        using var host = new FogHost();
        var system = host.Page.Image.System;

        system.Text = "windows 11";
        Assert.Equal(10, host.Fog.OsId);
        system.Text = "1234";
        Assert.Equal((1234, "1234"), (host.Fog.OsId, system.Text));
        Assert.Null(system.Selected);

        system.Text = "Windows Onze";
        Assert.NotNull(system.Error);
        Assert.Equal(1234, host.Fog.OsId);

        system.Text = string.Empty;
        Assert.Null(system.Error);
        Assert.Null(host.Fog.OsId);
    }

    // ----- Secrets -----

    [Fact]
    public void TypedSecret_IsEncrypted_AndNeverReadBack()
    {
        using var host = new FogHost();
        var token = host.Page.Server.ApiToken;

        token.Input = "fog_secret";

        Assert.Equal((SecretStorage.Protected, "test"), (host.Fog.ApiToken!.Storage, host.Fog.ApiToken.Protector));
        Assert.DoesNotContain("fog_secret", PresetSerializer.Save(host.Host.Session.Preset), StringComparison.Ordinal);
        Assert.Equal(FogSecretKind.Protected, token.Kind);

        token.Reload();
        Assert.Equal((string.Empty, true), (token.Input, token.IsStored));
        Assert.DoesNotContain("fog_secret", host.Log, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutEncryption_TheSecretIsAskedLater_ClearTextOnlyByChoice()
    {
        using var host = new FogHost(canProtect: false);
        var token = host.Page.Server.ApiToken;
        Assert.False(token.IsTyped);

        token.Input = "fog_secret";
        Assert.Equal(SecretStorage.Prompt, host.Fog.ApiToken!.Storage);
        Assert.Null(host.Fog.ApiToken.Data);

        token.Kind = FogSecretKind.Plain;
        Assert.True(token.IsTyped);
        token.Input = "fog_secret";
        Assert.Equal((SecretStorage.Plain, "fog_secret"), (host.Fog.ApiToken.Storage, host.Fog.ApiToken.Data));

        token.Kind = FogSecretKind.Environment;
        Assert.Equal(SecretStorage.Plain, host.Fog.ApiToken.Storage);
        token.Variable = "FOG_TOKEN";
        Assert.Equal((SecretStorage.Environment, "FOG_TOKEN"), (host.Fog.ApiToken.Storage, host.Fog.ApiToken.Data));

        token.Kind = FogSecretKind.None;
        Assert.Null(host.Fog.ApiToken);
    }

    // ----- Problèmes -----

    [Fact]
    public void Issues_GoToTheSectionOfTheirProperty()
    {
        using var host = new FogHost();
        var page = host.Page;
        page.Image.Enabled = true;
        page.Image.Compression = 40;
        page.Registration.Enabled = true;
        page.Registration.Slug = "Mauvais Nom";
        page.Drivers.Enabled = true;
        page.Drivers.AddModel("Latitude 5450");

        Assert.Contains(page.Image.Issues, i => i.Message.Contains("40", StringComparison.Ordinal));
        Assert.Contains(page.Registration.Issues, i => i.Path!.Contains("registration", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(page.Drivers.Issues, i => i.Path!.Contains("modelDrivers", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(page.Server.Issues, i => i.Path!.Contains("registration", StringComparison.OrdinalIgnoreCase) || i.Path.Contains("modelDrivers", StringComparison.OrdinalIgnoreCase));

        page.Image.Compression = 9;
        Assert.DoesNotContain(page.Image.Issues, i => i.Message.Contains("40", StringComparison.Ordinal));

        page.Image.PublishNow.Enabled = true;
        page.Image.PublishNow.TargetDisk.Choice = TargetDiskChoice.NvmeThenSsd;
        Assert.Contains(page.Image.PublishNow.Issues, i => i.Code == "NTL-FOG-071");
    }

    [Theory]
    [InlineData("PC-{SYSSERIAL}", 1, "PC-5CG1234XYZ")]
    [InlineData("PC-***", 0, "PC-000")]
    [InlineData("PC-***", 1, "PC-001")]
    [InlineData("PC-***", 7, "PC-007")]
    [InlineData("PC-**-**", 1, "Modèle invalide")]
    [InlineData("UC{MAC:12}", 1, "Modèle invalide")]
    [InlineData("A**B", 120, "A120B")]
    [InlineData("MAC", 1, "0A1B2C3D4E5F")]
    [InlineData("NOM-BEAUCOUP-TROP-LONG-*", 1, "0A1B2C3D4E5F")]
    [InlineData("", 1, "Modèle invalide")]
    [InlineData("PC-***", -1, "Modèle invalide")]
    public void NameMask_ShowsAnExample(string mask, int next, string expected)
    {
        using var host = new FogHost();
        host.Page.Registration.NameMask.Text = mask;
        host.Page.Registration.NextNumber = next;

        Assert.Equal(expected, host.Page.Registration.ExampleName);
    }

    /// <summary>Sans accès SSH, les fichiers de l'extension s'écrivent depuis la page, sans connexion ni construction.</summary>
    [Fact]
    public void Registration_SavesTheInstallerOfThePlugin() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = host.Page.Registration;
        Assert.False(page.SaveInstallerCommand.CanExecute(null));
        page.Enabled = true;
        page.NameMask.Text = "UC{MAC:12}";
        page.PluginEnabled = true;
        Assert.True(page.SaveInstallerCommand.CanExecute(null));

        // Choix du dossier abandonné.
        await page.SaveInstallerCommand.ExecuteAsync(null);
        Assert.Empty(host.Files.Files);

        host.Dialogs.FoldersToOpen.Enqueue(@"D:\fog");
        await page.SaveInstallerCommand.ExecuteAsync(null);

        Assert.Equal(
            [@"D:\fog\NtlikeRegistration.php", @"D:\fog\install.sh", @"D:\fog\plugin.config.php", @"D:\fog\rule.php"],
            host.Files.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("UC{MAC:12}", host.Files.Files[@"D:\fog\rule.php"], StringComparison.Ordinal);
        Assert.Contains("sudo sh install.sh", page.Operation.Result, StringComparison.Ordinal);

        page.NameMask.Text = "PC-**-**";
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\fog");
        await page.SaveInstallerCommand.ExecuteAsync(null);
        Assert.Contains("un seul bloc", page.Operation.Error, StringComparison.Ordinal);
        Assert.Null(page.Operation.Result);

        page.Enabled = false;
        Assert.False(page.SaveInstallerCommand.CanExecute(null));
    });

    [Fact]
    public void ClientHash_IsComputedFromTheChosenFile() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var client = host.Page.Client;
        await client.ComputeHashCommand.ExecuteAsync(null);
        Assert.Equal("Choisissez d'abord le fichier.", client.Operation.Error);

        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "abc");
            host.Dialogs.FilesToOpen.Enqueue(file);
            client.BrowseMsiCommand.Execute(null);
            await client.ComputeHashCommand.ExecuteAsync(null);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Equal(file, host.Fog.ClientMsiPath);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", host.Fog.ClientMsiSha256);
    });

    /// <summary>Les jetons sont développés comme à la planification, qui refuse un chemin relatif.</summary>
    [Fact]
    public void ClientHash_ReadsAPathWithATokenLikeThePlan() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var client = host.Page.Client;
        var folder = Directory.CreateTempSubdirectory("ntlike-msi").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "FOGService.msi"), "abc");
            host.Host.Session.Settings.WorkspaceRoot = folder;
            client.MsiPath = " {workspace}/FOGService.msi";
            await client.ComputeHashCommand.ExecuteAsync(null);
            Assert.Null(client.Operation.Error);
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", host.Fog.ClientMsiSha256);

            client.MsiPath = "{workspace}/absent.msi";
            await client.ComputeHashCommand.ExecuteAsync(null);
            Assert.StartsWith("Fichier introuvable : ", client.Operation.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("{workspace}", client.Operation.Error, StringComparison.Ordinal);

            client.MsiPath = "FOGService.msi";
            await client.ComputeHashCommand.ExecuteAsync(null);
            Assert.Equal("Chemin complet attendu : FOGService.msi", client.Operation.Error);
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    });

    [Fact]
    public void CaptureSwitches_AreProposed_AndTheNameStaysFree() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var capture = host.Page.Capture;
        await capture.ReadSwitchesCommand.ExecuteAsync(null);
        Assert.Equal(host.Access.Switches, capture.VirtualSwitch.Suggestions);
        Assert.Null(host.Fog.Capture.VirtualSwitch);

        capture.VirtualSwitch.Text = "Autre réseau";
        Assert.Equal("Autre réseau", host.Fog.Capture.VirtualSwitch);
    });

    [Fact]
    public void OutputFolder_OpensOnlyOnceBuilt() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        await host.Page.Files.OpenFolderCommand.ExecuteAsync(null);
        Assert.Equal("Dossier absent : il est créé par la construction.", host.Page.Files.Operation.Error);

        host.Files.CreateDirectory(host.Page.Files.Folder);
        await host.Page.Files.OpenFolderCommand.ExecuteAsync(null);
        Assert.Null(host.Page.Files.Operation.Error);
        Assert.Equal(["dossier " + host.Page.Files.Folder], host.Shell.Opened);
    });

    /// <summary>Valeurs affichées par une section : propriétés simples et champs composés.</summary>
    private static Dictionary<string, string> Shown(object model, string prefix = "")
    {
        var values = new Dictionary<string, string>();
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            // La saisie d'un secret n'existe que dans la page où elle a été faite.
            if (property.Name is "Input" or "IsStored" or "Issues" or "Operation" or "Connection" || property.PropertyType.IsAssignableTo(typeof(System.Windows.Input.ICommand)))
            {
                continue;
            }

            var value = property.GetValue(model);
            if (value is FogIdFieldViewModel or FogTextFieldViewModel or FogNamesFieldViewModel or FogSecretFieldViewModel or FogSshAccessViewModel or FogPublishViewModel)
            {
                foreach (var (name, text) in Shown(value, prefix + property.Name + "."))
                {
                    values[name] = text;
                }
            }
            else if (value is null or string or ValueType)
            {
                values[prefix + property.Name] = value?.ToString() ?? "null";
            }
            else if (value is IEnumerable items and not ICollection { Count: 0 })
            {
                values[prefix + property.Name] = string.Join('|', items.Cast<object>().Where(i => i is string or ValueType));
            }
        }

        return values;
    }
}
