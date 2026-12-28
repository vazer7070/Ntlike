using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Écrit le paquet zip d'un snapin : le script de NTLike et l'installateur.</summary>
public sealed record FogSnapinPackAction : HostedAction
{
    private readonly FogSnapinPackJob _job;

    internal FogSnapinPackAction(FogSnapinPackJob job, string destination)
    {
        _job = job;
        Destination = destination;
    }

    /// <summary>Fichier zip.</summary>
    public string Destination { get; }

    /// <summary>Position du logiciel dans le preset.</summary>
    public int SoftwareIndex => _job.Package.Index;

    /// <summary>Le paquet contient des arguments secrets.</summary>
    public bool HasSecrets => _job.SecretArguments is not null;

    public override string Summary => $"Paquet zip du snapin « {_job.Package.Name} »";

    public override IReadOnlyList<string> Details
    {
        get
        {
            var package = _job.Package;
            var installer = package switch
            {
                { Source: not null, CopyFolder: true } => "Dossier : " + WinPath.GetDirectoryName(package.Source),
                { Source: not null } => "Fichier : " + package.Source,
                { Download: { } download } => $"Dossier : {download.Directory} ({download.Origin})",
                { RemoteSource: { } remote } => "Téléchargé par le poste : " + remote,
                _ => null,
            };
            return installer is null ? ["Paquet : " + Destination] : ["Paquet : " + Destination, installer];
        }
    }

    public override string Command => "fog artifacts";

    public override string CommandOptions => string.Create(
        CultureInfo.InvariantCulture,
        $"--only snapins --item {SoftwareIndex + 1} --output {CommandLine.QuoteAlways(WinPath.GetDirectoryName(WinPath.GetDirectoryName(Destination)!)!)}");

    public override bool AsksConfirmation => false;

    public override IReadOnlyList<HostedSecret> CommandSecrets => _job.SecretArguments is null || _job.Resolver is null ? []
        : HostedSecret.Of(_job.Package.Path + ".secretArguments", _job.Package.SecretPurpose!, _job.Package.SecretArguments, _job.Resolver);

    public override bool HasChecks => false;

    public override IEnumerable<string?> Definition => [.. base.Definition, .. _job.Package.Definition];

    public override IEnumerable<string> Reads => _job.Package.Reads;

    public override bool UsesSecret(string value) => _job.SecretArguments == value;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return WriteAsync(LocalPathFileSystem.PathForThisComputer, LocalPathFileSystem.PathForThisComputer(Destination), context.Report, context.ReportProgress, cancellationToken);
    }

    /// <summary>Écrit le paquet hors d'une construction, sur un ordinateur où les chemins du plan peuvent avoir une autre forme.</summary>
    /// <param name="locate">Chemin local d'un fichier du plan ; null s'il n'est pas accessible.</param>
    /// <param name="destination">Fichier zip.</param>
    /// <param name="report">Reçoit une ligne si l'installateur n'est pas dans le paquet.</param>
    /// <param name="progress">Avancement, de 0 à 100.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="FileNotFoundException">Fichier d'installation introuvable.</exception>
    public async Task WriteAsync(Func<string, string?> locate, string destination, Action<string>? report = null, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(locate);
        ArgumentException.ThrowIfNullOrEmpty(destination);
        var package = _job.Package;
        var sources = new FogSnapinSources(
            package.Source is { } source ? locate(source) : null,
            package.Download is { } download ? locate(download.Directory) : null,
            destination) { ChecksContent = true };
        using var content = FogSnapinContent.Find(package, _job.SecretArguments, sources, cancellationToken)
            ?? throw new FileNotFoundException($"Fichier introuvable : {package.Source}");
        if (content.IsMissingInstaller)
        {
            report?.Invoke($"« {package.Name} » : installateur non récupéré, le poste le téléchargera.");
        }

        await content.SaveAsync(destination, progress, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Snapin et arguments secrets en clair. N'est pas un enregistrement : rien n'en est affiché.</summary>
internal sealed class FogSnapinPackJob(FogSnapinPackage package, string? secretArguments, ISecretResolver? resolver = null)
{
    public FogSnapinPackage Package { get; } = package;

    public string? SecretArguments { get; } = secretArguments;

    public ISecretResolver? Resolver { get; } = resolver;
}
