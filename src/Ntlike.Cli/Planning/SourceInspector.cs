using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Planning;

/// <summary>Éditions lues dans une source.</summary>
/// <param name="SourcePath">Source indiquée.</param>
/// <param name="Kind">Nature de la source.</param>
/// <param name="ImageFile">Fichier image lu (WIM/ESD/SWM).</param>
/// <param name="Images">Éditions.</param>
/// <param name="IsoLabel">Étiquette du volume, pour un ISO.</param>
internal sealed record SourceInspection(string SourcePath, SourceKind Kind, string ImageFile, IReadOnlyList<WimImageInfo> Images, string? IsoLabel);

/// <summary>
/// Lit les éditions d'une source avec DISM. Un ISO est monté en lecture seule par Windows PowerShell
/// (<c>Mount-DiskImage</c>) le temps de la lecture, puis démonté ; s'il était déjà monté, il est laissé tel quel.
/// </summary>
/// <remarks>DISM exige Windows et un processus élevé : l'appelant le vérifie (<see cref="HostRequirements"/>).</remarks>
internal sealed class SourceInspector(IDismService dism, IProcessRunner runner, IFileSystem files, IToolLocator tools)
{
    private const string DriveMarker = "NTLIKE-DRIVE=";
    private const string LabelMarker = "NTLIKE-LABEL=";
    private const string AttachedMarker = "NTLIKE-ATTACHED=";

    /// <param name="source">ISO, dossier de support, WIM, ESD ou SWM.</param>
    /// <param name="indexes">Éditions à détailler ; vide = toutes.</param>
    /// <param name="progress">Reçoit les étapes de la lecture (français).</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <param name="whileOpen">Lit davantage l'image d'installation, l'ISO encore monté.</param>
    /// <exception cref="CliException">Source introuvable, sans image d'installation, ou ISO impossible à monter.</exception>
    /// <exception cref="DismException">DISM refuse le fichier image.</exception>
    public async Task<SourceInspection> InspectAsync(
        string source,
        IReadOnlyCollection<int> indexes,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default,
        Func<SourceInspection, Task>? whileOpen = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(indexes);
        var kind = new BuildRequest { SourcePath = source }.ResolveSourceKind();
        switch (kind)
        {
            case SourceKind.Iso:
                return await InspectIsoAsync(source, indexes, progress, whileOpen, cancellationToken).ConfigureAwait(false);

            case SourceKind.MediaFolder:
                if (!files.DirectoryExists(source))
                {
                    throw new CliException(ExitCodes.InvalidArguments, $"Source introuvable : {source}", "Indiquez un ISO, un dossier de support Windows ou un fichier .wim, .esd ou .swm.");
                }

                var image = FindInstallImage(source);
                return await UseAsync(new SourceInspection(source, kind, image, await ReadImagesAsync(source, image, indexes, progress, cancellationToken).ConfigureAwait(false), null), whileOpen).ConfigureAwait(false);

            default:
                if (!files.FileExists(source))
                {
                    throw new CliException(ExitCodes.InvalidArguments, $"Fichier image introuvable : {source}");
                }

                return await UseAsync(new SourceInspection(source, kind, source, await ReadImagesAsync(source, source, indexes, progress, cancellationToken).ConfigureAwait(false), null), whileOpen).ConfigureAwait(false);
        }
    }

    private static async Task<SourceInspection> UseAsync(SourceInspection inspection, Func<SourceInspection, Task>? whileOpen)
    {
        if (whileOpen is not null)
        {
            await whileOpen(inspection).ConfigureAwait(false);
        }

        return inspection;
    }

