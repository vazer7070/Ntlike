using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Domain;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Accord entre <see cref="PresetValidator"/> et les planificateurs : ce que la validation d'un preset accepte, la
/// planification ne le refuse pas (fichiers présents et secrets disponibles), et la validation ne bloque pas une
/// configuration que la planification prend en charge.
/// </summary>
public class PresetPlannerAgreementTests
{
    public static TheoryData<string> CaseNames => new(PresetValidatorRuleTests.RuleCases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void PresetAcceptedByTheValidator_IsNotRefusedByThePlanners(string name)
    {
        var rule = PresetValidatorRuleTests.RuleCases[name];
        var preset = new Preset { Name = "Accord" };
        rule.Arrange(preset);
        var context = preset.System == PresetSystem.Linux && rule.Context is { } own ? own : Context();
        if (PresetValidator.Validate(preset, context).Any(i => i.Severity == IssueSeverity.Error))
        {
            return;
        }

        var refusals = Plan(preset, context).Issues.Where(i => i.Severity == IssueSeverity.Error);
        Assert.True(
            !refusals.Any(),
            $"« {name} » : accepté par PresetValidator, refusé par la planification :\n" + string.Join("\n", refusals));
    }

    /// <summary>
    /// Règles volontairement plus strictes que la planification : valeurs vides, mal formées, hors limites ou contradictoires,
    /// jonctions qui n'auraient pas lieu. Toute autre erreur du validateur doit être un refus de la planification.
    /// </summary>
    private static readonly string[] DeliberatelyStricter =
    [
        "NTL-CMD-105",
        "NTL-COMP-101", "NTL-COMP-118",
        "NTL-DISM-101",
        "NTL-DOM-109", "NTL-DOM-120",
        "NTL-DRV-020", "NTL-DRV-021", "NTL-DRV-022", "NTL-DRV-023", "NTL-DRV-024", "NTL-DRV-101", "NTL-DRV-104",
        "NTL-FILE-107",
        "NTL-FOG-041",
        "NTL-FOG-110", "NTL-FOG-111", "NTL-FOG-113", "NTL-FOG-114", "NTL-FOG-115",
        "NTL-FOG-131", "NTL-FOG-133", "NTL-FOG-135", "NTL-FOG-136", "NTL-FOG-137", "NTL-FOG-138",
        "NTL-FOG-140", "NTL-FOG-141", "NTL-FOG-142", "NTL-FOG-145",
        "NTL-FOG-201", "NTL-FOG-208", "NTL-FOG-211", "NTL-FOG-212", "NTL-FOG-213", "NTL-FOG-220", "NTL-FOG-221", "NTL-FOG-223",
        "NTL-HOST-104",
        "NTL-ISO-101", "NTL-ISO-102", "NTL-ISO-103",
        "NTL-LANG-101", "NTL-LANG-108",
        "NTL-MEDIA-103", "NTL-MEDIA-104",
        "NTL-NET-115",
        "NTL-POST-118",
        "NTL-PRESET-022", "NTL-PRESET-023", "NTL-PRESET-025", "NTL-PRESET-026",
        "NTL-PXE-103", "NTL-PXE-104", "NTL-PXE-105", "NTL-PXE-106", "NTL-PXE-107", "NTL-PXE-108",
        "NTL-PXE-133", "NTL-PXE-134", "NTL-PXE-137",
        "NTL-REG-101",
        "NTL-UNATT-106", "NTL-UNATT-112", "NTL-UNATT-124", "NTL-UNATT-132", "NTL-UNATT-138", "NTL-UNATT-139", "NTL-UNATT-141", "NTL-UNATT-154",
        "NTL-UNATT-180",
        "NTL-UPD-022", "NTL-UPD-040", "NTL-UPD-101", "NTL-UPD-106", "NTL-UPD-108", "NTL-UPD-109",
        "NTL-VHD-102", "NTL-VHD-104",
    ];

    [Fact]
    public void ValidatorErrorsThatThePlannersDoNotShare_AreDeliberate()
    {
        var stricter = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in PresetValidatorRuleTests.RuleCases.Values)
        {
            var preset = new Preset { Name = "Accord" };
            rule.Arrange(preset);
            if (preset.System == PresetSystem.Linux)
            {
                // Les modules Linux contrôlent leurs options à un seul endroit, LinuxModule.Check : leur planification ne redit rien.
                continue;
            }

            var context = Context();
            var errors = PresetValidator.Validate(preset, context).Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Code).ToList();
            if (errors.Count > 0 && !Plan(preset, context).PlanningIssues.Any(i => i.Severity == IssueSeverity.Error))
            {
                stricter.UnionWith(errors);
            }
        }

