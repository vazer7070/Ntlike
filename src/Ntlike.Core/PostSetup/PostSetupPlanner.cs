using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Registry;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.PostSetup;

/// <summary>Mécanismes de lancement mis en place par le module Post-installation.</summary>
[Flags]
public enum PostSetupLaunchers
{
    None = 0,

    /// <summary><c>Windows\Setup\Scripts\SetupComplete.cmd</c> (SYSTEM, après l'OOBE) qui lance PostSetup.ps1.</summary>
    SetupComplete = 1,

    /// <summary>Commande FirstLogonCommands contribuée au fichier de réponses (module Unattend) qui lance FirstLogon.ps1.</summary>
    FirstLogonCommand = 2,

    /// <summary>Valeur RunOnce de la machine (ruche SOFTWARE hors ligne) qui lance FirstLogon.ps1.</summary>
    RunOnce = 4,

    /// <summary>Composant Active Setup (ruche SOFTWARE hors ligne) qui lance UserFirstLogon.ps1 pour chaque utilisateur.</summary>
    ActiveSetup = 8,

    /// <summary>Deferred.ps1 est présent : la tâche planifiée SYSTEM de report peut être créée sur le poste.</summary>
    DeferredTask = 16,

    /// <summary>Valeur <c>HKLM\SYSTEM\Setup\FirstBoot\PostOobe</c> : au même moment que SetupComplete.cmd, clé OEM comprise.</summary>
    PostOobe = 32,

    /// <summary>Valeur <c>HKLM\SYSTEM\Setup\FirstBoot\PreOobe</c> : pendant l'installation, avant l'OOBE.</summary>
    PreOobe = 64,

    /// <summary>Commande RunSynchronous de la passe specialize, contribuée au fichier de réponses.</summary>
    Specialize = 128,

    /// <summary>Tâche SYSTEM au démarrage (créée par un service écrit dans l'image) : attend la fin de l'installation.</summary>
    Startup = 256,
}

/// <summary>Aperçu de la post-installation d'une édition, sans effet sur le contexte.</summary>
/// <param name="Files">Fichiers texte générés, dans l'ordre d'écriture (contenu masqué pour les fichiers sensibles, sauf demande).</param>
/// <param name="Issues">Problèmes <c>NTL-POST-NNN</c> détectés.</param>
/// <param name="Launchers">Mécanismes de lancement.</param>
/// <param name="ActiveSetupComponentId">Identifiant <c>{GUID}</c> du composant Active Setup, si utilisé.</param>
public sealed record PostSetupPreview(
    IReadOnlyList<PostSetupGeneratedFile> Files,
    IReadOnlyList<ValidationIssue> Issues,
    PostSetupLaunchers Launchers,
    string? ActiveSetupComponentId);

/// <summary>
/// Post-installation : copie des installateurs dans l'image, scripts générés (SetupComplete.cmd, PostSetup.ps1,
/// FirstLogon.ps1, UserFirstLogon.ps1, Deferred.ps1), extraits contribués par les autres modules, enregistrement
/// Active Setup / RunOnce dans la ruche SOFTWARE hors ligne et commande FirstLogonCommands contribuée au module Unattend.
/// Planificateur pur : ne lit le disque qu'au travers de <see cref="PlanContext.Inputs"/>.
/// </summary>
public static class PostSetupPlanner
{
    /// <summary>Nombre maximal d'exécutions de Deferred.ps1 par la tâche planifiée avant abandon des éléments reportés.</summary>
    public const int DeferredMaxAttempts = 12;

    /// <summary>
    /// Attente maximale du témoin de FirstLogon.ps1, en heures après la première ouverture de session constatée par la tâche
    /// planifiée, avant que celle-ci supprime les copies du fichier de réponses qui lancent FirstLogon.ps1 (le témoin manque
    /// si FirstLogon.ps1 a échoué sans élévation).
    /// </summary>
    public const int AnswerFileCleanupGraceHours = 2;

    /// <summary>
    /// Ligne de commande qui lance FirstLogon.ps1 (valeur RunOnce, REG_EXPAND_SZ) ; moins de 260 caractères, comme l'exige
    /// RunOnce.
    /// </summary>
    public static string FirstLogonLaunchCommand { get; } =
        "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
        + PostSetupPaths.ScriptOnTarget(PostSetupPaths.FirstLogonScriptName) + "\"";

