namespace Ntlike.Core.Registry;

/// <summary>Ruche d'une image restée chargée après l'arrêt brutal de DISM ou de NTLike : son fichier, verrouillé, empêche le démontage.</summary>
/// <param name="Root">Racine, sous HKLM.</param>
/// <param name="File">Fichier de la ruche, en chemin NT.</param>
internal sealed record InterruptedHive(string Root, string File)
{
    /// <summary>Ruches dont le fichier est dans ce dossier de montage.</summary>
    public static IReadOnlyList<InterruptedHive> Find(IRegistryEditor registry, string mountDirectory)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return
        [
            .. registry.GetValueNames(OfflineHives.LoadedHivesKey)
                .Select(OfflineHives.InterruptedRoot).OfType<string>()
                .Select(root => new InterruptedHive(root, registry.ReadString(OfflineHives.LoadedHivesKey, OfflineHives.LoadedHiveValueName(root)) ?? string.Empty))
                .Where(hive => OfflineHives.IsLoadedFrom(hive.File, mountDirectory)),
        ];
    }
}
