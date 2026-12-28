using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Ouvre les connexions au serveur FOG ; remplacé dans les tests.</summary>
public class FogConnector
{
    /// <summary>Client de l'API.</summary>
    public virtual Task<FogApiClient> ConnectAsync(FogApiClientOptions options, CancellationToken cancellationToken) =>
        FogApiClient.CreateAsync(options, cancellationToken);

    /// <summary>Session de l'interface web avec le compte du preset ; null s'il n'en donne pas.</summary>
    public virtual Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) =>
        FogWebSession.FromPresetAsync(publish, options, null, cancellationToken);

    /// <summary>Accès SSH au serveur FOG du preset ; null s'il n'est pas activé.</summary>
    /// <param name="fog">Options FOG du preset.</param>
    /// <param name="secrets">Résolution des secrets.</param>
    /// <param name="factory">Service de l'application, ou null.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<IFogServerShell?> OpenShellAsync(FogOptions fog, ISecretResolver secrets, IFogServerShellFactory? factory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return !fog.Ssh.Enabled || FogSshSettings.FromPreset(fog) is not { } settings ? null
            : factory is not null ? await factory.ConnectAsync(settings, secrets, cancellationToken).ConfigureAwait(false)
            : await FogServerShell.ConnectAsync(settings, secrets, cancellationToken).ConfigureAwait(false);
    }
}
