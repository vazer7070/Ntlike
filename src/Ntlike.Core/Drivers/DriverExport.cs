using Ntlike.Core.Dism;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers;

/// <summary>Pilotes exportés.</summary>
/// <param name="Folder">Dossier, prêt à servir de source.</param>
/// <param name="Drivers">Pilotes gardés, un sous-dossier de classe chacun.</param>
/// <param name="LeftOut">Pilotes sans usage sur l'ordinateur, supprimés de l'export.</param>
public sealed record DriverExportResult(string Folder, IReadOnlyList<InfDriverInfo> Drivers, IReadOnlyList<InfDriverInfo> LeftOut);

/// <summary>
/// Copie les pilotes tiers d'un Windows (<c>dism /Export-Driver</c>) dans un dossier, rangés par classe (<c>Net\e1d.inf_amd64_…</c>).
/// </summary>
public static class DriverExport
{
    /// <summary>Racine fictive : les chemins lus par le moteur sont ceux de Windows, quel que soit le dossier réel.</summary>
    private const string Root = @"X:\";

    /// <param name="dism">DISM.</param>
    /// <param name="image">Windows en cours, ou dossier d'une image montée.</param>
    /// <param name="folder">Dossier écrit ; un export déjà présent est complété.</param>
    /// <param name="usedBy">Ne garde que les pilotes utiles à cet ordinateur ; null = tous.</param>
    /// <param name="progress">Avancement de DISM.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="DismException">Échec de DISM.</exception>
    public static async Task<DriverExportResult> RunAsync(
        IDismService dism, DismImageRef image, string folder, HardwareComputer? usedBy = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dism);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Directory.CreateDirectory(folder);

        // Dossier à part, sur le même volume : un export précédent n'est touché qu'une fois celui-ci complet.
        var temporary = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(temporary);
        try
        {
            await dism.RunAsync(DismArgs.ExportDriver(image, temporary), progress, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await Task.Run(() => Arrange(temporary, folder, usedBy, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                FileTree.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier encore ouvert (antivirus).
            }
        }
    }

    /// <summary>Range les dossiers d'un export par classe.</summary>
    internal static DriverExportResult Arrange(string source, string folder, HardwareComputer? usedBy, CancellationToken cancellationToken)
    {
        var inputs = new InMemoryPlanInputs();
        foreach (var inf in FileTree.Files(source, "*.inf", recurse: true))
        {
            inputs.AddBytes(Root + Path.GetRelativePath(source, inf).Replace('/', '\\'), File.ReadAllBytes(inf));
        }

        IReadOnlyList<DriverFile> Read(bool isServer) => DriverSet.Read(
            inputs, Root, recurse: true, string.Empty, DriverPlatform.Of(usedBy?.Architecture ?? ImageArchitecture.Unknown, usedBy?.Build, isServer), cancellationToken: cancellationToken);
        HashSet<string> Unused(IReadOnlyList<DriverFile> drivers) => usedBy is null
            ? [] : DriverSelection.NotNeeded(drivers, [usedBy], Presets.ImageTargets.Install).Select(s => s.Driver.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Le relevé ne dit pas si l'ordinateur est un serveur : un pilote n'est laissé que s'il ne sert à aucune des deux sortes de Windows.
        var files = Read(isServer: false);
        var unused = Unused(files);
        if (unused.Count > 0)
        {
            unused.IntersectWith(Unused(Read(isServer: true)));
        }

        var kept = new List<InfDriverInfo>();
        foreach (var package in files.GroupBy(f => PackageOf(f.Path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (package.Key is null || package.All(f => unused.Contains(f.Path)))
            {
                continue;
            }

            var first = package.First(f => !unused.Contains(f.Path));
            var target = Path.Combine(folder, DriverPackStore.SafeName(first.Info.Class ?? string.Empty, "Autres"), package.Key);
            if (Directory.Exists(target))
            {
                FileTree.Delete(target);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            FileTree.Move(Path.Combine(source, package.Key), target);
            kept.AddRange(package.Where(f => !unused.Contains(f.Path)).Select(f => f.Info with { Path = Path.Combine(target, f.FileName) }));
        }

        return new DriverExportResult(folder, kept, [.. files.Where(f => unused.Contains(f.Path)).Select(f => f.Info)]);
    }

    /// <summary>Dossier du pilote (<c>e1d.inf_amd64_…</c>), premier niveau de l'export.</summary>
    private static string? PackageOf(string path)
    {
        var parts = path[Root.Length..].Split('\\');
        return parts.Length > 1 ? parts[0] : null;
    }
}
