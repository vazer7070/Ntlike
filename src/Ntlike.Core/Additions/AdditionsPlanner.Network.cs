using System.Text.Json;
using Ntlike.Core.Catalog;
using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Additions;

/// <summary>Cartes réseau, serveur mandataire et lecteurs réseau.</summary>
public static partial class AdditionsPlanner
{
    private sealed partial class Builder
    {
        /// <summary>
        /// Un seul script, gardé sur le poste : la passe specialize le lance quand NTLike écrit le fichier de réponses
        /// (<see cref="NetworkAdapters.Command"/>), la post-installation le relance juste après le nom de l'ordinateur.
        /// </summary>
        private void AddNetworkAdapters(IReadOnlyList<NetworkAdapterAddition> items)
        {
            var valid = Valid(items, "networkAdapters", a => a.Enabled, AdditionChecks.Adapter).Select(v => v.Item).ToList();
            foreach (var issue in AdditionChecks.AdaptersTogether(context.Preset, "additions.networkAdapters"))
            {
                context.AddOnce(issue);
            }

            if (valid.Count == 0)
            {
                return;
            }

            _files.Add(NetworkScript(
                NetworkAdapters.ScriptName,
                NetworkAdapters.Script(valid, NetworkAdapters.Answered(context.Preset.Unattend), context.Preset.PostSetup.LogDirectory, EmbeddedTemplates.ReadText("Additions/NetworkAdapters.ps1")),
                "Script des cartes réseau"));
            AddHook("Cartes réseau", "NetworkAdapters", order: -90, secret: false, PostSetupHookStage.Early);
        }

        private void AddProxy(ProxyAddition? proxy)
        {
            if (proxy is null || Failed(AdditionChecks.Proxy(proxy, "additions.proxy")))
            {
                return;
            }

            var server = string.IsNullOrWhiteSpace(proxy.Server) ? null : proxy.Server.Trim().TrimEnd(';');
            var script = string.IsNullOrWhiteSpace(proxy.AutoConfigUrl) ? null : proxy.AutoConfigUrl.Trim();
            if (server is null && script is null)
            {
                return;
            }

            var exceptions = server is null ? string.Empty : string.Join(';', (proxy.Exceptions ?? []).Select(e => e.Trim()));
            const string Settings = @"\Microsoft\Windows\CurrentVersion\Internet Settings";
            var operations = new List<RegistryOperation>();
            var machine = proxy.Scope == ProxyScope.Machine;
            foreach (var key in machine ? new[] { @"HKLM\SOFTWARE" + Settings, @"HKLM\SOFTWARE\WOW6432Node" + Settings } : [@"HKCU\Software" + Settings])
            {
                operations.Add(RegistryOperation.SetDword(key, "ProxyEnable", server is null ? 0u : 1u));
                if (server is not null)
                {
                    operations.Add(RegistryOperation.SetString(key, "ProxyServer", server));
                }

                if (exceptions.Length > 0)
                {
                    operations.Add(RegistryOperation.SetString(key, "ProxyOverride", exceptions));
                }

                if (script is not null)
                {
                    operations.Add(RegistryOperation.SetString(key, "AutoConfigURL", script));
                }
            }

            if (machine)
            {
                // Stratégie « Paramètres machine de serveur proxy » : les réglages de l'ordinateur remplacent ceux de chaque compte.
                operations.Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Policies" + Settings, "ProxySettingsPerUser", 0));
                AddHook("Serveur mandataire", "Proxy", order: -80, secret: false, PostSetupHookStage.Early, ("ntlProxy", new PsObject(
                    ("Server", server),
                    ("Exceptions", exceptions.Length == 0 ? null : exceptions),
                    ("AutoConfigUrl", script),
                    ("Settings", JsonSerializer.Serialize(new { Proxy = server ?? string.Empty, ProxyBypass = exceptions, AutoconfigUrl = script ?? string.Empty, AutoDetect = false })))));
            }

            _registry.Add(operations, "additions.proxy", forwardSlashIsSeparator: false, comment: "Serveur mandataire");
        }

        private void AddNetworkDrives(IReadOnlyList<NetworkDriveAddition> items)
        {
            foreach (var issue in AdditionChecks.DrivesTogether(items, "additions.networkDrives"))
            {
                context.AddOnce(issue);
            }

            var drives = new List<object?>();
            var passwords = new List<object?>();
            var letters = new HashSet<char>();
            foreach (var (item, path) in Valid(items, "networkDrives", d => d.Enabled, AdditionChecks.Drive))
            {
                var letter = NetworkDrives.Letter(item.Letter)!.Value;
                if (!letters.Add(letter))
                {
                    continue;
                }

                var account = string.IsNullOrWhiteSpace(item.Account) ? null : item.Account.Trim();
                if (account is not null && item.Password is { IsEmpty: false })
                {
                    if (context.ResolveSecret(item.Password, $"Mot de passe de {account} ({letter}:)", path + ".password") is not { } password)
                    {
                        continue;
                    }

                    passwords.Add(new PsObject(("Index", drives.Count), ("Password", password)));
                }

                drives.Add(new PsObject(
                    ("Index", drives.Count),
                    ("Letter", letter.ToString()),
                    ("Path", item.Path.Trim()),
                    ("Label", string.IsNullOrWhiteSpace(item.Label) ? null : item.Label.Trim()),
                    ("Account", account),
                    ("Once", item.Mode == NetworkDriveMode.Once)));
            }

            if (drives.Count == 0)
            {
                return;
            }

            _files.Add(NetworkScript(NetworkDrives.ScriptName, NetworkDrives.Script(drives, EmbeddedTemplates.ReadText("Additions/NetworkDrives.ps1")), "Script des lecteurs réseau"));

            // Deux extraits : celui des mots de passe ne contient aucun des mots qui font journaliser un script par Windows.
            Hook("Mots de passe des lecteurs réseau", "NetworkDrivePasswords", order: 44, secret: true, ("ntlPasswords", passwords));
            AddHook("Lecteurs réseau", "NetworkDrives", order: 45, secret: false, PostSetupHookStage.Early, ("ntlTask", ScheduledTasks.BuildNetworkDrivesXml()));
        }

        private WriteTextFileAction NetworkScript(string name, string content, string description) =>
            new(context.InImage(PayloadConventions.InImage(NetworkAdapters.Folder, name)), content) { Description = description, Encoding = TextFileEncoding.Utf8Bom };
    }
}
