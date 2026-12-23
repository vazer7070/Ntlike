# =============================================================================
# Bibliothèque NTLike de post-installation : report, nettoyage et redémarrage (Windows PowerShell 5.1).
#
# Report : les logiciels qui dépendent du réseau (winget, Chocolatey, téléchargements) et la suppression
# des fichiers de réponses peuvent être confiés à la tâche planifiée SYSTEM \NTLike\PostSetupDeferred
# (Deferred.ps1 : au démarrage, à l'ouverture de session et toutes les heures pendant trois jours). Un
# logiciel est abandonné après $script:NtlikeDeferredMaxAttempts tentatives ; la suppression des fichiers
# de réponses attend la fin de la première ouverture de session (voir Test-NtlikeFirstLogonPending), sans limite
# du nombre de tentatives ; FirstLogon.ps1 lance la tâche en terminant. L'état est conservé dans
# $NtlikeRoot\State\Deferred.json (modifiable par les seuls administrateurs) ; la liste des logiciels vient
# du script généré, pas de ce fichier.
# =============================================================================

$script:NtlikeDeferredTaskName = 'PostSetupDeferred'
$script:NtlikeDeferredTaskPath = '\NTLike\'
$script:NtlikeDeferredTaskRegistered = $false
$script:NtlikeDeferredLastAttempt = $false
$script:NtlikeFirstLogonDone = $false

function Get-NtlikeStatePath {
    return (Join-Path $NtlikeRoot 'State\Deferred.json')
}

function Get-NtlikeDeferredState {
    # CleanupSince : report de la suppression des fichiers de réponses (SetupComplete) ; LogonSeen : première
    # ouverture de session constatée ensuite. Dates en ticks UTC (0 = inconnue).
    $state = @{ Attempts = 0; Cleanup = 'None'; CleanupSince = [long]0; LogonSeen = [long]0; Items = @() }
    $path = Get-NtlikeStatePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $state }
    try {
        $json = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($path))
        $state.Attempts = [int]$json.Attempts
        if ($json.Cleanup) { $state.Cleanup = [string]$json.Cleanup }
        if ($json.CleanupSince) { $state.CleanupSince = [long]$json.CleanupSince }
        if ($json.LogonSeen) { $state.LogonSeen = [long]$json.LogonSeen }
        $items = @()
        foreach ($entry in @($json.Items)) {
            if ($null -eq $entry) { continue }
            $items += @{ Key = [string]$entry.Key; Status = [string]$entry.Status; Reason = [string]$entry.Reason }
        }

        $state.Items = $items
    }
    catch {
        Write-NtlikeLog -Message ('État de report illisible ({0}) : il est réinitialisé.' -f $_.Exception.Message) -Level Warning
    }

    return $state
}

function Save-NtlikeDeferredState {
    param([Parameter(Mandatory = $true)][hashtable]$State)

    $path = Get-NtlikeStatePath
    $directory = Split-Path -Parent $path
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }

    $document = [ordered]@{
        Attempts = $State.Attempts
        Cleanup = $State.Cleanup
        CleanupSince = [long]$State.CleanupSince
        LogonSeen = [long]$State.LogonSeen
        Items = @($State.Items | ForEach-Object { [ordered]@{ Key = $_.Key; Status = $_.Status; Reason = $_.Reason } })
    }
    [System.IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $document -Depth 4), $script:NtlikeUtf8Bom)
}

function Get-NtlikeSystemAccountName {
    # Nom localisé du compte SYSTEM (ex. « AUTORITE NT\Système »), à partir de son SID.
    try {
        $sid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
        return $sid.Translate([System.Security.Principal.NTAccount]).Value
    }
    catch {
        return 'SYSTEM'
    }
}

