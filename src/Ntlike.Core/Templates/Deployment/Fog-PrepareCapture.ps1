<#
.SYNOPSIS
    Prépare la machine de référence pour une capture FOG, puis lance sysprep.
.DESCRIPTION
    @@HEADER@@

    À lancer depuis une console PowerShell élevée, dans la session d'un administrateur : sysprep n'est pas pris en charge
    sous le compte système (snapin FOG, tâche planifiée SYSTEM, SetupComplete.cmd).
.PARAMETER CreateCaptureTask
    Crée la tâche de capture de cet ordinateur dans FOG (hôte retrouvé par son adresse MAC, image associée ou créée
    d'après fog-image.json, aucune tâche active).
.PARAMETER Force
    N'attend pas de confirmation si la MAC principale de l'hôte FOG n'est pas sur cet ordinateur.
.PARAMETER FogServer
    URL de l'interface web FOG (ex. https://fog.exemple.local/fog).
.PARAMETER ImageName
    Image FOG qui recevra la capture.
.PARAMETER AllowInsecureHttp
    Autorise l'envoi du jeton d'API en HTTP (déconseillé ; FOG 1.8 le refuse sauf configuration du serveur).
.PARAMETER CaFingerprint
    Empreinte SHA-256 de l'autorité de FOG (FOG Configuration > Certificates, ligne Root), si Windows ne la reconnaît pas.
.PARAMETER IgnoreCertificateErrors
    Accepte tout certificat du serveur FOG (déconseillé ; sans effet avec une autorité).
.PARAMETER Reboot
    Redémarre au lieu d'arrêter la machine après sysprep (démarrage PXE en premier requis).
.PARAMETER SkipSysprep
    Prépare le client FOG (et la tâche) sans lancer sysprep.
.PARAMETER AnswerFile
    Fichier de réponses passé à sysprep ; par défaut celui du kit.
.EXAMPLE
    powershell.exe -ExecutionPolicy Bypass -File .\prepare-capture.ps1 -CreateCaptureTask
#>
[CmdletBinding()]
param(
    [switch]$CreateCaptureTask,
    [switch]$Force,
    [string]$FogServer = @@FOG_SERVER@@,
    [string]$ImageName = @@FOG_IMAGE@@,
    [switch]$AllowInsecureHttp = @@ALLOW_HTTP@@,
    [string]$CaFingerprint = @@CA_FINGERPRINT@@,
    [switch]$IgnoreCertificateErrors = @@IGNORE_CERTIFICATE@@,
    [switch]$Reboot,
    [switch]$SkipSysprep,
    [string]$AnswerFile = ''
)

$ErrorActionPreference = 'Stop'
$PresetName = @@PRESET_NAME@@
$DelayClient = @@DELAY_CLIENT@@
$AnswerFileIsSensitive = @@ANSWER_SENSITIVE@@
$CleanAnswerFiles = @@CLEAN_ANSWER_FILES@@
$CloneScript = Join-Path $PSScriptRoot @@CLONE_SCRIPT@@
$CaFile = @@CA_FILE@@
$ModelDrivers = @@MODEL_DRIVERS@@

# Lignes ajoutées à SetupComplete.cmd, exécutées aussi par la tâche des clones ; vrai si elle lance aussi le script des clones.
$script:CloneLines = @()
$script:CloneCleanup = $false

# Copies connues d'un fichier de réponses (programme d'installation de Windows, sysprep).
$AnswerFileCopies = @(
    '%SystemRoot%\Panther\unattend.xml'
    '%SystemRoot%\Panther\unattend-original.xml'
    '%SystemRoot%\Panther\Unattend\unattend.xml'
    '%SystemRoot%\Panther\Unattend\autounattend.xml'
    '%SystemRoot%\System32\Sysprep\unattend.xml'
    '%SystemDrive%\unattend.xml'
    '%SystemDrive%\autounattend.xml'
)
if ([string]::IsNullOrWhiteSpace($AnswerFile)) {
    $AnswerFile = Join-Path $PSScriptRoot @@SYSPREP_FILE@@
}

function Write-NtlikeStep {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('Info', 'Warning')][string]$Level = 'Info'
    )
    if ($Level -eq 'Warning') { Write-Warning $Message } else { Write-Host ('[NTLike] ' + $Message) }
}

function Test-NtlikeAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-NtlikeLocalSystem {
    # S-1-5-18 : compte système local (snapin FOG, tâche planifiée SYSTEM, SetupComplete.cmd). Il est aussi administrateur.
    return ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18')
}

function Test-NtlikeTrue {
    param($Value)
    if ($null -eq $Value) { return $false }
    if ($Value -is [bool]) { return $Value }
    return @('1', 'true', 'yes') -contains ([string]$Value).Trim().ToLowerInvariant()
}

function Get-NtlikeLocalMacs {
    $macs = @()
    foreach ($adapter in @(Get-CimInstance -ClassName Win32_NetworkAdapter -Filter 'PhysicalAdapter = True' -ErrorAction SilentlyContinue)) {
        if ($null -ne $adapter -and $adapter.MACAddress) {
            $macs += $adapter.MACAddress.ToLowerInvariant().Replace('-', ':')
        }
    }
    return @($macs | Select-Object -Unique)
}

