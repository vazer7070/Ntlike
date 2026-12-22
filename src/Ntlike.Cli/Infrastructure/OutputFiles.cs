using System.Text;

namespace Ntlike.Cli;

/// <summary>Écriture des fichiers demandés par <c>-o|--output</c>.</summary>
internal static class OutputFiles
{
    /// <summary>UTF-8 sans BOM.</summary>
    public static Encoding Utf8 { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Écrit un texte (dossier créé au besoin, fichier existant remplacé) et retourne le chemin complet.</summary>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public static string WriteText(string path, string text, Encoding? encoding = null) =>
        Write(path, full => File.WriteAllText(full, text, encoding ?? Utf8));

    /// <summary>Écrit des octets (dossier créé au besoin, fichier existant remplacé) et retourne le chemin complet.</summary>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public static string WriteBytes(string path, byte[] bytes) => Write(path, full => File.WriteAllBytes(full, bytes));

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