function Register-NtlikeDeferredTask {
    # La tâche a pu se supprimer elle-même entre-temps.
    if ($script:NtlikeDeferredTaskRegistered -and (Get-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction SilentlyContinue)) { return }
    $scriptPath = Join-Path $NtlikeRoot 'Scripts\Deferred.ps1'
    if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
        throw ('Report impossible : {0} est absent.' -f $scriptPath)
    }

    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f $scriptPath
    $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments
    $atStartup = New-ScheduledTaskTrigger -AtStartup
    $atStartup.Delay = 'PT2M'
    $atLogOn = New-ScheduledTaskTrigger -AtLogOn
    $atLogOn.Delay = 'PT5M'
    $hourly = New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(30)) -RepetitionInterval (New-TimeSpan -Hours 1) -RepetitionDuration (New-TimeSpan -Days 3)
    $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
    $null = Register-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -Action $action -Trigger @($atStartup, $atLogOn, $hourly) -Principal $principal -Settings $settings -Force
    $script:NtlikeDeferredTaskRegistered = $true
    Write-NtlikeLog -Message ('Tâche planifiée {0}{1} enregistrée (SYSTEM).' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName)
}

function Register-NtlikeAdministratorRetry {
    <#
    .SYNOPSIS
        Ajoute des comptes du domaine aux administrateurs locaux au prochain démarrage : avant le redémarrage qui suit la
        jonction, Windows ne résout pas toujours leurs noms. La tâche SYSTEM attend le domaine jusqu'à dix minutes et se supprime
        une fois tous les comptes ajoutés, ou au bout de sept jours.
    #>
    param([Parameter(Mandatory = $true)][string[]]$Members)

    $text = @'
param([string]$LogPath)
for ($try = 1; ($remaining.Count -gt 0) -and ($try -le 20); $try++) {
    if ($try -gt 1) { Start-Sleep -Seconds 30 }
    $remaining = @(foreach ($member in $remaining) {
        $text = "$member ajouté aux administrateurs locaux."
        try { $null = Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $member -ErrorAction Stop }
        catch {
            if ($_.FullyQualifiedErrorId -like 'MemberExists*') { $text = "$member est déjà administrateur local." }
            else {
                $member
                $text = ''
                if ($try -eq 20) { $text = "Impossible d'ajouter $member aux administrateurs locaux : $($_.Exception.Message)" }
            }
        }
        if ($text) { try { [System.IO.File]::AppendAllText($LogPath, ('{0:yyyy-MM-dd HH:mm:ss} {1}{2}' -f (Get-Date), $text, "`r`n"), [System.Text.Encoding]::UTF8) } catch { } }
    })
}
if ($remaining.Count -eq 0) {
    Unregister-ScheduledTask -TaskName 'LocalAdministrators' -TaskPath '\NTLike\' -Confirm:$false
    Remove-Item -LiteralPath $PSCommandPath -Force
}
'@
    try {
        $quoted = @($Members | ForEach-Object { "'" + [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($_) + "'" })
        $text = $text.Replace('param([string]$LogPath)', ('param([string]$LogPath)' + "`r`n" + '$remaining = @(' + ($quoted -join ', ') + ')'))
        $scriptPath = Join-Path $NtlikeRoot 'Scripts\LocalAdministrators.ps1'
        [System.IO.File]::WriteAllText($scriptPath, $text, $script:NtlikeUtf8Bom)
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -LogPath "{1}"' -f $scriptPath, (Join-Path $NtlikeLogDir 'LocalAdministrators.log')
        $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments
        $trigger = New-ScheduledTaskTrigger -AtStartup
        $trigger.EndBoundary = (Get-Date).AddDays(7).ToString('s')
        $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -DeleteExpiredTaskAfter (New-TimeSpan -Hours 1)
        $null = Register-ScheduledTask -TaskName 'LocalAdministrators' -TaskPath '\NTLike\' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force
        Write-NtlikeLog -Message ('Administrateurs locaux : nouvel essai après le redémarrage pour {0}.' -f ($Members -join ', '))
    }
    catch {
        Write-NtlikeLog -Message ('Administrateurs locaux : nouvel essai impossible à préparer ({0}).' -f $_.Exception.Message) -Level Warning
    }
}

function Start-NtlikeDeferredTask {
    # Fin de la première session : les copies du fichier de réponses (mots de passe) partent aussitôt, sans attendre le
    # prochain horaire de la tâche. Le verrou de FirstLogon.ps1 doit être rendu avant.
    try {
        if (-not (Get-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction SilentlyContinue)) { return }
        Start-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction Stop
    }
    catch {
        Write-NtlikeLog -Message ('Tâche planifiée {0}{1} non démarrée : {2}' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName, $_.Exception.Message) -Level Warning
    }
}

function Unregister-NtlikeDeferredTask {
    try {
        Unregister-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -Confirm:$false -ErrorAction Stop
        Write-NtlikeLog -Message ('Tâche planifiée {0}{1} supprimée.' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName)
    }
    catch {
        Write-NtlikeLog -Message ('Suppression de la tâche planifiée impossible : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Add-NtlikeDeferredItem {
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [string]$Reason
    )

    Register-NtlikeDeferredTask
    $state = Get-NtlikeDeferredState
    $existing = @($state.Items | Where-Object { $_.Key -eq $Key })
    if ($existing.Count -gt 0) {
        $existing[0].Status = 'Pending'
        $existing[0].Reason = $Reason
    }
    else {
        $state.Items = @($state.Items) + @(@{ Key = $Key; Status = 'Pending'; Reason = $Reason })
    }

    Save-NtlikeDeferredState -State $state
}

function Get-NtlikePendingDeferredKeys {
    $state = Get-NtlikeDeferredState
    return @($state.Items | Where-Object { $_.Status -eq 'Pending' } | ForEach-Object { $_.Key })
}

function Get-NtlikeAnswerFiles {
    # Copies connues du fichier de réponses (dont celle désignée par HKLM\SYSTEM\Setup!UnattendFile).
    $files = New-Object System.Collections.Generic.List[string]
    $files.Add((Join-Path $env:SystemRoot 'Panther\unattend.xml'))
    $files.Add((Join-Path $env:SystemRoot 'Panther\unattend-original.xml'))
    $files.Add((Join-Path $env:SystemRoot 'Panther\Unattend\unattend.xml'))
    $files.Add((Join-Path $env:SystemRoot 'Panther\Unattend\autounattend.xml'))
    $files.Add((Join-Path $env:SystemRoot 'System32\Sysprep\unattend.xml'))
    $files.Add((Join-Path $env:SystemDrive 'unattend.xml'))
    $files.Add((Join-Path $env:SystemDrive 'autounattend.xml'))
    try {
        $pointer = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name 'UnattendFile' -ErrorAction Stop).UnattendFile
        if ($pointer) {
            $expanded = [Environment]::ExpandEnvironmentVariables([string]$pointer)
            if (([System.IO.Path]::GetExtension($expanded) -eq '.xml') -and (-not $files.Contains($expanded))) { $files.Add($expanded) }
        }
    }
    catch { }

    return $files.ToArray()
}

function Get-NtlikeUserProfile {
    # Profils des utilisateurs réels (ni spéciaux, ni comptes temporaires de l'OOBE) ; lève une exception si la liste
    # est illisible.
    return @(Get-CimInstance -ClassName Win32_UserProfile -ErrorAction Stop | Where-Object {
            (-not $_.Special) -and ($_.SID -like 'S-1-5-21-*') -and ($_.LocalPath -notlike '*\defaultuser*')
        })
}

function Test-NtlikeLogonSince {
    <#
    .SYNOPSIS
        Vrai si un utilisateur réel a ouvert une session depuis $SinceTicks (UTC) : profil créé ou utilisé depuis
        cette date. Sans date (0), l'existence d'un profil d'utilisateur réel suffit. Un profil présent dans l'image
        (ex. Administrateur du mode audit) ne compte donc pas tant qu'il n'est pas utilisé.
    #>
    param([long]$SinceTicks)

    try {
        $since = New-Object System.DateTime($SinceTicks, ([System.DateTimeKind]::Utc))
        foreach ($entry in @(Get-NtlikeUserProfile)) {
            if ($SinceTicks -le 0) { return $true }
            if (($null -ne $entry.LastUseTime) -and ($entry.LastUseTime.ToUniversalTime() -gt $since)) { return $true }
            try {
                if ((Get-Item -LiteralPath $entry.LocalPath -Force -ErrorAction Stop).CreationTimeUtc -gt $since) { return $true }
            }
            catch { }
        }
    }
    catch { }

    return $false
}

function Test-NtlikeFirstLogonPending {
    <#
    .SYNOPSIS
        Vrai tant que la première ouverture de session peut encore dépendre du fichier de réponses.
    .DESCRIPTION
        Seules comptent les copies qui contiennent des commandes de première ouverture de session (FirstLogonCommands,
        LogonCommands) ou une ouverture de session automatique (AutoLogon). Dans ce cas, la suppression attend :
          - en SetupComplete (contexte System), toujours : la première ouverture de session n'a pas encore eu lieu ;
          - qu'un utilisateur réel ait ouvert une session depuis le report (date notée dans l'état) ;
          - que FirstLogon.ps1 ne soit plus en cours d'exécution ;
          - si une copie lance FirstLogon.ps1 (dernière commande, ordre 1000) : son témoin, ou au plus
            $script:NtlikeFirstLogonGraceHours heures (valeur générée) après l'ouverture de session constatée ; le
            témoin manque aussi quand FirstLogon.ps1 a échoué sans élévation, d'où cette attente bornée.
        Les copies sont ainsi supprimées après la dernière commande de la première ouverture de session.
        Met à jour $State.LogonSeen à la première ouverture de session constatée.
    #>
    param([Parameter(Mandatory = $true)][hashtable]$State)

    $hasCommands = $false
    $launchesFirstLogon = $false
    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try {
            $text = [System.IO.File]::ReadAllText($file)
            if ($text -match '<(FirstLogonCommands|LogonCommands|AutoLogon)\b') { $hasCommands = $true }
            if ($text -match 'FirstLogon\.ps1') { $launchesFirstLogon = $true }
        }
        catch { }
    }

    if (-not $hasCommands) { return $false }
    if ($script:NtlikeContext -eq 'System') { return $true }
    if (Test-NtlikeMutexInUse -Name 'NTLike-FirstLogon') { return $true }
    if ([long]$State.LogonSeen -le 0) {
        if (-not (Test-NtlikeLogonSince -SinceTicks ([long]$State.CleanupSince))) { return $true }
        $State.LogonSeen = [DateTime]::UtcNow.Ticks
        Write-NtlikeLog -Message 'Première ouverture de session constatée.'
    }

    if ($launchesFirstLogon -and (-not (Test-Path -LiteralPath $script:NtlikeFirstLogonMarker -PathType Leaf))) {
        $elapsed = [DateTime]::UtcNow - (New-Object System.DateTime(([long]$State.LogonSeen), ([System.DateTimeKind]::Utc)))
        if ($elapsed.TotalHours -lt $script:NtlikeFirstLogonGraceHours) { return $true }
        Write-NtlikeLog -Message ('Témoin de FirstLogon.ps1 absent {0} heures après l''ouverture de session : suppression quand même.' -f $script:NtlikeFirstLogonGraceHours) -Level Warning
    }

    return $false
}

