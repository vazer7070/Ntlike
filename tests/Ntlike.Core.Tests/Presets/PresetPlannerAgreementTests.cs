using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Domain;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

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
        var context = Context();
        if (PresetValidator.Validate(preset, context).Any(i => i.Severity == IssueSeverity.Error))
        {
            return;
        }

        var refusals = Plan(preset, context).Where(i => i.Severity == IssueSeverity.Error);
        Assert.True(
            !refusals.Any(),
            $"« {name} » : accepté par PresetValidator, refusé par la planification :\n" + string.Join("\n", refusals));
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
        Assert.DoesNotContain(Plan(preset, Context()), i => i.Severity == IssueSeverity.Error);
    }

    private static PresetValidationContext Context() => new()
    {
        IsKnownTweak = _ => false,
        TargetBuild = 26200,
    };

    /// <summary>Problèmes du plan : source, outils et fichiers d'entrée présents, secrets disponibles.</summary>
    private static IReadOnlyList<ValidationIssue> Plan(Preset preset, PresetValidationContext context)
    {
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [TestContexts.Windows11Pro()];
        return new PlanBuilder(inputs: new PresentInputs()).Build(preset, request, new AvailableSecrets(), context).Issues;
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

        public byte[]? TryReadBytes(string path) => System.Text.Encoding.UTF8.GetBytes(
            path.Contains(@"\Reponses\", StringComparison.OrdinalIgnoreCase) ? AnswerFile
            : path.Contains(@"\PC-", StringComparison.OrdinalIgnoreCase) ? OfflineDomainBlobTests.SampleBlob
            : RegFile);

        public long? GetFileSize(string path) => 1024;

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];
    }
}
