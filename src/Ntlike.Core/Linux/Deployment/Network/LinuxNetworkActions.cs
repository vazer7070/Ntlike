using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Opération sur l'ISO à servir par le réseau.</summary>
/// <param name="Iso">ISO produite, ou celle de la source.</param>
/// <param name="Settings">Adresses et dossiers.</param>
public abstract record LinuxNetworkAction(string Iso, LinuxNetworkSettings Settings) : HostedAction
{
    /// <summary>Dossier de travail.</summary>
    public required string Work { get; init; }

    public override string Command => "pxe linux";

    public override string CommandOptions => "--iso " + CommandLine.QuoteAlways(Iso);

    /// <summary>Ouvre l'ISO et calcule ce que le serveur doit recevoir.</summary>
    protected async Task<(LinuxNetworkFolder Web, LinuxNetworkFolder Nfs, LinuxNetworkMedia Media)> ReadAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var media = LinuxNetworkMedia.Open(LocalPathFileSystem.PathForThisComputer(Iso));
        try
        {
            var boot = await LinuxNetworkBootFiles.GetAsync(media, Settings.Options.BootFiles, LocalPathFileSystem.PathForThisComputer(Work), context, cancellationToken).ConfigureAwait(false);
            return (media.WebFolder(Settings.Url, Settings.Options, Settings.Nfs, boot), media.NfsFolder(Settings.Options), media);
        }
        catch
        {
            media.Dispose();
            throw;
        }
    }

    /// <summary>Dit comment démarrer et la mémoire qu'il faut.</summary>
    protected void Announce(IHostedActionContext context, LinuxNetworkMedia media)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(media);
        context.Report($"Script iPXE : {Settings.ScriptUrl}");
        context.Report($"Mémoire des postes : {FrenchFormat.Size(media.Memory(Settings.Options))} au moins");
    }
}

/// <summary>Écrit les fichiers à servir dans un dossier de l'ordinateur ou un partage (<c>ntlike pxe linux</c>).</summary>
public sealed record WriteLinuxNetworkAction(string Iso, LinuxNetworkSettings Settings) : LinuxNetworkAction(Iso, Settings)
{
    /// <summary>Sous-dossier du système à exporter par NFS.</summary>
    public const string NfsFolderName = "nfs";

    public override string Summary => "Fichiers d'installation par le réseau";

    public override IReadOnlyList<string> Details => [Settings.Folder!, Settings.Url];

    public override bool HasChecks => false;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var (web, nfs, media) = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        using (media)
        {
            var root = LocalPathFileSystem.PathForThisComputer(Settings.Folder!);
            var total = Math.Max(1, web.Length + nfs.Length);
            long done = 0;
            foreach (var (folder, files) in new[] { (root, web), (Path.Combine(root, NfsFolderName), nfs) })
            {
                foreach (var file in files.Files)
                {
                    await WriteAsync(file, Path.Combine([folder, .. file.Path.Split('/')]), read => context.ReportProgress(100.0 * (done + read) / total), cancellationToken).ConfigureAwait(false);
                    done += file.Length;
                }

                // Windows demande un droit particulier pour créer un lien ; aucun installeur ne dépend des siens par le web.
                foreach (var (path, target) in OperatingSystem.IsWindows() ? [] : files.Links)
                {
                    var link = Path.Combine([folder, .. path.Split('/')]);
                    Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                    if (!Path.Exists(link) && new FileInfo(link).LinkTarget is null)
                    {
                        File.CreateSymbolicLink(link, target);
                    }
                }
            }

            context.Report($"{FrenchFormat.Size(web.Length + nfs.Length)} dans {root}");
            Announce(context, media);
            if (nfs.Files.Count > 0)
            {
                context.Report($"À exporter par NFS : {Path.Combine(root, NfsFolderName)} → {Settings.Nfs}");
            }
        }
    }

    private static async Task WriteAsync(LinuxNetworkFile file, string path, Action<long> progress, CancellationToken cancellationToken)
    {
        if (new FileInfo(path) is { Exists: true } there && there.Length == file.Length && (there.LastWriteTimeUtc - file.ModifiedUtc).Duration() <= TimeSpan.FromSeconds(2))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".ntlike-new";
        await using (var source = file.Open())
        await using (var target = File.Create(temporary))
        {
            var buffer = new byte[1 << 20];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                progress(written);
            }
        }

        File.SetLastWriteTimeUtc(temporary, file.ModifiedUtc);
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>Envoie les fichiers à servir au serveur, par SSH (<c>ntlike pxe linux</c>).</summary>
public sealed record PublishLinuxNetworkAction(string Iso, LinuxNetworkSettings Settings, ISecretResolver Secrets) : LinuxNetworkAction(Iso, Settings)
{
    private FogSshSettings Ssh => Settings.Ssh!;

    public override string Summary => "Fichiers d'installation vers " + Ssh.Host;

    public override IReadOnlyList<string> Details =>
        [$"{Ssh.UserName}@{Ssh.Host}:{Settings.ServerFolder ?? "racine web/ntlike/" + Settings.Name}", Settings.Url, .. Settings.NfsFolder is { } nfs ? [nfs] : Array.Empty<string>()];

    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var shell = await FogServerShell.OpenAsync(context, Ssh, Secrets, cancellationToken).ConfigureAwait(false);
        var publisher = new LinuxNetworkPublisher(shell, SudoPassword());
        var target = await TargetAsync(publisher, cancellationToken).ConfigureAwait(false);
        var iso = new FileInfo(LocalPathFileSystem.PathForThisComputer(Iso));
        await publisher.CheckAsync(Settings.NfsFolder ?? target, iso.Exists ? iso.Length : 0, context.Fail, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var (web, nfs, media) = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        using (media)
        using (var shell = await FogServerShell.OpenAsync(context, Ssh, Secrets, cancellationToken).ConfigureAwait(false))
        {
            var publisher = new LinuxNetworkPublisher(shell, SudoPassword());
            var target = await TargetAsync(publisher, cancellationToken).ConfigureAwait(false);
            if (nfs.Files.Count > 0)
            {
                var system = await publisher.PublishAsync(nfs, Settings.NfsFolder!, context.ReportProgress, cancellationToken).ConfigureAwait(false);
                context.Report($"{FrenchFormat.Size(system)} envoyés dans {Settings.NfsFolder}");
            }

            var sent = await publisher.PublishAsync(web, target, context.ReportProgress, cancellationToken).ConfigureAwait(false);
            context.Report($"{FrenchFormat.Size(sent)} envoyés dans {target}");
            Announce(context, media);
        }
    }

    private async Task<string> TargetAsync(LinuxNetworkPublisher publisher, CancellationToken cancellationToken) =>
        Settings.ServerFolder ?? $"{await publisher.WebRootAsync(cancellationToken).ConfigureAwait(false)}/ntlike/{Settings.Name}";

    private string? SudoPassword() => Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, "Mot de passe SSH du serveur FOG") : null;
}
