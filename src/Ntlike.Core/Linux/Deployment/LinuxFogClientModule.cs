using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Deployment;

/// <summary>
/// Client FOG d'un système Linux (<c>deployment.fog.installClient</c>) : agent FOG et son service, dans l'image, ou client historique, au
/// premier démarrage parce que son installateur interroge le serveur. Les options sont contrôlées avec le reste de FOG.
/// </summary>
public sealed class LinuxFogClientModule : LinuxModule
{
    private const string Client = "client";
    private const string Authority = "ca";

    public override string Section => "deployment";

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        if (!fog.Enabled || !fog.InstallClient || context.Target.Kind != LinuxTargetKind.Installed
            || !FogServerAddress.TryParse(fog.ServerUrl, out var server, string.IsNullOrWhiteSpace(fog.ClientServerAddress) ? null : fog.ClientServerAddress.Trim()))
        {
            return [];
        }

        var isAgent = fog.ClientKind == FogClientKind.Agent;
        var inputs = new List<LinuxInput>();
        var path = Trim(fog.ClientMsiPath);
        var address = path is null ? Trim(fog.ClientDownloadUrl) : null;
        var sha256 = FogClientPlanner.NormalizeSha256(fog.ClientMsiSha256 ?? string.Empty)?.ToLowerInvariant();

        // Le serveur FOG a souvent un certificat que seule son autorité vérifie : le poste, qui la reçoit, télécharge alors lui-même.
        var isRemote = !isAgent && address is not null;
        if (path is not null)
        {
            inputs.Add(new LinuxInput(Client, context.HostPath(path)));
        }
        else if (address is null)
        {
            return [];
        }
        else if (!isRemote)
        {
            inputs.Add(new LinuxInput(Client, context.Downloads.Add("Client FOG", address, sha256)));
        }

        if (Trim(fog.CaCertificatePath) is { } authority)
        {
            inputs.Add(new LinuxInput(Authority, context.HostPath(authority)));
        }

        var delay = fog.DelayClientUntilSetupComplete ? "1" : "0";
        return isAgent ? [Agent(context, fog, server, delay, inputs)] : Legacy(fog, server, delay, inputs, isRemote ? address : null, sha256);
    }

    private static LinuxStep Agent(LinuxPlanContext context, FogOptions fog, FogServerAddress server, string delay, IReadOnlyList<LinuxInput> inputs)
    {
        const string path = "deployment.fog.agentEnrollmentToken";
        var secrets = new Dictionary<string, string>();
        if (DeploymentSupport.HasSecret(fog.AgentEnrollmentToken) && context.Secret(fog.AgentEnrollmentToken, "Jeton d'inscription de l'agent FOG", path)?.Trim() is { Length: > 0 } token)
        {
            if (!context.Common.Secrets.IsPlaceholder(token) && !token.All(c => c is > ' ' and <= '~' and not '"' and not '\'' and not '\\'))
            {
                context.Common.Report(IssueSeverity.Error, "NTL-FOG-011", "Jeton d'inscription de l'agent FOG vide ou invalide : ni espace, ni guillemet, ni accent.", path);
            }

            secrets["TOKEN"] = token;
            context.Common.Report(IssueSeverity.Info, "NTL-FOG-015", "Le jeton d'inscription de l'agent FOG reste lisible dans l'image, pas sur un poste inscrit.", path);
        }

        _ = FogCertificatePinning.TryNormalizeFingerprint(fog.CaFingerprint, out var fingerprint);
        if (fingerprint is null && inputs.All(i => i.Name != Authority))
        {
            context.Common.Report(IssueSeverity.Warning, "NTL-FOG-010", "Agent FOG sans empreinte ni certificat de l'autorité : il ne s'inscrit que si le poste reconnaît déjà le certificat du serveur.", "deployment.fog.caFingerprint");
        }

        // L'agent ne parle qu'en https, quelle que soit l'adresse donnée.
        var url = "https://" + server.Authority + server.WebRootPath;
        return new LinuxStep
        {
            Name = "fog-agent",
            Title = "Agent FOG",
            Phase = PlanPhase.Deployment,
            Stage = LinuxStage.Deployment,
            Body = "ntl_fog_agent \"$@\"",
            Arguments = [url, fingerprint ?? string.Empty, delay],
            Lines = [url],
            Inputs = inputs,
            Secrets = secrets,
        };
    }

    private static IReadOnlyList<LinuxStep> Legacy(FogOptions fog, FogServerAddress server, string delay, IReadOnlyList<LinuxInput> inputs, string? address, string? sha256) =>
    [
        new LinuxStep
        {
            Name = "fog-mono",
            Title = "Mono, pour le client FOG historique",
            Phase = PlanPhase.Deployment,
            Stage = LinuxStage.Deployment,
            Body = "ntl_fog_mono",
            NeedsNetwork = true,
            IsLongRunning = true,
        },
        new LinuxStep
        {
            Name = "fog-client",
            Title = "Client FOG historique",
            Phase = PlanPhase.Deployment,
            Moment = LinuxMoment.FirstBoot,
            Stage = LinuxStage.Deployment,
            Body = "ntl_fog_legacy \"$@\"",
            Arguments = [server.Authority, server.WebRootPath, server.IsHttps || fog.ClientHttps ? "1" : "0", fog.ClientTray ? "1" : "0", delay, .. address is null ? Array.Empty<string>() : [address, sha256 ?? string.Empty]],
            Lines = [server.ServerUrl],
            Inputs = inputs,
            NeedsNetwork = true,
            Attempts = 3,
        },
    ];

    private static string? Trim(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
