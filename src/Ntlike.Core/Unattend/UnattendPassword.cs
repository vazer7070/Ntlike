using System.Text;

namespace Ntlike.Core.Unattend;

/// <summary>Élément de mot de passe d'un fichier de réponses (détermine le suffixe de l'encodage).</summary>
public enum UnattendPasswordKind
{
    /// <summary><c>LocalAccount/Password</c> et <c>AutoLogon/Password</c> : suffixe <c>Password</c>.</summary>
    Password,

    /// <summary><c>UserAccounts/AdministratorPassword</c> : suffixe <c>AdministratorPassword</c>.</summary>
    AdministratorPassword,
}

/// <summary>
/// Masquage des mots de passe d'un fichier de réponses (<c>PlainText=false</c>) : base64 de l'UTF-16 LE du mot de passe
/// suivi du nom de l'élément. Ce n'est <b>pas</b> un chiffrement : n'importe qui peut décoder la valeur. Seuls les mots
/// de passe des comptes locaux, de l'administrateur intégré et de la connexion automatique peuvent être masqués ; ceux
/// de la jonction au domaine et de WDS restent en clair.
/// </summary>
public static class UnattendPassword
{
    /// <summary>Suffixe ajouté au mot de passe avant encodage.</summary>
    public static string Suffix(UnattendPasswordKind kind) =>
        kind == UnattendPasswordKind.AdministratorPassword ? "AdministratorPassword" : "Password";

    /// <summary>Valeur masquée : <c>Base64(UTF-16LE(motDePasse + suffixe))</c>.</summary>
    public static string Encode(string password, UnattendPasswordKind kind = UnattendPasswordKind.Password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(password + Suffix(kind)));
    }

    /// <summary>Retrouve le mot de passe d'une valeur masquée ; faux si la valeur n'est pas un encodage valide pour ce type.</summary>
    public static bool TryDecode(string value, UnattendPasswordKind kind, out string password)
    {
        password = string.Empty;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length % 2 != 0)
        {
            return false;
        }

        var text = Encoding.Unicode.GetString(bytes);
        var suffix = Suffix(kind);
        if (!text.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        password = text[..^suffix.Length];
        return true;
    }
}