        Assert.True(
            stricter.SetEquals(DeliberatelyStricter),
            $"À ajouter : {string.Join(", ", stricter.Except(DeliberatelyStricter))} ; à retirer : {string.Join(", ", DeliberatelyStricter.Except(stricter))}");
    }

    /// <summary>
    /// Une phrase courte à l'écran, sans chemin de propriété : la page montre le nom du réglage. L'explication est dans
    /// <see cref="ValidationIssue.Detail"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Messages_AreShortAndNameNoProperty(string name)
    {
        var preset = new Preset { Name = "Accord" };
        PresetValidatorRuleTests.RuleCases[name].Arrange(preset);

        PlanAssert.ShortMessages(Plan(preset, Context()).Issues);
    }

    /// <summary>Une erreur dans le preset donne une seule erreur : la planification ne redit pas ce que la validation a dit.</summary>
    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Mistake_IsReportedOnce(string name)
    {
        var preset = new Preset { Name = "Accord" };
        PresetValidatorRuleTests.RuleCases[name].Arrange(preset);
        var fromPreset = PresetValidator.Validate(preset, Context()).Where(i => i.Severity == IssueSeverity.Error).ToList();

        var errors = Plan(preset, Context()).Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();

        Assert.True(errors.Count <= Math.Max(1, fromPreset.Count), string.Join("\n", errors));
    }

    /// <summary>Configurations documentées du modèle qu'une règle trop stricte rendrait inutilisables.</summary>
    private static readonly Dictionary<string, Action<Preset>> Supported = new(StringComparer.Ordinal)
    {
        ["compte ordinateur créé à l'avance (unsecureJoin)"] = p =>
        {
            Unattended(p);
            p.Domain.Mode = DomainJoinMode.Unattend;
            p.Domain.Domain = "corp.contoso.local";
            p.Domain.UnsecureJoin = true;
        },
        ["délai illimité d'un logiciel et d'un script"] = p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Lecteur", Kind = SoftwareKind.Msi, Source = @"C:\Logiciels\lecteur.msi", TimeoutMinutes = 0 });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Long", Content = "Write-Output 1", TimeoutMinutes = 0 });
        },
        ["première ouverture de session sans fichier de réponses"] = p =>
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Bureau", Content = "Write-Output 1", Phase = PostSetupPhase.FirstLogon }),
        ["adresse FOG sans schéma"] = p =>
        {
            Fog(p);
            p.Deployment.Fog.ServerUrl = "fog.contoso.local/fog";
        },
        ["client FOG téléchargé"] = p =>
        {
            Fog(p);
            p.Deployment.Fog.ClientMsiPath = null;
            p.Deployment.Fog.ClientDownloadUrl = "https://fog.contoso.local/fog-agent.msi";
        },
        ["jonction par un client FOG déjà présent dans l'image"] = p => p.Domain.Mode = DomainJoinMode.FogClient,
        ["fichier de réponses de jonction intégré à une image WDS"] = p =>
        {
            Unattended(p);
            p.Unattend.EmbedInImage = true;
            p.Domain.Mode = DomainJoinMode.Unattend;
            p.Domain.Domain = "corp.contoso.local";
            p.Domain.Username = "svc-join";
            p.Domain.Password = SecretValue.PromptAtBuild();
            Wds(p);
        },
        ["scripts WDS sans import d'image avec une image ESD"] = p =>
        {
            Wds(p);
            p.Deployment.Wds.ImportInstallImage = false;
            p.Output.Compression = CompressionKind.Recovery;
        },
        ["découpage destiné à un partage ou à un disque NTFS"] = p =>
        {
            p.Output.SplitImage = true;
            p.Output.SplitSizeMb = 8000;
        },
        ["kit réseau qui demande le mot de passe du partage"] = p =>
        {
            p.Deployment.Network.Enabled = true;
            p.Deployment.Network.SharePath = @"\\srv01\NTLikeDeploy$";
            p.Deployment.Network.ShareUser = @"CONTOSO\svc-deploy";
        },
        ["jeu de contrôle explicite dans une clé de registre"] = p =>
            p.Registry.Operations.Add(RegistryOperation.SetDword(@"HKLM\SYSTEM\ControlSet001\Services\DiagTrack", "Start", 4)),
        ["administrateur local désigné par son nom seul"] = p =>
        {
            p.Domain.Mode = DomainJoinMode.PostSetup;
            p.Domain.Domain = "corp.contoso.local";
            p.Domain.Username = "svc-join@corp.contoso.local";
            p.Domain.Password = SecretValue.PromptAtBuild();
            p.Domain.LocalAdministrators.Add("Support-Postes");
        },
    };

    public static TheoryData<string> SupportedNames => new(Supported.Keys);

    [Theory]
    [MemberData(nameof(SupportedNames))]
    public void SupportedConfiguration_IsNotBlockedByTheValidator(string name)
    {
        var preset = new Preset { Name = "Accord" };
        Supported[name](preset);

        Assert.DoesNotContain(PresetValidator.Validate(preset, Context()), i => i.Severity == IssueSeverity.Error);
        Assert.DoesNotContain(Plan(preset, Context()).Issues, i => i.Severity == IssueSeverity.Error);
    }

    private static PresetValidationContext Context() => PresetValidationContexts.FromCatalogs(TestContexts.Windows11Pro());

    /// <summary>Plan complet : source, outils et fichiers d'entrée présents, secrets disponibles.</summary>
    private static BuildPlan Plan(Preset preset, PresetValidationContext context)
    {
        if (preset.System == PresetSystem.Linux)
        {
            var linux = new BuildRequest { SourcePath = "/images/ubuntu.iso", WorkspaceRoot = "/travail", LinuxImage = context.LinuxImage ?? LinuxSamples.UbuntuServer(), LinuxPackages = context.LinuxPackages };
            return new PlanBuilder(inputs: new PresentInputs()).Build(preset, linux, new AvailableSecrets(), context);
        }

        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [TestContexts.Windows11Pro()];
        return new PlanBuilder(inputs: new PresentInputs()).Build(preset, request, new AvailableSecrets(), context);
    }

    private static void Unattended(Preset p) => p.Unattend.Enabled = true;

    private static void Fog(Preset p)
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.ServerUrl = "https://fog.contoso.local/fog";
        p.Deployment.Fog.ClientMsiPath = @"C:\FOG\fog-agent.msi";
    }

    private static void Wds(Preset p)
    {
        p.Deployment.Wds.Enabled = true;
        p.Deployment.Wds.Server = "wds01.contoso.local";
    }

    private sealed class AvailableSecrets : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose) => secret is null || secret.IsEmpty ? null : "Un-Secret-2026";
    }

    /// <summary>Tous les fichiers existent ; ceux que la planification lit ont un contenu valide pour leur type.</summary>
    private sealed class PresentInputs : IPlanInputs
    {
        private const string AnswerFile = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<unattend xmlns=\"urn:schemas-microsoft-com:unattend\" />\n";

        private const string RegFile = "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\NTLike]\r\n\"Essai\"=dword:00000001\r\n";

        public bool IsAvailable => true;

        public bool FileExists(string path) => !DirectoryExists(path);

        /// <summary>« kb.zip » peut être un dossier dont le nom contient un point : la validation, sans accès au disque, ne le refuse pas.</summary>
        public bool DirectoryExists(string path) => System.IO.Path.GetExtension(path.Replace('\\', '/')) is "" or ".zip";

        public string? TryReadText(string path) => System.Text.Encoding.UTF8.GetString(TryReadBytes(path) ?? []);

        public byte[]? TryReadBytes(string path) => path.EndsWith(".cer", StringComparison.OrdinalIgnoreCase) ? Additions.AdditionFormatTests.Certificate() : System.Text.Encoding.UTF8.GetBytes(
            path.Contains(@"\Reponses\", StringComparison.OrdinalIgnoreCase) ? AnswerFile
            : path.Contains(@"\PC-", StringComparison.OrdinalIgnoreCase) ? OfflineDomainBlobTests.SampleBlob
            : RegFile);

        public long? GetFileSize(string path) => 1024;

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];
    }
}
