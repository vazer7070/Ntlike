using System.Buffers.Binary;
using Ntlike.Core.Catalog;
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

    /// <summary>Nom du dossier de configuration OEM.</summary>
    public const string OemFolderName = "$OEM$";

    /// <summary>Dimensions recommandées du logo OEM (pixels).</summary>
    public const int OemLogoSize = 120;

    /// <summary>Sous-dossiers de <c>$OEM$</c> pris en charge et leur destination dans l'image (vide = racine).</summary>
    public static IReadOnlyDictionary<string, string> OemFolderTargets { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["$$"] = "Windows", ["$1"] = string.Empty };

    /// <summary>
    /// Étapes de copie pour l'édition installée ciblée (aucune pour les autres images) : <c>files</c> (fichiers et dossiers
    /// de <c>Settings.Files</c>), <c>oem-folder</c> (fusion de <c>$OEM$</c>), <c>start-layout</c> (disposition du menu
    /// Démarrer) et <c>oem-logo</c> ; seules les étapes ayant au moins une action sont produites. Les problèmes sont
    /// signalés dans <see cref="PlanContext.Issues"/> (codes <c>NTL-FILE-*</c>).
    /// </summary>
    public static IEnumerable<PlanStep> CopyFiles(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install)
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
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < copies.Count; i++)
        {
            var copy = copies[i];
            if (copy is null || !copy.Enabled)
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
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileDestinationInvalid, $"Destination « {copy.Destination} » refusée pour {WinPath.GetFileName(source)} : {error}", path);
                continue;
            }

            if (intoFolder)
            {
                destination = WinPath.Combine(destination, WinPath.GetFileName(source));
            }

            if (!CheckDestination(context, destination, path))
            {
                continue;
            }

            var checkable = IsCheckable(context, target, source);
            var isDirectory = false;
            if (checkable)
            {
                isDirectory = context.Inputs.DirectoryExists(source);
                if (!isDirectory && !context.Inputs.FileExists(source))
                {
                    context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Source de copie introuvable : {source}", path);
                    continue;
                }

                if (isDirectory && !CheckDirectoryContent(context, source, destination, path))
                {
                    continue;
                }
            }
            else if (ImageDestinations.ContainsCritical(destination))
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.FileDestinationUnverified,
                    $"Copie vers « {destination} », qui contient des fichiers critiques de l'image : si la source est un dossier, son contenu n'a pas pu être vérifié pendant la planification.",
                    path);
            }

            if (WinPath.GetDirectoryName(destination) is { Length: > 0 } parent && directories.Add(parent))
            {
                actions.Add(new CreateDirectoryAction(context.InImage(parent)) { Description = $"Créer {parent}" });
            }

            actions.Add(new CopyAction(source, context.InImage(destination))
            {
                Description = $"Copier {WinPath.GetFileName(source)} vers {destination}",
                Recurse = true,
            });
        }

        if (actions.Count > 0)
        {
            steps.Add(Step(context, target, "files", "Copier des fichiers dans l'image", actions));
        }
    }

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
                $"Le dossier {OemFolderName} « {folder} » ne peut pas être examiné pendant la planification : il est vérifié et fusionné à l'exécution.",
                path);
            steps.Add(Step(context, target, "oem-folder", $"Fusionner le dossier {OemFolderName}",
            [
                new PowerShellAction(BuildMergeOemFolderScript(folder, target.MountDirectory))
                {
                    Description = $"Fusionner {folder} dans l'image ($$ → Windows, $1 → racine)",
                },
            ]));
            return;
        }

        if (!context.Inputs.DirectoryExists(folder))
        {
            context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.OemFolderNotFound, $"Dossier {OemFolderName} introuvable (ou vide) : {folder}", path);
            return;
        }

        var root = folder;
        if (!WinPath.GetFileName(folder).Equals(OemFolderName, StringComparison.OrdinalIgnoreCase)
            && context.Inputs.DirectoryExists(WinPath.Combine(folder, OemFolderName)))
        {
            root = WinPath.Combine(folder, OemFolderName);
        }

        var files = context.Inputs.EnumerateFiles(root, "*", recurse: true);
        var groups = files
            .Select(f => f[(root.Length + 1)..])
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
                    $"Élément « {group.Key} » du dossier {OemFolderName} non pris en charge : ignoré (seuls $$ et $1 sont fusionnés dans l'image).",
                    path);
                continue;
            }

            var mapped = group.Select(r => WinPath.Combine(prefix, r[(group.Key.Length + 1)..])).ToList();
            var critical = mapped.FirstOrDefault(ImageDestinations.IsCritical);
            if (critical is not null)
            {
                context.AddOnce(
                    IssueSeverity.Error,
                    RegistryIssueCodes.FileDestinationCritical,
                    $"Le dossier {OemFolderName}\\{group.Key} copierait « {critical} », emplacement critique de l'image : dossier ignoré.",
                    path);
                continue;
            }

            if (mapped.FirstOrDefault(ImageDestinations.IsManaged) is { } managed)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.FileDestinationManaged,
                    $"Le dossier {OemFolderName}\\{group.Key} copie « {managed} » : cet emplacement est produit par NTLike (post-installation ou fichier de réponses) et peut être remplacé.",
                    path);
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
            if (!context.Issues.Any(i => i.Code == RegistryIssueCodes.FileDestinationCritical && i.Path == path))
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemFolderEmpty, $"Le dossier {OemFolderName} « {root} » ne contient aucun fichier sous $$ ou $1 : rien à copier.", path);
            }

            return;
        }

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
                $"Disposition du menu Démarrer « {WinPath.GetFileName(source)} » : extension .json (Windows 11) ou .xml (Windows 10) attendue.",
                path);
            return;
        }

        var build = target.Build ?? target.Info?.Build;
        if (build is null)
        {
            context.AddOnce(
                IssueSeverity.Info,
                RegistryIssueCodes.StartLayoutBuildUnknown,
                $"Build de {target.Label} inconnue : la disposition du menu Démarrer est copiée sous le nom {fileName}, d'après son extension.",
                path);
        }
        else if ((build >= Windows11Build) != (fileName == StartLayoutJsonName))
        {
            var expected = build >= Windows11Build ? $"Windows 11 lit {StartLayoutJsonName}" : $"Windows 10 lit {StartLayoutXmlName}";
            context.AddOnce(
                IssueSeverity.Warning,
                RegistryIssueCodes.StartLayoutMismatch,
                $"Disposition du menu Démarrer pour {target.Label} (build {build}) : {expected} ; le fichier fourni est copié sous le nom {fileName} et risque d'être ignoré.",
                path);
        }

        if (IsCheckable(context, target, source) && !context.Inputs.FileExists(source))
        {
            context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Disposition du menu Démarrer introuvable : {source}", path);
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
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemLogoFormat, $"Logo OEM « {WinPath.GetFileName(source)} » : un fichier BMP est attendu (copié sous le nom oemlogo.bmp).", path);
        }

        if (IsCheckable(context, target, source))
        {
            var bytes = context.Inputs.TryReadBytes(source);
            if (bytes is null)
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Logo OEM introuvable : {source}", path);
                return;
            }

            if (DescribeBitmapProblem(bytes) is { } problem)
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.OemLogoFormat, $"Logo OEM « {WinPath.GetFileName(source)} » : {problem}", path);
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
            return "le fichier n'est pas une image BMP (signature « BM » absente).";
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
            : $"image de {width}×{height} pixels ; Windows attend un logo de {OemLogoSize}×{OemLogoSize}.";
    }

    /// <summary>Script PowerShell 5.1 qui fusionne un dossier <c>$OEM$</c> dans une image montée (vérification préalable des emplacements critiques).</summary>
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
        };
        var script = PowerShellSyntax.Normalize(EmbeddedTemplates.ReadText(MergeOemFolderTemplate));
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

    /// <summary>Vérifie une destination (relative) : emplacements critiques (erreur) et gérés par NTLike (avertissement).</summary>
    private static bool CheckDestination(PlanContext context, string destination, string path)
    {
        if (ImageDestinations.IsCritical(destination))
        {
            context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileDestinationCritical, $"Copie refusée vers « {destination} » : emplacement critique de l'image (ruches, magasin de composants, fichiers d'amorçage…).", path);
            return false;
        }

        if (ImageDestinations.IsManaged(destination))
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.FileDestinationManaged, $"Copie vers « {destination} » : cet emplacement est produit par NTLike (post-installation ou fichier de réponses) et peut être remplacé.", path);
        }

        return true;
    }

    /// <summary>
    /// Vérifie la destination de chaque fichier d'un dossier source : erreur au premier emplacement critique, avertissement
    /// pour un emplacement produit par NTLike (si la destination elle-même ne l'est pas déjà).
    /// </summary>
    private static bool CheckDirectoryContent(PlanContext context, string source, string destination, string path)
    {
        var prefix = WinPath.TrimTrailingSeparator(source) + WinPath.Separator;
        string? managed = null;
        foreach (var file in context.Inputs.EnumerateFiles(source, "*", recurse: true))
        {
            if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mapped = WinPath.Combine(destination, file[prefix.Length..]);
            if (ImageDestinations.IsCritical(mapped))
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.FileDestinationCritical, $"Copie du dossier {source} refusée : elle remplacerait « {mapped} », emplacement critique de l'image.", path);
                return false;
            }

            if (managed is null && ImageDestinations.IsManaged(mapped))
            {
                managed = mapped;
            }
        }

        if (managed is not null && !ImageDestinations.IsManaged(destination))
        {
            context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.FileDestinationManaged, $"Copie du dossier {source} vers « {managed} » : cet emplacement est produit par NTLike (post-installation ou fichier de réponses) et peut être remplacé.", path);
        }

        return true;
    }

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
