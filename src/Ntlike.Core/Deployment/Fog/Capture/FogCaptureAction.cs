using System.Diagnostics;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>Ouvre la connexion au serveur FOG ; service remplaçable (<see cref="IHostedActionContext.GetService{T}"/>).</summary>
public interface IFogCaptureClientFactory
{
    Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken);
}

/// <summary>
/// Crée l'image, l'hôte et la tâche de capture dans FOG, démarre la machine virtuelle et suit la tâche jusqu'à la fin
/// (<c>ntlike fog capture</c>). L'hôte et la tâche d'une capture interrompue sont repris ; ils sont retirés à la fin.
/// </summary>
public sealed record FogCaptureAction(FogOptions Fog, FogImageDefinition Image, ISecretResolver Secrets) : HostedAction
{
    /// <summary>Description de l'hôte FOG créé par NTLike : seul un hôte qui la porte est remplacé ou supprimé.</summary>
    public const string HostDescription = "Machine de capture NTLike";

    /// <summary>Script de la machine virtuelle, écrit par le plan.</summary>
    public required string ScriptPath { get; init; }

    public string ImageName => Image.Name!;

    public string HostName => FogCapturePlanner.HostName(Fog.Capture.HostName);

    public override string Summary => $"Capture de {ImageName} par FOG";

    public override IReadOnlyList<string> Details =>
    [
        $"Serveur : {Fog.ServerUrl}",
        $"Image : {ImageName} (/images/{Image.Path})",
        $"Hôte : {HostName}, {Fog.Capture.TimeoutMinutes} min au plus",
    ];

    public override string Command => "fog capture";

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var mac = await ReadMacAsync(context, cancellationToken).ConfigureAwait(false);
        var options = FogApiClientOptions.FromPreset(Fog, Secrets, context.Warn);
        using var client = context.GetService<IFogCaptureClientFactory>() is { } factory
            ? await factory.CreateAsync(options, cancellationToken).ConfigureAwait(false)
            : await FogApiClient.CreateAsync(options, cancellationToken).ConfigureAwait(false);

        var image = await PrepareImageAsync(client, context, cancellationToken).ConfigureAwait(false);
        var host = await PrepareHostAsync(client, mac, image, cancellationToken).ConfigureAwait(false);
        int? task = null;
        try
        {
            task = await client.CreateCaptureTaskAsync(host, $"Capture NTLike : {ImageName}", shutdown: true, wol: false, cancellationToken).ConfigureAwait(false);
            await MachineAsync(context, "Start", cancellationToken).ConfigureAwait(false);
            await FollowAsync(client, task.Value, context, cancellationToken).ConfigureAwait(false);
            task = null;
        }
        finally
        {
            await CleanAsync(client, host, task, context).ConfigureAwait(false);
        }

