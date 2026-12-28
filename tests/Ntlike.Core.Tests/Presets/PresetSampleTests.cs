using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Modèles livrés (<c>Templates/Presets</c>), leurs copies du dossier <c>samples</c> et l'API <see cref="PresetTemplates"/>.</summary>
public class PresetSampleTests
{
    /// <summary>Identifiants canoniques du catalogue de réglages (module Registre) que les modèles peuvent référencer.</summary>
    internal static readonly HashSet<string> CanonicalTweaks = new(StringComparer.Ordinal)
    {
        "privacy.disable-telemetry", "privacy.disable-advertising-id", "privacy.disable-tailored-experiences",
        "privacy.disable-activity-history", "privacy.disable-location", "privacy.disable-feedback",
        "consumer.disable-consumer-features", "consumer.disable-content-delivery", "consumer.disable-start-recommendations",
        "consumer.disable-lockscreen-tips", "ai.disable-copilot", "ai.disable-recall", "shell.disable-widgets",
        "shell.disable-web-search", "shell.taskbar-align-left", "shell.hide-task-view", "shell.show-file-extensions",
        "shell.show-hidden-files", "shell.classic-context-menu", "shell.disable-chat-icon", "onedrive.disable-setup",
        "edge.disable-first-run", "edge.disable-desktop-shortcut", "system.prevent-device-encryption",
        "system.enable-long-paths", "system.disable-fast-startup", "system.disable-hibernation",
        "system.disable-reserved-storage", "update.exclude-drivers", "update.disable-auto-reboot", "oobe.bypass-nro",
        "oobe.disable-privacy-experience", "remote.enable-rdp", "security.disable-smartscreen", "security.disable-uac",
    };

    /// <summary>Modèles attendus : identifiant (nom de fichier sans extension) et nom affiché.</summary>
    private static readonly Dictionary<string, string> ExpectedTemplates = new(StringComparer.Ordinal)
    {
        ["windows11-pro-allege"] = "Windows 11 Pro allégé (poste autonome)",
        ["windows11-entreprise-domaine-hors-ligne"] = "Windows 11 Entreprise + domaine (jonction hors ligne)",
        ["reference-fog-sysprep"] = "Référence FOG (capture sysprep)",
        ["deploiement-wds"] = "Déploiement WDS",
        ["kit-deploiement-reseau-winpe"] = "Kit de déploiement réseau WinPE",
        ["linux-poste-bureautique"] = "Linux : poste bureautique",
        ["linux-poste-domaine"] = "Linux : poste du domaine",
        ["linux-reference-fog"] = "Linux : référence FOG",
        ["linux-salle-de-classe"] = "Linux : salle de classe",
        ["linux-serveur-minimal"] = "Linux : serveur minimal",
    };

    /// <summary>Modèles des images Linux et image pour laquelle chacun est fait.</summary>
    private static readonly string[] LinuxTemplates = ["linux-poste-bureautique", "linux-poste-domaine", "linux-reference-fog", "linux-salle-de-classe", "linux-serveur-minimal"];

    private static readonly string TemplatesDirectory = PresetTestFiles.InRepo("src", "Ntlike.Core", "Templates", "Presets");

    private static readonly string SamplesDirectory = PresetTestFiles.InRepo("samples");

    public static TheoryData<string> TemplateIds => new(ExpectedTemplates.Keys.Order(StringComparer.Ordinal));

    public static TheoryData<string> WindowsTemplateIds => new(ExpectedTemplates.Keys.Except(LinuxTemplates).Order(StringComparer.Ordinal));

    public static TheoryData<string> LinuxTemplateIds => new(LinuxTemplates);

    private static PresetValidationContext Context(int? build = 26200) => new()
    {
        IsKnownTweak = CanonicalTweaks.Contains,
        TargetBuild = build,
        TargetIsServer = false,
    };

