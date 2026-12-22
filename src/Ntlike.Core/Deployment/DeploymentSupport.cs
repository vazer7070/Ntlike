using System.Text.RegularExpressions;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment;

/// <summary>Fichier de réponses d'un artefact : contenu généré ou fichier personnalisé copié tel quel.</summary>
internal sealed record AnswerFile(string? Content, string? CopyFrom, bool MayContainSecrets)
{
    /// <summary>Actions qui écrivent le fichier de réponses à <paramref name="path"/>.</summary>
    public PlanAction ToAction(string path, string description) => Content is not null
        ? new WriteTextFileAction(path, Content) { Encoding = TextFileEncoding.Utf8, Sensitive = MayContainSecrets, Description = description }
        : new CopyAction(CopyFrom!, path) { Recurse = false, Description = description };
}

/// <summary>Aides partagées par les planificateurs du module Déploiement.</summary>
internal static partial class DeploymentSupport
{
    /// <summary>Ajoute un problème s'il n'a pas déjà été signalé (planificateurs appelés pour chaque édition).</summary>
    public static void IssueOnce(PlanContext context, IssueSeverity severity, string code, string message, string? path = null)
    {
        if (!context.Issues.Any(i => i.Code == code && i.Message == message && i.Path == path))
        {
            context.AddIssue(severity, code, message, path);
        }
    }

