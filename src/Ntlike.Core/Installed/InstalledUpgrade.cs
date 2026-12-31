using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>Un contrôle fait avant une mise à niveau.</summary>
public sealed record UpgradeFinding
{
    /// <summary>Erreur : Setup refusera ; avertissement : à savoir.</summary>
    public IssueSeverity Severity { get; init; }

    public string Text { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;
}

/// <summary>Support comparé au Windows installé.</summary>
public sealed record UpgradeCheck
{
    /// <summary>Édition du support qui servira.</summary>
    public string Edition { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public IReadOnlyList<string> Languages { get; init; } = [];

    public string Architecture { get; init; } = string.Empty;

    /// <summary>Version de Windows avant.</summary>
    public string From { get; init; } = string.Empty;

    public IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];

    public bool IsBlocked => Findings.Any(f => f.Severity == IssueSeverity.Error);
}

public enum UpgradeState
{
    None,

    /// <summary>Setup travaille, ou attend le redémarrage.</summary>
    Pending,

    Succeeded,

    /// <summary>Windows est resté, ou revenu, à l'ancienne version.</summary>
    Failed,
}

/// <summary>Ce qu'est devenue la dernière mise à niveau lancée par NTLike, d'après les journaux de Setup.</summary>
public sealed record UpgradeResult
{
    public UpgradeState State { get; init; }

    /// <summary>« 0xC1900101 ».</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>« 0x30018 » : phase et opération.</summary>
    public string Extend { get; init; } = string.Empty;

    public string Text { get; init; } = string.Empty;

    public string Advice { get; init; } = string.Empty;

    public string From { get; init; } = string.Empty;

    public string Target { get; init; } = string.Empty;

    /// <summary>Lignes utiles de SetupDiag et de <c>setuperr.log</c>.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Dossier des journaux lus.</summary>
    public string Logs { get; init; } = string.Empty;
}

/// <summary>
/// Mise à niveau, ou réparation, sur place : <c>setup.exe</c> d'un support remplace Windows en gardant applications et fichiers. Le même
/// script contrôle, analyse, lance et relit les journaux ; il sert à cet ordinateur, à un partage et au snapin FOG.
/// </summary>
public static class InstalledUpgrade
{
    /// <summary>Script autonome.</summary>
    public const string FileName = "MiseANiveau.ps1";

    /// <summary>Arguments que NTLike pose déjà, ou qu'une mise à niveau n'admet pas.</summary>
    private static readonly string[] Reserved = ["/AUTO", "/UNATTEND", "/QUIET", "/NOREBOOT", "/EULA", "/IMAGEINDEX", "/POSTOOBE", "/DYNAMICUPDATE", "/BITLOCKER", "/SHOWOOBE", "/COMPAT", "/SKIPFINALIZE", "/FINALIZE", "/INSTALLFROM"];

    /// <summary>Le preset demande le snapin de mise à niveau.</summary>
    internal static bool IsRequested(Preset preset) => preset is { System: PresetSystem.Windows, Deployment.Upgrade: { Enabled: true } upgrade } && !string.IsNullOrWhiteSpace(upgrade.Media);

    /// <summary>
    /// Ligne de commande de Setup, sans ce que le script ajoute d'après le support (<c>/EULA</c>, <c>/ImageIndex</c>, <c>/PostOOBE</c>).
    /// </summary>
    public static string SetupArguments(UpgradeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var parts = new List<string>
        {
            "/Auto Upgrade",
            "/Quiet",
            "/ShowOOBE None",
            "/DynamicUpdate " + options.Downloads switch
            {
                UpgradeDownloads.NoLcu => "NoLCU",
                UpgradeDownloads.NoDriversNoLcu => "NoDriversNoLCU",
                var other => other.ToString(),
            },
            "/BitLocker " + options.BitLocker,
        };
        if (options.IgnoreWarnings)
        {
            parts.Add("/Compat IgnoreWarning");
        }

        if (!string.IsNullOrWhiteSpace(options.Arguments))
        {
            parts.Add(options.Arguments.Trim());
        }

        return string.Join(' ', parts);
    }