function ConvertFrom-NtlikeSecureString {
    param([Parameter(Mandatory = $true)][Security.SecureString]$Value)
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

@@SERVER_CERTIFICATE@@

function Read-NtlikeFogResponse {
    param([Parameter(Mandatory = $true)][Net.WebResponse]$Response)
    try {
        $reader = New-Object IO.StreamReader($Response.GetResponseStream(), [Text.Encoding]::UTF8)
        return $reader.ReadToEnd()
    }
    finally { $Response.Close() }
}

function Invoke-NtlikeFogApi {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Route,
        [object]$Body = $null
    )
    $request = New-NtlikeFogRequest -Uri ($script:FogApiBase + $Route) -Check $script:FogCheck
    $request.Method = $Method.ToUpperInvariant()
    $request.Accept = 'application/json, application/problem+json'
    $request.Headers['Authorization'] = 'Bearer ' + $script:FogToken
    try {
        if ($null -ne $Body) {
            if ($Method -eq 'Post') { $request.Headers['Idempotency-Key'] = [Guid]::NewGuid().ToString() }
            $bytes = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress))
            $request.ContentType = 'application/json; charset=utf-8'
            $request.ContentLength = $bytes.Length
            $stream = $request.GetRequestStream()
            # Fermer un corps incomplet lèverait une autre erreur, qui cacherait celle-ci.
            try { $stream.Write($bytes, 0, $bytes.Length) } catch { $request.Abort(); throw }
            $stream.Close()
        }
        $text = Read-NtlikeFogResponse $request.GetResponse()
        if ([string]::IsNullOrWhiteSpace($text)) { return $null }
        return ($text | ConvertFrom-Json)
    }
    catch {
        # PowerShell enveloppe les exceptions de .NET : la réponse du serveur est dans la WebException.
        $message = $_.Exception.GetBaseException().Message
        $response = $null
        for ($failure = $_.Exception; $null -ne $failure; $failure = $failure.InnerException) {
            if ($failure -is [Security.Authentication.AuthenticationException]) {
                $message = 'certificat du serveur refusé ; donnez l''empreinte de l''autorité de FOG avec -CaFingerprint (FOG Configuration > Certificates, ligne Root).'
            }
            if ($failure -is [Net.WebException] -and $null -ne $failure.Response) { $response = $failure.Response }
        }
        if ($null -ne $response) {
            try {
                $problem = Read-NtlikeFogResponse $response | ConvertFrom-Json
                if ($null -ne $problem -and $problem.title) { $message = '{0} ({1}) : {2}' -f $problem.title, $problem.code, $problem.detail }
            }
            catch {
                Write-Verbose 'Corps de la réponse d''erreur illisible.'
            }
        }
        throw ('API FOG, {0} {1} : {2}' -f $Method.ToUpperInvariant(), $Route, $message)
    }
}

function Get-NtlikeFogList {
    param([Parameter(Mandatory = $true)][string]$Route)

    # Reconstituer les pages sur la route initiale, sans envoyer le jeton à une URL fournie par le serveur.
    $next = $Route
    $offset = 0
    $separator = if ($Route.Contains('?')) { '&' } else { '?' }
    for ($page = 0; $page -lt 1000; $page++) {
        $result = Invoke-NtlikeFogApi -Method Get -Route $next
        if ($result.data -isnot [array]) { throw ('FOG ne confirme pas la liste demandée pour ' + $Route) }
        foreach ($row in $result.data) {
            if ($null -eq $row) { throw ('La liste FOG contient une ligne vide pour ' + $Route) }
            $row
        }
        if (-not $result.links.next) { return }
        if ($result.data.Count -eq 0 -or $null -eq $result.page.start -or [int]$result.page.start -ne $offset) { break }
        $offset += $result.data.Count
        $next = $Route + $separator + 'start=' + $offset
    }
    throw ('Liste FOG incomplète pour ' + $Route + '. Vérifiez la pagination du serveur.')
}

function Confirm-NtlikeFogHost {
    # L'hôte trouvé peut être celui d'un autre poste, qui a prêté sa station d'accueil.
    param([Parameter(Mandatory = $true)][object]$FogHost)
    Write-NtlikeStep ('La MAC principale de l''hôte FOG « {0} » ({1}) n''est pas sur cet ordinateur.' -f $FogHost.name, $FogHost.primac) -Level Warning
    if ($Force) { return }
    try { $answer = Read-Host ('Capturer cet ordinateur sous l''hôte « {0} » ? (o/N)' -f $FogHost.name) }
    catch { throw 'Confirmation impossible dans cette console : relancez avec -Force.' }
    if ($answer -notmatch '^\s*o(ui)?\s*$') { throw 'Capture abandonnée : rien n''a été modifié dans FOG.' }
}

