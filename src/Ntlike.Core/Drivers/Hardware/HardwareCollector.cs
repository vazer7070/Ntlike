using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Relève le matériel de cet ordinateur (Windows, sans droit d'administrateur).</summary>
public interface IHardwareCollector
{
    /// <exception cref="InvalidOperationException">Le relevé a échoué ; le message dit pourquoi.</exception>
    Task<HardwareComputer> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>Relevé par le même script que celui des autres ordinateurs (<see cref="HardwareScripts.Export"/>).</summary>
public sealed class HardwareCollector(IProcessRunner runner, IToolLocator? tools = null) : IHardwareCollector
{
    /// <inheritdoc />
    public async Task<HardwareComputer> ReadAsync(CancellationToken cancellationToken = default)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-materiel-").FullName;
        try
        {
            var script = Path.Combine(folder, HardwareScripts.ExportFileName);
            var output = Path.Combine(folder, "poste" + HardwareList.Extension);
            await File.WriteAllTextAsync(script, HardwareScripts.Export(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(false);
            var result = await runner.RunAsync(
                new ProcessRequest(
                    (tools ?? DefaultToolLocator.Instance).PowerShellPath,
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(script)} -Path {CommandLine.QuoteAlways(output)}") { Timeout = TimeSpan.FromMinutes(5) },
                null,
                cancellationToken).ConfigureAwait(false);
            var import = File.Exists(output) ? HardwareImporter.Read(await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false), output) : null;
            return import?.Computers.FirstOrDefault() ?? throw new InvalidOperationException(
                result.TimedOut ? "Relevé du matériel interrompu après 5 minutes."
                : result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() is { } line ? line
                : import?.Notes.FirstOrDefault() is { } note ? "Relevé du matériel illisible : " + note
                : $"Relevé du matériel impossible (code {result.ExitCode}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("Relevé du matériel impossible : " + ex.Message, ex);
        }
        finally
        {
            try
            {
                FileTree.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier temporaire encore ouvert (antivirus).
            }
        }
    }
}