    /// <summary>Premier argument de <paramref name="arguments"/> que NTLike pose déjà ; null s'ils conviennent.</summary>
    internal static string? ReservedArgument(string? arguments) =>
        (arguments ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(a => Reserved.Contains(a.Split(':')[0].ToUpperInvariant()));

    /// <summary>
    /// Parties du preset que ne font ni la mise à niveau, ni le script qui la suit : celles d'une première installation, puis, si le preset est
    /// appliqué, ce qui vient de fichiers.
    /// </summary>
    public static IReadOnlyList<string> IgnoredParts(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var parts = new List<string>();
        if (preset.Unattend.Enabled)
        {
            parts.Add("fichier de réponses");
        }

        if (preset.Domain.Mode != DomainJoinMode.None)
        {
            parts.Add("jonction au domaine");
        }

        if (preset.Deployment.Upgrade.ApplyPreset)
        {
            void Add(string name, bool filled)
            {
                if (filled)
                {
                    parts.Add(name);
                }
            }

            Add("logiciels", preset.PostSetup.Software.Any(s => s is { Enabled: true }));
            Add("scripts de post-installation", preset.PostSetup.Scripts.Any(s => s is { Enabled: true }));
            Add("mises à jour", preset.Updates.Online.Enabled || preset.Updates.Packages.Any(p => p is { Enabled: true } && p.Targets.HasFlag(ImageTargets.Install)));
            Add("pilotes", preset.Drivers.Sources.Any(s => s is { Enabled: true } && s.Targets.HasFlag(ImageTargets.Install)) || preset.Drivers.Packs.Any(p => p is { Enabled: true } && p.Targets.HasFlag(ImageTargets.Install)));
            Add("applications ajoutées", preset.Features.AddAppx.Count > 0);
            Add("clé de produit", InstalledEdition.HasPrivateKey(preset.Settings));
        }

        return parts;
    }

    /// <summary>Script à écrire, et celui du preset à mettre à côté de lui si la mise à niveau doit l'appliquer.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="path">Fichier du script de mise à niveau.</param>
    /// <param name="inputs">Fichiers lus pendant la planification ; null = aucun.</param>
    public static IReadOnlyList<(string Path, string Content)> Export(Preset preset, string path, IPlanInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var options = preset.Deployment.Upgrade;
        if (!options.ApplyPreset)
        {
            return [(path, Script(options))];
        }

        var name = Path.GetFileNameWithoutExtension(path) + ".preset.ps1";
        return [(path, Script(options, name)), (Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name), InstalledScript.Generate(preset, inputs))];
    }