function Set-NtlikeFogStorageGroup {
    # FOG met toute nouvelle image dans son premier groupe, et capture dans le groupe principal de l'image.
    param(
        [Parameter(Mandatory = $true)][int]$ImageId,
        [Parameter(Mandatory = $true)][int]$GroupId
    )
    $route = 'imageassociation?filter=' + [Uri]::EscapeDataString('imageID=' + $ImageId)
    $refused = 'FOG ne confirme pas le groupe de stockage n° {0} comme groupe principal de l''image.' -f $GroupId
    $rows = @(Get-NtlikeFogList -Route $route | Where-Object { [int]$_.imageID -eq $ImageId })
    if (@($rows | Where-Object { [int]$_.storagegroupID -eq $GroupId }).Count -eq 0) {
        Invoke-NtlikeFogApi -Method Put -Route 'image/join' -Body @{ ids = @($ImageId); storagegroups = @($GroupId) } | Out-Null
        $rows = @(Get-NtlikeFogList -Route $route | Where-Object { [int]$_.imageID -eq $ImageId })
    }

    # Le nouveau groupe est confirmé avant que l'ancien ne perde son rôle.
    foreach ($primary in @($true, $false)) {
        foreach ($row in $rows) {
            if (([int]$row.storagegroupID -eq $GroupId) -ne $primary -or (Test-NtlikeTrue $row.primary) -eq $primary) { continue }
            Invoke-NtlikeFogApi -Method Put -Route ('imageassociation/' + [int]$row.id) -Body @{ primary = [int]$primary } | Out-Null
        }
        $rows = @(Get-NtlikeFogList -Route $route | Where-Object { [int]$_.imageID -eq $ImageId })
        $main = @($rows | Where-Object { Test-NtlikeTrue $_.primary } | ForEach-Object { [int]$_.storagegroupID })
        if ($main -notcontains $GroupId) { throw $refused }
    }
    if ($main.Count -ne 1) { throw $refused }
}

