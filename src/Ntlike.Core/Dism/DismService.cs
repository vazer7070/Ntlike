using System.Globalization;
using System.Text;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Dism;

/// <summary>Options de <see cref="DismService"/>.</summary>
public sealed record DismServiceOptions
{
    /// <summary>
    /// Journal DISM (<c>/LogPath</c>) ajouté aux commandes qui n'en indiquent pas ; null = journal par défaut de DISM
    /// (<c>%WINDIR%\Logs\DISM\dism.log</c>).
    /// </summary>
    public string? LogPath { get; init; }

    /// <summary>Niveau de journalisation <c>/LogLevel</c> (1 à 4) ; null = niveau par défaut de DISM.</summary>
    public int? LogLevel { get; init; }

    /// <summary>
    /// Dossier temporaire (<c>/ScratchDir</c>, dossier existant sur un volume local) ajouté aux commandes de maintenance
    /// (<c>/Image:</c> ou <c>/Online</c>) qui n'en indiquent pas ; null = dossier temporaire de Windows.
    /// </summary>
    public string? ScratchDirectory { get; init; }

    /// <summary>
    /// Culture d'interprétation des dates de <c>/Get-ImageInfo</c> (DISM les affiche selon les paramètres régionaux de
    /// l'hôte, même avec <c>/English</c>) ; null = culture courante.
    /// </summary>
    public CultureInfo? DateCulture { get; init; }

    /// <summary>
    /// Délai maximal d'une commande ; null = illimité. Jamais appliqué aux opérations de montage
    /// (<see cref="DismService.IsUninterruptible"/>).
    /// </summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Dossier de travail de dism.exe ; null = dossier courant.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Nomme ce qui empêche un démontage ; null = erreur de DISM seule.</summary>
    public IMountHolders? MountHolders { get; init; }
}

/// <summary>
/// Implémentation de <see cref="IDismService"/> par dism.exe : ajoute <c>/English</c> (et les options globales de
/// <see cref="DismServiceOptions"/>), diffuse la progression et les lignes de sortie, analyse les résultats
/// (<see cref="Parsing"/>) et convertit les échecs en <see cref="DismException"/> expliquée (<see cref="DismErrors"/>).
/// </summary>
/// <remarks>
/// Les opérations de montage (<c>/Mount-Image</c>, <c>/Unmount-Image</c>, <c>/Commit-Image</c>, <c>/Remount-Image</c>,
/// <c>/Cleanup-Mountpoints</c>) ne sont jamais interrompues : l'annulation est vérifiée avant leur lancement, puis
/// ignorée jusqu'à leur fin (interrompre DISM pendant ces opérations laisse un point de montage invalide).
/// Le service n'est pas sérialisé : l'appelant évite de lancer deux opérations sur la même image en parallèle.
/// </remarks>
public sealed class DismService : IDismService
{
    /// <summary>Journal par défaut de DISM, cité dans les erreurs quand aucun journal n'est configuré.</summary>
    public const string DefaultLogPath = @"%WINDIR%\Logs\DISM\dism.log";