    /// <summary>Plan de la mise à niveau de cet ordinateur.</summary>
    /// <param name="windows">Le Windows démarré.</param>
    /// <param name="preset">Preset à appliquer après ; ses options <c>deployment.upgrade</c> servent.</param>
    /// <param name="request">Espace de travail.</param>
    /// <param name="tools">Outils.</param>
    /// <param name="inputs">Fichiers lus pendant la planification ; null = le disque.</param>
    /// <param name="force">Recommence même si Windows a déjà la version du support : une réparation.</param>
    /// <param name="check">Contrôle déjà fait : il est repris dans les remarques du plan.</param>
    public static BuildPlan Plan(InstalledWindows windows, Preset preset, BuildRequest request, IToolLocator tools, IPlanInputs? inputs = null, bool force = false, UpgradeCheck? check = null)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(tools);
        var options = preset.Deployment.Upgrade;
        var context = InstalledPlanBuilder.CreateContext(preset, request, windows, Security.SecretResolver.Basic, tools, inputs);
        if (!windows.Online)
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.OnlineOnly, "Une mise à niveau demande un Windows démarré.");
        }
        else if (string.IsNullOrWhiteSpace(options.Media))
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.NoMedia, "Choisissez le support de la mise à niveau.", "deployment.upgrade.media");
        }
        else if (PlanningSupport.CanVerify(context, options.Media) && !context.Inputs.FileExists(options.Media) && !context.Inputs.DirectoryExists(options.Media))
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.NoMedia, $"Support introuvable : {ShortText.Path(options.Media)}", "deployment.upgrade.media");
        }

        if (ReservedArgument(options.Arguments) is { } reserved)
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.UpgradeArguments, $"{ShortText.Cut(reserved, 30)} : NTLike règle déjà cet argument de Setup.", "deployment.upgrade.arguments");
        }

        foreach (var finding in check?.Findings ?? [])
        {
            context.AddIssue(finding.Severity, InstalledIssueCodes.UpgradeCheck, ShortText.Cut(finding.Text, 120), detail: finding.Detail.Length == 0 ? null : finding.Detail);
        }

        var ignored = IgnoredParts(preset);
        if (ignored.Count > 0)
        {
            var (message, detail) = ShortText.Fit($"Non fait par la mise à niveau : {string.Join(", ", ignored)}.");
            context.AddIssue(IssueSeverity.Info, InstalledIssueCodes.UpgradeIgnores, message, detail: detail);
        }

        // Le preset appliqué ensuite change aussi l'édition : elle se confirme avant de lancer Setup. Le script n'a pas la clé d'une organisation.
        if (options.ApplyPreset && windows.Online && InstalledEdition.Reference(context, new Dictionary<string, string>()) is { Hidden: false } edition)
        {
            InstalledEdition.Check(context, windows, edition);
        }

        var plan = InstalledPlanBuilder.NewPlan(context, windows, "Mise à niveau");
        var folder = WinPath.Combine(context.Layout.TempDirectory, "Installed");
        var script = WinPath.Combine(folder, FileName);
        var applied = WinPath.Combine(folder, "apres-mise-a-niveau.ps1");
        var step = new PlanStep
        {
            Id = context.StepId("upgrade"),
            Title = "Mise à niveau sur place",
            Phase = PlanPhase.Settings,
            IsLongRunning = true,
            Actions =
            [
                new RunProcessAction(context.Tools.PowerShellPath, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(script)} -Action Upgrade{(force ? " -Force" : string.Empty)}{(options.ApplyPreset ? " -Apply " + CommandLine.QuoteAlways(applied) : string.Empty)}")
                {
                    Description = $"Lance setup.exe {SetupArguments(options)}",
                    SuccessExitCodes = [0, 3010],
                },
            ],
        };
        if (options.ApplyPreset)
        {
            step.Actions.Insert(0, new WriteTextFileAction(applied, InstalledScript.Generate(preset, context.Inputs)) { Description = "Écrit ce que le nouveau Windows recevra", Encoding = TextFileEncoding.Utf8Bom });
            step.Finally.Add(new DeletePathAction(applied) { IgnoreMissing = true, Description = "Supprime la copie du script" });
        }

        InstalledPlanBuilder.Complete(context, plan, windows, [step], script, "Écrit le script de mise à niveau", Script(options));
        return plan;
    }

    /// <summary>
    /// Script autonome (Windows PowerShell 4.0 et suivants) : <c>-Action Check</c> (défaut), <c>Scan</c>, <c>Upgrade</c> ou <c>Result</c>.
    /// Codes : 0, 3010 redémarrage, 7 échec, 10 mise à niveau impossible.
    /// </summary>
    /// <param name="options">Options du preset.</param>
    /// <param name="apply">Script du preset, à côté de celui-ci, quand <c>-Apply</c> n'en donne pas ; null = aucun.</param>
    public static string Script(UpgradeOptions options, string? apply = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append("\r\n");
        Line(PowerShellLiteral.Requirement);
        Line("# " + PowerShellLiteral.SingleLine(Catalog.EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));
        Line("# Mise à niveau sur place. Check contrôle, Scan demande à Setup, Upgrade lance, Result relit les journaux.");
        Line("# Codes : 0, 3010 redémarrage, 7 échec, 10 mise à niveau impossible.");
        Line("param([ValidateSet('Check', 'Scan', 'Upgrade', 'Result')][string]$Action = 'Check', [string]$Media, [string]$Apply, [switch]$Force)");
        Line("$ErrorActionPreference = 'Stop'");
        Line("$ProgressPreference = 'SilentlyContinue'");
        Line("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }");
        foreach (var (name, value) in Variables(options))
        {
            Line($"${name} = {InstalledHost.Literal(value)}");
        }

        Line("if ($Media) { $NtlMedia = $Media }");
        if (apply is not null)
        {
            Line($"$NtlApply = {InstalledHost.Literal(apply)}");
        }

        Line("if ($Apply) { $NtlApply = $Apply }");
        Line("if ($NtlApply) { $NtlApply = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, $NtlApply)) }");
        Line("$NtlForce = [bool]$Force");
        s.Append(PowerShellLiteral.NormalizeNewLines(InstalledScript.Template("Upgrade").TrimStart('\uFEFF')));
        s.Append(PowerShellLiteral.NormalizeNewLines("""

            function Write-NtlReport {
                param([string]$Status, [string]$Name, [string]$Detail = '')
                Write-NtlLine ('##ntlike report ' + (ConvertTo-Json -Compress -InputObject ([ordered]@{ section = 'updates'; status = $Status; name = $Name; detail = $Detail })))
            }
            function Write-NtlFindings {
                foreach ($finding in $script:NtlFindings) {
                    Write-NtlReport $(switch ($finding.severity) { 'error' { 'refused' } default { 'info' } }) $finding.text ($finding.detail -replace "`n", ' ; ')
                    Write-NtlLine ($(switch ($finding.severity) { 'error' { 'ERREUR : ' } 'warning' { 'AVERTISSEMENT : ' } default { '' } }) + $finding.text)
                    foreach ($line in @($finding.detail -split "`n" | Where-Object { $_ })) { Write-NtlLine ('  ' + $line) }
                }
            }
            $ready = $false
            try {
                if ($Action -eq 'Result') {
                    $last = Get-NtlUpgradeResult
                    Write-NtlReport $(switch ($last.state) { 'succeeded' { 'changed' } 'failed' { 'failed' } default { 'info' } }) $last.text $last.advice
                    foreach ($line in @($last.text, $last.advice) + $last.details) { if ($line) { Write-NtlLine $line } }
                    exit $(if ($last.state -eq 'failed') { 7 } else { 0 })
                }
                Test-NtlUpgrade
                $blocked = @($script:NtlFindings | Where-Object { $_.severity -eq 'error' }).Count -gt 0
                if ($Action -eq 'Scan' -and -not $blocked) { Invoke-NtlScan; $blocked = @($script:NtlFindings | Where-Object { $_.severity -eq 'error' }).Count -gt 0 }
                if ($Action -ne 'Upgrade' -or $blocked) {
                    Write-NtlFindings
                    if ($Action -eq 'Upgrade') { [Console]::Error.WriteLine('Mise à niveau impossible : ' + @($script:NtlFindings | Where-Object { $_.severity -eq 'error' })[0].text) }
                    exit $(if ($blocked) { 10 } else { 0 })
                }
                Write-NtlFindings
                $script:NtlFindings.Clear()
                $done = Invoke-NtlUpgrade
                $ready = $done[0] -eq 3010
                Write-NtlFindings
                Write-NtlReport $(switch ($done[0]) { 3010 { 'changed' } 7 { 'failed' } default { 'kept' } }) $done[1] $(if ($done.Count -gt 2) { $done[2] } else { '' })
                if ($done[0] -eq 7) { foreach ($line in $done[1..2]) { if ($line) { [Console]::Error.WriteLine($line) } } } else { Write-NtlLine $done[1] }
                exit $done[0]
            }
            catch {
                $text = (($_.Exception.GetBaseException().Message) -replace '\s+', ' ').Trim()
                Write-NtlReport 'failed' $text
                [Console]::Error.WriteLine($text)
                exit 7
            }
            finally { if (-not $ready) { Close-NtlMedia } }

            """));
        return s.ToString();
    }

    /// <summary>Fin du script d'un contrôle : rien ne reste monté derrière lui.</summary>
    internal static string CheckTail(bool scan) =>
        "\r\ntry {\r\nTest-NtlUpgrade" + (scan ? "\r\nif (@($script:NtlFindings | Where-Object { $_.severity -eq 'error' }).Count -eq 0) { Invoke-NtlScan }" : string.Empty)
        + "\r\n}\r\nfinally { Close-NtlMedia }\r\nWrite-NtlResult (Get-NtlUpgradeCheck)";

    internal static Dictionary<string, object?> Variables(UpgradeOptions options) => new()
    {
        ["NtlMedia"] = options.Media?.Trim() ?? string.Empty,
        ["NtlArguments"] = SetupArguments(options),
        ["NtlBypass"] = options.AllowUnsupportedHardware,
        ["NtlApply"] = string.Empty,
        ["NtlUsers"] = options.ApplyToUsers,
        ["NtlForce"] = false,
    };
}
