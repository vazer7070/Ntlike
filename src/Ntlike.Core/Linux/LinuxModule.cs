using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux;

/// <summary>
/// Module Linux : contrôle ses options et décrit ses étapes. Il ne sait pas où elles s'exécutent (racine de l'image tout de suite,
/// ou système installé au premier démarrage) : <see cref="LinuxPlanBuilder"/> en décide d'après l'image.
/// </summary>
public abstract class LinuxModule
{
    /// <summary>Propriété de <c>linux</c> que le module applique (<c>packages</c>) : début des chemins de ses problèmes.</summary>
    public abstract string Section { get; }

    /// <summary>Ce que le module fera, en quelques mots (« 3 paquets retirés ») ; vide sans réglage.</summary>
    public virtual IEnumerable<string> Describe(LinuxOptions options) => [];

    /// <summary>Libellé d'un secret de la section (<c>linux.users.accounts[0].password</c>), pour sa saisie ; null si le chemin n'est pas à lui.</summary>
    public virtual string? DescribeSecret(LinuxOptions options, string path) => null;

    /// <summary>Contrôle les options sans lire l'image ni le disque.</summary>
    public virtual void Check(LinuxCheckContext context)
    {
    }

    /// <summary>Étapes appliquées au système, dans leur ordre d'exécution.</summary>
    public virtual IEnumerable<LinuxStep> Plan(LinuxPlanContext context) => [];
}

/// <summary>Modules, dans l'ordre d'application. Une équipe remplit son module sans modifier cette liste.</summary>
public static class LinuxModules
{
    /// <summary>« 3 paquets retirés », ou rien si le nombre est nul.</summary>
    internal static IEnumerable<string> Count(int count, string singular, string plural) =>
        count == 0 ? [] : [count == 1 ? "1 " + singular : $"{count} {plural}"];

    public static IReadOnlyList<LinuxModule> All { get; } =
    [
        new LinuxPackageModule(),
        new LinuxFileModule(),
    ];
}

/// <summary>Moyens donnés à un module pour contrôler ses options.</summary>
public sealed class LinuxCheckContext(Preset preset, LinuxImageInfo? image, Action<ValidationIssue> add)
{
    public Preset Preset { get; } = preset;

    public LinuxOptions Options => Preset.Linux;

    /// <summary>Image choisie, ou null si elle est inconnue.</summary>
    public LinuxImageInfo? Image { get; } = image;

    public void Error(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Error, code, path, message, detail);

    public void Warn(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Warning, code, path, message, detail);

    public void Info(string code, string path, string message, string? detail = null) => Report(IssueSeverity.Info, code, path, message, detail);

    private void Report(IssueSeverity severity, string code, string path, string message, string? detail) =>
        add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
}
