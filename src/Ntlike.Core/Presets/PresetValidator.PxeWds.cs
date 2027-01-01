using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Deployment.Network;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>iPXE servi par WDS (<c>deployment.pxe.wds</c>).</summary>
        private void CheckPxeWds(PxeOptions pxe)
        {
            if (!pxe.DhcpServers.HasFlag(DhcpServerKinds.Wds))
            {
                return;
            }

            const string root = "deployment.pxe.wds";
            var options = pxe.Wds;
            if (Has(options.BootFiles) && !IpxePrograms.IsSource(options.BootFiles))
            {
                Error("NTL-PXE-133", root + ".bootFiles", $"Origine {Show(options.BootFiles)} : dossier, archive, http, https ou tftp attendu.");
            }

            if (options.MenuSeconds is < 0)
            {
                Error("NTL-PXE-134", root + ".menuSeconds", "Durée négative.");
            }

            if (Has(options.WebFolder) && options.WebFolder.Any(c => char.IsControl(c) || c is '"' or '<' or '>' or '|' or '?' or '*'))
            {
                Error("NTL-PXE-137", root + ".webFolder", $"Dossier impossible : {Show(options.WebFolder)}.");
            }

            if (IpxePrograms.Files(PxeBootFiles.FromPreset(pxe)).Count == 0)
            {
                Warning("NTL-PXE-139", "deployment.pxe.biosBootFile", "Aucun programme iPXE : WDS garde les siens.");
            }

            if (PxeSettings.FromPreset(P)?.Wds is not { } wds)
            {
                return;
            }

            if (!wds.HasScript)
            {
                Warning("NTL-PXE-132", "deployment.pxe.ipxeBootFile", "Aucun script iPXE : les postes n'ont que l'entrée Windows et leur disque.");
            }

            if (!options.Iis)
            {
                return;
            }

            if (wds.WebUrl is not null)
            {
                if (wds.WebUrl.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-PXE-138", root + ".iis", "Adresse https : le site d'IIS et son certificat doivent déjà exister.");
                }
            }
            else if (!IpxePrograms.Files(PxeBootFiles.FromPreset(pxe), wds.HasWindows).Any(f => f.Address is not null))
            {
                // Sans programme UEFI ni entrée Windows, aucune image de WDS ne passe par le web.
                if (LinuxNetworkSettings.IsRequested(P))
                {
                    Warning("NTL-PXE-136", root + ".iis", "Fichiers envoyés au serveur FOG : IIS n'a rien à publier.");
                }
                else
                {
                    Warning("NTL-PXE-135", root + ".iis", "Aucune adresse web dans ce preset : IIS n'a rien à publier.");
                }
            }
        }
    }
}
