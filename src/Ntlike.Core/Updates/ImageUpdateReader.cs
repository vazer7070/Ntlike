using Ntlike.Core.Planning;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Mises à jour des images d'une source, lues dans leurs magasins de composants.</summary>
/// <param name="Edition">Édition.</param>
/// <param name="Recovery">WinRE de l'édition ; null si elle n'en a pas.</param>
/// <param name="Setup">Programme d'installation (boot.wim, index 2) ; null sans support complet.</param>
public sealed record SourceUpdates(ImageUpdates Edition, ImageUpdates? Recovery, ImageUpdates? Setup)
{
    /// <summary>Build de l'édition d'après son registre ; null s'il n'a pas été lu.</summary>
    internal int? InstalledBuild { get; init; }

    public IEnumerable<ImageUpdates> All => new[] { Edition, Recovery, Setup }.OfType<ImageUpdates>();
}

/// <summary>
/// Monte une édition en lecture seule, puis son WinRE et boot.wim, pour y lire les mises à jour installées. Rien n'est modifié ; chaque
/// image est démontée, même après une erreur ou une annulation.
/// </summary>
public sealed class ImageUpdateReader(IDismService dism, IImageInventory inventory)
{
    /// <param name="imageFile">Fichier install.wim ; DISM ne monte ni .esd ni .swm.</param>
    /// <param name="index">Édition.</param>
    /// <param name="folder">Dossier local où monter les images ; il est supprimé à la fin.</param>
    /// <param name="progress">Reçoit les étapes de la lecture.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<SourceUpdates> ReadAsync(string imageFile, int index, string folder, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var open = 0;
        try
        {
            ImageUpdates? recovery = null;
            int? build = null;
            var edition = await ReadImageAsync(imageFile, index, "edition", $"install.wim #{index}", async mount =>
            {
                build = await ImageVersionReader.ReadBuildAsync(inventory, mount, cancellationToken).ConfigureAwait(false);
                var file = Combine(mount, ImagePaths.WinRE);
                recovery = File.Exists(file) ? await ReadImageAsync(file, 1, "winre", "WinRE", null).ConfigureAwait(false) : null;
            }).ConfigureAwait(false);
            var boot = Path.Combine(Path.GetDirectoryName(imageFile) ?? string.Empty, "boot.wim");
            var setup = File.Exists(boot) ? await ReadImageAsync(boot, 2, "boot", "boot.wim #2", null).ConfigureAwait(false) : null;
            return new SourceUpdates(edition, recovery, setup) { InstalledBuild = build };
        }
        finally
        {
            // Une image que DISM n'a pas pu démonter garde son dossier : son contenu n'est pas à supprimer.
            if (open == 0)
            {
                FileTree.Delete(folder);
            }
        }

        async Task<ImageUpdates> ReadImageAsync(string file, int number, string name, string label, Func<string, Task>? inside)
        {
            progress?.Invoke($"Lecture de {label}");
            var mount = Path.Combine(folder, name);
            Directory.CreateDirectory(mount);
            await dism.MountAsync(file, number, mount, readOnly: true, null, cancellationToken).ConfigureAwait(false);
            open++;
            try
            {
                var updates = await ImageUpdates.ReadAsync(label, mount, inventory, cancellationToken).ConfigureAwait(false);
                if (inside is not null)
                {
                    await inside(mount).ConfigureAwait(false);
                }

                return updates;
            }
            finally
            {
                await dism.UnmountAsync(mount, commit: false, null, CancellationToken.None).ConfigureAwait(false);
                open--;
            }
        }
    }

    private static string Combine(string root, string relative) => Path.Combine([root, .. relative.Split('\\')]);
}
