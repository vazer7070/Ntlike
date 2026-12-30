@@HEADER@@
<#
.SYNOPSIS
    Importe l'image d'installation NTLike dans Windows Deployment Services.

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
        Write-NtlikeStep 'Fichier de réponses de l''image associé.'
    }

    $newFile = [System.IO.Path]::GetFileNameWithoutExtension($Settings.FileName) + '-nouveau.wim'
    $removeNew = {
        foreach ($image in @(Get-WdsInstallImage -ImageGroup $Settings.ImageGroup -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $newFile })) {
            Remove-WdsInstallImage -ImageGroup $Settings.ImageGroup -ImageName (Get-NtlikeWdsImageName -Image $image) -FileName $newFile
        }
    }
    if ($existing.Count -gt 0) {
        # WDS n'accepte pas deux fichiers du même nom : la nouvelle image entre d'abord sous un autre, l'ancienne n'est retirée qu'ensuite.
        & $removeNew
        $first = $import.Clone()
        $first.NewFileName = $newFile
        $first.NewImageName = $Settings.ImageName + ' (nouvelle)'
        Write-NtlikeStep ('Import de la nouvelle image sous « ' + $first.NewImageName + ' » : l''ancienne reste en place.')
        try {
            Import-WdsInstallImage @first | Out-Null
            if (@(Get-WdsInstallImage -ImageGroup $Settings.ImageGroup -FileName $newFile -ErrorAction SilentlyContinue).Count -eq 0) {
                throw ('Image ' + $newFile + ' introuvable après l''import.')
            }
        }
        catch {
            $problem = $_
            try { & $removeNew } catch { Write-Warning ('« ' + $first.NewImageName + ' » est à retirer : ' + $_.Exception.Message) }
            throw $problem
        }

        foreach ($image in $existing) {
            $existingName = Get-NtlikeWdsImageName -Image $image
            Write-NtlikeStep ('Suppression de l''ancienne image « ' + $existingName + ' »')
            Remove-WdsInstallImage -ImageGroup $Settings.ImageGroup -ImageName $existingName -FileName $Settings.FileName
        }
    }

    Write-NtlikeStep ('Import de ' + $Settings.ImagePath + ' dans le groupe « ' + $Settings.ImageGroup + ' »...')
    Import-WdsInstallImage @import | Out-Null
    $imported = @(Get-WdsInstallImage -ImageGroup $Settings.ImageGroup -FileName $Settings.FileName -ErrorAction SilentlyContinue)
    if ($imported.Count -eq 0) {
        throw ('Image ' + $Settings.FileName + ' introuvable après l''import.')
    }

    & $removeNew

    Write-NtlikeStep ('Image importée : « ' + (Get-NtlikeWdsImageName -Image $imported[0]) + ' » (' + $Settings.FileName + ').')
}

if (-not [string]::IsNullOrWhiteSpace($UnattendFile)) {
    if (-not (Test-Path -LiteralPath $UnattendFile -PathType Leaf)) {
        throw ('Fichier de réponses introuvable : ' + $UnattendFile)
    }

    if (Test-NtlikeAnswerFileSecrets -Content (Get-Content -LiteralPath $UnattendFile -Raw -Encoding UTF8)) {
        Write-Warning 'Le fichier de réponses contient des mots de passe : WDS le place sous REMINST, lisible par tout utilisateur du domaine.'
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
