using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Media;

/// <summary>
/// Contenu du support d'installation (<c>media</c>), dans cet ordre : fichiers retirés, fichiers ajoutés, <c>ei.cfg</c>,
/// <c>PID.txt</c>. Le support est modifié avant la création de l'ISO : le dossier et l'ISO ont le même contenu.
/// </summary>
public static class MediaContentPlanner
{
    /// <summary>Édition et canal du programme d'installation.</summary>
    public const string EditionConfigFile = @"sources\ei.cfg";

    /// <summary>Clé de produit du programme d'installation.</summary>
    public const string ProductKeyFile = @"sources\PID.txt";

    /// <summary>Étape <c>media-content</c>, ou aucune si le preset ne modifie pas le support.</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Media;
        if (options is null || !HasContent(options))
        {
            return [];
        }

        if (context.MediaRoot is null)
        {
            context.AddOnce(IssueSeverity.Warning, MediaIssues.ContentWithoutMedia, "Contenu du support ignoré : la source est une image seule.", "media");
            return [];
        }

        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(context.MediaRoot));
        var actions = CopyActions(context, root, report: true);
        var written = new List<WriteTextFileAction>();
        if (options.EditionConfig is { } config)
        {
            written.Add(new WriteTextFileAction(WinPath.Combine(root, EditionConfigFile), BuildEditionConfig(config))
            {
                Description = "Écrire sources\\ei.cfg",
                Encoding = TextFileEncoding.Ascii,
            });
        }

        if (!string.IsNullOrWhiteSpace(options.SetupProductKey))
        {
            var key = options.SetupProductKey.Trim().ToUpperInvariant();
            if (!Regex.IsMatch(key, MediaPaths.ProductKeyPattern, RegexOptions.CultureInvariant))
            {
                context.AddOnce(IssueSeverity.Error, MediaIssues.InvalidProductKey, "Clé du support invalide : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX attendu.", "media.setupProductKey");
            }
            else
            {
                written.Add(new WriteTextFileAction(WinPath.Combine(root, ProductKeyFile), $"[PID]\r\nValue={key}\r\n")
                {
                    Description = "Écrire sources\\PID.txt",
                    Encoding = TextFileEncoding.Ascii,
                    Sensitive = true,
                });
            }
        }

        if (written.Count > 0)
        {
            actions.Add(AllowOverwrite(written.Select(w => (string.Empty, w.Path))));
            actions.AddRange(written);
        }

        return actions.Count == 0
            ? []
            :
            [
                new PlanStep
                {
                    Id = context.StepId("media-content"),
                    Title = "Modifier le contenu du support",
                    Phase = PlanPhase.Media,
                    Actions = actions,
                },
            ];
    }

    /// <summary>
    /// Retraits puis ajouts de <c>media</c> dans un autre support (kit réseau par exemple) : même contenu que l'ISO, sans
    /// <c>ei.cfg</c> ni <c>PID.txt</c> (propres au programme d'installation) et sans toucher aux fichiers de démarrage.
    /// </summary>
    public static IReadOnlyList<PlanAction> ActionsFor(PlanContext context, string mediaDirectory)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaDirectory);
        return context.Preset.Media is null ? [] : CopyActions(context, WinPath.TrimTrailingSeparator(WinPath.Normalize(mediaDirectory)), report: false);
    }

    /// <summary>Texte de <c>ei.cfg</c> (sections <c>[EditionID]</c>, <c>[Channel]</c>, <c>[VL]</c>).</summary>
    public static string BuildEditionConfig(EditionConfigOptions config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var edition = string.IsNullOrWhiteSpace(config.EditionId) ? string.Empty : $"[EditionID]\r\n{config.EditionId.Trim()}\r\n";
        var channel = config.Channel switch
        {
            LicenseChannel.Oem => "OEM",
            LicenseChannel.Volume => "Volume",
            _ => "Retail",
        };
        return $"{edition}[Channel]\r\n{channel}\r\n[VL]\r\n{(config.VolumeLicense ? 1 : 0)}\r\n";
    }

    private static bool HasContent(MediaOptions options) =>
        options.Files?.Any(f => f is { Enabled: true }) == true
        || options.RemovePaths is { Count: > 0 }
        || options.EditionConfig is not null
        || !string.IsNullOrWhiteSpace(options.SetupProductKey);

    private static List<PlanAction> CopyActions(PlanContext context, string root, bool report)
    {
        var actions = new List<PlanAction>();
        void Report(IssueSeverity severity, string code, string message, string path, string? detail = null)
        {
            if (report)
            {
                context.AddOnce(severity, code, message, path, detail);
            }
        }

        var removals = new List<PsObject>();
        var removed = context.Preset.Media.RemovePaths ?? [];
        var kept = MediaPaths.Kept(removed);
        for (var i = 0; i < removed.Count; i++)
        {
            var path = $"media.removePaths[{i}]";
            var keep = RemovalPatterns.IsKeep(removed[i]);
            var relative = MediaPaths.TryNormalize(keep ? RemovalPatterns.Bare(removed[i]) : removed[i], out var error, allowWildcards: true);
            if (string.IsNullOrEmpty(relative))
            {
                Report(IssueSeverity.Error, MediaIssues.InvalidPath, $"Retrait du support : {error ?? "c'est la racine du support."}", path, removed[i]);
                continue;
            }

            if (keep)
            {
                continue;
            }

            if (MediaPaths.CriticalFile(relative, kept) is { } critical)
            {
                if (!report)
                {
                    continue;
                }

                Report(IssueSeverity.Warning, MediaIssues.CriticalFile, $"Fichier nécessaire retiré du support : {critical}", path, CriticalDetail);
            }

            removals.Add(Located(relative));
        }

        if (removals.Count > 0)
        {
            actions.Add(ImageScripts.Create("Retirer des fichiers du support", "Media/RemoveMediaFiles.ps1", ("NtlRoot", root), ("NtlPaths", removals), ("NtlKeep", kept.Select(Located).ToList())));
        }

        var copies = new List<CopyAction>();
        var files = context.Preset.Media.Files ?? [];
        for (var i = 0; i < files.Count; i++)
        {
            if (files[i] is not { Enabled: true } file)
            {
                continue;
            }

            var path = $"media.files[{i}]";
            if (string.IsNullOrWhiteSpace(file.Source))
            {
                Report(IssueSeverity.Error, MediaIssues.ContentSourceNotFound, "Fichier du support sans source.", path);
                continue;
            }

            var source = FilesPlanner.ResolveInputPath(context, file.Source);
            var relative = MediaPaths.TryNormalize(file.Destination, out var error);
            if (relative is null)
            {
                Report(IssueSeverity.Error, MediaIssues.InvalidPath, $"Copie de {ShortText.Cut(WinPath.GetFileName(source), 24)} : {error}", path, file.Destination);
                continue;
            }

            if (HostInputs.IsMissing(context, source))
            {
                Report(IssueSeverity.Error, MediaIssues.ContentSourceNotFound, $"Fichier introuvable : {ShortText.Path(source, 90)}", path, source);
                continue;
            }

            // Un séparateur final (ou la racine, pour un fichier) désigne le dossier qui reçoit la source.
            var isFile = HostInputs.IsCheckable(context, source) ? context.Inputs.FileExists(source) : WinPath.GetExtension(source).Length > 0;
            var raw = file.Destination.Trim();
            var intoExisting = false;
            if ((relative.Length == 0 && isFile) || raw.EndsWith('\\') || raw.EndsWith('/'))
            {
                relative = WinPath.Combine(relative, WinPath.GetFileName(source));
            }
            else
            {
                intoExisting = isFile;
            }

            var ambiguous = intoExisting && FilesPlanner.IsAmbiguousFolder(source, relative);
            if (ambiguous && report)
            {
                context.AddOnce(FilesPlanner.AmbiguousFolderIssue(source, relative, path));
            }

            if (MediaPaths.CriticalFile(relative) is { } critical && (isFile || relative.Equals(critical, StringComparison.OrdinalIgnoreCase)))
            {
                if (!report)
                {
                    continue;
                }

                Report(IssueSeverity.Warning, MediaIssues.CriticalFile, $"Fichier nécessaire remplacé sur le support : {critical}", path, CriticalDetail);
            }

            if (relative.Equals("autounattend.xml", StringComparison.OrdinalIgnoreCase) && context.Preset.Unattend is { Enabled: true, WriteToMedia: true })
            {
                Report(IssueSeverity.Warning, MediaIssues.AnswerFileReplaced, "Cette copie remplace le fichier de réponses écrit par NTLike.", path);
            }

            copies.Add(new CopyAction(source, relative.Length == 0 ? root : WinPath.Combine(root, relative))
            {
                Description = FilesPlanner.CopyDescription(source, relative.Length == 0 ? "la racine du support" : relative, ambiguous),
                Recurse = true,
                IntoExistingFolder = intoExisting,
            });
        }

        if (copies.Count > 0)
        {
            actions.Add(AllowOverwrite(copies.Select(c => (c.Source, c.Destination))));
            actions.AddRange(copies);
        }

        return actions;
    }

    private const string CriticalDetail = "Sans ce fichier, ou avec un fichier inadapté, le support ne démarre pas ou n'installe pas Windows.";

    private static PsObject Located(string relative) => new(("Folder", WinPath.GetDirectoryName(relative) ?? string.Empty), ("Name", WinPath.GetFileName(relative)));

    private static PowerShellAction AllowOverwrite(IEnumerable<(string Source, string Destination)> copies) => ImageScripts.Create(
        "Rendre modifiables les fichiers remplacés",
        FilesPlanner.AllowOverwriteTemplate,
        ("NtlCopies", copies.Select(c => new PsObject(("Source", c.Source), ("Destination", c.Destination))).ToList()));
}