function New-NtlikeFogCaptureTask {
    if ([string]::IsNullOrWhiteSpace($FogServer)) { throw 'URL du serveur FOG manquante (paramètre -FogServer).' }
    $server = $FogServer.Trim().TrimEnd('/')
    if ($server -match '/api/v1$') { $server = $server.Substring(0, $server.Length - 7) }
    if ($server -notmatch '^https://' -and -not $AllowInsecureHttp) {
        throw 'L''API de FOG exige HTTPS pour transmettre un jeton (FOG 1.8 refuse les identifiants en HTTP) : utilisez une URL https:// ou -AllowInsecureHttp.'
    }
    if ($server -notmatch '^https://') {
        Write-NtlikeStep 'Le jeton d''API FOG va transiter en clair (HTTP).' -Level Warning
    }

    $script:FogApiBase = $server + '/api/v1/'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $script:FogCheck = $null
    if ($server -match '^https://') {
        $authority = ''
        if ($CaFile) { $authority = Join-Path $PSScriptRoot $CaFile }
        if ($CaFingerprint -or $authority) {
            $script:FogCheck = New-NtlikeFogCertificateCheck -Server $server -Fingerprint $CaFingerprint -CertificateFile $authority
        }
        elseif ($IgnoreCertificateErrors) {
            Write-NtlikeStep 'Certificat du serveur FOG non vérifié.' -Level Warning
            $script:FogCheck = New-NtlikeFogCertificateCheck -Server $server -AcceptAny
        }
    }
    $script:FogToken = $env:NTLIKE_FOG_TOKEN
    if ([string]::IsNullOrWhiteSpace($script:FogToken)) {
        $script:FogToken = ConvertFrom-NtlikeSecureString (Read-Host -AsSecureString 'Jeton d''API FOG (Administration > API > API Tokens)')
    }
    if ([string]::IsNullOrWhiteSpace($script:FogToken)) { throw 'Jeton d''API FOG manquant.' }

    try {
        # Contrôler toutes les cartes avant de modifier la fiche ou de créer une image.
        $macs = @(Get-NtlikeLocalMacs)
        $found = @()
        foreach ($mac in $macs) {
            if ($mac -notmatch '^[0-9a-f][02468ace](:[0-9a-f]{2}){5}$' -or $mac -eq '00:00:00:00:00:00') { continue }
            $route = 'macaddressassociation?filter=' + [Uri]::EscapeDataString('mac=' + $mac)
            foreach ($row in @(Get-NtlikeFogList -Route $route)) {
                if (([string]$row.mac).Replace('-', ':') -ne $mac -or (Test-NtlikeTrue $row.pending) -or (Test-NtlikeTrue $row.imageIgnore)) { continue }
                if ([int]$row.hostID -le 0) { throw ('Adresse MAC sans hôte FOG valide, ' + $mac) }
                $found += [pscustomobject]@{ HostId = [int]$row.hostID; Mac = $mac; Primary = Test-NtlikeTrue $row.primary }
            }
        }
        $hosts = @($found | Select-Object -ExpandProperty HostId -Unique)
        if ($hosts.Count -gt 1) {
            # Comme FOG au démarrage PXE : l'hôte dont la MAC principale est sur cet ordinateur (station d'accueil inscrite ailleurs).
            $hosts = @($found | Where-Object { $_.Primary } | Select-Object -ExpandProperty HostId -Unique)
            if ($hosts.Count -ne 1) {
                throw 'Les adresses MAC de cet ordinateur correspondent à plusieurs hôtes FOG. Vérifiez les cartes et les stations d''accueil.'
            }
        }
        if ($hosts.Count -eq 0) {
            throw ('Aucune adresse MAC utilisable pour la capture FOG ({0}). Vérifiez l''inscription et les adresses ignorées ou en attente.' -f ($macs -join ', '))
        }
        $hostId = $hosts[0]
        $fogHost = Invoke-NtlikeFogApi -Method Get -Route ('host/' + $hostId)
        if ([int]$fogHost.id -ne $hostId -or (Test-NtlikeTrue $fogHost.pending)) {
            throw 'FOG ne confirme pas l''hôte demandé. Vérifiez son identifiant et son approbation.'
        }
        Write-NtlikeStep ('Hôte FOG : {0} (n° {1}).' -f $fogHost.name, $hostId)
        foreach ($task in @(Get-NtlikeFogList -Route 'task/current')) {
            if ([int]$task.hostID -eq $hostId) {
                throw ('L''hôte a déjà une tâche active (n° {0}). Annulez-la dans FOG ou attendez sa fin.' -f $task.id)
            }
        }
        $matched = @($found | Where-Object { $_.HostId -eq $hostId } | Select-Object -ExpandProperty Mac)
        if ($fogHost.primac -and $matched -notcontains ([string]$fogHost.primac).Replace('-', ':')) {
            Confirm-NtlikeFogHost $fogHost
        }

        # FOG peut retourner d’autres lignes lors d’une recherche par nom.
        $route = 'image?filter=' + [Uri]::EscapeDataString('name=' + $ImageName)
        $images = @(Get-NtlikeFogList -Route $route | Where-Object { $_.name -eq $ImageName })
        if ($images.Count -gt 1) { throw ('Plusieurs images FOG portent le nom « {0} ».' -f $ImageName) }
        $image = $images[0]
        $definition = $null
        $definitionPath = Join-Path $PSScriptRoot 'fog-image.json'
        if (Test-Path -LiteralPath $definitionPath) { $definition = Get-Content -LiteralPath $definitionPath -Raw -Encoding UTF8 | ConvertFrom-Json }

        # Le groupe du preset vaut pour son image, déjà connue ou non.
        $groupId = 0
        if ($null -ne $definition -and $definition.storagegroups -and ($null -eq $image -or $definition.name -eq $ImageName)) {
            $groupId = [int]@($definition.storagegroups)[0]
        }
        if ($null -eq $image) {
            if ($null -eq $definition) { throw ('Image FOG « {0} » introuvable.' -f $ImageName) }
            $definition | Add-Member -NotePropertyName 'name' -NotePropertyValue $ImageName -Force
            $image = Invoke-NtlikeFogApi -Method Post -Route 'image' -Body $definition
        }
        if ([int]$image.id -le 0 -or $image.name -ne $ImageName) {
            throw ('FOG ne confirme pas le nom et l''identifiant de l''image « {0} ».' -f $ImageName)
        }
        if (Test-NtlikeTrue $image.protected) { throw ('L''image FOG « {0} » est protégée.' -f $ImageName) }
        if ($null -ne $image.PSObject.Properties['isEnabled'] -and -not (Test-NtlikeTrue $image.isEnabled)) {
            throw ('L''image FOG « {0} » est désactivée.' -f $ImageName)
        }
        if ($groupId -gt 0) { Set-NtlikeFogStorageGroup -ImageId ([int]$image.id) -GroupId $groupId }
        if ([int]$fogHost.imageID -ne [int]$image.id) {
            Invoke-NtlikeFogApi -Method Put -Route ('host/' + $hostId) -Body @{ imageID = [int]$image.id } | Out-Null
            $confirmed = Invoke-NtlikeFogApi -Method Get -Route ('host/' + $hostId)
            if ([int]$confirmed.id -ne $hostId -or [int]$confirmed.imageID -ne [int]$image.id) {
                throw 'FOG ne confirme pas l''association de la bonne image à cet hôte. Vérifiez sa fiche avant de relancer.'
            }
            Write-NtlikeStep ('Image « {0} » associée à l''hôte.' -f $ImageName)
        }

        # Une réponse HTTP réussie sans tâche ne doit pas déclencher sysprep.
        $created = Invoke-NtlikeFogApi -Method Post -Route ('host/' + $hostId + '/task') -Body @{ taskTypeID = 2; taskName = 'Capture NTLike' }
        $tasks = @($created.tasks)
        if ($tasks.Count -ne 1 -or [int]$tasks[0].id -le 0) {
            throw 'FOG ne confirme pas la création de la tâche de capture. Vérifiez les tâches actives avant de relancer.'
        }
        $taskId = $tasks[0].id
        Write-NtlikeStep ('Tâche de capture créée (n° {0}) : au prochain démarrage PXE, FOG capturera le disque.' -f $taskId)
    }
    finally {
        $script:FogToken = $null
    }
}

