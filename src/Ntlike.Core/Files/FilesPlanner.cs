using System.Buffers.Binary;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Files;

/// <summary>
/// Copie de fichiers dans l'édition montée (module Registre) : <c>Settings.Files</c>, dossier <c>$OEM$</c>, disposition
/// du menu Démarrer et logo OEM. Planificateur pur : les fichiers d'entrée ne sont examinés que par
/// <see cref="PlanContext.Inputs"/> (existence, contenu de <c>$OEM$</c>, en-tête du logo).
/// </summary>
/// <remarks>
/// Chemins source : jetons développés (<see cref="PlanContext.ExpandTokens"/>) ; un chemin relatif est résolu depuis le
/// dossier du preset (<c>{preset}</c>). Destination : relative à la racine de l'image (<see cref="ImageDestinations"/>) ;
/// terminée par <c>\</c>, elle désigne un dossier dans lequel la source est copiée sous son nom ; sinon, c'est le chemin
/// cible complet (fichier ou dossier).
/// </remarks>
public static class FilesPlanner
{
    /// <summary>Nom du fichier de disposition du menu Démarrer de Windows 11 (JSON).</summary>
    public const string StartLayoutJsonName = "LayoutModification.json";

    /// <summary>Nom du fichier de disposition du menu Démarrer de Windows 10 (XML).</summary>
    public const string StartLayoutXmlName = "LayoutModification.xml";

    /// <summary>Première build de Windows 11 (disposition JSON).</summary>
    public const int Windows11Build = 22000;

    /// <summary>Modèle du script de fusion de <c>$OEM$</c> à l'exécution.</summary>
    public const string MergeOemFolderTemplate = "Registry/MergeOemFolder.ps1";

    /// <summary>Modèle du script qui rend modifiables les fichiers protégés de Windows avant leur remplacement.</summary>
    public const string AllowOverwriteTemplate = "Files/AllowOverwrite.ps1";

    /// <summary>Nom du dossier de configuration OEM.</summary>
    public const string OemFolderName = "$OEM$";

    /// <summary>Dimensions recommandées du logo OEM (pixels).</summary>
    public const int OemLogoSize = 120;

    /// <summary>Sous-dossiers de <c>$OEM$</c> pris en charge et leur destination dans l'image (vide = racine).</summary>
    public static IReadOnlyDictionary<string, string> OemFolderTargets { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["$$"] = "Windows", ["$1"] = string.Empty, ["$Progs"] = "Program Files", ["$Docs"] = "Users" };

    /// <summary>
    /// Étapes de copie pour l'image ciblée : <c>files</c> (fichiers et dossiers de <c>Settings.Files</c> dont
    /// <see cref="FileCopy.Targets"/> contient l'image) puis, pour l'édition installée seulement, <c>oem-folder</c> (fusion de
    /// <c>$OEM$</c>), <c>start-layout</c> (disposition du menu Démarrer) et <c>oem-logo</c> ; seules les étapes ayant au moins une action sont produites. Les problèmes sont
    /// signalés dans <see cref="PlanContext.Issues"/> (codes <c>NTL-FILE-*</c>).
    /// </summary>
    public static IEnumerable<PlanStep> CopyFiles(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null)
        {
            return [];
        }

        var settings = context.Preset.Settings;
        if (settings is null)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        AddFileCopies(context, target, settings, steps);
        if (target.Kind != ImageTargetKind.Install)
        {
            return steps;
        }

