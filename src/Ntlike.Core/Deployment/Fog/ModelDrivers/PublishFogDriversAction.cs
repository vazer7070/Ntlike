using System.Globalization;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Ouvre l'accès SSH au serveur FOG ; service remplaçable (<see cref="IHostedActionContext.GetService{T}"/>).</summary>
public interface IFogServerShellFactory
{
    Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken);
}

/// <summary>Envoie les pilotes par modèle au serveur FOG et installe le script de FOS (<c>ntlike fog drivers</c>).</summary>
public sealed record PublishFogDriversAction(FogDriverKit Kit, FogSshSettings Ssh, ISecretResolver Secrets) : HostedAction
{
    /// <summary>Kit écrit dans le dossier de sortie, pour une installation à la main.</summary>
    public required string KitDirectory { get; init; }

    public override string Summary => $"Pilotes de {(Kit.Models.Count == 1 ? Kit.Models[0].Model : $"{Kit.Models.Count} modèles")} vers {Ssh.Host}";

    public override IReadOnlyList<string> Details =>
        [$"{Ssh.UserName}@{Ssh.Host}:{Kit.ServerDirectory}", .. Kit.Models.Select(m => $"{m.Model} : {m.Source}")];

    public override string Command => "fog drivers";

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var shell = context.GetService<IFogServerShellFactory>() is { } factory
            ? await factory.ConnectAsync(Ssh, Secrets, cancellationToken).ConfigureAwait(false)
            : await FogServerShell.ConnectAsync(Ssh, Secrets, cancellationToken).ConfigureAwait(false);
        var password = Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, "Mot de passe SSH du serveur FOG") : null;
        var result = await new FogDriverPublisher(Kit, shell, password).PublishAsync(context.Report, context.ReportProgress, cancellationToken).ConfigureAwait(false);
        var size = (result.SentBytes / 1048576.0).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR"));
        context.Report($"{result.Sent} fichiers envoyés ({size} Mo), {result.Unchanged} à jour, {result.Removed} retirés.");
        if (!result.ScriptsInstalled)
        {
            context.Warn($"Script de FOS à installer sur le serveur : sudo sh ~/.ntlike-fog/{FogDriverKit.InstallFileName}");
        }
    }
}
