using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>Envoie une image FOG faite par NTLike dans <c>/images</c> et inscrit sa définition par l'API (<c>ntlike fog capture</c>).</summary>
public sealed record PublishFogImageAction(FogOptions Fog, FogImageDefinition Image, FogSshSettings Ssh, ISecretResolver Secrets) : HostedAction
{
    /// <summary>Dossier de l'image sur l'ordinateur.</summary>
    public required string Folder { get; init; }

    /// <summary>Vrai si le plan refait l'image avant de l'envoyer.</summary>
    public bool IsRebuilt { get; init; }

    public override string Summary => $"Image FOG {Image.Name} vers {Ssh.Host}";

    public override OutsideEffect? Effect => new DestinationEffect(Ssh.Host);

    public override IReadOnlyList<string> Details => [Folder, $"{Ssh.UserName}@{Ssh.Host}:{FogImagePublisher.DefaultRoot}/{Image.Path}"];

    public override string Command => "fog capture";

    public override IReadOnlyList<HostedSecret> CommandSecrets => [.. Ssh.Secrets(Secrets), .. FogCredentials.SecretsOf(Fog, Secrets)];

    public override IEnumerable<string?> Definition =>
        [.. base.Definition, StepFingerprint.Describe(Image), Fog.ServerUrl, Fog.ImagePath, StepFingerprint.Describe(Fog.StorageGroupId), StepFingerprint.Describe(Ssh)];

    /// <summary>Compte et droits de l'API, nœud de stockage, puis compte SSH, droits et place.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var client = await ConnectApiAsync(context, cancellationToken).ConfigureAwait(false);
        FogImage? existing = null;
        FogImageDestination? destination = null;
        if (client is not null)
        {
            await client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
            existing = await client.FindImageByNameAsync(Image.Name!, cancellationToken).ConfigureAwait(false);
            if (existing?.Protected == true)
            {
                context.Fail(ProtectedImage(Image.Name));
            }

            await FogPublisher.CheckRightsAsync(client, [(FogClasses.Image, existing is null ? FogRight.Create : FogRight.Edit)], context.Fail, cancellationToken).ConfigureAwait(false);
            destination = await FogImageDestination.FindAsync(client, Fog.StorageGroupId, existing?.Id, cancellationToken).ConfigureAwait(false);
        }

        if (destination?.Problem is { } problem)
        {
            context.Fail(problem);
            return;
        }

        var ssh = Access(destination);
        using var shell = await FogServerShell.OpenAsync(context, ssh, Secrets, cancellationToken).ConfigureAwait(false);
        if (destination is not null && !await ReachesNodeAsync(destination, shell, ssh.Host, cancellationToken).ConfigureAwait(false))
        {
            if (!HasNodeAccess)
            {
                context.Fail(NeedsNodeAccess(destination));
                return;
            }

            context.Warn($"Les postes liront l'image sur le nœud {destination.Label}, et non sur {ssh.Host}.");
        }