function Remove-NtlikeAnswerFiles {
    <#
    .SYNOPSIS
        Supprime les copies du fichier de réponses (secrets) ; reportée tant que la première ouverture de session en
        dépend encore (la tâche planifiée de report réessaie au démarrage, à l'ouverture de session et toutes les
        heures). Dans Deferred.ps1, l'état chargé ($script:NtlikeDeferredState) est mis à jour puis enregistré par
        l'appelant.
    #>
    $state = $null
    if ($script:NtlikeContext -eq 'Deferred') { $state = $script:NtlikeDeferredState }
    if ($null -eq $state) { $state = Get-NtlikeDeferredState }
    if (Test-NtlikeFirstLogonPending -State $state) {
        if ($script:NtlikeContext -eq 'System') {
            Register-NtlikeDeferredTask
            $state.Cleanup = 'Pending'
            # Après un redémarrage intermédiaire, une session a pu s'ouvrir avant cette étape : la phase compte depuis son début.
            if ([long]$state.CleanupSince -le 0) {
                $state.CleanupSince = [DateTime]::UtcNow.Ticks
                if ($script:NtlikeRestartCount -gt 0) { $state.CleanupSince = $script:NtlikeStartTime.ToUniversalTime().Ticks }
            }
            Save-NtlikeDeferredState -State $state
        }

        Set-NtlikeStepStatus -Status 'Deferred' -Message 'première ouverture de session en attente'
        Write-NtlikeLog -Message 'Suppression des fichiers de réponses reportée après la première ouverture de session.' -Level Warning
        return $false
    }

    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-NtlikePath -Path $file }
    }

    return $true
}

