using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Comportements généraux du validateur et cas où une règle ne doit pas se déclencher.</summary>
public class PresetValidatorTests
{
    private const string BearerToken = "fog_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Validate_DefaultPreset_ReportsNothing()
    {
        Assert.Empty(PresetValidator.Validate(new Preset()));
        Assert.Empty(PresetValidator.Validate(new Preset(), new PresetValidationContext { TargetBuild = 26200, TargetIsServer = false }));
    }

    [Fact]
    public void Validate_NullPreset_Throws() =>
        Assert.Throws<ArgumentNullException>(() => PresetValidator.Validate(null!));

    [Fact]
    public void Validate_DoesNotModifyThePreset()
    {
        var preset = PresetTemplates.Load("kit-deploiement-reseau-winpe").Preset;
        preset.Components.RemovePaths.Add(@"Windows\System32\*.dll");
        preset.Unattend.ComputerName = "*";
        var before = PresetSerializer.Save(preset);

        var issues = PresetValidator.Validate(preset, new PresetValidationContext { TargetBuild = 26200 });

        Assert.NotEmpty(issues);
        Assert.Equal(before, PresetSerializer.Save(preset));
    }

    [Fact]
    public void Validate_NeverEchoesPlainSecrets()
    {
        const string marker = "Zq7-SECRET-";
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.EnableBuiltInAdministrator = true;
        preset.Unattend.AdministratorPassword = SecretValue.FromPlain(marker + "admin");
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Support", Password = SecretValue.FromPlain(marker + "compte") });
        preset.Unattend.AutoLogon.Enabled = true;
        preset.Unattend.AutoLogon.Username = "Support";
        preset.Unattend.AutoLogon.Password = SecretValue.FromPlain(marker + "autologon");
        preset.Domain.Mode = DomainJoinMode.Unattend;
        preset.Domain.Domain = "corp.contoso.local";
        preset.Domain.Username = "svc-join";
        preset.Domain.Password = SecretValue.FromPlain(marker + "jonction");
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = "http://fog.contoso.local/fog";
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(marker + "api");
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ConfigureClientUnattend = true;
        preset.Deployment.Wds.ClientUsername = "wds-client";
        preset.Deployment.Wds.ClientPassword = SecretValue.FromPlain(marker + "wds");
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\srv01\NTLikeDeploy$";
        preset.Deployment.Network.ShareUser = @"CONTOSO\svc-deploy";
        preset.Deployment.Network.SharePassword = SecretValue.FromPlain(marker + "partage");

        var issues = PresetValidator.Validate(preset);

        Assert.Equal(7, issues.Count(i => i.Code == "NTL-PRESET-024"));
        Assert.All(issues, issue => Assert.DoesNotContain(marker, issue.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ProtectedSecret_IsReportedAsNotPortableButNotAsPlain()
    {
        var preset = new Preset();
        preset.Domain.Password = SecretValue.FromProtected("dpapi-machine", "AQAAANCMnd8BFdERjHoAwE");

        var issues = PresetValidator.Validate(preset);

        var issue = Assert.Single(issues, i => i.Code == "NTL-PRESET-030");
        Assert.Equal("domain.password", issue.Path);
        Assert.Contains("(dpapi-machine)", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(issues, i => i.Code == "NTL-PRESET-024");
    }

    [Theory]
    [InlineData("NTLIKE_JOIN_PASSWORD")]
    [InlineData("_Mot_De_Passe2")]
    [InlineData(" NTLIKE_JOIN_PASSWORD ")]
    public void Validate_PortableEnvironmentVariableName_IsAccepted(string name)
    {
        var preset = new Preset();
        preset.Domain.Password = SecretValue.FromEnvironment(name);

        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code is "NTL-PRESET-024" or "NTL-PRESET-025" or "NTL-PRESET-029");
    }

    [Theory]
    [InlineData("api")]
    [InlineData("api-bearer")]
    [InlineData("oauth")]
    public void Validate_FogCredentialsThatMaySuffice_AreNotReported(string variant)
    {
        var preset = new Preset();
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.contoso.local/fog";
        switch (variant)
        {
            case "api":
                fog.ApiToken = SecretValue.FromEnvironment("NTLIKE_FOG_TOKEN");
                break;
            case "api-bearer":
                fog.ApiToken = SecretValue.FromPlain(BearerToken);
                break;
            default:
                fog.OAuthClientId = "ntlike";
                fog.OAuthClientSecret = SecretValue.FromEnvironment("NTLIKE_FOG_OAUTH_SECRET");
                break;
        }

        var issues = PresetValidator.Validate(preset);

        Assert.DoesNotContain(issues, i => i.Code is "NTL-FOG-105" or "NTL-FOG-106");
        Assert.NotNull(FogCredentials.FromPreset(fog));
    }

    /// <summary>La règle du disque n'atteint un poste inconnu que par l'extension : rien à signaler avec elle, ni sans déploiement ou sans règle.</summary>
    [Theory]
    [InlineData("sans extension", "NTL-FOG-072,NTL-FOG-073")]
    [InlineData("extension", "")]
    [InlineData("sans déploiement", "NTL-FOG-072")]
    [InlineData("sans inscription", "NTL-FOG-072")]
    [InlineData("numéro de Windows", "")]
    public void Validate_DiskRuleOfUnknownHosts_IsReportedOnlyWhenItIsLost(string variant, string expected)
    {
        var preset = new Preset();
        var fog = preset.Deployment.Fog;
        fog.Enabled = fog.Publish.Enabled = true;
        fog.Publish.TargetDisk = new() { Choice = variant == "numéro de Windows" ? TargetDiskChoice.Number : TargetDiskChoice.Only };
        fog.Registration.Enabled = variant != "sans inscription";
        fog.Registration.DeployImmediately = variant != "sans déploiement";
        fog.Registration.Plugin.Enabled = variant == "extension";

        var codes = PresetValidator.Validate(preset).Select(i => i.Code).Where(c => c is "NTL-FOG-072" or "NTL-FOG-073").Order();

        Assert.Equal(expected, string.Join(',', codes));
    }

    /// <summary>Un jeton porteur rangé dans « userToken » n'est jamais utilisé : seul « apiToken » est envoyé en porteur.</summary>
    [Fact]
    public void Validate_BearerTokenStoredAsUserToken_IsReported()
    {
        var preset = new Preset();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.UserToken = SecretValue.FromPlain(BearerToken);

        Assert.Contains(PresetValidator.Validate(preset), i => i is { Code: "NTL-FOG-106", Path: "deployment.fog.apiToken" });
        Assert.Null(FogCredentials.FromPreset(preset.Deployment.Fog));
    }

    [Fact]
    public void Validate_OfflineBlobInWdsAnswerFile_MentionsTheReminstShare()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "PC-0042";
        preset.Domain.Mode = DomainJoinMode.OfflineBlob;
        preset.Domain.OfflineBlobFile = @"{preset}\Domaine\PC-0042.txt";
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.AttachUnattendSecrets = true;

        var issues = PresetValidator.Validate(preset);

        var issue = Assert.Single(issues, i => i.Code == "NTL-DOM-123");
        Assert.Contains("WDS", issue.Message, StringComparison.Ordinal);
        Assert.Contains("REMINST", issue.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(issues, i => i.Code == "NTL-DOM-124");
    }

    [Fact]
    public void Validate_OfflineBlobWithoutDeployment_IsNotReportedAsSerialDeployment()
    {
        var preset = PresetTemplates.Load("windows11-entreprise-domaine-hors-ligne").Preset;

        var issues = PresetValidator.Validate(preset);

        Assert.DoesNotContain(issues, i => i.Code is "NTL-DOM-123" or "NTL-DOM-124");
        Assert.Contains(issues, i => i.Code == "NTL-DOM-112");
    }

    [Theory]
    [InlineData(@"Windows\Temp\*")]
    [InlineData(@"Windows\System32\OneDriveSetup.exe")]
    [InlineData(@"Windows\System32\OneDrive*")]
    [InlineData(@"Users\Default\AppData\Local\Microsoft\OneDrive")]
    [InlineData(@"Program Files (x86)\Microsoft\EdgeUpdate")]
    [InlineData(@"\Windows\Web\Wallpaper\Theme1\")]
    public void Validate_SpecificRemovedPath_IsAccepted(string path)
    {
        var preset = new Preset();
        preset.Components.RemovePaths.Add(path);

        var issues = PresetValidator.Validate(preset);

        Assert.DoesNotContain(issues, i => i.Code == "NTL-COMP-109");
        Assert.Contains(issues, i => i.Code == "NTL-COMP-108");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_WinREIsServicedWithoutBootWim(bool bootWim)
    {
        var preset = new Preset();
        preset.BootImage.ServiceWinRE = true;
        preset.BootImage.Enabled = bootWim;
        preset.Drivers.Sources.Add(new DriverSource { Path = @"C:\Pilotes", Targets = ImageTargets.Install | ImageTargets.WinRE });
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Targets = ImageTargets.Install | ImageTargets.WinRE });

        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code is "NTL-DRV-102" or "NTL-UPD-102");
    }

    [Theory]
    [InlineData(NetworkKitImageSource.Auto, false)]
    [InlineData(NetworkKitImageSource.Adk, false)]
    [InlineData(NetworkKitImageSource.MediaBootImage, false)]
    [InlineData(NetworkKitImageSource.None, true)]
    public void Validate_NetworkKitTakesTheDriversOfWinPEButNotTheUpdates(NetworkKitImageSource source, bool driversIgnored)
    {
        var preset = new Preset();
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.KitImageSource = source;
        preset.Drivers.Sources.Add(new DriverSource { Path = @"C:\Pilotes", Targets = ImageTargets.BootWinPE });
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Targets = ImageTargets.BootWinPE });

        var issues = PresetValidator.Validate(preset);

        Assert.Equal(driversIgnored, issues.Any(i => i.Code == "NTL-DRV-102"));
        Assert.Contains(issues, i => i.Code == "NTL-UPD-102");
    }

    [Theory]
    [InlineData("Microsoft.BingWeather*")]
    [InlineData("Microsoft.XboxApp")]
    [InlineData("Clipchamp.Clipchamp*")]
    [InlineData("Microsoft.Windows.Photos*")]
    public void Validate_OrdinaryApp_IsNotProtected(string pattern)
    {
        var preset = new Preset();
        preset.Components.RemoveAppx.Add(pattern);

        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code is "NTL-COMP-104" or "NTL-COMP-105");
    }

