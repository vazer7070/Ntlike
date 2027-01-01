using Ntlike.Core.Dism;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment;

/// <summary>Fichier de réponses d'un artefact : contenu généré ou fichier personnalisé copié tel quel.</summary>
/// <param name="Content">Texte généré, ou null si le fichier est copié.</param>
/// <param name="CopyFrom">Fichier personnalisé à copier, ou null si le contenu est généré.</param>
/// <param name="Secrets">Secrets que le fichier contient ou peut contenir.</param>
internal sealed record AnswerFile(string? Content, string? CopyFrom, AnswerFileSecrets Secrets)
{
    /// <summary>Le fichier contient ou peut contenir un secret, clé de produit comprise : l'action porte l'indicateur <c>Sensitive</c>.</summary>
    public bool MayContainSecrets => Secrets != AnswerFileSecrets.None;

    /// <summary>Le fichier contient ou peut contenir des mots de passe ou des identifiants (pas seulement une clé de produit).</summary>
    public bool MayContainCredentials => (Secrets & (AnswerFileSecrets.Credentials | AnswerFileSecrets.Unverified)) != 0;

    /// <summary>Secrets en toutes lettres, pour les messages : « contient … » ou « peut contenir … ».</summary>
    public string SecretsClause => Secrets switch
    {
        _ when Secrets.HasFlag(AnswerFileSecrets.Unverified) => "peut contenir des mots de passe",
        AnswerFileSecrets.ProductKey => "contient une clé de produit non publiée",
        AnswerFileSecrets.Credentials | AnswerFileSecrets.ProductKey => "contient des mots de passe ou des identifiants, et une clé de produit non publiée",
        _ => "contient des mots de passe ou des identifiants",
    };

    /// <summary>Action qui écrit ou copie le fichier de réponses à <paramref name="path"/>.</summary>
    public PlanAction ToAction(string path, string description) => Content is not null
        ? new WriteTextFileAction(path, Content) { Encoding = TextFileEncoding.Utf8, Sensitive = MayContainSecrets, Description = description }
        : new CopyAction(CopyFrom!, path) { Recurse = false, Sensitive = MayContainSecrets, Description = description };
}

