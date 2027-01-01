using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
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
public static partial class UpdatePlanner
{
    /// <summary>Code de sortie de DISM pour 0x8007007E (module introuvable), toléré à l'ajout d'un paquet combiné à WinRE ou WinPE.</summary>
    public const int CombinedPackageModuleNotFound = unchecked((int)0x8007007E);

    /// <summary>
    /// Même erreur sous sa forme Win32 (126, ERROR_MOD_NOT_FOUND) : DISM affiche les erreurs Win32 en décimal et rien ne
    /// documente laquelle des deux formes son code de sortie prend.
    /// </summary>
    internal const int CombinedPackageModuleNotFoundWin32 = 126;

    /// <summary>
    /// Code de sortie de DISM pour 0x800F081E : le paquet ne s'applique pas à l'image (version de .NET absente, paquet déjà remplacé par
    /// un plus récent).
    /// </summary>
    internal const int PackageNotApplicable = unchecked((int)0x800F081E);

    /// <summary>Étapes d'intégration des mises à jour (et des capacités placées avant la mise à jour cumulative) pour la cible courante.</summary>
    public static IEnumerable<PlanStep> IntegrateUpdates(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. Render(context, UpdateTiming.Integrate), .. context.Target is { Kind: not ImageTargetKind.Install } ? Verify(context) : []];
    }

    /// <summary>
    /// Relit les mises à jour de l'image une fois l'intégration finie, et signale celles qui manquent (<see cref="VerifyUpdatesAction"/>). WinRE et
    /// boot.wim le sont à la fin de <see cref="IntegrateUpdates"/>.
    /// </summary>
    public static IEnumerable<PlanStep> Verify(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { } target)
        {
            return [];
        }

        var expected = UpdateScheduler.Compute(context).Operations
            .Where(o => o.Kind is UpdateOperationKind.Packages or UpdateOperationKind.Cumulative)
            .SelectMany(o => o.Target is { } main ? [Reported(o, main)] : o.Files)
            .Where(f => !f.IsFolder)
            .Distinct()
            .ToList();
        return expected.Count == 0
            ? []
            :
            [
                new PlanStep
                {
                    Id = context.StepId("updates-verify"),
                    Title = "Contrôle des mises à jour intégrées",
                    Phase = target.Kind == ImageTargetKind.Install ? PlanPhase.Unmount : PlanPhase.Updates,
                    TargetLabel = target.Label,
                    OnFailure = FailurePolicy.Continue,
                    Actions = [new VerifyUpdatesAction(target.Label, target.MountDirectory, expected) { RevisionBefore = target.Info?.ServicePackBuild }],
                },
            ];
    }

    /// <summary>
    /// Un module vient d'ajouter à l'édition en cours un module linguistique, une capacité ou une fonctionnalité dont les fichiers ne sont pas
    /// ceux de l'image à jour : la mise à jour cumulative doit être ajoutée de nouveau, une seule fois quel que soit le nombre de demandes.
    /// Sans effet si une étape suivante du plan l'ajoute déjà.
    /// </summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="what">Ce qui est ajouté, pour le titre (« la langue fr-FR »).</param>
    public static void RequestCumulative(PlanContext context, string what)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        if (!context.AddedWithoutCumulative.Contains(what, StringComparer.Ordinal))
        {
            context.AddedWithoutCumulative.Add(what);
        }
    }

    /// <summary>
    /// Mise à jour cumulative et points de contrôle, ajoutés de nouveau après ce que <see cref="RequestCumulative"/> a annoncé. Vide si rien n'a
    /// été annoncé depuis le dernier ajout. À placer après le dernier module qui ajoute des paquets.
    /// </summary>
    public static IEnumerable<PlanStep> ReapplyCumulative(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } || context.AddedWithoutCumulative.Count == 0)
        {
            return [];
        }

        var what = PlanningSupport.FormatList(context.AddedWithoutCumulative, 3);
        context.AddedWithoutCumulative.Clear();
        if (UpdateScheduler.Reapplication(context, what) is { } operation)
        {
            return [BuildStep(context, operation)];
        }

        // Le calendrier des mises à jour l'a déjà dit, avec tout ce que le preset ajoute.
        if (UpdateScheduler.MissingCumulative(context, what) is { } issue && context.Issues.All(i => i.Code != issue.Code))
        {
            context.Issues.Add(issue);
        }

        return [];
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

    /// <summary>
    /// Les mises à jour isolées dans <c>Temp\Updates</c>, plusieurs gigaoctets, ne servent plus une fois toutes les images traitées. Celles
    /// des constructions précédentes partent avec elles. Une construction interrompue avant garde les siennes pour la reprise.
    /// </summary>
    public static IEnumerable<PlanStep> ReleaseCopies(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return !context.CopiesUpdates
            ? []
            :
            [
                new PlanStep
                {
                    Id = context.StepId("updates.release"),
                    Title = "Suppression des copies des mises à jour",
                    Phase = PlanPhase.Cleanup,
                    Actions = [new DeletePathAction(UpdateScheduler.CopiesDirectory(context)) { AllowFailure = true }],
                },
            ];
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

    /// <summary>
    /// Motifs des paquets et des capacités que le preset ajoute lui-même, par leur nom de fichier
    /// (<c>Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf…~amd64~~.cab</c>) ou leur identité de capacité
    /// (<c>Language.Basic~~~fr-FR~0.0.1.0</c>) : une capacité est un paquet, et inversement.
    /// </summary>
    internal static (IReadOnlyList<string> Packages, IReadOnlyList<string> Capabilities) RequestedPackages(PlanContext context)
    {
        var packages = new List<string>();
        var capabilities = new List<string>();
        foreach (var name in UpdateScheduler.Compute(context).Operations.SelectMany(o => o.Files).Select(f => f.FileName).Where(n => n.Contains('~')))
        {
            var identity = name[..name.IndexOf('~', StringComparison.Ordinal)];
            packages.Add(identity + "~*");
            var capability = identity.EndsWith("-Package", StringComparison.OrdinalIgnoreCase) ? identity[..^"-Package".Length] : identity;
            var language = LanguagePackage().Match(capability);
            capabilities.Add(language.Success
                ? $"Language.{language.Groups[1].Value}~~~{language.Groups[2].Value}~*"
                : capability.Replace("-FoD", string.Empty, StringComparison.OrdinalIgnoreCase).Replace('-', '.') + "~*");
        }

        var languages = LanguageRequest.Of(context);
        packages.AddRange(languages.Packages.Select(t => $"*Language*Pack*~{t}~*"));
        foreach (var identity in ComponentPlanner.RequestedCapabilities(context.Preset).Concat(languages.Features.Select(f => f.Identity)))
        {
            var parts = identity.Split('~');
            capabilities.Add(parts[0] + "~*" + (parts.Length > 3 && parts[3].Length > 0 ? parts[3] + "*" : string.Empty));
            packages.Add(parts[0].StartsWith("Language.", StringComparison.OrdinalIgnoreCase) && parts.Length > 3
                ? $"*LanguageFeatures-{parts[0]["Language.".Length..]}-{parts[3]}-*"
                : $"*{parts[0].Replace('.', '-')}-*");
        }

        return (packages.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), capabilities.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    [GeneratedRegex(@"-LanguageFeatures-(\w+)-(\w+-\w+(?:-\w+)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePackage();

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

            if (operation.Kind == UpdateOperationKind.Languages)
            {
                steps.AddRange(LanguagePlanner.Add(context));
                continue;
            }

            steps.Add(BuildStep(context, operation));
            if (operation.Kind == UpdateOperationKind.Cumulative || operation.Files.Any(f => f is { IsFolder: false, Kind: UpdateKind.Cumulative }))
            {
                context.AddedWithoutCumulative.Clear();
            }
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
            case UpdateOperationKind.Packages when operation.Files.All(f => f.Kind is UpdateKind.DotNet or UpdateKind.ServicingStack or UpdateKind.SafeOS or UpdateKind.Oobe):
                actions.AddRange(operation.Files
                    .GroupBy(f => WinPath.GetDirectoryName(f.Path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .Select(g => AddApplicablePackages(context, image, g.ToList(), operation.CanSkip)));
                break;
            case UpdateOperationKind.Packages:
                actions.AddRange(operation.Files.Select(f => AddPackage(context, image, f.Path, $"Ajoute {f.Display}", operation.Tolerant, f, operation.CanSkip)));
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
                    Guard = new SetupFilesGuard(f, sources, WinPath.Combine(UpdateScheduler.CopiesDirectory(context), "SetupDU")),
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
                yield return AddPackage(context, image, file.Path, $"Ajoute {file.Display}", operation.Tolerant, file, operation.CanSkip);
            }

            yield break;
        }

        var target = operation.Target!;
        var path = target.Path;
        if (operation.StagingDirectory is { } staging)
        {
            context.CopiesUpdates = true;
            yield return StagingAction(operation.StagedFiles, staging) with
            {
                Guard = operation.CanSkip ? new UpdatePackageGuard(context.RequireTarget().MountDirectory, [new PackageCall(Reported(operation, target), string.Empty)]) { IsPreparation = true } : null,
            };
            path = WinPath.Combine(staging, target.FileName);
        }

        var checkpoints = operation.StagedFiles.Count > 1 || operation.StagingDirectory is null
            ? " (DISM ajoute d'abord les points de contrôle présents dans le même dossier)"
            : string.Empty;
        yield return AddPackage(context, image, path, $"Ajoute {target.Display}{checkpoints}", operation.Tolerant, Reported(operation, target), operation.CanSkip);
    }

    /// <summary>WinRE ne reçoit que la pile de maintenance d'un paquet combiné : c'est elle que le rapport annonce.</summary>
    private static UpdateFileInfo Reported(UpdateOperation operation, UpdateFileInfo file) =>
        operation is { Tolerant: true, IsServicingStackOnly: true } ? file with { Kind = UpdateKind.ServicingStack } : file;

    private static RunProcessAction AddPackage(
        PlanContext context, DismImageRef image, string path, string description, bool tolerant, UpdateFileInfo? file = null, bool canSkip = true)
    {
        var action = DismCommand.Create(context, DismArgs.AddPackage(image, path), description, servicing: true);
        if (file is not null)
        {
            action = action with { Guard = new UpdatePackageGuard(context.RequireTarget().MountDirectory, [new PackageCall(file, action.Arguments)]) { CanSkip = canSkip } };
        }

        return tolerant
            ? action with
            {
                SuccessExitCodes = [.. DismCommand.SuccessCodes, CombinedPackageModuleNotFound, CombinedPackageModuleNotFoundWin32],
                Description = description + " (0x8007007E toléré : partie cumulative non applicable)",
            }
            : action;
    }

    /// <summary>
    /// Ajout, un à un, des fichiers d'un même dossier dont certains peuvent ne pas s'appliquer : une mise à jour .NET groupée a un fichier
    /// par version de .NET, une pile de maintenance ou un Safe OS peut être déjà remplacé. Un refus 0x800F081E est noté ; il devient un
    /// avertissement si aucun fichier ne s'applique. Tout autre échec garde le code de DISM.
    /// </summary>
    private static PowerShellAction AddApplicablePackages(PlanContext context, DismImageRef image, List<UpdateFileInfo> files, bool canSkip)
    {
        var calls = files.Select(f => new PackageCall(f, AddPackage(context, image, f.Path, f.Display, tolerant: false).Arguments)).ToList();
        return new PowerShellAction(ApplicableScript(context.Tools.DismPath, calls))
        {
            Description = "Ajoute " + string.Join(", ", files.Select(f => f.Display)),
            OutputKind = ProcessOutputKind.Dism,
            Guard = new UpdatePackageGuard(context.RequireTarget().MountDirectory, calls) { CanSkip = canSkip, DismPath = context.Tools.DismPath },
        };
    }

    /// <summary>
    /// Script de <see cref="AddApplicablePackages"/> ; il donne au rapport une ligne par mise à jour. Celle dont seule la pile de maintenance
    /// (<see cref="PackageCall.IsPrerequisite"/>) s'applique n'est pas ajoutée.
    /// </summary>
    /// <param name="dismPath">Emplacement de dism.exe.</param>
    /// <param name="calls">Appels, dans l'ordre.</param>
    /// <param name="mustApply">Rend le refus de DISM quand une mise à jour ne s'applique pas, au lieu de le noter.</param>
    internal static string ApplicableScript(string dismPath, IReadOnlyList<PackageCall> calls, bool mustApply = false)
    {
        var groups = calls.GroupBy(c => UpdatePackageGuard.Name(c.File), StringComparer.Ordinal).ToList();

        // Une mise à jour .NET groupée a un fichier par version de .NET : que l'un d'eux ne serve pas est normal.
        var isGrouped = groups.Count > 1 && calls.All(c => c.File.Kind == UpdateKind.DotNet);

        // Un Windows démarré finit l'ajout au redémarrage : le script le dit à la fin.
        var isOnline = calls.Any(c => Dism.DismErrors.IsOnline(c.Arguments));
        static string Line(ReportStatus status, string name, string? detail = null) =>
            PlanningSupport.PowerShellLiteral(new ReportEntry(ReportSections.Updates, status, name) { Detail = detail }.ToLine());
        return PlanningSupport.Script(
        [
            "$ErrorActionPreference = 'Stop'",
            $"$dism = {PlanningSupport.PowerShellLiteral(dismPath)}",
            $"$notApplicable = {PackageNotApplicable.ToString(CultureInfo.InvariantCulture)}",
            "$groups = @(",
            .. groups.Select((g, i) => "    @{ Added = " + Line(ReportStatus.Added, g.Key)
                + "; Refused = " + Line(isGrouped ? ReportStatus.Info : ReportStatus.Refused, g.Key, "Non applicable à cette image (0x800F081E)")
                + "; Calls = @(" + string.Join(", ", g.Select(c => PlanningSupport.PowerShellLiteral(c.Arguments)))
                + "); Prerequisites = @(" + string.Join(", ", g.Where(c => c.IsPrerequisite).Select(c => PlanningSupport.PowerShellLiteral(c.Arguments))) + ") }" + (i < groups.Count - 1 ? "," : string.Empty)),
            ")",
            "$total = 0",
            .. isOnline ? ["$restart = $false"] : (string[])[],
            "foreach ($group in $groups) {",
            "    $added = 0",
            "    foreach ($arguments in $group.Calls) {",
            "        Write-Host ('> dism.exe ' + $arguments)",
            "        $start = New-Object System.Diagnostics.ProcessStartInfo",
            "        $start.FileName = $dism",
            "        $start.Arguments = $arguments",
            "        $start.UseShellExecute = $false",
            "        $process = [System.Diagnostics.Process]::Start($start)",
            "        $process.WaitForExit()",
            "        $code = $process.ExitCode",
            "        $process.Dispose()",
            "        if ($code -eq $notApplicable) {",
            "            Write-Host 'Paquet non applicable à cette image (0x800F081E) : ignoré.'",
            "        }",
            $"        elseif (@({string.Join(", ", DismCommand.SuccessCodes)}) -contains $code) {{",
            "            if ($group.Prerequisites -notcontains $arguments) { $added++ }",
            .. isOnline ? ["            if ($code -eq 3010) { $restart = $true }"] : (string[])[],
            "        }",
            "        else {",
            "            exit $code",
            "        }",
            "    }",
            .. mustApply ? ["    if ($added -eq 0) { exit $notApplicable }"] : (string[])[],
            "    if ($added -gt 0) { Write-Host $group.Added } else { Write-Host $group.Refused }",
            "    $total += $added",
            "}",
            "if ($total -eq 0) {",
            "    Write-Host " + PlanningSupport.PowerShellLiteral(
                PowerShellAction.WarningPrefix + "Aucun paquet applicable à l'image : " + string.Join(", ", calls.Select(c => c.File.KbNumber is { } kb ? $"KB{kb}" : c.File.FileName).Distinct(StringComparer.Ordinal)) + "."),
            "}",
            .. isOnline ? ["if ($restart) { exit 3010 }"] : (string[])[],
        ]);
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
