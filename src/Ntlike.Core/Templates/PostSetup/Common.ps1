# =============================================================================
# Bibliothèque NTLike de post-installation : fonctions communes (Windows PowerShell 4.0 et suivants).
#
# Variables définies par l'en-tête généré avant cette bibliothèque :
#   $NtlikeRoot                 racine de la charge utile sur le poste (%SystemRoot%\Setup\NTLike)
#   $NtlikeLogDir               dossier des journaux (PostSetupOptions.LogDirectory)
#   $script:NtlikeContext       'System' (SetupComplete), 'FirstLogon', 'User' (Active Setup) ou 'Deferred'
#   $script:NtlikeScriptName    nom du script (PostSetup, FirstLogon, UserFirstLogon, Deferred, Snapin-…)
#   $script:NtlikePresetName    nom du preset
#   $script:NtlikeBuildStamp    horodatage de génération (aaaaMMjj-HHmmss, UTC), ou empreinte du script d'un snapin
#   $script:NtlikeLaunch        déclencheur choisi (Automatic, SetupComplete, AfterOobe, BeforeOobe, FirstLogon ; Launch.ps1)
#   $script:NtlikeMaximumRestarts  redémarrages intermédiaires permis dans une phase (Restart.ps1)
#
# Contrat des extraits (voir PayloadConventions) : Write-NtlikeLog, Wait-NtlikeNetwork,
# Invoke-NtlikeProcess, Request-NtlikeReboot. Un extrait signale un échec en levant une
# exception et n'appelle jamais exit.
# =============================================================================

$script:NtlikeUtf8Bom = New-Object System.Text.UTF8Encoding($true)
$script:NtlikeLogFile = $null
$script:NtlikeTranscriptPath = $null
$script:NtlikeTranscriptActive = $false
$script:NtlikeSensitiveDepth = 0
$script:NtlikeAborted = $false
$script:NtlikeRebootRequested = $false
$script:NtlikeRebootReasons = New-Object System.Collections.Generic.List[string]
$script:NtlikeSteps = New-Object System.Collections.Generic.List[object]
$script:NtlikeCurrentStep = $null
$script:NtlikeHookSecrets = @()
$script:NtlikeFormatRecords = $null
$script:NtlikeItemSecret = $null
$script:NtlikeWarningCount = 0
$script:NtlikeErrorCount = 0
$script:NtlikeStartTime = Get-Date
$script:NtlikeProcessIndex = 0
$script:NtlikeFailedExitCode = 0
$script:NtlikeProcessError = ''
$script:NtlikeNetworkAvailable = $null
$script:NtlikeNetworkMissing = $false

function Write-NtlikeLog {
    <#
    .SYNOPSIS
        Écrit une ligne horodatée dans le journal NTLike (fichier UTF-8 avec BOM) et sur la console.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0)]
        [AllowEmptyString()]
        [string]$Message,

        [ValidateSet('Info', 'Warning', 'Error')]
        [string]$Level = 'Info'
    )

    switch ($Level) {
        'Warning' { $tag = 'AVERTISSEMENT'; $script:NtlikeWarningCount++ }
        'Error' { $tag = 'ERREUR'; $script:NtlikeErrorCount++ }
        default { $tag = 'INFO' }
    }

    $prefix = '{0} [{1}] ' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $tag
    $builder = New-Object System.Text.StringBuilder
    foreach ($line in ($Message -split "`r?`n")) {
        [void]$builder.Append($prefix).Append($line).Append("`r`n")
    }

    $text = $builder.ToString()
    if ($script:NtlikeLogFile) {
        # Deux lancements du même script écrivent dans le même journal.
        for ($try = 1; $try -le 5; $try++) {
            try {
                [System.IO.File]::AppendAllText($script:NtlikeLogFile, $text, $script:NtlikeUtf8Bom)
                break
            }
            catch { [System.Threading.Thread]::Sleep(20) }
        }
    }

    try { [Console]::Out.Write($text) } catch { }
}

function Write-NtlikeOutputRecord {
    # Journalise un enregistrement des flux PowerShell (sortie, erreur, avertissement, information...).
    param($Record)

    if ($null -eq $Record) { return }
    # Format-Table et ses voisins donnent une suite d'enregistrements, que PowerShell refuse un par un.
    if ($Record.GetType().Namespace -eq 'Microsoft.PowerShell.Commands.Internal.Format') {
        $kind = $Record.GetType().Name
        if ($kind -eq 'FormatStartData') { $script:NtlikeFormatRecords = New-Object System.Collections.ArrayList }
        if ($null -ne $script:NtlikeFormatRecords) {
            $null = $script:NtlikeFormatRecords.Add($Record)
            if ($kind -eq 'FormatEndData') { Write-NtlikeFormatRecords }
            return
        }
    }

    if ($Record -is [System.Management.Automation.ErrorRecord]) {
        Write-NtlikeLog -Message ('    ' + $Record.ToString()) -Level Warning
        return
    }

    if ($Record -is [System.Management.Automation.WarningRecord]) {
        Write-NtlikeLog -Message ('    ' + $Record.Message) -Level Warning
        return
    }

    # Type inconnu avant PowerShell 5.0 : comparé par son nom.
    if ($Record.GetType().FullName -eq 'System.Management.Automation.InformationRecord') {
        $text = [string]$Record.MessageData
    }
    elseif (($Record -is [System.Management.Automation.VerboseRecord]) -or ($Record -is [System.Management.Automation.DebugRecord])) {
        $text = $Record.Message
    }
    else {
        # Largeur fixée : celle d'une console absente peut être nulle, et rien ne serait écrit.
        try { $text = ($Record | Out-String -Width 120).TrimEnd() }
        catch {
            Write-NtlikeLog -Message ('    Sortie illisible : {0}' -f $_.Exception.Message) -Level Warning
            return
        }
    }

    foreach ($line in ($text -split "`r?`n")) {
        if ($line.Trim()) { Write-NtlikeLog -Message ('    ' + $line.TrimEnd()) }
    }
}

function Write-NtlikeFormatRecords {
    # Journalise le tableau en attente, même coupé par une erreur.
    $records = $script:NtlikeFormatRecords
    $script:NtlikeFormatRecords = $null
    if ($null -ne $records) { Write-NtlikeOutputRecord -Record $records.ToArray() }
}

function ConvertTo-NtlikeQuoted {
    # Chaîne littérale entre apostrophes ; PowerShell ferme aussi une chaîne sur les apostrophes typographiques.
    param([string]$Text)
    return "'" + ($Text -replace "(['\u2018\u2019\u201A\u201B])", '$1$1') + "'"
}

