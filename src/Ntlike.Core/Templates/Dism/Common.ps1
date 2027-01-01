# Fonctions communes des scripts DISM de NTLike (Windows PowerShell 5.1).
# Variables attendues : $NtlDism (dism.exe) et $NtlDismLog (journal DISM).
$ErrorActionPreference = 'Stop'

# Option DISM /Nom:"valeur" ; un antislash final est doublé pour ne pas échapper le guillemet fermant.
function Format-NtlikeDismOption {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Value)
    if ($Value.EndsWith('\')) {
        $Value = $Value + '\'
    }
    return '/' + $Name + ':"' + $Value + '"'
}

# Code de sortie lisible : décimal pour un code Win32, hexadécimal pour un HRESULT (code négatif).
function Format-NtlikeExitCode {
    param([int]$Code)
    if ($Code -lt 0 -or $Code -gt 65535) {
        return ('0x{0:X8}' -f $Code)
    }
    return [string]$Code
}

# Taille lisible d'un fichier (Mo).
function Format-NtlikeSize {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return '?'
    }
    $length = (Get-Item -LiteralPath $Path -Force).Length
    return ([string][math]::Round($length / 1MB) + ' Mo')
}

# Exécute dism.exe avec /English et /LogPath. Échec si le code n'est ni 0 ni 3010.
# -Capture : retourne la sortie standard (sinon elle est affichée directement).
function Invoke-NtlikeDism {
    param(
        [Parameter(Mandatory = $true)][string]$Arguments,
        [switch]$Capture)
    $fullArguments = $Arguments + ' /English ' + (Format-NtlikeDismOption -Name 'LogPath' -Value $NtlDismLog)
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $NtlDism
    $startInfo.Arguments = $fullArguments
    $startInfo.UseShellExecute = $false
    if ($Capture) {
        $startInfo.RedirectStandardOutput = $true
    }
    Write-Host ('dism.exe ' + $fullArguments)
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $output = $null
    if ($Capture) {
        $output = $process.StandardOutput.ReadToEnd()
    }
    $process.WaitForExit()
    $code = $process.ExitCode
    $process.Dispose()
    if ($code -ne 0 -and $code -ne 3010) {
        # Arrêté brutalement, dism.exe n'écrit pas son code : NTLike le lit ici.
        if (('{0:X8}' -f $code).StartsWith('C0')) { Write-Host ('Error: ' + ('0x{0:X8}' -f $code)) }
        $message = 'DISM a échoué (code ' + (Format-NtlikeExitCode -Code $code) + ') : dism.exe ' + $Arguments + '. Journal DISM : ' + $NtlDismLog
        if ($output) {
            $message = $message + [Environment]::NewLine + $output.Trim()
        }
        throw $message
    }
    return $output
}

# Index des éditions d'un fichier WIM, ESD ou SWM (ordre croissant).
function Get-NtlikeImageIndexes {
    param([Parameter(Mandatory = $true)][string]$ImageFile)
    $text = Invoke-NtlikeDism -Arguments ('/Get-ImageInfo ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $ImageFile)) -Capture
    $indexes = New-Object System.Collections.Generic.List[int]
    foreach ($line in ($text -split "`r`n|`n|`r")) {
        if ($line -match '^\s*Index\s*:\s*(\d+)\s*$') {
            $indexes.Add([int]$Matches[1])
        }
    }
    if ($indexes.Count -eq 0) {
        throw ('Aucune édition trouvée dans ' + $ImageFile + '.')
    }
    return @($indexes | Sort-Object -Unique)
}

# Vérifie que l'image contient exactement les éditions attendues.
function Assert-NtlikeImageIndexes {
    param(
        [Parameter(Mandatory = $true)][string]$ImageFile,
        [Parameter(Mandatory = $true)][int[]]$Expected)
    $actual = @(Get-NtlikeImageIndexes -ImageFile $ImageFile)
    $wanted = @($Expected | Sort-Object -Unique)
    if (($actual -join ',') -ne ($wanted -join ',')) {
        throw ('Éditions inattendues dans ' + $ImageFile + ' : ' + ($actual -join ', ') + ' (attendu : ' + ($wanted -join ', ') + '). Relancez la planification avec les informations à jour de l''image.')
    }
}

# Retire l'attribut lecture seule (fichiers copiés depuis un ISO).
function Clear-NtlikeReadOnly {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $item = Get-Item -LiteralPath $Path -Force
        if ($item.IsReadOnly) {
            $item.IsReadOnly = $false
        }
    }
}

