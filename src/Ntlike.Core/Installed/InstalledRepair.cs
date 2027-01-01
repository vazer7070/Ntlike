using System.Globalization;
using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>Réparations d'un Windows installé, dans l'ordre où elles se font : chacune compte sur les précédentes.</summary>
public enum RepairKind
{
    /// <summary>Magasin de composants (<c>WinSxS</c>).</summary>
    Store,

    /// <summary>Fichiers système (SFC), refaits depuis le magasin.</summary>
    Files,

    /// <summary>Windows Update : services, caches et catalogues.</summary>
    Update,

    /// <summary>Enregistrement des applications.</summary>
    Apps,

    /// <summary>Environnement de récupération (WinRE).</summary>
    Recovery,

    /// <summary>Fichiers de démarrage.</summary>
    Boot,

    /// <summary>Référentiel WMI.</summary>
    Wmi,
}

/// <summary>Ce qu'une réparation a trouvé.</summary>
public enum RepairState
{
    Healthy,

    /// <summary>Abîmé, à réparer.</summary>
    Damaged,

    Repaired,

    Failed,

    /// <summary>Sans objet sur ce Windows.</summary>
    Skipped,
}

/// <summary>Résultat d'une vérification ou d'une réparation.</summary>
public sealed record RepairResult
{
    public RepairKind Kind { get; init; }

    public RepairState State { get; init; }

    /// <summary>Ce qui a été trouvé, en une phrase.</summary>
    public string Text { get; init; } = string.Empty;

    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Windows demande un redémarrage.</summary>
    public bool Restart { get; init; }
}

/// <summary>Options des réparations.</summary>
public sealed record RepairOptions
{
    /// <summary>Image du même Windows (.wim, .esd, .iso ou dossier d'installation) où prendre les fichiers ; null = Windows Update.</summary>
    public string? Source { get; init; }

    /// <summary>Ne prend rien dans Windows Update.</summary>
    public bool LimitAccess { get; init; }

    /// <summary>Windows Update et démarrage : seulement si leur vérification trouve quelque chose. Pour « tout réparer ».</summary>
    public bool IfNeeded { get; init; }
}

/// <summary>Réparations d'un Windows installé : ce qu'elles sont, et leur plan.</summary>
public static class InstalledRepair
{
    private const string ScriptName = "ntlike-reparation.ps1";

    public static IReadOnlyList<RepairKind> All { get; } = Enum.GetValues<RepairKind>();

    /// <summary>Titre d'une réparation.</summary>
    public static string Title(RepairKind kind) => kind switch
    {
        RepairKind.Store => "Magasin de composants",
        RepairKind.Files => "Fichiers système",
        RepairKind.Update => "Windows Update",
        RepairKind.Apps => "Applications",
        RepairKind.Recovery => "Environnement de récupération",
        RepairKind.Boot => "Fichiers de démarrage",
        _ => "WMI",
    };

    /// <summary>Mot de la ligne de commande et du script.</summary>
    public static string Id(RepairKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>Ce que la réparation change en plus de réparer ; null s'il n'y a rien à en dire.</summary>
    /// <param name="kind">Réparation.</param>
    /// <param name="ifNeeded">Faite seulement s'il y a quelque chose à réparer.</param>
    public static string? Consequence(RepairKind kind, bool ifNeeded = false) => kind switch
    {
        RepairKind.Update => ifNeeded ? "Si Windows Update est réparé, son historique affiché repart de zéro." : "L'historique affiché par Windows Update repart de zéro.",
        RepairKind.Boot => ifNeeded ? "Si le démarrage est réparé, ce Windows devient celui par défaut." : "Ce Windows devient celui qui démarre par défaut.",
        _ => null,
    };

    /// <summary>Un Windows éteint ne peut recevoir ni applications, ni WMI, ni WinRE.</summary>
    public static bool AppliesTo(RepairKind kind, InstalledWindows windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        return windows.Online || kind is RepairKind.Store or RepairKind.Files or RepairKind.Update or RepairKind.Boot;
    }

    /// <summary>Plan des réparations demandées, toujours dans leur ordre.</summary>
    public static BuildPlan Plan(InstalledWindows windows, IEnumerable<RepairKind> kinds, RepairOptions options, BuildRequest request, IToolLocator tools)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tools);
        var context = InstalledPlanBuilder.CreateContext(new Presets.Preset { Name = "Réparation" }, request, windows, Security.SecretResolver.Basic, tools, null);
        var wanted = kinds.Distinct().Order().ToList();
        var skipped = wanted.Where(k => !AppliesTo(k, windows)).ToList();
        if (skipped.Count > 0)
        {
            context.AddIssue(IssueSeverity.Info, InstalledIssueCodes.OnlineOnly, $"Windows éteint, sans effet : {string.Join(", ", skipped.Select(Title))}.");
        }

