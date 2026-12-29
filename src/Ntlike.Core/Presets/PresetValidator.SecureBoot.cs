using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.SecureBoot;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Supports, kit et PXE que les ordinateurs du preset refuseraient (<c>secureBoot</c>).</summary>
        private void CheckSecureBoot()
        {
            if (P.SecureBoot is { } options)
            {
                if (options.Revoke2011 && P.Output is { CreateIso: true, IsoBootCertificate: IsoBootCertificate.Pca2011 })
                {
                    Warning(SecureBootIssues.RevokedMedia, "output.isoBootCertificate", "L'ISO signée en 2011 ne démarrera plus les PC qui ont révoqué 2011.");
                }

                if (options.Revoke2011 && Network is { Enabled: true, UseBootEx: false })
                {
                    Warning(SecureBootIssues.RevokedKit, "deployment.network.useBootEx", "Kit réseau sans fichiers de démarrage 2023 : le PC installé ne démarrerait plus une fois 2011 révoqué.");
                }

                if (options.Revoke2011 && Network is { Enabled: true, BootCertificate: IsoBootCertificate.Pca2011 })
                {
                    Warning(SecureBootIssues.RevokedKit, "deployment.network.bootCertificate", "Le kit réseau signé en 2011 ne démarrera plus les PC qui ont révoqué 2011.");
                }
                else if (options.Revoke2011 && Network is { Enabled: true, BootCertificate: IsoBootCertificate.Auto, KitImageSource: not NetworkKitImageSource.None })
                {
                    Warning(SecureBootIssues.RevokedKit, "deployment.network.bootCertificate", "Le kit réseau garde le chargeur d'origine : s'il est de 2011, il ne démarrera plus les PC qui ont révoqué 2011.");
                }

                if (options.ApplySvn && !options.Revoke2011)
                {
                    Warning(SecureBootIssues.MissingStep, "secureBoot.applySvn", "SVN sans révocation de 2011 : refusé sur un PC qui ne l'a pas déjà révoqué.");
                }
                else if (options.Revoke2011 && !options.Deploy2023)
                {
                    Warning(SecureBootIssues.MissingStep, "secureBoot.revoke2011", "Révocation sans les certificats de 2023 : refusée sur un PC qui ne les a pas déjà.");
                }
            }

            if (Deploy?.Pxe is { Enabled: true } pxe && PxeBootFiles.FromPreset(pxe) is { } files)
            {
                foreach (var (name, file) in new[] { ("uefiX64BootFile", files.UefiX64), ("uefiArm64BootFile", files.UefiArm64) })
                {
                    if (file is not null && PxeDiagnostic.IsUnsigned(file))
                    {
                        Warning(SecureBootIssues.UnsignedPxe, "deployment.pxe." + name, $"{Show(file)} n'est pas signé : Secure Boot le refuse.", "Fichier signé de FOG : " + (name[4] == 'X' ? PxeBootFiles.FogUefiX64 : PxeBootFiles.FogUefiArm64));
                    }
                }
            }
        }
    }
}
