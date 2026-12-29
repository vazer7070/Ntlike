using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Registry;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Import;

/// <summary>Noms que Windows, Linux ou un catalogue de NTLike fixent : une organisation qui porte le même mot ne les change pas.</summary>
internal static class KnownNames
{
    /// <summary><c>Europe/Paris</c>, <c>fr-FR</c>, <c>Spooler</c>, <c>Microsoft-Hyper-V-All</c>…</summary>
    public static bool Contains(string text)
    {
        var name = text.Trim();
        return name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)
            || TimeZoneCatalog.Find(name) is not null || LinuxTimeZoneNames.IsKnown(name) || LocaleCatalog.Find(name) is not null || LinuxKeyboardNames.HasLayout(name)
            || ServiceCatalog.Default.FindByServiceName(name) is not null || LinuxServiceCatalog.Default.Find(name) is not null
            || TweakCatalog.Default.Contains(name) || LinuxSettingCatalog.Default.Find(name) is not null || BundleCatalog.Default.Find(name) is not null
            || IsIn(AppxCatalog.Default.Entries, name) || IsIn(CapabilityCatalog.Default.Entries, name) || IsIn(FeatureCatalog.Default.Entries, name) || IsIn(PackageCatalog.Default.Entries, name);
    }

    /// <summary>Un nom de catalogue qui commence par un joker (<c>*.Netflix</c>) laisse passer l'éditeur : il ne prouve rien.</summary>
    private static bool IsIn(IEnumerable<ComponentCatalogEntry> entries, string name) =>
        entries.Any(e => e.NamePatterns.Any(p => p.Length > 0 && p[0] is not ('*' or '?') && Wildcard.IsMatch(name, p)));
}
