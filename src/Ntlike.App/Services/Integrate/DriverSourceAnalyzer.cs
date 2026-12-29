using System.Globalization;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>Ce que désigne le chemin d'une source de pilotes sur l'ordinateur.</summary>
public enum DriverPathState
{
    /// <summary>Chemin vide, ou qui dépend d'un support qui n'est pas ouvert : rien n'a pu être vérifié.</summary>
    Unknown,

    InfFile,

    Folder,

    Missing,

    /// <summary>Fichier qui n'est pas un .inf (archive, programme d'installation…).</summary>
    OtherFile,
}

/// <summary>État d'une source de pilotes, sans lecture des fichiers INF.</summary>
/// <param name="Path">Chemin examiné, ou null si un jeton n'a pas de valeur.</param>
/// <param name="InfCount">Nombre de fichiers .inf trouvés.</param>
public sealed record DriverSourceState(string? Path, DriverPathState State, int InfCount);

/// <summary>Source à analyser, copiée du preset pour être lue hors du fil de l'interface.</summary>
/// <param name="Name">Nom affiché (libellé, ou nom du dossier).</param>
/// <param name="Path">Chemin complet, ou null s'il ne peut pas être déterminé.</param>
public sealed record DriverSourceRequest(string Name, string? Path, bool Recurse, ImageTargets Targets)
{
    public static DriverSourceRequest From(DriverSource source, IntegrationPaths paths)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(paths);
        var name = string.IsNullOrWhiteSpace(source.Label) ? WinPath.GetFileName(source.Path) : source.Label.Trim();
        return new DriverSourceRequest(string.IsNullOrEmpty(name) ? source.Path : name, paths.Resolve(source.Path), source.Recurse, source.Targets);
    }
}

/// <summary>Fichier INF lu dans une source.</summary>
/// <param name="File">Pilote et ce qu'il sait piloter sur l'image.</param>
/// <param name="Folder">Sous-dossier de la source qui le contient (vide à la racine).</param>
/// <param name="Signature">Signature de son catalogue.</param>
public sealed record AnalyzedDriver(DriverSourceRequest Source, DriverFile File, string Folder, DriverSignature Signature)
{
    public InfDriverInfo Info => File.Info;

    /// <summary>Le matériel importé ne l'emploie dans aucune image de sa source.</summary>
    public bool IsUnused { get; init; }

    /// <summary>Exemplaire en trop, et celui qui le remplace.</summary>
    public SkippedDriver? Duplicate { get; init; }
}

/// <summary>Résultat de l'analyse des sources.</summary>
/// <param name="Total">Nombre de fichiers .inf trouvés, y compris ceux qui n'ont pas été lus.</param>
/// <param name="IsComplete">Faux si la lecture s'est arrêtée à la limite ou a été annulée.</param>
public sealed record DriverAnalysis(IReadOnlyList<AnalyzedDriver> Drivers, int Total, bool IsComplete);

/// <summary>Lecture des sources de pilotes du preset : présence des fichiers, puis contenu des INF à la demande.</summary>
public static class DriverSourceAnalyzer
{
    /// <summary>Nombre de fichiers INF lus au plus par analyse (un catalogue constructeur complet en compte quelques milliers).</summary>
    public const int MaxFiles = 5000;

    /// <summary>Vérifie l'existence d'une source et compte ses fichiers INF, sans les lire.</summary>
    public static DriverSourceState Inspect(DriverSourceRequest source, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(inputs);
        if (source.Path is not { } path)
        {
            return new DriverSourceState(null, DriverPathState.Unknown, 0);
        }

        if (inputs.FileExists(path))
        {
            return IsInf(path) ? new DriverSourceState(path, DriverPathState.InfFile, 1) : new DriverSourceState(path, DriverPathState.OtherFile, 0);
        }

        return inputs.DirectoryExists(path)
            ? new DriverSourceState(path, DriverPathState.Folder, FindInfFiles(source, inputs).Count)
            : new DriverSourceState(path, DriverPathState.Missing, 0);
    }