    /// <summary>
    /// Commande FirstLogonCommands (ASCII) : <c>cmd.exe /d /s /c "…"</c> garantit le développement de <c>%SystemRoot%</c>.
    /// </summary>
    public static string FirstLogonCommandLine { get; } = "cmd.exe /d /s /c \"" + FirstLogonLaunchCommand + "\"";

    /// <summary>
    /// Étapes de post-installation de l'édition courante (cible <see cref="ImageTargetKind.Install"/> uniquement, et
    /// seulement s'il y a quelque chose à faire). Ajoute les problèmes à <see cref="PlanContext.Issues"/> (sans doublon
    /// d'une édition à l'autre) et la commande FirstLogonCommands à <see cref="PlanContext.Contributions"/>.
    /// </summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install })
        {
            return [];
        }

        var model = PostSetupAnalyzer.Analyze(context, context.Issues);
        if (!model.HasWork)
        {
            return [];
        }

        var steps = BuildSteps(context, model);
        context.Contributions.RunsFirstLogonCommands = model.Commands.Count > 0;
        if (model.LaunchedByAnswerFile
            && !context.Contributions.FirstLogonCommands.Any(c => c.CommandLine == FirstLogonCommandLine))
        {
            context.Contributions.FirstLogonCommands.Add(CreateFirstLogonCommand());
        }

        if (model.LaunchedBySpecialize
            && !context.Contributions.SpecializeCommands.Any(c => c.CommandLine == PostSetupTriggers.SpecializeCommandLine))
        {
            context.Contributions.SpecializeCommands.Add(new UnattendCommand
            {
                Order = PostSetupPaths.FirstLogonCommandOrder,
                CommandLine = PostSetupTriggers.SpecializeCommandLine,
                Description = "NTLike - post-installation (avant l'OOBE)",
            });
        }

