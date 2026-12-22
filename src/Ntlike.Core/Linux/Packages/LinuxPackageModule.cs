using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets retirés et ajoutés.</summary>
public sealed partial class LinuxPackageModule : LinuxModule
{
    /// <summary>Nom de paquet deb ou rpm, avec une architecture ou une version facultatives.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+._:~=-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    public override string Section => "packages";

    public override IEnumerable<string> Describe(LinuxOptions options) =>
    [
        .. LinuxModules.Count(options.Packages.Remove.Count, "paquet retiré", "paquets retirés"),
        .. LinuxModules.Count(options.Packages.Install.Count, "paquet ajouté", "paquets ajoutés"),
    ];

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Packages;
        CheckNames(context, options.Remove, "linux.packages.remove");
        CheckNames(context, options.Install, "linux.packages.install");
        foreach (var name in options.Install.Intersect(options.Remove, StringComparer.Ordinal))
        {
            context.Warn("NTL-LPKG-102", "linux.packages.install", $"Paquet « {name} » retiré et ajouté.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Packages;
        if (options.Remove.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "packages-remove",
                Title = options.Remove.Count == 1 ? "Retrait d'un paquet" : $"Retrait de {options.Remove.Count} paquets",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Remove,
                Lines = options.Remove,
                Body = Script(context, "remove"),
                Arguments = options.Remove,
            };
        }

        if (options.Install.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "packages-install",
                Title = options.Install.Count == 1 ? "Ajout d'un paquet" : $"Ajout de {options.Install.Count} paquets",
                Phase = PlanPhase.EnableFeatures,
                Stage = LinuxStage.Install,
                Lines = options.Install,
                Body = Script(context, "install"),
                Arguments = options.Install,
                NeedsNetwork = true,
            };
        }
    }

    /// <summary>Appel de la fonction de la famille, définie dans <c>Templates/Linux/common/packages.sh</c>.</summary>
    private static string Script(LinuxPlanContext context, string verb) => context.Image.Family switch
    {
        LinuxFamily.RedHat => $"ntl_dnf_{verb} \"$@\"",
        _ => $"ntl_apt_{verb} \"$@\"",
    };

    private static void CheckNames(LinuxCheckContext context, List<string> names, string path)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (!PackageName().IsMatch(names[i] ?? string.Empty))
            {
                context.Error("NTL-LPKG-101", PresetPath.Index(path, i), $"Nom de paquet « {names[i]} » impossible.");
            }
        }
    }
}
