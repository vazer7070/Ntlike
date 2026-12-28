using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux;

/// <summary>
/// Module Linux : contrôle ses options et décrit ses étapes. Il ne sait pas où elles s'exécutent (racine de l'image tout de suite,
/// ou système installé) : <see cref="LinuxPlanBuilder"/> en décide d'après l'image.
/// </summary>
public abstract class LinuxModule
{
    /// <summary>Propriété de <c>linux</c> que le module applique (<c>packages</c>) : début des chemins de ses problèmes.</summary>
    public abstract string Section { get; }

    /// <summary>Ce que le module fera, en quelques mots (« 3 paquets retirés ») ; vide sans réglage.</summary>
    public virtual IEnumerable<string> Describe(LinuxOptions options) => [];

    /// <summary>Libellé d'un secret de la section (<c>linux.identity.accounts[0].password</c>), pour sa saisie ; null si le chemin n'est pas à lui.</summary>
    public virtual string? DescribeSecret(LinuxOptions options, string path) => null;

    /// <summary>Contrôle les options sans lire l'image ni le disque.</summary>
    public virtual void Check(LinuxCheckContext context)
    {
    }

    /// <summary>
    /// Étapes appliquées au système <see cref="LinuxPlanContext.Target"/> ; appelé une fois par système. L'ordre vient de
    /// <see cref="LinuxStep.Stage"/>.
    /// </summary>
    public virtual IEnumerable<LinuxStep> Plan(LinuxPlanContext context) => [];

    /// <summary>Ajoute au support ses fichiers, ses entrées de menu et ses paramètres du noyau ; appelé une fois, avant <see cref="Plan"/>.</summary>
    public virtual void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
    }
}

/// <summary>Moyens donnés à un module pour contrôler ses options.</summary>
public sealed class LinuxCheckContext(Preset preset, LinuxImageInfo? image, Action<ValidationIssue> add)
{
    public Preset Preset { get; } = preset;

    public LinuxOptions Options => Preset.Linux;

    /// <summary>Image choisie, ou null si elle est inconnue.</summary>
    public LinuxImageInfo? Image { get; } = image;

    /// <summary>Paquets de ses dépôts, s'ils ont été lus.</summary>
    public LinuxPackageIndex? Packages { get; init; }

    /// <summary>Famille de l'image, ou null si elle est inconnue.</summary>
    public LinuxFamily? Family => Image?.Family is { } family and not LinuxFamily.Unknown ? family : null;

    public void Error(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Error, code, path, message, detail);

    public void Warn(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Warning, code, path, message, detail);

    public void Info(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Info, code, path, message, detail);

    /// <summary>Signale un problème déjà formé.</summary>
    internal void Report(ValidationIssue issue) => add(issue);

    private void Report(IssueSeverity severity, string code, string path, string message, string? detail) =>
        add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
}
