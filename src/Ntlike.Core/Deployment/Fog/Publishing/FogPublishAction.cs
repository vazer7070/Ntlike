using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Publication sur le serveur FOG par l'API, réalisée par NTLike.</summary>
public sealed record FogPublishAction : HostedAction
{
    private readonly FogPublishJob _job;

    internal FogPublishAction(FogPublishJob job, IReadOnlyList<string> details)
    {
        _job = job;
        Details = details;
    }

    public override string Summary => "Publier sur le serveur FOG " + _job.Preset.Deployment.Fog.ServerUrl;

    public override OutsideEffect? Effect => new DestinationEffect(_job.Preset.Deployment.Fog.ServerUrl);

    public override IReadOnlyList<string> Details { get; }

    public override string Command => "fog publish";

    public override IReadOnlyList<HostedSecret> CommandSecrets => _job.Secrets is FogResolvedSecrets known ? known.Used : [];

    public override IEnumerable<string?> Definition =>
    [
        .. base.Definition,
        StepFingerprint.Describe(_job.Preset.Deployment.Fog),
        StepFingerprint.Describe(_job.Preset.Domain),
        StepFingerprint.Describe(new { _job.Preset.Unattend.ComputerNameIgnoredAddresses, _job.Preset.Unattend.ComputerNameFallback }),
        .. _job.Snapins.SelectMany(s => s.Definition),
    ];

    public override IEnumerable<string> Reads => _job.Snapins.SelectMany(s => s.Reads);

    /// <summary>Connexion, compte, droits d'écriture, session web si elle sert, groupe de stockage et place.</summary>
    public override Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
        ConnectAsync(context, publisher => publisher.CheckAsync(context.Fail, context.Warn, cancellationToken), cancellationToken);

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
        ConnectAsync(context, publisher => PublishAsync(publisher, context, cancellationToken), cancellationToken);

    private async Task ConnectAsync(IHostedActionContext context, Func<FogPublisher, Task> use, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.GetService<FogConnector>() ?? new FogConnector();
        var fog = _job.Preset.Deployment.Fog;
        var options = FogApiClientOptions.FromPreset(fog, _job.Secrets, context.Warn);
        using var client = await connector.ConnectAsync(options, cancellationToken).ConfigureAwait(false);
        using var publisher = new FogPublisher(
            client,
            _job.Preset,
            _job.Inputs,
            _job.Secrets,
            token => connector.SignInAsync(fog.Publish, options, token),
            token => FogConnector.OpenShellAsync(fog, _job.Secrets, context.GetService<IFogServerShellFactory>(), token));
        await use(publisher).ConfigureAwait(false);
    }

    private static async Task PublishAsync(FogPublisher publisher, IHostedActionContext context, CancellationToken cancellationToken)
    {
        var report = await publisher.PublishAsync(new Relay(context), cancellationToken).ConfigureAwait(false);
        foreach (var item in report.Items.Where(i => i.Outcome != FogPublishOutcome.Failed))
        {
            foreach (var warning in item.Warnings)
            {
                context.Warn(item.Title + " : " + warning);
            }
        }

        if (report.HasFailures)
        {
            throw new InvalidOperationException(
                "Publication FOG incomplète : " + string.Join(" ; ", report.Items.Where(i => i.Outcome == FogPublishOutcome.Failed).Select(i => $"{i.Title} ({i.Error})")));
        }
    }

    /// <summary>Transmet l'avancement au plan : une ligne par élément terminé.</summary>
    private sealed class Relay(IHostedActionContext context) : IProgress<FogPublishProgress>
    {
        public void Report(FogPublishProgress value)
        {
            context.ReportProgress(value.Percent);
            if (value.Finished is { } item)
            {
                context.Report(item.ToString());
            }
        }
    }
}

/// <summary>Preset, fichiers et secrets d'une publication. N'est pas un enregistrement : rien n'en est affiché.</summary>
internal sealed class FogPublishJob(Preset preset, FogPublishInputs inputs, ISecretResolver secrets)
{
    public Preset Preset { get; } = preset;

    public FogPublishInputs Inputs { get; } = inputs;

