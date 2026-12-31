using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Conversion;

public static partial class ConversionPlanner
{
    /// <summary>Fichier le plus gros d'une clé FAT32, en Mo.</summary>
    private const int Fat32Mb = 4095;

    private static IEnumerable<ValidationIssue> Check(Job job, IPlanInputs inputs)
    {
        var request = job.Request;
        if (request.Sources.Count == 0 || (request.Editions.Count == 0 && job.Editions.Count == 0))
        {
            yield return Error(ConversionIssues.NothingToDo, "Aucune édition à écrire.");
            yield break;
        }

        foreach (var missing in request.Editions.Where(e => e.Source < 0 || e.Source >= request.Sources.Count || request.Sources[e.Source].Images.All(i => i.Info.Index != e.Index)))
        {
            var where = missing.Source >= 0 && missing.Source < request.Sources.Count ? request.Sources[missing.Source].Name : "les sources";
            yield return Error(ConversionIssues.MissingEdition, $"Aucune édition {Number(missing.Index)} dans {where}.");
        }

        if (job.Editions.Count == 0)
        {
            yield break;
        }

        foreach (var issue in CheckDestination(job, inputs).Concat(CheckTexts(job)))
        {
            yield return issue;
        }

        if (job.HasMedia && ChooseMedia(request) is null)
        {
            yield return Error(ConversionIssues.MediaRequired, "Un dossier ou un ISO demande un support complet parmi les sources.") with { Detail = "Une image seule n'a ni boot.wim ni programme d'installation." };
        }

        foreach (var source in job.Editions.Select(e => request.Sources[e.Edition.Source]).Distinct().Where(s => s.Format == InstallImageFormat.Swm && PatternOf(s) is { } pattern && !Fits(s, pattern)))
        {
            yield return Error(ConversionIssues.PartNames, $"Les parties de {source.Name} doivent commencer par le même nom.") with { Detail = string.Join(", ", source.Parts.Select(p => WinPath.GetFileName(WinPath.Normalize(p)))) };
        }

        if (job.Format == InstallImageFormat.Swm && request.Result != ConversionResult.VirtualDisk)
        {
            if (request.PartSizeMb is < 50 or > 1024 * 1024)
            {
                yield return Error(ConversionIssues.InvalidSize, "La taille d'une partie va de 50 Mo à 1 To.");
            }
            else if (request.PartSizeMb > Fat32Mb)
            {
                yield return Warning(ConversionIssues.Fat32, "Des parties de plus de 4095 Mo ne tiennent pas sur une clé FAT32.");
            }
        }

        if (request.Result == ConversionResult.VirtualDisk)
        {
            var maximum = WinPath.GetExtension(job.Destination).Equals(".vhd", StringComparison.OrdinalIgnoreCase) ? VirtualDiskPlanner.MaximumVhdSizeGb : VirtualDiskPlanner.MaximumSizeGb;
            if (request.DiskSizeGb < 20 || request.DiskSizeGb > maximum)
            {
                yield return Error(ConversionIssues.InvalidSize, $"La taille du disque va de 20 à {Number(maximum)} Go.");
            }

            if (job.Editions.Count > 1)
            {
                yield return Error(ConversionIssues.NothingToDo, "Un disque virtuel reçoit une seule édition.");
            }
            else if (job.Only.Kind == ConversionSourceKind.VirtualDisk)
            {
                yield return Error(ConversionIssues.NothingToDo, "La source est déjà un disque virtuel.");
            }

            yield break;
        }

        if (job.Format == InstallImageFormat.Esd && !job.CanCopy)
        {
            yield return new ValidationIssue(IssueSeverity.Info, ConversionIssues.SlowCompression, "La compression ESD est la plus lente, et tout y est recompressé.");
        }

        foreach (var group in job.Editions.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            yield return Warning(ConversionIssues.SameName, $"{Number(group.Count())} éditions s'appellent {ShortText.Quote(group.Key, 60)}.") with { Detail = "Les outils qui choisissent par nom prendront la première." };
        }

        foreach (var edition in job.Editions.Where(e => e.IsRenamed))
        {
            yield return new ValidationIssue(IssueSeverity.Info, ConversionIssues.Renamed, $"Édition {Number(edition.Index)} : {ShortText.Quote(edition.ShownName, 80)}.");
        }

        if (job.HasMedia)
        {
            foreach (var issue in CheckSetup(job))
            {
                yield return issue;
            }
        }
    }