function Enable-NtlikeTls12 {
    # Windows PowerShell 5.1 (.NET Framework) : ajoute TLS 1.2 aux protocoles autorisés.
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    }
    catch {
        Write-NtlikeLog -Message ('Impossible d''activer TLS 1.2 : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeElevated {
    # Vrai si le processus courant dispose des droits d'administrateur effectifs (jeton élevé ou SYSTEM).
    try {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    catch {
        return $false
    }
}

function Get-NtlikeCurrentUser {
    try { return [Security.Principal.WindowsIdentity]::GetCurrent().Name } catch { return [string]$env:USERNAME }
}

function Get-NtlikePowerShellPath {
    # Windows PowerShell 5.1 en 64 bits (Sysnative n'existe que pour un processus 32 bits).
    $sysnative = Join-Path $env:SystemRoot 'Sysnative\WindowsPowerShell\v1.0\powershell.exe'
    if (Test-Path -LiteralPath $sysnative -PathType Leaf) { return $sysnative }
    return (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe')
}

function Start-NtlikeSession {
    # Prépare le journal (avec repli si le dossier n'est pas accessible en écriture) et la transcription.
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name,

        [string[]]$FallbackLogDirectories
    )

    $script:NtlikeStartTime = Get-Date
    $candidates = @($NtlikeLogDir) + @($FallbackLogDirectories)
    foreach ($candidate in $candidates) {
        if (-not $candidate) { continue }
        try {
            if (-not (Test-Path -LiteralPath $candidate -PathType Container)) {
                $null = New-Item -ItemType Directory -Path $candidate -Force
            }

            $file = Join-Path $candidate ($Name + '.log')
            [System.IO.File]::AppendAllText($file, '', $script:NtlikeUtf8Bom)
            $script:NtlikeLogDir = $candidate
            $script:NtlikeLogFile = $file
            break
        }
        catch {
            continue
        }
    }

    if ($script:NtlikeLogFile) {
        $transcript = Join-Path $script:NtlikeLogDir ('{0}.transcript-{1}.log' -f $Name, (Get-Date -Format 'yyyyMMdd-HHmmss'))
        try {
            $null = Start-Transcript -Path $transcript -Force
            $script:NtlikeTranscriptPath = $transcript
            $script:NtlikeTranscriptActive = $true
        }
        catch {
            $script:NtlikeTranscriptActive = $false
        }
    }

    $elevated = 'non'
    if (Test-NtlikeElevated) { $elevated = 'oui' }
    Write-NtlikeLog -Message ('===== NTLike {0} : début (preset « {1} », génération {2}) =====' -f $Name, $script:NtlikePresetName, $script:NtlikeBuildStamp)
    Write-NtlikeLog -Message ('Contexte {0}, compte {1}, élevé : {2}, PowerShell {3}, ordinateur {4}.' -f $script:NtlikeContext, (Get-NtlikeCurrentUser), $elevated, $PSVersionTable.PSVersion, $env:COMPUTERNAME)
    if ($script:NtlikeLogFile) {
        Write-NtlikeLog -Message ('Journal : {0}' -f $script:NtlikeLogFile)
    }
    else {
        Write-NtlikeLog -Message 'Aucun dossier de journaux accessible en écriture : journalisation sur la console uniquement.' -Level Warning
    }

    Enable-NtlikeTls12
}

function Suspend-NtlikeTranscript {
    if ($script:NtlikeTranscriptActive) {
        try { $null = Stop-Transcript } catch { }
        $script:NtlikeTranscriptActive = $false
    }
}

function Resume-NtlikeTranscript {
    if ((-not $script:NtlikeTranscriptActive) -and $script:NtlikeTranscriptPath) {
        try {
            $null = Start-Transcript -Path $script:NtlikeTranscriptPath -Append
            $script:NtlikeTranscriptActive = $true
        }
        catch { }
    }
}

function Get-NtlikeStatusLabel {
    param([string]$Status)
    switch ($Status) {
        'Succeeded' { return 'réussie' }
        'Failed' { return 'échec' }
        'Skipped' { return 'ignorée' }
        'Deferred' { return 'reportée' }
        default { return $Status }
    }
}

function Set-NtlikeStepStatus {
    # Change l'état de l'étape en cours (ex. « Deferred » quand un logiciel est reporté).
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('Succeeded', 'Failed', 'Skipped', 'Deferred')]
        [string]$Status,

        [string]$Message
    )

    if ($script:NtlikeCurrentStep) {
        $script:NtlikeCurrentStep.Status = $Status
        if ($Message) { $script:NtlikeCurrentStep.Message = $Message }
    }
}

function Read-NtlikeHookSecrets {
    # Secrets d'un extrait, dans un fichier à côté de lui (un texte en Base64 par ligne) : PowerShell peut journaliser le texte d'un
    # script (événement 4104) et ce que reçoivent les applets de commande (4103), pas ce que .NET lit.
    param([Parameter(Mandatory = $true)][string]$ScriptFile)

    $path = $ScriptFile + '.secrets'
    if (-not [System.IO.File]::Exists($path)) { return @() }
    $values = @()
    foreach ($line in [System.IO.File]::ReadAllLines($path)) {
        if ($line) { $values += [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line)) }
    }

    return $values
}

function Copy-NtlikeHookSecrets {
    # Secrets de l'étape en cours, dans le même format, à côté du script qui la rejouera ; écrits sans applet de commande.
    param([Parameter(Mandatory = $true)][string]$ScriptFile)

    $lines = @(foreach ($secret in $script:NtlikeHookSecrets) { [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes([string]$secret)) })
    [System.IO.File]::WriteAllText($ScriptFile + '.secrets', [string]::Join("`n", $lines))
}