        AddOemFolder(context, target, settings, steps);
        AddStartLayout(context, target, settings, steps);
        AddOemLogo(context, target, settings, steps);
        return steps;
    }

    /// <summary>
    /// Chemin d'entrée sur l'ordinateur de construction : jetons développés, séparateurs normalisés, chemin relatif résolu
    /// depuis le dossier du preset.
    /// </summary>
    public static string ResolveInputPath(PlanContext context, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(path);
        var expanded = WinPath.Normalize(context.ExpandTokens(path.Trim()));
        return WinPath.IsRooted(expanded) ? expanded : WinPath.Combine(context.ExpandTokens("{preset}"), expanded);
    }

    private static void AddFileCopies(PlanContext context, ImageTarget target, SystemSettingsOptions settings, List<PlanStep> steps)
    {
        var copies = settings.Files ?? [];
        var actions = new List<PlanAction>();
        var protectedCopies = new List<PsObject>();
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < copies.Count; i++)
        {
            var copy = copies[i];
            if (copy is null || !copy.Enabled || !IsTargeted(copy.Targets, target))
            {
                continue;
            }

            var path = $"settings.files[{i}]";
            if (string.IsNullOrWhiteSpace(copy.Source))
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceMissing, "Copie de fichier sans source.", path);
                continue;
            }

            var source = ResolveInputPath(context, copy.Source);
            var rawDestination = copy.Destination ?? string.Empty;
            if (rawDestination.Contains('{'))
            {
                rawDestination = context.ExpandTokens(rawDestination);
            }

            var intoFolder = rawDestination.TrimEnd().EndsWith('\\') || rawDestination.TrimEnd().EndsWith('/');
            var destination = ImageDestinations.TryNormalize(rawDestination, target.MountDirectory, out var error);
            if (destination is null)
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileDestinationInvalid, $"Copie de {ShortText.Cut(WinPath.GetFileName(source), 24)} : {error}", path, $"Destination indiquée : « {copy.Destination} ». Chemin relatif à la racine de l'image attendu (ex. Windows\\Web\\Wallpaper\\).");
                continue;
            }

            if (intoFolder)
            {
                destination = WinPath.Combine(destination, WinPath.GetFileName(source));
            }

            var checkable = IsCheckable(context, target, source);
            var isDirectory = checkable && context.Inputs.DirectoryExists(source);

            // Sans séparateur final, un fichier va dans la destination si c'est un dossier de l'image, connu seulement à l'exécution.
            var inside = intoFolder || (checkable ? isDirectory : WinPath.GetExtension(source).Length == 0)
                ? null
                : WinPath.Combine(destination, WinPath.GetFileName(source));
            if (inside is not null && directories.Contains(destination))
            {
                (destination, inside) = (inside, null);
            }

            CheckDestination(context, destination, path, copy.Overwrite);
            if (inside is not null && !ImageDestinations.IsCritical(destination))
            {
                CheckDestination(context, inside, path, copy.Overwrite);
            }

            var ambiguous = inside is not null && IsAmbiguousFolder(source, destination);
            if (ambiguous)
            {
                context.AddOnce(AmbiguousFolderIssue(source, destination, path));
            }

            if (checkable)
            {
                if (!isDirectory && !context.Inputs.FileExists(source))
                {
                    context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Fichier introuvable : {ShortText.Path(source, 90)}", path, source);
                    continue;
                }

                if (isDirectory && !CheckDirectoryContent(context, source, destination, path, copy.Overwrite))
                {
                    continue;
                }
            }
            else if (copy.Overwrite && ImageDestinations.ContainsCritical(destination))
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.FileDestinationUnverified,
                    $"Contenu copié vers {ShortText.Path(destination)} non vérifié : il peut remplacer des fichiers critiques.",
                    path,
                    "La source n'est lisible qu'à l'exécution. Ce dossier de l'image contient des ruches, le magasin de composants ou des fichiers d'amorçage.");
            }

            if (WinPath.GetDirectoryName(destination) is { Length: > 0 } parent && directories.Add(parent))
            {
                actions.Add(new CreateDirectoryAction(context.InImage(parent)) { Description = $"Créer {parent}" });
            }

            var copyAction = new CopyAction(source, context.InImage(destination))
            {
                Description = CopyDescription(source, destination, ambiguous),
                Recurse = true,
                Overwrite = copy.Overwrite,
                IntoExistingFolder = inside is not null,
            };
            actions.Add(copyAction);
            if (copy.Overwrite && (MayReplaceProtectedFile(destination) || (inside is not null && MayReplaceProtectedFile(inside))))
            {
                protectedCopies.Add(new PsObject(("Source", copyAction.Source), ("Destination", copyAction.Destination)));
            }
        }

        if (protectedCopies.Count > 0)
        {
            actions.Insert(0, ImageScripts.Create("Autoriser le remplacement des fichiers protégés de Windows", AllowOverwriteTemplate, ("NtlCopies", protectedCopies)));
        }

        if (actions.Count > 0)
        {
            steps.Add(Step(context, target, "files", "Copier des fichiers dans l'image", actions));
        }
    }

    /// <summary>Destination sans extension d'un fichier qui en a une : sans doute un dossier, mais seule l'image le dira.</summary>
    internal static bool IsAmbiguousFolder(string source, string destination) =>
        WinPath.GetExtension(source).Length > 0
        && WinPath.GetExtension(destination).Length == 0
        && !WinPath.GetFileName(destination).Equals(WinPath.GetFileNameWithoutExtension(source), StringComparison.OrdinalIgnoreCase);

    internal static ValidationIssue AmbiguousFolderIssue(string source, string destination, string path) => new(
        IssueSeverity.Warning,
        RegistryIssueCodes.FileDestinationAmbiguous,
        $"{ShortText.Cut(WinPath.GetFileName(source), 32)} : renommé {ShortText.Quote(WinPath.GetFileName(destination), 32)} si ce dossier n'existe pas.")
    {
        Path = path,
        Detail = $"« {destination} » : terminez la destination d'un dossier par « \\ ».",
    };

    internal static string CopyDescription(string source, string destination, bool ambiguous) =>
        $"Copier {WinPath.GetFileName(source)} vers {destination}" + (ambiguous ? " (dans ce dossier s'il existe)" : string.Empty);

    private static void AddOemFolder(PlanContext context, ImageTarget target, SystemSettingsOptions settings, List<PlanStep> steps)
    {
        if (string.IsNullOrWhiteSpace(settings.OemFolder))
        {
            return;
        }

        const string path = "settings.oemFolder";
        var folder = WinPath.TrimTrailingSeparator(ResolveInputPath(context, settings.OemFolder));
        if (!IsCheckable(context, target, folder))
        {
            context.AddOnce(
                IssueSeverity.Info,
                RegistryIssueCodes.OemFolderRuntime,
                $"Dossier {OemFolderName} vérifié et fusionné pendant la construction.",
                path,
                $"« {folder} » n'est pas lisible pendant la planification.");
            steps.Add(Step(context, target, "oem-folder", $"Fusionner le dossier {OemFolderName}",
            [
                new PowerShellAction(BuildMergeOemFolderScript(folder, target.MountDirectory))
                {
                    Description = $"Fusionner {folder} dans l'image ($$ → Windows, $1 → racine)",
                    Reads = [folder],
                },
            ]));
            return;
        }

        if (!context.Inputs.DirectoryExists(folder))
        {
            context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.OemFolderNotFound, $"Dossier {OemFolderName} introuvable ou vide : {ShortText.Path(folder, 80)}", path, folder);
            return;
        }

        var root = folder;
        if (!WinPath.GetFileName(folder).Equals(OemFolderName, StringComparison.OrdinalIgnoreCase)
            && context.Inputs.DirectoryExists(WinPath.Combine(folder, OemFolderName)))
        {
            root = WinPath.Combine(folder, OemFolderName);
        }

        var files = context.Inputs.EnumerateFiles(root, "*", recurse: true);
        var rootPrefix = WinPath.DirectoryPrefix(root);
        var groups = files
            .Select(f => f[rootPrefix.Length..])
            .GroupBy(r => r.Contains(WinPath.Separator) ? r[..r.IndexOf(WinPath.Separator)] : r, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var actions = new List<PlanAction>();
        foreach (var group in groups)
        {
            var isFolder = group.Any(r => r.Contains(WinPath.Separator));
            if (!isFolder || !OemFolderTargets.TryGetValue(group.Key, out var prefix))
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.OemFolderUnsupportedItem,
                    $"Élément {ShortText.Quote(group.Key)} du dossier {OemFolderName} ignoré.",
                    path);
                continue;
            }

            var mapped = group.Select(r => WinPath.Combine(prefix, r[(group.Key.Length + 1)..])).ToList();
            if (CrossesLink(context, mapped, path))
            {
                continue;
            }

            var critical = mapped.FirstOrDefault(ImageDestinations.IsCritical);
            if (critical is not null)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.FileDestinationCritical,
                    $"{OemFolderName}\\{group.Key} remplace un fichier critique : {ShortText.Path(critical)}",
                    path,
                    CriticalDetail);
            }

            if (mapped.FirstOrDefault(ImageDestinations.IsManaged) is { } managed)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.FileDestinationManaged,
                    $"{OemFolderName}\\{group.Key} : NTLike peut remplacer {ShortText.Path(managed, 60)}",
                    path,
                    ManagedDetail);
            }

            var destination = prefix.Length == 0 ? target.MountDirectory : context.InImage(prefix);
            actions.Add(new CopyAction(WinPath.Combine(root, group.Key), destination)
            {
                Description = $"Fusionner {OemFolderName}\\{group.Key} dans {(prefix.Length == 0 ? "la racine de l'image" : prefix)}",
                Recurse = true,
            });
        }

        if (actions.Count == 0)
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemFolderEmpty, $"Dossier {OemFolderName} sans fichier à copier.", path, root);
            return;
        }

        var copies = actions.OfType<CopyAction>().Select(c => new PsObject(("Source", c.Source), ("Destination", c.Destination))).ToList();
        actions.Insert(0, ImageScripts.Create("Autoriser le remplacement des fichiers protégés de Windows", AllowOverwriteTemplate, ("NtlCopies", copies)));
        steps.Add(Step(context, target, "oem-folder", $"Fusionner le dossier {OemFolderName}", actions));
    }

    private static void AddStartLayout(PlanContext context, ImageTarget target, SystemSettingsOptions settings, List<PlanStep> steps)
    {
        if (string.IsNullOrWhiteSpace(settings.StartLayout))
        {
            return;
        }

        const string path = "settings.startLayout";
        var source = ResolveInputPath(context, settings.StartLayout);
        var extension = WinPath.GetExtension(source).ToLowerInvariant();
        var fileName = extension switch
        {
            ".json" => StartLayoutJsonName,
            ".xml" => StartLayoutXmlName,
            _ => null,
        };
        if (fileName is null)
        {
            context.AddOnce(
                IssueSeverity.Error,
                RegistryIssueCodes.StartLayoutInvalid,
                $"Menu Démarrer : fichier .json (Windows 11) ou .xml (Windows 10) attendu, pas {ShortText.Quote(WinPath.GetFileName(source), 30)}.",
                path);
            return;
        }

        var build = target.Build ?? target.Info?.Build;
        if (build is null)
        {
            context.AddOnce(
                IssueSeverity.Info,
                RegistryIssueCodes.StartLayoutBuildUnknown,
                $"Version de Windows inconnue : menu Démarrer copié sous le nom {fileName}.",
                path);
        }
        else if ((build >= Windows11Build) != (fileName == StartLayoutJsonName))
        {
            var expected = build >= Windows11Build ? $"Windows 11 lit {StartLayoutJsonName}" : $"Windows 10 lit {StartLayoutXmlName}";
            context.AddOnce(
                IssueSeverity.Warning,
                RegistryIssueCodes.StartLayoutMismatch,
                $"Menu Démarrer sans effet probable : {expected}, pas {fileName}.",
                path);
        }

        if (IsCheckable(context, target, source) && !context.Inputs.FileExists(source))
        {
            context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Menu Démarrer introuvable : {ShortText.Path(source, 80)}", path, source);
            return;
        }

        steps.Add(Step(context, target, "start-layout", "Copier la disposition du menu Démarrer",
        [
            new CreateDirectoryAction(context.InImage(ImagePaths.StartLayoutDirectory)) { Description = $"Créer {ImagePaths.StartLayoutDirectory}" },
            new CopyAction(source, context.InImage(WinPath.Combine(ImagePaths.StartLayoutDirectory, fileName)))
            {
                Description = $"Copier {WinPath.GetFileName(source)} vers {ImagePaths.StartLayoutDirectory}\\{fileName}",
                Recurse = false,
            },
        ]));
    }

    /// <summary>Copie du logo que nomme le registre, seule : le reste des fichiers d'une image ne va pas sur un Windows installé.</summary>
    internal static IReadOnlyList<PlanStep> OemLogo(PlanContext context)
    {
        var steps = new List<PlanStep>();
        if (context.Preset.Settings is { } settings)
        {
            AddOemLogo(context, context.RequireTarget(), settings, steps);
        }

        return steps;
    }

    private static void AddOemLogo(PlanContext context, ImageTarget target, SystemSettingsOptions settings, List<PlanStep> steps)
    {
        if (string.IsNullOrWhiteSpace(settings.Oem?.LogoPath))
        {
            return;
        }

        const string path = "settings.oem.logoPath";
        var source = ResolveInputPath(context, settings.Oem.LogoPath);
        if (!WinPath.GetExtension(source).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemLogoFormat, $"Logo OEM : fichier .bmp attendu, pas {ShortText.Quote(WinPath.GetFileName(source), 40)}.", path);
        }

        if (IsCheckable(context, target, source))
        {
            var bytes = context.Inputs.TryReadBytes(source);
            if (bytes is null)
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Logo OEM introuvable : {ShortText.Path(source, 80)}", path, source);
                return;
            }

            if (DescribeBitmapProblem(bytes) is { } problem)
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemLogoFormat, $"Logo OEM : {problem}", path, source);
            }
        }

        steps.Add(Step(context, target, "oem-logo", "Copier le logo OEM",
        [
            new CreateDirectoryAction(context.InImage(WinPath.GetDirectoryName(RegistryPlanner.OemLogoImagePath)!)) { Description = "Créer Windows\\System32" },
            new CopyAction(source, context.InImage(RegistryPlanner.OemLogoImagePath))
            {
                Description = $"Copier {WinPath.GetFileName(source)} vers {RegistryPlanner.OemLogoImagePath}",
                Recurse = false,
            },
        ]));
    }

    /// <summary>
    /// Problème d'un logo OEM (en-tête BMP absent ou illisible, dimensions différentes de 120×120), ou null s'il est conforme.
    /// </summary>
    public static string? DescribeBitmapProblem(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 26 || bytes[0] != (byte)'B' || bytes[1] != (byte)'M')
        {
            return "ce n'est pas une image BMP (signature « BM » absente).";
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[14..]);
        long width;
        long height;
        if (headerSize == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[20..]);
        }
        else if (headerSize >= 40)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(bytes[18..]);
            height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(bytes[22..]));
        }
        else
        {
            return $"en-tête BMP non reconnu (taille {headerSize}).";
        }

        return width == OemLogoSize && height == OemLogoSize
            ? null
            : $"image de {width}×{height} pixels, {OemLogoSize}×{OemLogoSize} attendus.";
    }

    /// <summary>Script PowerShell 5.1 qui fusionne un dossier <c>$OEM$</c> dans une image montée (emplacements critiques signalés).</summary>
    public static string BuildMergeOemFolderScript(string oemFolder, string imageRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oemFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(imageRoot);
        var values = new Dictionary<string, string>
        {
            ["{{Source}}"] = PowerShellSyntax.Quote(oemFolder),
            ["{{ImageRoot}}"] = PowerShellSyntax.Quote(imageRoot),
            ["{{CriticalDirectories}}"] = PowerShellSyntax.StringArray(ImageDestinations.CriticalDirectories),
            ["{{CriticalFiles}}"] = PowerShellSyntax.StringArray(ImageDestinations.CriticalFiles),
            ["{{ManagedLocations}}"] = PowerShellSyntax.StringArray(ImageDestinations.ManagedLocations),
            ["{{Links}}"] = PowerShellSyntax.StringArray(ImagePathGuard.CompatibilityLinks.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList()),
        };
        var script = PowerShellSyntax.Normalize(EmbeddedTemplates.ReadText(ImageScripts.CommonTemplate) + "\n" + EmbeddedTemplates.ReadText(MergeOemFolderTemplate));
        foreach (var (placeholder, value) in values)
        {
            if (!script.Contains(placeholder, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Modèle {MergeOemFolderTemplate} invalide : marqueur {placeholder} absent.");
            }

            script = script.Replace(placeholder, value, StringComparison.Ordinal);
        }

        return script;
    }

    private const string CriticalDetail =
        "Ruches, magasin de composants, pilotes ou fichiers d'amorçage : un fichier inadapté rend l'image inutilisable ou bloque ses mises à jour.";

    private const string ManagedDetail = "Emplacement écrit ensuite par la post-installation ou le fichier de réponses de NTLike.";

    /// <summary>Signale une destination (relative) critique ou écrite aussi par NTLike.</summary>
    private static void CheckDestination(PlanContext context, string destination, string path, bool overwrite = true)
    {
        if (overwrite && ImageDestinations.IsCritical(destination))
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.FileDestinationCritical, $"Emplacement critique de l'image : {ShortText.Path(destination, 80)}", path, CriticalDetail);
        }

        if (ImageDestinations.IsManaged(destination))
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.FileDestinationManaged, $"NTLike peut remplacer cette copie : {ShortText.Path(destination, 80)}", path, ManagedDetail);
        }
    }

    /// <summary>
    /// Examine la destination de chaque fichier d'un dossier source : un avertissement pour le premier emplacement critique et un
    /// pour le premier emplacement écrit aussi par NTLike (si la destination elle-même n'a pas déjà été signalée). Faux si un
    /// fichier passerait par un lien de compatibilité.
    /// </summary>
    private static bool CheckDirectoryContent(PlanContext context, string source, string destination, string path, bool overwrite = true)
    {
        var prefix = WinPath.DirectoryPrefix(source);
        var mapped = context.Inputs.EnumerateFiles(source, "*", recurse: true)
            .Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => WinPath.Combine(destination, f[prefix.Length..]))
            .ToList();
        if (CrossesLink(context, mapped, path))
        {
            return false;
        }

        if (!ImageDestinations.IsCritical(destination) && mapped.FirstOrDefault(ImageDestinations.IsCritical) is { } critical)
        {
            CheckDestination(context, critical, path, overwrite);
        }

        if (!ImageDestinations.IsManaged(destination) && mapped.FirstOrDefault(ImageDestinations.IsManaged) is { } managed)
        {
            CheckDestination(context, managed, path, overwrite);
        }

        return true;
    }

    /// <summary>Signale (erreur) le premier fichier qui sortirait de l'image par un lien de compatibilité de Windows.</summary>
    private static bool CrossesLink(PlanContext context, IEnumerable<string> destinations, string path)
    {
        if (destinations.FirstOrDefault(d => ImageDestinations.CompatibilityLinkOf(d) is not null) is not { } crossing)
        {
            return false;
        }

        var link = ImageDestinations.CompatibilityLinkOf(crossing)!;
        context.AddOnce(
            IssueSeverity.Error,
            RegistryIssueCodes.FileDestinationInvalid,
            $"{ShortText.Quote(link, 32)} est un lien ; chemin réel : {ShortText.Path(ImageDestinations.FollowCompatibilityLinks(crossing), 40)}",
            path,
            $"{crossing} : la copie sortirait de l'image montée.");
        return true;
    }

    /// <summary>
    /// La copie peut remplacer un fichier de Windows, qui appartient à TrustedInstaller : dossier <c>Windows</c>, sauf les dossiers
    /// de l'installation et de NTLike.
    /// </summary>
    private static bool MayReplaceProtectedFile(string destination) =>
        WinPath.IsUnder(destination, "Windows") && !WinPath.IsUnder(destination, @"Windows\Setup") && !WinPath.IsUnder(destination, @"Windows\Panther");

    private static bool IsTargeted(ImageTargets targets, ImageTarget target) =>
        target.Kind is ImageTargetKind.Install or ImageTargetKind.WinRE or ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup
        && targets.HasFlag(target.AsTargetFlag);

    /// <summary>
    /// Vrai si la source peut être examinée à la planification : entrées lisibles et source fournie par l'utilisateur (pas un
    /// fichier du support, de l'espace de travail ou de l'image, qui n'existe qu'à l'exécution).
    /// </summary>
    private static bool IsCheckable(PlanContext context, ImageTarget target, string source) =>
        context.Inputs.IsAvailable
        && !WinPath.IsUnder(source, context.Layout.Root)
        && !(context.MediaRoot is { } media && WinPath.IsUnder(source, media))
        && !WinPath.IsUnder(source, target.MountDirectory);

    private static PlanStep Step(PlanContext context, ImageTarget target, string name, string title, List<PlanAction> actions) => new()
    {
        Id = context.StepId(name),
        Title = title,
        Phase = PlanPhase.Files,
        TargetLabel = target.Label,
        Actions = actions,
    };
}