function Add-NtlikeSetupCompleteCommands {
    # Ajoute des lignes à SetupComplete.cmd, une seule fois par étiquette (ASCII : elle est écrite dans le fichier).
    param(
        [Parameter(Mandatory = $true)][string]$Label,
        [Parameter(Mandatory = $true)][string[]]$Lines,
        [switch]$SetupCompleteOnly
    )
    if (-not $SetupCompleteOnly) { $script:CloneLines += $Lines }
    $directory = Join-Path $env:SystemRoot 'Setup\Scripts'
    $path = Join-Path $directory 'SetupComplete.cmd'
    $marker = 'rem NTLike : ' + $Label
    New-Item -ItemType Directory -Path $directory -Force | Out-Null

    # Latin-1 : chaque octet du fichier existant est relu puis réécrit tel quel, quelle que soit sa page de codes.
    $encoding = [Text.Encoding]::GetEncoding(28591)
    $existing = ''
    if (Test-Path -LiteralPath $path) { $existing = $encoding.GetString([IO.File]::ReadAllBytes($path)) }
    if ($existing.Contains($marker)) {
        Write-NtlikeStep ('SetupComplete.cmd contient déjà les lignes « ' + $Label + ' ».')
        return
    }

    $block = $marker + "`r`n" + ($Lines -join "`r`n") + "`r`n"
    if ($existing.Length -eq 0) {
        $updated = '@echo off' + "`r`n" + $block
    }
    else {
        # Rien n'est exécuté après « exit » : le bloc est placé avant la ligne qui termine le fichier (celui de NTLike finit ainsi).
        $before = $existing
        $after = ''
        $end = [regex]::Match($existing, '(?im)^[ \t]*@?(?:exit\b|goto[ \t]*:[ \t]*eof\b)[^\r\n]*\s*\z')
        if ($end.Success) {
            $before = $existing.Substring(0, $end.Index)
            $after = $existing.Substring($end.Index)
        }

        if ($before -match '(?im)^[ \t]*@?(?:exit|shutdown|wpeutil)\b') {
            Write-NtlikeStep ($path + ' contient exit ou shutdown avant sa dernière ligne : vérifiez que les lignes « ' + $Label + ' » seront exécutées.') -Level Warning
        }

        if ($before.Length -gt 0 -and -not $before.EndsWith("`n")) { $before += "`r`n" }
        $updated = $before + $block + $after
    }

    [IO.File]::WriteAllBytes($path, $encoding.GetBytes($updated))
}

function Register-NtlikeCloneTask {
    # Windows n'exécute pas SetupComplete.cmd avec une clé OEM, sauf sur les éditions Entreprise et Server : une tâche SYSTEM
    # exécute aussi ces lignes au premier démarrage du clone, une fois l'installation terminée. Les exécuter deux fois ne change rien.
    # Le script des clones passe d'abord : il attend cette fin, puis revient à chaque démarrage, une demi-heure après une
    # ouverture de session et toutes les heures ensuite, jusqu'à ce que rien ne reste à faire (code 0). La tâche se supprime alors.
    if (($script:CloneLines.Count -eq 0) -and (-not $script:CloneCleanup) -and (-not $ModelDrivers)) { return }
    $task = '\NTLike\CloneSetup'
    $directory = Join-Path $env:SystemRoot 'Setup\Scripts'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $path = Join-Path $directory 'NTLikeClone.cmd'
    $content = @(
        '@echo off'
        'rem NTLike : lignes de SetupComplete.cmd, que Windows ignore avec une cle OEM, puis nettoyage du fichier de reponses'
        'set "NTL_CODE=0"'
    ) + @(
        # Pilotes déposés par FOG d'après le modèle : sans attendre la fin de l'installation, qui peut demander le réseau.
        if ($ModelDrivers) { $ModelDrivers }
    ) + @(
        ('if exist "%~dpn0.ps1" ' + $ClonePowerShell + ' -File "%~dpn0.ps1" -Trigger Startup >nul 2>&1')
        'if exist "%~dpn0.ps1" set "NTL_CODE=%ERRORLEVEL%"'
        'if exist "%~dpn0.ok" goto ntl_end'
        ':ntl_wait'
        'ping.exe -n 6 127.0.0.1 >nul'
        'reg.exe query "HKLM\SYSTEM\Setup" /v SystemSetupInProgress 2>nul | find.exe "0x1" >nul'
        'if %ERRORLEVEL% EQU 0 goto ntl_wait'
        'reg.exe query "HKLM\SYSTEM\Setup" /v OOBEInProgress 2>nul | find.exe "0x1" >nul'
        'if %ERRORLEVEL% EQU 0 goto ntl_wait'
        'reg.exe query "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State" /v ImageState 2>nul | find.exe "IMAGE_STATE_COMPLETE" >nul'
        'if %ERRORLEVEL% NEQ 0 goto ntl_wait'
    ) + $script:CloneLines + @(
        '>"%~dpn0.ok" echo ok'
        ':ntl_end'
        'if not "%NTL_CODE%"=="0" exit /b 0'
        # Redémarrage demandé par un pilote du modèle et pas encore fait : seulement sans session ouverte, sinon au passage suivant.
        'if not exist "%SystemRoot%\Setup\NTLikeDrivers.restart" goto ntl_clean'
        'reg.exe query "HKLM\SOFTWARE\NTLikeDriversRestart" >nul 2>&1'
        'if %ERRORLEVEL% NEQ 0 goto ntl_clean'
        'for /f "delims=" %%s in (''reg.exe query HKU ^| findstr.exe /c:"S-1-5-21-" /c:"S-1-12-1-"'') do reg.exe query "%%s\Volatile Environment" >nul 2>&1 && exit /b 0'
        'set "NTL_RESTART=1"'
        ':ntl_clean'
        ('schtasks.exe /delete /tn "' + $task + '" /f >nul 2>&1')
        'del /f /q "%~dpn0.ok" "%~dpn0.ps1" "%~dpn0.ps1.json" "%SystemRoot%\Setup\NTLikeDrivers.restart" >nul 2>&1'
        'if defined NTL_RESTART shutdown.exe /r /t 5 >nul 2>&1'
        'del /f /q "%~f0" & exit /b 0'
    )
    [IO.File]::WriteAllText($path, ($content -join "`r`n") + "`r`n", [Text.Encoding]::ASCII)
    # Traces d'une capture précédente, dont le nettoyage n'était pas fini.
    $stale = @('NTLikeClone.ok', 'NTLikeClone.ps1.json')
    if (-not $script:CloneCleanup) { $stale += 'NTLikeClone.ps1' }
    foreach ($name in $stale) { Remove-Item -LiteralPath (Join-Path $directory $name) -Force -ErrorAction SilentlyContinue }

    # Une tâche créée sans fichier XML ne démarre pas sur batterie, et s'arrête quand l'alimentation est débranchée.
    $xml = Join-Path $directory 'NTLikeClone.xml'
    [IO.File]::WriteAllText($xml, $CloneTask.Replace("`r`n", "`n").Replace("`n", "`r`n"), [Text.Encoding]::Unicode)
    schtasks.exe /create /tn $task /xml $xml /f | Out-Null
    $code = $LASTEXITCODE
    Remove-Item -LiteralPath $xml -Force
    if ($code -ne 0) {
        $missing = 'avec une clé OEM, les lignes de SetupComplete.cmd ne seront pas exécutées.'
        if ($ModelDrivers) { $missing = 'avec une clé OEM, les pilotes du modèle et les lignes de SetupComplete.cmd ne seront pas exécutés.' }
        if ($script:CloneCleanup) { $missing = 'les mots de passe du fichier de réponses resteront sur les postes déployés, et ' + $missing }
        Write-NtlikeStep ('Tâche ' + $task + ' non créée (code ' + $code + ') : ' + $missing) -Level Warning
    }
}

