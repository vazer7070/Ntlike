using Ntlike.Core.Installed;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Mise à niveau sur place (<c>deployment.upgrade</c>).</summary>
        private void CheckUpgrade()
        {
            if (Deploy?.Upgrade is not { } upgrade)
            {
                return;
            }

            const string root = "deployment.upgrade";
            if (InstalledUpgrade.ReservedArgument(upgrade.Arguments) is { } reserved)
            {
                Error("NTL-HOST-104", root + ".arguments", $"Argument {Show(reserved)} : NTLike le règle déjà.");
            }

            if (!upgrade.Enabled)
            {
                return;
            }

            if (!Has(upgrade.Media))
            {
                Warning("NTL-HOST-102", root + ".media", "Mise à niveau sans support : aucun snapin n'est créé.");
            }
            else if (upgrade.Media!.Trim() is { Length: > 1 } media && media[1] == ':')
            {
                Warning("NTL-HOST-103", root + ".media", "Support sur un lecteur local : chaque ordinateur doit l'avoir.");
            }

            if (Deploy.Fog is not { Enabled: true })
            {
                Report(IssueSeverity.Info, "NTL-HOST-105", root + ".enabled", "Sans FOG, aucun snapin de mise à niveau n'est créé.");
            }
        }
    }
}
