using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Pilote livré en <c>.cab</c> : extrait en entier par <c>expand.exe</c> (<c>cabextract</c> hors de Windows).</summary>
public static class DriverCabinet
{
    /// <summary>Le dossier contient déjà un pilote extrait.</summary>
    public static bool IsExtracted(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        return Directory.Exists(folder) && FindInf(folder);
    }

    /// <summary>Extrait des archives dans un dossier, qui n'existe qu'une fois l'extraction réussie.</summary>
    /// <exception cref="DownloadException">Extraction impossible, ou aucun fichier <c>.inf</c>.</exception>
    public static async Task ExtractAsync(
        IReadOnlyList<string> cabinets, string folder, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cabinets);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(tools);
        var temporary = folder + ".partiel";
        try
        {
            Delete(temporary);
            Directory.CreateDirectory(temporary);
            for (var i = 0; i < cabinets.Count; i++)
            {
                // Un dossier par archive : deux paquets peuvent contenir des fichiers de même nom.
                var output = cabinets.Count == 1 ? temporary : Directory.CreateDirectory(Path.Combine(temporary, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName;
                var request = OperatingSystem.IsWindows()
                    ? new ProcessRequest(tools.ExpandPath, $"{CommandLine.QuoteAlways(cabinets[i])} -F:* {CommandLine.QuoteAlways(output)}")
                    : new ProcessRequest("cabextract", $"-q -d {CommandLine.QuoteAlways(output)} {CommandLine.QuoteAlways(cabinets[i])}");
                var result = await runner.RunAsync(request with { Timeout = TimeSpan.FromMinutes(30) }, null, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0)
                {
                    throw new DownloadException(DownloadErrorKind.Preparation, $"Extraction du pilote impossible (code {result.ExitCode}).");
                }
            }

            if (!FindInf(temporary))
            {
                throw new DownloadException(DownloadErrorKind.Preparation, "Le paquet ne contient aucun pilote (.inf).");
            }

            Delete(folder);
            Directory.Move(temporary, folder);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Extraction du pilote impossible.", ex);
        }
        finally
        {
            try
            {
                Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier encore ouvert (antivirus) : effacé à la prochaine extraction.
            }
        }
    }

    private static bool FindInf(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(f => Path.GetExtension(f).Equals(".inf", StringComparison.OrdinalIgnoreCase));

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
