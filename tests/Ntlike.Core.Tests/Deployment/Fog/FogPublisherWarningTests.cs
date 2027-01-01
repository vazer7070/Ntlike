using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Ce que dit une publication sans construction, où personne n'a montré le contrôle du preset : ses avertissements, une seule fois ;
/// un refus avant la première écriture ; l'image qu'une inscription refusée laisse aux postes inconnus.
/// </summary>
public sealed class FogPublisherWarningTests : IDisposable
{
    private const string Registration = "deployment.fog.registration.";
    private const string Menu = "deployment.fog.menu.";
    private const string Wiped = "Tout poste inconnu qui démarre par le réseau sera effacé et installé sans question.";
    private const string NoRoot = "Le compte SSH ne peut pas agir en root sur le serveur FOG (sudo).";

    /// <summary>Codes que la publication dit avec ses propres mots, d'après l'état du serveur.</summary>
    private static readonly Dictionary<string, string> Own = new()
    {
        ["NTL-FOG-216"] = "Les groupes du profil demandent un compte de l'interface web de FOG",
        ["NTL-FOG-217"] = "n'accepte qu'un groupe",
        ["NTL-FOG-218"] = "la clé du firmware",
        ["NTL-FOG-219"] = Wiped,
    };

    private readonly FogServerModel _server = new();
    private readonly Preset _preset = new() { Name = "Poste standard" };
    private Func<CancellationToken, Task<IFogServerShell?>>? _shell;

    public FogPublisherWarningTests()
    {
        Fog.Enabled = true;
        Fog.ServerUrl = FakeFogServer.ServerUrl;
        Fog.Publish.Enabled = true;
    }

    public static TheoryData<string> Cases => [.. new FogAutomationRuleCases().Cases
        .Where(c => c.Value.Severity == IssueSeverity.Warning && (c.Value.Path.StartsWith(Registration, StringComparison.Ordinal) || c.Value.Path.StartsWith(Menu, StringComparison.Ordinal)))
        .Select(c => c.Key)];

    private FogOptions Fog => _preset.Deployment.Fog;

    public void Dispose() => _server.Dispose();

