@@HEADER@@
<#
.SYNOPSIS
    Importe l'image d'installation NTLike dans Windows Deployment Services.

.DESCRIPTION
    Copie le WIM sur le disque local du serveur WDS (les chemins sont résolus sur le serveur), crée le groupe d'images si
    nécessaire, lit le NAME de l'index dans les métadonnées du WIM (le paramètre -ImageName d'Import-WdsInstallImage
    l'exige), importe l'image puis vérifie sa présence. Le fichier de réponses de l'image (ImageUnattend.xml) n'est
    associé que s'il ne contient aucun mot de passe : WDS le place sous REMINST, lisible par tout utilisateur du domaine.
    Le script lit et affiche l'état du mode mains libres (AllowHandsFreeFunctionality, CVE-2026-0386) sans le modifier.

.PARAMETER Replace
    Remplace l'image qui porte déjà le même nom de fichier dans le groupe.

.PARAMETER KeepStaging
    Conserve la copie du WIM dans le dossier de transit du serveur.
#>
[CmdletBinding()]
param(
    [string]$ImagePath = @@IMAGE_PATH@@,
    [int]$SourceIndex = @@SOURCE_INDEX@@,
    [string]$ImageGroup = @@IMAGE_GROUP@@,
    [string]$ImageName = @@IMAGE_NAME@@,
    [string]$Description = @@DESCRIPTION@@,
    [string]$FileName = @@FILE_NAME@@,
    [string]$UnattendFile = @@UNATTEND_FILE@@,
    [string]$Server = @@SERVER@@,
    [bool]$UseRemoting = @@USE_REMOTING@@,
    [string]$StagingPath = @@STAGING_PATH@@,
    [switch]$Replace,
    [switch]$KeepStaging,
    [System.Management.Automation.PSCredential]$Credential
)

$ErrorActionPreference = 'Stop'

@@CLIENT_COMMON@@

$ntlikeWork = {
    param([hashtable]$Settings)
    $ErrorActionPreference = 'Stop'

@@SERVER_COMMON@@

    Assert-NtlikeWdsServer
    $null = Show-NtlikeHandsFreeState
    $wimName = Get-NtlikeWimImageName -Path $Settings.ImagePath -Index $Settings.SourceIndex
    Write-NtlikeStep ('Image source : index ' + $Settings.SourceIndex + ', nom WIM « ' + $wimName + ' »')
    if ($null -eq (Get-WdsInstallImageGroup -Name $Settings.ImageGroup -ErrorAction SilentlyContinue)) {
        Write-NtlikeStep ('Création du groupe d''images « ' + $Settings.ImageGroup + ' »')
        New-WdsInstallImageGroup -Name $Settings.ImageGroup | Out-Null
    }

    $existing = @(Get-WdsInstallImage -ImageGroup $Settings.ImageGroup -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $Settings.FileName })
    if ($existing.Count -gt 0) {
        if (-not $Settings.Replace) {
            throw ('Le groupe « ' + $Settings.ImageGroup + ' » contient déjà ' + $Settings.FileName + ' : relancez avec -Replace pour remplacer l''image.')
        }

        foreach ($image in $existing) {
            $existingName = Get-NtlikeWdsImageName -Image $image
            Write-NtlikeStep ('Suppression de l''image existante « ' + $existingName + ' »')
            Remove-WdsInstallImage -ImageGroup $Settings.ImageGroup -ImageName $existingName -FileName $Settings.FileName
        }
    }

    $import = @{
        Path         = $Settings.ImagePath
        ImageGroup   = $Settings.ImageGroup
        ImageName    = $wimName
        NewImageName = $Settings.ImageName
        NewFileName  = $Settings.FileName
    }
    if (-not [string]::IsNullOrWhiteSpace($Settings.Description)) {
        $import.NewDescription = $Settings.Description
    }

    if (-not [string]::IsNullOrWhiteSpace($Settings.UnattendFile)) {
        $import.UnattendFile = $Settings.UnattendFile
        Write-NtlikeStep 'Fichier de réponses de l''image associé (sans mot de passe).'
    }

    Write-NtlikeStep ('Import de ' + $Settings.ImagePath + ' dans le groupe « ' + $Settings.ImageGroup + ' »...')
    Import-WdsInstallImage @import | Out-Null
    $imported = @(Get-WdsInstallImage -ImageGroup $Settings.ImageGroup -FileName $Settings.FileName -ErrorAction SilentlyContinue)
    if ($imported.Count -eq 0) {
        throw ('Image ' + $Settings.FileName + ' introuvable après l''import.')
    }

    Write-NtlikeStep ('Image importée : « ' + (Get-NtlikeWdsImageName -Image $imported[0]) + ' » (' + $Settings.FileName + ').')
}

if (-not [string]::IsNullOrWhiteSpace($UnattendFile)) {
    if (-not (Test-Path -LiteralPath $UnattendFile -PathType Leaf)) {
        throw ('Fichier de réponses introuvable : ' + $UnattendFile)
    }

    if (Test-NtlikeAnswerFileSecrets -Content (Get-Content -LiteralPath $UnattendFile -Raw -Encoding UTF8)) {
        throw 'Le fichier de réponses contient des mots de passe ou des identifiants : WDS le placerait sous REMINST, lisible par tout utilisateur du domaine. Retirez-les (jonction et comptes par la post-installation) ou n''associez pas de fichier.'
    }
}

$settings = @{
    ImagePath    = $ImagePath
    SourceIndex  = $SourceIndex
    ImageGroup   = $ImageGroup
    ImageName    = $ImageName
    Description  = $Description
    FileName     = $FileName
    UnattendFile = $UnattendFile
    Replace      = [bool]$Replace
}
$files = @('ImagePath', 'UnattendFile')
Invoke-NtlikeOnWdsServer -Work $ntlikeWork -Settings $settings -FileKeys $files -Server $Server -UseRemoting $UseRemoting -Credential $Credential -StagingPath $StagingPath -KeepStaging:$KeepStaging
Write-NtlikeStep 'Terminé.'
