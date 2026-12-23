using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Identity;

/// <summary>
/// Empreintes de <c>/etc/shadow</c>, calculées ici pour qu'aucun mot de passe en clair n'entre dans une image ni dans un fichier de
/// réponses.
/// </summary>
/// <remarks>SHA-512 crypt (<c>$6$</c>) et non yescrypt : toutes les distributions et tous les installeurs l'acceptent (preseed,
/// autoinstall, kickstart, AutoYaST), y compris RHEL 8, Ubuntu 20.04 et Leap 15 dont l'installeur ou la glibc ignore yescrypt.
/// Algorithme : « Unix crypt using SHA-256 and SHA-512 », Ulrich Drepper, domaine public.</remarks>
public static partial class LinuxPasswordHash
{
    /// <summary>Nombre de tours par défaut de la norme ; il n'est alors pas écrit dans l'empreinte.</summary>
    public const int DefaultRounds = 5000;

    private const string Alphabet = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Ordre dans lequel les 64 octets du résultat sont écrits, par groupes de trois ; le dernier octet est seul.</summary>
    private static readonly byte[] Order =
    [
        0, 21, 42, 22, 43, 1, 44, 2, 23, 3, 24, 45, 25, 46, 4, 47, 5, 26, 6, 27, 48, 28, 49, 7, 50, 8, 29, 9, 30, 51, 31, 52, 10, 53, 11,
        32, 12, 33, 54, 34, 55, 13, 56, 14, 35, 15, 36, 57, 37, 58, 16, 59, 17, 38, 18, 39, 60, 40, 61, 19, 62, 20, 41,
    ];

    /// <summary>Empreinte déjà faite : SHA-256, SHA-512, yescrypt, gost-yescrypt, scrypt ou bcrypt.</summary>
    [GeneratedRegex(@"^\$(5|6|7|y|gy|2[abxy])\$[./A-Za-z0-9$=,]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Hash();

    /// <summary>Le texte est déjà une empreinte, à écrire telle quelle.</summary>
    public static bool IsHash(string? value) => value is not null && value.Length >= 40 && Hash().IsMatch(value);

    /// <summary>Empreinte d'un mot de passe, avec un sel aléatoire ; une empreinte est rendue telle quelle.</summary>
    public static string Of(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return IsHash(password) ? password : Sha512(password, RandomNumberGenerator.GetString(Alphabet, 16));
    }

    /// <summary>SHA-512 crypt.</summary>
    /// <param name="password">Mot de passe, encodé en UTF-8.</param>
    /// <param name="salt">Sel ; seuls ses seize premiers caractères comptent.</param>
    /// <param name="rounds">Nombre de tours, de 1 000 à 999 999 999.</param>
    public static string Sha512(string password, string salt, int rounds = DefaultRounds)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        if (salt.Length == 0 || !salt.All(Alphabet.Contains))
        {
            throw new ArgumentException("Sel impossible.", nameof(salt));
        }

        salt = salt.Length > 16 ? salt[..16] : salt;
        rounds = Math.Clamp(rounds, 1000, 999_999_999);
        var key = Encoding.UTF8.GetBytes(password);
        var seed = Encoding.ASCII.GetBytes(salt);

        byte[] alternate = SHA512.HashData([.. key, .. seed, .. key]);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        hash.AppendData(key);
        hash.AppendData(seed);
        hash.AppendData(Repeat(alternate, key.Length));
        for (var bits = key.Length; bits > 0; bits >>= 1)
        {
            hash.AppendData((bits & 1) != 0 ? alternate : key);
        }

        var result = hash.GetHashAndReset();
        for (var i = 0; i < key.Length; i++)
        {
            hash.AppendData(key);
        }

        var p = Repeat(hash.GetHashAndReset(), key.Length);
        for (var i = 0; i < 16 + result[0]; i++)
        {
            hash.AppendData(seed);
        }

        var s = Repeat(hash.GetHashAndReset(), seed.Length);
        for (var i = 0; i < rounds; i++)
        {
            var odd = i % 2 != 0;
            hash.AppendData(odd ? p : result);
            if (i % 3 != 0)
            {
                hash.AppendData(s);
            }

            if (i % 7 != 0)
            {
                hash.AppendData(p);
            }

            hash.AppendData(odd ? result : p);
            result = hash.GetHashAndReset();
        }

        var text = new StringBuilder("$6$");
        if (rounds != DefaultRounds)
        {
            text.Append("rounds=").Append(rounds).Append('$');
        }

        text.Append(salt).Append('$');
        for (var i = 0; i < Order.Length; i += 3)
        {
            Append(text, (result[Order[i]] << 16) | (result[Order[i + 1]] << 8) | result[Order[i + 2]], 4);
        }

        Append(text, result[63], 2);
        return text.ToString();
    }

    private static void Append(StringBuilder text, int value, int count)
    {
        for (; count > 0; count--, value >>= 6)
        {
            text.Append(Alphabet[value & 0x3f]);
        }
    }

    private static byte[] Repeat(byte[] source, int length)
    {
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = source[i % source.Length];
        }

        return result;
    }
}