    /// <summary>
    /// Lit les fichiers INF des sources. Une annulation n'est pas une erreur : les fichiers déjà lus sont renvoyés.
    /// </summary>
    /// <param name="platform">Windows de l'image ; x64 par défaut.</param>
    /// <param name="hardware">Matériel importé ; null ou vide = aucun pilote n'est dit sans usage.</param>
    /// <param name="progress">Nombre de fichiers lus et total.</param>
    public static DriverAnalysis Analyze(
        IReadOnlyList<DriverSourceRequest> sources,
        IPlanInputs inputs,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default,
        int maxFiles = MaxFiles,
        DriverPlatform? platform = null,
        HardwareList? hardware = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(inputs);
        var files = new List<(DriverSourceRequest Source, string Path)>();
        foreach (var source in sources)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new DriverAnalysis([], files.Count, IsComplete: false);
            }

            files.AddRange(FindInfFiles(source, inputs).Select(f => (source, f)));
        }

        var drivers = new List<AnalyzedDriver>();
        var signatures = new DriverSignatureReader(inputs);
        var windows = platform ?? DriverPlatform.Of(ImageArchitecture.Amd64, null);
        foreach (var (source, path) in files.Take(maxFiles))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var file = DriverSet.ReadFile(inputs, path, source.Name, windows, signatures);
            drivers.Add(new AnalyzedDriver(source, file, RelativeFolder(source.Path!, path), file.Signature ?? signatures.Read(file.Info)));
            if (drivers.Count % 20 == 0 || drivers.Count == files.Count)
            {
                progress?.Report((drivers.Count, Math.Min(files.Count, maxFiles)));
            }
        }

        return new DriverAnalysis(Choose(drivers, platform is null ? hardware : hardware?.For(platform.Architecture)), files.Count, drivers.Count == files.Count);
    }

    /// <summary>Taille des pilotes laissés de côté, sans les fichiers qu'un pilote gardé partage.</summary>
    public static long SizeOf(IPlanInputs inputs, IReadOnlyCollection<AnalyzedDriver> skipped, IEnumerable<AnalyzedDriver> kept) =>
        skipped.Count == 0 ? 0 : DriverSelection.SizeOf(inputs, skipped.Select(d => d.File), kept.Select(d => d.File));

    /// <summary>Mêmes règles que la construction : doublons entre toutes les sources, matériel image par image.</summary>
    private static List<AnalyzedDriver> Choose(List<AnalyzedDriver> drivers, HardwareList? hardware)
    {
        var duplicates = DriverSelection.Duplicates([.. drivers.Select(d => d.File).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)])
            .ToDictionary(s => s.Driver.Path, StringComparer.OrdinalIgnoreCase);
        var unused = new HashSet<DriverFile>(ReferenceEqualityComparer.Instance);
        if (hardware is { Computers.Count: > 0 })
        {
            foreach (var source in drivers.GroupBy(d => d.Source))
            {
                var files = source.Select(d => d.File).ToList();
                var byImage = PresetCoverage.AllImages.Where(i => source.Key.Targets.HasFlag(i))
                    .Select(i => DriverSelection.NotNeeded(files, hardware.Computers, i).Select(s => s.Driver).ToHashSet(ReferenceEqualityComparer.Instance)).ToList();
                unused.UnionWith(files.Where(f => byImage.Count > 0 && byImage.TrueForAll(n => n.Contains(f))));
            }
        }

        return [.. drivers.Select(d => d with { IsUnused = unused.Contains(d.File), Duplicate = duplicates.GetValueOrDefault(d.File.Path) })];
    }

    /// <summary>Date d'un pilote (<c>mm/jj/aaaa</c> dans les INF et dans DISM), ou null si elle est illisible.</summary>
    public static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), ["MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static List<string> FindInfFiles(DriverSourceRequest source, IPlanInputs inputs)
    {
        if (source.Path is not { } path)
        {
            return [];
        }

        if (inputs.FileExists(path))
        {
            return IsInf(path) ? [path] : [];
        }

        return inputs.EnumerateFiles(path, "*.inf", source.Recurse).Where(IsInf).ToList();
    }

    private static bool IsInf(string path) => WinPath.GetExtension(path).Equals(".inf", StringComparison.OrdinalIgnoreCase);

    private static string RelativeFolder(string root, string file)
    {
        var folder = WinPath.GetDirectoryName(file) ?? string.Empty;
        var prefix = WinPath.DirectoryPrefix(root);
        return folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? folder[prefix.Length..] : string.Empty;
    }
}

