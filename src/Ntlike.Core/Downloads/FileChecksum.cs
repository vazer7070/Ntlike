using System.Security.Cryptography;

namespace Ntlike.Core.Downloads;

/// <summary>Empreinte publiée par un éditeur : sa longueur en dit l'algorithme.</summary>
public static class FileChecksum
{
    /// <summary>Algorithme d'une empreinte hexadécimale ; null si ce n'en est pas une.</summary>
    public static HashAlgorithmName? AlgorithmOf(string? checksum)
    {
        var text = checksum?.Trim();
        return text is null || !text.All(char.IsAsciiHexDigit)
            ? null
            : text.Length switch
            {
                32 => HashAlgorithmName.MD5,
                40 => HashAlgorithmName.SHA1,
                64 => HashAlgorithmName.SHA256,
                96 => HashAlgorithmName.SHA384,
                128 => HashAlgorithmName.SHA512,
                _ => null,
            };
    }

    /// <summary>Nom affiché de l'algorithme (« SHA-256 ») ; null si ce n'est pas une empreinte.</summary>
    public static string? NameOf(string? checksum) => AlgorithmOf(checksum)?.Name switch
    {
        null => null,
        "MD5" => "MD5",
        { } name => "SHA-" + name[3..],
    };

    /// <summary>Rang d'une empreinte entre plusieurs publiées : SHA-256 d'abord, comme pour Windows, MD5 en dernier.</summary>
    internal static int Strength(string checksum) => checksum.Length switch { 64 => 5, 128 => 4, 96 => 3, 40 => 2, 32 => 1, _ => 0 };
}