$ClonePowerShell = '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass'

# Ni limite de durée (l'OOBE attend une personne), ni arrêt sur batterie. La demi-heure laisse finir les commandes de première session.
$CloneTask = @'
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>NTLike : fin de l'installation du poste et nettoyage du fichier de réponses. Se supprime d'elle-même.</Description>
  </RegistrationInfo>
  <Triggers>
    <BootTrigger><Enabled>true</Enabled></BootTrigger>
    <LogonTrigger><Repetition><Interval>PT1H</Interval></Repetition><Delay>PT30M</Delay></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>%SystemRoot%\System32\cmd.exe</Command>
      <Arguments>/d /q /c %SystemRoot%\Setup\Scripts\NTLikeClone.cmd</Arguments>
    </Exec>
  </Actions>
</Task>
'@

function Initialize-NtlikeFogClientForCapture {
    $found = $false
    if ($null -ne (Get-Service -Name 'fog-agent' -ErrorAction SilentlyContinue)) {
        $found = $true
        Write-NtlikeStep 'Agent FOG détecté : arrêt du service et suppression de son identité (chaque clone se réinscrira).'
        Stop-Service -Name 'fog-agent' -Force -ErrorAction SilentlyContinue
        foreach ($file in @('key.pem', 'cert.pem')) {
            $statePath = Join-Path $env:ProgramData ('FOG\agent\' + $file)
            if (Test-Path -LiteralPath $statePath) { Remove-Item -LiteralPath $statePath -Force }
        }
        if ($DelayClient) {
            Set-Service -Name 'fog-agent' -StartupType Disabled
            Add-NtlikeSetupCompleteCommands -Label 'reactivation du service fog-agent' -Lines @('sc config fog-agent start= auto >nul', 'net start fog-agent >nul 2>&1')
        }
    }
    if ($null -ne (Get-Service -Name 'FOGService' -ErrorAction SilentlyContinue)) {
        $found = $true
        Write-NtlikeStep 'Client historique FOG détecté : arrêt du service.'
        Stop-Service -Name 'FOGService' -Force -ErrorAction SilentlyContinue
        if ($DelayClient) {
            Set-Service -Name 'FOGService' -StartupType Disabled
            # Le MSI du client historique installe le service en démarrage automatique différé.
            Add-NtlikeSetupCompleteCommands -Label 'reactivation du service FOGService' -Lines @('sc config FOGService start= delayed-auto >nul', 'net start FOGService >nul 2>&1')
        }
    }
    if (-not $found) {
        Write-NtlikeStep 'Aucun client FOG installé : les postes déployés n''auront pas de client FOG.' -Level Warning
    }
}

function Add-NtlikeAnswerFileCleanup {
    # PostSetup.ps1 a été exécuté puis supprimé sur la machine de référence : sur les postes déployés, le script des clones, avec les
    # mêmes fonctions, se charge des copies du fichier de réponses et du mot de passe de l'ouverture automatique (secret LSA).
    # SetupComplete.cmd le lance une première fois : sans commande de première session, les copies partent aussitôt.
    if ((-not $CleanAnswerFiles) -and ([IO.File]::ReadAllText($AnswerFile) -notmatch '<(?:\w+:)?AutoLogon\b')) { return }
    if (-not (Test-Path -LiteralPath $CloneScript -PathType Leaf)) { throw ('Fichier du kit introuvable : ' + $CloneScript) }
    $directory = Join-Path $env:SystemRoot 'Setup\Scripts'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    Copy-Item -LiteralPath $CloneScript -Destination (Join-Path $directory 'NTLikeClone.ps1') -Force
    $script:CloneCleanup = $true
    $path = '"%SystemRoot%\Setup\Scripts\NTLikeClone.ps1"'
    Add-NtlikeSetupCompleteCommands -Label 'nettoyage du fichier de reponses' -SetupCompleteOnly -Lines @('if exist ' + $path + ' ' + $ClonePowerShell + ' -File ' + $path + ' >nul 2>&1')
}

function Set-NtlikeDriverSearch {
    # La machine de référence a rendu ce réglage à Windows une fois ses pilotes installés : les clones en ont besoin aussi.
    if (-not $ModelDrivers) { return }
    foreach ($name in @('Setup\NTLikeDrivers', 'Setup\NTLikeDrivers.restart')) {
        $path = Join-Path $env:SystemRoot $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    reg.exe add 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion' /v DevicePath /t REG_EXPAND_SZ /d '@@DEVICE_PATH@@' /f | Out-Null
}

function Remove-NtlikeStaleAnswerFiles {
    # Une ancienne copie serait capturée avec l'image et pourrait passer avant le fichier donné à sysprep (Panther\Unattend). Windows
    # en garde d'autres dans les sous-dossiers de ses journaux (Panther\UnattendGC, Sysprep\Panther), reconnues à leur contenu.
    $copies = @(foreach ($copy in $AnswerFileCopies) { [Environment]::ExpandEnvironmentVariables($copy) })
    foreach ($folder in @('Panther', 'System32\Sysprep')) {
        foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot $folder) -Filter '*.xml' -File -Recurse -Force -ErrorAction SilentlyContinue)) {
            if (($file.Length -le 5MB) -and [IO.File]::ReadAllText($file.FullName).Contains('urn:schemas-microsoft-com:unattend')) { $copies += $file.FullName }
        }
    }

    foreach ($path in $copies) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $path = (Resolve-Path -LiteralPath $path).ProviderPath
        if ($path -eq $AnswerFile) { continue }
        Remove-Item -LiteralPath $path -Force
        Write-NtlikeStep ('Ancien fichier de réponses supprimé : ' + $path)
    }
}

