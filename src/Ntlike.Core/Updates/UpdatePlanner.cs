using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>
/// Intégration des mises à jour dans l'image courante (<see cref="PlanContext.Target"/>) et nettoyage du magasin de composants.
/// <para>
/// Les dossiers sont parcourus par <see cref="PlanContext.Inputs"/> (.msu et .cab), chaque fichier est classé par
/// <see cref="UpdateClassifier"/> puis intégré dans l'ordre documenté par Microsoft pour chaque image :
/// install.wim : pile de maintenance, modules linguistiques, fonctionnalités à la demande, mise à jour cumulative (avec ses
/// points de contrôle à partir de Windows 11 24H2), autres paquets, .NET (après NetFx3 et une nouvelle application de la
/// mise à jour cumulative si NetFx3 est activé) ; WinRE : pile de maintenance du paquet combiné
/// (0x8007007E toléré), composants Windows PE, Safe OS ; boot.wim : paquet combiné en deux passes autour des composants
/// Windows PE. La mise à jour dynamique du programme d'installation est développée dans <c>sources</c> du support.
/// </para>
/// </summary>
public static class UpdatePlanner
{
    /// <summary>Code de sortie de DISM pour 0x8007007E (module introuvable), toléré à l'ajout d'un paquet combiné à WinRE ou WinPE.</summary>
    public const int CombinedPackageModuleNotFound = unchecked((int)0x8007007E);

    /// <summary>
    /// Même erreur sous sa forme Win32 (126, ERROR_MOD_NOT_FOUND) : DISM affiche les erreurs Win32 en décimal et rien ne
    /// documente laquelle des deux formes son code de sortie prend.
    /// </summary>
    internal const int CombinedPackageModuleNotFoundWin32 = 126;

    /// <summary>Étapes d'intégration des mises à jour (et des capacités placées avant la mise à jour cumulative) pour la cible courante.</summary>
    public static IEnumerable<PlanStep> IntegrateUpdates(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Render(context, UpdateTiming.Integrate);
    }

    /// <summary>
    /// Nettoyage du magasin de composants de l'édition (<c>/Cleanup-Image /StartComponentCleanup</c>, <c>/ResetBase</c>
    /// selon le preset) lorsqu'il n'a pas dû être avancé avant l'activation des fonctionnalités. Un échec est consigné sans
    /// interrompre le plan (0x800F0806 : opérations en attente).
    /// </summary>
    public static IEnumerable<PlanStep> Cleanup(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Target?.Kind == ImageTargetKind.Install ? Render(context, UpdateTiming.Final) : [];
    }

    /// <summary>Vrai si les capacités du preset sont ajoutées par <see cref="IntegrateUpdates"/> (avant la mise à jour cumulative).</summary>
    internal static bool HandlesCapabilities(PlanContext context) =>
        context.Target?.Kind == ImageTargetKind.Install && UpdateScheduler.Compute(context).HandlesCapabilities;

    /// <summary>
    /// Étapes reportées après l'activation des fonctionnalités, si NetFx3 est activé (rendues par
    /// <see cref="ComponentPlanner.EnableFeatures"/>) : nouvelle application de la mise à jour cumulative, puis mises à jour .NET.
    /// </summary>
    internal static IEnumerable<PlanStep> DeferredSteps(PlanContext context) =>
        context.Target?.Kind == ImageTargetKind.Install ? Render(context, UpdateTiming.AfterFeatures) : [];

    private static List<PlanStep> Render(PlanContext context, UpdateTiming timing)
    {
        var schedule = UpdateScheduler.Compute(context);
        PlanningSupport.AddIssuesOnce(context, schedule.Issues);
        var steps = new List<PlanStep>();
        foreach (var operation in schedule.Operations.Where(o => o.Timing == timing))
        {
            if (operation.Kind == UpdateOperationKind.Capabilities)
            {
                steps.AddRange(ComponentPlanner.CapabilitySteps(context, PlanPhase.Updates));
                continue;
            }

            steps.Add(BuildStep(context, operation));
        }

        return steps;
    }

