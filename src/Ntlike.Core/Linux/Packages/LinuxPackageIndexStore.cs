using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Listes de paquets déjà lues, gardées sur l'ordinateur : une par image et par choix de dépôts.</summary>
/// <param name="folder">Dossier des listes ; créé au besoin.</param>
public sealed class LinuxPackageIndexStore(string folder)
{
    /// <summary>Au-delà, les listes les plus anciennes sont effacées.</summary>
    private const int MaxFiles = 20;

    /// <summary>Dernière liste lue : une vérification relancée à chaque modification ne la relit pas.</summary>
    private (string Path, DateTime Date, bool IsPartial, LinuxPackageIndex Index)? _last;

    private readonly Lock _sync = new();

    /// <summary>Dossier des données de l'application (<c>%LOCALAPPDATA%\NTLike\Linux\Paquets</c>).</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "Linux", "Paquets");

    public string Folder { get; } = folder;

    /// <summary>Nom de la liste : l'image (son contenu, et non son chemin) et tout ce que le preset change à ses dépôts.</summary>
    public static string Key(LinuxImageInfo image, LinuxRepositoryOptions repositories)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(repositories);
        var identity = JsonSerializer.Serialize(new object?[]
        {
            image.Kind.ToString(), image.Distribution, image.Version, image.Codename, image.Edition, image.Architecture, image.Date, image.Label,
            image.Layers.Sum(l => l.Size), image.Disk?.Size, repositories,
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32];
    }

    /// <summary>Fichier d'une liste, présent ou non.</summary>
    public string PathOf(string key) => Path.Combine(Folder, key + ".tsv.gz");

    /// <summary>Liste déjà lue, ou null ; un fichier abîmé est oublié.</summary>
    /// <param name="key">Nom (<see cref="Key"/>).</param>
    /// <param name="isPartial">L'image n'a pas de système : la liste est celle du support.</param>
    public LinuxPackageIndex? Find(string key, bool isPartial = false)
    {
        var path = PathOf(key);
        try
        {
            var date = File.GetLastWriteTimeUtc(path);
            lock (_sync)
            {
                if (_last is { } last && last.Path == path && last.Date == date && last.IsPartial == isPartial)
                {
                    return last.Index;
                }
            }

            LinuxPackageIndex index;
            using (var stream = File.OpenRead(path))
            {
                index = LinuxPackageIndex.Read(stream, isPartial);
            }

            lock (_sync)
            {
                _last = (path, date, isPartial, index);
            }

            return index;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Liste déjà lue pour cette image et les dépôts de ce preset, ou null.</summary>
    public LinuxPackageIndex? Find(LinuxImageInfo image, Preset preset)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(preset);
        return Find(Key(image, preset.Linux.Repositories), !image.HasRoot);
    }

    /// <summary>Range une liste produite ailleurs et rend son contenu.</summary>
    /// <exception cref="InvalidDataException">Autre chose qu'une liste.</exception>
    public LinuxPackageIndex Add(string key, string file, bool isPartial = false)
    {
        LinuxPackageIndex index;
        using (var stream = File.OpenRead(file))
        {
            index = LinuxPackageIndex.Read(stream, isPartial);
        }

        Directory.CreateDirectory(Folder);
        File.Move(file, PathOf(key), overwrite: true);
        foreach (var old in new DirectoryInfo(Folder).GetFiles("*.tsv.gz").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxFiles))
        {
            old.Delete();
        }

        return index;
    }
}
