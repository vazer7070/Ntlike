using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Nom du poste dans FOG, écrit au déploiement dans le système Linux (<c>deployment.fog.linuxHostName</c>) : FOS ne le fait que pour
/// Windows. Un script de FOS s'en charge ; il s'installe une fois sur le serveur et sert à toutes les images Linux.
/// </summary>
public static class FogHostName
{
    /// <summary>Script exécuté par FOS après l'image.</summary>
    public const string ScriptFileName = "ntlike.hostname";

    /// <summary>Écrit le script et son installateur, puis l'installe si l'accès SSH est activé.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsRequested(context.Preset))
        {
            yield break;
        }

        var directory = DeploymentLayout.FogHostNameDirectory(context.Layout);
        yield return new PlanStep
        {
            Id = context.StepId("fog-hostname"),
            Title = "FOG : nom des postes Linux",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new CreateDirectoryAction(directory) { Description = "Dossier du script" },
                new WriteTextFileAction(WinPath.Combine(directory, ScriptFileName), Script()) { Description = "Script exécuté par FOS après l'image" },
                new WriteTextFileAction(WinPath.Combine(directory, FogDriverKit.InstallFileName), InstallScript()) { Description = "Script à lancer sur le serveur FOG" },
            ],
        };
        if (CreateAction(context) is { } action)
        {
            yield return new PlanStep
            {
                Id = context.StepId("fog-hostname-publish"),
                Title = $"FOG : script des noms sur {action.Ssh.Host}",
                Phase = PlanPhase.Publish,
                OnFailure = FailurePolicy.Continue,
                Actions = [action],
            };
        }
    }

    /// <summary>Installation du script seule (<c>ntlike fog hostname</c>) ; null sans accès SSH.</summary>
    public static PublishFogHostNameAction? CreateAction(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        return fog.Ssh.Enabled && FogSshSettings.FromPreset(fog) is { } ssh ? new PublishFogHostNameAction(ssh, context.Secrets) : null;
    }

    /// <summary>Vrai si le preset demande le script.</summary>
    internal static bool IsRequested(Preset preset) => preset is { System: PresetSystem.Linux, Deployment.Fog: { Enabled: true, LinuxHostName: true } fog } && (fog.Capture.Enabled || fog is { Publish.Enabled: true, Ssh.Enabled: true });

    /// <summary>Script bash inclus par <c>fog.postdownload</c>.</summary>
    internal static string Script() => FogDriverKit.Render("Fog-LinuxHostName.sh", []);

    /// <summary>Script sh à lancer sur le serveur FOG (<c>sudo sh install.sh</c>, <c>--remove</c> pour le retirer).</summary>
    internal static string InstallScript() => FogDriverKit.InstallScript(ScriptFileName, string.Empty, []);
}

/// <summary>Installe sur le serveur FOG un script que FOS exécute après l'image : nom des postes Linux, ou fiche de l'hôte pour Windows.</summary>
public sealed record PublishFogHostNameAction(FogSshSettings Ssh, ISecretResolver Secrets) : HostedAction
{
    /// <summary>Dossier du compte SSH qui reçoit les scripts.</summary>
    internal string HomeFolder { get; init; } = ".ntlike-fog/hostname";

    /// <summary>Ce que le script écrit sur le poste.</summary>
    internal string Subject { get; init; } = "Nom des postes Linux";

    internal string ScriptFileName { get; init; } = FogHostName.ScriptFileName;

    internal Func<string> Script { get; init; } = FogHostName.Script;

    internal Func<string> InstallScript { get; init; } = FogHostName.InstallScript;

    public override string Summary => $"{Subject} vers {Ssh.Host}";

    public override OutsideEffect? Effect => new DestinationEffect(Ssh.Host);

    public override IReadOnlyList<string> Details => [$"{Ssh.UserName}@{Ssh.Host} : {ScriptFileName}"];

    public override string Command => "fog hostname";

    public override IReadOnlyList<HostedSecret> CommandSecrets => Ssh.Secrets(Secrets);

    public override IEnumerable<string?> Definition => [.. base.Definition, HomeFolder, Script(), InstallScript()];

    /// <summary>Clé du serveur et compte.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        using var shell = await FogServerShell.OpenAsync(context, Ssh, Secrets, cancellationToken).ConfigureAwait(false);
    }

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        using var shell = await FogServerShell.OpenAsync(context, Ssh, Secrets, cancellationToken).ConfigureAwait(false);
        await shell.CreateDirectoryAsync(HomeFolder, cancellationToken).ConfigureAwait(false);
        await shell.RunAsync($"chmod 700 {FogDriverKit.ShellQuote(HomeFolder)}", null, cancellationToken).ConfigureAwait(false);
        await FogServerScripts.SendAsync(shell, $"{HomeFolder}/{ScriptFileName}", Script(), cancellationToken).ConfigureAwait(false);
        var install = $"{HomeFolder}/{FogDriverKit.InstallFileName}";
        await FogServerScripts.SendAsync(shell, install, InstallScript(), cancellationToken).ConfigureAwait(false);
        var password = Ssh.KeyFile is null ? Secrets.Resolve(Ssh.Password, "Mot de passe SSH du serveur FOG") : null;
        var result = await FogServerScripts.RunAsRootAsync(shell, install, string.Empty, password, cancellationToken).ConfigureAwait(false);
        var line = FogServerScripts.LastLine(result.Output);
        if (result.ExitCode == 0)
        {
            context.Report(line);
        }
        else
        {
            context.Warn($"{Subject} : script à installer sur le serveur : sudo sh ~/{install} ({line})");
        }
    }
}