    private static PlanStep BuildStep(PlanContext context, UpdateOperation operation)
    {
        var target = context.RequireTarget();
        var image = DismImageRef.Offline(target.MountDirectory);
        var actions = new List<PlanAction>();
        switch (operation.Kind)
        {
            case UpdateOperationKind.Packages:
                actions.AddRange(operation.Files.Select(f => AddPackage(context, image, f.Path, $"Ajoute {f.Display}", operation.Tolerant)));
                break;
            case UpdateOperationKind.Folder:
                actions.Add(AddPackage(context, image, operation.Files[0].Path, $"Ajoute tous les paquets du dossier {operation.Files[0].Path}", operation.Tolerant));
                break;
            case UpdateOperationKind.Cumulative:
                actions.AddRange(CumulativeActions(context, image, operation));
                break;
            case UpdateOperationKind.Cleanup:
                var resetBase = context.Preset.Updates.ResetBase;
                actions.Add(DismCommand.Create(
                    context,
                    DismArgs.CleanupImage(image, resetBase),
                    "Nettoie le magasin de composants (/StartComponentCleanup" + (resetBase ? " /ResetBase" : string.Empty)
                        + ") ; un échec, par exemple 0x800F0806 (opérations en attente), est consigné sans interrompre le plan",
                    servicing: true) with { AllowFailure = true });
                break;
            case UpdateOperationKind.SetupFiles:
                actions.Add(SetupFilesAction(target, WinPath.Combine(context.MediaRoot!, "sources")));
                break;
            case UpdateOperationKind.SetupDynamicUpdate:
                var sources = WinPath.Combine(context.MediaRoot!, "sources");
                actions.AddRange(operation.Files.Select(f => new RunProcessAction(context.Tools.ExpandPath, $"{CommandLine.QuoteAlways(f.Path)} -F:* {CommandLine.QuoteAlways(sources)}")
                {
                    Description = $"Développe {f.Display} dans {sources}",
                }));
                break;
        }

        return new PlanStep
        {
            Id = context.StepId(operation.Name),
            Title = operation.Title,
            Phase = operation.Phase,
            TargetLabel = operation.Kind == UpdateOperationKind.SetupDynamicUpdate ? "Support d'installation" : target.Label,
            Actions = actions,
            OnFailure = operation.OnFailure,
            IsLongRunning = operation.Kind is not (UpdateOperationKind.SetupDynamicUpdate or UpdateOperationKind.SetupFiles),
        };
    }

    private static IEnumerable<PlanAction> CumulativeActions(PlanContext context, DismImageRef image, UpdateOperation operation)
    {
        if (!operation.CheckpointProcedure)
        {
            foreach (var file in operation.Files)
            {
                yield return AddPackage(context, image, file.Path, $"Ajoute {file.Display}", operation.Tolerant);
            }

            yield break;
        }

        var target = operation.Target!;
        var path = target.Path;
        if (operation.StagingDirectory is { } staging)
        {
            yield return StagingAction(operation.StagedFiles, staging);
            path = WinPath.Combine(staging, target.FileName);
        }

        var checkpoints = operation.StagedFiles.Count > 1 || operation.StagingDirectory is null
            ? " (DISM ajoute d'abord les points de contrôle présents dans le même dossier)"
            : string.Empty;
        yield return AddPackage(context, image, path, $"Ajoute {target.Display}{checkpoints}", operation.Tolerant);
    }

    private static RunProcessAction AddPackage(PlanContext context, DismImageRef image, string path, string description, bool tolerant)
    {
        var action = DismCommand.Create(context, DismArgs.AddPackage(image, path), description, servicing: true);
        return tolerant
            ? action with
            {
                SuccessExitCodes = [.. DismCommand.SuccessCodes, CombinedPackageModuleNotFound, CombinedPackageModuleNotFoundWin32],
                Description = description + " (0x8007007E toléré : partie cumulative non applicable)",
            }
            : action;
    }

