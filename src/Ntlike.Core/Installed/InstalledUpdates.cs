using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>Mise à jour que Windows Update propose à cet ordinateur.</summary>
public sealed record AvailableUpdate
{
    public string Id { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    /// <summary>0 si le titre et l'agent n'en donnent pas.</summary>
    public int Kb { get; init; }

    /// <summary>Taille maximale du téléchargement, en octets.</summary>
    public long Size { get; init; }

    /// <summary>« Mises à jour de sécurité », dans la langue de Windows.</summary>
    public string Category { get; init; } = string.Empty;

    public bool Driver { get; init; }

    /// <summary>Facultative : Windows ne l'installe pas de lui-même.</summary>
    public bool Optional { get; init; }

    public bool Downloaded { get; init; }

    public bool Restart { get; init; }
}

public enum UpdateHistoryState
{
    Running,
    Succeeded,

    /// <summary>Installée avec des erreurs.</summary>
    Partial,
    Failed,
    Aborted,
}

/// <summary>Une ligne de l'historique de Windows Update.</summary>
public sealed record UpdateHistoryEntry
{
    public DateTimeOffset Date { get; init; }

    public string Title { get; init; } = string.Empty;

    public int Kb { get; init; }

    public UpdateHistoryState State { get; init; }

    public bool Uninstall { get; init; }

    /// <summary>« 0x80073712 », ou vide.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>Sens du code, s'il est connu.</summary>
    public string Meaning { get; init; } = string.Empty;

    public string StateText => State switch
    {
        UpdateHistoryState.Succeeded => Uninstall ? "désinstallée" : "installée",
        UpdateHistoryState.Partial => "installée avec des erreurs",
        UpdateHistoryState.Failed => $"échec{(Code.Length == 0 ? string.Empty : $" {Code}")}{(Meaning.Length == 0 ? string.Empty : $" : {Meaning}")}",
        UpdateHistoryState.Aborted => "annulée",
        _ => "en cours",
    };
}

/// <summary>Mises à jour d'un Windows démarré, installées par l'agent Windows Update.</summary>
/// <remarks>Les fichiers du preset et du catalogue passent, eux, par <see cref="InstalledRequest.UpdatesOnly"/> : les étapes d'une image, avec <c>/Online</c>.</remarks>
public static class InstalledUpdates
{
    private const string ScriptName = "ntlike-mises-a-jour.ps1";

    /// <summary>« Windows 10 22H2 : plus de mises à jour depuis le 14/10/2025, sauf ESU. » ; null tant que le support dure, ou s'il n'est pas connu.</summary>
    public static string? SupportText(InstalledWindows windows, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(windows);
        return WindowsReleases.Find(windows.Build, windows.InstallationType.StartsWith("Server", StringComparison.OrdinalIgnoreCase)) is { } release
            && WindowsSupport.For(release, windows.EditionId) is { } support && support.IsOver(today)
            ? $"{release.Name} : plus de mises à jour depuis le {support.End.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}{(support.IsExtended ? ", sauf ESU" : string.Empty)}."
            : null;
    }

    public static BuildPlan Plan(InstalledWindows windows, IReadOnlyList<AvailableUpdate> updates, BuildRequest request, IToolLocator tools)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(tools);
        var context = InstalledPlanBuilder.CreateContext(new Presets.Preset { Name = "Windows Update" }, request, windows, Security.SecretResolver.Basic, tools, null);
        if (!windows.Online)
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.OnlineOnly, "Windows Update demande un Windows démarré.");
        }

        var plan = InstalledPlanBuilder.NewPlan(context, windows, "Windows Update");
        var script = WinPath.Combine(context.Layout.TempDirectory, "Installed", ScriptName);
        List<PlanStep> steps = updates.Count == 0 ? [] :
        [
            new PlanStep
            {
                Id = context.StepId("windows-update"),
                Title = updates.Count == 1 ? "1 mise à jour de Windows Update" : $"{updates.Count} mises à jour de Windows Update",
                Phase = PlanPhase.Updates,
                IsLongRunning = true,
                Actions =
                [
                    new RunProcessAction(context.Tools.PowerShellPath, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(script)}")
                    {
                        Description = "Télécharge et installe : " + string.Join(" ; ", updates.Select(u => u.Title)),
                        SuccessExitCodes = [0, 3010],
                    },
                ],
            },
        ];
        InstalledPlanBuilder.Complete(context, plan, windows, steps, steps.Count == 0 ? null : script, "Écrit la liste des mises à jour", Script(updates.Select(u => u.Id)));
        return plan;
    }

    internal static string Script(IEnumerable<string> ids)
    {
        var s = new StringBuilder();
        s.Append(PowerShellLiteral.Requirement).Append("\r\n# ").Append(PowerShellLiteral.SingleLine(Catalog.EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300)).Append("\r\n");
        s.Append("$ErrorActionPreference = 'Stop'\r\n$ProgressPreference = 'SilentlyContinue'\r\ntry { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }\r\n");
        s.Append(PowerShellLiteral.NormalizeNewLines(InstalledScript.Template("Updates").TrimStart('\uFEFF')));
        s.Append("\r\ntry { exit (Install-NtlUpdates -Ids ").Append(InstalledHost.Literal(ids.ToList())).Append(") }\r\ncatch {\r\n");
        s.Append("    $code = Format-NtlUpdateCode $_.Exception.GetBaseException().HResult\r\n    $meaning = Get-NtlUpdateMeaning $code\r\n");
        s.Append("    [Console]::Error.WriteLine($(if ($meaning) { $meaning } else { ($_.Exception.GetBaseException().Message -replace '\\s+', ' ').Trim() }) + ' (' + $code + ')')\r\n    exit 7\r\n}\r\n");
        return s.ToString();
    }
}