    /// <summary>Le nom fixe n'atteint les postes installés par WDS que si le fichier de réponses est associé ou intégré à l'image.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Validate_FixedNameWithWds_IsReportedWhenTheAnswerFileReachesTheImage(bool attach, bool embed, bool reported)
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "PC-01";
        preset.Unattend.EmbedInImage = embed;
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.AttachUnattend = attach;

        Assert.Equal(reported, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-UNATT-149"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(@"C:\Kit\boot.wim", false)]
    public void Validate_BootImageGivenByTheUser_IsNotTheOneOfTheMedia(string? bootImage, bool reported)
    {
        var preset = new Preset();
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ImportBootImage = true;
        preset.Deployment.Wds.BootImagePath = bootImage;

        Assert.Equal(reported, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-WDS-111"));
    }

    /// <summary>Sans capture, ou si la post-installation est conservée, chaque poste est joint et nommé par le preset.</summary>
    [Theory]
    [InlineData(true, true, new[] { "NTL-FOG-123", "NTL-FOG-124" })]
    [InlineData(true, false, new[] { "NTL-FOG-123" })]
    [InlineData(false, true, new string[0])]
    public void Post_setup_join_and_name_pattern_do_not_reach_the_copies_of_a_captured_machine(bool capture, bool deletePayload, string[] expected)
    {
        var preset = new Preset { Name = "Référence" };
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.GenerateCaptureKit = capture;
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{SERIAL:8}";
        preset.PostSetup.DeletePayloadWhenDone = deletePayload;

        Assert.Equal(expected, PresetValidator.Validate(preset).Select(i => i.Code).Where(c => c is "NTL-FOG-123" or "NTL-FOG-124"));
    }

    /// <summary>Le client FOG donne au poste le nom de son hôte : un nom saisi est remplacé, avec ou sans capture.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void A_typed_name_is_replaced_by_the_client_of_FOG(bool client, bool capture, bool reported)
    {
        var preset = new Preset { Name = "Référence" };
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.InstallClient = client;
        preset.Deployment.Fog.GenerateCaptureKit = capture;
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Prompt;

        var found = PresetValidator.Validate(preset).Where(i => i.Code == "NTL-FOG-124").ToList();
        Assert.Equal(reported ? [(IssueSeverity.Warning, "Le client FOG remplacera le nom saisi par celui de l'hôte.", "unattend.computerNameMode")] : [], found.Select(i => (i.Severity, i.Message, i.Path!)));

        preset.Unattend.CustomAnswerFile = @"D:\a.xml";
        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code == "NTL-FOG-124");

        // Le plan d'une jonction par FOG le dit aussi : une seule des deux phrases reste.
        preset.Unattend.CustomAnswerFile = null;
        preset.Domain.Mode = DomainJoinMode.FogClient;
        var merged = ValidationIssues.Merge(PresetValidator.Validate(preset), DomainJoinValidator.Validate(preset.Domain, preset.Unattend));
        Assert.Equal(reported ? "NTL-FOG-124" : "NTL-DOM-027", Assert.Single(merged, i => i.Path == "unattend.computerNameMode").Code);
    }

    /// <summary>Sans nom de repli, la jonction du fichier de réponses est faite après l'installation : mêmes conséquences.</summary>
    [Theory]
    [InlineData(ComputerNameFallback.None, true)]
    [InlineData(ComputerNameFallback.OtherIdentifier, false)]
    public void A_join_moved_after_the_installation_is_checked_as_one(ComputerNameFallback fallback, bool moved)
    {
        var preset = StrictJoin(fallback);
        preset.Unattend.EmbedInImage = false;
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.GenerateCaptureKit = true;
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ImportInstallImage = true;

        var codes = PresetValidator.Validate(preset).Select(i => i.Code).ToList();

        Assert.Equal(moved, codes.Contains("NTL-FOG-123"));
        Assert.Equal(moved, codes.Contains("NTL-WDS-110"));
    }

    [Theory]
    [InlineData(ComputerNameFallback.None, false, "Sans elle, le poste n'est ni renommé ni joint.")]
    [InlineData(ComputerNameFallback.None, true, "Sans elle, le poste n'est pas renommé.")]
    [InlineData(ComputerNameFallback.OtherIdentifier, false, "Sans elle, le nom vient de la carte filaire intégrée.")]
    public void The_missing_address_of_FOG_says_what_the_computer_becomes(ComputerNameFallback fallback, bool unsecure, string detail)
    {
        var preset = StrictJoin(fallback);
        preset.Unattend.ComputerNameAddress = ComputerNameAddress.FogHost;
        preset.Domain.UnsecureJoin = unsecure;

        Assert.Equal(detail, PresetValidator.Validate(preset).Single(i => i.Code == "NTL-UNATT-155").Detail);
    }

    /// <summary>Le nom de l'inscription compte avec ou sans extension ; l'adresse seule n'est pas un nom choisi.</summary>
    [Theory]
    [InlineData("PC-{SYSSERIAL}", "PC-{SERIAL}", false)]
    [InlineData("PC-{SYSSERIAL}", "UC{MAC:12}", true)]
    [InlineData("PC-***", "UC{MAC:12}", true)]
    [InlineData("mac", "UC{MAC:12}", false)]
    [InlineData("PC-***", "PC-{RANDOM:6}", false)]
    public void FOG_and_Windows_must_give_the_same_name(string mask, string pattern, bool reported)
    {
        var preset = StrictJoin(ComputerNameFallback.None);
        preset.Unattend.ComputerName = pattern;
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.Publish.Enabled = true;
        preset.Deployment.Fog.Registration.Enabled = true;
        preset.Deployment.Fog.Registration.NameMask = mask;

        var issue = PresetValidator.Validate(preset).SingleOrDefault(i => i.Code == "NTL-FOG-042");

        Assert.Equal(reported, issue is not null);
        if (reported)
        {
            Assert.Contains("L'ordinateur ne rejoindra pas le domaine tant que les noms diffèrent.", issue!.Detail, StringComparison.Ordinal);
        }
    }

    private static Preset StrictJoin(ComputerNameFallback fallback)
    {
        var preset = new Preset();
        (preset.Unattend.Enabled, preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        preset.Unattend.ComputerNameFallback = fallback;
        (preset.Domain.Mode, preset.Domain.Domain, preset.Domain.Username) = (DomainJoinMode.Unattend, "corp.contoso.local", "svc-join");
        preset.Domain.Password = SecretValue.PromptAtBuild("Jonction");
        return preset;
    }

    [Fact]
    public void Validate_RandomNameWithAsterisk_IsAccepted()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerName = "*";

        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code.StartsWith("NTL-UNATT-11", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_FeaturePayloadRemovalWithoutDisabledFeature_IsNotReported()
    {
        var preset = new Preset();
        preset.Components.RemoveFeaturePayload = true;

        Assert.Empty(PresetValidator.Validate(preset));
    }

    [Fact]
    public void Validate_DisabledItems_AreNotCheckedForPaths()
    {
        var preset = new Preset();
        preset.Drivers.Sources.Add(new DriverSource { Path = "", Enabled = false });
        preset.Updates.Packages.Add(new UpdatePackage { Path = "kb.msu", Enabled = false });
        preset.Settings.Files.Add(new FileCopy { Source = "fond.jpg", Destination = @"Windows\Web\fond.jpg", Enabled = false });
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Path = "script.ps1", Enabled = false });

        var issues = PresetValidator.Validate(preset);

        Assert.DoesNotContain(issues, i => i.Code is "NTL-PRESET-026" or "NTL-PRESET-027" or "NTL-PRESET-028");
    }

    [Fact]
    public void Validate_IssuesFollowTheSectionOrder()
    {
        var preset = new Preset { Name = "" };
        preset.Components.RemoveAppx.Add("*");
        preset.Unattend.Enabled = true;
        preset.Unattend.ProductKey = "pas-une-cle";
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"D:\Partage";

        var codes = PresetValidator.Validate(preset).Select(i => i.Code).ToList();

        var order = new[] { "NTL-PRESET-020", "NTL-COMP-102", "NTL-UNATT-107", "NTL-NET-101" }.Select(code => codes.IndexOf(code)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public void Validate_EveryIssueHasCodeMessageAndKnownPath()
    {
        var preset = PresetTemplates.Load("deploiement-wds").Preset;
        preset.Name = "";
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{MODEL:4}";
        preset.Components.RemovePaths.Add(@"C:\Windows");

        var issues = PresetValidator.Validate(preset);

        Assert.NotEmpty(issues);
        Assert.All(issues, issue =>
        {
            Assert.Matches(@"^NTL-[A-Z]+-\d{3}$", issue.Code);
            Assert.False(string.IsNullOrWhiteSpace(issue.Message));
            Assert.False(string.IsNullOrWhiteSpace(issue.Path));
        });
    }
}
