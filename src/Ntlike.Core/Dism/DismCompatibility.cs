using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism;

/// <summary>
/// Compatibilité entre la version de dism.exe et celle des images servies : Microsoft ne prend en charge que les images
/// de la même version que DISM ou plus anciennes.
/// <para>
/// Les versions de Windows livrées par « paquet d'activation » (enablement package) partagent le magasin de composants et
/// les mises à jour de leur build de base : une image 25H2 (build 26200) est servie par le DISM de la build 26100, dont le
/// dism.exe garde d'ailleurs la version de fichier 10.0.26100 sur un poste 25H2. La comparaison porte donc sur les
/// builds de base (<see cref="ServicingBaseBuild"/>), pas sur les builds affichées.
/// </para>
/// </summary>
public static class DismCompatibility
{
    /// <summary>Familles de builds servies par la même base : build de base et dernière build de la famille.</summary>
    private static readonly (int Base, int Last)[] Families =
    [
        // Windows 10 1903 et 1909 (18363).
        (18362, 18363),

        // Windows 10 2004, 20H2 (19042), 21H1 (19043), 21H2 (19044) et 22H2 (19045).
        (19041, 19045),

        // Windows 11 22H2, 23H2 (22631) et canal Bêta (22635).
        (22621, 22635),

        // Windows 11 24H2, 25H2 (26200) et canaux Insider qui en dérivent (26120, 26220, 26300). La plateforme suivante
        // commence à 27xxx (Canary) et 28000 (26H1).
        (26100, 26999),
    ];

    /// <summary>
    /// Build de base dont dépend la maintenance d'une image : 26100 pour 26200 (25H2), 22621 pour 22631 (23H2), 19041 pour
    /// 19045 (22H2)… ; la build elle-même si elle n'est pas livrée par paquet d'activation.
    /// </summary>
    public static int ServicingBaseBuild(int build)
    {
        foreach (var (first, last) in Families)
        {
            if (build >= first && build <= last)
            {
                return first;
            }
        }

        return build;
    }

    /// <summary>
    /// Vrai si ce DISM prend en charge une image de cette build (même base de maintenance, ou image plus ancienne) ; null
    /// si l'une des deux versions est inconnue.
    /// </summary>
    public static bool? Supports(Version? dismVersion, int? imageBuild)
    {
        if (dismVersion is not { Build: > 0 } || imageBuild is not > 0)
        {
            return null;
        }

        return ServicingBaseBuild(dismVersion.Build) >= ServicingBaseBuild(imageBuild.Value);
    }

    /// <summary>Build d'une édition : celle lue par <c>Get-ImageInfo</c>, sinon celle de sa version (<c>10.0.26100</c>), sinon null.</summary>
    public static int? BuildOf(WimImageInfo? info)
    {
        if (info is null)
        {
            return null;
        }

        if (info.Build is > 0)
        {
            return info.Build;
        }

        return Version.TryParse(info.Version, out var version) && version.Build > 0 ? version.Build : null;
    }
}
