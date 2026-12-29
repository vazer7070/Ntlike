using System.Diagnostics;
using Ntlike.Core.Deployment.Fog.Publishing;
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

    /// <summary>Contenu de ce script, que le contrôle préalable lance avant que le plan ne l'écrive ; null : Hyper-V n'est pas contrôlé.</summary>
    internal string? Script { get; init; }

    public string ImageName => Image.Name!;

    public string HostName => FogCapturePlanner.HostName(Fog.Capture.HostName);

    public override string Summary => $"Capture de {ImageName} par FOG";

    public override OutsideEffect? Effect => new DestinationEffect(Fog.ServerUrl);

    public override IReadOnlyList<string> Details =>
    [
        $"Serveur : {Fog.ServerUrl}",
        $"Image : {ImageName} (/images/{Image.Path})",
        $"Hôte : {HostName}, {Fog.Capture.TimeoutMinutes} min au plus",
    ];

    public override string Command => "fog capture";

    public override IReadOnlyList<HostedSecret> CommandSecrets => FogCredentials.SecretsOf(Fog, Secrets);

    public override IEnumerable<string?> Definition =>
        [.. base.Definition, StepFingerprint.Describe(Image), StepFingerprint.Describe(Fog.StorageGroupId), StepFingerprint.Describe(Fog.Capture)];

    /// <summary>Hyper-V et son commutateur, puis le serveur : compte, droits et nom d'hôte. La place du disque est celle de son étape.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var mac = await CheckHyperVAsync(context, cancellationToken).ConfigureAwait(false);
        using var client = await ConnectAsync(context, cancellationToken).ConfigureAwait(false);
        await client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
        var image = await client.FindImageByNameAsync(ImageName, cancellationToken).ConfigureAwait(false);
        if (image?.Protected == true)
        {
            context.Fail(PublishFogImageAction.ProtectedImage(ImageName));
        }

        if (image?.IsEnabled == false)
        {
            context.Fail(FogApiClient.DisabledImage(ImageName));
        }

        if (mac is not null)
        {
            try
            {
                await FindCaptureHostAsync(client, mac, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                context.Fail(ex.Message);
            }
        }
        else if (await client.FindHostByNameAsync(HostName, cancellationToken).ConfigureAwait(false) is { } host && host.Description != HostDescription)
        {
            context.Fail(HostNameTaken);
        }

        if (Fog.StorageGroupId is { } group
            && (await FogImageDestination.FindAsync(client, group, image?.Id, cancellationToken).ConfigureAwait(false)).Problem is { } problem)
        {
            context.Fail(problem);
        }

        var rights = new List<(string Class, FogRight Right)>();
        if (image is null)
        {
            rights.Add((FogClasses.Image, FogRight.Create));
        }

        if (Fog.StorageGroupId is not null || (image is not null && image.OsId != Image.OsId))
        {
            rights.Add((FogClasses.Image, FogRight.Edit));
        }

        rights.Add((FogClasses.Host, FogRight.Create));
        rights.Add((FogClasses.Host, FogRight.Task));
        await FogPublisher.CheckRightsAsync(client, rights, context.Fail, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var mac = await ReadMacAsync(context, cancellationToken).ConfigureAwait(false);
        using var client = await ConnectAsync(context, cancellationToken).ConfigureAwait(false);

        var previous = await FindCaptureHostAsync(client, mac, cancellationToken).ConfigureAwait(false);
        var image = await PrepareImageAsync(client, context, cancellationToken).ConfigureAwait(false);
        if (Fog.StorageGroupId is { } group)
        {
            // FOG capture sur le nœud maître du groupe principal de l'image.
            await FogImageDestination.AttachAsync(client, image, group, cancellationToken).ConfigureAwait(false);
        }

        var host = await PrepareHostAsync(client, previous, mac, image, cancellationToken).ConfigureAwait(false);
        await VerifyHostAsync(client, host, mac, cancellationToken).ConfigureAwait(false);
        int? task = null;
        try
        {
            task = await client.CreateCaptureTaskAsync(host, CaptureTaskName, shutdown: true, wol: false, cancellationToken).ConfigureAwait(false);
            await MachineAsync(context, "Start", cancellationToken).ConfigureAwait(false);
            await FollowAsync(client, task.Value, context, cancellationToken).ConfigureAwait(false);
            task = null;
        }
        finally
        {
            await CleanAsync(client, host, mac, task, context).ConfigureAwait(false);
        }

        var captured = await client.GetImageAsync(image, cancellationToken).ConfigureAwait(false);
        context.Report($"Image « {captured?.Name ?? ImageName} » capturée.");
    }

    private const string TaskNamePrefix = "Capture NTLike";

    private string CaptureTaskName => $"{TaskNamePrefix} : {ImageName}";

    private string HostNameTaken => $"L'hôte FOG « {HostName} » existe déjà : changez le nom de la machine de capture.";

    internal string Arguments(string verb) => Arguments(ScriptPath, verb);

    private static string Arguments(string script, string verb) =>
        ActionText.PowerShellArguments + " " + CommandLine.QuoteAlways(script) + " -Action " + verb;

    private async Task<FogApiClient> ConnectAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var options = FogApiClientOptions.FromPreset(Fog, Secrets, context.Warn);
        return context.GetService<IFogCaptureClientFactory>() is { } factory
            ? await factory.CreateAsync(options, cancellationToken).ConfigureAwait(false)
            : await FogApiClient.CreateAsync(options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lance le script de la machine sans rien créer ; un échec est retenu, le serveur est contrôlé quand même.</summary>
    /// <returns>Adresse MAC qu'aura la machine ; null si le script ne l'a pas donnée.</returns>
    private async Task<string?> CheckHyperVAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (Script is null)
        {
            return null;
        }

        var folder = WinPath.GetDirectoryName(ScriptPath)!;
        var path = WinPath.Combine(folder, "verification.ps1");
        try
        {
            context.Files.CreateDirectory(folder);
            context.Files.WriteAllText(path, Script, TextFileEncoding.Utf8Bom);
            var result = await context.Processes.RunAsync(
                new ProcessRequest(context.Tools.PowerShellPath, Arguments(path, "Probe")) { Timeout = TimeSpan.FromMinutes(2) }, null, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                context.Fail(ScriptError(result));
            }

            const string Prefix = "MAC : ";
            var line = result.StandardOutput.Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith(Prefix, StringComparison.Ordinal));
            return FogMacAddress.TryNormalize(line?[Prefix.Length..], out var mac) ? mac : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            context.Fail("Hyper-V n'a pas pu être contrôlé : " + ex.Message);
            return null;
        }
        finally
        {
            context.Files.Delete(path, recurse: false);
        }
    }

    /// <summary>Message du script : la première ligne de l'erreur, sans la position que PowerShell ajoute.</summary>
    private static string ScriptError(ProcessResult result)
    {
        var line = result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(line) ? $"Hyper-V n'a pas pu être contrôlé (code {result.ExitCode})." : line;
    }

    private async Task<int> PrepareImageAsync(FogApiClient client, IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (await client.FindImageByNameAsync(ImageName, cancellationToken).ConfigureAwait(false) is not { Id: { } id } existing)
        {
            var created = await client.CreateImageAsync(Image, cancellationToken).ConfigureAwait(false);
            return created.Id ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant de l'image créée.");
        }

        if (existing.Protected == true)
        {
            throw new InvalidOperationException(PublishFogImageAction.ProtectedImage(ImageName));
        }

        if (existing.OsId != Image.OsId)
        {
            await client.UpdateImageAsync(id, new FogImageDefinition { OsId = Image.OsId }, cancellationToken).ConfigureAwait(false);
        }

        context.Report($"L'image « {ImageName} » existe : son contenu est remplacé.");
        return id;
    }

    /// <summary>Avant toute écriture, distinguer une reprise de capture d’une collision avec un poste du parc.</summary>
    private async Task<(int Host, int? Task)?> FindCaptureHostAsync(FogApiClient client, string mac, CancellationToken token)
    {
        var links = await client.ListAllAsync<FogMacAddressAssociation>(
            "macaddressassociation", new FogQuery().Where("mac", mac), token).ConfigureAwait(false);
        var named = await client.FindHostByNameAsync(HostName, token).ConfigureAwait(false);
        if (links.Count == 0)
        {
            if (named is not null)
            {
                throw new InvalidOperationException(HostNameTaken);
            }

            return null;
        }

        if (links.Count != 1 || links[0] is not { HostId: > 0 } link || link.Pending == true
            || link.ImageIgnore == true || link.Primary == false || !FogMacAddress.TryNormalize(link.Mac, out var linked) || linked != mac)
        {
            throw new InvalidOperationException($"Capture refusée. FOG ne confirme pas une seule association utilisable pour la MAC {mac}.");
        }

        var id = link.HostId.Value;
        if (named is not null && named.Id != id)
        {
            throw new InvalidOperationException(HostNameTaken);
        }

        await VerifyHostAsync(client, id, mac, token).ConfigureAwait(false);
        var tasks = (await client.ListActiveTasksAsync(token).ConfigureAwait(false)).Where(t => t.HostId == id).ToList();
        if (tasks.Count == 0)
        {
            return (id, null);
        }

        // FOG ajoute « - hôte date » au nom demandé ; la capture interrompue pouvait viser une autre image.
        if (tasks.Count == 1 && tasks[0] is { Id: > 0, TypeId: FogTaskTypes.Capture } task && task.Name?.StartsWith(TaskNamePrefix, StringComparison.Ordinal) == true)
        {
            return (id, task.Id);
        }

        throw new InvalidOperationException($"Une autre tâche est active sur « {HostName} ». La capture ne l’annule pas.");
    }

    private async Task VerifyHostAsync(FogApiClient client, int id, string mac, CancellationToken token)
    {
        var host = await client.GetHostAsync(id, token).ConfigureAwait(false);
        if (host?.Id != id || !string.Equals(host.Name, HostName, StringComparison.OrdinalIgnoreCase)
            || host.Description != HostDescription || host.Pending == true
            || (!string.IsNullOrWhiteSpace(host.PrimaryMac) && (!FogMacAddress.TryNormalize(host.PrimaryMac, out var primary) || primary != mac))
            || (host.Macs is { Count: > 0 } && !host.Macs.Any(m => FogMacAddress.TryNormalize(m, out var value) && value == mac)))
        {
            throw new InvalidOperationException($"L’hôte FOG n° {id} ne correspond pas à la machine de capture « {HostName} » ({mac}).");
        }
    }

    private async Task<int> PrepareHostAsync(FogApiClient client, (int Host, int? Task)? previous, string mac, int image, CancellationToken cancellationToken)
    {
        if (previous is { } known)
        {
            await VerifyHostAsync(client, known.Host, mac, cancellationToken).ConfigureAwait(false);
            if (known.Task is { } task)
            {
                await client.CancelTaskAsync(task, cancellationToken).ConfigureAwait(false);
            }

            await client.UpdateHostAsync(known.Host, new FogHostUpdate { ImageId = image }, cancellationToken).ConfigureAwait(false);
            return known.Host;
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
                FogTaskOutcome.TimedOut => $"La capture n'est pas terminée après {Fog.Capture.TimeoutMinutes} minutes.",
                FogTaskOutcome.Cancelled => "La capture a été annulée dans FOG.",
                FogTaskOutcome.NotFound => "La tâche de capture a disparu de FOG.",
                _ => "FOG a signalé l'échec de la capture : voir les journaux d'images du serveur.",
            });
        }
    }

    /// <summary>Annule la tâche inachevée et retire l'hôte, même après une annulation.</summary>
    private async Task CleanAsync(FogApiClient client, int host, string mac, int? task, IHostedActionContext context)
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
                await VerifyHostAsync(client, host, mac, timeout.Token).ConfigureAwait(false);
                var active = await client.ListActiveTasksAsync(timeout.Token).ConfigureAwait(false);
                if (active.Any(t => t.HostId == host))
                {
                    context.Warn($"Hôte FOG « {HostName} » conservé. Une tâche est encore active.");
                    return;
                }

                await client.DeleteHostAsync(host, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Warn($"Nettoyage interrompu. Vérifiez l’hôte FOG « {HostName} » avant toute suppression. {ex.Message}");
        }
    }

    private async Task<string> ReadMacAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var output = await MachineAsync(context, "State", cancellationToken).ConfigureAwait(false);
        var addresses = output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length == 12 && w.All(char.IsAsciiHexDigit)).ToArray();
        if (addresses.Length == 0)
        {
            throw new InvalidOperationException("La machine virtuelle de capture n'existe pas : relancez la capture depuis la construction.");
        }

        if (addresses.Length != 1 || addresses[0] == "000000000000" || (Convert.ToByte(addresses[0][..2], 16) & 1) != 0)
        {
            throw new InvalidOperationException("La capture exige une seule adresse MAC individuelle et non nulle.");
        }

        return FogMacAddress.Normalize(addresses[0]);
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