    private async Task<SourceInspection> InspectIsoAsync(
        string iso, IReadOnlyCollection<int> indexes, Action<string>? progress, Func<SourceInspection, Task>? whileOpen, CancellationToken cancellationToken)
    {
        if (!files.FileExists(iso))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"ISO introuvable : {iso}");
        }

        progress?.Invoke($"Montage de l'ISO en lecture seule : {iso}");
        var mountedHere = false;
        try
        {
            // Le marqueur est écrit avant le montage : l'ISO est démonté même si le script échoue ou est interrompu ensuite.
            var lines = await PowerShellInline.RunAsync(
                runner,
                tools.PowerShellPath,
                MountScript(iso),
                "Montage de l'ISO impossible",
                cancellationToken,
                line => mountedHere |= line.StartsWith(AttachedMarker + bool.FalseString, StringComparison.OrdinalIgnoreCase)).ConfigureAwait(false);
            var root = Value(lines, DriveMarker)
                       ?? throw new CliException(ExitCodes.ExecutionFailed, "L'ISO est monté, mais aucune lettre de lecteur ne lui a été attribuée.", "Montez l'ISO dans l'Explorateur, puis indiquez son lecteur comme source.");
            var image = FindInstallImage(root);
            var images = await ReadImagesAsync(iso, image, indexes, progress, cancellationToken).ConfigureAwait(false);
            return await UseAsync(new SourceInspection(iso, SourceKind.Iso, image, images, Value(lines, LabelMarker)), whileOpen).ConfigureAwait(false);
        }
        finally
        {
            if (mountedHere)
            {
                await DismountAsync(iso, progress).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Démonte l'ISO, y compris après une annulation ; un échec est signalé sans masquer le résultat ni l'erreur d'origine.</summary>
    private async Task DismountAsync(string iso, Action<string>? progress)
    {
        try
        {
            await PowerShellInline.RunAsync(runner, tools.PowerShellPath, DismountScript(iso), "Démontage de l'ISO impossible", CancellationToken.None).ConfigureAwait(false);
        }
        catch (CliException ex)
        {
            progress?.Invoke($"{ex.Message} Éjectez {iso} depuis l'Explorateur.");
        }
    }

    private string FindInstallImage(string root)
    {
        foreach (var name in new[] { "install.wim", "install.esd", "install.swm" })
        {
            var path = WinPath.Combine(root, "sources", name);
            if (files.FileExists(path))
            {
                return path;
            }
        }

        throw new CliException(
            ExitCodes.InvalidArguments,
            $"{root} n'est pas un support Windows : ni install.wim, ni install.esd, ni install.swm dans le dossier sources.");
    }

    private async Task<IReadOnlyList<WimImageInfo>> ReadImagesAsync(string source, string imageFile, IReadOnlyCollection<int> indexes, Action<string>? progress, CancellationToken cancellationToken)
    {
        progress?.Invoke($"Lecture des éditions : {imageFile}");
        var summary = await dism.GetImageInfoAsync(imageFile, cancellationToken).ConfigureAwait(false);
        var images = new List<WimImageInfo>();
        foreach (var item in summary)
        {
            // Le résumé ne contient ni l'architecture ni la version : une lecture détaillée par édition utile.
            images.Add(item.HasDetails || (indexes.Count > 0 && !indexes.Contains(item.Index))
                ? item
                : await dism.GetImageInfoAsync(imageFile, item.Index, cancellationToken).ConfigureAwait(false));
        }

        // Une image que NTLike a téléchargée est d'une version connue ; son fichier n'en dit que la base.
        var build = ImageLibrary.BuildOf(source);
        return [.. images.Select(i => i.WithInstalledBuild(build))];
    }

    private static string? Value(IEnumerable<string> lines, string marker) =>
        lines.FirstOrDefault(l => l.StartsWith(marker, StringComparison.Ordinal))?[marker.Length..].Trim() is { Length: > 0 } value ? value : null;

    /// <summary>Indique si l'ISO était déjà monté, le monte sinon, puis affiche la racine de son volume et son étiquette.</summary>
    internal static string MountScript(string iso) => $$"""
        $iso = {{PowerShellInline.Quote(iso)}}
        $attached = $false
        try { $attached = [bool](Get-DiskImage -ImagePath $iso).Attached } catch { $attached = $false }
        [Console]::Out.WriteLine('{{AttachedMarker}}' + $attached)
        if (-not $attached) { Mount-DiskImage -ImagePath $iso -Access ReadOnly | Out-Null }
        $letter = ''
        for ($i = 0; $i -lt 30; $i++) {
            $volume = Get-DiskImage -ImagePath $iso | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($volume) { $letter = [string]$volume.DriveLetter }
            if ($letter -match '^[A-Za-z]$') { break }
            Start-Sleep -Milliseconds 500
        }
        if ($letter -match '^[A-Za-z]$') {
            [Console]::Out.WriteLine('{{DriveMarker}}' + $letter + ':\')
            [Console]::Out.WriteLine('{{LabelMarker}}' + $volume.FileSystemLabel)
        }
        """;

    internal static string DismountScript(string iso) => $$"""
        $iso = {{PowerShellInline.Quote(iso)}}
        if ((Get-DiskImage -ImagePath $iso).Attached) { Dismount-DiskImage -ImagePath $iso | Out-Null }
        """;
}
