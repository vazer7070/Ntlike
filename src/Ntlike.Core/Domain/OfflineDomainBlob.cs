using System.Text;

namespace Ntlike.Core.Domain;

/// <summary>Encodage détecté d'un fichier de blob de jonction hors ligne.</summary>
public enum OfflineBlobEncoding
{
    /// <summary>Contenu illisible ou vide.</summary>
    Unknown,

    /// <summary>UTF-16 LE (avec ou sans BOM) : format écrit par <c>djoin /provision /savefile</c>.</summary>
    Utf16LittleEndian,

    /// <summary>UTF-16 BE avec BOM (fichier réenregistré par un éditeur).</summary>
    Utf16BigEndian,

    /// <summary>UTF-8 avec BOM (fichier réenregistré par un éditeur).</summary>
    Utf8WithBom,

    /// <summary>ASCII / UTF-8 sans BOM (ex. sortie de <c>djoin /provision /printblob</c> redirigée dans un fichier).</summary>
    Ascii,
}

/// <summary>Résultat de la lecture d'un fichier de blob de jonction hors ligne.</summary>
/// <param name="Blob">Blob base64 normalisé (sans espaces, sauts de ligne ni caractère nul), ou null s'il est invalide.</param>
/// <param name="Encoding">Encodage détecté du fichier.</param>
/// <param name="Error">Raison de l'invalidité (français), ou null si le blob est valide.</param>
public sealed record OfflineBlobContent(string? Blob, OfflineBlobEncoding Encoding, string? Error)
{
    /// <summary>Le blob est utilisable.</summary>
    public bool IsValid => Blob is not null;

    /// <summary>Résumé sans le contenu (le blob contient le secret du compte ordinateur).</summary>
    public override string ToString() => IsValid ? $"Blob de jonction ({Encoding}, {Blob!.Length} caractères)" : $"Blob invalide : {Error}";
}

/// <summary>
/// Lecture des blobs de jonction hors ligne produits par <c>djoin.exe /provision</c>. Le fichier de <c>/savefile</c> est
/// du texte base64 encodé en UTF-16 LE, souvent sans BOM et terminé par un caractère nul ; la sortie de <c>/printblob</c>
/// est du base64 ASCII. Le blob contient le mot de passe du compte ordinateur : il ne doit jamais être journalisé.
/// </summary>
public static class OfflineDomainBlob
{
    /// <summary>Taille maximale acceptée d'un fichier de blob (1 Mo ; un blob usuel fait quelques kilo-octets).</summary>
    public const int MaxFileSizeBytes = 1024 * 1024;

    /// <summary>Taille minimale, en octets décodés, d'un blob plausible (domaine, compte ordinateur, SID et secret).</summary>
    public const int MinDecodedLength = 64;

    /// <summary>Décode le contenu d'un fichier de blob : détecte l'encodage, puis normalise et valide le base64.</summary>
    /// <param name="bytes">Octets du fichier.</param>
    public static OfflineBlobContent Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0)
        {
            return new OfflineBlobContent(null, OfflineBlobEncoding.Unknown, "le fichier est vide");
        }

        if (bytes.Length > MaxFileSizeBytes)
        {
            return new OfflineBlobContent(null, OfflineBlobEncoding.Unknown, $"le fichier dépasse {MaxFileSizeBytes / 1024} Ko");
        }

        var (text, encoding) = Decode(bytes);
        var blob = Normalize(text, out var error);
        return new OfflineBlobContent(blob, encoding, error);
    }

    /// <summary>
    /// Normalise un blob déjà décodé en texte (ex. <see cref="Unattend.UnattendRequest.OfflineDomainBlob"/>) : retire les
    /// espaces, sauts de ligne et caractères nuls, puis vérifie qu'il s'agit d'un base64 valide et plausible.
    /// Retourne null si la valeur est absente ou invalide.
    /// </summary>
    public static string? Normalize(string? text) => Normalize(text, out _);

    /// <summary>Comme <see cref="Normalize(string?)"/>, avec la raison de l'invalidité.</summary>
    public static string? Normalize(string? text, out string? error)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "le blob est vide";
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\0' or '\uFEFF' || char.IsWhiteSpace(c))
            {
                continue;
            }

            builder.Append(c);
        }

        var blob = builder.ToString();
        if (blob.Length == 0)
        {
            error = "le blob est vide";
            return null;
        }

        if (blob.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')))
        {
            error = "le contenu n'est pas du base64 (fichier produit par djoin /provision /savefile ou /printblob attendu)";
            return null;
        }

        var buffer = new byte[(blob.Length * 3 / 4) + 3];
        if (blob.Length % 4 != 0 || !Convert.TryFromBase64String(blob, buffer, out var decoded))
        {
            error = "le base64 du blob est tronqué ou mal formé";
            return null;
        }

        if (decoded < MinDecodedLength)
        {
            error = $"le blob est trop court ({decoded} octets) pour être un blob de jonction hors ligne";
            return null;
        }

        error = null;
        return blob;
    }

    /// <summary>Détecte l'encodage (BOM, sinon heuristique UTF-16 LE sans BOM) et décode le texte.</summary>
    internal static (string Text, OfflineBlobEncoding Encoding) Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..])
        {
            return (Encoding.Unicode.GetString(bytes, 2, (bytes.Length - 2) & ~1), OfflineBlobEncoding.Utf16LittleEndian);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, (bytes.Length - 2) & ~1), OfflineBlobEncoding.Utf16BigEndian);
        }

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), OfflineBlobEncoding.Utf8WithBom);
        }

        if (LooksLikeUtf16LittleEndian(bytes))
        {
            return (Encoding.Unicode.GetString(bytes, 0, bytes.Length & ~1), OfflineBlobEncoding.Utf16LittleEndian);
        }

        return (Encoding.ASCII.GetString(bytes), OfflineBlobEncoding.Ascii);
    }

    /// <summary>Texte base64 en UTF-16 LE sans BOM : octets impairs nuls, octets pairs ASCII (au moins deux caractères).</summary>
    private static bool LooksLikeUtf16LittleEndian(byte[] bytes)
    {
        if (bytes.Length < 4)
        {
            return false;
        }

        var length = bytes.Length & ~1;
        var characters = 0;
        for (var i = 0; i < length; i += 2)
        {
            if (bytes[i + 1] != 0 || bytes[i] > 0x7F)
            {
                return false;
            }

            if (bytes[i] != 0)
            {
                characters++;
            }
        }

        return characters >= 2;
    }
}
