# Fonctions communes NTLike : modification d'une image montée.

function Grant-NtlikeWrite {
    # Rend un fichier existant modifiable : attributs, puis propriétaire et droits si Windows le protège.
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not [System.IO.File]::Exists($Path)) { return }
    try {
        [System.IO.File]::SetAttributes($Path, [System.IO.FileAttributes]::Normal)
        [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write).Dispose()
        return
    }
    catch {
        Write-Host ('Fichier protégé, droits accordés aux administrateurs : ' + $Path)
    }
    & takeown.exe /F $Path /A | Out-Null
    & icacls.exe $Path /grant '*S-1-5-32-544:F' /C /Q | Out-Null
    [System.IO.File]::SetAttributes($Path, [System.IO.FileAttributes]::Normal)
}

function Write-NtlikeBytes {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][byte[]]$Bytes)
    [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($Path))
    Grant-NtlikeWrite -Path $Path
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
}
