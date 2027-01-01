# =============================================================================
# Environnement de récupération (WinRE) de l'ordinateur démarré, monté puis remis par reagentc (Windows PowerShell 4.0 et suivants).
#
# $NtlStage : open (place, puis montage), close (enregistrement de ce qui a changé) ou leave (abandon de ce qui est resté monté).
# $NtlMount : dossier de montage. $NtlNeeded : place libre voulue sur la partition de WinRE, en octets.
# close : $NtlCleanup (arguments de DISM), $NtlChanged (ligne du rapport), et les fonctions de Dism\Common.ps1.
# =============================================================================

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$NtlList = $NtlMount + '.txt'

function Invoke-NtlReagent {
    # Code et texte ; le texte dépend de la langue de Windows, sauf le chemin de WinRE.
    param([string[]]$Arguments)
    Write-Host ('> reagentc.exe ' + ($Arguments -join ' '))
    $lines = @(& (Join-Path $env:SystemRoot 'System32\ReAgentc.exe') @Arguments | ForEach-Object { [string]$_ })
    $code = $LASTEXITCODE
    $lines | Where-Object { $_.Trim() } | ForEach-Object { Write-Host $_ }
    return @{ Code = $code; Text = ($lines -join "`n") }
}

function Stop-NtlRecovery {
    # L'étape échoue avec cette phrase, et la fin de l'étape abandonne ce qui est monté.
    param([string]$Why)
    [Console]::Error.WriteLine($Why)
    exit 1
}

function Test-NtlMounted { return (Test-Path -LiteralPath (Join-Path $NtlMount 'Windows')) }

function Clear-NtlMount {
    if (Test-NtlMounted) { $null = Invoke-NtlReagent @('/unmountre', '/path', $NtlMount, '/discard') }
    return (-not (Test-NtlMounted))
}

function Get-NtlContent {
    # Ce qu'une mise à jour ou un pilote ajoute à WinRE : un paquet du magasin, un dossier de pilote.
    $names = foreach ($folder in @('Windows\servicing\Packages', 'Windows\System32\DriverStore\FileRepository')) {
        $path = Join-Path $NtlMount $folder
        if (Test-Path -LiteralPath $path) { Get-ChildItem -LiteralPath $path -Force | ForEach-Object { $_.Name } }
    }
    return (@($names | Sort-Object) -join "`n")
}

function Format-NtlSize { param([double]$Bytes) return ([string][math]::Floor($Bytes / 1MB) + ' Mo') }

function Get-NtlRecoveryVolume {
    # Une partition de récupération n'a pas de lettre : son volume se reconnaît à son chemin.
    param([int]$Disk, [int]$Partition)
    $paths = @((Get-Partition -DiskNumber $Disk -PartitionNumber $Partition).AccessPaths)
    return (Get-CimInstance -ClassName 'Win32_Volume' | Where-Object { $paths -contains $_.DeviceID } | Select-Object -First 1)
}

function Open-NtlRecovery {
    $info = Invoke-NtlReagent @('/info')
    if ($info.Text -notmatch '(?i)\\device\\harddisk(\d+)\\partition(\d+)\\') { Stop-NtlRecovery 'WinRE désactivé sur cet ordinateur' }
    $disk, $partition = [int]$Matches[1], [int]$Matches[2]
    $volume = $null
    try { $volume = Get-NtlRecoveryVolume $disk $partition } catch { Write-Host $_.Exception.Message }
    if ($null -eq $volume -or $null -eq $volume.FreeSpace) { Write-Warning ('Place libre de la partition de récupération illisible (disque ' + $disk + ', partition ' + $partition + ').') }
    elseif ([double]$volume.FreeSpace -lt $NtlNeeded) {
        Stop-NtlRecovery ('Partition de récupération : ' + (Format-NtlSize $volume.FreeSpace) + ' libres, ' + (Format-NtlSize $NtlNeeded) + ' nécessaires')
    }
    else { Write-Host ('Partition de récupération : ' + (Format-NtlSize $volume.FreeSpace) + ' libres sur ' + (Format-NtlSize $volume.Capacity)) }
    if (-not (Clear-NtlMount)) { Stop-NtlRecovery ('Dossier de montage occupé : ' + $NtlMount) }
    $mounted = Invoke-NtlReagent @('/mountre', '/path', $NtlMount)
    if ($mounted.Code -ne 0) { Stop-NtlRecovery ('Montage de WinRE refusé (code ' + $mounted.Code + ')') }
    [System.IO.File]::WriteAllText($NtlList, (Get-NtlContent))
}

function Test-NtlEncrypted {
    # Chiffré, même si la protection est suspendue : WinRE est mesuré par BitLocker.
    try {
        $volume = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -ClassName 'Win32_EncryptableVolume' -Filter ('DriveLetter="' + $env:SystemDrive + '"')
        return ($null -ne $volume -and ([int]$volume.ProtectionStatus -eq 1 -or [int]$volume.ConversionStatus -ne 0))
    }
    catch { return $false }
}

function Close-NtlRecovery {
    if ((Test-Path -LiteralPath $NtlList) -and [System.IO.File]::ReadAllText($NtlList) -ceq (Get-NtlContent)) {
        if (-not (Clear-NtlMount)) { Stop-NtlRecovery ('WinRE encore monté dans ' + $NtlMount) }
        Write-Host 'Rien de nouveau pour WinRE : laissé comme avant.'
        return
    }
    try { $null = Invoke-NtlikeDism -Arguments $NtlCleanup } catch { Write-Warning ('Magasin de composants de WinRE non nettoyé : ' + $_.Exception.Message) }
    $saved = Invoke-NtlReagent @('/unmountre', '/path', $NtlMount, '/commit')
    if ($saved.Code -ne 0) { Stop-NtlRecovery ('Enregistrement de WinRE refusé (code ' + $saved.Code + ')') }
    if (Test-Path -LiteralPath 'Variable:NtlReport') { [Console]::Out.WriteLine($NtlChanged) }
    if (-not (Test-NtlEncrypted)) { return }
    $off = Invoke-NtlReagent @('/disable')
    if ($off.Code -ne 0) { Write-Warning ('WinRE non réactivé pour BitLocker (reagentc /disable : code ' + $off.Code + ').'); return }
    for ($try = 0; $try -lt 2; $try++) {
        $on = Invoke-NtlReagent @('/enable')
        if ($on.Code -eq 0) { return }
    }
    Stop-NtlRecovery ('WinRE reste désactivé (code ' + $on.Code + ') : reagentc /enable')
}

switch ($NtlStage) {
    'open' { Open-NtlRecovery }
    'close' { Close-NtlRecovery }
    default {
        if (Test-NtlMounted) {
            if (-not (Clear-NtlMount)) { Stop-NtlRecovery ('WinRE encore monté dans ' + $NtlMount) }
            Write-Host 'WinRE laissé comme avant.'
        }
        foreach ($left in @($NtlMount, $NtlList)) { if (Test-Path -LiteralPath $left) { Remove-Item -LiteralPath $left -Force -ErrorAction SilentlyContinue } }
    }
}
