using System.Text;

namespace Ntlike.Core.PostSetup;

/// <summary>Nettoyage des postes déployés à partir d'une image capturée (kit de capture FOG).</summary>
internal static partial class PostSetupScriptGenerator
{
    /// <summary>Code de sortie de <see cref="CloneScript"/> : une ouverture de session est encore attendue.</summary>
    internal const int CloneWaitingExitCode = 10;

    /// <summary>
    /// Script des clones : la post-installation a été exécutée puis supprimée sur la machine de référence. Il masque les mots de passe du
    /// fichier de réponses dès la fin de l'installation, supprime ses copies après la première ouverture de session et le mot de passe de
    /// l'ouverture automatique après la dernière, puis journalise ce qui reste. Mêmes fonctions que Deferred.ps1.
    /// </summary>
    /// <param name="presetName">Nom du preset.</param>
    /// <param name="timestamp">Heure de la construction.</param>
    /// <param name="logDirectory">Dossier des journaux du preset.</param>
    /// <param name="cleanupAnswerFiles">Supprimer les copies du fichier de réponses ; sinon, seul le mot de passe de l'ouverture automatique part.</param>
    internal static string CloneScript(string presetName, DateTimeOffset timestamp, string? logDirectory, bool cleanupAnswerFiles)
    {
        var model = new PostSetupModel
        {
            PresetName = presetName,
            Timestamp = timestamp,
            LogDirectory = PostSetupAnalyzer.NormalizeLogDirectory(logDirectory) ?? PostSetupPaths.DefaultLogDirectory,
            CleanupAnswerFiles = cleanupAnswerFiles,
        };
        var sb = new StringBuilder();
        AppendHeader(sb, model, "Poste déployé à partir d'une image capturée : efface les mots de passe du fichier de réponses, puis ses copies (SYSTEM).", "param([string]$Trigger = 'SetupComplete')");
        AppendConfiguration(sb, model, "Deferred", "CloneSetup", PostSetupPaths.FirstLogonMarkerOnTarget);
        AppendLibrary(sb);
        void Line(string text = "", int level = 0) => sb.Append(string.Concat(Enumerable.Repeat(Indent, level))).Append(text).Append(NewLine);

        Line("# ----- Exécution -----");
        Line("# L'état et le témoin de la machine de référence sont dans l'image : ils ne disent rien de ce poste.");
        Line("function Get-NtlikeStatePath { return ($PSCommandPath + '.json') }");
        Line("function Get-NtlikeSecretTracePath { return ($PSCommandPath + '.traces') }");
        Line("$script:NtlikeFirstLogonMarker = $PSCommandPath + '.done'");
        Line("$script:NtlikeExitCode = " + CloneWaitingExitCode);
        Line("Start-NtlikeSession -Name 'CloneSetup' -FallbackLogDirectories @((Join-Path $env:SystemRoot 'Logs\\NTLike'), (Join-Path $env:TEMP 'NTLike'))");
        Line("$mutex = $null");
        Line("try {");
        Line("# Une session compte depuis le premier démarrage, même si l'horloge a reculé depuis.", 1);
        Line("$script:NtlikeDeferredState = Get-NtlikeDeferredState", 1);
        Line("$now = [DateTime]::UtcNow", 1);
        Line("$since = [long]$script:NtlikeDeferredState.CleanupSince", 1);
        Line("if ($since -le 0) { $script:NtlikeDeferredState.CleanupSince = $now.Ticks }", 1);
        Line("elseif ($since -gt $now.Ticks) { $script:NtlikeDeferredState.CleanupSince = $now.AddMilliseconds(-[double](Get-NtlikeUptime)).Ticks }", 1);
        Line("Save-NtlikeDeferredState -State $script:NtlikeDeferredState", 1);
        Line();
        Line("if ($Trigger -eq 'Startup') {", 1);
        Line("$waited = $false", 2);
        Line("for ($ready = 0; $ready -lt 2) {", 2);
        Line("if ((Get-NtlikeSetupState) -eq 'Complete') { $ready++ } else { $ready = 0; $waited = $true }", 3);
        Line("Start-NtlikePause -Seconds 5", 3);
        Line("}", 2);
        Line();
        Line("# L'installation vient de finir : une session déjà ouverte exécute encore ses commandes. Le passage suivant la compte.", 2);
        Line("if ($waited) { function Test-NtlikeLogonSince { param([long]$SinceTicks) return $false } }", 2);
        Line("}", 1);
        Line();
        Line("$mutex = Enter-NtlikeMutex -Name 'NTLike-CloneSetup'", 1);
        Line("if ($mutex -is [bool]) {", 1);
        Line("Suspend-NtlikeTranscript", 2);
        Line("exit $script:NtlikeExitCode", 2);
        Line("}", 1);
        Line();
        Line("$script:NtlikeDeferredState = Get-NtlikeDeferredState", 1);
        Line("$script:NtlikeDeferredState.LogonPassword = 'Pending'", 1);
        if (cleanupAnswerFiles)
        {
            Line("if ($script:NtlikeDeferredState.Cleanup -ne 'Done') {", 1);
            Line("$script:NtlikeDeferredState.Cleanup = 'Pending'", 2);
            Line("Invoke-NtlikeStep -Name 'Suppression des copies du fichier de réponses' -ScriptBlock {", 2);
            Line("if (Remove-NtlikeAnswerFiles) { $script:NtlikeDeferredState.Cleanup = 'Done' }", 3);
            Line("}", 2);
            Line("}", 1);
            Line();
        }

        Line("$waiting = Test-NtlikeLogonPasswordPending", 1);
        Line("if ($script:NtlikeDeferredState.Cleanup -eq 'Pending') { $waiting = $true }", 1);
        Line("Save-NtlikeDeferredState -State $script:NtlikeDeferredState", 1);
        Line("if ($waiting) { Write-NtlikeLog -Message 'La suite aura lieu après la prochaine ouverture de session.' }", 1);
        Line("else { Write-NtlikeRemainingSecrets }", 1);
        Line("$null = Complete-NtlikeSession", 1);
        Line("if (-not $waiting) { $script:NtlikeExitCode = 0 }", 1);
        Line("}");
        Line("catch {");
        Line("Write-NtlikeLog -Message ('Erreur inattendue : {0}' -f $_.Exception.Message) -Level Error", 1);
        Line("try { $null = Complete-NtlikeSession -Fatal } catch { }", 1);
        Line("}");
        Line("finally {");
        Line("if ($mutex -isnot [bool]) { Exit-NtlikeMutex -Mutex $mutex }", 1);
        Line("}");
        Line();
        Line("exit $script:NtlikeExitCode");
        return sb.ToString();
    }
}
