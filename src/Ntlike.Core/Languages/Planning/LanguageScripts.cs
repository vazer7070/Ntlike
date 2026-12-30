using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Languages.Planning;

/// <summary>
/// Scripts Windows PowerShell 5.1 des langues (<c>Templates/Languages</c>) : ils montent les ISO le temps d'un ajout, cherchent les
/// fichiers à leur nom et lancent DISM, dont ils traduisent chaque résultat en ligne du rapport.
/// </summary>
internal static class LanguageScripts
{
    /// <summary>Langue passée à un script.</summary>
    public static PsObject Language(string tag, int? build) => new(
        ("Tag", tag),
        ("Name", $"{LanguageCatalog.NameOf(tag)} ({tag})"),
        ("IsPackage", LanguageCatalog.Find(tag)?.IsPackage(build) ?? true));

    /// <summary>Composant d'une langue passé à un script.</summary>
    public static PsObject Feature(LanguageCapability capability) => new(
        ("Identity", capability.Identity),
        ("Package", capability.PackageName),
        ("Name", $"{(capability.Feature == LanguageFeature.Fonts ? capability.Tag : LanguageCatalog.NameOf(capability.Tag))} : {LanguageCapability.LabelOf(capability.Feature)}"));

    /// <summary>Fonctionnalité à la demande passée à un script.</summary>
    public static PsObject Capability(string identity) => new(("Identity", identity), ("Name", NameOf(identity)));

    /// <summary>Nom dans le rapport, qui ne montre que lui. Un outil d'administration à distance porte le nom de ce qu'il administre : sa catégorie le précède.</summary>
    private static string NameOf(string identity) => FeatureOnDemandCatalog.Find(identity) switch
    {
        null => identity,
        { Category: FeatureOnDemandCatalog.RemoteAdministration } tool => $"{tool.Category} : {tool.Label}",
        var feature => feature.Label,
    };

    /// <summary>Action sur l'image courante.</summary>
    /// <param name="context">Plan en cours, avec sa cible.</param>
    /// <param name="template">Modèle de <c>Templates/Languages</c>.</param>
    /// <param name="description">Description de l'action.</param>
    /// <param name="sources">Dossiers et ISO.</param>
    /// <param name="variables">Autres variables du modèle.</param>
    public static PowerShellAction Create(PlanContext context, string template, string description, IReadOnlyList<string> sources, params (string Name, object? Value)[] variables)
    {
        var target = context.RequireTarget();
        var architecture = PlanningSupport.KnownArchitecture(context) is var known && known != ImageArchitecture.Unknown ? known : target.Architecture;
        (string Name, object? Value)[] all =
        [
            ("NtlImage", target.MountDirectory),
            ("NtlDism", context.Tools.DismPath),
            ("NtlDismOptions", $"/English {CommandLine.Option("LogPath", context.Layout.DismLogFile)} {CommandLine.Option("ScratchDir", context.Layout.ScratchDirectory)}"),
            ("NtlStaging", WinPath.Combine(context.Layout.TempDirectory, "Langues")),
            ("NtlArchitecture", architecture switch { ImageArchitecture.X86 => "x86", ImageArchitecture.Arm64 => "arm64", _ => "x64" }),
            ("NtlCabArchitecture", architecture switch { ImageArchitecture.X86 => "x86", ImageArchitecture.Arm64 => "arm64", _ => "amd64" }),
            ("NtlSources", sources),
            .. variables,
        ];
        var builder = new StringBuilder("$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n");
        foreach (var (name, value) in all)
        {
            builder.Append('$').Append(name).Append(" = ").Append(MediaScripts.Value(value)).Append('\n');
        }

        builder.Append('\n').Append(MediaScripts.Template("Common.ps1")).Append('\n').Append(Read("Common.ps1")).Append('\n').Append(Read(template));
        return new PowerShellAction(MediaScripts.ToCrLf(builder.ToString())) { Description = description, OutputKind = ProcessOutputKind.Dism };
    }

    private static string Read(string template) => EmbeddedTemplates.ReadText("Languages/" + template).ReplaceLineEndings("\n").TrimEnd() + "\n";
}
