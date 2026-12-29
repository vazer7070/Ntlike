using System.Globalization;
using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Languages.Planning;

/// <summary>
/// Une édition par langue (<see cref="LanguageLayout.ImagePerLanguage"/>) : la demande est élargie avant le plan, chaque copie devenant une
/// édition comme les autres, que tous les modules traitent.
/// </summary>
internal static class LanguageEditions
{
    /// <summary>Copie d'une édition.</summary>
    /// <param name="Source">Index d'origine.</param>
    /// <param name="Index">Index de la copie.</param>
    /// <param name="Name">Nom, avec sa langue.</param>
    public sealed record Copy(int Source, int Index, string Name);

    /// <summary>Demande, preset et langues des éditions ; les mêmes objets si le preset n'en demande pas une par langue.</summary>
    public static (Preset Preset, BuildRequest Request, IReadOnlyDictionary<int, string> Languages) Expand(Preset preset, BuildRequest request, List<ValidationIssue> issues)
    {
        var none = new Dictionary<int, string>();
        if (preset.Languages is not { Layout: LanguageLayout.ImagePerLanguage } options)
        {
            return (preset, request, none);
        }

        var editions = PlanBuilder.ResolveEditions(request);
        if (request.ExistingMountDirectory is not null || editions.Any(e => e.Info is not { Languages.Count: > 0 })
            || !request.KnownImages.Select(i => i.Index).Distinct().Order().SequenceEqual(Enumerable.Range(1, request.KnownImages.Count)))
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.LayoutUnknownEditions, "Une édition par langue : impossible ici, toutes les langues vont dans chaque édition.")
            {
                Path = "languages.layout",
                Detail = request.ExistingMountDirectory is not null ? "L'image est déjà montée : NTLike ne peut pas la dupliquer." : "Les éditions et les langues de la source n'ont pas été lues.",
            });
            return (preset, request, none);
        }

        var languages = new Dictionary<int, string>();
        var images = request.KnownImages.Select(i => i).ToList();
        var renames = new List<EditionRename>(preset.Output.Renames);
        var indexes = editions.Select(e => e.Index).ToList();
        var next = images.Max(i => i.Index) + 1;
        foreach (var (index, info) in editions)
        {
            var wanted = LanguageRequest.Of(options, info!.Languages, info.Build, info.IsServer).Final;
            if (wanted.Count < 2)
            {
                continue;
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                var own = i == 0 ? index : next++;
                languages[own] = wanted[i];
                var rename = renames.Find(r => r is not null && r.Index == index && !string.IsNullOrWhiteSpace(r.Name));
                var image = With(info, own, NameOf(info, wanted[i]), wanted[i]);
                if (i == 0)
                {
                    images[images.FindIndex(x => x.Index == index)] = image;
                }
                else
                {
                    images.Add(image);
                    indexes.Add(own);
                }

                if (rename is null)
                {
                    renames.Add(new EditionRename { Index = own, Name = image.Name, Description = image.Name });
                }
                else if (i > 0)
                {
                    renames.Add(new EditionRename { Index = own, Name = $"{rename.Name} ({wanted[i]})", Description = rename.Description });
                }
            }
        }

        if (languages.Count == 0)
        {
            return (preset, request, none);
        }

        var copy = PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
        copy.Output.Renames = renames;
        issues.Add(new ValidationIssue(IssueSeverity.Info, LanguageIssueCodes.LayoutEditions, $"Une édition par langue : {indexes.Count.ToString(CultureInfo.InvariantCulture)} éditions dans install.wim.")
        {
            Path = "languages.layout",
            Detail = string.Join('\n', languages.OrderBy(l => l.Key).Select(l => $"{l.Key.ToString(CultureInfo.InvariantCulture)} : {images.Find(i => i.Index == l.Key)!.Name}")),
        });
        return (copy, With(request, indexes, images), languages);
    }

    /// <summary>Étape qui duplique les éditions dans install.wim, avant leur traitement ; vide si rien n'est à dupliquer.</summary>
    /// <remarks>Les données communes ne sont écrites qu'une fois : un fichier WIM garde un seul exemplaire de chaque fichier.</remarks>
    public static IEnumerable<PlanStep> Duplicate(PlanContext context)
    {
        if (context.EditionLanguages.Count == 0)
        {
            yield break;
        }

        var working = ImagePlanner.WorkingInstallImage(context);
        var temporary = WinPath.Combine(context.Layout.TempDirectory, "global", "install-langues.wim");
        var known = context.Request.KnownImages.OrderBy(i => i.Index).ToList();
        yield return new PlanStep
        {
            Id = context.StepId("install.languages"),
            Title = "Une édition par langue : copie des éditions",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(temporary, DiskSpaceNeed.Media)],
            Actions =
            [
                new DeletePathAction(temporary) { Recurse = false },
                new CreateDirectoryAction(WinPath.GetDirectoryName(temporary)!),
                .. known.Select(image => DismCommand.Create(
                    context,
                    DismArgs.ExportImage(working, SourceOf(context, image), temporary, destinationName: context.EditionLanguages.ContainsKey(image.Index) ? image.Name : null),
                    $"Édition {image.Index.ToString(CultureInfo.InvariantCulture)} : {image.Name}")),
                ImagePlanner.MoveFile(context, temporary, working),
            ],
            Finally = [new DeletePathAction(temporary) { Recurse = false }],
        };
    }

    /// <summary>Index d'origine d'une édition : lui-même, sauf pour une copie.</summary>
    private static int SourceOf(PlanContext context, WimImageInfo image) => image.CopyOf ?? image.Index;

    private static string NameOf(WimImageInfo info, string language) => $"{(string.IsNullOrWhiteSpace(info.Name) ? "Windows" : info.Name)} ({language})";

    private static WimImageInfo With(WimImageInfo info, int index, string name, string language) => new()
    {
        Index = index,
        CopyOf = index == info.Index ? null : info.Index,
        Name = name,
        Description = info.Description,
        SizeBytes = info.SizeBytes,
        Architecture = info.Architecture,
        Version = info.Version,
        Build = info.Build,
        ServicePackBuild = info.ServicePackBuild,
        ServicePackLevel = info.ServicePackLevel,
        EditionId = info.EditionId,
        InstallationType = info.InstallationType,
        ProductType = info.ProductType,
        ProductSuite = info.ProductSuite,
        SystemRoot = info.SystemRoot,
        Hal = info.Hal,
        Languages = [.. info.Languages],
        DefaultLanguage = language,
        Created = info.Created,
        Modified = info.Modified,
        HasDetails = info.HasDetails,
    };

    private static BuildRequest With(BuildRequest request, List<int> indexes, List<WimImageInfo> images) => new()
    {
        SourcePath = request.SourcePath,
        SourceKind = request.SourceKind,
        Indexes = indexes,
        WorkspaceRoot = request.WorkspaceRoot,
        CopySourceToWorkspace = request.CopySourceToWorkspace,
        KnownImages = images,
        LinuxImage = request.LinuxImage,
        LinuxPackages = request.LinuxPackages,
        IsoOutputPath = request.IsoOutputPath,
        PresetDirectory = request.PresetDirectory,
        PresetFile = request.PresetFile,
        BuildsOnWindows = request.BuildsOnWindows,
        Timestamp = request.Timestamp,
        BuildId = request.BuildId,
        ServiceWinREPerEdition = request.ServiceWinREPerEdition,
    };
}