function Remove-NtlikeSoftwarePayload {
    # Supprime les dossiers Software\<clé> (sauf ceux encore reportés), puis Software s'il est vide.
    param([string[]]$Keys)

    $pending = @(Get-NtlikePendingDeferredKeys)
    foreach ($key in @($Keys)) {
        if (-not $key) { continue }
        if ($pending -contains $key) {
            Write-NtlikeLog -Message ('Conservé (reporté) : Software\{0}' -f $key)
            continue
        }

        Remove-NtlikePath -Path (Join-Path $NtlikeRoot ('Software\' + $key))
    }

    Remove-NtlikeEmptyDirectory -Path (Join-Path $NtlikeRoot 'Software')
}

function Remove-NtlikePayloadFiles {
    # Supprime des fichiers ou dossiers de la charge utile (chemins relatifs à $NtlikeRoot).
    param([string[]]$Paths)

    foreach ($relative in @($Paths)) {
        if ($relative) { Remove-NtlikePath -Path (Join-Path $NtlikeRoot $relative) }
    }

    Remove-NtlikeEmptyDirectory -Path (Join-Path $NtlikeRoot 'Scripts\Custom')
}

function Remove-NtlikeSecrets {
    # Supprime Scripts\Secrets ; les arguments secrets des logiciels encore reportés restent jusqu'à leur installation.
    $folder = Join-Path $NtlikeRoot 'Scripts\Secrets'
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) { return }
    $kept = @()
    foreach ($key in @(Get-NtlikePendingDeferredKeys)) {
        $item = $script:NtlikeSoftware[$key]
        if ($item -and $item.SecretFile) { $kept += (Split-Path -Leaf (Join-Path $NtlikeRoot $item.SecretFile)) }
    }

    if ($kept.Count -eq 0) {
        Remove-NtlikePath -Path $folder
        return
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $folder -Force)) {
        if ($kept -notcontains $file.Name) { Remove-NtlikePath -Path $file.FullName }
    }
}

