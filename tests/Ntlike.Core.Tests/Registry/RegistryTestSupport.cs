using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Registry;

/// <summary>Contextes et aides propres aux tests du module Registre et fichiers.</summary>
internal static class RegistryTestSupport
{
    /// <summary>Racine de montage d'install.wim dans les contextes de test.</summary>
    public const string Mount = @"C:\NTLike\Mount\Install";

    /// <summary>Informations d'édition (EditionId et type d'installation donnés).</summary>
    public static WimImageInfo Edition(string? editionId, string? installationType = "Client", int build = 26200)
    {
        var info = TestContexts.Windows11Pro(index: 1, build: build);
        info.EditionId = editionId;
        info.InstallationType = installationType;
        info.Name = editionId ?? "Windows";
        return info;
    }

    /// <summary>
    /// Contexte install.wim #1 (build 26200 par défaut, ISO sauf <paramref name="request"/>), avec les informations
    /// d'édition si fournies.
    /// </summary>
    public static PlanContext Install(Preset preset, WimImageInfo? info = null, int? build = 26200, IPlanInputs? inputs = null, BuildRequest? request = null)
    {
        var context = TestContexts.Create(preset, request, build: build, inputs: inputs);
        if (info is not null)
        {
            context.Target = WithInfo(context.RequireTarget(), info);
        }

        return context;
    }

    /// <summary>Copie de la cible avec des informations d'édition.</summary>
    public static ImageTarget WithInfo(ImageTarget target, WimImageInfo info) => new()
    {
        Kind = target.Kind,
        ImageFile = target.ImageFile,
        Index = target.Index,
        MountDirectory = target.MountDirectory,
        Name = target.Name,
        Architecture = target.Architecture,
        Build = target.Build,
        Info = info,
        AlreadyMounted = target.AlreadyMounted,
    };

    /// <summary>Preset dont seuls les réglages de registre sont renseignés.</summary>
    public static Preset WithTweaks(params string[] ids) => new()
    {
        Name = "Test",
        Registry = new RegistryOptions { Tweaks = ids.ToList() },
    };

    public static IReadOnlyList<ValidationIssue> WithCode(this PlanContext context, string code) =>
        context.Issues.Where(i => i.Code == code).ToList();

    public static bool HasCode(this PlanContext context, string code) => context.Issues.Any(i => i.Code == code);

    /// <summary>Aucun problème de gravité Erreur.</summary>
    public static void AssertNoErrors(PlanContext context)
    {
        var errors = context.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Erreurs inattendues : " + string.Join(" | ", errors.Select(e => $"{e.Code} {e.Message}")));
    }
}