    /// <summary>
    /// Copie idempotente de la mise à jour cumulative cible et de ses points de contrôle dans un dossier dédié : un fichier
    /// n'est recopié que si sa taille ou sa date diffère, et tout autre fichier du dossier est retiré.
    /// </summary>
    private static PowerShellAction StagingAction(IReadOnlyList<UpdateFileInfo> files, string directory)
    {
        var lines = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            $"$destination = {PlanningSupport.PowerShellLiteral(directory)}",
            "$files = @(",
        };
        lines.AddRange(files.Select((f, i) => "    " + PlanningSupport.PowerShellLiteral(f.Path) + (i < files.Count - 1 ? "," : string.Empty)));
        lines.AddRange(
        [
            ")",
            "New-Item -ItemType Directory -Path $destination -Force | Out-Null",
            "$names = @()",
            "foreach ($file in $files) {",
            "    $source = Get-Item -LiteralPath $file",
            "    $names += $source.Name",
            "    $copy = Join-Path $destination $source.Name",
            "    $current = Get-Item -LiteralPath $copy -ErrorAction SilentlyContinue",
            "    if ($null -eq $current -or $current.Length -ne $source.Length -or $current.LastWriteTimeUtc -ne $source.LastWriteTimeUtc) {",
            "        Copy-Item -LiteralPath $source.FullName -Destination $copy -Force",
            "        Write-Output ('Copié : ' + $source.Name)",
            "    }",
            "}",
            "Get-ChildItem -LiteralPath $destination -Force | Where-Object { $names -notcontains $_.Name } | ForEach-Object {",
            "    Remove-Item -LiteralPath $_.FullName -Recurse -Force",
            "    Write-Output ('Retiré : ' + $_.Name)",
            "}",
        ]);
        return new PowerShellAction(PlanningSupport.Script(lines))
        {
            Description = $"Copie {Count(files.Count)} dans {directory} "
                + (files.Count == 1 ? "(ce paquet et aucun autre)" : "(seuls la mise à jour cumulative cible et ses points de contrôle)"),
        };
    }

    /// <summary>
    /// Copie de <c>sources\setup.exe</c> et <c>sources\setuphost.exe</c> (Windows 11 24H2 et ultérieurs) de boot.wim #2 vers le
    /// dossier <c>sources</c> du support, dont les versions doivent rester celles de boot.wim : après la mise à jour
    /// cumulative de boot.wim (procédure Microsoft « Media Refresh » de Windows IoT Enterprise) et après la mise à jour
    /// dynamique du programme d'installation (exemple Microsoft de mise à jour dynamique).
    /// </summary>
    private static PowerShellAction SetupFilesAction(ImageTarget target, string mediaSources) => new(PlanningSupport.Script(
    [
        "$ErrorActionPreference = 'Stop'",
        $"$image = {PlanningSupport.PowerShellLiteral(WinPath.InImage(target.MountDirectory, "sources"))}",
        $"$media = {PlanningSupport.PowerShellLiteral(mediaSources)}",
        "foreach ($name in @('setup.exe', 'setuphost.exe')) {",
        "    $source = Join-Path $image $name",
        "    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {",
        "        Write-Output ($name + ' : absent de boot.wim, fichier du support conservé.')",
        "        continue",
        "    }",
        "    $destination = Join-Path $media $name",
        "    if (Test-Path -LiteralPath $destination -PathType Leaf) {",
        "        [System.IO.File]::SetAttributes($destination, [System.IO.FileAttributes]::Normal)",
        "    }",
        "    Copy-Item -LiteralPath $source -Destination $destination -Force",
        "    Write-Output ('Copié : ' + $name + ' ' + (Get-Item -LiteralPath $destination).VersionInfo.FileVersion)",
        "}",
    ]))
    {
        Description = $"Copie setup.exe et setuphost.exe de boot.wim dans {mediaSources}",
    };

    private static string Count(int count) => count > 1 ? $"{count} paquets" : "1 paquet";
}