function Start-NtlikeErrorCapture {
    # Sortie d'erreur des programmes d'une étape : un fichier temporaire que Windows supprime à sa fermeture, ou NUL (-Discard).
    # $null si elle ne peut pas être changée.
    param([switch]$Discard)

    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { return $null }
    try {
        if (-not ('NtlikeErrorOutput' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class NtlikeErrorOutput
{
    private const int StandardError = -12;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int name, IntPtr handle);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string path, uint access, uint share, ref SecurityAttributes security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    public static IntPtr[] Redirect(string path)
    {
        SecurityAttributes security = new SecurityAttributes();
        security.Length = Marshal.SizeOf(typeof(SecurityAttributes));
        security.Inherit = 1;
        IntPtr file = CreateFile(path, 0x40000000, 7, ref security, 2, path == "NUL" ? 0x80u : 0x04000100u, IntPtr.Zero);
        if (file == new IntPtr(-1)) { throw new Win32Exception(); }
        IntPtr previous = GetStdHandle(StandardError);
        if (!SetStdHandle(StandardError, file))
        {
            Win32Exception error = new Win32Exception();
            CloseHandle(file);
            throw error;
        }

        return new IntPtr[] { previous, file };
    }

    public static void Restore(IntPtr previous) { SetStdHandle(StandardError, previous); }

    public static void Close(IntPtr file) { CloseHandle(file); }
}
'@
        }

        # Ouvert avant le changement : ce que PowerShell écrit lui-même garde sa destination.
        $null = [Console]::Error
        $path = 'NUL'
        if (-not $Discard) { $path = Join-Path ([System.IO.Path]::GetTempPath()) ('ntlike-{0:N}.err' -f [Guid]::NewGuid()) }
        $handles = [NtlikeErrorOutput]::Redirect($path)
        return (New-Object psobject -Property @{ Path = $path; Previous = $handles[0]; File = $handles[1] })
    }
    catch {
        return $null
    }
}

function Stop-NtlikeErrorCapture {
    # Rend sa sortie d'erreur au processus et recopie dans le journal la fin de ce que les programmes y ont écrit.
    param($Capture)

    if ($null -eq $Capture) { return }
    [NtlikeErrorOutput]::Restore($Capture.Previous)
    try { if ($Capture.Path -ne 'NUL') { Write-NtlikeProcessOutput -Path $Capture.Path -Label 'Sortie d''erreur' } }
    finally { [NtlikeErrorOutput]::Close($Capture.File) }
}

function Invoke-NtlikeStepBlock {
    # Exécute l'étape. Elle ne s'arrête que si son code lève une exception ou si une applet échoue : sous Windows PowerShell 5.1, avec
    # « Stop », rediriger le flux d'erreur d'un programme arrêterait l'étape à la première ligne qu'il y écrit, même s'il réussit.
    # PowerShell ne redirige pas ce flux vers une commande nommée Out-Default : celle-ci reçoit seulement les erreurs des applets.
    param([scriptblock]$Block, [switch]$Sensitive)

    # PowerShell 4.0 ne connaît pas le flux 6 et refuse tout un script où il est écrit : l'appel est compilé ici.
    $ntlCall = '& $Block 3>&1 4>&1 5>&1'
    if ($PSVersionTable.PSVersion.Major -ge 5) { $ntlCall += ' 6>&1' }
    $ntlCall = [scriptblock]::Create($ntlCall)
    $ntlCapture = Start-NtlikeErrorCapture -Discard:$Sensitive
    try {
        if (-not $Sensitive) {
            function Out-Default {
                param([Parameter(ValueFromPipeline = $true)]$InputObject)
                process { Write-NtlikeOutputRecord -Record $InputObject }
            }

            . { . $ntlCall | ForEach-Object { Write-NtlikeOutputRecord -Record $_ } } 2>&1 | Out-Default
        }
        elseif ($ntlCapture) {
            function Out-Default {
                param([Parameter(ValueFromPipeline = $true)]$InputObject)
                process { }
            }

            . { $null = . $ntlCall } 2>&1 | Out-Default
        }
        else {
            # Sans autre destination, ce flux finirait dans le journal de la console : il est redirigé, et perdu.
            $null = & $Block *>&1
        }
    }
    finally {
        Write-NtlikeFormatRecords
        Stop-NtlikeErrorCapture -Capture $ntlCapture
    }
}

