using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Security;

namespace Ntlike.Platform.Windows;

/// <summary>
/// Protecteur DPAPI, portée utilisateur courant (identifiant <c>dpapi-user</c>) : le texte est encodé en UTF-8, chiffré
/// par <see cref="ProtectedData"/> avec une entropie propre à NTLike, et la charge utile stockée dans le preset est le
/// résultat en base64.
/// </summary>
/// <remarks>
/// <para>
/// Seul le même compte Windows, sur le même ordinateur, peut déchiffrer la charge utile : un preset contenant un secret
/// protégé n'est pas portable (utilisez une variable d'environnement ou la saisie à la construction pour un preset
/// partagé). DPAPI n'existe que sous Windows : ailleurs <see cref="IsAvailable"/> est faux et
/// <see cref="Protect"/>/<see cref="Unprotect"/> lèvent <see cref="PlatformNotSupportedException"/>.
/// </para>
/// <para>
/// Le texte clair n'est jamais journalisé ni inclus dans les messages d'erreur ; les tampons d'octets intermédiaires
/// sont effacés après usage (les chaînes .NET, immuables, ne peuvent pas l'être).
/// </para>
/// </remarks>
public sealed class DpapiSecretProtector : ISecretProtector
{
    /// <summary>Identifiant du protecteur enregistré dans <see cref="SecretValue.Protector"/>.</summary>
    public const string UserScopeId = "dpapi-user";

    /// <summary>
    /// Entropie supplémentaire : un autre programme du même utilisateur appelant DPAPI sans elle ne peut pas déchiffrer
    /// les secrets NTLike. Ne jamais la modifier (les presets existants deviendraient illisibles) : changer de version
    /// impose un nouvel identifiant de protecteur.
    /// </summary>
    private static readonly byte[] Entropy = "NTLike.SecretValue/dpapi-user/v1"u8.ToArray();

    /// <inheritdoc />
    public string Id => UserScopeId;

    /// <inheritdoc />
    public bool IsAvailable => OperatingSystem.IsWindows();

    /// <summary>Chiffre <paramref name="plainText"/> et retourne la charge utile en base64.</summary>
    /// <exception cref="PlatformNotSupportedException">Hors Windows.</exception>
    /// <exception cref="CryptographicException">Échec de DPAPI (profil utilisateur non chargé, par exemple).</exception>
    public string Protect(string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        return ProtectCore(plainText);
    }

    /// <summary>Déchiffre une charge utile produite par <see cref="Protect"/> pour le même utilisateur.</summary>
    /// <exception cref="PlatformNotSupportedException">Hors Windows.</exception>
    /// <exception cref="CryptographicException">
    /// Charge utile vide, invalide, altérée ou chiffrée par un autre utilisateur ou sur un autre ordinateur.
    /// </exception>
    public string Unprotect(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        return UnprotectCore(DecodePayload(payload));
    }

    /// <summary>Crée un <see cref="SecretValue"/> protégé (stockage <see cref="SecretStorage.Protected"/>) pour un preset.</summary>
    /// <exception cref="PlatformNotSupportedException">Hors Windows.</exception>
    public SecretValue CreateSecret(string plainText) => SecretValue.FromProtected(UserScopeId, Protect(plainText));

    /// <summary>Décode la charge utile base64 (espaces et retours à la ligne tolérés) ; erreur explicite si elle est inutilisable.</summary>
    internal static byte[] DecodePayload(string payload)
    {
        byte[] data;
        try
        {
            data = Convert.FromBase64String(payload.Trim());
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("La charge utile du secret protégé n'est pas une chaîne base64 valide.", ex);
        }

        if (data.Length == 0)
        {
            throw new CryptographicException("La charge utile du secret protégé est vide.");
        }

        return data;
    }

    [SupportedOSPlatform("windows")]
    private static string ProtectCore(string plainText)
    {
        var clear = Encoding.UTF8.GetBytes(plainText);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    [SupportedOSPlatform("windows")]
    private static string UnprotectCore(byte[] encrypted)
    {
        var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(clear);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    private static PlatformNotSupportedException NotSupported() =>
        new("Le protecteur DPAPI (dpapi-user) n'est disponible que sous Windows.");
}