function Remove-NtlikeAskedName {
    # Nom saisi pour cet ordinateur : la question se pose sur chaque clone.
    $path = Join-Path $env:SystemRoot 'Setup\NTLike\State\ComputerName.txt'
    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
}

function Remove-NtlikeWaitingJoin {
    # Jonction que cet ordinateur attend encore : les clones la feraient, et l'image garderait le mot de passe du compte.
    $path = Join-Path $env:SystemRoot 'Setup\NTLike\State\Waiting\DomainJoin.ps1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    Unregister-ScheduledTask -TaskPath '\NTLike\' -TaskName 'DomainJoin' -Confirm:$false -ErrorAction SilentlyContinue
    foreach ($file in @(($path + '.secrets'), $path)) { if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file -Force } }
    Write-NtlikeStep 'Jonction au domaine en attente : retirée, avec son mot de passe.'
}

function Reset-NtlikeComputerReport {
    # Le rapport de cet ordinateur ne part pas dans l'image : chaque clone fera le sien, sans prendre les étapes d'ici pour les siennes.
    $path = Join-Path $env:SystemRoot 'Setup\NTLike\Report\Report.ps1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    $process = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Trigger Prepare' -f $path) -Wait -PassThru -NoNewWindow
    if ($process.ExitCode -eq 0) { Write-NtlikeStep 'Rapport de cet ordinateur retiré : chaque clone fera le sien.' }
    else { Write-NtlikeStep 'Rapport de cet ordinateur non retiré : les clones pourraient le montrer.' -Level Warning }
}