function Remove-NtlikeFile {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Force -Recurse
    }
}

function New-NtlikeDirectory {
    param([Parameter(Mandatory = $true)][string]$Path)
    [System.IO.Directory]::CreateDirectory($Path) | Out-Null
}

# Remplace Destination par Source ; l'original est restauré si le déplacement échoue.
function Move-NtlikeFile {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination)
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        throw ('Fichier introuvable : ' + $Source)
    }
    New-NtlikeDirectory -Path ([System.IO.Path]::GetDirectoryName($Destination))
    $backup = $Destination + '.ntlike-old'
    Remove-NtlikeFile -Path $backup
    $hadDestination = Test-Path -LiteralPath $Destination -PathType Leaf
    if ($hadDestination) {
        Clear-NtlikeReadOnly -Path $Destination
        Move-Item -LiteralPath $Destination -Destination $backup -Force
    }
    try {
        Move-Item -LiteralPath $Source -Destination $Destination -Force
    }
    catch {
        if ($hadDestination) {
            Move-Item -LiteralPath $backup -Destination $Destination -Force
        }
        throw
    }
    if ($hadDestination) {
        Remove-NtlikeFile -Path $backup
    }
}

# Empreinte SHA-256 d'un fichier. Classes .NET plutôt que Get-FileHash : ce dernier est une fonction de module, absente
# si powershell.exe hérite du PSModulePath de PowerShell 7.
function Get-NtlikeFileHash {
    param([Parameter(Mandatory = $true)][string]$Path)
    $algorithm = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
        return ([System.BitConverter]::ToString($algorithm.ComputeHash($stream)) -replace '-', '')
    }
    finally {
        $stream.Dispose()
        $algorithm.Dispose()
    }
}

# Remplace le contenu de Destination par celui de Source en conservant les attributs de Destination (système, caché...).
function Copy-NtlikeKeepingAttributes {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination)
    $attributes = [System.IO.FileAttributes]::Normal
    if (Test-Path -LiteralPath $Destination -PathType Leaf) {
        $attributes = [System.IO.File]::GetAttributes($Destination)
        [System.IO.File]::SetAttributes($Destination, [System.IO.FileAttributes]::Normal)
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
    [System.IO.File]::SetAttributes($Destination, $attributes)
}

# Index amorçable inscrit dans l'en-tête d'un fichier WIM (entier de 32 bits au décalage 120) : 0 si aucune édition ne
# l'est, -1 si l'en-tête n'est pas lisible.
function Get-NtlikeBootIndex {
    param([Parameter(Mandatory = $true)][string]$Path)
    $header = New-Object byte[] 124
    $length = 0
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
        while ($length -lt $header.Length) {
            $count = $stream.Read($header, $length, $header.Length - $length)
            if ($count -le 0) {
                break
            }
            $length += $count
        }
    }
    finally {
        $stream.Dispose()
    }
    if ($length -lt $header.Length -or [System.Text.Encoding]::ASCII.GetString($header, 0, 5) -cne 'MSWIM') {
        return -1
    }
    return [System.BitConverter]::ToInt32($header, 120)
}

# Fichier image présent et modifiable.
function Assert-NtlikeImageFile {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw ('Fichier image introuvable : ' + $Path)
    }
    Clear-NtlikeReadOnly -Path $Path
}