    /// <summary>Chaque avertissement du contrôle accompagne l'élément publié, dans l'aperçu comme dans le résultat ; une construction l'a déjà dit.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Warnings_of_the_preset_come_with_the_published_element(string name)
    {
        var rule = new FogAutomationRuleCases().Cases[name];
        rule.Arrange(_preset);
        InstallPlugin();
        var issue = Assert.Single(PresetValidator.Validate(_preset), i => i.Code == rule.Code && i.Path == rule.Path);
        var expected = Own.GetValueOrDefault(rule.Code) ?? issue.Message;
        var byMenu = rule.Path.StartsWith(Menu, StringComparison.Ordinal);

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true), await RunAsync(true) })
        {
            var item = Assert.Single(report.Items, i => i.Kind == (byMenu ? FogPublishKind.MenuSettings : FogPublishKind.Registration));
            Assert.True(item.Outcome != FogPublishOutcome.Failed, item.ToString());
            Assert.Single(item.Warnings, w => w.Contains(expected, StringComparison.Ordinal));
            Assert.Single(report.Items.SelectMany(i => i.Warnings), w => w.Contains(expected, StringComparison.Ordinal));
        }

        var build = await RunAsync(false, isValidated: true);
        Assert.DoesNotContain(build.Items.SelectMany(i => i.Warnings), w => w == issue.Message || w.Contains(Wiped, StringComparison.Ordinal));
    }

    /// <summary>L'entrée du preset prend la place de celle qui efface déjà les postes inconnus.</summary>
    [Theory]
    [InlineData("MAC", "ntlike.reg.ntlike")]
    [InlineData("PC-***", "fog.reg.ntlike")]
    public async Task Own_default_entry_is_said_at_each_publication(string mask, string entry)
    {
        Register(mask).DefaultForUnknownHosts = true;
        _server.Add("pxemenuoptions", new JsonObject { ["name"] = "fog.reg", ["args"] = "mode=autoreg", ["regMenu"] = 0, ["default"] = true, ["parent"] = 0 });

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true), await RunAsync(true), await RunAsync(false) })
        {
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
            Assert.Equal($"{Wiped} Entrée par défaut : « {entry} ».", Assert.Single(Warnings(report)));
        }

        Assert.False((await RunAsync(true)).HasChanges);
        Assert.Empty(Warnings(await RunAsync(false, isValidated: true)));
    }

    /// <summary>Le preset ne dit rien du menu : celui du serveur ne démarre rien seul.</summary>
    [Theory]
    [InlineData("FOG_PXE_MENU_HIDDEN", "1")]
    [InlineData("FOG_PXE_MENU_TIMEOUT", "0")]
    public async Task Own_default_entry_that_nothing_starts_is_not_said(string setting, string value)
    {
        Register("PC-***").DefaultForUnknownHosts = true;
        _server.Named("setting", setting)["value"] = value;
        Assert.Contains(PresetValidator.Validate(_preset), i => i.Code == "NTL-FOG-219");

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true), await RunAsync(false) })
        {
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
            Assert.Empty(Warnings(report));
        }
    }

    /// <summary>Un changement de modèle de nom masque une entrée de l'inscription et montre l'autre : l'aperçu la juge comme elle sera.</summary>
    [Theory]
    [InlineData("MAC", "PC-***")]
    [InlineData("PC-***", "MAC")]
    public async Task A_hidden_entry_that_comes_back_is_judged_as_it_will_be(string mask, string other)
    {
        Register(mask).DefaultForUnknownHosts = true;
        await RunAsync(true);
        Fog.Registration.NameMask = other;
        await RunAsync(true);

        Fog.Registration.NameMask = mask;
        var preview = Warnings(await RunAsync(false));
        Assert.StartsWith(Wiped, Assert.Single(preview), StringComparison.Ordinal);
        Assert.Equal(preview, Warnings(await RunAsync(true)));
    }

    /// <summary>Sans l'extension, les postes n'auraient pas le nom, le domaine ou le disque demandés : rien n'est publié à moitié.</summary>
    [Theory]
    [InlineData("nom")]
    [InlineData("domaine")]
    [InlineData("disque")]
    public async Task A_missing_extension_stops_the_publication_before_writing(string need)
    {
        NeedPlugin(need);
        Fog.Publish.Groups.Add("Salle 1");

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true) })
        {
            var item = Assert.Single(report.Items);
            Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed), (item.Kind, item.Outcome));
            Assert.Contains("install.sh", item.Error, StringComparison.Ordinal);
            Assert.Empty(item.Warnings);
            Assert.Equal($"{item.Title} : {item.Error}", Assert.Single((await CheckAsync()).Problems));
        }

        Assert.Empty(_server.Writes);
        InstallPlugin();
        Assert.False((await RunAsync(true)).HasFailures);
    }

    /// <summary>FOG garde la ligne d'une extension dont les fichiers ont été effacés, même active : il ne la refuse qu'à l'activation, demandée avant toute écriture.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    public async Task An_extension_whose_files_are_gone_stops_before_writing(string state)
    {
        NeedPlugin("nom");
        var id = InstallPlugin(state);
        _server.HasPluginFiles = false;

        var item = Assert.Single((await RunAsync(true)).Items);

        Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed), (item.Kind, item.Outcome));
        Assert.Equal("Refusée par FOG (ntlike has no code on disk) : activez l'accès SSH, ou relancez install.sh.", item.Error);
        Assert.Equal([$"POST plugin/{id}/install"], _server.Writes);

        _server.HasPluginFiles = true;
        var report = await RunAsync(true);
        Assert.False(report.HasFailures, string.Join('\n', report.Items));
        Assert.Equal(state == "0", report.Items[0].Changes.Any(c => c.Label == "extension"));
    }

    /// <summary>Installer une extension est un droit à part : il ne manque que si elle est à activer.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    public async Task The_right_to_install_extensions_is_asked_only_to_start_one(string state)
    {
        NeedPlugin("nom");
        _server.Denied.Add($"POST plugin/{InstallPlugin(state)}/install");
        _server.Denied.Add($"POST plugin/{int.MaxValue}/install");

        var problems = (await CheckAsync()).Problems;
        var report = await RunAsync(true);

        if (state == "1")
        {
            Assert.Empty(problems);
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
        }
        else
        {
            Assert.Equal(["Le compte de l'API FOG n'a pas le droit d'installer les extensions."], problems);
            Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed), Assert.Single(report.Items.Select(i => (i.Kind, i.Outcome))));
            Assert.Empty(_server.Writes);
        }
    }

    /// <summary>Le disque ne compte que si l'inscription déploie ; un nom et un domaine que FOG donne seul n'ont pas besoin d'elle.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_extension_that_changes_nothing_is_only_said(bool withDiskRule)
    {
        Register("PC-***").Plugin.Enabled = true;
        if (withDiskRule)
        {
            Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
            Fog.Registration.DeployImmediately = false;
        }

        Assert.Empty((await CheckAsync()).Problems);
        var report = await RunAsync(true);

        Assert.False(report.HasFailures, string.Join('\n', report.Items));
        var item = Assert.Single(report.Items, i => i.Kind == FogPublishKind.Plugin);
        Assert.Equal(FogPublishOutcome.Skipped, item.Outcome);
        Assert.Contains("install.sh", Assert.Single(item.Warnings), StringComparison.Ordinal);
        Assert.Single(_server.All("regprofile"));
    }

    [Theory]
    [InlineData(NoRoot)]
    [InlineData("Saisie impossible.")]
    [InlineData("Connexion refusée.")]
    public async Task An_ssh_access_that_cannot_install_the_extension_stops_before_writing(string reason)
    {
        NeedPlugin("nom");
        _shell = reason switch
        {
            NoRoot => _ => Task.FromResult<IFogServerShell?>(new OrdinaryAccount()),
            "Saisie impossible." => _ => throw new SecretResolutionException(reason),
            _ => _ => throw new FogServerShellException(reason),
        };

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true) })
        {
            var item = Assert.Single(report.Items);
            Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed, reason), (item.Kind, item.Outcome, item.Error));
        }

        Assert.EndsWith(reason, Assert.Single((await CheckAsync()).Problems), StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
    }

    /// <summary>L'inscription de la publication précédente reste en place : un poste inconnu reçoit encore son image.</summary>
    [Theory]
    [InlineData("PC-***", "modèle")]
    [InlineData("PC-***", "extension")]
    [InlineData("PC-***", "image")]
    [InlineData("MAC", "modèle")]
    [InlineData("MAC", "extension")]
    [InlineData("MAC", "image")]
    public async Task A_refused_registration_says_which_image_is_still_deployed(string mask, string reason)
    {
        _preset.Name = "Ancienne";
        Register(mask);
        Assert.False((await RunAsync(true)).HasFailures);
        _server.Writes.Clear();
        _preset.Name = "Poste standard";
        Refuse(mask, reason);

        // Un aperçu n'essaie pas d'écrire l'image : il ne sait pas qu'elle sera refusée.
        foreach (var report in reason == "image" ? [await RunAsync(true)] : new[] { await RunAsync(false), await RunAsync(true) })
        {
            Assert.Equal(FogPublishOutcome.Failed, report.Items[^1].Outcome);
            Assert.Equal("L'inscription en place déploie encore « Ancienne ».", Assert.Single(Warnings(report)));
        }

        if (reason != "image")
        {
            Assert.EndsWith(" : L'inscription en place déploie encore « Ancienne ».", Assert.Single((await CheckAsync()).Warnings), StringComparison.Ordinal);
            Assert.Empty(_server.Writes);
        }
    }

    [Theory]
    [InlineData("PC-***", "même image")]
    [InlineData("PC-***", "inscription fermée")]
    [InlineData("PC-***", "profil désactivé")]
    [InlineData("PC-***", "profil sans déploiement")]
    [InlineData("PC-***", "profil sans image")]
    [InlineData("PC-***", "inscription rapide d'un autre preset")]
    [InlineData("PC-***", "lecture refusée")]
    [InlineData("MAC", "même image")]
    [InlineData("MAC", "inscription fermée")]
    [InlineData("MAC", "inscription avec questions")]
    [InlineData("MAC", "inscription sans déploiement")]
    public async Task A_refused_registration_that_deploys_nothing_else_says_nothing_more(string mask, string reason)
    {
        _preset.Name = reason == "même image" ? "Poste standard" : "Ancienne";
        Register(mask);
        if (reason == "inscription rapide d'un autre preset")
        {
            (Fog.Registration.NameMask, Fog.Registration.Slug) = ("MAC", "autre");
        }

        Assert.False((await RunAsync(true)).HasFailures);
        _preset.Name = "Poste standard";
        (Fog.Registration.NameMask, Fog.Registration.Slug) = (mask, "ntlike");
        switch (reason)
        {
            case "inscription fermée":
                Set("FOG_REGISTRATION_ENABLED", "0");
                break;
            case "profil désactivé":
                Assert.Single(_server.All("regprofile"))["enabled"] = false;
                break;
            case "profil sans déploiement":
                Assert.Single(_server.All("regprofile"))["deploy"] = false;
                break;
            case "profil sans image":
                Assert.Single(_server.All("regprofile"))["imageID"] = 0;
                break;
            case "inscription avec questions":
                Set("FOG_QUICKREG_AUTOPOP", "0");
                break;
            case "inscription sans déploiement":
                Set("FOG_QUICKREG_IMG_WHEN_REG", "0");
                break;
            case "lecture refusée":
                _server.Denied.Add("GET regprofile");
                break;
        }

        Refuse(mask, "modèle");

        foreach (var report in new[] { await RunAsync(false), await RunAsync(true) })
        {
            Assert.Equal(FogPublishOutcome.Failed, Assert.Single(report.Items).Outcome);
            Assert.Empty(Warnings(report));
        }

        void Set(string key, string value) => _server.Named("setting", key)["value"] = value;
    }

    /// <summary>Le preset passait par l'inscription rapide ; son profil est refusé avant d'avoir pris sa place.</summary>
    [Fact]
    public async Task A_refused_profile_tells_of_the_quick_registration_that_it_replaces()
    {
        _preset.Name = "Ancienne";
        Register("MAC");
        Assert.False((await RunAsync(true)).HasFailures);
        _preset.Name = "Poste standard";
        Refuse("PC-***", "modèle");

        Assert.Equal("L'inscription en place déploie encore « Ancienne ».", Assert.Single(Warnings(await RunAsync(false))));
    }

    private static List<string> Warnings(FogPublishReport report) => [.. report.Items.SelectMany(i => i.Warnings)];

    private FogRegistrationOptions Register(string mask)
    {
        (Fog.Registration.Enabled, Fog.Registration.NameMask) = (true, mask);
        return Fog.Registration;
    }

    private void NeedPlugin(string need)
    {
        Register(need == "nom" ? "UC{MAC:12}" : "PC-***").Plugin.Enabled = true;
        switch (need)
        {
            case "domaine":
                (_preset.Domain.Mode, _preset.Domain.Domain) = (DomainJoinMode.FogClient, "corp.example.test");
                break;
            case "disque":
                Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
                break;
        }
    }

    /// <summary>Installée à la main avec le kit.</summary>
    private int InstallPlugin(string state = "1") => _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = state, ["installed"] = "1" });

    private void Refuse(string mask, string reason)
    {
        switch (reason)
        {
            case "modèle":
                Fog.Registration.NameMask = mask == "MAC" ? "UC{MAC:12}" : "PC-**-**";
                break;
            case "extension":
                Fog.Registration.Plugin.Enabled = true;
                (_preset.Domain.Mode, _preset.Domain.Domain) = (DomainJoinMode.FogClient, "corp.example.test");
                break;
            default:
                _server.Denied.Add("POST image");
                break;
        }
    }

    private async Task<FogPublishReport> RunAsync(bool apply, bool isValidated = false)
    {
        using var client = _server.Client();
        using var publisher = Publisher(client, isValidated);
        return apply ? await publisher.PublishAsync() : await publisher.PreviewAsync();
    }

    private async Task<(List<string> Problems, List<string> Warnings)> CheckAsync()
    {
        var (problems, warnings) = (new List<string>(), new List<string>());
        using var client = _server.Client();
        using var publisher = Publisher(client, isValidated: true);
        await publisher.CheckAsync(problems.Add, warnings.Add);
        return (problems, warnings);
    }

    private FogPublisher Publisher(FogApiClient client, bool isValidated) =>
        new(client, _preset, new FogPublishInputs { Build = 26200, IsValidated = isValidated }, openShell: _shell);

    /// <summary>Compte SSH sans <c>sudo</c>.</summary>
    private sealed class OrdinaryAccount : IFogServerShell
    {
        public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken) => Task.FromResult(new FogServerCommandResult(1, "1000"));

        public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
