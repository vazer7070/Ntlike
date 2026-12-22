using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads;

/// <summary>Extraction du <c>products.xml</c> d'un catalogue livré en CAB.</summary>
internal static class CatalogCabinet
{
    private static readonly byte[] Signature = "MSCF"u8.ToArray();

    public static bool IsCabinet(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    /// <summary>Contenu XML : tel quel, ou extrait du CAB par <c>expand.exe</c> (<c>cabextract</c> hors de Windows).</summary>
    public static async Task<byte[]> ReadXmlAsync(byte[] data, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken)
    {
        if (!IsCabinet(data))
        {
            return data;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-catalogue-").FullName;
        try
        {
            var cabinet = Path.Combine(folder, "products.cab");
            var output = Directory.CreateDirectory(Path.Combine(folder, "xml")).FullName;
            await File.WriteAllBytesAsync(cabinet, data, cancellationToken).ConfigureAwait(false);
            var request = OperatingSystem.IsWindows()
                ? new ProcessRequest(tools.ExpandPath, $"{CommandLine.QuoteAlways(cabinet)} -F:*.xml {CommandLine.QuoteAlways(output)}")
                : new ProcessRequest("cabextract", $"-q -F *.xml -d {CommandLine.QuoteAlways(output)} {CommandLine.QuoteAlways(cabinet)}");
            ProcessResult result;
            try
            {
                result = await runner.RunAsync(request with { Timeout = TimeSpan.FromMinutes(1) }, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Extraction du catalogue Microsoft impossible.", ex);
            }

            // expand.exe donne au fichier extrait le nom du CAB lorsque celui-ci n'en contient qu'un (cas du catalogue Microsoft).
            var file = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Length)
                .FirstOrDefault();
            if (result.ExitCode != 0 || file is null || file.Length > MediaCatalogParser.MaxXmlSize)
            {
                var details = string.Join(" ", (result.StandardError + "\n" + result.StandardOutput).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));
                throw new DownloadException(
                    DownloadErrorKind.InvalidCatalog, "Extraction du catalogue Microsoft impossible.",
                    new InvalidDataException($"{request.FileName} : code {result.ExitCode}. {details}"));
            }

            return await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(folder);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire encore ouvert (antivirus) : Windows le nettoiera.
        }
    }
}
