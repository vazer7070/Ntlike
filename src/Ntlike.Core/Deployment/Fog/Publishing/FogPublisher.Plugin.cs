using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <content>Extension d'inscription et reconnaissance des postes derrière un dock.</content>
public sealed partial class FogPublisher
{
    private IFogServerShell? _shell;

    private sealed partial class Run
    {
        /// <summary>Installe et active l'extension ; elle précède l'inscription, qui dépend d'elle pour nommer.</summary>
        /// <exception cref="InvalidOperationException">L'extension n'est pas en place, et l'inscription ne peut pas s'en passer.</exception>
        private async Task PluginAsync(Draft draft)
        {
            var known = await FogPluginServer.FindAsync(Client, cancellationToken).ConfigureAwait(false);
            if (await ServerAsync().ConfigureAwait(false) is { } server)
            {
                await InstallPluginAsync(draft, server).ConfigureAwait(false);
            }
            else if (await MissingPluginAsync(known).ConfigureAwait(false) is { } missing)
            {
                if (FogRegistrationPlugin.IsNeeded(Preset))
                {
                    throw new InvalidOperationException(missing);
                }

                draft.Skipped = true;
                draft.Warnings.Add(missing);
                return;
            }
            else
            {
                draft.Warnings.Add("règle non comparée sans accès SSH : après un changement du preset, relancez install.sh");
            }

            await SwitchAsync(draft, FogPluginServer.SystemSetting, "extensions de FOG", true).ConfigureAwait(false);
            if (known?.IsActive != true)
            {
                draft.Changes.Add(new FogPublishChange("extension", "inactive", "active"));
                Needs(FogClasses.Plugin, FogRight.Install);
                if (apply)
                {
                    await FogPluginServer.ActivateAsync(Client, cancellationToken).ConfigureAwait(false);
                }
            }

            await CheckJoinAccountAsync(draft).ConfigureAwait(false);
        }

        /// <summary>Sans accès SSH, raison pour laquelle l'extension n'est pas en place ; null si elle l'est. Un aperçu se fie à ce que FOG en a gardé.</summary>
        private async Task<string?> MissingPluginAsync(FogPluginRow? known)
        {
            if (known is null)
            {
                return "Absente du serveur FOG : activez l'accès SSH, ou lancez install.sh puis activez FOG_PLUGINSYS_ENABLED.";
            }

            return apply && await FogPluginServer.RefusalAsync(Client, known, cancellationToken).ConfigureAwait(false) is { } refusal
                ? $"Refusée par FOG ({refusal}) : activez l'accès SSH, ou relancez install.sh."
                : null;
        }

        /// <summary>L'extension donne aux postes le compte des réglages de FOG : sans lui, le client ne peut pas les joindre.</summary>
        private async Task CheckJoinAccountAsync(Draft draft)
        {
            if (!FogRegistrationPlugin.GivesDomain(Preset))
            {
                return;
            }

            var account = Fog.Publish.ActiveDirectoryDefaults ? JoinUser(Preset.Domain) : (await SettingsAsync().ConfigureAwait(false)).GetValueOrDefault("FOG_AD_DEFAULT_USER")?.Value;
            if (string.IsNullOrWhiteSpace(account))
            {
                draft.Warnings.Add("FOG n'a pas de compte de jonction par défaut : les postes inscrits ne seront pas joints");
            }
        }

        /// <summary>Compare puis installe l'extension et la règle du preset par SSH.</summary>
        private async Task InstallPluginAsync(Draft draft, FogPluginServer server)
        {
            var plugin = FogRegistrationPlugin.FromPreset(Preset, _imageName);
            if (!await server.IsAllowedAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new FogServerShellException("Le compte SSH ne peut pas agir en root sur le serveur FOG (sudo).");
            }

            var installed = await server.ReadAsync(cancellationToken).ConfigureAwait(false);
            draft.Created = installed.Count == 0;
            var outdated = plugin.Hashes().Where(h => !installed.TryGetValue(h.Key, out var hash) || hash != h.Value).Select(h => h.Key).ToList();
            draft.Changes.AddRange(outdated.Select(f => new FogPublishChange(f.StartsWith("config/rules/", StringComparison.Ordinal) ? "règle " + plugin.Slug : f)));
            var replaced = await server.ReplacedAsync(plugin, cancellationToken).ConfigureAwait(false);
            draft.Changes.AddRange(replaced.Select(RemovedRule));
            if (draft.Created)
            {
                draft.Notes.AddRange(plugin.Describe());
            }

            if (apply && outdated.Count + replaced.Count > 0)
            {
                await server.InstallAsync(plugin, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Le preset n'emploie plus l'extension : sa règle est retirée du serveur.</summary>
        private async Task RetirePluginAsync(Draft draft)
        {
            var slug = Fog.Registration.Slug.Trim();
            var isGone = false;
            try
            {
                if (await ServerAsync().ConfigureAwait(false) is not { } server
                    || !(await server.ReadAsync(cancellationToken).ConfigureAwait(false)).ContainsKey($"config/rules/{slug}.php"))
                {
                    return;
                }

                isGone = apply && await server.RemoveAsync(slug, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SecretResolutionException or FogServerShellException)
            {
                // Ce preset ne se sert pas de l'extension : le reste de la publication n'en dépend pas.
                draft.Skipped = true;
                draft.Warnings.Add($"la règle {slug} est peut-être encore sur le serveur. {ex.Message}");
                return;
            }

            draft.Changes.Add(RemovedRule(slug));
            if (isGone)
            {
                await FogPluginServer.DeactivateAsync(Client, cancellationToken).ConfigureAwait(false);
            }
        }

        private static FogPublishChange RemovedRule(string slug) => new("règle " + slug, "en place", "retirée");

        /// <summary>L'extension est active sur ce serveur alors que le preset ne la demande pas : sa règle est peut-être à retirer.</summary>
        private async Task<bool> MayRetirePluginAsync()
        {
            if (!Fog.Registration.Enabled || Fog.Registration.Plugin.Enabled || !Fog.Ssh.Enabled)
            {
                return false;
            }

            try
            {
                return (await FogPluginServer.FindAsync(Client, cancellationToken).ConfigureAwait(false))?.IsActive == true;
            }
            catch (FogApiException)
            {
                // Sans le droit de lire les extensions, une publication qui ne s'en sert pas continue.
                return false;
            }
        }

        private async Task SmbiosIdentityAsync(Draft draft)
        {
            if (Fog.Registration.SmbiosIdentity is { } identity)
            {
                await SettingAsync(draft, FogDocks.IdentitySetting, "identité par le firmware", FogDocks.Value(identity)).ConfigureAwait(false);
            }
        }

        private async Task<FogPluginServer?> ServerAsync()
        {
            owner._shell ??= await owner._openShell(cancellationToken).ConfigureAwait(false);
            return owner._shell is { } shell
                ? new FogPluginServer(shell, string.IsNullOrWhiteSpace(Fog.Ssh.KeyFile) ? owner._secrets.Resolve(Fog.Ssh.Password, "Mot de passe SSH du serveur FOG") : null)
                : null;
        }
    }
}
