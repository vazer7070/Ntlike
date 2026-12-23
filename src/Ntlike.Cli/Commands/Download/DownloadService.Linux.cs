using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Imaging;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Famille de Windows ou distribution Linux, telle que l'écrit <c>download list --families --json</c>.</summary>
internal sealed record DownloadFamilyJson(string Id, string Name, bool Linux, bool Listed, string? PageAddress);

/// <summary>Version d'une distribution, telle que l'écrit <c>download list --versions --json</c>.</summary>
internal sealed record LinuxVersionJson(string Family, string Version, string Name, string? Codename, DateOnly? Date, DateOnly? EndOfSupport, bool LongTerm);

/// <summary>Fichier d'une distribution, tel que l'écrit <c>download list --json</c>.</summary>
internal sealed record LinuxFileJson(
    string Id,
    string Name,
    string Version,
    string? Architecture,
    string Edition,
    string FileName,
    DateOnly? Date,
    DateOnly? EndOfSupport,
    long? Size,
    string? Checksum,
    string? ChecksumAddress,
    string Address,
    string? PageAddress)
{
    public static LinuxFileJson Of(LinuxDownload file) => new(
        file.Id,
        file.Name,
        file.Version,
        file.Architecture,
        file.Edition,
        file.FileName,
        file.Date,
        file.EndOfSupport,
        file.ShownSize,
        file.Checksum,
        file.ChecksumAddress,
        file.Address,
        file.Page);
}

/// <summary>Distributions Linux.</summary>
internal sealed partial class DownloadService
{
    private LinuxDownloadService? _linux;

    /// <summary>Distributions ; celles de NTLike par défaut.</summary>
    public LinuxDownloadSources? LinuxSources { get; init; }

    private LinuxDownloadService Linux => _linux ??= new LinuxDownloadService(connection.Client, Path.Combine(CacheFolder, "Linux"), LinuxSources);

    /// <summary>Familles de Windows, puis distributions Linux.</summary>
    public IReadOnlyList<DownloadFamilyJson> ListFamilies() =>
    [
        .. Families.Select(f => new DownloadFamilyJson(f == WindowsFamily.Server ? "server" : f.ToString().ToLowerInvariant(), WindowsReleases.NameOf(f), false, true, Catalogs.PageOf(f))),
        .. Linux.Systems.Select(s => new DownloadFamilyJson(s.Id, s.Name, true, s.IsListed, s.Page)),
    ];

    /// <summary>Distribution que désigne un nom ou le début d'un identifiant (<c>ubuntu/24.04</c>) ; null si ce n'en est pas une.</summary>
    public LinuxDownloadSystem? FindLinux(string? text) => string.IsNullOrWhiteSpace(text) ? null : Linux.FindSystem(text.Split('/', 2)[0]);

    /// <summary>Versions d'une distribution, la plus récente d'abord.</summary>
    public Task<LinuxVersionList> ListLinuxVersionsAsync(LinuxDownloadSystem system, bool refresh, CancellationToken cancellationToken) =>
        Linux.GetVersionsAsync(system.Id, refresh, cancellationToken);

    /// <summary>Fichiers d'une version ; sans version, ceux de la version proposée d'abord.</summary>
    /// <exception cref="CliException">Version inconnue, ou distribution sans liste.</exception>
    /// <exception cref="DownloadException">Aucun site n'a répondu.</exception>
    public async Task<LinuxFileList> ListLinuxFilesAsync(LinuxDownloadSystem system, string? release, bool refresh, CancellationToken cancellationToken)
    {
        EnsureListed(system);
        var list = await Linux.GetVersionsAsync(system.Id, refresh, cancellationToken).ConfigureAwait(false);
        if (list.Versions.Count == 0)
        {
            throw new DownloadException(DownloadErrorKind.Network, list.Errors.FirstOrDefault() ?? "Aucune version trouvée chez l'éditeur.");
        }

        var version = string.IsNullOrWhiteSpace(release) ? list.Default : list.Versions.FirstOrDefault(v => LinuxDownloadService.IsNamed(v, release));
        return version is null
            ? throw new CliException(ExitCodes.InvalidArguments, $"Version inconnue de {system.Name} : {release}.", $"Versions : ntlike download list {system.Id} --versions")
            : await Linux.GetFilesAsync(system.Id, version.Version, refresh, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fichier désigné par <c>système[/version[/fichier]]</c>, avec sa taille et son empreinte.</summary>
    /// <exception cref="CliException">Fichier inconnu, ou distribution sans liste.</exception>
    /// <exception cref="DownloadException">Aucun site n'a répondu, ou fichier retiré.</exception>
    public async Task<LinuxDownload> FindLinuxFileAsync(LinuxDownloadSystem system, string id, CancellationToken cancellationToken)
    {
        EnsureListed(system);
        var file = await Linux.FindAsync(id, cancellationToken).ConfigureAwait(false) ?? throw Unknown(id.Trim());
        return await Linux.ResolveAsync(file, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureListed(LinuxDownloadSystem system)
    {
        if (!system.IsListed)
        {
            throw new CliException(ExitCodes.Error, $"{system.Name} : aucune liste lisible ; page : {system.Page}", "Avec l'adresse du fichier : ntlike download url <adresse>");
        }
    }
}
