@@HEADER@@
<#
.SYNOPSIS
    Importe l'image de démarrage NTLike (WinPE du kit de déploiement réseau) dans Windows Deployment Services.

.DESCRIPTION
    Copie le WIM sur le disque local du serveur WDS, remplace au besoin l'image de même nom de fichier, importe l'image
    avec Import-WdsBootImage et, avec -SetAsDefault, la désigne comme image de démarrage par défaut (wdsutil
    /Set-Server /BootImage), ce qui supprime le menu de choix. WDS ne sert alors que le démarrage PXE et le WinPE :
    le déploiement est fait par le kit réseau, sans fichier de réponses du client WDS (CVE-2026-0386).
    WDS bloque le boot.wim des supports Windows 11 : utilisez le WinPE de l'ADK.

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
        Write-Warning 'Image de démarrage tirée d''un support Windows : WDS bloque le boot.wim des supports Windows 11 et des versions de Windows Server postérieures à 2022. Préférez le WinPE de l''ADK du kit réseau NTLike.'
    }

    $existing = @(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $Settings.FileName })
    if ($existing.Count -gt 0) {
        if (-not $Settings.Replace) {
            throw ('Une image de démarrage ' + $Settings.FileName + ' existe déjà : relancez avec -Replace pour la remplacer.')
        }

        foreach ($image in $existing) {
            $existingName = Get-NtlikeWdsImageName -Image $image
            Write-NtlikeStep ('Suppression de l''image de démarrage existante « ' + $existingName + ' »')
            Remove-WdsBootImage -ImageName $existingName -Architecture $image.Architecture -FileName $Settings.FileName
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

    Write-NtlikeStep ('Import de l''image de démarrage ' + $Settings.ImagePath + '...')
    Import-WdsBootImage @import | Out-Null
    $imported = @(Get-WdsBootImage -ErrorAction SilentlyContinue | Where-Object { $_.FileName -eq $Settings.FileName })
    if ($imported.Count -eq 0) {
        throw ('Image de démarrage ' + $Settings.FileName + ' introuvable après l''import.')
    }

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
