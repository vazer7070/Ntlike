<#
.SYNOPSIS
    Prépare la machine de référence pour une capture FOG, puis lance sysprep.
.DESCRIPTION
    @@HEADER@@

    À lancer depuis une console PowerShell élevée, dans la session d'un administrateur : jamais depuis un snapin FOG, une
    tâche planifiée SYSTEM ou SetupComplete.cmd. Microsoft ne prend pas en charge sysprep sous le compte système local
    (Windows 11 24H2 et 25H2, Windows Server 2025) ; le script refuse alors de le lancer.

    Étapes :
      1. vérifications (compte, droits d'administrateur, BitLocker, fichier de réponses) ;
      2. facultatif (-CreateCaptureTask) : création de la tâche de capture (type 2) de cet ordinateur avec l'API REST v1
         de FOG ; le jeton d'API est demandé (ou lu dans la variable NTLIKE_FOG_TOKEN) et n'est jamais écrit sur disque ;
      3. préparation du client FOG : arrêt du service, suppression de l'identité de l'agent FOG (chaque clone se
         réinscrit), désactivation et réactivation depuis SetupComplete.cmd si demandé ;
      4. fichiers de réponses : suppression des anciennes copies de cette machine et, si le preset la demande, de celle que
         Windows gardera sur chaque poste déployé (lignes ajoutées à SetupComplete.cmd) ;
      5. sysprep /generalize /oobe /shutdown /unattend:<fichier de réponses>.
.PARAMETER CreateCaptureTask
    Crée la tâche de capture de cet ordinateur dans FOG (hôte retrouvé par son adresse MAC, image associée ou créée
    d'après fog-image.json, aucune tâche active).
.PARAMETER FogServer
    URL de l'interface web FOG (ex. https://fog.exemple.local/fog).
.PARAMETER ImageName
    Image FOG qui recevra la capture.
.PARAMETER AllowInsecureHttp
    Autorise l'envoi du jeton d'API en HTTP (déconseillé ; FOG 1.8 le refuse sauf configuration du serveur).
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
    [string]$FogServer = @@FOG_SERVER@@,
    [string]$ImageName = @@FOG_IMAGE@@,
    [switch]$AllowInsecureHttp = @@ALLOW_HTTP@@,
    [switch]$Reboot,
    [switch]$SkipSysprep,
    [string]$AnswerFile = ''
)

$ErrorActionPreference = 'Stop'
$PresetName = @@PRESET_NAME@@
$DelayClient = @@DELAY_CLIENT@@
$AnswerFileIsSensitive = @@ANSWER_SENSITIVE@@
$CleanAnswerFiles = @@CLEAN_ANSWER_FILES@@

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

function Invoke-NtlikeFogApi {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Route,
        [object]$Body = $null
    )
    $headers = @{ Authorization = 'Bearer ' + $script:FogToken; Accept = 'application/json, application/problem+json' }
    $parameters = @{ Method = $Method; Uri = ($script:FogApiBase + $Route); Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) {
        if ($Method -eq 'Post') { $headers['Idempotency-Key'] = [Guid]::NewGuid().ToString() }
        $parameters.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress))
        $parameters.ContentType = 'application/json; charset=utf-8'
    }
    try {
        return Invoke-RestMethod @parameters
    }
    catch {
        $message = $_.Exception.Message
        $response = $_.Exception.Response
        if ($null -ne $response) {
            try {
                $reader = New-Object IO.StreamReader($response.GetResponseStream())
                $problem = $reader.ReadToEnd() | ConvertFrom-Json
                if ($null -ne $problem -and $problem.title) { $message = '{0} ({1}) : {2}' -f $problem.title, $problem.code, $problem.detail }
            }
            catch {
                Write-Verbose 'Corps de la réponse d''erreur illisible.'
            }
        }
        throw ('API FOG, {0} {1} : {2}' -f $Method.ToUpperInvariant(), $Route, $message)
    }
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
    $script:FogToken = $env:NTLIKE_FOG_TOKEN
    if ([string]::IsNullOrWhiteSpace($script:FogToken)) {
        $script:FogToken = ConvertFrom-NtlikeSecureString (Read-Host -AsSecureString 'Jeton d''API FOG (Administration > API > API Tokens)')
    }
    if ([string]::IsNullOrWhiteSpace($script:FogToken)) { throw 'Jeton d''API FOG manquant.' }

    try {
        # 1. Hôte FOG de cet ordinateur : adresse MAC enregistrée et non en attente d'approbation.
        $macs = Get-NtlikeLocalMacs
        $hostId = 0
        foreach ($mac in $macs) {
            $result = Invoke-NtlikeFogApi -Method Get -Route ('macaddressassociation?filter=' + [Uri]::EscapeDataString('mac=' + $mac))
            foreach ($row in @($result.data)) {
                if ($null -ne $row -and $row.hostID -and -not (Test-NtlikeTrue $row.pending)) { $hostId = [int]$row.hostID; break }
            }
            if ($hostId -gt 0) { break }
        }
        if ($hostId -le 0) {
            throw ('Aucun hôte FOG ne correspond aux adresses MAC de cet ordinateur ({0}) : enregistrez-le (inventaire complet au démarrage PXE ou interface FOG).' -f ($macs -join ', '))
        }
        $fogHost = Invoke-NtlikeFogApi -Method Get -Route ('host/' + $hostId)
        Write-NtlikeStep ('Hôte FOG : {0} (n° {1}).' -f $fogHost.name, $hostId)

        # 2. Image FOG : existante, sinon créée d'après fog-image.json.
        $image = $null
        $images = Invoke-NtlikeFogApi -Method Get -Route ('image?filter=' + [Uri]::EscapeDataString('name=' + $ImageName))
        foreach ($candidate in @($images.data)) {
            if ($null -ne $candidate -and $candidate.name -eq $ImageName) { $image = $candidate; break }
        }
        if ($null -eq $image) {
            $definitionPath = Join-Path $PSScriptRoot 'fog-image.json'
            if (-not (Test-Path -LiteralPath $definitionPath)) { throw ('Image FOG « {0} » introuvable.' -f $ImageName) }
            $definition = Get-Content -LiteralPath $definitionPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $definition | Add-Member -NotePropertyName 'name' -NotePropertyValue $ImageName -Force
            $image = Invoke-NtlikeFogApi -Method Post -Route 'image' -Body $definition
            Write-NtlikeStep ('Image FOG « {0} » créée (n° {1}).' -f $ImageName, $image.id)
        }
        if ($null -ne $image.PSObject.Properties['isEnabled'] -and -not (Test-NtlikeTrue $image.isEnabled)) {
            throw ('L''image FOG « {0} » est désactivée.' -f $ImageName)
        }
        if ([int]$fogHost.imageID -ne [int]$image.id) {
            Invoke-NtlikeFogApi -Method Put -Route ('host/' + $hostId) -Body @{ imageID = [int]$image.id } | Out-Null
            Write-NtlikeStep ('Image « {0} » associée à l''hôte.' -f $ImageName)
        }

        # 3. Aucune tâche active pour l'hôte (FOG masque un refus de création derrière une erreur 500).
        $active = Invoke-NtlikeFogApi -Method Get -Route 'task/current'
        foreach ($task in @($active.data)) {
            if ($null -ne $task -and [int]$task.hostID -eq $hostId) {
                throw ('L''hôte a déjà une tâche active (n° {0}) : annulez-la dans FOG ou attendez sa fin.' -f $task.id)
            }
        }

        # 4. Tâche de capture (type 2).
        $created = Invoke-NtlikeFogApi -Method Post -Route ('host/' + $hostId + '/task') -Body @{ taskTypeID = 2; taskName = 'Capture NTLike' }
        $taskId = $null
        foreach ($task in @($created.tasks)) {
            if ($null -ne $task -and $task.id) { $taskId = $task.id; break }
        }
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
        [Parameter(Mandatory = $true)][string[]]$Lines
    )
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
    # PostSetup.ps1 a été exécuté puis supprimé sur la machine de référence : sur les postes déployés, SetupComplete.cmd se charge
    # donc de la copie du fichier de réponses (mots de passe) que Windows garde dans Panther.
    if ([IO.File]::ReadAllText($AnswerFile) -notmatch '<(?:\w+:)?(?:FirstLogonCommands|LogonCommands|AutoLogon)\b') {
        $files = ($AnswerFileCopies | ForEach-Object { '"' + $_ + '"' }) -join ' '
        $line = 'for %%F in (' + $files + ') do if exist %%F del /f /q %%F'
    }
    else {
        # La première ouverture de session peut encore dépendre du fichier : une tâche SYSTEM le supprime 30 minutes après elle,
        # puis se supprime. La commande d'une tâche (/tr) est limitée à 262 caractères : caractères génériques, et pas de copie à
        # la racine du disque (supprimée avant la capture).
        $task = '\NTLike\AnswerFileCleanup'
        $commands = @('%SystemRoot%\Panther\unattend*.xml', '%SystemRoot%\Panther\Unattend\*unattend.xml', '%SystemRoot%\System32\Sysprep\unattend.xml') |
            ForEach-Object { 'del /f /q ' + $_ }
        $commands += 'schtasks.exe /delete /tn ' + $task + ' /f'
        $line = 'schtasks.exe /create /tn "' + $task + '" /sc onlogon /delay 0030:00 /ru System /f /tr "cmd.exe /d /c ' + ($commands -join ' & ') + '" >nul 2>&1'
    }
    Add-NtlikeSetupCompleteCommands -Label 'suppression du fichier de reponses' -Lines @($line)
}

function Remove-NtlikeStaleAnswerFiles {
    # Une ancienne copie serait capturée avec l'image et pourrait passer avant le fichier donné à sysprep (Panther\Unattend).
    foreach ($copy in $AnswerFileCopies) {
        $path = [Environment]::ExpandEnvironmentVariables($copy)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $path = (Resolve-Path -LiteralPath $path).ProviderPath
        if ($path -eq $AnswerFile) { continue }
        Remove-Item -LiteralPath $path -Force
        Write-NtlikeStep ('Ancien fichier de réponses supprimé : ' + $path)
    }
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
if ($CleanAnswerFiles -and -not $SkipSysprep) { Add-NtlikeAnswerFileCleanup }
Initialize-NtlikeFogClientForCapture
if ($SkipSysprep) {
    Write-NtlikeStep 'Sysprep non lancé (-SkipSysprep).'
    return
}
Remove-NtlikeStaleAnswerFiles
Write-NtlikeStep 'Lancement de sysprep : la machine s''arrêtera ; démarrez-la ensuite sur le réseau (PXE) pour la capture.'
Invoke-NtlikeSysprep