        if (options.Source is { } source && IsMissing(context, source))
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.NoSource, $"Image d'origine introuvable : {ShortText.Path(source)}");
        }

        var plan = InstalledPlanBuilder.NewPlan(context, windows, "Réparation");
        var script = WinPath.Combine(context.Layout.TempDirectory, "Installed", ScriptName);
        var steps = wanted.Except(skipped).Select(kind => new PlanStep
        {
            Id = context.StepId("repair-" + Id(kind)),
            Title = Title(kind),
            Phase = PlanPhase.Settings,
            IsLongRunning = kind is RepairKind.Store or RepairKind.Files,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                new RunProcessAction(context.Tools.PowerShellPath, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(script)} -Repair {Id(kind)} -Fix{(options.IfNeeded && kind is RepairKind.Update or RepairKind.Boot ? " -IfNeeded" : string.Empty)}")
                {
                    Description = $"{Title(kind)} : vérifie et répare {InstalledPlanBuilder.Name(windows)}",
                    SuccessExitCodes = [0, 3010],
                },
            ],
        }).ToList();
        InstalledPlanBuilder.Complete(context, plan, windows, steps, script, "Écrit le script de réparation", Script(windows, options, context.Layout.ScratchDirectory));
        return plan;
    }

    /// <summary>
    /// Script autonome des réparations : <c>-Repair store,files</c>, <c>-Fix</c> et <c>-IfNeeded</c>. Sans argument, il vérifie tout sans rien modifier.
    /// </summary>
    public static string Script(InstalledWindows windows, RepairOptions options, string scratch) => Script(windows, options, scratch, null);

    /// <summary>
    /// Réparation du magasin de composants quand il refuse une mise à jour du preset ; null si le preset l'empêche. La source est celle des fonctionnalités
    /// (<c>features.featureSource</c>) si elle est une image de Windows ; sinon Windows Update, sauf si <c>features.limitAccess</c> l'interdit avec une source
    /// choisie.
    /// </summary>
    internal static PowerShellAction? ForUpdates(PlanContext context, Presets.Preset preset, InstalledWindows windows)
    {
        var features = preset.Features;
        var chosen = ComponentPlanner.HasOwnSource(preset) ? PlanningSupport.ExpandPath(context, features!.FeatureSource, out _) : null;
        var limited = chosen is not null && features!.LimitAccess;
        var source = chosen is not null && IsImage(context, chosen) ? chosen : null;
        if (limited && source is null)
        {
            return null;
        }

        return new PowerShellAction(Script(windows, new RepairOptions { Source = source, LimitAccess = limited }, context.Layout.ScratchDirectory, RepairKind.Store))
        {
            Description = "Répare le magasin de composants" + (source is null ? " (Windows Update)" : $" ({source})"),
        };
    }

    private static bool IsImage(PlanContext context, string path) =>
        WinPath.GetExtension(path).ToLowerInvariant() is ".wim" or ".esd" or ".iso"
        || ((string[])[@"sources\install.wim", @"sources\install.esd", "install.wim", "install.esd"]).Any(f => context.Inputs.FileExists(WinPath.Combine(path, f)));

    /// <param name="windows">Windows à réparer.</param>
    /// <param name="options">Options.</param>
    /// <param name="scratch">Dossier temporaire.</param>
    /// <param name="fixes">Réparation à faire, pour une action du plan ; null : script à arguments, qui vérifie tout s'il n'en reçoit pas.</param>
    private static string Script(InstalledWindows windows, RepairOptions options, string scratch, RepairKind? fixes)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(options);
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append("\r\n");
        Line(PowerShellLiteral.Requirement);
        Line("# " + PowerShellLiteral.SingleLine(Catalog.EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));
        if (fixes is { } only)
        {
            // Une action est jouée dans un bloc, où PowerShell refuse un param qui suit une autre instruction.
            Line($"$Repair, $Fix, $IfNeeded = '{Id(only)}', $true, $false");
        }
        else
        {
            Line("# Réparations de Windows. Sans argument : vérifie tout, sans rien modifier ; -Fix répare. Codes : 0, 3010 redémarrage, 7 échec, 10 à réparer.");
            Line("param([string]$Repair = '" + string.Join(',', All.Select(Id)) + "', [switch]$Fix, [switch]$IfNeeded)");
        }

        Line("$ErrorActionPreference = 'Stop'");
        Line("$ProgressPreference = 'SilentlyContinue'");
        Line("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }");
        foreach (var (name, value) in Variables(windows, options, scratch, damaged: fixes is RepairKind.Store))
        {
            Line($"${name} = {InstalledHost.Literal(value)}");
        }

        s.Append(PowerShellLiteral.NormalizeNewLines(InstalledScript.Template("Repair").TrimStart('\uFEFF')));
        s.Append(PowerShellLiteral.NormalizeNewLines("""

            $NtlFix = [bool]$Fix
            $NtlIfNeeded = [bool]$IfNeeded
            $NtlCode = 0
            foreach ($NtlRepair in @($Repair -split ',' | Where-Object { $_ })) {
                $script:NtlDetails.Clear()
                $script:NtlRestart = $false
                $result = Invoke-NtlRepair
                $status = switch ($result.state) { 'repaired' { 'changed' } 'failed' { 'failed' } 'damaged' { 'refused' } default { 'info' } }
                [Console]::Out.WriteLine('##ntlike report ' + (ConvertTo-Json -Compress -InputObject ([ordered]@{ section = 'repair'; status = $status; name = $result.text; detail = (@($result.details | Select-Object -First 10) -join ' ; ') })))
                [Console]::Out.WriteLine($result.text)
                foreach ($line in $result.details) { [Console]::Out.WriteLine('  ' + $line) }
                if ($result.state -eq 'failed') { $NtlCode = 7; [Console]::Error.WriteLine($result.text) }
                elseif ($result.state -eq 'damaged' -and $NtlCode -eq 0) { $NtlCode = 10 }
                elseif ($result.restart -and $NtlCode -eq 0) { $NtlCode = 3010 }
            }
            exit $NtlCode

            """));
        return s.ToString();
    }

    internal static Dictionary<string, object?> Variables(InstalledWindows windows, RepairOptions options, string scratch, bool damaged = false) => new()
    {
        ["NtlOnline"] = windows.Online,
        ["NtlRoot"] = windows.Root,
        ["NtlBuild"] = windows.Build,
        ["NtlEdition"] = windows.EditionId,
        ["NtlSource"] = options.Source,
        ["NtlLimit"] = options.LimitAccess,
        ["NtlScratch"] = scratch,
        ["NtlDamaged"] = damaged,
    };

    private static bool IsMissing(PlanContext context, string path) =>
        PlanningSupport.CanVerify(context, path) && !context.Inputs.FileExists(path) && !context.Inputs.DirectoryExists(path);
}
