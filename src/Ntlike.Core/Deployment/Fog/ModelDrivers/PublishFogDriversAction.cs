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

    public override OutsideEffect? Effect => new DestinationEffect(Ssh.Host);

    public override IReadOnlyList<string> Details =>
        [$"{Ssh.UserName}@{Ssh.Host}:{Kit.ServerDirectory}", .. Kit.Models.Select(m => $"{m.Model} : {m.Source}")];

    public override string Command => "fog drivers";

    public override IReadOnlyList<HostedSecret> CommandSecrets => Ssh.Secrets(Secrets);

    public override IEnumerable<string?> Definition => [.. base.Definition, Kit.FosScript(), Kit.InstallScript(), .. Kit.Models.SelectMany(m => m.Excluded)];

    public override IEnumerable<string> Reads => Kit.Models.Select(m => m.Source);

    /// <summary>Clé du serveur, compte, dossier inscriptible et place.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        using var shell = await ConnectAsync(context, cancellationToken).ConfigureAwait(false);
        await new FogDriverPublisher(Kit, shell, SudoPassword()).CheckAsync(context.Fail, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        using var shell = await ConnectAsync(context, cancellationToken).ConfigureAwait(false);
        var result = await new FogDriverPublisher(Kit, shell, SudoPassword()).PublishAsync(context.Report, context.ReportProgress, cancellationToken).ConfigureAwait(false);
        var size = (result.SentBytes / 1048576.0).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR"));
        context.Report($"{result.Sent} fichiers envoyés ({size} Mo), {result.Unchanged} à jour, {result.Removed} retirés.");
        if (!result.ScriptsInstalled)
        {
            context.Warn($"Script de FOS à installer sur le serveur : sudo sh ~/.ntlike-fog/{FogDriverKit.InstallFileName}");
        }
    }

    private Task<IFogServerShell> ConnectAsync(IHostedActionContext context, CancellationToken cancellationToken) => FogServerShell.OpenAsync(context, Ssh, Secrets, cancellationToken);

    private string? SudoPassword() => Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, "Mot de passe SSH du serveur FOG") : null;
}
