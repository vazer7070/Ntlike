using Ntlike.App.Services.Registry;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Desktop;

/// <summary>
/// Icônes de raccourcis prises sur cet ordinateur : copiées dans l'image par <c>settings.files</c>, dans un dossier réservé, et
/// retirées quand aucun raccourci ne les utilise plus.
/// </summary>
public sealed class IconFiles
{
    /// <summary>Dossier des icônes dans l'image.</summary>
    public const string Folder = @"ProgramData\NTLike\Icones\";

    private const string Drive = @"C:\";

    private readonly ProjectSession _session;
    private readonly PresetPathResolver _paths;

    public IconFiles(ProjectSession session, PresetPathResolver paths)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    private List<FileCopy> Files => _session.Preset.Settings.Files;

    /// <summary>Prévoit la copie d'une icône et renvoie son chemin sur le poste.</summary>
    public string Add(string file)
    {
        var source = _paths.ToPortablePath(file);
        if (Files.FirstOrDefault(f => IsIcon(f) && WinPath.EqualsPath(f.Source, source)) is { } existing)
        {
            existing.Enabled = true;
            return Drive + existing.Destination;
        }

        var name = WinPath.GetFileNameWithoutExtension(file);
        var extension = WinPath.GetExtension(file);
        var destination = Folder + name + extension;
        for (var i = 2; Files.Any(f => WinPath.EqualsPath(f.Destination, destination)); i++)
        {
            destination = $"{Folder}{name}-{i}{extension}";
        }

        Files.Add(new FileCopy { Source = source, Destination = destination });
        return Drive + destination;
    }

    /// <summary>Retire les copies d'icônes qu'aucun raccourci n'utilise.</summary>
    /// <returns>Vrai si le preset est modifié.</returns>
    public bool RemoveUnused(IEnumerable<string?> icons)
    {
        var used = icons.OfType<string>().Select(i => i.Trim().Trim('"')).ToList();
        return Files.RemoveAll(f => IsIcon(f) && !used.Any(i => i.StartsWith(Drive + f.Destination, StringComparison.OrdinalIgnoreCase))) > 0;
    }

    /// <summary>Fichier copié pour cette icône, ou null si elle est déjà sur le poste.</summary>
    public string? SourceOf(string? icon) =>
        icon is null ? null : Files.FirstOrDefault(f => IsIcon(f) && icon.Trim().StartsWith(Drive + f.Destination, StringComparison.OrdinalIgnoreCase))?.Source;

    private static bool IsIcon(FileCopy? file) => file is not null && file.Destination.StartsWith(Folder, StringComparison.OrdinalIgnoreCase);
}
