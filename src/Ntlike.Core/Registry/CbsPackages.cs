using System.Globalization;

namespace Ntlike.Core.Registry;

/// <summary>Bilan du démasquage des paquets CBS d'une ruche SOFTWARE montée.</summary>
/// <param name="Packages">Paquets examinés (sous-clés de <c>Component Based Servicing\Packages</c>).</param>
/// <param name="VisibilityChanged">Paquets dont la valeur <c>Visibility</c> est passée à 1.</param>
/// <param name="OwnersRemoved">Sous-clés <c>Owners</c> supprimées.</param>
/// <param name="Failures">Paquets non modifiés, au format « paquet : raison ».</param>
public sealed record CbsUnhideResult(int Packages, int VisibilityChanged, int OwnersRemoved, IReadOnlyList<string> Failures)
{
    /// <summary>Résumé sur une ligne (mêmes termes que le script exporté).</summary>
    public string Summary => string.Create(
        CultureInfo.InvariantCulture,
        $"Paquets CBS examinés : {Packages} ; Visibility passée à 1 : {VisibilityChanged} ; sous-clés Owners supprimées : {OwnersRemoved}.");

    /// <summary>Raison pour laquelle l'opération entière est en échec (aucun paquet trouvé ou modifiable) ; null si elle a abouti.</summary>
    public string? Error => Packages == 0
        ? "aucun paquet CBS trouvé dans la ruche SOFTWARE de l'image."
        : Failures.Count >= Packages ? $"aucun paquet CBS n'a pu être modifié (premier échec : {Failures[0]})." : null;
}

/// <summary>
/// Paquets CBS d'une image hors ligne (<c>HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages</c>) :
/// un paquet n'est supprimable par DISM que si <c>Visibility</c> vaut 1 et si aucune sous-clé <c>Owners</c> ne le verrouille.
/// </summary>
/// <remarks>
/// La liste des paquets n'est connue qu'à l'exécution. L'exécuteur passe par <see cref="IRegistryEditor.UnhidePackages"/> ;
/// l'export PowerShell utilise le script <see cref="RegistryPlanner.UnhidePackagesTemplate"/>, de même effet.
/// </remarks>
public static class CbsPackages
{
    /// <summary>Clé des paquets, relative à la racine de la ruche SOFTWARE.</summary>
    public const string RelativeKey = @"Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages";

    /// <summary>Valeur DWORD d'un paquet : 1 = visible ; une autre valeur le masque à la maintenance.</summary>
    public const string VisibilityValue = "Visibility";

    /// <summary>Sous-clé d'un paquet qui empêche sa suppression tant qu'elle existe.</summary>
    public const string OwnersKey = "Owners";

    /// <summary>
    /// Problème (en français) d'une clé de montage de ruche, ou null si elle est utilisable : seule la racine d'une ruche
    /// chargée par NTLike (<c>HKLM\NTLIKE_…</c>) est acceptée, le registre de l'ordinateur de construction n'est jamais modifié.
    /// </summary>
    public static string? MountKeyProblem(string? softwareMountKey) =>
        MountName(softwareMountKey) is null
            ? $"clé de montage « {softwareMountKey} » refusée : racine d'une ruche chargée sous HKLM\\{OfflineHives.MountPrefix}* attendue"
            : null;

    /// <summary>Clé complète des paquets de la ruche montée (<c>HKLM\NTLIKE_SOFTWARE\Microsoft\…\Packages</c>).</summary>
    /// <exception cref="ArgumentException">La clé n'est pas la racine d'une ruche chargée par NTLike.</exception>
    public static string PackagesKey(string softwareMountKey) => @"HKLM\" + PackagesSubKey(softwareMountKey);

    /// <summary>Clé des paquets relative à HKLM (<c>NTLIKE_SOFTWARE\Microsoft\…\Packages</c>), pour <see cref="RegistryPlanner.BuildUnhidePackagesScript"/>.</summary>
    /// <exception cref="ArgumentException">La clé n'est pas la racine d'une ruche chargée par NTLike.</exception>
    public static string PackagesSubKey(string softwareMountKey) =>
        MountName(softwareMountKey) is { } name
            ? name + "\\" + RelativeKey
            : throw new ArgumentException(MountKeyProblem(softwareMountKey) + ".", nameof(softwareMountKey));

    /// <summary>
    /// Rend chaque paquet supprimable : <c>Visibility</c> = 1 (REG_DWORD) et suppression de la sous-clé <c>Owners</c>. Un
    /// paquet déjà conforme n'est pas réécrit ; l'échec d'un paquet n'arrête pas les suivants.
    /// </summary>
    /// <param name="registry">Éditeur capable d'énumérer les sous-clés (<see cref="IRegistryEditor.GetSubKeyNames"/>).</param>
    /// <param name="softwareMountKey">Racine de la ruche SOFTWARE montée (<c>HKLM\NTLIKE_SOFTWARE</c>).</param>
    /// <param name="cancellationToken">Vérifié entre deux paquets (l'opération peut être reprise sans risque).</param>
    /// <exception cref="ArgumentException">La clé n'est pas la racine d'une ruche chargée par NTLike.</exception>
    /// <exception cref="InvalidOperationException">La clé des paquets n'existe pas (ruche non chargée).</exception>
    public static CbsUnhideResult Unhide(IRegistryEditor registry, string softwareMountKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var packagesKey = PackagesKey(softwareMountKey);
        if (!registry.KeyExists(packagesKey))
        {
            throw new InvalidOperationException($"Clé introuvable : {packagesKey} (ruche SOFTWARE de l'image non chargée ?).");
        }

        var packages = registry.GetSubKeyNames(packagesKey);
        var visibilityChanged = 0;
        var ownersRemoved = 0;
        var failures = new List<string>();
        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = packagesKey + "\\" + package;
            try
            {
                if (registry.ReadDword(key, VisibilityValue) != 1)
                {
                    Write(registry, RegistryOperation.SetDword(key, VisibilityValue, 1));
                    visibilityChanged++;
                }

                var owners = key + "\\" + OwnersKey;
                if (registry.KeyExists(owners))
                {
                    Write(registry, RegistryOperation.DeleteKey(owners));
                    ownersRemoved++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{package} : {ex.Message}");
            }
        }

        return new CbsUnhideResult(packages.Count, visibilityChanged, ownersRemoved, failures);
    }

    private static void Write(IRegistryEditor registry, RegistryOperation operation)
    {
        var warnings = registry.Apply([operation], verify: true);
        if (warnings.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ; ", warnings));
        }
    }

    /// <summary>Nom de montage (<c>NTLIKE_SOFTWARE</c>) d'une racine de ruche, ou null si la clé n'en est pas une.</summary>
    private static string? MountName(string? key)
    {
        var text = (key ?? string.Empty).Trim().TrimEnd('\\');
        foreach (var root in new[] { @"HKLM\", @"HKEY_LOCAL_MACHINE\" })
        {
            if (!text.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = text[root.Length..];
            return name.Length > OfflineHives.MountPrefix.Length
                   && name.StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase)
                   && !name.Contains('\\')
                   && !name.Any(char.IsControl)
                ? name
                : null;
        }

        return null;
    }
}