        await new FogImagePublisher(shell, destination?.Root ?? FogImagePublisher.DefaultRoot, SudoPassword())
            .CheckAsync(LocalFolder, PathOf(existing), IsRebuilt, context.Fail, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var client = await ConnectApiAsync(context, cancellationToken).ConfigureAwait(false);
        var existing = client is null ? null : await client.FindImageByNameAsync(Image.Name!, cancellationToken).ConfigureAwait(false);
        if (existing?.Protected == true)
        {
            throw new InvalidOperationException(ProtectedImage(Image.Name));
        }

        var path = PathOf(existing);
        var destination = client is null ? null : await FogImageDestination.FindAsync(client, Fog.StorageGroupId, existing?.Id, cancellationToken).ConfigureAwait(false);
        if (destination?.Problem is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        var root = destination?.Root ?? FogImagePublisher.DefaultRoot;
        var ssh = Access(destination);
        bool? isThere = null;
        using (var shell = await FogServerShell.OpenAsync(context, ssh, Secrets, cancellationToken).ConfigureAwait(false))
        {
            isThere = destination is null ? null : await ReachesNodeAsync(destination, shell, ssh.Host, cancellationToken).ConfigureAwait(false);
            if (isThere == false && !HasNodeAccess)
            {
                throw new InvalidOperationException(NeedsNodeAccess(destination!));
            }

            var sent = await new FogImagePublisher(shell, root, SudoPassword()).PublishAsync(LocalFolder, path, context.ReportProgress, context.Warn, cancellationToken).ConfigureAwait(false);
            context.Report($"{FrenchFormat.Size(sent)} envoyés dans {ssh.Host}:{root}/{path}");
        }

        if (client is not null)
        {
            var id = await RegisterAsync(client, existing, path, cancellationToken).ConfigureAwait(false);
            if (Fog.StorageGroupId is { } group)
            {
                await FogImageDestination.AttachAsync(client, id, group, cancellationToken).ConfigureAwait(false);
            }

            if (existing?.Extra?.TryGetValue("generation", out var generation) == true && generation.ToString() is not ("0" or ""))
            {
                // Seule une capture par FOS change ce numéro, auquel FOG rattache ses empreintes.
                context.Warn("Cette image remplace une capture de FOS : le contrôle d'intégrité de FOG la dira différente.");
            }

            if (isThere == false)
            {
                context.Warn($"Image « {Image.Name} » inscrite. Vérifiez sa présence sur le nœud {destination!.Label}.");
            }
            else
            {
                context.Report($"Image « {Image.Name} » prête à déployer.");
            }
        }
    }

    private async Task<bool> ReachesNodeAsync(FogImageDestination destination, IFogServerShell shell, string host, CancellationToken token)
    {
        var reached = await destination.IsReachedByAsync(shell, host, token).ConfigureAwait(false);
        // Sans adresse publiée ni groupe demandé, conserver le serveur par défaut des installations simples.
        return reached ?? (string.IsNullOrWhiteSpace(destination.Node?.Ip) && Fog.StorageGroupId is null);
    }

    /// <summary>Le preset donne l'accès du nœud de stockage.</summary>
    private bool HasNodeAccess => Fog.Capture.Ssh is { Enabled: true };

    /// <summary>Accès qui reçoit l'image : sans hôte dans le preset, celui du nœud est à l'adresse que FOG lui connaît.</summary>
    private FogSshSettings Access(FogImageDestination? destination) =>
        HasNodeAccess && string.IsNullOrWhiteSpace(Fog.Capture.Ssh!.Host) && destination?.Node?.Ip?.Trim() is { Length: > 0 } address ? Ssh with { Host = address } : Ssh;

    private static string NeedsNodeAccess(FogImageDestination destination) => $"Image à envoyer au nœud de stockage {destination.Label} : indiquez son accès SSH.";

    /// <summary>Refus d'une image protégée : seule l'interface web de FOG l'applique, son API écrit quand même.</summary>
    internal static string ProtectedImage(string? name) => $"L'image FOG « {name} » est protégée contre l'écrasement.";

    /// <summary>Sans dossier demandé, une image connue garde le sien.</summary>
    private string PathOf(FogImage? existing) => string.IsNullOrWhiteSpace(Fog.ImagePath) && existing?.Path is { Length: > 0 } known ? known : Image.Path!;

    private string LocalFolder => LocalPathFileSystem.PathForThisComputer(Folder);

    /// <summary>Définition conforme aux fichiers : leur type et leur format ne dépendent pas des réglages d'une image déjà connue.</summary>
    private async Task<int> RegisterAsync(FogApiClient client, FogImage? existing, string path, CancellationToken cancellationToken)
    {
        var size = Path.Combine(LocalFolder, "ntlike.size");
        var content = new FogImageDefinition
        {
            Path = path,
            OsId = Image.OsId,
            ImageTypeId = Image.ImageTypeId,
            ImagePartitionTypeId = Image.ImagePartitionTypeId,
            Format = Image.Format,
            Compress = Image.Compress,
            IsEnabled = true,
            Size = File.Exists(size) ? (await File.ReadAllTextAsync(size, cancellationToken).ConfigureAwait(false)).Trim() : null,
            SectorSize = 512,
        };
        var id = existing?.Id ?? (await client.CreateImageAsync(Image, cancellationToken).ConfigureAwait(false)).Id
            ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant de l'image créée.");
        await client.UpdateImageAsync(id, content, cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>API du serveur ; null sans adresse : seuls les fichiers sont alors envoyés.</summary>
    private async Task<FogApiClient?> ConnectApiAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (!FogServerAddress.TryParse(Fog.ServerUrl, out _))
        {
            return null;
        }

        var options = FogApiClientOptions.FromPreset(Fog, Secrets, context.Warn);
        return context.GetService<IFogCaptureClientFactory>() is { } factory
            ? await factory.CreateAsync(options, cancellationToken).ConfigureAwait(false)
            : await FogApiClient.CreateAsync(options, cancellationToken).ConfigureAwait(false);
    }

    private string? SudoPassword() => Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, Ssh.Purpose) : null;
}
