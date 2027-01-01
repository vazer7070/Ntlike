using System.Globalization;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Génère les scripts Windows PowerShell (4.0 et suivants) de la post-installation (PostSetup.ps1, FirstLogon.ps1,
/// UserFirstLogon.ps1, Deferred.ps1, extraits sensibles, scripts en ligne) à partir du modèle analysé.
/// Chaque script = en-tête + configuration générée + bibliothèque (<c>Templates/PostSetup/*.ps1</c>) + étapes.
/// </summary>
internal static partial class PostSetupScriptGenerator
{
    private const string NewLine = "\r\n";
    private const string Indent = "    ";
    private const string WingetSourceHost = "cdn.winget.microsoft.com";

    /// <summary>Verrou tenu par PostSetup.ps1 pendant toute son exécution (<c>Templates/PostSetup/Restart.ps1</c>, <c>Wait-NtlikePostSetup</c>).</summary>
    private const string PostSetupMutex = "NTLike-PostSetup";

    /// <summary>Reprise armée au début de la phase : une coupure de courant ne l'arrête pas.</summary>
    private const string ArmResume = "$null = Enable-NtlikeResume -Certain";

    private const string FirstLogonMutex = "'NTLike-FirstLogon'";

    /// <summary>Un redémarrage de la phase ne consomme pas d'ouverture de session automatique.</summary>
    private const string KeepAutoLogon = "Protect-NtlikeAutoLogon";

    private static readonly Lazy<string> Library = new(LoadLibrary);

    private static readonly Lazy<string> GeneratedHeader = new(() =>
        PowerShellLiteral.SingleLine(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));

    /// <summary>Tous les fichiers texte à écrire dans l'image (hors fichiers copiés depuis l'ordinateur de construction).</summary>
    public static List<PostSetupGeneratedFile> Generate(PostSetupModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var files = new List<PostSetupGeneratedFile>();
        if (model.NeedsPostSetup)
        {
            if (PostSetupTriggers.For(model.Launch).HasFlag(PostSetupLaunchers.SetupComplete))
            {
                files.Add(new PostSetupGeneratedFile(
                    PostSetupPaths.SetupCompleteInImage,
                    SetupCompleteCmdGenerator.Generate(model),
                    TextFileEncoding.Ascii,
                    Sensitive: false,
                    "Point d'entrée exécuté par Windows Setup (SYSTEM)"));
            }

            files.Add(Script(PostSetupPaths.PostSetupScriptName, PostSetupScript(model), "Post-installation SetupComplete (SYSTEM)"));
            if (PostSetupTriggers.NeedsLaunchScript(model.Launch))
            {
                files.Add(new PostSetupGeneratedFile(PostSetupPaths.ScriptInImage(PostSetupPaths.LaunchScriptName), PostSetupTriggers.LaunchScript(model), TextFileEncoding.Ascii, Sensitive: false, "Autres déclencheurs de PostSetup.ps1 (SYSTEM)"));
                files.Add(new PostSetupGeneratedFile(PostSetupPaths.ScriptInImage(PostSetupPaths.LaunchTaskFileName), PostSetupTriggers.LaunchTask(), TextFileEncoding.Utf16LeBom, Sensitive: false, "Tâche de lancement au démarrage (SYSTEM)"));
            }
        }

        if (model.NeedsDeferred)
        {
            files.Add(Script(PostSetupPaths.DeferredScriptName, DeferredScript(model), "Reprise des éléments reportés (tâche planifiée SYSTEM)"));
        }

        if (model.NeedsFirstLogon)
        {
            files.Add(Script(PostSetupPaths.FirstLogonScriptName, FirstLogonScript(model), "Première ouverture de session"));
        }

        if (model.Commands.Count > 0)
        {
            files.Add(new PostSetupGeneratedFile(
                PostSetupPaths.ScriptInImage(PostSetupPaths.FirstLogonCommandsFileName),
                string.Concat(model.Commands.Select(c => c.CommandLine + NewLine)),
                TextFileEncoding.Utf8Bom,
                Sensitive: false,
                "Commandes de première session du preset"));
        }

        if (model.NeedsUserFirstLogon)
        {
            files.Add(Script(PostSetupPaths.UserFirstLogonScriptName, UserFirstLogonScript(model), "Première ouverture de session de chaque utilisateur (Active Setup)"));
        }

        if (model.Report is { } report)
        {
            files.Add(new PostSetupGeneratedFile(PayloadConventions.InImage(ComputerReportScript.RelativePath), report, TextFileEncoding.Utf8Bom, Sensitive: false, "Rapport de l'ordinateur (SYSTEM)"));
        }

        if (model.Installed is { } installed)
        {
            files.Add(new PostSetupGeneratedFile(PayloadConventions.InImage(InstalledScript.RelativePath), installed, TextFileEncoding.Utf8Bom, Sensitive: false, "Comparaison avec le preset et retraits à refaire"));
        }

        if (model.SecureBoot is { } secureBoot)
        {
            files.Add(new PostSetupGeneratedFile(PayloadConventions.InImage(SecureBootPreparation.RelativePath), secureBoot, TextFileEncoding.Utf8Bom, Sensitive: false, "Certificats Secure Boot de l'ordinateur"));
        }

        foreach (var script in model.Scripts.Where(s => s.Content is not null))
        {
            files.Add(new PostSetupGeneratedFile(
                PayloadConventions.InImage(script.RelativePath),
                script.Content!,
                script.Encoding,
                script.Sensitive,
                $"Script personnalisé « {script.DisplayName} »"));
        }

        foreach (var (name, execution) in model.Software.Select(s => (s.DisplayName, s.Execution)).Concat(model.Scripts.Select(s => (s.DisplayName, s.Execution))))
        {
            if (execution.SecretFile is not null)
            {
                files.Add(new PostSetupGeneratedFile(
                    PayloadConventions.InImage(execution.SecretFile),
                    execution.SecretText ?? string.Empty,
                    TextFileEncoding.Utf8Bom,
                    Sensitive: true,
                    $"Arguments secrets de « {name} »"));
            }
        }

        foreach (var (hook, user) in model.SystemHooks.Select(h => (h, false)).Concat(model.UserHooks.Select(h => (h, true))))
        {
            if (hook.RelativeFile is null)
            {
                continue;
            }

            files.Add(new PostSetupGeneratedFile(
                PayloadConventions.InImage(hook.RelativeFile),
                HookFile(model, hook, user),
                TextFileEncoding.Utf8Bom,
                Sensitive: true,
                $"Extrait sensible « {hook.DisplayName} »"));
            if (hook.Secrets.Count > 0)
            {
                files.Add(new PostSetupGeneratedFile(
                    PayloadConventions.InImage(hook.RelativeFile + HookSecrets.FileSuffix),
                    HookSecrets.File(hook.Secrets),
                    TextFileEncoding.Utf8,
                    Sensitive: true,
                    $"Secrets de « {hook.DisplayName} »"));
            }
        }

        return files;
    }

    internal static string PostSetupScript(PostSetupModel model)
    {
        const string Origin = "' Déclencheur ' + $origin + '.'";
        var sb = new StringBuilder();
        AppendHeader(sb, model, "Post-installation NTLike, phase SetupComplete : exécuté en SYSTEM, une seule fois, par le premier déclencheur, puis repris après chaque redémarrage intermédiaire.", "param([switch]$Resume, [string]$Trigger = 'SetupComplete')");
        AppendConfiguration(sb, model, "System", "PostSetup", PostSetupPaths.FirstLogonMarkerOnTarget);
        var software = model.SoftwareFor(PostSetupPhase.SetupComplete).ToList();
        var scripts = model.ScriptsFor(PostSetupPhase.SetupComplete).ToList();
        AppendSoftwareTable(sb, software);
        AppendScriptTable(sb, scripts);
        AppendLibrary(sb);
        AppendReportCall(sb, model);

        sb.Append("# ----- Exécution -----").Append(NewLine);
        sb.Append("$script:NtlikeExitCode = 3").Append(NewLine);
        sb.Append("if (($Trigger -eq 'Startup') -and (-not $Resume) -and (-not (Enter-NtlikeStartupLaunch))) { exit 0 }").Append(NewLine).Append(NewLine);
        sb.Append("Start-NtlikeSession -Name 'PostSetup' -FallbackLogDirectories @((Join-Path $env:SystemRoot 'Logs\\NTLike'), (Join-Path $env:TEMP 'NTLike'))").Append(NewLine);
        sb.Append("$mutex = $null").Append(NewLine);
        sb.Append("$owner = $false").Append(NewLine);
        sb.Append("try {").Append(NewLine);
        sb.Append(Indent).Append("$origin = $(if ($Resume) { 'reprise après redémarrage' } else { $Trigger })").Append(NewLine);
        AppendComment(sb, "Un autre déclencheur, ou la reprise après un arrêt brutal, travaille peut-être déjà");
        AppendLock(sb, PowerShellLiteral.Quote(PostSetupMutex), PostSetupPaths.PostSetupScriptName, detail: Origin);
        sb.Append(Indent).Append("if (Test-NtlikePostSetupDone) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Unregister-NtlikeLaunch -KeepTask:(Test-NtlikeRestartOwed)").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("if ($Resume) { Unregister-NtlikeResume }").Append(NewLine);
        AppendLeave(sb, "La phase système est déjà terminée : rien à faire.", detail: Origin);
        sb.Append(Indent).Append("$owner = $true").Append(NewLine);
        AppendResume(sb);
        AppendComment(sb, "Nommé une fois la phase acquise : le journal ne cite ainsi qu'un déclencheur");
        sb.Append(Indent).Append("Write-NtlikeLog -Message ('Déclencheur : {0}.' -f $origin)").Append(NewLine);
        AppendComment(sb, "La reprise armée prend le relais des déclencheurs ; avant l'OOBE, la tâche reste pour un redémarrage remis à plus tard");
        sb.Append(Indent).Append(ArmResume).Append(NewLine);
        sb.Append(Indent).Append("if ($script:NtlikeResumeArmed) { Unregister-NtlikeLaunch -KeepTask:($script:NtlikeLaunch -eq 'BeforeOobe') }").Append(NewLine);
        sb.Append(Indent).Append(KeepAutoLogon).Append(NewLine).Append(NewLine);
        if (model.Report is not null)
        {
            AppendComment(sb, "La tâche du rapport existe dès maintenant : une phase coupée se verra aussi");
            sb.Append(Indent).Append("if (-not $Resume) { Invoke-NtlikeReport -Trigger 'Register' }").Append(NewLine).Append(NewLine);
        }

        if (PostSetupTriggers.For(model.Launch).HasFlag(PostSetupLaunchers.SetupComplete))
        {
            AppendComment(sb, "0. SetupComplete.cmd d'origine de l'image");
            sb.Append(Indent).Append("$original = Join-Path $env:SystemRoot ").Append(PowerShellLiteral.Quote(@"Setup\Scripts\" + PostSetupPaths.OemSetupCompleteFileName)).Append(NewLine);
            sb.Append(Indent).Append("if (Test-Path -LiteralPath $original -PathType Leaf) {").Append(NewLine);
            AppendStep(sb, "SetupComplete.cmd d'origine", continueOnError: true, "Invoke-NtlikeOriginalSetupComplete -Path $original", level: Indent + Indent);
            sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        }

        AppendHookStage(sb, model.SystemHooks, PostSetupHookStage.Early, "1. Extraits « début »", removeSecretFiles: true);

        var networkSoftware = software.Where(s => s.NeedsNetwork).ToList();
        var hooksNeedNetwork = model.SystemHooks.Any(h => h.Hook.Stage != PostSetupHookStage.Early);
        if (model.WaitForNetwork && (networkSoftware.Count > 0 || hooksNeedNetwork))
        {
            AppendComment(sb, "2. Attente du réseau");
            AppendNetworkWait(sb, model, networkSoftware, model.NetworkTimeoutSeconds);
        }

        AppendHookStage(sb, model.SystemHooks, PostSetupHookStage.BeforeSoftware, "3. Extraits « avant les logiciels »", removeSecretFiles: true);
        AppendSoftwareSteps(sb, software, "4. Logiciels");
        AppendScriptSteps(sb, scripts, "5. Scripts personnalisés");
        AppendHookStage(sb, model.SystemHooks, PostSetupHookStage.AfterSoftware, "6. Extraits « après les logiciels »", removeSecretFiles: true);
        AppendHookStage(sb, model.SystemHooks, PostSetupHookStage.Final, "7. Extraits « fin »", removeSecretFiles: true);

        if (model.RemovesAgain)
        {
            AppendComment(sb, "Tâche qui refait les retraits après une mise à jour de Windows");
            AppendStep(sb, "Retraits après une mise à jour", continueOnError: true, "$null = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{0}\" -Action Register' -f (Join-Path $NtlikeRoot " + PowerShellLiteral.Quote(InstalledScript.RelativePath) + ")) -SuccessExitCodes @(0) -RetryExitCodes @() -TimeoutMinutes 5");
        }

        AppendComment(sb, "8. Nettoyage");
        if (model.CleanupAnswerFiles)
        {
            AppendStep(sb, "Suppression des copies du fichier de réponses", continueOnError: true, "$null = Remove-NtlikeAnswerFiles", always: true);
        }
        else if (model.WatchesLogonPassword)
        {
            AppendStep(sb, "Mot de passe de l'ouverture automatique", continueOnError: true, "Request-NtlikeLogonPasswordRemoval" + (model.CountedLogon is null ? " -Unknown" : string.Empty), always: true);
        }

        var cleanupBody = new StringBuilder();
        if (model.DeletePayload)
        {
            var keys = software.Where(s => s.HasFolder).Select(s => s.Key).ToList();
            if (keys.Count > 0)
            {
                cleanupBody.Append(Indent).Append(Indent).Append("if ($script:NtlikeAborted) {").Append(NewLine)
                    .Append(Indent).Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'Arrêt après un échec bloquant : les installateurs sont conservés pour diagnostic.' -Level Warning").Append(NewLine)
                    .Append(Indent).Append(Indent).Append('}').Append(NewLine)
                    .Append(Indent).Append(Indent).Append("else {").Append(NewLine)
                    .Append(Indent).Append(Indent).Append(Indent).Append("Remove-NtlikeSoftwarePayload -Keys ").Append(PowerShellLiteral.StringArray(keys)).Append(NewLine)
                    .Append(Indent).Append(Indent).Append('}').Append(NewLine);
            }

            // Secrets et scripts d'abord : sans avancement, plus rien ne les supprimerait après une coupure de courant.
            cleanupBody.Append(Indent).Append(Indent).Append("Remove-NtlikeSecrets").Append(NewLine);
            AppendPayloadRemoval(cleanupBody, scripts.Select(s => s.RelativePath), Indent + Indent);
            cleanupBody.Append(Indent).Append(Indent).Append("Clear-NtlikeProgress").Append(NewLine);
            AppendPayloadRemoval(cleanupBody, [WinPath.Combine(PayloadConventions.ScriptsFolder, PostSetupPaths.PostSetupScriptName)], Indent + Indent);
        }

        if (cleanupBody.Length > 0)
        {
            AppendMultilineStep(sb, "Suppression de la charge utile", continueOnError: true, cleanupBody.ToString(), always: true);
        }

        AppendComment(sb, "9. Redémarrage");
        AppendStep(sb, "Redémarrage", continueOnError: true, "Invoke-NtlikeRestart", always: true);
        sb.Append(Indent).Append("if (-not $script:NtlikeRestartPending) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Remove-NtlikeSecrets").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Write-NtlikeRemainingSecrets").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        sb.Append(Indent).Append("$script:NtlikeExitCode = Complete-NtlikeSession").Append(NewLine);
        AppendFatalHandler(sb);
        sb.Append("finally {").Append(NewLine);
        AppendComment(sb, "Un redémarrage intermédiaire garde les secrets des étapes restantes");
        sb.Append(Indent).Append("if ($owner -and (-not $script:NtlikeRestartPending)) { Remove-NtlikeSecrets }").Append(NewLine);
        sb.Append(Indent).Append("Exit-NtlikeMutex -Mutex $mutex").Append(NewLine);
        if (model.Report is not null)
        {
            AppendComment(sb, "Même après un échec ; le redémarrage final attend trente secondes");
            sb.Append(Indent).Append("if ($owner -and (-not $script:NtlikeRestartPending)) { Invoke-NtlikeReport -Trigger 'PostSetup' }").Append(NewLine);
        }

        sb.Append('}').Append(NewLine).Append(NewLine);
        sb.Append("exit $script:NtlikeExitCode").Append(NewLine);
        return sb.ToString();
    }

    internal static string FirstLogonScript(PostSetupModel model)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, model, "Post-installation NTLike, phase FirstLogon : exécuté une fois, à la première ouverture de session (droits du premier utilisateur), puis repris après chaque redémarrage intermédiaire.", "param([switch]$Resume, [switch]$NoWindow)");
        AppendConfiguration(sb, model, "FirstLogon", "FirstLogon", PostSetupPaths.FirstLogonMarkerOnTarget);
        var software = model.SoftwareFor(PostSetupPhase.FirstLogon).ToList();
        var scripts = model.ScriptsFor(PostSetupPhase.FirstLogon).ToList();
        AppendSoftwareTable(sb, software);
        AppendScriptTable(sb, scripts);
        AppendLibrary(sb);
        if (model.Commands.Count > 0)
        {
            sb.Append(LoadTemplate("Commands"));
        }

        AppendReportCall(sb, model);

        sb.Append("# ----- Exécution -----").Append(NewLine);
        sb.Append("$script:NtlikeExitCode = 3").Append(NewLine);
        AppendWithoutWindow(sb);
        sb.Append("Start-NtlikeSession -Name 'FirstLogon' -FallbackLogDirectories @((Join-Path $env:LOCALAPPDATA 'NTLike'), (Join-Path $env:TEMP 'NTLike'))").Append(NewLine);
        sb.Append("$mutex = $null").Append(NewLine);
        sb.Append("try {").Append(NewLine);
        AppendLock(sb, FirstLogonMutex, PostSetupPaths.FirstLogonScriptName);
        AppendResume(sb);
        sb.Append(Indent).Append("if (Test-Path -LiteralPath $script:NtlikeRunMarker -PathType Leaf) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'Phase FirstLogon déjà exécutée sur ce poste : rien à faire.'").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append("else {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("if (-not (Test-NtlikeElevated)) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message \"Exécution sans élévation : les installations pour la machine échoueront (le premier utilisateur n'est pas administrateur ou son jeton est filtré par l'UAC).\" -Level Warning").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append('}').Append(NewLine).Append(NewLine);

        var inner = new StringBuilder();
        inner.Append(Indent).Append(Indent).Append(ArmResume).Append(NewLine);
        AppendHandOver(inner);
        inner.Append(Indent).Append(Indent).Append(KeepAutoLogon).Append(NewLine);
        AppendComment(inner, "Attente de la phase SetupComplete, si elle n'est pas terminée", Indent + Indent);
        AppendStep(inner, "Attente de la fin de l'installation", continueOnError: true, "Wait-NtlikePostSetup", repeat: true, level: Indent + Indent);
        if (model.Commands.Count > 0)
        {
            AppendComment(inner, "Commandes de première session du preset", Indent + Indent);
            foreach (var command in model.Commands)
            {
                AppendStep(inner, command.DisplayName, continueOnError: true, "Invoke-NtlikeFirstLogonCommand -Number " + PowerShellLiteral.Int(command.Number), restart: RestartBehavior.WhenRequested, level: Indent + Indent);
            }
        }

        var networkSoftware = software.Where(s => s.NeedsNetwork).ToList();
        if (model.WaitForNetwork && networkSoftware.Count > 0)
        {
            AppendComment(inner, "Attente du réseau", Indent + Indent);
            AppendNetworkWait(inner, model, networkSoftware, Math.Min(model.NetworkTimeoutSeconds, 120), Indent + Indent);
        }

        AppendSoftwareSteps(inner, software, "Logiciels", Indent + Indent);
        AppendScriptSteps(inner, scripts, "Scripts personnalisés", Indent + Indent);
        if (model.DeletePayload)
        {
            var keys = software.Where(s => s.HasFolder).Select(s => s.Key).ToList();
            var body = new StringBuilder();
            body.Append(Indent).Append(Indent).Append(Indent).Append("if (Test-NtlikeElevated) {").Append(NewLine);
            if (keys.Count > 0)
            {
                body.Append(Indent).Append(Indent).Append(Indent).Append(Indent).Append("Remove-NtlikeSoftwarePayload -Keys ").Append(PowerShellLiteral.StringArray(keys)).Append(NewLine);
            }

            AppendPayloadRemoval(body, scripts.Select(s => s.RelativePath).Prepend(WinPath.Combine(PayloadConventions.ScriptsFolder, PostSetupPaths.LogonSecretsFolder)), Indent + Indent + Indent + Indent);
            body.Append(Indent).Append(Indent).Append(Indent).Append(Indent).Append("Clear-NtlikeProgress").Append(NewLine);
            AppendPayloadRemoval(body, [WinPath.Combine(PayloadConventions.ScriptsFolder, PostSetupPaths.FirstLogonScriptName)], Indent + Indent + Indent + Indent);
            body.Append(Indent).Append(Indent).Append(Indent).Append('}').Append(NewLine);
            body.Append(Indent).Append(Indent).Append(Indent).Append("else {").Append(NewLine);
            body.Append(Indent).Append(Indent).Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'Sans élévation, la charge utile de la phase FirstLogon reste sur le poste.' -Level Warning").Append(NewLine);
            body.Append(Indent).Append(Indent).Append(Indent).Append('}').Append(NewLine);
            AppendComment(inner, "Nettoyage", Indent + Indent);
            AppendMultilineStep(inner, "Suppression de la charge utile", continueOnError: true, body.ToString(), always: true, Indent + Indent);
        }

        sb.Append(inner);
        const string retry = "Échecs sans élévation : témoin non écrit, la valeur RunOnce relancera la phase à l'ouverture de session d'un administrateur.";
        sb.Append(Indent).Append(Indent).Append("if ($script:NtlikeRestartPending) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'La phase FirstLogon reprendra après le redémarrage.'").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("else {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("Complete-NtlikeFirstLogon -RetryMessage ").Append(PowerShellLiteral.Quote(retry)).Append(NewLine);
        sb.Append(Indent).Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        AppendComment(sb, "Pas de redémarrage final en dehors de SetupComplete");
        AppendStep(sb, "Redémarrage", continueOnError: true, "Invoke-NtlikeRestart", always: true);
        sb.Append(Indent).Append("$script:NtlikeExitCode = Complete-NtlikeSession").Append(NewLine);
        AppendFatalHandler(sb);
        sb.Append("finally {").Append(NewLine);
        sb.Append(Indent).Append("Exit-NtlikeMutex -Mutex $mutex").Append(NewLine);
        sb.Append(Indent).Append("if ($script:NtlikeFirstLogonDone) { Start-NtlikeDeferredTask }").Append(NewLine);
        AppendReportStart(sb, model);
        sb.Append('}').Append(NewLine).Append(NewLine);
        sb.Append("exit $script:NtlikeExitCode").Append(NewLine);
        return sb.ToString();
    }

    internal static string UserFirstLogonScript(PostSetupModel model)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, model, "Post-installation NTLike, phase EveryUserFirstLogon : exécuté par Active Setup, sans élévation, à la première ouverture de session de chaque utilisateur (avant le bureau), puis repris à l'ouverture suivante si sa session se ferme avant la fin.", "param([switch]$Resume, [switch]$NoWindow)");
        AppendConfiguration(sb, model, "User", "UserFirstLogon", @"%LOCALAPPDATA%\NTLike\UserFirstLogon-" + model.BuildStamp + ".done");
        var software = model.SoftwareFor(PostSetupPhase.EveryUserFirstLogon).ToList();
        var scripts = model.ScriptsFor(PostSetupPhase.EveryUserFirstLogon).ToList();
        AppendSoftwareTable(sb, software);
        AppendScriptTable(sb, scripts);
        AppendLibrary(sb);

        sb.Append("# ----- Exécution -----").Append(NewLine);
        sb.Append("$script:NtlikeExitCode = 3").Append(NewLine);
        AppendWithoutWindow(sb);
        sb.Append("Start-NtlikeSession -Name 'UserFirstLogon' -FallbackLogDirectories @((Join-Path $env:TEMP 'NTLike'))").Append(NewLine);
        sb.Append("$mutex = $null").Append(NewLine);
        sb.Append("try {").Append(NewLine);
        AppendLock(sb, "('NTLike-UserFirstLogon-' + $env:USERNAME)", PostSetupPaths.UserFirstLogonScriptName);
        AppendResume(sb);
        AppendComment(sb, "Avec un avancement, la session s'est fermée entre le témoin et la fin : il reste à finir, sans refaire d'étape");
        sb.Append(Indent).Append("if ((Test-Path -LiteralPath $script:NtlikeRunMarker -PathType Leaf) -and (-not $script:NtlikeResumeArmed)) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Clear-NtlikeProgress -Force").Append(NewLine);
        AppendLeave(sb, "Phase déjà exécutée pour cet utilisateur : rien à faire.");
        sb.Append(Indent).Append(ArmResume).Append(NewLine);

        var inner = new StringBuilder();
        const string level = Indent;
        if (model.NeedsPostSetup)
        {
            AppendComment(inner, "Attente de la phase système (courte : l'ouverture de session attend la fin du script)", level);
            AppendStep(inner, "Attente de la fin de l'installation", continueOnError: true, "Wait-NtlikePostSetup -TimeoutMinutes 5 -IdleMinutes 2", repeat: true, level: level);
        }

        AppendHookStage(inner, model.UserHooks, PostSetupHookStage.Early, "Extraits « début »", removeSecretFiles: false, level);
        var networkSoftware = software.Where(s => s.NeedsNetwork).ToList();
        if (model.WaitForNetwork && networkSoftware.Count > 0)
        {
            AppendComment(inner, "Attente du réseau (courte : l'ouverture de session attend la fin du script)", level);
            AppendNetworkWait(inner, model, networkSoftware, Math.Min(model.NetworkTimeoutSeconds, 60), level);
        }

        AppendHookStage(inner, model.UserHooks, PostSetupHookStage.BeforeSoftware, "Extraits « avant les logiciels »", removeSecretFiles: false, level);
        AppendSoftwareSteps(inner, software, "Logiciels", level);
        AppendScriptSteps(inner, scripts, "Scripts personnalisés", level);
        AppendHookStage(inner, model.UserHooks, PostSetupHookStage.AfterSoftware, "Extraits « après les logiciels »", removeSecretFiles: false, level);
        AppendHookStage(inner, model.UserHooks, PostSetupHookStage.Final, "Extraits « fin »", removeSecretFiles: false, level);
        sb.Append(inner);
        AppendComment(sb, "Avant l'effacement de l'avancement (Complete-NtlikeSession) : une coupure entre les deux ne refait rien");
        sb.Append(level).Append("Set-NtlikeRunMarker -Path $script:NtlikeRunMarker").Append(NewLine).Append(NewLine);
        AppendStep(sb, "Redémarrage", continueOnError: true, "Invoke-NtlikeRestart", always: true);
        sb.Append(Indent).Append("$script:NtlikeExitCode = Complete-NtlikeSession").Append(NewLine);
        AppendFatalHandler(sb);
        sb.Append("finally {").Append(NewLine);
        sb.Append(Indent).Append("Exit-NtlikeMutex -Mutex $mutex").Append(NewLine);
        sb.Append('}').Append(NewLine).Append(NewLine);
        AppendComment(sb, "Active Setup ignore le code de sortie ; il est conservé pour le journal.", string.Empty);
        sb.Append("exit $script:NtlikeExitCode").Append(NewLine);
        return sb.ToString();
    }

    internal static string DeferredScript(PostSetupModel model)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, model, $"Post-installation NTLike, éléments reportés : exécuté en SYSTEM par la tâche planifiée {PostSetupPaths.DeferredTaskFullName} jusqu'à la réussite ou la dernière tentative.");
        AppendConfiguration(sb, model, "Deferred", "Deferred", PostSetupPaths.FirstLogonMarkerOnTarget);
        var software = model.Software.Where(s => s.Deferrable).ToList();
        AppendSoftwareTable(sb, software);
        sb.Append("$script:NtlikeDeferredOrder = ").Append(PowerShellLiteral.StringArray(software.Select(s => s.Key))).Append(NewLine).Append(NewLine);
        AppendLibrary(sb);
        AppendReportCall(sb, model);

        sb.Append("# ----- Exécution -----").Append(NewLine);
        sb.Append("$script:NtlikeExitCode = 3").Append(NewLine);
        sb.Append("Start-NtlikeSession -Name 'Deferred' -FallbackLogDirectories @((Join-Path $env:SystemRoot 'Logs\\NTLike'), (Join-Path $env:TEMP 'NTLike'))").Append(NewLine);
        sb.Append("$mutex = $null").Append(NewLine);
        sb.Append("try {").Append(NewLine);
        AppendLock(sb, "'NTLike-Deferred'", PostSetupPaths.DeferredScriptName);
        sb.Append(Indent).Append("if ((Test-NtlikeMutexInUse -Name ").Append(PowerShellLiteral.Quote(PostSetupMutex))
            .Append(") -or (Test-NtlikeResumePending -Name 'PostSetup') -or (Test-NtlikeFinalRestartPending)) {").Append(NewLine);
        AppendLeave(sb, "La phase SetupComplete n'est pas terminée : les éléments reportés attendent la prochaine exécution.");
        sb.Append(Indent).Append("$script:NtlikeDeferredState = Get-NtlikeDeferredState").Append(NewLine);
        sb.Append(Indent).Append("$script:NtlikeDeferredState.Attempts = [int]$script:NtlikeDeferredState.Attempts + 1").Append(NewLine);
        sb.Append(Indent).Append("$script:NtlikeDeferredLastAttempt = ($script:NtlikeDeferredState.Attempts -ge $script:NtlikeDeferredMaxAttempts)").Append(NewLine);
        sb.Append(Indent).Append("Save-NtlikeDeferredState -State $script:NtlikeDeferredState").Append(NewLine);
        sb.Append(Indent).Append("Write-NtlikeLog -Message ('Tentative {0} sur {1}.' -f $script:NtlikeDeferredState.Attempts, $script:NtlikeDeferredMaxAttempts)").Append(NewLine);
        sb.Append(Indent).Append("$pending = @($script:NtlikeDeferredState.Items | Where-Object { $_.Status -eq 'Pending' } | ForEach-Object { $_.Key })").Append(NewLine);
        if (software.Count > 0)
        {
            var hosts = NetworkHosts(model, software);
            sb.Append(Indent).Append("if ($pending.Count -gt 0) {").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("Invoke-NtlikeStep -Name 'Attente du réseau' -ScriptBlock { $script:NtlikeNetworkAvailable = Wait-NtlikeNetwork -TimeoutSeconds ")
                .Append(PowerShellLiteral.Int(Math.Min(Math.Max(model.NetworkTimeoutSeconds, 0), 120)));
            if (hosts.Count > 0)
            {
                sb.Append(" -HostName ").Append(PowerShellLiteral.StringArray(hosts));
            }

            sb.Append(" }").Append(NewLine);
            sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
            sb.Append(Indent).Append("foreach ($key in $script:NtlikeDeferredOrder) {").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("if ($pending -notcontains $key) { continue }").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("$script:NtlikeDeferredItem = $script:NtlikeSoftware[$key]").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("$index = $script:NtlikeSteps.Count").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("Invoke-NtlikeStep -Name ('Logiciel reporté : ' + $script:NtlikeDeferredItem.Name) -ScriptBlock { Install-NtlikeSoftware -Item $script:NtlikeDeferredItem }").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("$last = $script:NtlikeSteps[$index]").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("foreach ($entry in @($script:NtlikeDeferredState.Items | Where-Object { $_.Key -eq $key })) {").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append(Indent).Append("if (@('Succeeded', 'Skipped') -contains $last.Status) { $entry.Status = 'Done' }").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append(Indent).Append("elseif ($last.Status -eq 'Failed') { $entry.Status = 'Failed'; $entry.Reason = [string]$last.Message }").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append(Indent).Append("else { $entry.Reason = [string]$last.Message }").Append(NewLine);
            sb.Append(Indent).Append(Indent).Append('}').Append(NewLine).Append(NewLine);
            sb.Append(Indent).Append(Indent).Append("Save-NtlikeDeferredState -State $script:NtlikeDeferredState").Append(NewLine);
            sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        }

        sb.Append(Indent).Append("if ($script:NtlikeDeferredState.Cleanup -eq 'Pending') {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Invoke-NtlikeStep -Name 'Suppression des copies du fichier de réponses' -ScriptBlock {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("if (Remove-NtlikeAnswerFiles) { $script:NtlikeDeferredState.Cleanup = 'Done' }").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Save-NtlikeDeferredState -State $script:NtlikeDeferredState").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);

        sb.Append(Indent).Append("$remaining = @($script:NtlikeDeferredState.Items | Where-Object { $_.Status -eq 'Pending' })").Append(NewLine);
        sb.Append(Indent).Append("if ($script:NtlikeDeferredLastAttempt) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("foreach ($entry in $remaining) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("$entry.Status = 'Failed'").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message ('Abandon après la dernière tentative : {0} ({1})' -f $entry.Key, $entry.Reason) -Level Error").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("$remaining = @()").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Save-NtlikeDeferredState -State $script:NtlikeDeferredState").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        var keys = software.Where(s => s.HasFolder).Select(s => s.Key).ToList();
        if (keys.Count > 0)
        {
            AppendComment(sb, "Installateurs téléchargés des éléments terminés (ceux encore reportés sont conservés)");
            sb.Append(Indent).Append("if ($script:NtlikeDeletePayload) { Remove-NtlikeSoftwarePayload -Keys ").Append(PowerShellLiteral.StringArray(keys)).Append(" }").Append(NewLine).Append(NewLine);
        }

        AppendComment(sb, "La tâche reste enregistrée tant que la suppression des fichiers de réponses attend la première ouverture de session");
        sb.Append(Indent).Append("if ($script:NtlikeDeferredState.Cleanup -eq 'Pending') {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'Tâche planifiée conservée : les copies du fichier de réponses seront supprimées après la première ouverture de session.'").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append("elseif (Test-NtlikeLogonPasswordPending) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Write-NtlikeLog -Message 'Tâche planifiée conservée : le mot de passe de l''ouverture automatique sera supprimé après la dernière.'").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine);
        sb.Append(Indent).Append("elseif ($remaining.Count -eq 0) {").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("$script:NtlikeDeferredState.LogonPassword = 'None'").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Save-NtlikeDeferredState -State $script:NtlikeDeferredState").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Remove-NtlikeSecrets").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Write-NtlikeRemainingSecrets").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("Unregister-NtlikeDeferredTask").Append(NewLine);
        sb.Append(Indent).Append(Indent).Append("if ($script:NtlikeDeletePayload) { Remove-NtlikePayloadFiles -Paths ")
            .Append(PowerShellLiteral.StringArray([WinPath.Combine(PayloadConventions.ScriptsFolder, PostSetupPaths.DeferredScriptName)]))
            .Append(" }").Append(NewLine);
        sb.Append(Indent).Append('}').Append(NewLine).Append(NewLine);
        AppendStep(sb, "Redémarrage", continueOnError: true, "Invoke-NtlikeRestart", always: true);
        sb.Append(Indent).Append("$script:NtlikeExitCode = Complete-NtlikeSession").Append(NewLine);
        AppendFatalHandler(sb);
        sb.Append("finally {").Append(NewLine);
        sb.Append(Indent).Append("Exit-NtlikeMutex -Mutex $mutex").Append(NewLine);
        AppendReportStart(sb, model);
        sb.Append('}').Append(NewLine).Append(NewLine);
        sb.Append("exit $script:NtlikeExitCode").Append(NewLine);
        return sb.ToString();
    }

    internal static string HookFile(PostSetupModel model, PlannedHook hook, bool user)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(GeneratedHeader.Value).Append(NewLine);
        sb.Append("# ").Append(PowerShellLiteral.SingleLine(hook.DisplayName)).Append(" (preset ").Append(PowerShellLiteral.SingleLine(model.PresetName, 100)).Append(").").Append(NewLine);
        sb.Append(user
            ? "# Extrait sensible exécuté pour chaque utilisateur : ce fichier reste sur le poste ; sa sortie et ses erreurs ne sont pas journalisées."
            : "# Extrait sensible : exécuté puis supprimé par PostSetup.ps1 ; sa sortie et ses erreurs ne sont pas journalisées.")
            .Append(NewLine);
        sb.Append(hook.Code).Append(NewLine);
        return sb.ToString();
    }

    private static PostSetupGeneratedFile Script(string fileName, string content, string description) =>
        new(PostSetupPaths.ScriptInImage(fileName), content, TextFileEncoding.Utf8Bom, Sensitive: false, description);

    private static void AppendHeader(StringBuilder sb, PostSetupModel model, string synopsis, string? parameters = null)
    {
        sb.Append(PowerShellLiteral.Requirement).Append(NewLine);
        sb.Append("# ").Append(GeneratedHeader.Value).Append(NewLine);
        sb.Append("# ").Append(PowerShellLiteral.SingleLine(synopsis, 300)).Append(NewLine);
        sb.Append("# Preset : ").Append(PowerShellLiteral.SingleLine(model.PresetName, 100));
        if (!model.Software.Exists(s => s.Standalone))
        {
            sb.Append(" ; génération ").Append(model.BuildStamp).Append(" (UTC)");
        }

        sb.Append('.').Append(NewLine);
        sb.Append("# Windows PowerShell 4.0 et suivants ; fichier UTF-8 avec BOM.").Append(NewLine).Append(NewLine);
        if (parameters is not null)
        {
            sb.Append(parameters).Append(NewLine).Append(NewLine);
        }

        sb.Append("$ErrorActionPreference = 'Stop'").Append(NewLine);
        sb.Append("$ProgressPreference = 'SilentlyContinue'").Append(NewLine).Append(NewLine);
    }

    private static void AppendConfiguration(StringBuilder sb, PostSetupModel model, string context, string scriptName, string marker, string root = PayloadConventions.RootPowerShellExpression)
    {
        sb.Append("# ----- Configuration générée -----").Append(NewLine);
        sb.Append("$NtlikeRoot = ").Append(root).Append(NewLine);
        if (context == "User")
        {
            sb.Append("$NtlikeLogDir = (Join-Path $env:LOCALAPPDATA 'NTLike')").Append(NewLine);
        }
        else
        {
            sb.Append("$NtlikeLogDir = [Environment]::ExpandEnvironmentVariables(").Append(PowerShellLiteral.Quote(model.LogDirectory)).Append(')').Append(NewLine);
        }

        sb.Append("$script:NtlikeContext = ").Append(PowerShellLiteral.Quote(context)).Append(NewLine);
        sb.Append("$script:NtlikeScriptName = ").Append(PowerShellLiteral.Quote(scriptName)).Append(NewLine);
        sb.Append("$script:NtlikePresetName = ").Append(PowerShellLiteral.Quote(PowerShellLiteral.SingleLine(model.PresetName, 100))).Append(NewLine);
        sb.Append("$script:NtlikeBuildStamp = ").Append(PowerShellLiteral.Quote(model.BuildStamp)).Append(NewLine);
        sb.Append("$script:NtlikeLaunch = ").Append(PowerShellLiteral.Quote(model.Launch.ToString())).Append(NewLine);
        sb.Append("$script:NtlikeSecretScripts = ").Append(PowerShellLiteral.StringArray(model.Scripts.Where(s => s.Sensitive).Select(s => s.RelativePath))).Append(NewLine);
        sb.Append("$script:NtlikeRebootWhenDone = ").Append(PowerShellLiteral.Bool(context == "System" && model.RebootWhenDone)).Append(NewLine);
        sb.Append("$script:NtlikeMaximumRestarts = ").Append(PowerShellLiteral.Int(model.MaximumRestarts)).Append(NewLine);
        sb.Append("$script:NtlikeDeletePayload = ").Append(PowerShellLiteral.Bool(model.DeletePayload)).Append(NewLine);
        sb.Append("$script:NtlikeWingetUseClientModule = ").Append(PowerShellLiteral.Bool(model.WingetUseClientModule)).Append(NewLine);
        sb.Append("$script:NtlikeChocolateyBootstrapUrl = ").Append(PowerShellLiteral.Quote(model.ChocolateyBootstrapUrl)).Append(NewLine);
        sb.Append("$script:NtlikeDeferredMaxAttempts = ").Append(PowerShellLiteral.Int(PostSetupPlanner.DeferredMaxAttempts)).Append(NewLine);
        sb.Append("$script:NtlikeFirstLogonGraceHours = ").Append(PowerShellLiteral.Int(PostSetupPlanner.AnswerFileCleanupGraceHours)).Append(NewLine);
        if (context is "System" or "FirstLogon")
        {
            sb.Append("$script:NtlikeAutoLogonUser = ").Append(PowerShellLiteral.Quote(model.AutoLogon?.User)).Append(NewLine);
            sb.Append("$script:NtlikeAutoLogonCount = ").Append(PowerShellLiteral.Int(model.AutoLogon?.Count ?? 0)).Append(NewLine);
        }

        sb.Append("$script:NtlikeRunMarker = [Environment]::ExpandEnvironmentVariables(").Append(PowerShellLiteral.Quote(marker)).Append(')').Append(NewLine);
        sb.Append("$script:NtlikeFirstLogonMarker = [Environment]::ExpandEnvironmentVariables(").Append(PowerShellLiteral.Quote(PostSetupPaths.FirstLogonMarkerOnTarget)).Append(')').Append(NewLine).Append(NewLine);
    }

    private static void AppendSoftwareTable(StringBuilder sb, IReadOnlyCollection<PlannedSoftware> software)
    {
        sb.Append("# ----- Logiciels -----").Append(NewLine);
        sb.Append("$script:NtlikeSoftware = @{}").Append(NewLine);
        foreach (var s in software)
        {
            var item = s.Item;
            var arguments = string.IsNullOrWhiteSpace(item.Arguments) ? null : item.Arguments.Trim();
            var isPackage = item.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey;
            sb.Append("$script:NtlikeSoftware[").Append(PowerShellLiteral.Quote(s.Key)).Append("] = @{").Append(NewLine);
            AppendEntry(sb, "Key", PowerShellLiteral.Quote(s.Key));
            AppendEntry(sb, "Name", PowerShellLiteral.Quote(s.DisplayName));
            AppendEntry(sb, "Kind", PowerShellLiteral.Quote(item.Kind.ToString()));
            AppendEntry(sb, "Folder", PowerShellLiteral.Quote(s.Folder));
            AppendEntry(sb, "File", PowerShellLiteral.Quote(s.FileName));
            AppendEntry(sb, "Url", PowerShellLiteral.Quote(s.Url));
            AppendEntry(sb, "DisplayUrl", PowerShellLiteral.Quote(s.DisplayUrl));
            AppendEntry(sb, "Arguments", PowerShellLiteral.Quote(arguments));
            AppendEntry(sb, "PackageId", PowerShellLiteral.Quote(isPackage ? item.PackageId?.Trim() : null));
            AppendEntry(sb, "Version", PowerShellLiteral.Quote(isPackage && !string.IsNullOrWhiteSpace(item.Version) ? item.Version.Trim() : null));
            AppendEntry(sb, "SuccessExitCodes", PowerShellLiteral.IntArray(s.SuccessExitCodes));
            AppendEntry(sb, "TimeoutMinutes", PowerShellLiteral.Int(Math.Max(0, item.TimeoutMinutes)));
            AppendEntry(sb, "Sha256", PowerShellLiteral.Quote(s.Sha256));
            AppendEntry(sb, "NeedsNetwork", PowerShellLiteral.Bool(s.NeedsNetwork));
            AppendEntry(sb, "Deferrable", PowerShellLiteral.Bool(s.Deferrable));
            AppendEntry(sb, "Embedded", PowerShellLiteral.Bool(s.Download is not null));
            AppendEntry(sb, "RegistryView", PowerShellLiteral.Int(item.RegistryView == RegistryBitness.Bits32 ? 32 : 64));
            AppendExecution(sb, s.Execution);
            AppendEntry(sb, "Detection", Detection(s.Detection));
            sb.Append('}').Append(NewLine);
        }

        sb.Append(NewLine);
    }

    private static void AppendScriptTable(StringBuilder sb, IReadOnlyCollection<PlannedScript> scripts)
    {
        sb.Append("# ----- Scripts personnalisés -----").Append(NewLine);
        sb.Append("$script:NtlikeScripts = @{}").Append(NewLine);
        foreach (var s in scripts)
        {
            var item = s.Item;
            sb.Append("$script:NtlikeScripts[").Append(PowerShellLiteral.Quote(s.Key)).Append("] = @{").Append(NewLine);
            AppendEntry(sb, "Key", PowerShellLiteral.Quote(s.Key));
            AppendEntry(sb, "Name", PowerShellLiteral.Quote(s.DisplayName));
            AppendEntry(sb, "Kind", PowerShellLiteral.Quote(item.Kind.ToString()));
            AppendEntry(sb, "File", PowerShellLiteral.Quote(s.RelativePath));
            AppendEntry(sb, "Arguments", PowerShellLiteral.Quote(string.IsNullOrWhiteSpace(item.Arguments) ? null : item.Arguments.Trim()));
            AppendEntry(sb, "TimeoutMinutes", PowerShellLiteral.Int(Math.Max(0, item.TimeoutMinutes)));
            AppendEntry(sb, "RemoveAfterRun", PowerShellLiteral.Bool(s.RemoveAfterRun));
            AppendEntry(sb, "RegistryView", PowerShellLiteral.Int(item.RegistryView == RegistryBitness.Bits32 ? 32 : 64));
            AppendExecution(sb, s.Execution);
            sb.Append('}').Append(NewLine);
        }

        sb.Append(NewLine);
    }

    /// <summary>Entrées communes aux tables des logiciels et des scripts.</summary>
    private static void AppendExecution(StringBuilder sb, PlannedExecution execution)
    {
        AppendEntry(sb, "WorkingDirectory", PowerShellLiteral.Quote(execution.WorkingDirectory));
        AppendEntry(sb, "SecretFile", PowerShellLiteral.Quote(execution.SecretFile));
        AppendEntry(sb, "Conditions", Conditions(execution.Conditions));
    }

    internal static string Conditions(DeploymentConditions? conditions)
    {
        if (conditions is null)
        {
            return "$null";
        }

        var entries = new List<string>();
        void Texts(string name, IEnumerable<string>? values)
        {
            var kept = (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => PowerShellLiteral.SingleLine(v, 200)).ToList();
            if (kept.Count > 0)
            {
                entries.Add(name + " = " + PowerShellLiteral.StringArray(kept));
            }
        }

        Texts("Architectures", (conditions.Architectures ?? []).Where(a => a != ImageArchitecture.Unknown).Distinct().Select(ArchitectureName));
        Texts("Editions", conditions.Editions);
        if (conditions.MinimumBuild is { } minimum)
        {
            entries.Add("MinimumBuild = " + PowerShellLiteral.Int(minimum));
        }

        if (conditions.MaximumBuild is { } maximum)
        {
            entries.Add("MaximumBuild = " + PowerShellLiteral.Int(maximum));
        }

        Texts("Manufacturers", conditions.Manufacturers);
        Texts("Models", conditions.Models);
        Texts("ComputerKinds", (conditions.ComputerKinds ?? []).Distinct().Select(k => k.ToString()));
        Texts("ComputerNames", conditions.ComputerNames);
        return entries.Count == 0 ? "$null" : "@{ " + string.Join("; ", entries) + " }";
    }

    private static string ArchitectureName(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Arm64 => "arm64",
        _ => "x64",
    };

    internal static string Detection(SoftwareDetection? detection)
    {
        if (detection is null)
        {
            return "$null";
        }

        var entries = new List<string> { "Kind = " + PowerShellLiteral.Quote(detection.Kind.ToString()) };
        void Text(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                entries.Add(name + " = " + PowerShellLiteral.Quote(PowerShellLiteral.SingleLine(value.Trim(), 1000)));
            }
        }

        switch (detection.Kind)
        {
            case DetectionKind.Msi:
                Text("ProductCode", PostSetupAnalyzer.NormalizeProductCode(detection.ProductCode));
                break;
            case DetectionKind.File:
                Text("Path", detection.Path);
                break;
            case DetectionKind.Registry:
                Text("Key", detection.RegistryKey);
                entries.Add("View = " + PowerShellLiteral.Int(detection.RegistryView == RegistryBitness.Bits32 ? 32 : 64));
                if (detection.ValueName is not null)
                {
                    entries.Add("Name = " + PowerShellLiteral.Quote(PowerShellLiteral.SingleLine(detection.ValueName, 1000)));
                }

                if (detection.ValueData is not null)
                {
                    entries.Add("Data = " + PowerShellLiteral.Quote(PowerShellLiteral.SingleLine(detection.ValueData, 1000)));
                }

                break;
            default:
                return "@{ Kind = 'Script'; Script = " + PowerShellLiteral.Code(PowerShellLiteral.NormalizeNewLines(detection.Script ?? string.Empty)) + " }";
        }

        Text("MinimumVersion", detection.MinimumVersion);
        return "@{ " + string.Join("; ", entries) + " }";
    }

    private static void AppendEntry(StringBuilder sb, string name, string value) =>
        sb.Append(Indent).Append(name).Append(" = ").Append(value).Append(NewLine);

    private static void AppendReportStart(StringBuilder sb, PostSetupModel model)
    {
        if (model.Report is not null)
        {
            sb.Append(Indent).Append("Start-NtlikeReportTask").Append(NewLine);
        }
    }

    /// <summary>Fonctions qui lancent le rapport de l'ordinateur ; sans rapport, les scripts restent les mêmes.</summary>
    private static void AppendReportCall(StringBuilder sb, PostSetupModel model)
    {
        if (model.Report is not null)
        {
            sb.Append(ComputerReportScript.Call);
        }
    }

    private static void AppendLibrary(StringBuilder sb)
    {
        sb.Append("# ----- Bibliothèque NTLike -----").Append(NewLine);
        sb.Append(Library.Value);
        if (!Library.Value.EndsWith(NewLine, StringComparison.Ordinal))
        {
            sb.Append(NewLine);
        }

        sb.Append(NewLine);
    }

    private static void AppendSoftwareSteps(StringBuilder sb, IReadOnlyCollection<PlannedSoftware> software, string title, string level = Indent)
    {
        if (software.Count == 0)
        {
            return;
        }

        AppendComment(sb, title, level);
        foreach (var s in software)
        {
            AppendStep(
                sb,
                $"Logiciel {Number(s.Key)} : {s.DisplayName}",
                s.Item.ContinueOnError,
                "Install-NtlikeSoftware -Item $script:NtlikeSoftware[" + PowerShellLiteral.Quote(s.Key) + "]",
                restart: s.Execution.RestartAfter,
                item: s.Detection is null ? null : "$script:NtlikeSoftware[" + PowerShellLiteral.Quote(s.Key) + "]",
                level: level);
        }
    }

    private static void AppendScriptSteps(StringBuilder sb, IReadOnlyCollection<PlannedScript> scripts, string title, string level = Indent)
    {
        if (scripts.Count == 0)
        {
            return;
        }

        AppendComment(sb, title, level);
        foreach (var s in scripts)
        {
            AppendStep(
                sb,
                $"Script {Number(s.Key)} : {s.DisplayName}",
                s.Item.ContinueOnError,
                "Invoke-NtlikeScriptItem -Item $script:NtlikeScripts[" + PowerShellLiteral.Quote(s.Key) + "]",
                sensitive: s.Sensitive,
                restart: s.Execution.RestartAfter,
                level: level);
        }
    }

    private static void AppendHookStage(StringBuilder sb, IReadOnlyList<PlannedHook> hooks, PostSetupHookStage stage, string title, bool removeSecretFiles, string level = Indent)
    {
        var selected = hooks.Where(h => h.Hook.Stage == stage).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        AppendComment(sb, title, level);
        foreach (var hook in selected)
        {
            sb.Append(level).Append("Invoke-NtlikeStep -Name ").Append(PowerShellLiteral.Quote(hook.DisplayName))
                .Append(" -ContinueOnError ").Append(PowerShellLiteral.Bool(hook.Hook.ContinueOnError)).Append(" -Replay");
            if (hook.Hook.RestartAfter != RestartBehavior.AtEnd)
            {
                sb.Append(" -RestartAfter ").Append(hook.Hook.RestartAfter);
            }

            if (hook.RelativeFile is not null)
            {
                sb.Append(" -Sensitive");
                if (removeSecretFiles)
                {
                    sb.Append(" -RemoveScriptFile");
                }

                sb.Append(" -ScriptFile (Join-Path $NtlikeRoot ").Append(PowerShellLiteral.Quote(hook.RelativeFile)).Append(')').Append(NewLine);
            }
            else
            {
                sb.Append(" -ScriptText ").Append(PowerShellLiteral.Code(hook.Code)).Append(NewLine);
            }
        }
    }

    private static void AppendNetworkWait(StringBuilder sb, PostSetupModel model, IReadOnlyCollection<PlannedSoftware> networkSoftware, int timeoutSeconds, string level = Indent)
    {
        var hosts = NetworkHosts(model, networkSoftware);
        var body = "$script:NtlikeNetworkAvailable = Wait-NtlikeNetwork -TimeoutSeconds " + PowerShellLiteral.Int(Math.Max(0, timeoutSeconds))
            + (hosts.Count > 0 ? " -HostName " + PowerShellLiteral.StringArray(hosts) : string.Empty);
        AppendStep(sb, "Attente du réseau", continueOnError: true, body, repeat: true, level: level);
    }

    private static List<string> NetworkHosts(PostSetupModel model, IEnumerable<PlannedSoftware> software)
    {
        var hosts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in software)
        {
            if (s.Url is not null && Uri.TryCreate(s.Url, UriKind.Absolute, out var uri))
            {
                hosts.Add(uri.IdnHost);
            }

            if (s.Item.Kind == SoftwareKind.Winget)
            {
                hosts.Add(WingetSourceHost);
            }

            if (s.Item.Kind == SoftwareKind.Chocolatey && Uri.TryCreate(model.ChocolateyBootstrapUrl, UriKind.Absolute, out var choco))
            {
                hosts.Add(choco.IdnHost);
            }
        }

        return hosts.ToList();
    }

    private static void AppendPayloadRemoval(StringBuilder sb, IEnumerable<string> relativePaths, string level)
    {
        var paths = relativePaths.ToList();
        if (paths.Count > 0)
        {
            sb.Append(level).Append("Remove-NtlikePayloadFiles -Paths ").Append(PowerShellLiteral.StringArray(paths)).Append(NewLine);
        }
    }

    /// <summary>Reprend l'avancement enregistré avant un redémarrage intermédiaire ; rien à reprendre : le script s'arrête.</summary>
    private static void AppendResume(StringBuilder sb)
    {
        sb.Append(Indent).Append("if (-not (Restore-NtlikeProgress -Resume:$Resume)) {").Append(NewLine);
        AppendLeave(sb);
    }

    /// <summary>Prend le verrou du script. Une autre instance le tient : elle fait déjà le travail, celle-ci quitte sans rien toucher.</summary>
    private static void AppendLock(StringBuilder sb, string nameExpression, string script, string level = Indent, string? detail = null)
    {
        sb.Append(level).Append("$mutex = Enter-NtlikeMutex -Name ").Append(nameExpression).Append(NewLine);
        sb.Append(level).Append("if ($mutex -is [bool]) {").Append(NewLine);
        AppendLeave(sb, $"{script} est déjà en cours : rien à faire.", level, detail);
    }

    /// <summary>Corps et fin d'un bloc <c>if</c> qui quitte le script sans rien faire.</summary>
    private static void AppendLeave(StringBuilder sb, string? message = null, string level = Indent, string? detail = null)
    {
        if (message is not null)
        {
            var text = PowerShellLiteral.Quote(message);
            sb.Append(level).Append(Indent).Append("Write-NtlikeLog -Message ").Append(detail is null ? text : $"({text} + {detail})").Append(NewLine);
        }

        sb.Append(level).Append(Indent).Append("Suspend-NtlikeTranscript").Append(NewLine);
        sb.Append(level).Append(Indent).Append("return").Append(NewLine);
        sb.Append(level).Append('}').Append(NewLine).Append(NewLine);
    }

    /// <summary>
    /// Reprise lancée dans la session par la tâche planifiée ou par la valeur Run du compte : le travail passe à un processus sans fenêtre.
    /// Le premier lancement n'est pas concerné : tant que la reprise n'est pas armée, une coupure entre les deux processus perdrait la phase,
    /// et Active Setup doit attendre la fin de son script avant d'ouvrir le bureau.
    /// </summary>
    private static void AppendWithoutWindow(StringBuilder sb) =>
        sb.Append("if ($Resume -and (-not $NoWindow) -and (Start-NtlikeWithoutWindow -Path $PSCommandPath -Arguments '-Resume')) { exit 0 }").Append(NewLine);

    /// <summary>
    /// Premier passage de FirstLogon.ps1 : la phase est confiée à sa tâche de reprise ou, sans elle (utilisateur standard, tâche refusée),
    /// à un processus sans fenêtre, et Windows peut lancer aussitôt les autres commandes de la première session. Si Windows refuse
    /// aussi ce processus, la phase continue dans ce script.
    /// </summary>
    private static void AppendHandOver(StringBuilder sb)
    {
        const string level = Indent + Indent;
        const string inner = level + Indent;
        sb.Append(level).Append("if ((-not $Resume) -and $mutex -and $script:NtlikeResumeArmed) {").Append(NewLine);
        sb.Append(inner).Append("Exit-NtlikeMutex -Mutex $mutex").Append(NewLine);
        sb.Append(inner).Append("$mutex = $null").Append(NewLine);
        sb.Append(inner).Append("if ((Test-NtlikeElevated) -and (Start-NtlikeResumeTask)) {").Append(NewLine);
        AppendLeave(sb, "La tâche planifiée exécute la suite.", inner);
        sb.Append(inner).Append("if (Start-NtlikeWithoutWindow -Path $PSCommandPath -Arguments '-Resume') {").Append(NewLine);
        AppendLeave(sb, "La suite s'exécute sans fenêtre.", inner);
        AppendLock(sb, FirstLogonMutex, PostSetupPaths.FirstLogonScriptName, inner);
        sb.Append(level).Append('}').Append(NewLine).Append(NewLine);
    }

    private static void AppendStep(
        StringBuilder sb,
        string name,
        bool continueOnError,
        string body,
        bool always = false,
        bool sensitive = false,
        bool repeat = false,
        RestartBehavior restart = RestartBehavior.AtEnd,
        string? item = null,
        string level = Indent)
    {
        sb.Append(level).Append("Invoke-NtlikeStep -Name ").Append(PowerShellLiteral.Quote(name))
            .Append(" -ContinueOnError ").Append(PowerShellLiteral.Bool(continueOnError));
        if (always)
        {
            sb.Append(" -Always");
        }

        if (sensitive)
        {
            sb.Append(" -Sensitive");
        }

        if (repeat)
        {
            sb.Append(" -Repeat");
        }

        if (restart != RestartBehavior.AtEnd)
        {
            sb.Append(" -RestartAfter ").Append(PowerShellLiteral.Quote(restart.ToString()));
        }

        if (item is not null)
        {
            sb.Append(" -Item ").Append(item);
        }

        sb.Append(" -ScriptBlock { ").Append(body).Append(" }").Append(NewLine);
    }

    private static void AppendMultilineStep(StringBuilder sb, string name, bool continueOnError, string body, bool always, string level = Indent)
    {
        sb.Append(level).Append("Invoke-NtlikeStep -Name ").Append(PowerShellLiteral.Quote(name))
            .Append(" -ContinueOnError ").Append(PowerShellLiteral.Bool(continueOnError));
        if (always)
        {
            sb.Append(" -Always");
        }

        sb.Append(" -ScriptBlock {").Append(NewLine).Append(body).Append(level).Append('}').Append(NewLine);
    }

    private static void AppendComment(StringBuilder sb, string text, string level = Indent) =>
        sb.Append(level).Append("# ").Append(PowerShellLiteral.SingleLine(text)).Append(NewLine);

    private static void AppendFatalHandler(StringBuilder sb)
    {
        sb.Append('}').Append(NewLine);
        sb.Append("catch {").Append(NewLine);
        sb.Append(Indent).Append("Write-NtlikeLog -Message ('Erreur inattendue : {0}' -f $_.Exception.Message) -Level Error").Append(NewLine);
        sb.Append(Indent).Append("try { $script:NtlikeExitCode = Complete-NtlikeSession -Fatal } catch { $script:NtlikeExitCode = 3 }").Append(NewLine);
        sb.Append('}').Append(NewLine);
    }

    private static string Number(string key)
    {
        var dash = key.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 ? key[..dash] : key;
    }

    private static string LoadLibrary() =>
        string.Concat(new[] { "Common", "Window", "Launch", "Restart", "Conditions", "Software", "Maintenance" }.Select(LoadTemplate));

    private static string LoadTemplate(string name) =>
        PowerShellLiteral.NormalizeNewLines(EmbeddedTemplates.ReadText($"PostSetup/{name}.ps1").TrimStart('\uFEFF')).TrimEnd('\r', '\n') + NewLine + NewLine;
}
