using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>
/// Nom et adresse principale de l'hôte FOG, déposés dans Windows au déploiement (<c>C:\Windows\Setup\ntlike-fog-host.txt</c>) : le poste
/// peut se nommer d'après cette adresse, et comparer son nom à celui de FOG avant de rejoindre le domaine. Un script de FOS s'en charge ;
/// il s'installe une fois sur le serveur et sert à toutes les images Windows.
/// </summary>
public static class FogWindowsHost
{
    /// <summary>Script exécuté par FOS après l'image.</summary>
    public const string ScriptFileName = "ntlike.host";

    private static string FileName => ComputerNamePatternScript.FogHostFile[(ComputerNamePatternScript.FogHostFile.LastIndexOf('\\') + 1)..];

    /// <summary>Le poste lit la fiche : adresse de FOG demandée, ou jonction qui compare les noms.</summary>
    public static bool IsRequested(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset is not { System: PresetSystem.Windows, Deployment.Fog.Enabled: true })
        {
            return false;
        }

        if (ComputerNameRule.FromPreset(preset) is not { } rule)
        {
            return ComputerNamePrompt.ProposedRule(preset.Unattend)?.Address == ComputerNameAddress.FogHost;
        }

        return rule.Address == ComputerNameAddress.FogHost
            || (DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain).Mode == DomainJoinMode.PostSetup && (rule.IsStrict || preset.Domain.CheckExistingAccount));
    }

    /// <summary>Écrit le script et son installateur, puis l'installe si l'accès SSH est activé.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsRequested(context.Preset))
        {
            yield break;
        }

        var directory = DeploymentLayout.FogWindowsHostDirectory(context.Layout);
        yield return new PlanStep
        {
            Id = context.StepId("fog-windows-host"),
            Title = "FOG : fiche de l'hôte pour Windows",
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
                Id = context.StepId("fog-windows-host-publish"),
                Title = $"FOG : script de la fiche sur {action.Ssh.Host}",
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
        return fog.Ssh.Enabled && FogSshSettings.FromPreset(fog) is { } ssh
            ? new PublishFogHostNameAction(ssh, context.Secrets)
            {
                HomeFolder = ".ntlike-fog/windows-host",
                Subject = "Fiche FOG des postes Windows",
                ScriptFileName = ScriptFileName,
                Script = Script,
                InstallScript = InstallScript,
            }
            : null;
    }

    /// <summary>Script bash inclus par <c>fog.postdownload</c>.</summary>
    internal static string Script() => FogDriverKit.Render("Fog-WindowsHost.sh", new() { ["FILE"] = FileName });

    /// <summary>Script sh à lancer sur le serveur FOG (<c>sudo sh install.sh</c>, <c>--remove</c> pour le retirer).</summary>
    internal static string InstallScript() => FogDriverKit.InstallScript(ScriptFileName, string.Empty, []);
}