        return steps;
    }

    /// <summary>
    /// Aperçu des fichiers générés et des problèmes, sans modifier le contexte (ni problèmes, ni contributions, ni
    /// numérotation des étapes). <see cref="PlanContext.Target"/> peut être null : les règles qui dépendent de l'édition
    /// (build, édition OEM) sont alors ignorées.
    /// </summary>
    /// <param name="context">Contexte de planification (preset, requête, contributions déjà connues).</param>
    /// <param name="includeSensitiveContent">Inclut le contenu des fichiers sensibles (sinon <see cref="PostSetupGeneratedFile.MaskedContent"/>).</param>
    public static PostSetupPreview Preview(PlanContext context, bool includeSensitiveContent = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var issues = new List<ValidationIssue>();
        var model = PostSetupAnalyzer.Analyze(context, issues);
        issues.AddRange(SnapinOnlyIssues(context).Except(issues));
        if (!model.HasWork)
        {
            return new PostSetupPreview([], issues, PostSetupLaunchers.None, null);
        }

        var files = PostSetupScriptGenerator.Generate(model)
            .Select(f => f.Sensitive && !includeSensitiveContent ? f with { Content = PostSetupGeneratedFile.MaskedContent } : f)
            .ToList();
        return new PostSetupPreview(
            files,
            issues,
            Launchers(model),
            model.NeedsUserFirstLogon ? ActiveSetupRegistration.ComponentId(model.PresetName) : null);
    }

    /// <summary>Problèmes des logiciels que l'image ne contient pas : ils ne sont installés que par un snapin.</summary>
    private static List<ValidationIssue> SnapinOnlyIssues(PlanContext context)
    {
        var issues = new List<ValidationIssue>();
        foreach (var (item, index) in (context.Preset.PostSetup?.Software ?? []).Select((item, index) => (item, index)))
        {
            if (item is { Enabled: true, Snapin: SoftwareSnapin.Only })
            {
                _ = PostSetupAnalyzer.AnalyzeStandalone(context, item, index, "snapin", issues);
            }
        }

        return issues;
    }

    /// <summary>Commande FirstLogonCommands contribuée (après celles du preset dans le fichier de réponses, sans saisie utilisateur).</summary>
    public static UnattendCommand CreateFirstLogonCommand() => new()
    {
        Order = PostSetupPaths.FirstLogonCommandOrder,
        CommandLine = FirstLogonCommandLine,
        Description = "NTLike - post-installation (premiere ouverture de session)",
        RequiresUserInput = false,
    };

    internal static PostSetupLaunchers Launchers(PostSetupModel model)
    {
        var launchers = PostSetupLaunchers.None;
        if (model.NeedsPostSetup)
        {
            launchers |= PostSetupTriggers.For(model.Launch);
            if (!model.LaunchedBySpecialize)
            {
                launchers &= ~PostSetupLaunchers.Specialize;
            }
        }

        if (model.LaunchedByAnswerFile)
        {
            launchers |= PostSetupLaunchers.FirstLogonCommand;
        }

        if (model.NeedsFirstLogon)
        {
            launchers |= PostSetupLaunchers.RunOnce;
        }

        if (model.NeedsUserFirstLogon)
        {
            launchers |= PostSetupLaunchers.ActiveSetup;
        }

        if (model.NeedsDeferred)
        {
            launchers |= PostSetupLaunchers.DeferredTask;
        }

        return launchers;
    }

    private const string OnTarget = "sur l'ordinateur installé";

    private static ReportEntry Installed(string name) => new(ReportSections.Software, ReportStatus.Added, name) { Detail = OnTarget };

    private static List<PlanStep> BuildSteps(PlanContext context, PostSetupModel model)
    {
        var target = context.RequireTarget();
        var files = PostSetupScriptGenerator.Generate(model);
        var steps = new List<PlanStep>();
        string InImage(params string[] parts) => context.InImage(WinPath.Combine(parts));
        var softwareRoot = InImage(PayloadConventions.RootInImage, PayloadConventions.SoftwareFolder);
        var scriptsRoot = InImage(PayloadConventions.RootInImage, PayloadConventions.ScriptsFolder);

        // 1. Installateurs locaux ou récupérés pendant la construction : une étape par logiciel (son propre comportement en cas
        //    d'échec).
        foreach (var software in model.Software.Where(s => s.LocalSource is not null || s.Download is not null))
        {
            var destination = InImage(PayloadConventions.RootInImage, software.Folder);
            var actions = new List<PlanAction>
            {
                new DeletePathAction(destination) { Description = "Supprimer une copie précédente" },
            };
            if (software.Download is { } download)
            {
                actions.Add(new DownloadSoftwareAction(download, model.BuildStamp));
                actions.Add(new CreateDirectoryAction(softwareRoot));
                actions.Add(new CopyAction(download.Directory, destination) { Recurse = true, Description = $"Copier le dossier {download.Directory}" });
            }
            else if (software.CopyFolder)
            {
                var sourceFolder = WinPath.GetDirectoryName(software.LocalSource!)!;
                actions.Add(new CreateDirectoryAction(softwareRoot));
                actions.Add(new CopyAction(sourceFolder, destination)
                {
                    Recurse = true,
                    Description = $"Copier le dossier {sourceFolder}",
                });
            }
            else
            {
                actions.Add(new CreateDirectoryAction(destination));
                actions.Add(new CopyAction(software.LocalSource!, WinPath.Combine(destination, software.FileName!))
                {
                    Recurse = false,
                    Description = $"Copier {WinPath.GetFileName(software.LocalSource!)}",
                });
            }

            steps.Add(new PlanStep
            {
                Id = context.StepId("postsetup.copy"),
                Title = $"Post-installation : {(software.Download is null ? "copier" : "récupérer")} « {software.DisplayName} »",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions = actions,
                OnFailure = software.Item.ContinueOnError ? FailurePolicy.Continue : FailurePolicy.Abort,
                IsLongRunning = software.CopyFolder || software.Download is not null,
                Report = [Installed(software.DisplayName)],
            });
        }

        // 2. Scripts générés et scripts personnalisés non sensibles.
        var scriptActions = new List<PlanAction>
        {
            new DeletePathAction(WinPath.Combine(scriptsRoot, PostSetupPaths.CustomScriptsFolder)) { Description = "Supprimer les scripts personnalisés précédents" },
            new DeletePathAction(WinPath.Combine(scriptsRoot, PostSetupPaths.SecretsFolder)) { Description = "Supprimer les fichiers sensibles précédents" },
            new DeletePathAction(WinPath.Combine(scriptsRoot, PostSetupPaths.LogonSecretsFolder)) { Description = "Supprimer les secrets de session précédents" },
            new DeletePathAction(WinPath.Combine(scriptsRoot, PostSetupPaths.UserHooksFolder)) { Description = "Supprimer les extraits par utilisateur précédents" },
            new DeletePathAction(WinPath.Combine(scriptsRoot, PostSetupPaths.FirstLogonCommandsFileName)) { Description = "Supprimer les commandes de première session précédentes" },

            // Image capturée après une première session : ses témoins empêcheraient les nouvelles phases.
            new DeletePathAction(InImage(PayloadConventions.RootInImage, PostSetupPaths.StateFolder)) { Description = "Supprimer l'état de la phase système précédente" },
            new DeletePathAction(InImage(PostSetupPaths.FirstLogonStateInImage)) { Description = "Supprimer l'état de la première session précédente" },
            new DeletePathAction(InImage(PayloadConventions.RootInImage, ComputerReportScript.Folder)) { Description = "Supprimer le rapport d'ordinateur précédent" },
            new DeletePathAction(InImage(PayloadConventions.RootInImage, InstalledScript.Folder)) { Description = "Supprimer la comparaison précédente" },
            new DeletePathAction(InImage(PayloadConventions.RootInImage, SecureBootPreparation.Folder)) { Description = "Supprimer les étapes Secure Boot précédentes" },
            new CreateDirectoryAction(scriptsRoot),
        };
        foreach (var file in files.Where(f => !f.Sensitive && f.PathInImage != PostSetupPaths.SetupCompleteInImage))
        {
            scriptActions.Add(Write(context, file));
        }

        var copiedScripts = model.Scripts.Where(s => s.LocalSource is not null && !s.Sensitive).ToList();
        if (copiedScripts.Count > 0)
        {
            scriptActions.Add(new CreateDirectoryAction(WinPath.Combine(scriptsRoot, PostSetupPaths.CustomScriptsFolder)));
            scriptActions.AddRange(copiedScripts.Select(s => CopyScript(context, s)));
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("postsetup.scripts"),
            Title = "Post-installation : écrire les scripts",
            Phase = PlanPhase.PostSetup,
            TargetLabel = target.Label,
            Actions = scriptActions,
            Report =
            [
                .. model.Software.Where(s => s.LocalSource is null && s.Download is null).Select(s => Installed(s.DisplayName)),
                .. model.Commands.Select(c => c.DisplayName).Concat(model.Scripts.Select(s => s.DisplayName))
                    .Select(name => new ReportEntry(ReportSections.Commands, ReportStatus.Added, name) { Detail = OnTarget }),
            ],
        });

        // 3. Fichiers sensibles : dossier des secrets réservé à SYSTEM et aux Administrateurs.
        var sensitiveFiles = files.Where(f => f.Sensitive).ToList();
        var sensitiveCopies = model.Scripts.Where(s => s.LocalSource is not null && s.Sensitive).ToList();
        if (sensitiveFiles.Count > 0 || sensitiveCopies.Count > 0)
        {
            var actions = new List<PlanAction>();
            foreach (var name in new[] { PostSetupPaths.SecretsFolder, PostSetupPaths.LogonSecretsFolder })
            {
                var secretsRoot = WinPath.Combine(scriptsRoot, name);
                var secretsPrefix = WinPath.Combine(PayloadConventions.RootInImage, PayloadConventions.ScriptsFolder, name) + @"\";
                if (!sensitiveFiles.Any(f => f.PathInImage.StartsWith(secretsPrefix, StringComparison.OrdinalIgnoreCase))
                    && !(name == PostSetupPaths.SecretsFolder && sensitiveCopies.Any(s => s.InSecretsFolder)))
                {
                    continue;
                }

                actions.Add(new CreateDirectoryAction(secretsRoot));
                actions.Add(new RunProcessAction(
                    context.Tools.IcaclsPath,
                    CommandLine.QuoteAlways(secretsRoot) + " /inheritance:r /grant:r " + CommandLine.QuoteAlways("*S-1-5-18:(OI)(CI)F") + " " + CommandLine.QuoteAlways("*S-1-5-32-544:(OI)(CI)F"))
                {
                    Description = "Restreindre le dossier des secrets à SYSTEM et aux Administrateurs",
                    AllowFailure = true,
                });
            }

            actions.AddRange(sensitiveFiles.Select(f => Write(context, f)));
            foreach (var script in sensitiveCopies)
            {
                actions.Add(new CreateDirectoryAction(WinPath.GetDirectoryName(InImage(PayloadConventions.RootInImage, script.RelativePath))!));
                actions.Add(CopyScript(context, script));
            }

            steps.Add(new PlanStep
            {
                Id = context.StepId("postsetup.secrets"),
                Title = "Post-installation : écrire les fichiers sensibles",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions = actions,
            });
        }

        // 4. SetupComplete.cmd, après avoir conservé un SetupComplete.cmd d'origine ; sinon celui d'une construction précédente est retiré.
        var setupComplete = files.FirstOrDefault(f => f.PathInImage == PostSetupPaths.SetupCompleteInImage);
        if (setupComplete is not null)
        {
            var setupScripts = InImage(PayloadConventions.SetupScriptsInImage);
            steps.Add(new PlanStep
            {
                Id = context.StepId("postsetup.setupcomplete"),
                Title = "Post-installation : SetupComplete.cmd",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions =
                [
                    new CreateDirectoryAction(setupScripts),
                    new PowerShellAction(PreserveOemSetupCompleteScript(setupScripts))
                    {
                        Description = $"Renommer un SetupComplete.cmd d'origine en {PostSetupPaths.OemSetupCompleteFileName} (exécuté par PostSetup.ps1 dans un cmd.exe distinct)",
                    },
                    Write(context, setupComplete),
                ],
            });
        }
        else if (model.NeedsPostSetup)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("postsetup.setupcomplete"),
                Title = "Post-installation : SetupComplete.cmd de l'image",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions =
                [
                    new PowerShellAction(RestoreSetupCompleteScript(InImage(PayloadConventions.SetupScriptsInImage)))
                    {
                        Description = "Retirer un SetupComplete.cmd de NTLike et rendre celui d'origine",
                    },
                ],
            });
        }

        // 5. Déclencheurs de la phase système dans la ruche SYSTEM hors ligne.
        if (model.NeedsPostSetup)
        {
            var root = OfflineHives.MountedRoot(OfflineHiveKind.System);
            steps.Add(new PlanStep
            {
                Id = context.StepId(PostSetupTriggers.StepId),
                Title = $"Post-installation : lancement — {PostSetupTriggers.Label(model.Launch)} ({PostSetupTriggers.Describe(Launchers(model))})",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions =
                [
                    RegCommands.Load(context, root, InImage(OfflineHives.RelativeHivePath(OfflineHiveKind.System))),
                    new ApplyRegistryAction(PostSetupTriggers.RegistryOperations(model.Launch, root)) { Description = "Déclencheurs de la post-installation" },
                ],
                Finally = [RegCommands.Unload(context, root)],
            });
        }

        // 6. Registre hors ligne : Active Setup (chaque utilisateur) et RunOnce (FirstLogon.ps1).
        var operations = RegistryOperations(model, OfflineHives.MountedRoot(OfflineHiveKind.Software));
        if (operations.Count > 0)
        {
            var root = OfflineHives.MountedRoot(OfflineHiveKind.Software);
            var hive = InImage(OfflineHives.RelativeHivePath(OfflineHiveKind.Software));
            var what = string.Join(" et ", new[]
            {
                model.NeedsUserFirstLogon ? "Active Setup" : null,
                model.NeedsFirstLogon ? "RunOnce" : null,
            }.Where(x => x is not null));
            steps.Add(new PlanStep
            {
                Id = context.StepId("postsetup.registry"),
                Title = $"Post-installation : enregistrer {what}",
                Phase = PlanPhase.PostSetup,
                TargetLabel = target.Label,
                Actions =
                [
                    RegCommands.Load(context, root, hive),
                    new ApplyRegistryAction(operations) { Description = $"Lancement des scripts de post-installation ({what})" },
                ],
                Finally = [RegCommands.Unload(context, root)],
            });
        }

        return steps;
    }

    /// <summary>Opérations de registre (clés sous <paramref name="softwareMountRoot"/>, ruche SOFTWARE montée).</summary>
    internal static List<RegistryOperation> RegistryOperations(PostSetupModel model, string softwareMountRoot)
    {
        var operations = new List<RegistryOperation>();
        if (model.NeedsUserFirstLogon)
        {
            operations.AddRange(ActiveSetupRegistration.Operations(softwareMountRoot, model.PresetName, model.Timestamp));
        }

        if (model.NeedsFirstLogon)
        {
            var runOnce = RegistryOperation.SetString(
                softwareMountRoot.TrimEnd('\\') + @"\Microsoft\Windows\CurrentVersion\RunOnce",
                PostSetupPaths.RunOnceValueName,
                FirstLogonLaunchCommand,
                RegistryValueType.ExpandString);
            runOnce.Comment = "NTLike : FirstLogon.ps1 à la première ouverture de session d'un administrateur";
            operations.Add(runOnce);
        }

        return operations;
    }

    /// <summary>
    /// Script (exécuté pendant la construction) qui renomme un SetupComplete.cmd préexistant qui n'est pas celui de NTLike
    /// en <see cref="PostSetupPaths.OemSetupCompleteFileName"/>, pour que PostSetup.ps1 l'exécute en premier.
    /// </summary>
    internal static string PreserveOemSetupCompleteScript(string setupScriptsFolder)
    {
        var folder = PowerShellLiteral.Quote(setupScriptsFolder);
        return string.Join("\r\n",
        [
            "$ErrorActionPreference = 'Stop'",
            "$folder = " + folder,
            "$current = Join-Path $folder " + PowerShellLiteral.Quote(PostSetupPaths.SetupCompleteFileName),
            "$oem = Join-Path $folder " + PowerShellLiteral.Quote(PostSetupPaths.OemSetupCompleteFileName),
            "$backup = Join-Path $folder " + PowerShellLiteral.Quote(PostSetupPaths.OemSetupCompleteBackupFileName),
            "if (Test-Path -LiteralPath $current -PathType Leaf) {",
            "    $text = [System.IO.File]::ReadAllText($current)",
            "    if ($text.Contains(" + PowerShellLiteral.Quote(PostSetupPaths.SetupCompleteMarker) + ")) {",
            "        Write-Output 'SetupComplete.cmd de NTLike déjà présent : il est remplacé.'",
            "    }",
            "    else {",
            "        if ($text -match 'TSMBootstrap|SMSTS') {",
            "            Write-Warning 'Le SetupComplete.cmd existant semble appartenir à une séquence de tâches Configuration Manager, qui n''admet pas de SetupComplete.cmd personnalisé : il est conservé et appelé, mais le déploiement peut échouer.'",
            "        }",
            "",
            "        if ($text -match '(?im)\\bshutdown(\\.exe)?\\s+[/-][rsp]') {",
            "            Write-Warning 'Le SetupComplete.cmd existant redémarre ou arrête le poste : la post-installation NTLike, exécutée après lui, risque d''être interrompue.'",
            "        }",
            "",
            "        if (Test-Path -LiteralPath $oem -PathType Leaf) {",
            "            Move-Item -LiteralPath $oem -Destination $backup -Force",
            "            Write-Warning ('{0} existait déjà : renommé {1}, il ne sera pas exécuté.' -f $oem, $backup)",
            "        }",
            "",
            "        Move-Item -LiteralPath $current -Destination $oem -Force",
            "        Write-Output ('SetupComplete.cmd d''origine renommé {0} : il sera exécuté avant la post-installation NTLike.' -f $oem)",
            "    }",
            "}",
            "else {",
            "    Write-Output 'Aucun SetupComplete.cmd préexistant.'",
            "}",
            string.Empty,
        ]);
    }

    /// <summary>
    /// Script (exécuté pendant la construction) des choix sans SetupComplete.cmd : retire celui qu'une construction précédente a
    /// écrit et rend celui d'origine.
    /// </summary>
    internal static string RestoreSetupCompleteScript(string setupScriptsFolder) => string.Join("\r\n",
    [
        "$ErrorActionPreference = 'Stop'",
        "$folder = " + PowerShellLiteral.Quote(setupScriptsFolder),
        "$current = Join-Path $folder " + PowerShellLiteral.Quote(PostSetupPaths.SetupCompleteFileName),
        "$oem = Join-Path $folder " + PowerShellLiteral.Quote(PostSetupPaths.OemSetupCompleteFileName),
        "if ((Test-Path -LiteralPath $current -PathType Leaf) -and [System.IO.File]::ReadAllText($current).Contains(" + PowerShellLiteral.Quote(PostSetupPaths.SetupCompleteMarker) + ")) {",
        "    Remove-Item -LiteralPath $current -Force",
        "    Write-Output 'SetupComplete.cmd de NTLike retiré.'",
        "}",
        "",
        "if ((Test-Path -LiteralPath $oem -PathType Leaf) -and (-not (Test-Path -LiteralPath $current))) {",
        "    Move-Item -LiteralPath $oem -Destination $current -Force",
        "    Write-Output 'SetupComplete.cmd d''origine remis en place.'",
        "}",
        string.Empty,
    ]);

    private static WriteTextFileAction Write(PlanContext context, PostSetupGeneratedFile file) =>
        new(context.InImage(file.PathInImage), file.Content)
        {
            Encoding = file.Encoding,
            Overwrite = true,
            Sensitive = file.Sensitive,
            Description = file.Description,
        };

    private static CopyAction CopyScript(PlanContext context, PlannedScript script) =>
        new(script.LocalSource!, context.InImage(WinPath.Combine(PayloadConventions.RootInImage, script.RelativePath)))
        {
            Recurse = false,
            Sensitive = script.Sensitive,
            Description = $"Copier le script « {script.DisplayName} »",
        };
}
