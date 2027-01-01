# --- Fonctions communes NTLike : support d'installation et ISO (Windows PowerShell 5.1) ---

function ConvertTo-NtlikeArgument {
    # Argument de ligne de commande Windows (règles de CommandLineToArgvW) : guillemets si nécessaire et
    # barres obliques inverses finales doublées pour ne pas échapper le guillemet fermant.
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Value)
    if ($Value.Contains('"')) { throw "Argument non pris en charge (guillemet) : $Value" }
    if ($Value.Length -gt 0 -and $Value -notmatch '\s') { return $Value }
    $trailing = [regex]::Match($Value, '\\*$').Value
    return '"' + $Value + $trailing + '"'
}

function Invoke-NtlikeProcess {
    # Exécute un programme avec une ligne d'arguments déjà quotée (sans réinterprétation par PowerShell) et
    # retourne son code de sortie. Les lignes de progression « NN% » ne sont affichées que par paliers de 10 %.
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Arguments
    )
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = $Arguments
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        $lastStep = -1
        while ($true) {
            $line = $process.StandardOutput.ReadLine()
            if ($null -eq $line) { break }
            $text = $line.Trim()
            if ($text.Length -eq 0) { continue }
            $progress = [regex]::Match($text, '^(\d{1,3})(?:[.,]\d+)?\s?%')
            if ($progress.Success) {
                $step = [math]::Floor([int]$progress.Groups[1].Value / 10)
                if ($step -le $lastStep) { continue }
                $lastStep = $step
            }
            Write-Host $text
        }
        $process.WaitForExit()
        return $process.ExitCode
    }
    finally {
        $process.Dispose()
    }
}