    /// <summary>
    /// Résout un secret. En cas d'échec, consigne une seule fois <c>NTL-SECRET-001</c> (les planificateurs sont appelés
    /// pour chaque édition) et retourne false ; <paramref name="value"/> peut être null (secret vide ou saisie annulée).
    /// </summary>
    public static bool TryResolveSecret(PlanContext context, SecretValue? secret, string purpose, string path, out string? value)
    {
        try
        {
            value = context.Secrets.Resolve(secret, purpose);
            return true;
        }
        catch (SecretResolutionException ex)
        {
            IssueOnce(context, IssueSeverity.Error, "NTL-SECRET-001", ex.Message, path);
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Chemin saisi dans le preset, jetons remplacés et normalisé ; null (erreur <paramref name="issueCode"/> consignée)
    /// si un jeton n'est pas disponible à cette étape (ex. <c>{mount}</c> hors d'une image montée).
    /// </summary>
    public static string? ExpandPath(PlanContext context, string value, string issueCode, string path)
    {
        try
        {
            return WinPath.Normalize(context.ExpandTokens(value.Trim()));
        }
        catch (InvalidOperationException ex)
        {
            IssueOnce(context, IssueSeverity.Error, issueCode, $"Chemin « {value.Trim()} » inutilisable à cette étape : {ex.Message}", path);
            return null;
        }
    }

    /// <summary>Architecture des images traitées (première édition connue, sinon cible courante, sinon amd64).</summary>
    public static ImageArchitecture Architecture(PlanContext context)
    {
        var known = context.Request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        if (known != ImageArchitecture.Unknown)
        {
            return known;
        }

        return context.Target?.Architecture is { } target && target != ImageArchitecture.Unknown ? target : ImageArchitecture.Amd64;
    }

    /// <summary>Build Windows des images traitées, si connue.</summary>
    public static int? Build(PlanContext context) =>
        context.Request.KnownImages.Select(i => i.Build).FirstOrDefault(b => b is > 0) ?? context.Target?.Build;

    /// <summary>Indique si les éditions connues sont des éditions serveur.</summary>
    public static bool IsServer(PlanContext context) =>
        context.Request.KnownImages.Any(i => string.Equals(i.InstallationType, "Server", StringComparison.OrdinalIgnoreCase)
            || (i.InstallationType?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) ?? false));

    /// <summary>Index source des éditions traitées par le plan (demandées, sinon connues, sinon 1).</summary>
    public static IReadOnlyList<int> ProcessedIndexes(PlanContext context) =>
        PlanBuilder.ResolveEditions(context.Request).Select(e => e.Index).ToList();

    /// <summary>
    /// Consigne un avertissement si l'index demandé dans l'image produite ne désigne aucune édition, ou désigne une édition que
    /// le preset ne traite pas (elle serait déployée sans personnalisation). Rien n'est signalé si la source est inconnue.
    /// </summary>
    /// <param name="context">Contexte de planification.</param>
    /// <param name="final">Image produite.</param>
    /// <param name="index">Index dans l'image produite.</param>
    /// <param name="issueCode">Code du problème.</param>
    /// <param name="path">Option du preset qui donne l'index.</param>
    public static void CheckProducedIndex(PlanContext context, FinalInstallImage final, int index, string issueCode, string path)
    {
        if (context.Request.Indexes.Count == 0 && context.Request.KnownImages.Count == 0)
        {
            return;
        }

        var processed = ProcessedIndexes(context);
        var edition = final.Editions.FirstOrDefault(e => e.FinalIndex == index);
        if (edition is not null && processed.Contains(edition.SourceIndex))
        {
            return;
        }

        var expected = final.Editions.Where(e => processed.Contains(e.SourceIndex)).Select(Describe).ToList();
        var hint = expected.Count == 0 ? string.Empty : $" Éditions traitées, par index dans l'image produite : {string.Join(", ", expected)}.";
        var problem = edition is null && (final.EditionsComplete || !final.KeepsAllEditions)
            ? "ne correspond à aucune édition de l'image produite"
            : "désigne une édition que ce preset ne traite pas" + (edition?.Name is { } name ? $" ({name})" : string.Empty) + " : elle serait déployée sans personnalisation";
        IssueOnce(context, IssueSeverity.Warning, issueCode, $"{path} = {index} {problem}.{hint}", path);
    }

    /// <summary>Édition de l'image produite : index final et nom s'il est connu, ex. <c>2 (Windows 11 Pro)</c>.</summary>
    public static string Describe(FinalEdition edition) =>
        ScriptText.Int(edition.FinalIndex) + (edition.Name is { } name ? $" ({name})" : string.Empty);

    /// <summary>Nom de dossier ADK / WinPE de l'architecture (<c>amd64</c>, <c>arm64</c>, <c>x86</c>).</summary>
    public static string AdkArchitecture(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Arm64 => "arm64",
        ImageArchitecture.X86 => "x86",
        _ => "amd64",
    };

    /// <summary>Indique si un secret est renseigné.</summary>
    public static bool HasSecret(SecretValue? secret) => secret is { IsEmpty: false };

    /// <summary>
    /// Indique si le fichier de réponses généré d'après le preset contiendra des secrets (mots de passe de comptes,
    /// d'ouverture de session automatique, de jonction ou blob de jonction hors ligne).
    /// </summary>
    public static bool PresetAnswerFileHasSecrets(Preset preset)
    {
        var unattend = preset.Unattend;
        return HasSecret(unattend.AdministratorPassword)
            || unattend.LocalAccounts.Any(a => HasSecret(a.Password))
            || (unattend.AutoLogon.Enabled && HasSecret(unattend.AutoLogon.Password))
            || (preset.Domain.Mode == DomainJoinMode.Unattend && HasSecret(preset.Domain.Password))
            || (preset.Domain.Mode == DomainJoinMode.OfflineBlob && preset.Domain.BlobMethod == OfflineBlobMethod.Unattend);
    }

    /// <summary>Indique si un fichier de réponses contient des éléments d'identification (mots de passe, blob, identifiants).</summary>
    public static bool ContainsCredentialElements(string xml) => CredentialElement().IsMatch(xml);

    /// <summary>
    /// Fichier de réponses pour un artefact : fichier personnalisé du preset (<see cref="UnattendOptions.CustomAnswerFile"/>)
    /// copié tel quel, sinon généré par le module Unattend pour le <paramref name="scenario"/>. Les commandes contribuées
    /// par les modules pour la dernière édition sont ajoutées si <paramref name="includeContributions"/>.
    /// Retourne null (problème consigné) si la génération échoue.
    /// </summary>
    public static AnswerFile? CreateAnswerFile(
        PlanContext context,
        UnattendScenario scenario,
        string issueCode,
        bool includeContributions,
        WdsClientSettings? wds = null)
    {
        var preset = context.Preset;
        if (!string.IsNullOrWhiteSpace(preset.Unattend.CustomAnswerFile) && scenario != UnattendScenario.WdsClient)
        {
            var path = ExpandPath(context, preset.Unattend.CustomAnswerFile, issueCode, "Unattend.CustomAnswerFile");
            if (path is null)
            {
                return null;
            }

            if (context.Inputs.IsAvailable)
            {
                if (!context.Inputs.FileExists(path))
                {
                    IssueOnce(context, IssueSeverity.Error, issueCode, $"Fichier de réponses personnalisé introuvable : {path}.", "Unattend.CustomAnswerFile");
                    return null;
                }

                var text = context.Inputs.TryReadText(path);
                return new AnswerFile(null, path, text is null || ContainsCredentialElements(text));
            }

            // Contenu inconnu : considéré comme sensible.
            return new AnswerFile(null, path, MayContainSecrets: true);
        }

        var contributions = includeContributions ? context.LastEditionContributions : null;
        var request = new UnattendRequest
        {
            Scenario = scenario,
            Options = preset.Unattend,
            Domain = preset.Domain,
            Architecture = preset.Unattend.Architecture ?? Architecture(context),
            Build = Build(context),
            Secrets = context.Secrets,
            Wds = wds,
            ExtraWinPECommands = contributions?.WinPECommands ?? [],
            ExtraSpecializeCommands = contributions?.SpecializeCommands ?? [],
            ExtraFirstLogonCommands = contributions?.FirstLogonCommands ?? [],
        };

        try
        {
            var xml = new UnattendGenerator().Generate(request);
            var secrets = scenario != UnattendScenario.WdsClient && PresetAnswerFileHasSecrets(preset);
            return new AnswerFile(xml, null, secrets || ContainsCredentialElements(xml));
        }
        catch (SecretResolutionException ex)
        {
            IssueOnce(context, IssueSeverity.Error, "NTL-SECRET-001", ex.Message, "Unattend");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            IssueOnce(context, IssueSeverity.Error, issueCode, $"Génération du fichier de réponses impossible : {ex.Message}", "Unattend");
        }

        return null;
    }

    [GeneratedRegex(@"<\s*(?:[A-Za-z0-9_]+:)?(?:Password|AdministratorPassword|AccountData|Credentials)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CredentialElement();
}
