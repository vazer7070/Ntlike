using System.Text;
using System.Xml.Linq;
using Ntlike.Cli.Commands.AnswerFiles;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.Cli.Tests.Commands;

public sealed class UnattendCommandTests : IDisposable
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void WithoutOutput_StandardOutputContainsOnlyTheAnswerFile()
    {
        var preset = TestPresets.WithSecrets();
        var result = _host.Run("unattend", "generate", _directory.Save(preset));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var expected = new UnattendGenerator().GenerateDocument(new UnattendRequest
        {
            Scenario = UnattendScenario.MediaInstall,
            Options = preset.Unattend,
            Domain = preset.Domain,
        });
        Assert.Equal(expected.Text.ReplaceLineEndings("\n"), result.Output.ReplaceLineEndings("\n"));
        Assert.Equal(["windowsPE", "specialize", "oobeSystem"], Passes(result.Output));
        Assert.Contains(UnattendPassword.Encode(TestPresets.AccountPassword), result.Output);
        Assert.Contains("contient des secrets", result.Errors);
        Assert.Contains("ajoutés à l'image par « ntlike build »", result.Errors);
        Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, result.Errors));
        Assert.DoesNotContain(UnattendPassword.Encode(TestPresets.AccountPassword), result.Errors);
    }

    /// <summary>Le fichier seul ne joint pas l'ordinateur : la commande le dit.</summary>
    [Fact]
    public void A_join_moved_after_the_installation_is_said()
    {
        var preset = TestPresets.WithSecrets();
        preset.Domain.Mode = DomainJoinMode.Unattend;
        (preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (ComputerNameMode.Pattern, "UC{MAC:12}");
        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;

        var result = _host.Run("unattend", "generate", _directory.Save(preset));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("UnattendedJoin", result.Output);
        Assert.Contains("NTL-DOM-037", result.Errors);
        Assert.Contains("ajoutés à l'image par « ntlike build »", result.Errors);
    }

    /// <summary>La carte y est quand Windows joint le domaine avant tout script ; sinon, le script de l'image la règle seul.</summary>
    [Theory]
    [InlineData(DomainJoinMode.Unattend, true)]
    [InlineData(DomainJoinMode.PostSetup, false)]
    public void A_card_is_written_when_the_file_joins_the_domain(DomainJoinMode mode, bool written)
    {
        var preset = TestPresets.WithSecrets();
        preset.Domain.Mode = mode;
        preset.Domain.Domain = "contoso.com";
        preset.Additions.NetworkAdapters.Add(new NetworkAdapterAddition { Match = "Ethernet", Dhcp = false, Addresses = { "192.168.1.10/24" }, DnsServers = { "192.168.1.2" } });

        var result = _host.Run("unattend", "generate", _directory.Save(preset));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(written, result.Output.Contains("192.168.1.10/24", StringComparison.Ordinal));
        Assert.Equal(written, result.Output.Contains("Microsoft-Windows-DNS-Client", StringComparison.Ordinal));
        Assert.Contains("Adapters.ps1", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_WritesTheExactBytesAndWarnsAboutSecrets()
    {
        var path = _directory.File("reponses/perso.xml");
        var result = _host.Run("unattend", "generate", _directory.Save(TestPresets.WithSecrets()), "-o", path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(Path.GetFullPath(path), result.Output);
        Assert.Contains("contient des secrets", result.Output);
        Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, result.All));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal((byte)'<', bytes[0]);
        Assert.All(bytes, b => Assert.True(b < 0x80));
        Assert.Contains("\r\n", Encoding.ASCII.GetString(bytes));
    }

    [NonWindowsFact]
    public void Output_WithSecrets_IsReadableOnlyByItsOwner()
    {
        var path = _directory.Write("autounattend.xml", "ancien contenu");
        var result = _host.Run("unattend", "generate", _directory.Save(TestPresets.WithSecrets()), "-o", path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
#pragma warning disable CA1416 // Test ignoré sous Windows.
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
#pragma warning restore CA1416
        Assert.DoesNotContain("ancien contenu", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("media", "autounattend.xml", "windowsPE,specialize,oobeSystem")]
    [InlineData("image", "unattend.xml", "specialize,oobeSystem")]
    [InlineData("sysprep", "sysprep-unattend.xml", "generalize,specialize,oobeSystem")]
    [InlineData("wds", "wds-client-unattend.xml", "windowsPE")]
    public void Scenario_SelectsThePassesAndTheDefaultFileName(string scenario, string fileName, string passes)
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.PersistAllDeviceInstalls = true;
        var result = _host.Run("unattend", "generate", _directory.Save(preset), "--scenario", scenario, "-o", _directory.Path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(passes.Split(','), Passes(File.ReadAllText(_directory.File(fileName))));
    }

    [Fact]
    public void Scenario_DefaultsToTheImageWhenThePresetOnlyEmbedsTheFile()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.EmbedInImage = true;
        preset.Unattend.WriteToMedia = false;

        var result = _host.Run("unattend", "generate", _directory.Save(preset));

        Assert.Equal(["specialize", "oobeSystem"], Passes(result.Output));
    }

    [Fact]
    public void WdsScenario_NeverContainsCredentials()
    {
        var preset = TestPresets.WithSecrets();
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ImageGroup = "Postes";
        preset.Deployment.Wds.ClientUsername = "wds";
        preset.Deployment.Wds.ClientPassword = SecretValue.FromPlain(TestPresets.FogToken);

        var result = _host.Run("unattend", "generate", _directory.Save(preset), "--scenario", "wds");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var document = XDocument.Parse(result.Output);
        Assert.Equal("Postes", document.Descendants(Ns + "ImageGroup").Single().Value);
        Assert.Equal(preset.Name, document.Descendants(Ns + "ImageName").Single().Value);
        Assert.Empty(document.Descendants(Ns + "Credentials"));
        Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, result.All));
        Assert.DoesNotContain("contient des secrets", result.All);
    }

    [Fact]
    public void NoSecrets_ReplacesEverySecretWithoutReadingAnything()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T";
        preset.Unattend.AdministratorPassword = SecretValue.PromptAtBuild("Administrateur");
        preset.Unattend.EnableBuiltInAdministrator = true;
        preset.Domain = new DomainJoinOptions
        {
            Mode = DomainJoinMode.OfflineBlob,
            BlobMethod = OfflineBlobMethod.Unattend,
            OfflineBlobFile = @"{preset}\absent.txt",
        };

        var result = _host.Run("unattend", "generate", _directory.Save(preset), "--no-secrets");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("VK7JG", result.All);
        Assert.Contains(UnattendGenerateCommand.PlaceholderProductKey, result.Output);
        Assert.Contains(UnattendGenerateCommand.PlaceholderBlob, result.Output);
        Assert.Contains(UnattendPassword.Encode(PlaceholderSecretResolver.Placeholder, UnattendPasswordKind.AdministratorPassword), result.Output);
        Assert.DoesNotContain(UnattendPassword.Encode(TestPresets.AccountPassword), result.Output);
        Assert.Contains("inutilisable tel quel", result.Errors);
    }

    /// <summary>Avec une règle de disque, la clé de PID.txt entre dans le fichier de réponses : elle est masquée elle aussi.</summary>
    [Fact]
    public void NoSecrets_HidesTheKeyOfTheMedia()
    {
        const string Key = "ABCDE-FGHJK-MNPQR-TVWXY-23467";
        var preset = TestPresets.WithSecrets();
        preset.Unattend.ProductKey = null;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.TargetDisk = new() { Choice = TargetDiskChoice.Only };
        preset.Media.SetupProductKey = Key;
        var file = _directory.Save(preset);

        Assert.Contains(Key, _host.Run("unattend", "generate", file).Output);
        var hidden = _host.Run("unattend", "generate", file, "--no-secrets");
        Assert.DoesNotContain(Key, hidden.All);
        Assert.Contains(UnattendGenerateCommand.PlaceholderProductKey, hidden.Output);
    }

    [Fact]
    public void PromptedSecret_IsRefusedInNonInteractiveModeAndNothingIsWritten()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.LocalAccounts[0].Password = SecretValue.PromptAtBuild("Mot de passe du compte admin");
        var path = _directory.File("autounattend.xml");

        var result = _host.Run("unattend", "generate", _directory.Save(preset), "-o", path);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-SECRET-001", result.Output);
        Assert.Contains("non interactive", result.Output);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void PromptedSecret_IsAskedOnceAndNeverPrinted()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.LocalAccounts[0].Password = SecretValue.PromptAtBuild("Mot de passe du compte admin");
        _host.Interactive = true;
        _host.Input.Add("Saisi-Au-Clavier!7");
        var path = _directory.File("autounattend.xml");

        var result = _host.Run("unattend", "generate", _directory.Save(preset), "-o", path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("Saisi-Au-Clavier!7", result.All);
        Assert.Contains(UnattendPassword.Encode("Saisi-Au-Clavier!7"), File.ReadAllText(path));
    }

    [Fact]
    public void Architecture_And_Build_ReplaceTheValuesOfThePreset()
    {
        var result = _host.Run("unattend", "generate", _directory.Save(TestPresets.WithSecrets()), "--architecture", "ARM64", "--build", "26100");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.All(XDocument.Parse(result.Output).Descendants(Ns + "component"), c => Assert.Equal("arm64", c.Attribute("processorArchitecture")!.Value));
    }

    [Fact]
    public void Source_GivesTheArchitectureAndTheEdition()
    {
        using var windows = CliTestHost.Windows();
        var edition = TestPresets.Edition(2);
        edition.Architecture = ImageArchitecture.Arm64;
        windows.Dism.Images = [TestPresets.Edition(1, "Windows 11 Famille", "Core"), edition];
        var source = _directory.Write("install.wim", "MSWIM");
        windows.Files.Add(source);

        var result = windows.Run("unattend", "generate", _directory.Save(TestPresets.WithSecrets()), "--source", source, "--index", "2");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var document = XDocument.Parse(result.Output);
        Assert.Equal("arm64", document.Descendants(Ns + "component").First().Attribute("processorArchitecture")!.Value);
        var selection = document.Descendants(Ns + "MetaData").Single();
        Assert.Equal("/IMAGE/INDEX", selection.Element(Ns + "Key")!.Value);
        Assert.Equal("2", selection.Element(Ns + "Value")!.Value);
        Assert.Contains("NTL-UNATT-034", result.Errors);
    }

    [Fact]
    public void Errors_AreReportedAndNothingIsWritten()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "nom invalide !";
        var path = _directory.File("autounattend.xml");

        var result = _host.Run("unattend", "generate", _directory.Save(preset), "-o", path);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-UNATT-010", result.Output);
        Assert.Contains("non produit", result.Errors);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Strict_RefusesWarnings()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.DisableUac = true;
        var path = _directory.Save(preset);

        Assert.Equal(ExitCodes.Success, _host.Run("unattend", "generate", path).ExitCode);
        var strict = _host.Run("unattend", "generate", path, "--strict");
        Assert.Equal(ExitCodes.ValidationFailed, strict.ExitCode);
        Assert.Equal(string.Empty, strict.Output);
    }

    [Fact]
    public void OfflineBlob_IsReadNextToThePreset()
    {
        var blob = Convert.ToBase64String(Enumerable.Range(0, 120).Select(i => (byte)i).ToArray());
        File.WriteAllBytes(_directory.File("PC-0042.txt"), Encoding.Unicode.GetBytes(blob + "\0"));
        var preset = TestPresets.Simple();
        preset.Unattend.Enabled = true;
        preset.Domain = new DomainJoinOptions { Mode = DomainJoinMode.OfflineBlob, BlobMethod = OfflineBlobMethod.Unattend, OfflineBlobFile = @"{preset}\PC-0042.txt" };
        var valid = _host.Run("unattend", "generate", _directory.Save(preset));

        preset.Domain.OfflineBlobFile = @"{preset}\absent.txt";
        var missing = _host.Run("unattend", "generate", _directory.Save(preset));

        Assert.Equal(ExitCodes.Success, valid.ExitCode);
        Assert.Contains(blob, valid.Output);
        Assert.DoesNotContain(blob, valid.Errors);
        Assert.Equal(ExitCodes.ValidationFailed, missing.ExitCode);
        Assert.Contains("NTL-DOM-008", missing.Errors);
        Assert.DoesNotContain("NTL-DOM-026", missing.Errors);
    }

    [Fact]
    public void CustomAnswerFile_IsCopiedByteForByte()
    {
        var bytes = Encoding.Unicode.GetPreamble()
            .Concat(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"oobeSystem\"/></unattend>"))
            .ToArray();
        File.WriteAllBytes(_directory.File("perso.xml"), bytes);
        var preset = TestPresets.Simple();
        preset.Unattend.Enabled = true;
        preset.Unattend.CustomAnswerFile = @"{preset}\perso.xml";
        var path = _directory.Save(preset);
        var output = _directory.File("copie.xml");

        var copied = _host.Run("unattend", "generate", path, "--scenario", "image", "-o", output);
        var refused = _host.Run("unattend", "generate", path);

        Assert.Equal(ExitCodes.Success, copied.ExitCode);
        Assert.Equal(bytes, File.ReadAllBytes(output));
        Assert.Contains("NTL-UNATT-004", copied.Output);
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("-o", refused.Errors);
        Assert.Equal(string.Empty, refused.Output);
    }

    [Theory]
    [InlineData("--scenario", "cd-rom", "Scénario inconnu")]
    [InlineData("--architecture", "ia64", "Architecture inconnue")]
    [InlineData("--build", "0", "nombre positif")]
    [InlineData("--output", " ", "--output")]
    public void InvalidArguments_AreRefused(string option, string value, string message)
    {
        var result = _host.Run("unattend", "generate", _directory.Save(TestPresets.Simple()), option, value);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(message, result.Errors);
    }

    private static string[] Passes(string xml) =>
        XDocument.Parse(xml).Root!.Elements(Ns + "settings").Select(s => s.Attribute("pass")!.Value).Distinct().ToArray();
}
