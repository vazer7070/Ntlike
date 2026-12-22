using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Pack de constructeur (<c>drivers.packs</c>, <c>deployment.fog.modelDrivers.models[].pack</c>).</summary>
        private void CheckDriverPack(DriverPackReference pack, string path)
        {
            if (!DriverPackResolver.IsDescribed(pack))
            {
                Error("NTL-DRV-020", path + ".model", "Pack de pilotes sans modèle, identifiant ni adresse.");
            }

            var validHash = !Has(pack.Sha256) || (pack.Sha256.Trim() is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit));
            if (!validHash)
            {
                Error("NTL-DRV-022", path + ".sha256", "Empreinte SHA-256 : 64 caractères hexadécimaux attendus.");
            }

            if (Has(pack.OsVersion) && DriverPackOs.Parse(pack.OsVersion) is null)
            {
                Error("NTL-DRV-023", path + ".osVersion", $"Version {Show(pack.OsVersion)} : « 11 24H2 », « 10 » ou « PE 11 » attendu.");
            }

            if (!Has(pack.Address))
            {
                return;
            }

            if (DownloadHttp.ParseAddress(pack.Address) is not { } address)
            {
                Error("NTL-DRV-021", path + ".address", $"Adresse {Show(pack.Address)} : adresse https attendue.");
            }
            else if (!Has(pack.Sha256) && (address.Scheme == Uri.UriSchemeHttp || DriverPack.ExtensionOf(pack.Address) == ".exe"))
            {
                Error("NTL-DRV-024", path + ".sha256", "Empreinte SHA-256 obligatoire pour une adresse http ou un programme.");
            }
        }
    }
}