function Complete-NtlikeResetBase {
    # Sysprep et une capture ne doivent pas interrompre le nettoyage du magasin de composants (updates.resetBaseAtFirstStart) :
    # il est fini ici, ou laissé aux clones, avec tous ses essais.
    $task = @{ TaskPath = '\NTLike\'; TaskName = 'ResetBase' }
    if ($null -eq (Get-ScheduledTask @task -ErrorAction SilentlyContinue)) { return }
    Write-NtlikeStep 'Nettoyage du magasin de composants : sysprep attend sa fin.'
    $tries = 'HKLM:\SOFTWARE\NTLike\ResetBase'
    try {
        Remove-Item -LiteralPath $tries -Recurse -Force -ErrorAction SilentlyContinue
        Enable-ScheduledTask @task -ErrorAction Stop | Out-Null
        Start-ScheduledTask @task -ErrorAction Stop
    }
    catch { Write-NtlikeStep $_.Exception.Message -Level Warning }

    # Fini, il supprime sa tâche.
    do {
        Start-Sleep -Seconds 5
        $current = Get-ScheduledTask @task -ErrorAction SilentlyContinue
        if ($null -eq $current) { return }
    } while (@('Running', 'Queued') -contains [string]$current.State)

    Write-NtlikeStep 'Nettoyage du magasin de composants non terminé (ResetBase.log) : chaque clone le fera.' -Level Warning
    Remove-Item -LiteralPath $tries -Recurse -Force -ErrorAction SilentlyContinue
    try { Disable-ScheduledTask @task -ErrorAction Stop | Out-Null }
    catch { Write-NtlikeStep $_.Exception.Message -Level Warning }
    Add-NtlikeSetupCompleteCommands -Label 'nettoyage du magasin de composants' -Lines @('schtasks.exe /change /tn "\NTLike\ResetBase" /enable >nul 2>&1')
}

function Assert-NtlikeBitLockerOff {
    $volume = $null
    try {
        $volume = Get-CimInstance -Namespace 'root\cimv2\Security\MicrosoftVolumeEncryption' -ClassName 'Win32_EncryptableVolume' -Filter ("DriveLetter = '" + $env:SystemDrive + "'") -ErrorAction Stop
    }
    catch {
        Write-Verbose 'BitLocker non disponible sur cette édition.'
        return
    }
    if ($null -eq $volume) { return }
    $status = Invoke-CimMethod -InputObject $volume -MethodName 'GetConversionStatus' -ErrorAction SilentlyContinue
    if ($null -ne $status -and $status.ConversionStatus -ne 0) {
        throw ('BitLocker chiffre le volume système : sysprep échouera. Déchiffrez-le (manage-bde -off {0}) et attendez la fin de l''opération.' -f $env:SystemDrive)
    }
}

function Invoke-NtlikeSysprep {
    $sysprep = Join-Path $env:SystemRoot 'System32\Sysprep\sysprep.exe'
    if (-not (Test-Path -LiteralPath $sysprep)) { throw 'sysprep.exe introuvable.' }
    $mode = '/shutdown'
    if ($Reboot) { $mode = '/reboot' }
    $arguments = '/generalize /oobe ' + $mode + ' /unattend:"' + $AnswerFile + '"'
    Write-NtlikeStep ('sysprep.exe ' + $arguments)
    $process = Start-Process -FilePath $sysprep -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw ('sysprep a échoué (code {0}) : consultez {1}.' -f $process.ExitCode, (Join-Path $env:SystemRoot 'System32\Sysprep\Panther\setupact.log'))
    }
}

if (-not (Test-NtlikeAdministrator)) {
    throw 'Exécutez ce script dans une console PowerShell ouverte en tant qu''administrateur.'
}
if (-not $SkipSysprep) {
    if (Test-NtlikeLocalSystem) {
        throw ('Sysprep n''est pas pris en charge sous le compte système local (Windows 11 24H2 et 25H2, Windows Server 2025 : ' +
            'explorer.exe, le menu Démarrer et Paramètres peuvent ensuite échouer). Lancez ce script depuis la session d''un ' +
            'administrateur, dans une console PowerShell élevée : jamais depuis un snapin FOG, une tâche planifiée SYSTEM ou SetupComplete.cmd.')
    }
    if (-not (Test-Path -LiteralPath $AnswerFile -PathType Leaf)) {
        throw ('Fichier de réponses introuvable : ' + $AnswerFile)
    }

    # Chemin complet : sysprep ne connaît pas le dossier courant de PowerShell.
    $AnswerFile = (Resolve-Path -LiteralPath $AnswerFile).ProviderPath
}
$systemDrive = $env:SystemDrive.TrimEnd('\') + '\'
if ($AnswerFileIsSensitive -and $PSScriptRoot.StartsWith($systemDrive, [StringComparison]::OrdinalIgnoreCase)) {
    Write-NtlikeStep 'Le kit est sur le disque système : il sera capturé avec l''image, y compris le fichier de réponses, qui contient ou peut contenir des secrets (mots de passe, clé de produit). Lancez-le depuis une clé USB ou un partage.' -Level Warning
}

Write-NtlikeStep ('Préparation de la capture FOG (preset « {0} », image « {1} »).' -f $PresetName, $ImageName)
if (-not $SkipSysprep) { Assert-NtlikeBitLockerOff }
if ($CreateCaptureTask) {
    New-NtlikeFogCaptureTask
}
else {
    Write-NtlikeStep 'Tâche de capture non créée par le script : créez-la dans FOG (hôte > tâches de base > Capture) ou relancez avec -CreateCaptureTask.'
}
if (-not $SkipSysprep) { Add-NtlikeAnswerFileCleanup }
Initialize-NtlikeFogClientForCapture
Reset-NtlikeComputerReport
Remove-NtlikeWaitingJoin
if ($SkipSysprep) {
    Write-NtlikeStep 'Sysprep non lancé (-SkipSysprep).'
    return
}
Complete-NtlikeResetBase
Remove-NtlikeStaleAnswerFiles
Remove-NtlikeAskedName
Set-NtlikeDriverSearch
Register-NtlikeCloneTask
Write-NtlikeStep 'Lancement de sysprep : la machine s''arrêtera ; démarrez-la ensuite sur le réseau (PXE) pour la capture.'
Invoke-NtlikeSysprep