function Invoke-NtlikeStep {
    <#
    .SYNOPSIS
        Exécute une étape dans son propre try/catch, la journalise et applique ContinueOnError.
    .DESCRIPTION
        Le code est fourni par -ScriptBlock, -ScriptText (compilé à l'exécution : une erreur de syntaxe
        n'échoue que cette étape) ou -ScriptFile (fichier .ps1 lu puis compilé de la même façon : exécuté
        avec « & fichier.ps1 », il aurait sa propre portée de script et les variables $script: de cette
        bibliothèque, comme la demande de redémarrage, y seraient perdues).
        Après l'échec d'une étape bloquante (-ContinueOnError $false), les étapes suivantes sont ignorées,
        sauf celles marquées -Always (nettoyage, redémarrage). -Sensitive suspend la transcription, ne
        journalise ni la sortie ni le message d'erreur, et masque les arguments des processus lancés.
        -RestartAfter interrompt la phase après l'étape : « WhenRequested » si elle a demandé un redémarrage,
        « Always » dès qu'elle réussit. Après une reprise (Restart.ps1), une étape terminée n'est pas rejouée, sauf
        -Repeat (attente du réseau) ; -Item donne la détection d'un logiciel dont l'installateur a redémarré lui-même.
    #>
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name,

        [scriptblock]$ScriptBlock,

        [string]$ScriptText,

        [string]$ScriptFile,

        [bool]$ContinueOnError = $true,

        [switch]$Always,

        [switch]$Sensitive,

        [switch]$RemoveScriptFile,

        [switch]$Repeat,

        [switch]$Replay,

        [ValidateSet('AtEnd', 'WhenRequested', 'Always')]
        [string]$RestartAfter = 'AtEnd',

        [hashtable]$Item
    )

    if ($script:NtlikeRestartPending) { return }

    # Seules les étapes du script sont numérotées, pas celles qu'un extrait lancerait lui-même.
    $number = 0
    $tries = 1
    $interrupted = $false
    if ($null -eq $script:NtlikeCurrentStep) {
        $script:NtlikeStepNumber++
        $number = $script:NtlikeStepNumber
        if ((-not $Repeat) -and $script:NtlikeDoneSteps.ContainsKey($number)) {
            $done = $script:NtlikeDoneSteps[$number]
            $script:NtlikeSteps.Add($done)
            # Un échec bloquant arrête encore la phase après un redémarrage.
            if (($done.Status -eq 'Failed') -and (-not $ContinueOnError)) { $script:NtlikeAborted = $true }
            return
        }

        $interrupted = ($number -eq $script:NtlikeInterruptedStep) -and (-not $Repeat) -and (-not $Always)
        if ($interrupted -and ($Replay -or $script:NtlikeStepCut) -and ($script:NtlikeInterruptedTries -lt 2)) {
            Write-NtlikeLog -Message ('L''ordinateur s''est arrêté pendant « {0} » : l''étape recommence.' -f $Name) -Level Warning
            $tries = $script:NtlikeInterruptedTries + 1
            $interrupted = $false
        }
    }

    $step = New-Object psobject -Property ([ordered]@{
        Name = $Name
        Status = 'Pending'
        Message = $null
        Seconds = 0
        Sensitive = [bool]$Sensitive
    })
    $script:NtlikeSteps.Add($step)

    if ($script:NtlikeAborted -and (-not $Always)) {
        $step.Status = 'Skipped'
        $step.Message = 'étape bloquante en échec auparavant'
        Write-NtlikeLog -Message ('Étape ignorée (arrêt après un échec bloquant) : {0}' -f $Name) -Level Warning
        return
    }

    $previousStep = $script:NtlikeCurrentStep
    $script:NtlikeCurrentStep = $step
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $reasons = $script:NtlikeRebootReasons.Count
    $canRestart = $false
    if ($number -gt 0) {
        if (($RestartAfter -ne 'AtEnd') -and (-not $interrupted)) { $canRestart = Enable-NtlikeResume }
        if ($script:NtlikeResumeArmed) { Save-NtlikeProgress -Running $(if ($Repeat) { 0 } else { $number }) -Tries $tries }
    }

    Write-NtlikeLog -Message ('>>> {0}' -f $Name)
    if ($Sensitive) {
        if ($script:NtlikeSensitiveDepth -eq 0) { Suspend-NtlikeTranscript }
        $script:NtlikeSensitiveDepth++
    }

    try {
        $block = $ScriptBlock
        if ($ScriptFile) {
            if (-not (Test-Path -LiteralPath $ScriptFile -PathType Leaf)) {
                throw ('Script introuvable : {0}' -f $ScriptFile)
            }

            $ScriptText = [System.IO.File]::ReadAllText($ScriptFile)
            $script:NtlikeHookSecrets = @(Read-NtlikeHookSecrets -ScriptFile $ScriptFile)
            if (-not $ScriptText) { $ScriptText = ' ' }
        }

        if ($ScriptText) {
            try {
                $block = [scriptblock]::Create($ScriptText)
            }
            catch {
                $reason = $_.Exception.Message
                if ($_.Exception.InnerException) { $reason = $_.Exception.InnerException.Message }
                throw ('Erreur de syntaxe dans l''extrait : {0}' -f $reason)
            }
        }

        if ($null -eq $block) { throw 'Étape sans code.' }
        if ($interrupted) {
            # L'ordinateur a redémarré pendant cette étape sans que NTLike l'ait demandé : elle n'est pas rejouée.
            if ($Item -and $Item.Detection) {
                if (-not (Test-NtlikeDetection -Detection $Item.Detection)) { throw 'interrompue par un redémarrage, et logiciel non détecté' }
                Write-NtlikeLog -Message 'L''ordinateur a redémarré pendant l''installation ; le logiciel est détecté.'
            }
            elseif ($RestartAfter -ne 'AtEnd') {
                Write-NtlikeLog -Message 'L''ordinateur a redémarré pendant cette étape : elle est considérée comme terminée.' -Level Warning
            }
            else {
                throw 'interrompue par un redémarrage de l''ordinateur'
            }
        }
        else {
            Invoke-NtlikeStepBlock -Block $block -Sensitive:$Sensitive
        }

        if ($step.Status -eq 'Pending') { $step.Status = 'Succeeded' }
    }
    catch {
        $step.Status = 'Failed'
        if ($Sensitive) {
            $message = 'détails masqués (étape sensible) : {0}' -f $_.Exception.GetType().FullName
        }
        else {
            $message = $_.Exception.Message
            $invocation = $_.InvocationInfo
            if ($invocation -and ($invocation.ScriptLineNumber -gt 0) -and ($invocation.ScriptName -ne $PSCommandPath)) {
                if ($invocation.ScriptName) {
                    $message = '{0} ({1}, ligne {2})' -f $message, (Split-Path -Leaf $invocation.ScriptName), $invocation.ScriptLineNumber
                }
                else {
                    $message = "{0} (ligne {1} de l'extrait)" -f $message, $invocation.ScriptLineNumber
                }
            }
        }

        $step.Message = $message
        Write-NtlikeLog -Message ('Échec de « {0} » : {1}' -f $Name, $message) -Level Error
        if (-not $ContinueOnError) {
            $script:NtlikeAborted = $true
            Write-NtlikeLog -Message 'Étape bloquante : les étapes suivantes sont ignorées (sauf nettoyage et redémarrage).' -Level Error
        }
    }
    finally {
        if ($Sensitive) {
            $script:NtlikeSensitiveDepth--
            if ($script:NtlikeSensitiveDepth -le 0) {
                $script:NtlikeSensitiveDepth = 0
                Resume-NtlikeTranscript
            }
        }

        $script:NtlikeHookSecrets = @()
        if ($RemoveScriptFile -and $ScriptFile) {
            Remove-NtlikePath -Path $ScriptFile
            Remove-NtlikePath -Path ($ScriptFile + '.secrets')
        }

        $step.Seconds = [int]$clock.Elapsed.TotalSeconds
        $script:NtlikeCurrentStep = $previousStep
        Write-NtlikeLog -Message ('<<< {0} : {1} ({2} s)' -f $Name, (Get-NtlikeStatusLabel -Status $step.Status), $step.Seconds)
    }

    if ($number -gt 0) {
        $script:NtlikeDoneSteps[$number] = $step
        $requested = ($script:NtlikeRebootReasons.Count -gt $reasons)
        if ($canRestart -and (-not $script:NtlikeAborted) -and ($requested -or (($RestartAfter -eq 'Always') -and ($step.Status -eq 'Succeeded')))) {
            Suspend-NtlikePhase -Reason $Name
        }
        elseif ($script:NtlikeResumeArmed) {
            Save-NtlikeProgress
        }
    }
}

function Stop-NtlikeProcessTree {
    param([System.Diagnostics.Process]$Process)
    try {
        $taskkill = Join-Path $env:SystemRoot 'System32\taskkill.exe'
        if (Test-Path -LiteralPath $taskkill -PathType Leaf) {
            # Avec « Stop », Windows PowerShell 5.1 couperait taskkill à sa première ligne d'erreur (un descendant déjà terminé).
            $ErrorActionPreference = 'Continue'
            $null = & $taskkill /PID $Process.Id /T /F 2>&1
        }
    }
    catch { }

    try {
        if (-not $Process.HasExited) { $Process.Kill() }
    }
    catch { }
}

