using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>
/// Pilotes choisis au déploiement d'après le modèle du poste (<c>deployment.fog.modelDrivers</c>) : préparation des dossiers, envoi
/// au serveur FOG et script de FOS qui les copie sur le disque après l'image.
/// </summary>
/// <remarks>
/// La recherche des périphériques lit leur dossier (<c>DevicePath</c>), puis <c>pnputil</c> les ajoute tous par le premier passage qui
/// arrive : la passe specialize, <c>SetupComplete.cmd</c>, la phase système de la post-installation ou, sur le clone d'une image
/// capturée, la tâche <c>\NTLike\CloneSetup</c>. Les deux derniers existent parce que Windows ignore <c>SetupComplete.cmd</c> avec une
/// clé OEM.
/// </remarks>
public static class FogModelDriversPlanner
{
    private const string OptionsPath = "Deployment.Fog.ModelDrivers";

    /// <summary>Dossiers où Windows cherche un pilote : le sien, puis celui des pilotes déposés par FOS.</summary>
    internal const string DevicePath = @"%SystemRoot%\inf;%SystemRoot%\" + FogDriverKit.TargetFolder;

    /// <summary>Commande du fichier de réponses (passe specialize) qui installe ces pilotes.</summary>
    internal const string AnswerFileCommand = FormerAnswerFileCommand + " specialize";

    /// <summary>La même, dans les fichiers de réponses écrits par une version plus ancienne.</summary>
    internal const string FormerAnswerFileCommand = $@"cmd.exe /c if exist ""%WINDIR%\{FogDriverKit.TargetFolder}\install.cmd"" call ""%WINDIR%\{FogDriverKit.TargetFolder}\install.cmd""";

