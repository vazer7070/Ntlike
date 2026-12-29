using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Import;

/// <summary>Dossier de mises à jour déjà téléchargées, sous-dossiers compris (WSUS Offline Update, partage du parc).</summary>
internal static class UpdateFolderReader
{
    private const int Maximum = 5000;

    /// <summary>Catalogue de détection de Windows Update : une liste, pas une mise à jour.</summary>
    private static readonly string[] Lists = ["wsusscn2.cab", "wsusscan.cab"];

    public static PresetImport Read(string folder)
    {
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options).Order(StringComparer.OrdinalIgnoreCase).Take(Maximum))
        {
            var name = Path.GetFileName(file);
            var relative = Path.GetRelativePath(folder, file);
            var extension = Path.GetExtension(name);
            if (!UpdateClassifier.PackageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    missing.Add(new NotImportedItem(relative, null, "Programme : à ajouter comme logiciel."));
                }
            }
            else if (Lists.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                missing.Add(new NotImportedItem(relative, null, "Liste de détection de Windows Update."));
            }
            else if (name.Contains("-express", StringComparison.OrdinalIgnoreCase))
            {
                missing.Add(new NotImportedItem(relative, null, "Fichier express : il ne s'intègre pas à une image."));
            }
            else
            {
                preset.Updates.Packages.Add(new UpdatePackage { Path = file });
            }
        }

        return preset.Updates.Packages.Count == 0 && missing.Count == 0
            ? throw new ImportException("Aucune mise à jour (.msu, .cab) dans ce dossier.")
            : new PresetImport(PresetImportKind.UpdateFolder, folder, preset) { NotImported = missing };
    }
}
