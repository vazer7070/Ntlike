@@HEADER@@
<#
.SYNOPSIS
    Importe l'image de démarrage NTLike dans Windows Deployment Services.

.PARAMETER Replace
    Remplace l'image de démarrage qui porte déjà le même nom de fichier.

.PARAMETER SetAsDefault
    Désigne l'image comme image de démarrage par défaut (x64 uniquement).

.PARAMETER KeepStaging
    Conserve la copie du WIM dans le dossier de transit du serveur.
#>
[CmdletBinding()]
param(
    [string]$ImagePath = @@IMAGE_PATH@@,
    [string]$ImageName = @@IMAGE_NAME@@,
    [string]$Description = @@DESCRIPTION@@,
    [string]$FileName = @@FILE_NAME@@,
    [string]$Server = @@SERVER@@,
    [bool]$UseRemoting = @@USE_REMOTING@@,
    [string]$StagingPath = @@STAGING_PATH@@,
    [bool]$IncludeBiosClients = @@INCLUDE_BIOS@@,
    [switch]$Replace,
    [switch]$SetAsDefault,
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
    if ($Settings.FromInstallMedia) {
        Write-Warning 'Image de démarrage tirée d''un support Windows : WDS bloque le boot.wim des supports Windows 11 et de Windows Server postérieurs à 2022.'
    }

    $existing = @(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $Settings.FileName })
    if ($existing.Count -gt 0) {
        if (-not $Settings.Replace) {
            throw ('Une image de démarrage ' + $Settings.FileName + ' existe déjà : relancez avec -Replace pour la remplacer.')
        }
    }

    $import = @{
        Path         = $Settings.ImagePath
        NewImageName = $Settings.ImageName
        NewFileName  = $Settings.FileName
    }
    if (-not [string]::IsNullOrWhiteSpace($Settings.Description)) {
        $import.NewDescription = $Settings.Description
    }

    $newFile = [System.IO.Path]::GetFileNameWithoutExtension($Settings.FileName) + '-nouveau.wim'
    $removeNew = {
        foreach ($image in @(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $newFile })) {
            Remove-WdsBootImage -ImageName (Get-NtlikeWdsImageName -Image $image) -Architecture $image.Architecture -FileName $newFile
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
            Import-WdsBootImage @first | Out-Null
            if (@(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $newFile }).Count -eq 0) {
                throw ('Image de démarrage ' + $newFile + ' introuvable après l''import.')
            }
        }
        catch {
            $problem = $_
            try { & $removeNew } catch { Write-Warning ('« ' + $first.NewImageName + ' » est à retirer : ' + $_.Exception.Message) }
            throw $problem
        }

        foreach ($image in $existing) {
            $existingName = Get-NtlikeWdsImageName -Image $image
            Write-NtlikeStep ('Suppression de l''ancienne image de démarrage « ' + $existingName + ' »')
            Remove-WdsBootImage -ImageName $existingName -Architecture $image.Architecture -FileName $Settings.FileName
        }
    }

    Write-NtlikeStep ('Import de l''image de démarrage ' + $Settings.ImagePath + '...')
    Import-WdsBootImage @import | Out-Null
    $imported = @(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $Settings.FileName })
    if ($imported.Count -eq 0) {
        throw ('Image de démarrage ' + $Settings.FileName + ' introuvable après l''import.')
    }

    & $removeNew
    Write-NtlikeStep ('Image de démarrage importée : « ' + (Get-NtlikeWdsImageName -Image $imported[0]) + ' » (' + $Settings.FileName + ').')
    if ($Settings.SetAsDefault) {
        if ([string]::IsNullOrWhiteSpace($Settings.BootFolder)) {
            Write-Warning 'Image de démarrage par défaut : seule l''architecture x64 est prise en charge par ce script ; utilisez la console WDS.'
        }
        else {
            foreach ($architecture in $Settings.Architectures) {
                $relative = 'Boot\' + $Settings.BootFolder + '\Images\' + $Settings.FileName
                Write-NtlikeStep ('Image de démarrage par défaut pour ' + $architecture + ' : ' + $relative)
                Invoke-NtlikeWdsUtil -Arguments @('/Set-Server', ('/BootImage:' + $relative), ('/Architecture:' + $architecture))
            }
        }
    }
}

$architectures = @(@@DEFAULT_ARCHITECTURES@@)
if ($IncludeBiosClients -and $architectures.Count -gt 0) {
    $architectures += 'x64'
}

$settings = @{
    ImagePath        = $ImagePath
    ImageName        = $ImageName
    Description      = $Description
    FileName         = $FileName
    Replace          = [bool]$Replace
    SetAsDefault     = [bool]$SetAsDefault
    BootFolder       = @@BOOT_FOLDER@@
    Architectures    = $architectures
    FromInstallMedia = @@FROM_INSTALL_MEDIA@@
}
Invoke-NtlikeOnWdsServer -Work $ntlikeWork -Settings $settings -FileKeys @('ImagePath') -Server $Server -UseRemoting $UseRemoting -Credential $Credential -StagingPath $StagingPath -KeepStaging:$KeepStaging
Write-NtlikeStep 'Terminé.'
