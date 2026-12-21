using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>Données et contextes communs aux tests du module Post-installation.</summary>
internal static class PostSetupTestHelpers
{
    public const string Mount = @"C:\NTLike\Mount\Install";

    public const string Scripts = Mount + @"\Windows\Setup\NTLike\Scripts";

    public const string SetupCompletePath = Mount + @"\Windows\Setup\Scripts\SetupComplete.cmd";

    /// <summary>Valeur secrète factice : ne doit apparaître que dans les fichiers sensibles.</summary>
    public const string Secret = "Pa55-Ntlike-Secret-7419";

    public static Preset NewPreset(Action<Preset>? configure = null)
    {
        var preset = new Preset { Name = "Test" };
        configure?.Invoke(preset);
        return preset;
    }

    /// <summary>Contexte de l'édition install.wim #1 ; <paramref name="info"/> renseigne l'édition (EditionId…).</summary>
    public static PlanContext Context(Preset preset, BuildRequest? request = null, WimImageInfo? info = null, IPlanInputs? inputs = null, int? build = 26200)
    {
        var context = TestContexts.Create(preset, request, inputs: inputs, build: build);
        if (info is not null)
        {
            var target = context.RequireTarget();
            context.BeginEdition(new ImageTarget
            {
                Kind = target.Kind,
                ImageFile = target.ImageFile,
                Index = target.Index,
                MountDirectory = target.MountDirectory,
                Architecture = target.Architecture,
                Build = info.Build,
                Name = target.Name,
                Info = info,
            });
        }

        return context;
    }

    public static List<PlanStep> Apply(PlanContext context) => PostSetupPlanner.Apply(context).ToList();

    public static PostSetupPreview Preview(Preset preset, BuildRequest? request = null, WimImageInfo? info = null, IPlanInputs? inputs = null, int? build = 26200) =>
        PostSetupPlanner.Preview(Context(preset, request, info, inputs, build), includeSensitiveContent: true);

    public static IReadOnlyList<string> Codes(Preset preset, BuildRequest? request = null, WimImageInfo? info = null, IPlanInputs? inputs = null, int? build = 26200) =>
        Preview(preset, request, info, inputs, build).Issues.Select(i => i.Code).ToList();

    public static string FileContent(this PostSetupPreview preview, string fileName) =>
        preview.Files.Single(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase)).Content;

    /// <summary>Partie exécutable d'un script généré (après la bibliothèque).</summary>
    public static string Body(string script)
    {
        var index = script.IndexOf("# ----- Exécution -----", StringComparison.Ordinal);
        Assert.True(index > 0, "Section d'exécution introuvable.");
        return script[index..];
    }

    public static SoftwareItem Exe(string name, string source = @"D:\Installers\setup.exe", PostSetupPhase phase = PostSetupPhase.SetupComplete) =>
        new() { Name = name, Kind = SoftwareKind.Exe, Source = source, Arguments = "/S", Phase = phase };

    public static SoftwareItem Winget(string name, string packageId, PostSetupPhase phase = PostSetupPhase.SetupComplete) =>
        new() { Name = name, Kind = SoftwareKind.Winget, PackageId = packageId, Phase = phase };

    public static PostSetupHook Hook(string label, string code, PostSetupHookStage stage = PostSetupHookStage.Final, bool secret = false, bool continueOnError = true, int order = 0) =>
        new() { Label = label, PowerShell = code, Stage = stage, ContainsSecret = secret, ContinueOnError = continueOnError, Order = order };

    /// <summary>Position d'un fragment dans le texte (échec explicite s'il est absent).</summary>
    public static int IndexOf(string text, string fragment)
    {
        var index = text.IndexOf(fragment, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Fragment introuvable : {fragment}");
        return index;
    }
}
