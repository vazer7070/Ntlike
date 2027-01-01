using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Import;

/// <summary>Réglages d'un fichier de réponses, prêts pour un preset.</summary>
public sealed class AnswerFileImport
{
    internal AnswerFileImport(
        UnattendScenario scenario,
        UnattendOptions options,
        DomainJoinOptions? domain,
        WdsOptions? wds,
        MediaOptions? media,
        IReadOnlyList<AnswerFileDifference> differences,
        IReadOnlyList<ValidationIssue> issues)
    {
        Scenario = scenario;
        Options = options;
        Domain = domain;
        Wds = wds;
        Media = media;
        Differences = differences;
        Issues = issues;
    }

    /// <summary>Usage du fichier, d'après ses passes : support d'installation, image, sysprep ou client WDS.</summary>
    public UnattendScenario Scenario { get; }

    /// <summary>
    /// Section <c>unattend</c> : un champ pour ce que NTLike sait régler, un fragment par composant (<c>fragments</c>) pour le reste.
    /// </summary>
    public UnattendOptions Options { get; }

    /// <summary>Section <c>domain</c>, ou null si le fichier ne joint ni domaine ni groupe de travail.</summary>
    public DomainJoinOptions? Domain { get; }

    /// <summary>Compte et image du client WDS, ou null si le fichier n'est pas le sien.</summary>
    public WdsOptions? Wds { get; }

    /// <summary>Édition du support que la règle du disque de NTLike lisait, ou null.</summary>
    public MediaOptions? Media { get; }

    /// <summary>Ce que le fichier écrit par NTLike avec ces réglages ferait autrement ; vide = équivalent.</summary>
    public IReadOnlyList<AnswerFileDifference> Differences { get; }

    /// <summary>Remarques (codes <c>NTL-IMP-*</c>).</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>Réglages que le fichier donne, même à la valeur d'un preset neuf (voir <see cref="PresetImport.Given"/>).</summary>
    public IReadOnlyCollection<string> Given { get; internal init; } = [];

    /// <summary>Pose les réglages dans <paramref name="preset"/> ; une section dont le fichier ne parle pas reste inchangée.</summary>
    public void ApplyTo(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Options.RemoveExisting = preset.Unattend.RemoveExisting;
        preset.Unattend = Options;
        if (Domain is not null)
        {
            preset.Domain = Domain;
        }

        if (Wds is { } wds)
        {
            var target = preset.Deployment.Wds;
            target.Enabled = true;
            target.ConfigureClientUnattend = true;
            target.ClientDomain = wds.ClientDomain;
            target.ClientUsername = wds.ClientUsername;
            target.ClientPassword = wds.ClientPassword;
            target.InstallImageName = wds.InstallImageName ?? target.InstallImageName;
            target.ImageGroup = wds.ImageGroup;
        }

        if (Media?.EditionConfig is { } edition)
        {
            preset.Media.EditionConfig = edition;
        }
    }
}

/// <summary>Réglages de la lecture d'un fichier de réponses.</summary>
public sealed class AnswerFileImportOptions
{
    /// <summary>Forme donnée aux mots de passe lus (en clair par défaut) ; l'application les protège.</summary>
    public Func<string, SecretValue> Secret { get; init; } = SecretValue.FromPlain;
}
