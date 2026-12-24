using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Wds;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Pilotes par modèle (<c>deployment.fog.modelDrivers</c>).</summary>
        private void CheckFogModelDrivers()
        {
            if (Fog is not { Enabled: true } fog)
            {
                return;
            }

            if (fog.ModelDrivers is { Enabled: true } drivers)
            {
                const string root = "deployment.fog.modelDrivers";
                var active = false;
                foreach (var (i, model) in Items(drivers.Models))
                {
                    if (!model.Enabled)
                    {
                        continue;
                    }

                    active = true;
                    if (!Has(model.Model))
                    {
                        Error("NTL-FOG-137", Index(root + ".models", i) + ".model", "Nom du modèle vide.");
                    }

                    if (!Has(model.Path) && model.Pack is { Enabled: true } pack)
                    {
                        CheckDriverPack(pack, Index(root + ".models", i) + ".pack");
                    }
                    else if (!Has(model.Path))
                    {
                        Error("NTL-FOG-138", Index(root + ".models", i) + ".path", "Dossier des pilotes vide.");
                    }
                }

                if (!active)
                {
                    Warning("NTL-FOG-139", root + ".models", "Pilotes par modèle sans aucun modèle : sans effet.");
                }

                if (!IsServerDirectory(drivers.ServerDirectory))
                {
                    Error("NTL-FOG-140", root + ".serverDirectory", $"Dossier du serveur {Show(drivers.ServerDirectory)} : chemin absolu attendu (/images/drivers).");
                }
            }
        }

        /// <summary>Accès SSH au serveur (<c>deployment.fog.ssh</c>) ; une installation de Linux par le réseau s'en sert aussi sans FOG.</summary>
        private void CheckFogServerSsh()
        {
            if (Fog is { Ssh: { Enabled: true } ssh } fog && (fog.Enabled || (LinuxNetworkSettings.IsRequested(P) && Deploy!.Pxe.Linux.Publish)))
            {
                CheckFogSsh(ssh, "deployment.fog.ssh", "serveur FOG");
            }
        }

        private void CheckFogSsh(FogSshOptions ssh, string root, string machine)
        {
            if (Has(ssh.Host) && !WdsPlanner.HostName().IsMatch(ssh.Host.Trim()) && !System.Net.IPAddress.TryParse(ssh.Host.Trim(), out _))
            {
                Error("NTL-FOG-141", root + ".host", $"Serveur SSH {Show(ssh.Host)} : nom ou adresse IP attendu.");
            }

            if (ssh.Port is < 1 or > 65535)
            {
                Error("NTL-FOG-142", root + ".port", $"Port {Number(ssh.Port)} : 1 à 65535 attendu.");
            }

            if (!Has(ssh.UserName))
            {
                Warning("NTL-FOG-143", root + ".userName", $"Sans compte SSH, rien n'est envoyé au {machine}.");
            }
            else if (!Has(ssh.KeyFile) && !IsSet(ssh.Password))
            {
                Warning("NTL-FOG-143", root + ".password", $"Le {machine} refusera sans doute un compte SSH sans mot de passe ni clé.");
            }

            if (!Has(ssh.HostKeyFingerprint))
            {
                Report(IssueSeverity.Warning, "NTL-FOG-144", root + ".hostKeyFingerprint", $"Rien n'est envoyé avant l'enregistrement de l'empreinte SSH du {machine}.", "La première connexion l'affiche ; sur le serveur : ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub");
            }
            else if (FogServerShell.NormalizeFingerprint(ssh.HostKeyFingerprint) is null)
            {
                Error("NTL-FOG-145", root + ".hostKeyFingerprint", "Empreinte SSH : « SHA256: » suivi de 43 caractères attendu.");
            }
        }

        /// <summary>Dossier Linux absolu, sous la racine, sans <c>..</c>.</summary>
        private static bool IsServerDirectory(string? value)
        {
            var path = value?.Trim().Replace('\\', '/') ?? string.Empty;
            return path.Length is > 1 and <= 4096
                && path[0] == '/'
                && path.Trim('/').Length > 0
                && !path.Any(char.IsControl)
                && !path.Split('/').Any(p => p is "." or "..");
        }
    }
}