function Get-NtlikeConsoleEncoding {
    # Page de codes des programmes en mode console, différente de celle des fichiers texte sur un poste non anglais.
    try {
        $value = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\CodePage' -Name 'OEMCP' -ErrorAction Stop
        return [System.Text.Encoding]::GetEncoding([int]$value.OEMCP)
    }
    catch {
        return [System.Text.Encoding]::Default
    }
}

function Read-NtlikeOutputTail {
    # Fin d'une sortie redirigée (64 Kio par défaut) : UTF-16, UTF-8 s'il est valide, sinon page de codes de la console.
    param([string]$Path, [int]$Limit = 65536)

    $share = [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete
    $stream = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, $share)
    try {
        $start = [Math]::Max([long]0, [long]($stream.Length - $Limit))
        $start -= $start % 2
        $bytes = New-Object byte[] ([int]($stream.Length - $start))
        $null = $stream.Seek($start, [System.IO.SeekOrigin]::Begin)
        $count = 0
        while ($count -lt $bytes.Length) {
            $read = $stream.Read($bytes, $count, $bytes.Length - $count)
            if ($read -le 0) { break }
            $count += $read
        }
    }
    finally {
        $stream.Dispose()
    }

    if ([Array]::IndexOf($bytes, [byte]0, 0, $count) -ge 0) {
        return [System.Text.Encoding]::Unicode.GetString($bytes, 0, $count).TrimStart([char]0xFEFF)
    }

    # La lecture peut commencer au milieu d'un caractère.
    $skip = 0
    while (($start -gt 0) -and ($skip -lt 3) -and ($skip -lt $count) -and (($bytes[$skip] -band 0xC0) -eq 0x80)) { $skip++ }
    try {
        return (New-Object System.Text.UTF8Encoding($false, $true)).GetString($bytes, $skip, $count - $skip).TrimStart([char]0xFEFF)
    }
    catch {
        return (Get-NtlikeConsoleEncoding).GetString($bytes, 0, $count)
    }
}

function Get-NtlikeOutputLines {
    # Lignes d'une sortie redirigée ; d'une progression, réécrite sur place par des retours chariot, son dernier état.
    param([string]$Path)
    foreach ($line in ((Read-NtlikeOutputTail -Path $Path) -split "`r?`n")) { $line -split "`r" | Where-Object { $_.Trim() } | Select-Object -Last 1 }
}

function Write-NtlikeProcessOutput {
    # Recopie la fin d'une sortie redirigée dans le journal.
    param([string]$Path, [string]$Label)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    try { $lines = @(Get-NtlikeOutputLines -Path $Path | Select-Object -Last 40) }
    catch {
        Write-NtlikeLog -Message ('{0} illisible : {1}' -f $Label, $_.Exception.Message) -Level Warning
        return
    }

    if ($lines.Count -eq 0) { return }
    Write-NtlikeLog -Message ('{0} (fin) :' -f $Label)
    foreach ($line in $lines) { Write-NtlikeLog -Message ('    | ' + $line) }
}

function Get-NtlikeLastOutputLine {
    # Dernière ligne d'une sortie redirigée : pour un script de NTLike, la raison de son échec.
    param([string]$Path)
    try { return [string](Get-NtlikeOutputLines -Path $Path | Select-Object -Last 1) }
    catch { return '' }
}

# Journaux de Windows où un secret peut être écrit : ligne de commande auditée, ligne de commande de Windows PowerShell (toujours
# écrite), commandes et blocs de script (selon la stratégie, ou jugés suspects par Windows).
$script:NtlikeTraceLogs = @(
    @{ LogName = 'Security'; Id = @(4688); Place = 'Journal Sécurité (événement 4688 : ligne de commande d''un programme)' }
    @{ LogName = 'Windows PowerShell'; Id = @(400); Place = 'Journal Windows PowerShell (événement 400 : ligne de commande de PowerShell)' }
    @{ LogName = 'Microsoft-Windows-PowerShell/Operational'; Id = @(4103, 4104); Place = 'Journal Microsoft-Windows-PowerShell/Operational (événements 4103 et 4104)' }
)

function Get-NtlikeEventText {
    # Textes des événements d'un journal ; rien s'il est vide ou illisible.
    param([Parameter(Mandatory = $true)][hashtable]$Filter)

    foreach ($record in @(Get-WinEvent -FilterHashtable $Filter -ErrorAction SilentlyContinue)) {
        foreach ($property in $record.Properties) { [string]$property.Value }
    }
}

function Get-NtlikeSecretTracePath { return (Join-Path $NtlikeRoot 'State\SecretTraces.txt') }

function Search-NtlikeSecretTrace {
    # Cherche dans les journaux de Windows les arguments secrets d'un processus lancé depuis $Since, et note où ils sont pour le
    # contrôle final. Les guillemets et les espaces ne comptent pas : Windows PowerShell les change en écrivant sa ligne de commande.
    param([Parameter(Mandatory = $true)][datetime]$Since)

    $secrets = @(foreach ($secret in (@($script:NtlikeHookSecrets) + @($script:NtlikeItemSecret))) {
            $compact = [string]$secret -replace '[\s"]', ''
            if ($compact) { $compact }
        })
    if ($secrets.Count -eq 0) { return }
    foreach ($log in $script:NtlikeTraceLogs) {
        try {
            $found = $false
            foreach ($text in @(Get-NtlikeEventText -Filter @{ LogName = $log.LogName; Id = $log.Id; StartTime = $Since })) {
                $compact = $text -replace '[\s"]', ''
                foreach ($secret in $secrets) { if ($compact.Contains($secret)) { $found = $true } }
                if ($found) { break }
            }

            if (-not $found) { continue }
            Write-NtlikeLog -Message ('Arguments secrets enregistrés par Windows : {0}' -f $log.Place) -Level Warning
            $path = Get-NtlikeSecretTracePath
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force -ErrorAction Stop
            if ((Test-Path -LiteralPath $path -PathType Leaf) -and (@([System.IO.File]::ReadAllLines($path)) -contains $log.Place)) { continue }
            [System.IO.File]::AppendAllText($path, $log.Place + "`r`n", $script:NtlikeUtf8Bom)
        }
        catch { }
    }
}

function Start-NtlikeMaskedProcess {
    # Start-Process ferait écrire les arguments dans un événement 4103 si une stratégie le demande. La sortie est lue et oubliée.
    param([string]$FilePath, [string]$ArgumentList, [string]$WorkingDirectory)

    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $FilePath
    $start.Arguments = $ArgumentList
    $start.WorkingDirectory = $WorkingDirectory
    if (-not $WorkingDirectory) { $start.WorkingDirectory = (Get-Location -PSProvider FileSystem).ProviderPath }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($start)
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    return $process
}