    public ISecretResolver Secrets { get; } = secrets;

    /// <summary>Snapins envoyés.</summary>
    public IReadOnlyList<FogSnapinPackage> Snapins { get; init; } = [];
}

/// <summary>Secrets résolus pendant la planification, gardés en mémoire pour l'exécution.</summary>
internal sealed class FogResolvedSecrets : ISecretResolver
{
    private readonly Dictionary<(SecretStorage Storage, string? Protector, string? Data), string?> _values = [];

    /// <summary>Par secret du preset : deux saisies sans libellé ont le même contenu, pas la même réponse.</summary>
    private readonly Dictionary<SecretValue, string?> _known = new(ReferenceEqualityComparer.Instance);
    private readonly List<HostedSecret> _used = [];

    /// <summary>Secrets du preset que la publication lit.</summary>
    public IReadOnlyList<HostedSecret> Used => _used;

    /// <summary>Résout les secrets que la publication emploiera ; un échec est signalé par <paramref name="context"/>.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="snapins">Snapins envoyés, analysés avec ce contexte.</param>
    public static FogResolvedSecrets Collect(PlanContext context, IReadOnlyList<FogSnapinPackage> snapins)
    {
        var fog = context.Preset.Deployment.Fog;
        var result = new FogResolvedSecrets();
        result.Add(context, fog.ApiToken, "Jeton d'API FOG", "Deployment.Fog.ApiToken");
        result.Add(context, fog.UserToken, "Jeton d'API de l'utilisateur FOG", "Deployment.Fog.UserToken");
        result.Add(context, fog.OAuthClientSecret, "Secret du client OAuth FOG", "Deployment.Fog.OAuthClientSecret");
        if (FogWebSession.HasAccount(fog.Publish))
        {
            result.Add(context, fog.Publish.Password, "Mot de passe du compte FOG", "Deployment.Fog.Publish.Password");
        }

        if (fog.Publish.ActiveDirectoryDefaults || (fog.Publish.GroupActiveDirectory && fog.Publish.Groups.Count > 0))
        {
            result.Add(context, context.Preset.Domain.Password, "Mot de passe de jonction au domaine", "Domain.Password");
        }

        if (fog is { Registration.Enabled: true, Ssh.Enabled: true })
        {
            // Sans l'extension, il ne sert qu'à retirer son ancienne règle : la construction s'en passe.
            result.Add(context, fog.Ssh.Password, "Mot de passe SSH du serveur FOG", "deployment.fog.ssh.password", FogRegistrationPlugin.IsRequested(context.Preset));
        }

        foreach (var package in snapins.Where(p => p.SecretPurpose is not null))
        {
            result._values[Key(package.SecretArguments!)] = result._known[package.SecretArguments!] = package.SecretText;
            result._used.Add(new HostedSecret(package.Path + ".secretArguments", package.SecretPurpose!, package.SecretArguments!, context.Secrets));
        }

        return result;
    }

    public string? Resolve(SecretValue? secret, string purpose) =>
        secret is null || secret.IsEmpty ? null
        : _known.TryGetValue(secret, out var own) ? own
        : _values.TryGetValue(Key(secret), out var value) ? value
        : SecretResolver.Basic.Resolve(secret, purpose);

    private static (SecretStorage Storage, string? Protector, string? Data) Key(SecretValue secret) => (secret.Storage, secret.Protector, secret.Data);

    private void Add(PlanContext context, SecretValue? secret, string purpose, string path, bool isRequired = true)
    {
        if (DeploymentSupport.HasSecret(secret) && (isRequired ? DeploymentSupport.TryResolveSecret(context, secret, purpose, path, out var value) : TryResolve(context, secret, purpose, out value)))
        {
            _values[Key(secret!)] = _known[secret!] = value;
            _used.Add(new HostedSecret(path, purpose, secret!, context.Secrets));
        }
    }

    private static bool TryResolve(PlanContext context, SecretValue? secret, string purpose, out string? value)
    {
        try
        {
            value = context.Secrets.Resolve(secret, purpose);
            return true;
        }
        catch (SecretResolutionException)
        {
            value = null;
            return false;
        }
    }
}
