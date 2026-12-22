using Ntlike.Core.Security;

namespace Ntlike.App.Services.Deploy;

/// <summary>
/// Résolution des secrets depuis n'importe quel fil : un secret « demandé » ouvre sa saisie sur le fil de l'interface, qui reste
/// libre pendant l'opération.
/// </summary>
internal sealed class FogUiSecrets(ISecretResolver inner, IUiDispatcher dispatcher) : ISecretResolver
{
    public string? Resolve(SecretValue? secret, string purpose)
    {
        if (dispatcher.CheckAccess())
        {
            return inner.Resolve(secret, purpose);
        }

        string? value = null;
        dispatcher.InvokeAsync(() => value = inner.Resolve(secret, purpose)).GetAwaiter().GetResult();
        return value;
    }
}