/// <summary>Aides partagées par les planificateurs du module Déploiement.</summary>
internal static class DeploymentSupport
{
    /// <summary>Ajoute un problème s'il n'a pas déjà été signalé (planificateurs appelés pour chaque édition).</summary>
    public static void IssueOnce(PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null) =>
        context.Report(severity, code, message, path, detail);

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
            IssueOnce(context, IssueSeverity.Error, issueCode, $"Chemin inutilisable à cette étape : {ShortText.Path(value, 70)}", path, detail: ex.Message);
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
        var detail = expected.Count == 0 ? null : $"Éditions traitées, par index dans l'image produite : {string.Join(", ", expected)}.";
        var problem = edition is null && (final.EditionsComplete || !final.KeepsAllEditions)
            ? "n'existe pas dans l'image produite"
            : "n'est pas traitée par ce preset";
        context.Report(IssueSeverity.Warning, issueCode, $"L'édition d'index {ScriptText.Int(index)} {problem}.", path, detail);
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
            || (DomainPlanner.EffectiveJoin(unattend, preset.Domain).Mode == DomainJoinMode.Unattend && HasSecret(preset.Domain.UnsecureJoin ? preset.Domain.MachinePassword : preset.Domain.Password))
            || (preset.Domain.Mode == DomainJoinMode.OfflineBlob && preset.Domain.BlobMethod == OfflineBlobMethod.Unattend);
    }

    /// <summary>
    /// Édition déployée par un artefact : celle de l'index <paramref name="finalIndex"/> de l'image produite, sinon l'unique
    /// édition traitée ; null si elle est inconnue ou si plusieurs éditions sont possibles.
    /// </summary>
    public static WimImageInfo? DeployedEdition(PlanContext context, int? finalIndex)
    {
        if (finalIndex is null)
        {
            var processed = PlanBuilder.ResolveEditions(context.Request);
            return processed.Count == 1 ? processed[0].Info : null;
        }

        var edition = ImagePlanner.DescribeFinalInstallImage(context).Editions.FirstOrDefault(e => e.FinalIndex == finalIndex);
        return edition is null ? null : context.Request.KnownImages.FirstOrDefault(i => i.Index == edition.SourceIndex);
    }

    /// <summary>
    /// Fichier de réponses pour un artefact : fichier personnalisé du preset (<see cref="UnattendOptions.CustomAnswerFile"/>)
    /// copié tel quel, sinon généré par le module Unattend pour le <paramref name="scenario"/>. Les commandes contribuées
    /// par les modules pour la dernière édition sont ajoutées si <paramref name="includeContributions"/>. Les problèmes de la
    /// génération sont consignés, comme pour les fichiers intégrés à l'image ou au support.
    /// Retourne null (problème consigné) si la génération échoue.
    /// </summary>
    /// <param name="context">Contexte de planification.</param>
    /// <param name="scenario">Passes à produire.</param>
    /// <param name="issueCode">Code d'un fichier personnalisé introuvable ou d'une génération impossible.</param>
    /// <param name="includeContributions">Ajoute les commandes contribuées par les autres modules.</param>
    /// <param name="edition">Édition déployée avec ce fichier (<see cref="DeployedEdition"/>), si elle est connue.</param>
    /// <param name="wds">Paramètres du scénario <see cref="UnattendScenario.WdsClient"/>.</param>
    public static AnswerFile? CreateAnswerFile(
        PlanContext context,
        UnattendScenario scenario,
        string issueCode,
        bool includeContributions,
        WimImageInfo? edition = null,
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
                    IssueOnce(context, IssueSeverity.Error, issueCode, $"Fichier de réponses personnalisé introuvable : {ShortText.Path(path, 60)}", "Unattend.CustomAnswerFile");
                    return null;
                }

                var text = context.Inputs.TryReadText(path);
                return new AnswerFile(null, path, text is null ? AnswerFileSecrets.Unverified : AnswerFileSecretScan.Find(text));
            }

            return new AnswerFile(null, path, AnswerFileSecrets.Unverified);
        }

        var client = scenario == UnattendScenario.WdsClient;
        var blobReported = false;
        var contributions = includeContributions ? context.LastEditionContributions : null;
        var request = new UnattendRequest
        {
            Scenario = scenario,
            Options = preset.Unattend,
            Domain = preset.Domain,
            Architecture = edition?.Architecture is { } architecture && architecture != ImageArchitecture.Unknown ? architecture : Architecture(context),
            Build = Build(context),
            TargetImage = edition,
            HasNameScript = true,
            Secrets = context.Secrets,
            OfflineDomainBlob = client ? null : UnattendPlanner.ReadBlob(context, out blobReported),
            Wds = wds,
            ExtraWinPECommands = contributions?.WinPECommands ?? [],
            ExtraSpecializeCommands = contributions?.SpecializeCommands ?? [],
            NetworkAdapters = client ? [] : preset.Additions.NetworkAdapters,
            ExtraFirstLogonCommands = contributions?.FirstLogonCommands ?? [],
            FirstLogonCommandsInImage = contributions?.RunsFirstLogonCommands ?? false,
        };

        try
        {
            var document = UnattendPlanner.Generate(context, request, blobReported, client ? WdsClientNotices : null);
            var secrets = AnswerFileSecretScan.Find(document.Text);
            if (!client && PresetAnswerFileHasSecrets(preset))
            {
                // Le secret peut manquer dans un aperçu (saisie différée) : le fichier final le contiendra.
                secrets |= AnswerFileSecrets.Credentials;
            }

            return new AnswerFile(document.Text, null, secrets);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            IssueOnce(context, IssueSeverity.Error, issueCode, $"Génération du fichier de réponses impossible : {ex.Message}", "Unattend");
        }

        return null;
    }

    /// <summary>Remarques du générateur sur le client WDS, déjà faites par le module (NTL-WDS-012, NTL-WDS-013).</summary>
    private static readonly string[] WdsClientNotices = [UnattendIssueCodes.WdsNotSupported, UnattendIssueCodes.WdsCredentials, UnattendIssueCodes.WdsImage];
}
