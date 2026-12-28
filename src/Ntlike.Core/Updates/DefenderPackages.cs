using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Versions de l'antivirus Microsoft Defender dans une image, ou dans le kit qui le met à jour.</summary>
/// <param name="Platform">Plateforme (<c>4.18.26100.4</c>).</param>
/// <param name="Engine">Moteur (<c>1.1.26100.4</c>).</param>
/// <param name="Definitions">Définitions (<c>1.463.217.0</c>).</param>
public sealed record DefenderVersions(Version? Platform, Version? Engine, Version? Definitions)
{
    internal const string ProgramFolder = @"Program Files\Windows Defender";
    internal const string DataFolder = @"ProgramData\Microsoft\Windows Defender";

    private static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public string Text => $"plateforme {Platform?.ToString() ?? "inconnue"}, moteur {Engine?.ToString() ?? "inconnu"}, définitions {Definitions?.ToString() ?? "inconnues"}";

    /// <summary>Lit une image montée ; null si l'antivirus n'y est pas.</summary>
    public static DefenderVersions? Read(string mountDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        var program = Local(mountDirectory, ProgramFolder, "MsMpEng.exe");
        if (!File.Exists(program))
        {
            return null;
        }

        var platforms = Local(mountDirectory, DataFolder, "Platform");
        var platform = (Directory.Exists(platforms) ? Directory.EnumerateDirectories(platforms).Select(d => FolderVersion(Path.GetFileName(d))) : [])
            .Append(PeVersion.Read(program)).Max();
        var definitions = Local(mountDirectory, DataFolder, "Definition Updates");
        var files = Directory.Exists(definitions) ? Directory.EnumerateFiles(definitions, "mp*", Inside).ToList() : [];
        Version? Newest(params string[] names) => files.Where(f => names.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)).Select(PeVersion.Read).Max();
        return new DefenderVersions(platform, Newest("mpengine.dll"), Newest("mpavdlta.vdm", "mpavbase.vdm"));
    }

    /// <summary>Lit la description d'un kit extrait (fichier <c>*defender*.xml</c>) ; null si ce n'en est pas un.</summary>
    internal static DefenderVersions? ReadKit(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.xml").Where(f => Path.GetFileName(f).Contains("defender", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var elements = XDocument.Load(reader).Descendants().ToList();
                Version? Value(params string[] names) => elements
                    .Where(e => names.Contains(e.Name.LocalName, StringComparer.OrdinalIgnoreCase))
                    .Select(e => Version.TryParse(e.Value.Trim(), out var version) || Version.TryParse(e.Attribute("version")?.Value.Trim(), out version) ? version : null)
                    .FirstOrDefault(v => v is not null);
                var versions = new DefenderVersions(Value("platform"), Value("engine"), Value("signatures", "signature", "definitions"));
                if (versions.Platform is not null || versions.Definitions is not null)
                {
                    return versions;
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException)
            {
                // Autre fichier.
            }
        }

        return null;
    }

    /// <summary>« 4.18.26100.4-0 » : le suffixe numérote les installations d'une même version.</summary>
    private static Version? FolderVersion(string name) => Version.TryParse(name.Split('-')[0], out var version) ? version : null;

    internal static string Local(string root, params string[] parts) => Path.Combine([root, .. parts.SelectMany(p => p.Split('\\'))]);
}

/// <summary>Adresses publiées par Microsoft pour l'antivirus.</summary>
public static class DefenderPackages
{
    /// <summary>Kit de mise à jour des images d'installation (support.microsoft.com, KB4568292).</summary>
    public static string KitAddress(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "https://go.microsoft.com/fwlink/?linkid=2144828",
        ImageArchitecture.Arm64 => "https://www.microsoft.com/security/encyclopedia/adlpackages.aspx?package=dismpackage&arch=arm",
        _ => "https://go.microsoft.com/fwlink/?linkid=2144531",
    };

    /// <summary>Définitions à installer sur un poste (microsoft.com/wdsi/defenderupdates).</summary>
    public static string InstallerAddress(ImageArchitecture architecture) =>
        "https://go.microsoft.com/fwlink/?LinkID=121721&arch=" + architecture switch { ImageArchitecture.X86 => "x86", ImageArchitecture.Arm64 => "arm64", _ => "x64" };
}

/// <summary>
/// Met à jour l'antivirus d'une image montée avec le kit de Microsoft (KB4568292) : ses fichiers vont dans <c>ProgramData</c>, comme ceux que
/// l'antivirus télécharge lui-même. Le script du kit fait la même chose, mais monte lui-même l'image.
/// </summary>
/// <param name="MountDirectory">Image.</param>
/// <param name="Architecture">Architecture de l'image.</param>
/// <param name="Temporary">Dossier d'extraction.</param>
public sealed record UpdateDefenderAction(string MountDirectory, ImageArchitecture Architecture, string Temporary) : HostedAction
{
    /// <summary>Un kit téléchargé sert encore pendant ce temps : Microsoft en publie un nouveau tous les un à trois mois.</summary>
    private static readonly TimeSpan KitAge = TimeSpan.FromDays(1);