    private static bool Fits(ConversionSource source, string pattern)
    {
        var stem = WinPath.GetFileName(pattern)[..^"*.swm".Length];
        return source.Parts.All(p => WinPath.GetFileName(WinPath.Normalize(p)).StartsWith(stem, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<ValidationIssue> CheckDestination(Job job, IPlanInputs inputs)
    {
        var request = job.Request;
        var path = job.Destination;
        if (path.Length == 0 || !WinPath.IsRooted(path) || WinPath.GetFileName(path).Length == 0 || VirtualDiskPlanner.FindPathProblem(path) is not null)
        {
            yield return Error(ConversionIssues.InvalidDestination, path.Length == 0 ? "Aucun résultat choisi." : "Chemin du résultat inutilisable : " + ShortText.Path(path, 80));
            yield break;
        }

        var expected = request.Result switch
        {
            ConversionResult.Image => ConversionNames.ExtensionOf(job.Format),
            ConversionResult.Iso => ".iso",
            ConversionResult.VirtualDisk => ".vhdx",
            _ => null,
        };
        var extension = WinPath.GetExtension(path);
        if (expected is not null && !extension.Equals(expected, StringComparison.OrdinalIgnoreCase) && !(expected == ".vhdx" && extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase)))
        {
            yield return Error(ConversionIssues.InvalidDestination, $"Le résultat doit finir par {expected}.");
            yield break;
        }

        var comparison = WinPath.ComparisonPath(path);
        foreach (var source in request.Sources)
        {
            var origin = WinPath.ComparisonPath(WinPath.Normalize(source.Path));
            var same = WinPath.EqualsPath(origin, comparison);
            if (same && source.Kind is (ConversionSourceKind.Iso or ConversionSourceKind.VirtualDisk))
            {
                yield return Error(ConversionIssues.DestinationConflict, "Le résultat remplacerait sa source : choisissez un autre nom.");
            }
            else if (!same && job.IsFolder && (WinPath.IsUnder(origin, comparison) || WinPath.IsUnder(comparison, origin)))
            {
                yield return Error(ConversionIssues.DestinationConflict, "Le dossier du résultat et celui d'une source se contiennent.");
            }
            else if (!same && request.Result == ConversionResult.Image && source.Kind == ConversionSourceKind.Image && source.Parts.Skip(1).Any(p => WinPath.EqualsPath(WinPath.ComparisonPath(WinPath.Normalize(p)), comparison)))
            {
                yield return Error(ConversionIssues.DestinationConflict, "Le résultat remplacerait une partie de sa source.");
            }
        }

        if (job.InPlace && request.Sources.Any(s => s.IsMedia) && ChooseMedia(request) is { } media && !WinPath.EqualsPath(WinPath.ComparisonPath(request.Sources[media].Path), comparison))
        {
            yield return Error(ConversionIssues.DestinationConflict, "Le résultat garderait boot.wim d'une autre source : choisissez un autre dossier.");
        }

        if (!inputs.IsAvailable || request.Overwrite)
        {
            yield break;
        }

        if (inputs.FileExists(path) || (job.IsFolder && inputs.EnumerateFiles(path, "*", recurse: false).Count > 0) || (job.IsFolder && inputs.DirectoryExists(WinPath.Combine(path, "sources"))))
        {
            yield return Error(ConversionIssues.DestinationExists, "Ce résultat existe déjà : " + ShortText.Path(path, 80));
        }
        else if (FindForeignParts(request, inputs) is [var part, ..])
        {
            yield return Error(ConversionIssues.DestinationExists, "Une partie d'une autre image porte ce nom : " + ShortText.Path(part, 70));
        }
    }

    private static IEnumerable<ValidationIssue> CheckTexts(Job job)
    {
        foreach (var edition in job.Editions)
        {
            if (edition.Changes.Any(c => c is not null && !IsXmlText(c)))
            {
                yield return Error(ConversionIssues.InvalidText, $"Édition {Number(edition.Index)} : caractère interdit dans son nom ou sa description.");
            }
        }

        static bool IsXmlText(string text)
        {
            try
            {
                XmlConvert.VerifyXmlChars(text);
                return !text.Any(c => c is '\r' or '\n' or '\t');
            }
            catch (XmlException)
            {
                return false;
            }
        }
    }

    /// <summary>Ce que le programme d'installation du résultat fera de ses éditions.</summary>
    private static IEnumerable<ValidationIssue> CheckSetup(Job job)
    {
        if (ChooseMedia(job.Request) is not { } number)
        {
            yield break;
        }

        var media = job.Request.Sources[number];
        if (media.Setup is { } setup)
        {
            // Setup 32 bits installe aussi du 64 bits ; l'inverse n'existe pas (Windows Setup Supported Platforms and Cross-Platform Deployments).
            var refused = job.Editions.Where(e => e.Image.Info.Architecture is not ImageArchitecture.Unknown && setup.Architecture != ImageArchitecture.Unknown && e.Image.Info.Architecture != setup.Architecture
                && !(setup.Architecture == ImageArchitecture.X86 && e.Image.Info.Architecture == ImageArchitecture.Amd64)).ToList();
            if (refused.Count > 0)
            {
                yield return Warning(ConversionIssues.SetupArchitecture, $"Le programme d'installation {Name(setup.Architecture)} n'installera pas : {Join(refused)}.") with
                {
                    Detail = "Ces éditions restent dans l'image, pour DISM, WDS ou FOG.",
                };
            }

            // Dans l'ISO de 25H2, DISM dit 26200 de l'image d'installation et 26100 de boot.wim.
            var newer = job.Editions.Where(e => setup.Build is not null && Generation(e.Image.Info.Build) > Generation(setup.Build)).ToList();
            if (newer.Count > 0)
            {
                yield return Warning(ConversionIssues.SetupOlder, $"Plus récentes que le programme d'installation ({Number(setup.Build!.Value)}) : {Join(newer)}.") with
                {
                    Detail = "Prenez boot.wim et les autres fichiers du support le plus récent.",
                };
            }
        }

        if (job.Editions.Select(e => (Product(e.Image.Info), Generation(e.Image.Info.Build))).Distinct().Count() > 1)
        {
            yield return Warning(ConversionIssues.SeveralVersions, "Plusieurs versions de Windows sur un même support : à essayer avant de s'en servir.") with
            {
                Detail = "Microsoft décrit plusieurs éditions et architectures dans une image, pas plusieurs versions. DISM, WDS et FOG prennent chaque édition par son numéro ou son nom.",
            };
        }

        if (EditionFileChanges(job, media) is var changes && (changes.Config is not null || changes.RemovesKey))
        {
            yield return Warning(
                ConversionIssues.EditionFiles,
                string.Join(" ; ", new[] { changes.Config is null ? null : media.EditionConfig is null ? "ei.cfg est ajouté" : "ei.cfg n'impose plus d'édition", changes.RemovesKey ? "PID.txt est retiré" : null }.OfType<string>())
                    + ", pour que toutes les éditions soient proposées.") with
            {
                Detail = media.EditionConfig is null && changes.Config is not null
                    ? "Sans lui, la clé du micrologiciel d'un PC de marque choisit l'édition."
                    : "Ces fichiers font choisir une édition au programme d'installation, ou cachent les autres.",
            };
        }

        var kept = media.HasProductKeyFile && !changes.RemovesKey && !job.TakesAll;
        if (kept || (job.Request.KeepEditionFiles && !job.TakesAll && ForcedEdition(media.EditionConfig) is not null))
        {
            yield return Warning(ConversionIssues.Unused, $"{(media.HasProductKeyFile ? "La clé de PID.txt" : "L'édition d'ei.cfg")} choisit une édition : vérifiez qu'elle est dans le résultat.");
        }

        if (media.AnswerFile is { } answer && AnswerChoice().IsMatch(answer))
        {
            yield return Warning(ConversionIssues.AnswerFile, "autounattend.xml choisit une édition par sa clé, son nom ou son numéro.") with { Detail = "Il l'emporte sur ei.cfg et PID.txt. Il est copié tel quel." };
        }
    }

    /// <summary>
    /// Fichiers qui choisissent l'édition à la place de l'utilisateur, quand les éditions du support changent : <c>EditionID</c> est vidé comme
    /// sur les supports en volume, PID.txt retiré s'il y a le choix. Un support réuni sans ei.cfg en reçoit un : sans lui, Setup prend d'abord la clé
    /// du micrologiciel (KB 2796988), qui peut n'être celle d'aucune édition ajoutée.
    /// </summary>
    private static (string? Config, bool RemovesKey) EditionFileChanges(Job job, ConversionSource media)
    {
        if (job.Request.KeepEditionFiles || (job.TakesAll && job.Only == media))
        {
            return (null, false);
        }

        var forced = ForcedEdition(media.EditionConfig);
        var ids = job.Editions.Select(e => e.Edition.Flags ?? e.Image.Flags ?? e.Image.Info.EditionId).ToList();
        var config = forced is not null && !(ids.Count == 1 && string.Equals(ids[0], forced, StringComparison.OrdinalIgnoreCase))
            ? ForcedEditionLine().Replace(media.EditionConfig!, "${head}", 1)
            : null;
        if (media.EditionConfig is null && job.Editions.Select(e => e.Edition.Source).Distinct().Count() > 1 && !(media.AnswerFile is { } answer && AnswerChoice().IsMatch(answer)))
        {
            config = MediaContentPlanner.BuildEditionConfig(new EditionConfigOptions());
        }

        return (config, media.HasProductKeyFile && job.Editions.Count > 1);
    }

    private static IEnumerable<PlanAction> EditionFileActions(Job job, ConversionSource media, string root)
    {
        var (config, removesKey) = EditionFileChanges(job, media);
        if (config is not null)
        {
            yield return WriteEditionConfig(WinPath.Combine(root, "sources"), config);
        }

        if (removesKey)
        {
            yield return new DeletePathAction(WinPath.Combine(root, "sources", "PID.txt")) { Recurse = false, Description = "PID.txt : sa clé choisissait une édition" };
        }
    }

    private static WriteTextFileAction WriteEditionConfig(string folder, string config) =>
        new(WinPath.Combine(folder, "ei.cfg"), MediaScripts.ToCrLf(config)) { Description = "ei.cfg : aucune édition imposée", Encoding = TextFileEncoding.Ascii };

    private static string? ForcedEdition(string? config) => config is not null && ForcedEditionLine().Match(config) is { Success: true } match ? match.Groups["id"].Value.Trim() : null;

    private static string Product(WimImageInfo info) => info.IsServer ? "Server" : "Client";

    /// <summary>Les versions livrées par paquet d'activation (22H2 et 23H2, 24H2 et 25H2) partagent tout, programme d'installation compris.</summary>
    private static int Generation(int? build) => build is { } known ? DismCompatibility.ServicingBaseBuild(known) : 0;

    private static string Name(ImageArchitecture architecture) => architecture switch { ImageArchitecture.X86 => "x86", ImageArchitecture.Arm64 => "ARM64", _ => "x64" };

    private static string Join(List<ConvertedEdition> editions) =>
        editions.Count > 2 ? $"{ShortText.Cut(editions[0].ShownName, 30)} et {Number(editions.Count - 1)} autres" : string.Join(", ", editions.Select(e => ShortText.Cut(e.ShownName, 26)));

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static ValidationIssue Error(string code, string message) => new(IssueSeverity.Error, code, message);

    private static ValidationIssue Warning(string code, string message) => new(IssueSeverity.Warning, code, message);

    [GeneratedRegex(@"(?<head>^[ \t]*\[EditionID\][ \t]*(?:\r?\n[ \t]*)*\r?\n)[ \t]*(?<id>[^\[\s][^\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ForcedEditionLine();

    [GeneratedRegex(@"/IMAGE/(INDEX|NAME)|<ProductKey\b[^>]*>(?:(?!</ProductKey>).)*?<Key>\s*[^<\s]", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AnswerChoice();
}