function Invoke-NtlikeProcess {
    <#
    .SYNOPSIS
        Lance un processus, attend sa fin et renvoie son code de sortie.
    .DESCRIPTION
        Lève une exception si le code n'est pas dans -SuccessExitCodes (sauf -NoThrow). Les codes 3010 et
        1641, lorsqu'ils sont des succès, demandent un redémarrage. Les codes de -RetryExitCodes (1618 :
        une autre installation Windows Installer est en cours) sont retentés. Au-delà de -TimeoutMinutes
        (0 = illimité), l'arborescence du processus est arrêtée et une exception est levée.
        Dans une étape sensible (extrait ContainsSecret) ou avec -SensitiveArguments, ni les arguments ni la
        sortie du processus ne sont journalisés ; son code de sortie l'est toujours. Sinon, $NtlikeProcessError
        garde la dernière ligne de sa sortie d'erreur.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,

        [string]$ArgumentList,

        [int[]]$SuccessExitCodes = @(0, 3010, 1641),

        [int]$TimeoutMinutes = 30,

        [string]$WorkingDirectory,

        [int[]]$RetryExitCodes = @(1618),

        [int]$RetryCount = 5,

        [int]$RetryDelaySeconds = 30,

        [switch]$NoThrow,

        [switch]$SensitiveArguments
    )

    $masked = ([bool]$SensitiveArguments -or ($script:NtlikeSensitiveDepth -gt 0))
    $shown = $ArgumentList
    if ($masked -and $ArgumentList) { $shown = '(arguments masqués)' }
    $leaf = Split-Path -Leaf $FilePath
    $started = (Get-Date).AddSeconds(-1)
    $attempt = 0
    $code = $null
    while ($true) {
        $attempt++
        $script:NtlikeProcessIndex++
        Write-NtlikeLog -Message ('Exécution : "{0}" {1}' -f $FilePath, $shown)

        if ($masked) {
            $process = Start-NtlikeMaskedProcess -FilePath $FilePath -ArgumentList $ArgumentList -WorkingDirectory $WorkingDirectory
        }
        else {
            $outputDirectory = $env:TEMP
            if ($NtlikeLogDir) { $outputDirectory = Join-Path $NtlikeLogDir 'Processus' }
            if (-not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
                $null = New-Item -ItemType Directory -Path $outputDirectory -Force
            }

            $baseName = 'ntlike-{0}-{1:D3}-{2}' -f $script:NtlikeScriptName, $script:NtlikeProcessIndex, ($leaf -replace '[^A-Za-z0-9._-]', '_')
            $stdout = Join-Path $outputDirectory ($baseName + '.out.txt')
            $stderr = Join-Path $outputDirectory ($baseName + '.err.txt')
            $startParameters = @{
                FilePath = $FilePath
                PassThru = $true
                NoNewWindow = $true
                RedirectStandardOutput = $stdout
                RedirectStandardError = $stderr
            }
            if ($ArgumentList) { $startParameters.ArgumentList = $ArgumentList }
            if ($WorkingDirectory) { $startParameters.WorkingDirectory = [System.Management.Automation.WildcardPattern]::Escape($WorkingDirectory) }

            $process = Start-Process @startParameters
        }

        $null = $process.Handle
        $finished = $true
        if ($TimeoutMinutes -gt 0) {
            $milliseconds = [int][Math]::Min([double]$TimeoutMinutes * 60000, [double][int]::MaxValue)
            $finished = $process.WaitForExit($milliseconds)
        }
        elseif ($masked) {
            # Sans durée, WaitForExit attendrait aussi la fin de la sortie, donc des programmes laissés derrière lui.
            while (-not $process.WaitForExit([int]::MaxValue)) { }
        }
        else {
            $process.WaitForExit()
        }

        if ($masked) { Search-NtlikeSecretTrace -Since $started }
        if (-not $finished) {
            Stop-NtlikeProcessTree -Process $process
            throw ('Délai dépassé ({0} min) : {1} a été arrêté.' -f $TimeoutMinutes, $leaf)
        }

        if (-not $masked) { $process.WaitForExit() }
        $code = [int]$process.ExitCode
        $script:NtlikeProcessError = ''
        if (-not $masked) {
            Write-NtlikeProcessOutput -Path $stdout -Label 'Sortie standard'
            Write-NtlikeProcessOutput -Path $stderr -Label "Sortie d'erreur"
            $script:NtlikeProcessError = Get-NtlikeLastOutputLine -Path $stderr
        }

        Write-NtlikeLog -Message ('Code de sortie de {0} : {1} (0x{1:X8})' -f $leaf, $code)
        if (($RetryExitCodes -contains $code) -and ($attempt -le $RetryCount)) {
            Write-NtlikeLog -Message ('Code {0} : nouvelle tentative dans {1} s ({2}/{3}).' -f $code, $RetryDelaySeconds, $attempt, $RetryCount) -Level Warning
            Start-Sleep -Seconds $RetryDelaySeconds
            continue
        }

        break
    }

    if ($SuccessExitCodes -contains $code) {
        if (($code -eq 3010) -or ($code -eq 1641)) {
            Request-NtlikeReboot -Reason ('{0} a renvoyé {1}' -f $leaf, $code)
        }

        return $code
    }

    if ($NoThrow) { return $code }
    $script:NtlikeFailedExitCode = $code
    throw ('Code de sortie inattendu {0} (0x{0:X8}) pour {1} ; codes acceptés : {2}.' -f $code, $leaf, ($SuccessExitCodes -join ', '))
}

function Request-NtlikeReboot {
    <#
    .SYNOPSIS
        Demande un redémarrage à la fin de la post-installation (SetupComplete uniquement ; ailleurs, il est journalisé).
    #>
    [CmdletBinding()]
    param([string]$Reason)

    if (-not $Reason) { $Reason = 'demande explicite' }
    $script:NtlikeRebootRequested = $true
    $script:NtlikeRebootReasons.Add($Reason)
    Write-NtlikeLog -Message ('Redémarrage demandé : {0}' -f $Reason)
}