function Complete-NtlikeFirstLogon {
    # Fin de la phase FirstLogon : témoin (sauf échecs sans élévation, à rejouer) et suppression des arguments secrets.
    param([string]$RetryMessage)

    $failed = @($script:NtlikeSteps.ToArray() | Where-Object { $_.Status -eq 'Failed' })
    $elevated = Test-NtlikeElevated
    if ($elevated -or ($failed.Count -eq 0)) {
        Set-NtlikeRunMarker -Path $script:NtlikeRunMarker
        Remove-NtlikePath -Path (Join-Path $NtlikeRoot 'Scripts\LogonSecrets')
        $script:NtlikeFirstLogonDone = $elevated
    }
    else {
        Write-NtlikeLog -Message $RetryMessage -Level Warning
    }
}

function Invoke-NtlikeRestart {
    # Redémarrage différé de 30 s (SetupComplete se termine avant) si demandé ; jamais hors du contexte SYSTEM.
    if (-not ($script:NtlikeRebootWhenDone -or $script:NtlikeRebootRequested)) {
        Write-NtlikeLog -Message 'Aucun redémarrage demandé.'
        return
    }

    if ($script:NtlikeContext -ne 'System') {
        Write-NtlikeLog -Message 'Un redémarrage est nécessaire ; il n''est pas lancé automatiquement dans ce contexte.' -Level Warning
        return
    }

    Invoke-NtlikeShutdown -Comment 'NTLike: redemarrage apres la post-installation'
    # FirstLogon.ps1 ne commence rien avant ce redémarrage.
    Set-NtlikeRunMarker -Path (Get-NtlikeFinalRestartPath)
}
