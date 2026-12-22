using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Domain;

/// <summary>État de la lecture du blob de jonction hors ligne pendant la planification.</summary>
internal enum DomainBlobState
{
    /// <summary>Aucun fichier indiqué dans le preset.</summary>
    NotConfigured,

    /// <summary>Les entrées ne sont pas lisibles pendant la planification (<see cref="IPlanInputs.IsAvailable"/> faux).</summary>
    Unchecked,

    /// <summary>Fichier absent.</summary>
    NotFound,

    /// <summary>Fichier illisible ou contenu invalide.</summary>
    Invalid,

    /// <summary>Blob lu et valide.</summary>
    Valid,
}

/// <summary>Blob de jonction lu par <see cref="DomainBlobInput"/>.</summary>
/// <param name="State">Résultat de la lecture.</param>
/// <param name="Path">Chemin du fichier après remplacement des jetons, ou null si aucun fichier n'est indiqué.</param>
/// <param name="Content">Contenu décodé (base64 normalisé et encodage d'origine) si <paramref name="State"/> vaut <see cref="DomainBlobState.Valid"/>.</param>
internal sealed record DomainBlobRead(DomainBlobState State, string? Path, OfflineBlobContent? Content)
{
    /// <summary>Blob base64 normalisé, ou null.</summary>
    public string? Blob => State == DomainBlobState.Valid ? Content?.Blob : null;

    /// <summary>N'affiche jamais le contenu du blob (secret machine).</summary>
    public override string ToString() => $"{State} ({Path ?? "aucun fichier"})";
}

/// <summary>
/// Lecture du blob djoin indiqué par <see cref="DomainJoinOptions.OfflineBlobFile"/> au travers de
/// <see cref="PlanContext.Inputs"/>, partagée par <see cref="DomainPlanner"/> et <see cref="UnattendPlanner"/>. Les problèmes
/// sont ajoutés au contexte une seule fois, quel que soit le nombre d'appels.
/// </summary>
internal static class DomainBlobInput
{
    /// <summary>Blob à insérer dans le fichier de réponses, mais fichiers d'entrée inaccessibles pendant la planification.</summary>
    public static ValidationIssue Unavailable(DomainBlobRead blob) => new(
        IssueSeverity.Error,
        DomainIssueCodes.BlobInputsUnavailable,
        "Le blob de jonction ne peut pas être lu : il n'est pas inséré dans le fichier de réponses.")
    {
        Path = "domain.offlineBlobFile",
        Detail = $"Fichier : {blob.Path}. Planifiez avec accès à ce fichier ou choisissez la jonction par djoin sur l'image montée.",
    };

    public static DomainBlobRead Read(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configured = context.Preset.Domain.OfflineBlobFile?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            // Signalé par DomainJoinValidator (NTL-DOM-007).
            return new DomainBlobRead(DomainBlobState.NotConfigured, null, null);
        }

        var path = context.ExpandTokens(configured);
        if (!context.Inputs.IsAvailable)
        {
            return new DomainBlobRead(DomainBlobState.Unchecked, path, null);
        }

        if (!context.Inputs.FileExists(path))
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Error,
                DomainIssueCodes.BlobFileNotFound,
                $"Fichier de jonction introuvable : {ShortText.Path(path, 70)}",
                "domain.offlineBlobFile");
            return new DomainBlobRead(DomainBlobState.NotFound, path, null);
        }

        if (context.Inputs.GetFileSize(path) is > OfflineDomainBlob.MaxFileSizeBytes)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Error,
                DomainIssueCodes.BlobInvalid,
                $"Fichier de jonction trop volumineux : {ShortText.Path(path, 70)}",
                "domain.offlineBlobFile");
            return new DomainBlobRead(DomainBlobState.Invalid, path, null);
        }

        var bytes = context.Inputs.TryReadBytes(path);
        if (bytes is null)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Error,
                DomainIssueCodes.BlobUnreadable,
                $"Fichier de jonction illisible : {ShortText.Path(path, 70)}",
                "domain.offlineBlobFile");
            return new DomainBlobRead(DomainBlobState.Invalid, path, null);
        }

        var content = OfflineDomainBlob.Read(bytes);
        if (!content.IsValid)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Error,
                DomainIssueCodes.BlobInvalid,
                $"Fichier de jonction {ShortText.Cut(WinPath.GetFileName(path), 30)} invalide : {content.Error}.",
                "domain.offlineBlobFile");
            return new DomainBlobRead(DomainBlobState.Invalid, path, content);
        }

        return new DomainBlobRead(DomainBlobState.Valid, path, content);
    }
}
