using System.Globalization;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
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

    public override string Summary => $"Image FOG {Image.Name} vers {Ssh.Host}";

    public override IReadOnlyList<string> Details => [Folder, $"{Ssh.UserName}@{Ssh.Host}:{FogImagePublisher.DefaultRoot}/{Image.Path}"];

    public override string Command => "fog capture";

    /// <summary>Compte SSH, droits sur <c>/images</c>, puis compte et droits de l'API.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var client = await ConnectApiAsync(context, cancellationToken).ConfigureAwait(false);
        var root = FogImagePublisher.DefaultRoot;
        if (client is not null)
        {
            await client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
            var existing = await client.FindImageByNameAsync(Image.Name!, cancellationToken).ConfigureAwait(false);
            if (existing?.Protected == true)
            {
                context.Fail(ProtectedImage);
            }

            await FogPublisher.CheckRightsAsync(client, [(FogClasses.Image, existing is null ? FogRight.Create : FogRight.Edit)], context.Fail, cancellationToken).ConfigureAwait(false);
            root = await RootAsync(client, cancellationToken).ConfigureAwait(false);
        }

        using var shell = await ConnectShellAsync(context, cancellationToken).ConfigureAwait(false);
        await new FogImagePublisher(shell, root, SudoPassword()).CheckAsync(FogImagePublisher.Files(LocalFolder).Sum(f => f.Length), context.Fail, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var client = await ConnectApiAsync(context, cancellationToken).ConfigureAwait(false);
        var existing = client is null ? null : await client.FindImageByNameAsync(Image.Name!, cancellationToken).ConfigureAwait(false);
        if (existing?.Protected == true)
        {
            throw new InvalidOperationException(ProtectedImage);
        }

        // Sans dossier demandé, une image connue garde le sien.
        var path = string.IsNullOrWhiteSpace(Fog.ImagePath) && existing?.Path is { Length: > 0 } known ? known : Image.Path!;
        var root = client is null ? FogImagePublisher.DefaultRoot : await RootAsync(client, cancellationToken).ConfigureAwait(false);
        using (var shell = await ConnectShellAsync(context, cancellationToken).ConfigureAwait(false))
        {
            var sent = await new FogImagePublisher(shell, root, SudoPassword()).PublishAsync(LocalFolder, path, context.ReportProgress, cancellationToken).ConfigureAwait(false);
            context.Report($"{FrenchFormat.Size(sent)} envoyés dans {root}/{path}");
        }

        if (client is not null)
        {
            await RegisterAsync(client, existing, path, cancellationToken).ConfigureAwait(false);
            context.Report($"Image « {Image.Name} » prête à déployer.");
        }
    }

    private string ProtectedImage => $"L'image FOG « {Image.Name} » est protégée contre l'écrasement.";

    private string LocalFolder => OperatingSystem.IsWindows() ? Folder : Folder.Replace('\\', '/');

    /// <summary>Définition conforme aux fichiers : leur type et leur format ne dépendent pas des réglages d'une image déjà connue.</summary>
    private async Task RegisterAsync(FogApiClient client, FogImage? existing, string path, CancellationToken cancellationToken)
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
            Generation = existing is null ? null : Generation(existing) + 1,
        };
        var id = existing?.Id ?? (await client.CreateImageAsync(Image, cancellationToken).ConfigureAwait(false)).Id
            ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant de l'image créée.");
        await client.UpdateImageAsync(id, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Numéro de la capture en place ; null si ce serveur n'en tient pas.</summary>
    private static int? Generation(FogImage image) =>
        image.Extra?.TryGetValue("generation", out var value) == true && int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>Racine des images du nœud maître, celui où FOG range une capture.</summary>
    private async Task<string> RootAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        var nodes = (await client.ListStorageNodesAsync(cancellationToken).ConfigureAwait(false)).Data.Where(n => n.IsEnabled != false && !string.IsNullOrWhiteSpace(n.Path)).ToList();
        var node = nodes.FirstOrDefault(n => n.IsMaster == true && (Fog.StorageGroupId is null || n.StorageGroupId == Fog.StorageGroupId));
        return (node ?? nodes.FirstOrDefault())?.Path ?? FogImagePublisher.DefaultRoot;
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

    private async Task<IFogServerShell> ConnectShellAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
        context.GetService<IFogServerShellFactory>() is { } factory
            ? await factory.ConnectAsync(Ssh, Secrets, cancellationToken).ConfigureAwait(false)
            : await FogServerShell.ConnectAsync(Ssh, Secrets, cancellationToken).ConfigureAwait(false);

    private string? SudoPassword() => Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, "Mot de passe SSH du serveur FOG") : null;
}
