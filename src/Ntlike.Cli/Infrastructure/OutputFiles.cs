using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli;

/// <summary>Écriture des fichiers demandés par <c>-o|--output</c>.</summary>
internal static class OutputFiles
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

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

    /// <summary>
    /// Comme <see cref="WriteBytes"/>, d'un seul coup : un programme qui lit le fichier au même moment en a l'ancien contenu ou le nouveau,
    /// jamais une moitié.
    /// </summary>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public static string ReplaceBytes(string path, byte[] bytes, bool sensitive = false) => Write(path, full =>
    {
        // Un lien reste un lien : c'est son fichier qui change.
        var target = File.Exists(full) ? new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full : full;
        var temporary = $"{target}.{Path.GetRandomFileName()}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            var exists = File.Exists(target);
            if (!OperatingSystem.IsWindows() && (sensitive || exists))
            {
                options.UnixCreateMode = OwnerOnly;
            }

            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows() && !sensitive && exists)
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
            }

            FileTree.Replace(temporary, target);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    });

    private static void WriteAll(string path, byte[] bytes, bool sensitive)
    {
        if (!sensitive || OperatingSystem.IsWindows())
        {
            // Sous Windows, les droits sont ceux du dossier.
            File.WriteAllBytes(path, bytes);
            return;
        }

        if (File.Exists(path))
        {
            File.SetUnixFileMode(path, OwnerOnly);
        }

        using var stream = new FileStream(path, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = OwnerOnly });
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