function Get-NtlikeFullPath {
    # Chemin absolu du fournisseur de fichiers (sans caractères génériques), sans séparateur final sauf pour une
    # racine (« X:\ »). Les chemins transmis aux API .NET passent par cette fonction.
    param([Parameter(Mandatory = $true)][string]$Path)
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $trimmed = $full.TrimEnd([char[]]@('\', '/'))
    if ($trimmed.Length -eq 0 -or $trimmed -match '^[A-Za-z]:$') { return $full }
    return $trimmed
}

function Test-NtlikePathUnder {
    # Vrai si $Path est $Root ou un de ses sous-dossiers (comparaison insensible à la casse).
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string]$Root)
    $p = (Get-NtlikeFullPath $Path).TrimEnd([char[]]@('\', '/'))
    $r = (Get-NtlikeFullPath $Root).TrimEnd([char[]]@('\', '/'))
    if ([string]::Equals($p, $r, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    return $p.StartsWith($r + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-NtlikeFreeDriveLetter {
    # Première lettre de lecteur libre, de Z: à D:.
    $used = @{}
    foreach ($drive in [System.IO.DriveInfo]::GetDrives()) { $used[$drive.Name.Substring(0, 1).ToUpperInvariant()] = $true }
    foreach ($drive in @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue)) {
        if ($drive.Name.Length -eq 1) { $used[$drive.Name.ToUpperInvariant()] = $true }
    }
    foreach ($code in 90..68) {
        $letter = [string][char]$code
        if (-not $used.ContainsKey($letter)) { return $letter }
    }
    throw "Aucune lettre de lecteur libre pour accéder à l'ISO monté."
}

function Assert-NtlikeMediaNotMounted {
    # Une image (install.wim, boot.wim…) de ce dossier encore montée par DISM empêcherait la copie :
    # l'erreur est explicite plutôt qu'un échec de robocopy sur un fichier verrouillé.
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return }
    try {
        $mounted = @(Get-WindowsImage -Mounted -ErrorAction Stop)
    }
    catch {
        return
    }
    foreach ($image in $mounted) {
        if ($image.ImagePath -and (Test-NtlikePathUnder -Path ([string]$image.ImagePath) -Root $Path)) {
            throw ('L''image {0} est encore montée dans {1} : démontez-la (dism /Unmount-Image /MountDir:"{1}" /Discard) avant de recopier le support.' -f $image.ImagePath, $image.Path)
        }
    }
}

function Copy-NtlikeMediaTree {
    # Copie miroir d'une arborescence de support avec robocopy : la destination devient une copie exacte de la
    # source (les fichiers en trop sont supprimés). Données et horodatages seulement : l'attribut lecture seule des
    # fichiers d'un ISO n'est pas recopié.
    # -Exclude : fichiers de la source, par leur chemin complet, à ne pas copier.
    param([Parameter(Mandatory = $true)][string]$Source, [Parameter(Mandatory = $true)][string]$Destination, [string[]]$Exclude = @())
    $from = Get-NtlikeFullPath $Source
    $to = Get-NtlikeFullPath $Destination
    if ($to.TrimEnd([char[]]@('\', '/')).Length -le 2) { throw "Destination de copie refusée (racine de lecteur) : $Destination" }
    if ((Test-NtlikePathUnder -Path $to -Root $from) -or (Test-NtlikePathUnder -Path $from -Root $to)) {
        throw "La source et la destination de la copie se recouvrent : $from -> $to"
    }
    $robocopy = Join-Path $env:SystemRoot 'System32\robocopy.exe'
    if (-not (Test-Path -LiteralPath $robocopy -PathType Leaf)) { $robocopy = 'robocopy.exe' }
    $arguments = @(
        (ConvertTo-NtlikeArgument $from),
        (ConvertTo-NtlikeArgument $to),
        '/MIR', '/COPY:DT', '/DCOPY:T', '/R:2', '/W:2', '/NP', '/NFL', '/NDL', '/NJH', '/XJ',
        '/XD', (ConvertTo-NtlikeArgument 'System Volume Information'), '$RECYCLE.BIN'
    ) -join ' '
    if ($Exclude.Count -gt 0) { $arguments += ' /XF ' + (@($Exclude | ForEach-Object { ConvertTo-NtlikeArgument $_ }) -join ' ') }
    Write-Host "Copie du support : $from -> $to"
    $code = Invoke-NtlikeProcess -FilePath $robocopy -Arguments $arguments
    # robocopy : 0 à 7 = succès (bits « copiés », « en trop », « différents ») ; 8 et plus = échec ; négatif = arrêté net par Windows.
    if (($code -lt 0) -or ($code -ge 8)) {
        throw "La copie du support a échoué (robocopy, code $code) : $from -> $to. Un fichier est peut-être verrouillé (image encore montée ?) ou l'espace disque est insuffisant."
    }
}

function Clear-NtlikeReadOnly {
    # Retire l'attribut lecture seule des fichiers (install.wim, boot.wim… doivent être modifiables).
    param([Parameter(Mandatory = $true)][string]$Path)
    $errors = $null
    $files = @(Get-ChildItem -LiteralPath $Path -Recurse -Force -File -ErrorAction SilentlyContinue -ErrorVariable errors)
    $count = 0
    foreach ($file in $files) {
        if ($file.Attributes -band [System.IO.FileAttributes]::ReadOnly) {
            $file.Attributes = $file.Attributes -bxor [System.IO.FileAttributes]::ReadOnly
            $count++
        }
    }
    if ($count -gt 0) { Write-Host "Attribut lecture seule retiré de $count fichier(s)." }
    if ($errors -and $errors.Count -gt 0) { Write-Warning ('{0} élément(s) de {1} illisible(s) : attribut lecture seule non vérifié.' -f $errors.Count, $Path) }
}

function Test-NtlikeMedia {
    # Vérifie qu'un dossier contient un support Windows : sources\install.wim, install.esd ou install.swm.
    param([Parameter(Mandatory = $true)][string]$Path, [switch]$Quiet)
    $sources = Join-Path $Path 'sources'
    if (-not (Test-Path -LiteralPath $sources -PathType Container)) {
        throw "Support Windows non valide : dossier « sources » introuvable dans $Path."
    }
    $images = @()
    foreach ($name in @('install.wim', 'install.esd', 'install.swm')) {
        if (Test-Path -LiteralPath (Join-Path $sources $name) -PathType Leaf) { $images += $name }
    }
    if ($images.Count -eq 0) {
        throw "Support Windows non valide : aucune image d'installation (install.wim, install.esd ou install.swm) dans $sources."
    }
    if ($Quiet) { return }
    if ($images.Count -gt 1) { Write-Warning ('Plusieurs images d''installation dans {0} : {1}.' -f $sources, ($images -join ', ')) }
    if (-not (Test-Path -LiteralPath (Join-Path $sources 'boot.wim') -PathType Leaf)) {
        Write-Warning "sources\boot.wim est absent de $Path : le support ne pourra pas démarrer."
    }
    Write-Host ('Support Windows : {0} (image d''installation : {1}).' -f $Path, ($images -join ', '))
}

function Select-NtlikeBootCandidate {
    # Fichiers d'amorçage El Torito : premier groupe de certificat dont une image UEFI existe, puis premier candidat
    # de ce groupe dont tous les fichiers existent. Retourne $null si aucun candidat n'est utilisable.
    param([Parameter(Mandatory = $true)][object[]]$Candidates)
    $groups = @()
    foreach ($candidate in $Candidates) {
        if ($groups -notcontains $candidate.Certificate) { $groups += $candidate.Certificate }
    }
    foreach ($group in $groups) {
        $members = @($Candidates | Where-Object { $_.Certificate -eq $group })
        $withUefi = @($members | Where-Object { Test-Path -LiteralPath $_.UefiBootFile -PathType Leaf })
        if ($withUefi.Count -eq 0) { continue }
        foreach ($candidate in $withUefi) {
            if ($candidate.BiosBootFile -and -not (Test-Path -LiteralPath $candidate.BiosBootFile -PathType Leaf)) { continue }
            return $candidate
        }
    }
    return $null
}