    [Fact]
    public void List_ReturnsTheTemplatesOfWindowsThenLinuxSortedById()
    {
        var templates = PresetTemplates.List();

        Assert.Equal(ExpectedTemplates.Keys.Except(LinuxTemplates).Order(StringComparer.OrdinalIgnoreCase).Concat(LinuxTemplates), templates.Select(t => t.Id));
        Assert.Equal(LinuxTemplates, PresetTemplates.For(PresetSystem.Linux).Take(LinuxTemplates.Length).Select(t => t.Id));
        Assert.Equal(templates.Count, PresetTemplates.For(PresetSystem.Linux).Count);
        Assert.All(templates, t =>
        {
            Assert.Equal(ExpectedTemplates[t.Id], t.Name);
            Assert.Equal(LinuxTemplates.Contains(t.Id) ? PresetSystem.Linux : PresetSystem.Windows, t.System);
            Assert.Equal(t.Id + PresetSerializer.FileExtension, t.FileName);
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
        });
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_LoadsWithoutLoadIssues(string id)
    {
        var result = PresetTemplates.Load(id);

        Assert.Empty(result.Issues);
        Assert.Equal(id + PresetSerializer.FileExtension, result.SourceName);
        Assert.Equal(Preset.CurrentSchemaVersion, result.Preset.SchemaVersion);
        Assert.Equal(ExpectedTemplates[id], result.Preset.Name);
        Assert.Null(result.Preset.CreatedAt);
        Assert.Null(result.Preset.ModifiedAt);
    }

    [Fact]
    public void Templates_ValidateWithoutErrorsForEveryTargetBuild()
    {
        var failures = new List<string>();
        foreach (var id in ExpectedTemplates.Keys)
        {
            var preset = PresetTemplates.Load(id).Preset;
            foreach (var build in (int?[])[null, 19045, 22631, 26100, 26200])
            {
                var errors = PresetValidator.Validate(preset, Context(build)).Where(i => i.Severity == IssueSeverity.Error).ToList();
                failures.AddRange(errors.Select(e => $"{id} (build {build?.ToString() ?? "inconnue"}) : {e}"));
            }
        }

        Assert.True(failures.Count == 0, "Erreurs de validation dans les modèles :\n" + string.Join("\n", failures));
    }

    [Theory]
    [MemberData(nameof(WindowsTemplateIds))]
    public void Template_UsesOnlyCanonicalTweaks(string id)
    {
        var tweaks = PresetTemplates.Load(id).Preset.Registry.Tweaks;

        Assert.NotEmpty(tweaks);
        Assert.All(tweaks, tweak => Assert.Contains(tweak, CanonicalTweaks));
        Assert.Equal(tweaks.Count, tweaks.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_StoresSecretsOnlyAsPromptOrEnvironment(string id)
    {
        var preset = PresetTemplates.Load(id).Preset;

        var secrets = PresetSecrets.Find(preset);

        Assert.All(secrets, s => Assert.True(
            s.Secret.Storage is SecretStorage.Prompt or SecretStorage.Environment,
            $"{s.Path} : stockage « {s.Secret.Storage} » interdit dans un modèle."));
        Assert.False(PresetSecrets.HasPlainSecrets(preset));
        Assert.DoesNotContain(PresetValidator.Validate(preset, Context()), i => i.Code == "NTL-PRESET-024");
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_DescribesSoftwareExplicitly(string id)
    {
        var software = PresetTemplates.Load(id).Preset.PostSetup.Software;

        Assert.All(software, s =>
        {
            Assert.Null(s.CatalogId);
            Assert.False(string.IsNullOrWhiteSpace(s.Name));
            Assert.True(!string.IsNullOrWhiteSpace(s.Source) || !string.IsNullOrWhiteSpace(s.PackageId), $"{s.Name} : ni source ni identifiant de paquet.");
        });
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_NamesInItsDescriptionTheFilesToProvide(string id)
    {
        const string marker = "\"{preset}\\\\";
        var description = PresetTemplates.Load(id).Preset.Description!;
        var files = PresetTemplates.ReadText(id).Split('\n')
            .Where(l => l.Contains(marker, StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].Split('"')[0].Replace("\\\\", "\\", StringComparison.Ordinal))
            .ToList();

        Assert.All(files, f => Assert.Contains(f, description, StringComparison.Ordinal));
        Assert.Equal(id is "reference-fog-sysprep" or "windows11-entreprise-domaine-hors-ligne", files.Count > 0);
    }

    /// <summary>
    /// Chaque modèle Linux donne un plan sans erreur ni avertissement pour les images auxquelles il s'adresse, sauf le rappel que le mot de passe
    /// de la jonction attend le premier démarrage dans l'image.
    /// </summary>
    [Theory]
    [MemberData(nameof(LinuxTemplateIds))]
    public void LinuxTemplate_IsPlannedWithoutIssue(string id)
    {
        var image = id == "linux-serveur-minimal" ? LinuxSamples.UbuntuServer() : LinuxSamples.UbuntuDesktop();
        var request = new BuildRequest { SourcePath = "/images/ubuntu.iso", WorkspaceRoot = "/srv/ntlike", LinuxImage = image };

        var plan = new PlanBuilder().Build(PresetTemplates.Load(id).Preset, request, new AvailableSecrets());

        Assert.Equal(id == "linux-poste-domaine" ? ["NTL-LFBT-001"] : [], plan.Issues.Where(i => i.Severity != IssueSeverity.Info).Select(i => i.Code));
        Assert.NotEmpty(plan.Steps);
    }

    /// <summary>Une option que l'image ne connaît pas se découvre ici, et non sur un poste.</summary>
    [Theory]
    [MemberData(nameof(LinuxTemplateIds))]
    public void LinuxTemplate_UsesOnlyKnownCatalogEntries(string id)
    {
        var options = PresetTemplates.Load(id).Preset.Linux;

        Assert.All(options.Packages.RemoveGroups, g => Assert.NotNull(LinuxPackageCatalog.Default.RemovalGroup(g)));
        Assert.All(options.Packages.InstallGroups, g => Assert.NotNull(LinuxPackageCatalog.Default.InstallGroup(g).Group));
        Assert.All(options.Settings.Apply, s => Assert.NotNull(LinuxSettingCatalog.Default.Find(s.Split('=')[0])));
        Assert.All(options.Repositories.Add, r =>
        {
            var vendor = LinuxPackageCatalog.Default.Repository(r.Name)?.Deb;
            Assert.Equal((vendor?.Url, vendor?.Suite, vendor?.Key, vendor?.Fingerprint, vendor?.Priority), (r.Url, r.Suite, r.Key, r.Fingerprint, r.Priority));
        });
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_ConformsToThePublishedSchema(string id)
    {
        var schema = JsonNode.Parse(File.ReadAllText(PresetTestFiles.InRepo("docs", "presets.schema.json")))!.AsObject();
        var document = JsonNode.Parse(PresetTemplates.ReadText(id));

        var problems = new JsonSchemaChecker(schema).Check(document);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_SavedFormConformsToTheGeneratedSchema(string id)
    {
        var saved = PresetSerializer.Save(PresetTemplates.Load(id).Preset);

        var problems = new JsonSchemaChecker(PresetSchema.GenerateNode()).Check(JsonNode.Parse(saved));

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void Template_RoundTripsThroughSaveAndLoad(string id)
    {
        var first = PresetSerializer.Save(PresetTemplates.Load(id).Preset);

        var reloaded = PresetSerializer.Load(first);

        Assert.Empty(reloaded.Issues);
        Assert.Equal(first, PresetSerializer.Save(reloaded.Preset));
    }

    [Fact]
    public void SamplesFolder_ContainsIdenticalCopiesOfTheTemplates()
    {
        static string[] Names(string directory) =>
            Directory.GetFiles(directory, "*" + PresetSerializer.FileExtension).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

        var templates = Names(TemplatesDirectory);
        var samples = Names(SamplesDirectory);

        Assert.Equal(ExpectedTemplates.Keys.Select(k => k + PresetSerializer.FileExtension).Order(StringComparer.Ordinal), templates);
        Assert.True(
            templates.SequenceEqual(samples),
            "Le dossier samples doit contenir exactement les modèles de src/Ntlike.Core/Templates/Presets "
            + $"(modèles : {string.Join(", ", templates)} ; samples : {string.Join(", ", samples)}).");
        foreach (var name in templates)
        {
            Assert.True(
                File.ReadAllBytes(Path.Combine(TemplatesDirectory, name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(SamplesDirectory, name))),
                $"samples/{name} diffère de src/Ntlike.Core/Templates/Presets/{name} : copiez le modèle (source de référence) dans samples.");
        }
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void EmbeddedTemplate_MatchesTheRepositoryFile(string id)
    {
        var onDisk = File.ReadAllText(Path.Combine(TemplatesDirectory, id + PresetSerializer.FileExtension), Encoding.UTF8);

        Assert.Equal(onDisk, PresetTemplates.ReadText(id));
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void TemplateFile_IsUtf8WithoutBomWithLfLineEndings(string id)
    {
        var bytes = File.ReadAllBytes(Path.Combine(TemplatesDirectory, id + PresetSerializer.FileExtension));

        Assert.False(bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]), "BOM UTF-8 interdit.");
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
        _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
    }

    [Theory]
    [InlineData("windows11-pro-allege")]
    [InlineData("WINDOWS11-PRO-ALLEGE")]
    [InlineData("windows11-pro-allege.ntlike.json")]
    [InlineData("  Windows11-Pro-Allege.NTLIKE.JSON ")]
    public void Find_AcceptsIdOrFileNameIgnoringCase(string query)
    {
        var template = PresetTemplates.Find(query);

        Assert.NotNull(template);
        Assert.Equal("windows11-pro-allege", template.Id);
    }

    [Fact]
    public void Find_UnknownTemplate_ReturnsNull()
    {
        Assert.Null(PresetTemplates.Find("inexistant"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Find_EmptyQuery_Throws(string query)
    {
        Assert.Throws<ArgumentException>(() => PresetTemplates.Find(query));
    }

    [Fact]
    public void Load_UnknownTemplate_ListsAvailableTemplates()
    {
        var ex = Assert.Throws<KeyNotFoundException>(() => PresetTemplates.Load("inexistant"));

        Assert.Contains("« inexistant »", ex.Message, StringComparison.Ordinal);
        Assert.Contains("deploiement-wds", ex.Message, StringComparison.Ordinal);
        Assert.Throws<KeyNotFoundException>(() => PresetTemplates.ReadText("inexistant"));
        Assert.Throws<KeyNotFoundException>(() => PresetTemplates.Create("inexistant"));
    }

    [Fact]
    public void Create_SetsDatesAndReturnsIndependentInstances()
    {
        var now = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.FromHours(1));

        var first = PresetTemplates.Create("deploiement-wds", now);
        var second = PresetTemplates.Create("deploiement-wds");
        first.Registry.Tweaks.Clear();

        Assert.Equal(now, first.CreatedAt);
        Assert.Equal(now, first.ModifiedAt);
        Assert.Null(second.CreatedAt);
        Assert.Null(second.ModifiedAt);
        Assert.NotEmpty(second.Registry.Tweaks);
        Assert.NotEmpty(PresetTemplates.Load("deploiement-wds").Preset.Registry.Tweaks);
    }

    /// <summary>Secrets toujours disponibles : le plan se fait sans rien demander.</summary>
    private sealed class AvailableSecrets : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose) => secret is null || secret.IsEmpty ? null : "s3cret-de-test";
    }

    [Theory]
    [MemberData(nameof(WindowsTemplateIds))]
    public void Descriptions_name_the_disk_that_the_rule_erases(string id)
    {
        var preset = PresetTemplates.Load(id).Preset;
        Assert.False(
            preset.Description?.Contains("disque 0", StringComparison.OrdinalIgnoreCase) is true
                && (preset.Deployment.Network.Enabled ? preset.Deployment.Network.TargetDisk : preset.Unattend.TargetDisk).Choice != TargetDiskChoice.Number,
            preset.Description);
    }

    /// <summary>Un nouveau preset ne vise plus le disque 0 ; un preset déjà enregistré garde son numéro.</summary>
    [Fact]
    public void New_presets_take_the_only_disk_and_existing_ones_keep_their_number()
    {
        var preset = PresetTemplates.CreateEmpty(PresetSystem.Windows, DateTimeOffset.UnixEpoch);
        Assert.Equal(TargetDiskChoice.Only, preset.Unattend.TargetDisk.Choice);
        Assert.Equal(TargetDiskChoice.Only, preset.Deployment.Network.TargetDisk.Choice);
        Assert.Equal(TargetDiskChoice.Only, PresetSerializer.Load(PresetSerializer.Save(preset)).Preset.Unattend.TargetDisk.Choice);

        var existing = PresetSerializer.Load("""{ "schemaVersion": 1, "name": "ancien", "unattend": { "enabled": true, "diskId": 2 } }""").Preset;
        Assert.True(existing.Unattend.TargetDisk.IsNumberOnly);
        Assert.Equal(2, existing.Unattend.DiskId);
    }
}