    private static readonly HashSet<string> UninterruptibleOperations = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Mount-Image", "/Mount-Wim", "/Unmount-Image", "/Unmount-Wim", "/Commit-Image", "/Commit-Wim",
        "/Remount-Image", "/Remount-Wim", "/Cleanup-Mountpoints", "/Cleanup-Wim",
    };

    private readonly IProcessRunner _runner;
    private readonly string _dismPath;
    private readonly DismServiceOptions _options;

    public DismService(IProcessRunner runner, string dismPath = "dism.exe")
        : this(runner, dismPath, new DismServiceOptions())
    {
    }

    public DismService(IProcessRunner runner, string dismPath, DismServiceOptions options)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(dismPath);
        _dismPath = dismPath;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Chemin de dism.exe utilisé.</summary>
    public string DismPath => _dismPath;

    /// <summary>Options du service.</summary>
    public DismServiceOptions Options => _options;

    private CultureInfo DateCulture => _options.DateCulture ?? CultureInfo.CurrentCulture;

    public async Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFile);
        var result = await RunAsync(DismArgs.GetImageInfo(imageFile), null, null, cancellationToken).ConfigureAwait(false);
        var images = ImageInfoParser.Parse(result.Output, DateCulture);
        if (images.Count == 0)
        {
            throw UnexpectedOutput($"Aucune édition n'a été trouvée dans « {imageFile} »", result);
        }

        return ExactNames.Restore(images, imageFile);
    }

    public async Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFile);
        ArgumentOutOfRangeException.ThrowIfLessThan(index, 1);
        var result = await RunAsync(DismArgs.GetImageInfo(imageFile, index), null, null, cancellationToken).ConfigureAwait(false);
        var image = ImageInfoParser.ParseSingle(result.Output, index, DateCulture)
            ?? throw UnexpectedOutput($"L'édition {index} de « {imageFile} » est absente de la sortie de DISM", result);
        return ExactNames.Restore([image], imageFile)[0];
    }

    public async Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetMountedImageInfo(), null, null, cancellationToken).ConfigureAwait(false);
        var images = MountedImageParser.Parse(result.Output);
        foreach (var image in images)
        {
            (image.MountDir, image.ImageFile) = (ExactNames.RestorePath(image.MountDir), ExactNames.RestorePath(image.ImageFile));
        }

        return images;
    }

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFile);
        ArgumentOutOfRangeException.ThrowIfLessThan(index, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        return RunAsync(DismArgs.MountImage(imageFile, index, mountDirectory, readOnly), progress, null, cancellationToken);
    }

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        return RunAsync(DismArgs.UnmountImage(mountDirectory, commit), progress, null, cancellationToken);
    }

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        return RunAsync(DismArgs.CommitImage(mountDirectory), progress, null, cancellationToken);
    }

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        return RunAsync(DismArgs.RemountImage(mountDirectory), null, null, cancellationToken);
    }

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) =>
        RunAsync(DismArgs.CleanupMountpoints(), null, null, cancellationToken);

    public async Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetProvisionedAppx(image), null, null, cancellationToken).ConfigureAwait(false);
        return AppxPackageParser.Parse(result.Output);
    }

    public async Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetCapabilities(image), null, null, cancellationToken).ConfigureAwait(false);
        return CapabilityParser.Parse(result.Output);
    }

    public async Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetFeatures(image), null, null, cancellationToken).ConfigureAwait(false);
        return FeatureParser.Parse(result.Output);
    }

    public async Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetPackages(image), null, null, cancellationToken).ConfigureAwait(false);
        return PackageParser.Parse(result.Output);
    }

    public async Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(DismArgs.GetDrivers(image, includeInbox), null, null, cancellationToken).ConfigureAwait(false);
        return DriverParser.Parse(result.Output);
    }

    public async Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments);
        cancellationToken.ThrowIfCancellationRequested();

        var effective = GetEffectiveArguments(arguments);
        var uninterruptible = IsUninterruptible(arguments);
        var request = new ProcessRequest(_dismPath, effective)
        {
            WorkingDirectory = _options.WorkingDirectory,
            Timeout = uninterruptible ? null : _options.Timeout,
        };

        var stream = new OutputStream(progress, output);
        var result = await _runner
            .RunAsync(request, stream.OnLine, uninterruptible ? CancellationToken.None : cancellationToken)
            .ConfigureAwait(false);
        var text = CombineOutput(result, stream);
        var logPath = FindOption(effective, "LogPath") ?? DefaultLogPath;

        if (result.TimedOut)
        {
            var operation = DismErrors.OperationName(arguments) ?? "dism.exe";
            throw new DismException(
                $"DISM {operation} interrompu après {FormatDuration(_options.Timeout)} (délai maximal). Journal DISM : {logPath}",
                result.ExitCode,
                null,
                text,
                "Augmentez le délai ou relancez ; si une image était montée, vérifiez son état (/Get-MountedImageInfo).");
        }

        if (!DismErrors.IsSuccessExitCode(result.ExitCode, arguments))
        {
            var failure = DismErrors.CreateException(result.ExitCode, text, effective, logPath);
            var code = Parsing.DismOutput.TryParseErrorCode(failure.ErrorCode, out var parsed) ? parsed : DismErrors.FromExitCode(result.ExitCode);
            throw await BusyMount.ExplainAsync(_options.MountHolders, arguments, code, cancellationToken: CancellationToken.None).ConfigureAwait(false) is { } busy
                ? new DismException(failure.Message, failure.ExitCode, failure.ErrorCode, failure.Output, busy)
                : failure;
        }

        return new DismRunResult(result.ExitCode, text);
    }

    /// <summary>
    /// Arguments réellement passés à dism.exe : ceux demandés, suivis de <c>/English</c> et des options globales
    /// configurées (<c>/LogPath</c>, <c>/LogLevel</c>, <c>/ScratchDir</c>) lorsqu'ils n'y figurent pas déjà.
    /// </summary>
    public string GetEffectiveArguments(string arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var tokens = CommandLine.Split(arguments);
        var builder = new StringBuilder(arguments.Trim());
        if (!HasOption(tokens, "English"))
        {
            builder.Append(" /English");
        }

        if (_options.LogPath is { Length: > 0 } logPath && !HasOption(tokens, "LogPath"))
        {
            builder.Append(' ').Append(CommandLine.Option("LogPath", logPath));
        }

        if (_options.LogLevel is { } level && !HasOption(tokens, "LogLevel"))
        {
            builder.Append(" /LogLevel:").Append(Math.Clamp(level, 1, 4).ToString(CultureInfo.InvariantCulture));
        }

        if (_options.ScratchDirectory is { Length: > 0 } scratch
            && !HasOption(tokens, "ScratchDir")
            && (HasOption(tokens, "Image") || HasOption(tokens, "Online")))
        {
            builder.Append(' ').Append(CommandLine.Option("ScratchDir", scratch));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Indique si la commande ne doit jamais être interrompue (montage, démontage, validation, remontage, nettoyage des
    /// points de montage) : ni l'annulation ni le délai maximal ne s'y appliquent une fois lancée.
    /// </summary>
    public static bool IsUninterruptible(string arguments) =>
        DismErrors.OperationName(arguments) is { } operation && UninterruptibleOperations.Contains(operation);

    private static bool HasOption(IReadOnlyList<string> tokens, string name) =>
        tokens.Any(t => t.Length > name.Length
            && t[0] == '/'
            && string.Compare(t, 1, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
            && (t.Length == name.Length + 1 || t[name.Length + 1] == ':'));

    private static string? FindOption(string arguments, string name)
    {
        var prefix = "/" + name + ":";
        foreach (var token in CommandLine.Split(arguments))
        {
            if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && token.Length > prefix.Length)
            {
                return token[prefix.Length..];
            }
        }

        return null;
    }

    private static string CombineOutput(ProcessResult result, OutputStream stream)
    {
        var stdout = result.StandardOutput ?? string.Empty;
        var stderr = result.StandardError ?? string.Empty;
        if (stdout.Length == 0 && stderr.Length == 0)
        {
            return stream.Captured;
        }

        if (stderr.Length == 0)
        {
            return stdout;
        }

        return stdout.Length == 0 ? stderr : stdout.TrimEnd('\r', '\n') + "\r\n" + stderr;
    }

    private static DismException UnexpectedOutput(string what, DismRunResult result) => new(
        what + " : la sortie de DISM n'a pas pu être analysée.",
        result.ExitCode,
        null,
        result.Output,
        "Vérifiez le fichier image et utilisez un dism.exe au moins aussi récent que l'image (ADK).");

    private static string FormatDuration(TimeSpan? timeout) => timeout is { } t
        ? t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture)
        : "illimité";

    /// <summary>Diffuse la sortie : progression (dédoublonnée) et lignes non vides, y compris les redessins séparés par CR.</summary>
    private sealed class OutputStream(IProgress<double>? progress, IProgress<string>? output)
    {
        private readonly StringBuilder _captured = new();
        private double _lastPercent = -1;

        public string Captured
        {
            get
            {
                lock (_captured)
                {
                    return _captured.ToString();
                }
            }
        }

        public void OnLine(string line)
        {
            if (line is null)
            {
                return;
            }

            lock (_captured)
            {
                _captured.Append(line).Append("\r\n");
                foreach (var part in line.Split('\r'))
                {
                    Handle(part);
                }
            }
        }

        private void Handle(string part)
        {
            if (DismProgress.TryParse(part, out var percent, out var tail))
            {
                if (percent != _lastPercent)
                {
                    _lastPercent = percent;
                    progress?.Report(percent);
                }

                if (!string.IsNullOrWhiteSpace(tail))
                {
                    output?.Report(tail.Trim());
                }

                return;
            }

            if (!string.IsNullOrWhiteSpace(part))
            {
                output?.Report(part.TrimEnd());
            }
        }
    }
}