function Test-NtlikeNetwork {
    # Vrai si une carte active dispose d'une passerelle et, si -HostName est fourni, si l'un des noms se résout.
    param([string[]]$HostName)

    $hasGateway = $false
    try {
        foreach ($nic in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
            if ($nic.OperationalStatus -ne [System.Net.NetworkInformation.OperationalStatus]::Up) { continue }
            if ($nic.NetworkInterfaceType -eq [System.Net.NetworkInformation.NetworkInterfaceType]::Loopback) { continue }
            if ($nic.NetworkInterfaceType -eq [System.Net.NetworkInformation.NetworkInterfaceType]::Tunnel) { continue }
            foreach ($gateway in $nic.GetIPProperties().GatewayAddresses) {
                $address = $gateway.Address
                if (($null -ne $address) -and (-not $address.Equals([System.Net.IPAddress]::Any)) -and (-not $address.Equals([System.Net.IPAddress]::IPv6Any))) {
                    $hasGateway = $true
                }
            }
        }
    }
    catch {
        $hasGateway = $false
    }

    if (-not $hasGateway) { return $false }
    if ((-not $HostName) -or ($HostName.Count -eq 0)) { return $true }
    foreach ($name in $HostName) {
        if (-not $name) { continue }
        try {
            $null = [System.Net.Dns]::GetHostAddresses($name)
            return $true
        }
        catch { }
    }

    return $false
}

function Wait-NtlikeNetwork {
    <#
    .SYNOPSIS
        Attend une connexion réseau (passerelle et, si -HostName est fourni, résolution DNS) ; renvoie $true ou $false.
    .DESCRIPTION
        Après une attente vaine, les suivantes de la même phase durent au plus 90 s, reprises comprises : un poste sans
        réseau n'attend pas longuement à chaque étape ni à chaque redémarrage.
    #>
    [CmdletBinding()]
    param(
        [int]$TimeoutSeconds = 300,

        [string[]]$HostName
    )

    if ($script:NtlikeNetworkMissing) { $TimeoutSeconds = [Math]::Min($TimeoutSeconds, 90) }
    # Contrôles et pauses sont comptés : l'horloge est souvent remise à l'heure à l'arrivée du réseau.
    $waited = 0
    $announced = $false
    while ($true) {
        $check = [System.Diagnostics.Stopwatch]::StartNew()
        if (Test-NtlikeNetwork -HostName $HostName) {
            Write-NtlikeLog -Message 'Réseau disponible.'
            return $true
        }

        $waited += $check.Elapsed.TotalSeconds
        if ($waited -ge $TimeoutSeconds) { break }
        if (-not $announced) {
            Write-NtlikeLog -Message ('Attente du réseau (au plus {0} s)...' -f $TimeoutSeconds)
            $announced = $true
        }

        Start-Sleep -Seconds 5
        $waited += 5
    }

    if ($TimeoutSeconds -ge 90) { $script:NtlikeNetworkMissing = $true }
    Write-NtlikeLog -Message ('Réseau indisponible après {0} s.' -f $TimeoutSeconds) -Level Warning
    return $false
}

function Get-NtlikeFile {
    # Téléchargement https (TLS 1.2, -UseBasicParsing) avec nouvelles tentatives et attente exponentielle.
    param(
        [Parameter(Mandatory = $true)]
        [string]$Uri,

        [Parameter(Mandatory = $true)]
        [string]$OutFile,

        [string]$DisplayUri,

        [int]$Tries = 5
    )

    if (-not $DisplayUri) { $DisplayUri = '(adresse masquée)' }
    Enable-NtlikeTls12
    $directory = Split-Path -Parent $OutFile
    if ($directory -and (-not (Test-Path -LiteralPath $directory -PathType Container))) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }

    $partial = $OutFile + '.partial'
    for ($i = 1; $i -le $Tries; $i++) {
        try {
            Write-NtlikeLog -Message ('Téléchargement ({0}/{1}) : {2}' -f $i, $Tries, $DisplayUri)
            Invoke-WebRequest -Uri $Uri -OutFile $partial -UseBasicParsing -TimeoutSec 600 -ErrorAction Stop
            Move-Item -LiteralPath $partial -Destination $OutFile -Force
            Write-NtlikeLog -Message ('Téléchargé : {0}' -f $OutFile)
            return
        }
        catch {
            Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
            if ($i -ge $Tries) {
                throw ('Téléchargement impossible ({0}) : {1}' -f $DisplayUri, $_.Exception.Message)
            }

            $delay = [int][Math]::Min([double]300, 15 * [Math]::Pow(2, $i - 1))
            Write-NtlikeLog -Message ('Échec du téléchargement : {0} ; nouvel essai dans {1} s.' -f $_.Exception.Message, $delay) -Level Warning
            Start-Sleep -Seconds $delay
        }
    }
}

function Assert-NtlikeFileHash {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [string]$Sha256
    )

    if (-not $Sha256) { return }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Sha256) {
        throw ('Empreinte SHA-256 incorrecte pour {0} : {1} attendue, {2} obtenue.' -f (Split-Path -Leaf $Path), $Sha256.ToUpperInvariant(), $actual)
    }

    Write-NtlikeLog -Message ('Empreinte SHA-256 vérifiée : {0}' -f (Split-Path -Leaf $Path))
}

function Remove-NtlikePath {
    # Supprime un fichier ou un dossier sans lever d'exception (avertissement en cas d'échec).
    param([string]$Path)

    if (-not $Path) { return }
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
        Write-NtlikeLog -Message ('Supprimé : {0}' -f $Path)
    }
    catch {
        Write-NtlikeLog -Message ('Suppression impossible : {0} ({1})' -f $Path, $_.Exception.Message) -Level Warning
    }
}

function Remove-NtlikeEmptyDirectory {
    param([string]$Path)
    if ($Path -and (Test-Path -LiteralPath $Path -PathType Container)) {
        if (@(Get-ChildItem -LiteralPath $Path -Force -ErrorAction SilentlyContinue).Count -eq 0) {
            Remove-NtlikePath -Path $Path
        }
    }
}