        var captured = await client.GetImageAsync(image, cancellationToken).ConfigureAwait(false);
        context.Report($"Image « {captured?.Name ?? ImageName} » capturée.");
    }

    internal string Arguments(string verb) =>
        ActionText.PowerShellArguments + " " + CommandLine.QuoteAlways(ScriptPath) + " -Action " + verb;

    private async Task<int> PrepareImageAsync(FogApiClient client, IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (await client.FindImageByNameAsync(ImageName, cancellationToken).ConfigureAwait(false) is not { Id: { } id } existing)
        {
            var created = await client.CreateImageAsync(Image, cancellationToken).ConfigureAwait(false);
            return created.Id ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant de l'image créée.");
        }

        if (existing.OsId != Image.OsId)
        {
            await client.UpdateImageAsync(id, new FogImageDefinition { OsId = Image.OsId }, cancellationToken).ConfigureAwait(false);
        }

        context.Report($"L'image « {ImageName} » existe : son contenu est remplacé.");
        return id;
    }

    /// <summary>Hôte de la machine virtuelle : repris s'il existe déjà avec cette adresse MAC.</summary>
    private async Task<int> PrepareHostAsync(FogApiClient client, string mac, int image, CancellationToken cancellationToken)
    {
        var host = await client.FindHostByMacAsync(mac, cancellationToken).ConfigureAwait(false);
        if (host is null && await client.FindHostByNameAsync(HostName, cancellationToken).ConfigureAwait(false) is { Id: { } named } other)
        {
            if (other.Description != HostDescription)
            {
                throw new InvalidOperationException($"L'hôte FOG « {HostName} » existe déjà : changez deployment.fog.capture.hostName.");
            }

            await client.CancelHostTaskAsync(named, cancellationToken).ConfigureAwait(false);
            await client.DeleteHostAsync(named, cancellationToken).ConfigureAwait(false);
        }

        if (host?.Id is { } id)
        {
            await client.CancelHostTaskAsync(id, cancellationToken).ConfigureAwait(false);
            await client.UpdateHostAsync(id, new FogHostUpdate { ImageId = image, Description = HostDescription }, cancellationToken).ConfigureAwait(false);
            return id;
        }

        var created = await client.RegisterHostAsync(
            new FogHostRegistration { Name = HostName, Macs = [mac], Description = HostDescription, ImageId = image }, cancellationToken).ConfigureAwait(false);
        return created.Id ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant de l'hôte créé.");
    }

    private async Task FollowAsync(FogApiClient client, int task, IHostedActionContext context, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        string? state = null;
        var warned = false;
        var progress = new Callback(p =>
        {
            if (p.State != state)
            {
                state = p.State;
                context.Report($"Tâche {p.TaskId} : {state}");
            }

            if (p.Percent is { } percent)
            {
                context.ReportProgress(percent);
            }

            if (!warned && p.StateId == FogTaskStates.Queued && clock.Elapsed > TimeSpan.FromMinutes(5))
            {
                warned = true;
                context.Warn("La machine n'a pas encore contacté FOG : vérifiez son démarrage PXE dans Hyper-V.");
            }
        });
        var result = await client.WaitForTaskAsync(task, progress, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(Fog.Capture.TimeoutMinutes), cancellationToken).ConfigureAwait(false);
        if (result.Outcome != FogTaskOutcome.Completed)
        {
            throw new InvalidOperationException(result.Outcome switch
            {
                FogTaskOutcome.TimedOut when result.LastState?.StateId == FogTaskStates.Queued => "La machine n'a jamais contacté FOG : vérifiez le commutateur virtuel et le DHCP (options PXE).",
                FogTaskOutcome.TimedOut => $"La capture n'est pas terminée après {Fog.Capture.TimeoutMinutes} minutes (deployment.fog.capture.timeoutMinutes).",
                FogTaskOutcome.Cancelled => "La capture a été annulée dans FOG.",
                FogTaskOutcome.NotFound => "La tâche de capture a disparu de FOG.",
                _ => "FOG a signalé l'échec de la capture : voir les journaux d'images du serveur.",
            });
        }
    }

    /// <summary>Annule la tâche inachevée et retire l'hôte, même après une annulation.</summary>
    private async Task CleanAsync(FogApiClient client, int host, int? task, IHostedActionContext context)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            if (task is { } id)
            {
                await client.CancelTaskAsync(id, timeout.Token).ConfigureAwait(false);
            }

            if (Fog.Capture.RemoveWhenDone)
            {
                await client.DeleteHostAsync(host, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Warn($"Hôte FOG « {HostName} » à supprimer à la main : {ex.Message}");
        }
    }

    private async Task<string> ReadMacAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var output = await MachineAsync(context, "State", cancellationToken).ConfigureAwait(false);
        var mac = output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length == 12 && w.All(char.IsAsciiHexDigit));
        return mac ?? throw new InvalidOperationException("La machine virtuelle de capture n'existe pas : relancez la capture depuis la construction.");
    }

    private async Task<string> MachineAsync(IHostedActionContext context, string verb, CancellationToken cancellationToken)
    {
        var result = await context.Processes.RunAsync(new ProcessRequest(context.Tools.PowerShellPath, Arguments(verb)), null, cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0
            ? result.StandardOutput
            : throw new InvalidOperationException($"Machine virtuelle de capture ({verb}) : {(result.StandardError.Trim() is { Length: > 0 } error ? error : "code " + result.ExitCode)}");
    }

    /// <summary>Rappel immédiat, dans l'ordre des interrogations.</summary>
    private sealed class Callback(Action<FogTaskProgress> report) : IProgress<FogTaskProgress>
    {
        public void Report(FogTaskProgress value) => report(value);
    }
}