# Dossier de montage : local, NTFS et vide (créé au besoin).
function Assert-NtlikeMountDirectory {
    param([Parameter(Mandatory = $true)][string]$Path)
    if ($Path.StartsWith('\\')) {
        throw ('Le dossier de montage doit être sur un volume local NTFS, pas sur un partage réseau : ' + $Path)
    }
    New-NtlikeDirectory -Path $Path
    $content = @(Get-ChildItem -LiteralPath $Path -Force)
    if ($content.Count -gt 0) {
        throw ('Le dossier de montage n''est pas vide : ' + $Path + '. Si une image y est encore montée, démontez-la (dism /Unmount-Image /MountDir:"' + $Path + '" avec /Commit pour enregistrer ses modifications ou /Discard pour les abandonner, puis dism /Cleanup-Mountpoints) ; sinon, videz ce dossier.')
    }
    $root = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($Path))
    $drive = New-Object System.IO.DriveInfo($root)
    if ($drive.DriveFormat -ne 'NTFS') {
        throw ('Le dossier de montage doit être sur un volume NTFS (' + $root + ' est en ' + $drive.DriveFormat + ') : ' + $Path)
    }
}

# Exporte les éditions indiquées (ordre croissant) vers un nouveau fichier.
# Names : table index -> nouveau nom (/DestinationName), facultative.
function Export-NtlikeImages {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [string]$SwmPattern,
        [Parameter(Mandatory = $true)][string]$Destination,
        [Parameter(Mandatory = $true)][string]$Compression,
        [Parameter(Mandatory = $true)][int[]]$Indexes,
        [hashtable]$Names)
    Remove-NtlikeFile -Path $Destination
    New-NtlikeDirectory -Path ([System.IO.Path]::GetDirectoryName($Destination))
    $total = $Indexes.Count
    $position = 0
    foreach ($index in @($Indexes | Sort-Object)) {
        $position++
        $arguments = '/Export-Image ' + (Format-NtlikeDismOption -Name 'SourceImageFile' -Value $Source)
        if ($SwmPattern) {
            $arguments = $arguments + ' ' + (Format-NtlikeDismOption -Name 'SWMFile' -Value $SwmPattern)
        }
        $arguments = $arguments + ' /SourceIndex:' + $index + ' ' + (Format-NtlikeDismOption -Name 'DestinationImageFile' -Value $Destination)
        if ($Names -and $Names.ContainsKey($index)) {
            $arguments = $arguments + ' ' + (Format-NtlikeDismOption -Name 'DestinationName' -Value ([string]$Names[$index]))
        }
        $arguments = $arguments + ' /Compress:' + $Compression + ' /CheckIntegrity'
        Write-Host ('Export de l''édition ' + $index + ' (' + $position + '/' + $total + ')')
        Invoke-NtlikeDism -Arguments $arguments | Out-Null
    }
}

# Convertit une image ESD ou SWM en WIM (toutes les éditions, numérotation conservée).
function Convert-NtlikeInstallImage {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [string]$SwmPattern,
        [Parameter(Mandatory = $true)][string]$Destination,
        [Parameter(Mandatory = $true)][string]$WorkFile)
    $indexes = @(Get-NtlikeImageIndexes -ImageFile $Source)
    Write-Host ('Conversion de ' + $Source + ' en WIM (' + $indexes.Count + ' édition(s), compression maximale)')
    Export-NtlikeImages -Source $Source -SwmPattern $SwmPattern -Destination $WorkFile -Compression 'max' -Indexes $indexes
    $exported = @(Get-NtlikeImageIndexes -ImageFile $WorkFile)
    if ($exported.Count -ne $indexes.Count) {
        throw ('Conversion incomplète : ' + $exported.Count + ' édition(s) exportée(s) sur ' + $indexes.Count + '.')
    }
    Move-NtlikeFile -Source $WorkFile -Destination $Destination
    Write-Host ('Image convertie : ' + $Destination + ' (' + (Format-NtlikeSize -Path $Destination) + ')')
}