    /// <summary>Prépare l'image montée : Windows cherche aussi ses pilotes dans le dossier que remplit FOS.</summary>
    public static IEnumerable<PlanStep> ApplyToImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } target || !IsRequested(context.Preset.Deployment.Fog))
        {
            return [];
        }

        if (context.Preset.Unattend.Enabled)
        {
            // Avant une jonction au domaine faite par le fichier de réponses, qui a besoin de la carte réseau.
            context.Contributions.SpecializeCommands.Add(new UnattendCommand
            {
                Order = -100,
                CommandLine = AnswerFileCommand,
                Description = "Pilotes du modele",
            });
        }

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Pilotes du modèle",
            PowerShell = EmbeddedTemplates.ReadText("Deployment/Fog-DriversHook.ps1").TrimStart('\uFEFF'),
            Stage = PostSetupHookStage.Early,
            Order = -200,
        });

        var root = OfflineHives.MountedRoot(OfflineHiveKind.Software);
        return
        [
            new PlanStep
            {
                Id = context.StepId("fog-drivers-image"),
                Title = "FOG : recherche des pilotes déposés au déploiement",
                Phase = PlanPhase.Deployment,
                TargetLabel = target.Label,
                Actions =
                [
                    RegCommands.Load(context, root, context.InImage(OfflineHives.RelativeHivePath(OfflineHiveKind.Software))),
                    new ApplyRegistryAction([RegistryOperation.SetString(root + @"\Microsoft\Windows\CurrentVersion", "DevicePath", DevicePath, RegistryValueType.ExpandString)])
                    {
                        Description = "Dossiers de recherche des pilotes (DevicePath)",
                    },
                ],
                Finally = [RegCommands.Unload(context, root)],
            },
        ];
    }

    /// <summary>Écrit le kit, puis envoie les pilotes si l'accès SSH est activé ; sinon copie les pilotes dans le kit.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        if (!IsRequested(fog) || CreateKit(context) is not { Models.Count: > 0 } kit)
        {
            return [];
        }

        var directory = DeploymentLayout.FogDriversDirectory(context.Layout);
        var actions = new List<PlanAction>
        {
            new CreateDirectoryAction(directory) { Description = "Dossier des pilotes par modèle" },
            new WriteTextFileAction(WinPath.Combine(directory, FogDriverKit.ScriptFileName), kit.FosScript()) { Description = "Script exécuté par FOS après l'image" },
            new WriteTextFileAction(WinPath.Combine(directory, FogDriverKit.InstallFileName), kit.InstallScript()) { Description = "Script à lancer sur le serveur FOG" },
        };
        var action = CreateAction(context, kit);
        if (action is null)
        {
            // Copie locale : robocopy ne reprend que les fichiers modifiés et retire ceux qui ont disparu (codes 0 à 7 : succès).
            foreach (var model in kit.Models)
            {
                var arguments = new List<string> { model.Source, WinPath.Combine(directory, FogDriverKit.ModelsFolder, model.Folder), "/MIR", "/R:1", "/W:1", "/NP", "/NDL", "/NFL", "/NJH" };
                if (model.Excluded.Count > 0)
                {
                    arguments.Add("/XD");
                    arguments.AddRange(model.Excluded);
                }

                actions.Add(new RunProcessAction("robocopy.exe", string.Join(' ', arguments.Select(CommandLine.Quote))) { SuccessExitCodes = [0, 1, 2, 3, 4, 5, 6, 7], Description = $"Pilotes de {model.Model}" });
            }
        }

        var steps = new List<PlanStep>
        {
            new()
            {
                Id = context.StepId("fog-drivers"),
                Title = "FOG : pilotes par modèle",
                Phase = PlanPhase.Artifacts,
                IsLongRunning = action is null,
                Actions = actions,
            },
        };
        if (action is not null)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("fog-drivers-publish"),
                Title = $"FOG : envoi des pilotes vers {action.Ssh.Host}",
                Phase = PlanPhase.Publish,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions = [action],
            });
        }

        return steps;
    }

    /// <summary>
    /// Envoi seul, sans reconstruire l'image (<c>ntlike fog drivers</c>) ; null sans modèle ou sans accès SSH. Les réserves vont
    /// dans les problèmes du contexte.
    /// </summary>
    public static PublishFogDriversAction? CreateAction(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CreateKit(context) is { Models.Count: > 0 } kit ? CreateAction(context, kit) : null;
    }

    /// <summary>Modèles du preset, après lecture de leurs fichiers INF.</summary>
    public static FogDriverKit CreateKit(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var architecture = DeploymentSupport.Architecture(context);
        return FogDriverKit.FromPreset(context.Preset.Deployment.Fog.ModelDrivers, model => Prepare(context, model, architecture));
    }

    private static PublishFogDriversAction? CreateAction(PlanContext context, FogDriverKit kit) =>
        context.Preset.Deployment.Fog.Ssh.Enabled && FogSshSettings.FromPreset(context.Preset.Deployment.Fog) is { } ssh
            ? new PublishFogDriversAction(kit, ssh, context.Secrets) { KitDirectory = DeploymentLayout.FogDriversDirectory(context.Layout) }
            : null;

    /// <summary>Le preset a des pilotes par modèle.</summary>
    internal static bool IsRequested(FogOptions fog) => fog is { Enabled: true, ModelDrivers.Enabled: true } && (fog.ModelDrivers.Models ?? []).Any(m => m is { Enabled: true });

    private static FogDriverModel? Prepare(PlanContext context, FogDriverModel model, ImageArchitecture architecture)
    {
        if (DeploymentSupport.ExpandPath(context, model.Source, "NTL-FOG-030", OptionsPath) is not { } source)
        {
            return null;
        }

        model = model with { Source = source };
        if (!context.Inputs.IsAvailable)
        {
            return model;
        }

        var scan = DriverScanner.Scan(context.Inputs, source, recurse: true);
        if (!scan.IsDirectory)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-030", $"{model.Model} : dossier de pilotes introuvable ({source}).", OptionsPath);
            return null;
        }

        var usable = scan.Drivers.Where(d => d.SupportsArchitecture(architecture) != false).ToList();
        if (usable.Count == 0)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-031", $"{model.Model} : aucun pilote pour cette architecture dans {source}.", OptionsPath);
            return model;
        }

        if (architecture != ImageArchitecture.X86
            && DriverChoice.For(context).Read(source, recurse: true, model.Model, DriverPlatform.Of(architecture, PlanningSupport.ResolveBuild(context)))
                .Where(d => d.HasModels && d.Signature is { IsValid: false }).ToList() is { Count: > 0 } unsigned)
        {
            // pnputil les installe sur le poste : l'option « pilotes non signés » de DISM ne vaut pas pour lui.
            DriverPlanner.TellUnsigned(context, model.Model, unsigned, ", que Windows refusera.", OptionsPath);
        }

        return model with { Excluded = ExcludedDirectories(source, scan.Drivers, usable) };
    }

    /// <summary>
    /// Dossiers les plus hauts dont tous les pilotes visent une autre architecture. Un fichier INF ne désigne que des fichiers de
    /// son dossier et de ses sous-dossiers : les écarter ne prive aucun autre pilote.
    /// </summary>
    internal static IReadOnlyList<string> ExcludedDirectories(string source, IReadOnlyList<InfDriverInfo> all, IReadOnlyList<InfDriverInfo> usable)
    {
        bool Keeps(string directory) => usable.Any(d => d.Path.StartsWith(WinPath.DirectoryPrefix(directory), StringComparison.OrdinalIgnoreCase));
        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(source));
        var excluded = new List<string>();
        foreach (var driver in all.Except(usable))
        {
            var directory = WinPath.GetDirectoryName(driver.Path);
            if (directory is null || directory.Length <= root.Length || Keeps(directory))
            {
                continue;
            }

            while (WinPath.GetDirectoryName(directory) is { } parent && parent.Length > root.Length && !Keeps(parent))
            {
                directory = parent;
            }

            // Un pilote conservé plus haut peut ranger ses fichiers ici.
            if (!usable.Any(d => WinPath.GetDirectoryName(d.Path) is { } owner && directory.StartsWith(WinPath.DirectoryPrefix(owner), StringComparison.OrdinalIgnoreCase))
                && !excluded.Contains(directory, StringComparer.OrdinalIgnoreCase))
            {
                excluded.Add(directory);
            }
        }

        return excluded;
    }
}