    private static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>Kit fourni (.zip, ou le .cab qu'il contient) ; null = téléchargé.</summary>
    public string? Kit { get; init; }

    /// <summary>Dossier des kits téléchargés.</summary>
    public string Folder { get; init; } = string.Empty;

    public override string Summary => "Mettre à jour Microsoft Defender dans l'image";

    public override IReadOnlyList<string> Details => ["Kit : " + (Kit ?? DefenderPackages.KitAddress(Architecture))];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    /// <summary>Une version déjà présente n'est pas remplacée.</summary>
    public override bool CanRepeat => true;

    private const string EntryName = "Microsoft Defender";

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (DefenderVersions.Read(MountDirectory) is not { } before)
        {
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Info, EntryName) { Detail = "Absent de l'image : rien à mettre à jour" });
            return;
        }

        try
        {
            FileTree.Delete(Temporary);
            var cabinet = ExtractCabinet(Kit ?? await DownloadAsync(context, cancellationToken).ConfigureAwait(false), Temporary);
            var files = Directory.CreateDirectory(Path.Combine(Temporary, "kit")).FullName;
            var result = await context.Processes.RunAsync(
                OperatingSystem.IsWindows()
                    ? new ProcessRequest(context.Tools.ExpandPath, $"{CommandLine.QuoteAlways(cabinet)} -F:* {CommandLine.QuoteAlways(files)}")
                    : new ProcessRequest("cabextract", $"-q -d {CommandLine.QuoteAlways(files)} {CommandLine.QuoteAlways(cabinet)}"),
                null,
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || DefenderVersions.ReadKit(files) is not { } kit)
            {
                throw new InvalidDataException("Ce fichier n'est pas un kit de mise à jour de Microsoft Defender.");
            }

            var changes = Install(files, kit, before, MountDirectory);
            var after = DefenderVersions.Read(MountDirectory) ?? before;
            context.Report($"Microsoft Defender : {before.Text}, puis {after.Text}.");
            context.Contribute(new ReportEntry(ReportSections.Updates, changes ? ReportStatus.Added : ReportStatus.Info, EntryName)
            {
                Detail = changes ? $"Avant : {before.Text}\nAprès : {after.Text}" : $"Déjà présent : {after.Text}",
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DownloadException)
        {
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Refused, EntryName) { Detail = ex.Message });
            throw;
        }
        finally
        {
            FileTree.Delete(Temporary);
        }
    }

    /// <summary>Copie dans l'image ce qui y est plus ancien.</summary>
    /// <returns>Faux si l'image était déjà à jour.</returns>
    internal static bool Install(string kitFolder, DefenderVersions kit, DefenderVersions before, string mountDirectory)
    {
        var changed = false;
        var platforms = Path.Combine(kitFolder, "Platform");
        if (Directory.Exists(platforms) && (kit.Platform is null || before.Platform is null || kit.Platform > before.Platform))
        {
            foreach (var platform in Directory.EnumerateDirectories(platforms))
            {
                var target = DefenderVersions.Local(mountDirectory, DefenderVersions.DataFolder, "Platform", Path.GetFileName(platform));
                CopyTree(platform, target, overwrite: true);

                // Le kit ne contient que ce qui a changé : l'antivirus cherche le reste au même endroit.
                CopyTree(DefenderVersions.Local(mountDirectory, DefenderVersions.ProgramFolder), target, overwrite: false, program: true);
                changed = true;
            }
        }

        var definitions = DefenderVersions.Local(kitFolder, "Definition Updates", "Updates");
        if (Directory.Exists(definitions) && (kit.Definitions is null || before.Definitions is null || kit.Definitions > before.Definitions))
        {
            var target = DefenderVersions.Local(mountDirectory, DefenderVersions.DataFolder, "Definition Updates", "Updates");
            CopyTree(definitions, target, overwrite: true);

            // Programme d'installation des définitions, sans usage dans une image.
            File.Delete(Path.Combine(target, "MpSigStub.exe"));
            changed = true;
        }

        return changed;
    }

    private static void CopyTree(string from, string to, bool overwrite, bool program = false)
    {
        if (!Directory.Exists(from))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(from, "*", Inside))
        {
            if (program && Path.GetExtension(file).ToLowerInvariant() is not (".exe" or ".dll" or ".mui" or ".cat" or ".man" or ".mof" or ".json" or ".psd1" or ".psm1"))
            {
                continue;
            }

            var destination = Path.Combine(to, Path.GetRelativePath(from, file));
            if (!overwrite && File.Exists(destination))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>Cabinet du kit : extrait du .zip s'il le faut.</summary>
    private static string ExtractCabinet(string kit, string temporary)
    {
        if (Path.GetExtension(kit).Equals(".cab", StringComparison.OrdinalIgnoreCase))
        {
            WorkspaceFolders.Create(temporary);
            return kit;
        }

        using var archive = ZipFile.OpenRead(kit);
        var entry = archive.Entries.FirstOrDefault(e => e.Name.StartsWith("defender-dism", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("L'archive ne contient pas « defender-dism-*.cab ».");
        WorkspaceFolders.Create(temporary);
        var cabinet = Path.Combine(temporary, "defender-dism.cab");
        entry.ExtractToFile(cabinet, overwrite: true);
        return cabinet;
    }

    private async Task<string> DownloadAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Folder, $"defender-update-kit-{ImageArchitectures.Tag(Architecture)}.zip");
        if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < KitAge)
        {
            return path;
        }

        WorkspaceFolders.Create(Folder);
        if (context.GetService<FileDownloader>() is { } files)
        {
            await RunAsync(files).ConfigureAwait(false);
            return path;
        }

        using var client = DownloadHttp.CreateClient();
        await RunAsync(new FileDownloader(client)).ConfigureAwait(false);
        return path;

        async Task RunAsync(FileDownloader downloader)
        {
            var temporary = path + ".nouveau";
            await downloader.DownloadAsync(new DownloadRequest { Address = DefenderPackages.KitAddress(Architecture), Destination = temporary }, null, cancellationToken).ConfigureAwait(false);
            FileTree.Replace(temporary, path);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
    }
}
