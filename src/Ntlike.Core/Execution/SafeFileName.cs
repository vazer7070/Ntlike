namespace Ntlike.Core.Execution;

/// <summary>Nom de fichier Windows sûr dérivé d'un texte quelconque (identifiant d'étape, nom de valeur de registre).</summary>
public static class SafeFileName
{
    /// <summary>Longueur maximale du nom (sans extension).</summary>
    private const int MaxLength = 80;

    /// <summary>Noms de périphériques réservés par Windows, interdits comme nom de fichier (même avec une extension).</summary>
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Caractères ASCII sûrs uniquement (<c>install#1:mount:004</c> → <c>install_1_mount_004</c>), 80 caractères au plus,
    /// noms de périphériques Windows (<c>CON</c>, <c>NUL</c>…) évités.
    /// </summary>
    /// <param name="value">Texte d'origine.</param>
    /// <param name="fallback">Nom retenu si rien d'utilisable ne subsiste.</param>
    public static string From(string value, string fallback)
    {
        ArgumentNullException.ThrowIfNull(value);
        var chars = value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        var name = new string(chars).Trim('.');
        if (name.Length > MaxLength)
        {
            name = name[..MaxLength].TrimEnd('.');
        }

        if (name.Length == 0)
        {
            return fallback;
        }

        return IsReserved(name) ? "_" + name : name;
    }

    /// <summary>Nom de périphérique, seul ou suivi d'une extension (<c>nul.txt</c>) : Windows ne crée pas de fichier de ce nom.</summary>
    public static bool IsReserved(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.IndexOf('.', StringComparison.Ordinal);

        // Windows lit aussi les exposants comme des chiffres : « COM¹ ».
        var device = (dot < 0 ? name : name[..dot]).TrimEnd(' ').Replace('¹', '1').Replace('²', '2').Replace('³', '3');
        return ReservedDeviceNames.Contains(device);
    }
}
