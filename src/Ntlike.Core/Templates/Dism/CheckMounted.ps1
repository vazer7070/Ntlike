# Vérifie une image montée hors de NTLike : état DISM (remontage si « Needs Remount », refus si l'image est
# invalide ou en lecture seule), puis présence du registre SOFTWARE de Windows.
# Variables : $NtlMountDir, $NtlHive.

# État DISM du montage (Status, ReadWrite) ou $null si le dossier n'apparaît pas dans /Get-MountedImageInfo.
function Get-NtlikeMountState {
    param([Parameter(Mandatory = $true)][string]$MountDir)
    $wanted = $MountDir.TrimEnd('\')
    $text = Invoke-NtlikeDism -Arguments '/Get-MountedImageInfo' -Capture
    $state = $null
    foreach ($line in ($text -split "`r`n|`n|`r")) {
        if ($line -match '^\s*Mount Dir\s*:\s*(.+?)\s*$') {
            if ($state) {
                break
            }
            if ($Matches[1].TrimEnd('\') -eq $wanted) {
                $state = @{ Status = ''; ReadWrite = '' }
            }
        }
        elseif ($state -and $line -match '^\s*Status\s*:\s*(.+?)\s*$') {
            $state.Status = $Matches[1]
        }
        elseif ($state -and $line -match '^\s*Mounted Read/Write\s*:\s*(.+?)\s*$') {
            $state.ReadWrite = $Matches[1]
        }
    }
    return $state
}

function Invoke-NtlikeCheckMounted {
    $state = $null
    try {
        $state = Get-NtlikeMountState -MountDir $NtlMountDir
    }
    catch {
        Write-Warning ('État des montages DISM illisible : ' + $_.Exception.Message)
    }

    if ($null -eq $state) {
        Write-Warning ('Aucune image montée par DISM n''a été trouvée dans ' + $NtlMountDir + ' : l''enregistrement final (/Commit-Image) échouera si l''image n''a pas été montée avec DISM.')
    }
    elseif ($state.ReadWrite -match '^\s*No\s*$') {
        throw ('L''image est montée en lecture seule dans ' + $NtlMountDir + ' : démontez-la puis remontez-la sans /ReadOnly.')
    }
    elseif (($state.Status -replace '\s', '') -eq 'NeedsRemount') {
        Write-Host ('Remontage de l''image (état « Needs Remount ») : ' + $NtlMountDir)
        Invoke-NtlikeDism -Arguments ('/Remount-Image ' + (Format-NtlikeDismOption -Name 'MountDir' -Value $NtlMountDir)) | Out-Null
    }
    elseif ($state.Status -match '^\s*Invalid\s*$') {
        throw ('L''image montée dans ' + $NtlMountDir + ' est invalide : démontez-la (dism /Unmount-Image /MountDir:"' + $NtlMountDir + '" /Discard, puis dism /Cleanup-Mountpoints) et relancez la construction.')
    }

    if (-not (Test-Path -LiteralPath $NtlHive -PathType Leaf)) {
        throw ('Aucune image Windows montée dans ' + $NtlMountDir + ' (fichier ' + $NtlHive + ' absent).')
    }
    Write-Host ('Image montée : ' + $NtlMountDir)
}

Invoke-NtlikeCheckMounted
