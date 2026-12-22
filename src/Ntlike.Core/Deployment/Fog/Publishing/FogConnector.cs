using Ntlike.Core.Presets;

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
}