$script:NtlikeMutexPrefixes = @('Global\', 'Local\')

function Enter-NtlikeMutex {
    <#
    .SYNOPSIS
        Verrou d'un script, tenu jusqu'à sa fin. Renvoie $false si une autre instance le tient : elle fait déjà le travail
        (ex. RunOnce et la tâche de reprise, lancés pendant la même ouverture de session). $null : verrou impossible à créer.
    #>
    param([Parameter(Mandatory = $true)][string]$Name)

    $mutex = $null
    foreach ($prefix in $script:NtlikeMutexPrefixes) {
        try {
            $mutex = New-Object System.Threading.Mutex($false, ($prefix + $Name))
            break
        }
        catch {
            $mutex = $null
        }
    }

    if ($null -eq $mutex) {
        Write-NtlikeLog -Message ('Verrou {0} indisponible : exécution sans exclusion mutuelle.' -f $Name) -Level Warning
        return $null
    }

    try {
        if ($mutex.WaitOne(0)) { return $mutex }
    }
    catch [System.Threading.AbandonedMutexException] {
        return $mutex
    }

    $mutex.Dispose()
    return $false
}

function Test-NtlikeMutexInUse {
    # Vrai si une instance a ouvert le verrou nommé (ex. FirstLogon.ps1 en cours d'exécution).
    param([Parameter(Mandatory = $true)][string]$Name)

    foreach ($prefix in $script:NtlikeMutexPrefixes) {
        $existing = $null
        try {
            if ([System.Threading.Mutex]::TryOpenExisting(($prefix + $Name), [ref]$existing)) {
                $existing.Dispose()
                return $true
            }
        }
        catch [System.UnauthorizedAccessException] {
            return $true
        }
        catch { }
    }

    return $false
}

function Exit-NtlikeMutex {
    param($Mutex)
    if ($Mutex -isnot [System.Threading.Mutex]) { return }
    try { $Mutex.ReleaseMutex() } catch { }
    try { $Mutex.Dispose() } catch { }
}

function Set-NtlikeRunMarker {
    # Témoin d'exécution (date de fin) ; un échec d'écriture n'est qu'un avertissement.
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $directory = Split-Path -Parent $Path
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
            $null = New-Item -ItemType Directory -Path $directory -Force
        }

        [System.IO.File]::WriteAllText($Path, (Get-Date).ToString('o'), $script:NtlikeUtf8Bom)
        Write-NtlikeLog -Message ('Témoin écrit : {0}' -f $Path)
    }
    catch {
        Write-NtlikeLog -Message ('Témoin non écrit ({0}) : {1}' -f $Path, $_.Exception.Message) -Level Warning
    }
}

function Get-NtlikeEarlierDeferredSteps {
    # Deferred.ps1 ne reprend que ce qui attend encore : le résultat des autres logiciels est dans son fichier précédent.
    param([object[]]$Steps)
    if ($script:NtlikeContext -ne 'Deferred') { return }
    $path = Join-Path $script:NtlikeLogDir ($script:NtlikeScriptName + '.result.json')
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    $names = @($Steps | ForEach-Object { $_.Name })
    try {
        foreach ($step in @((ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($path))).steps)) {
            if (([string]$step.name -notlike 'Logiciel reporté : *') -or (($step.status -eq 'Deferred') -and ($names -contains $step.name))) { continue }
            $step
        }
    }
    catch { Write-NtlikeLog -Message ('Résultat précédent illisible : {0}' -f $_.Exception.Message) -Level Warning }
}

function Complete-NtlikeSession {
    # Résumé, fichier de résultat JSON et fin de la transcription ; renvoie le code de sortie du script. Une phase
    # interrompue par un redémarrage intermédiaire redémarre l'ordinateur ici, sinon la reprise est effacée.
    param([switch]$Fatal)

    if ($Fatal) { $script:NtlikeRestartPending = $false }
    if ($script:NtlikeRestartPending) {
        try { $null = Request-NtlikeShutdown -Comment 'NTLike: redemarrage pendant la post-installation' }
        catch { Write-NtlikeLog -Message ('Redémarrage impossible ({0}) : la phase reprendra au prochain démarrage.' -f $_.Exception.Message) -Level Error }
    }
    else {
        Clear-NtlikeProgress
        if ($script:NtlikeContext -eq 'FirstLogon') { Unprotect-NtlikeAutoLogon }
        # La phase vient de finir avec élévation : ses scripts sensibles sont partis, le contrôle de la phase système est refait.
        if ($script:NtlikeFirstLogonDone) { Write-NtlikeRemainingSecrets }
    }

    $steps = $script:NtlikeSteps.ToArray()
    $failed = @($steps | Where-Object { $_.Status -eq 'Failed' })
    $succeeded = @($steps | Where-Object { $_.Status -eq 'Succeeded' })
    $skipped = @($steps | Where-Object { $_.Status -eq 'Skipped' })
    $deferred = @($steps | Where-Object { $_.Status -eq 'Deferred' })

    if ($Fatal) { $code = 3 }
    elseif ($script:NtlikeAborted) { $code = 2 }
    elseif ($failed.Count -gt 0) { $code = 1 }
    else { $code = 0 }

    Write-NtlikeLog -Message ('Résumé : {0} réussie(s), {1} en échec, {2} reportée(s), {3} ignorée(s) ; {4} avertissement(s).' -f $succeeded.Count, $failed.Count, $deferred.Count, $skipped.Count, $script:NtlikeWarningCount)
    foreach ($step in $failed) {
        Write-NtlikeLog -Message ('  Échec : {0} : {1}' -f $step.Name, $step.Message) -Level Error
    }

    foreach ($step in $deferred) {
        Write-NtlikeLog -Message ('  Reportée : {0} : {1}' -f $step.Name, $step.Message) -Level Warning
    }

    if ($script:NtlikeRebootRequested) {
        Write-NtlikeLog -Message ('Redémarrage demandé : {0}' -f ($script:NtlikeRebootReasons -join ' ; '))
    }

    if ($script:NtlikeLogDir) {
        $result = [ordered]@{
            script = $script:NtlikeScriptName
            preset = $script:NtlikePresetName
            build = $script:NtlikeBuildStamp
            context = $script:NtlikeContext
            computer = $env:COMPUTERNAME
            user = (Get-NtlikeCurrentUser)
            started = $script:NtlikeStartTime.ToString('o')
            ended = (Get-Date).ToString('o')
            exitCode = $code
            aborted = $script:NtlikeAborted
            restartPending = $script:NtlikeRestartPending
            restarts = $script:NtlikeRestartCount
            rebootRequested = $script:NtlikeRebootRequested
            rebootReasons = $script:NtlikeRebootReasons.ToArray()
            steps = @(@(Get-NtlikeEarlierDeferredSteps -Steps $steps) + @($steps) | ForEach-Object { [ordered]@{ name = $_.Name; status = $_.Status; message = $_.Message; seconds = $_.Seconds } })
        }
        try {
            $json = ConvertTo-Json -InputObject $result -Depth 5
            [System.IO.File]::WriteAllText((Join-Path $script:NtlikeLogDir ($script:NtlikeScriptName + '.result.json')), $json, $script:NtlikeUtf8Bom)
        }
        catch {
            Write-NtlikeLog -Message ('Fichier de résultat non écrit : {0}' -f $_.Exception.Message) -Level Warning
        }
    }

    Write-NtlikeLog -Message ('===== NTLike {0} : fin (code {1}) =====' -f $script:NtlikeScriptName, $code)
    Suspend-NtlikeTranscript
    return $code
}