/// <summary>Libellés français des classes d'installation de pilotes (mêmes termes que le Gestionnaire de périphériques).</summary>
public static class DriverClassLabels
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AudioEndpoint"] = "Audio",
        ["AudioProcessingObject"] = "Audio",
        ["Battery"] = "Batteries",
        ["Biometric"] = "Biométrie",
        ["Bluetooth"] = "Bluetooth",
        ["Camera"] = "Caméras",
        ["CDROM"] = "Lecteurs optiques",
        ["Computer"] = "Ordinateur",
        ["ComputeAccelerator"] = "Accélérateurs de calcul",
        ["DiskDrive"] = "Lecteurs de disque",
        ["Display"] = "Affichage",
        ["Extension"] = "Extensions",
        ["Firmware"] = "Microprogramme",
        ["HDC"] = "Contrôleurs de stockage",
        ["HIDClass"] = "Périphériques d'interface",
        ["Image"] = "Acquisition d'images",
        ["Keyboard"] = "Claviers",
        ["MEDIA"] = "Audio et vidéo",
        ["MTD"] = "Cartes mémoire",
        ["Modem"] = "Modems",
        ["Monitor"] = "Écrans",
        ["Mouse"] = "Souris et pavés tactiles",
        ["Net"] = "Réseau",
        ["NetClient"] = "Réseau (client)",
        ["NetService"] = "Réseau (service)",
        ["NetTrans"] = "Réseau (protocole)",
        ["Ports"] = "Ports (COM et LPT)",
        ["Printer"] = "Imprimantes",
        ["PrintQueue"] = "Imprimantes",
        ["Processor"] = "Processeurs",
        ["SCSIAdapter"] = "Contrôleurs de stockage",
        ["SDHost"] = "Contrôleurs de carte SD",
        ["SecurityDevices"] = "Périphériques de sécurité",
        ["Sensor"] = "Capteurs",
        ["SmartCardReader"] = "Lecteurs de carte à puce",
        ["SoftwareComponent"] = "Composants logiciels",
        ["SoftwareDevice"] = "Périphériques logiciels",
        ["System"] = "Système",
        ["UCM"] = "Connecteurs USB",
        ["USB"] = "Contrôleurs USB",
        ["USBDevice"] = "Périphériques USB",
        ["Volume"] = "Volumes",
        ["WSDPrintDevice"] = "Imprimantes",
    };

    /// <summary>Libellé de la classe, son nom d'origine si elle n'est pas connue, « Autres » si elle est absente.</summary>
    public static string For(string? className) =>
        string.IsNullOrWhiteSpace(className) ? "Autres"
        : Labels.TryGetValue(className.Trim(), out var label) ? label
        : className.Trim();

    /// <summary>Réseau et stockage : seuls pilotes utiles à Windows PE et au programme d'installation.</summary>
    public static bool IsUsefulForBoot(string? className) =>
        className?.Trim() is { } name
        && (name.Equals("Net", StringComparison.OrdinalIgnoreCase)
            || name.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase)
            || name.Equals("HDC", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System", StringComparison.OrdinalIgnoreCase)
            || name.Equals("USB", StringComparison.OrdinalIgnoreCase));
}
