@@HEADER@@
<#
.SYNOPSIS
    Publie le fichier de réponses du client WDS (sélection de l'image) et l'associe au serveur.

.DESCRIPTION
    Copie le fichier dans RemoteInstall\WdsClientUnattend puis exécute wdsutil /Set-Server /WdsUnattend
    /Policy:Enabled pour les clients UEFI x64 (et BIOS x64 si demandé). Sans dérogation du preset
    (AllowHandsFreeOverride), il ne contient pas d'identifiants (Login/Credentials) : le client WDS les demande.

    Depuis les mises à jour de sécurité du 14 avril 2026 (CVE-2026-0386, KB5074952), WDS ne remet plus ce fichier aux
    clients non authentifiés (mode « mains libres » bloqué). Le script lit et affiche l'état de
    AllowHandsFreeFunctionality.@@HANDSFREE_HELP@@
#>
[CmdletBinding()]
param(
    [string]$AnswerFile = @@ANSWER_FILE@@,
    [string]$FileName = @@FILE_NAME@@,
    [string]$Server = @@SERVER@@,
    [bool]$UseRemoting = @@USE_REMOTING@@,
    [bool]$IncludeBiosClients = @@INCLUDE_BIOS@@,
    [System.Management.Automation.PSCredential]$Credential@@FORCE_PARAM@@
)

$ErrorActionPreference = 'Stop'

@@CLIENT_COMMON@@

$ntlikeWork = {
    param([hashtable]$Settings)
    $ErrorActionPreference = 'Stop'

@@SERVER_COMMON@@

    Assert-NtlikeWdsServer
    $handsFree = Show-NtlikeHandsFreeState
    $root = Get-NtlikeRemoteInstallRoot
    $folder = Join-Path $root 'WdsClientUnattend'
    if (-not (Test-Path -LiteralPath $folder)) {
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
    }

    $target = Join-Path $folder $Settings.FileName
    [System.IO.File]::WriteAllText($target, $Settings.Content, (New-Object System.Text.UTF8Encoding($false)))
    Write-NtlikeStep ('Fichier de réponses du client WDS publié : ' + $target)
    foreach ($architecture in $Settings.Architectures) {
        Invoke-NtlikeWdsUtil -Arguments @('/Set-Server', '/WdsUnattend', '/Policy:Enabled', ('/File:WdsClientUnattend\' + $Settings.FileName), ('/Architecture:' + $architecture))
        Write-NtlikeStep ('Fichier de réponses associé aux clients ' + $architecture + '.')
    }
@@HANDSFREE_OVERRIDE@@
    if ($handsFree -ne 1) {
        Write-Warning 'Mode mains libres bloqué : WDS ne remet pas ce fichier aux clients non authentifiés ; le client WDS demandera les identifiants puis l''image (comportement sûr, recommandé).'
    }
}

if (-not (Test-Path -LiteralPath $AnswerFile -PathType Leaf)) {
    throw ('Fichier de réponses du client WDS introuvable : ' + $AnswerFile)
}

$content = [string](Get-Content -LiteralPath $AnswerFile -Raw -Encoding UTF8)
if ([string]::IsNullOrWhiteSpace($content)) {
    throw ('Fichier de réponses du client WDS vide : ' + $AnswerFile)
}

if (Test-NtlikeAnswerFileSecrets -Content $content) {
    $message = 'Le fichier de réponses du client WDS contient des identifiants, lisibles sans authentification (CVE-2026-0386).'
    if (-not @@ALLOW_SECRETS@@) { throw $message }
    Write-Warning $message
}

$architectures = @('x64uefi')
if ($IncludeBiosClients) {
    $architectures += 'x64'
}

$settings = @{
    Content         = $content
    FileName        = $FileName
    Architectures   = $architectures
    EnableHandsFree = @@ENABLE_HANDSFREE@@
}
Invoke-NtlikeOnWdsServer -Work $ntlikeWork -Settings $settings -Server $Server -UseRemoting $UseRemoting -Credential $Credential
Write-NtlikeStep 'Terminé.'
