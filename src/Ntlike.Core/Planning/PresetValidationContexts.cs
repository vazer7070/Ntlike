using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Planning;

/// <summary>
/// Contextes de validation des presets construits à partir des catalogues intégrés, partagés par la ligne de commande et
/// l'interface graphique.
/// </summary>
public static class PresetValidationContexts
{
    /// <summary>
    /// Contexte complet : réglages connus (<c>tweaks.json</c>), fuseaux horaires (<c>timezones.json</c>), langues et formats
    /// régionaux (<c>locales.json</c>) et, si l'édition cible est connue, son build et son type (client ou serveur).
    /// </summary>
    /// <param name="targetImage">Édition cible lue par DISM, ou null si elle n'est pas encore connue.</param>
    /// <param name="tweaks">Catalogue de réglages ; null = catalogue intégré.</param>
    public static PresetValidationContext FromCatalogs(WimImageInfo? targetImage = null, TweakCatalog? tweaks = null)
    {
        var catalog = tweaks ?? TweakCatalog.Default;
        return new PresetValidationContext
        {
            IsKnownTweak = catalog.Contains,
            IsKnownTimeZone = id => TimeZoneCatalog.Find(id) is not null,
            IsKnownLocale = tag => LocaleCatalog.Find(tag) is not null,
            TargetBuild = targetImage?.Build,
            TargetIsServer = targetImage?.InstallationType is null ? null : targetImage.IsServer,
        };
    }

    /// <summary>
    /// Contexte complet pour une demande de construction : l'édition cible est la première édition traitée dont les
    /// informations sont connues (<see cref="BuildRequest.KnownImages"/>).
    /// </summary>
    public static PresetValidationContext FromCatalogs(BuildRequest request, TweakCatalog? tweaks = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = PlanBuilder.ResolveEditions(request).Select(e => e.Info).FirstOrDefault(i => i is not null);
        return FromCatalogs(target, tweaks);
    }
}
