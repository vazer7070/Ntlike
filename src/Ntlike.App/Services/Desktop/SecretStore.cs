using System.Security.Cryptography;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Desktop;

/// <summary>Chiffrement des mots de passe et des clés saisis, avant leur écriture dans le preset.</summary>
public sealed class SecretStore
{
    private readonly ISecretProtector? _protector;

    public SecretStore(IEnumerable<ISecretProtector> protectors)
    {
        ArgumentNullException.ThrowIfNull(protectors);
        _protector = protectors.FirstOrDefault(p => p.IsAvailable);
    }

    /// <summary>Un chiffrement fonctionne sur cet ordinateur.</summary>
    public bool CanProtect => _protector is not null;

    /// <summary>Secret chiffré, ou null si le chiffrement échoue : jamais de repli en clair.</summary>
    public SecretValue? Protect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return _protector is null ? null : SecretValue.FromProtected(_protector.Id, _protector.Protect(text));
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
