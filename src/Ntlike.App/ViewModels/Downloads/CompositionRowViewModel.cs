using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Compose;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Downloads;

/// <summary>Composition gardée : son image, ce que l'éditeur a publié depuis, et ce que demande sa mise à jour.</summary>
public sealed partial class CompositionRowViewModel(KeptComposition kept) : ObservableObject
{
    /// <summary>Lecture des publications en cours.</summary>
    [ObservableProperty]
    private bool _isLooking;

    /// <summary>Dernière lecture ; null = pas encore faite.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(News), nameof(NewsDetail), nameof(Needs), nameof(NeedsDetail), nameof(IsCurrent), nameof(ActionText), nameof(IsUpdate), nameof(Error), nameof(ErrorDetail), nameof(Warning), nameof(WarningDetail))]
    private CompositionLook? _look;

    /// <summary>Raison de l'échec de la dernière demande.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(ErrorDetail))]
    private (string Message, string? Detail)? _failure = kept.State.Error is { } error ? (error, null) : null;

    public KeptComposition Kept { get; } = kept;

    public Composition Composition => Kept.Composition;

    public string Title => Composition.Name;

    public string Details => CompositionText.Image(Kept);

    /// <summary>Une image est gardée.</summary>
    public bool HasImage => Kept.State.Path is not null;

    /// <summary>Ce que l'éditeur a publié depuis l'image.</summary>
    public string? News => HasImage && Look is { IsNeeded: true, Reasons.Count: > 0 } look ? string.Join(" · ", look.Reasons) : null;

    public string? NewsDetail => News is null ? null : string.Join('\n', Look!.Reasons);

    /// <summary>Taille, place et durée.</summary>
    public string? Needs => Look is { IsNeeded: true, HasErrors: false } look ? CompositionText.Needs(look) : null;

    public string? NeedsDetail => Needs is null ? null : CompositionText.Files(Look!);

    /// <summary>Rien de nouveau à la dernière lecture.</summary>
    public bool IsCurrent => HasImage && Look is { IsNeeded: false, HasErrors: false };

    public string ActionText =>
        Kept.State.Pending is not null || Look is { Resumes: true } ? "Reprendre"
        : !HasImage ? "Construire"
        : IsCurrent ? "Refaire"
        : "Mettre à jour";

    /// <summary>La demande a un effet connu ou probable : le bouton est mis en avant.</summary>
    public bool IsUpdate => !IsCurrent;

    public string? Error => Issue(IssueSeverity.Error)?.Message ?? Failure?.Message;

    public string? ErrorDetail => Issue(IssueSeverity.Error) is { } issue ? issue.Detail ?? issue.Message : Failure is { } failure ? failure.Detail ?? failure.Message : null;

    /// <summary>
    /// Premier avertissement de la lecture, si rien n'est en erreur ; sans lui, le premier de ceux que l'image gardée porte depuis sa
    /// construction (étape facultative en échec) : publiée avec eux, elle ne les montrait nulle part sur la page.
    /// </summary>
    public string? Warning => Error is null ? Issue(IssueSeverity.Warning)?.Message ?? Kept.State.Warnings.FirstOrDefault() : null;

    public string? WarningDetail => Error is null
        ? string.Join('\n', (Look?.Issues ?? []).Where(i => i.Severity == IssueSeverity.Warning).Select(i => i.Detail is null ? i.Message : i.Message + "\n" + i.Detail).Concat(Kept.State.Warnings)) is { Length: > 0 } text ? text : null
        : null;

    private ValidationIssue? Issue(IssueSeverity severity) => Look?.Issues.FirstOrDefault(i => i.Severity == severity);
}
