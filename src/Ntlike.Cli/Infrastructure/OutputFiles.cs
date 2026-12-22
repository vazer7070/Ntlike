using System.Text;

namespace Ntlike.Cli;

/// <summary>Écriture des fichiers demandés par <c>-o|--output</c>.</summary>
internal static class OutputFiles
{
    /// <summary>UTF-8 sans BOM.</summary>
    public static Encoding Utf8 { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Écrit un texte (dossier créé au besoin, fichier existant remplacé) et retourne le chemin complet.</summary>
    /// <param name="path">Fichier.</param>
    /// <param name="text">Contenu.</param>
    /// <param name="encoding">Encodage, avec son BOM éventuel ; UTF-8 sans BOM par défaut.</param>
    /// <param name="sensitive">Le fichier contient des secrets : voir <see cref="WriteBytes"/>.</param>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public static string WriteText(string path, string text, Encoding? encoding = null, bool sensitive = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        encoding ??= Utf8;
        return WriteBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)], sensitive);
    }

    /// <summary>Écrit des octets (dossier créé au besoin, fichier existant remplacé) et retourne le chemin complet.</summary>
    /// <param name="path">Fichier.</param>
    /// <param name="bytes">Contenu.</param>
    /// <param name="sensitive">Le fichier contient des secrets : hors Windows, il n'est lisible que par son propriétaire.</param>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public static string WriteBytes(string path, byte[] bytes, bool sensitive = false) => Write(path, full => WriteAll(full, bytes, sensitive));

    private static void WriteAll(string path, byte[] bytes, bool sensitive)
    {
        if (!sensitive || OperatingSystem.IsWindows())
        {
            // Sous Windows, les droits sont ceux du dossier.
            File.WriteAllBytes(path, bytes);
            return;
        }

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (File.Exists(path))
        {
            File.SetUnixFileMode(path, ownerOnly);
        }

        using var stream = new FileStream(path, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = ownerOnly });
        stream.Write(bytes);
    }

    /// <summary>Refuse d'écraser un fichier existant, sauf demande explicite.</summary>
    /// <exception cref="CliException">Le fichier existe et <paramref name="force"/> est faux.</exception>
    public static void EnsureCanWrite(string path, bool force)
    {
        var full = HostPaths.ToAbsolute(path);
        if (!force && File.Exists(full))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Le fichier existe déjà : {full}", "Ajoutez --force pour le remplacer.");
        }
    }

    private static string Write(string path, Action<string> write)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = HostPaths.ToAbsolute(path);
        try
        {
            if (Path.GetDirectoryName(full) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            write(full);
            return full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliException(ExitCodes.Error, $"Écriture impossible : {full} ({ex.Message})", inner: ex);
        }
    }
}
