# --- Fonctions communes NTLike : langues et fonctionnalités à la demande (Windows PowerShell 5.1) ---

# ISO montés par ce script, démontés à la fin.
$NtlDiscs = New-Object System.Collections.ArrayList
# Ce que les lectures de l'image ont appris : « Pending », une maintenance reste à finir à son premier démarrage ; « NoApps », DISM ne donne pas ses
# applications.
$NtlState = @{ Pending = $false; NoApps = $false }
# Module d'une langue. D'autres paquets s'appellent « LanguagePack » : masqués, ou d'un autre produit, ils ne décident de rien.
$NtlMainPack = '^Microsoft-Windows-((Client|Server|Lip)-Language-?Pack|LanguagePack).*-Package$'

function Write-NtlikeEntry {
    # Ligne du rapport de construction.
    param([Parameter(Mandatory = $true)][string]$Status, [Parameter(Mandatory = $true)][string]$Name, [string]$Detail)
    $entry = [ordered]@{ section = 'features'; status = $Status; name = $Name }
    if ($Detail) { $entry['detail'] = $Detail }
    Write-Host ('##ntlike report ' + (ConvertTo-Json -InputObject $entry -Compress))
}

function Invoke-NtlikeDism {
    # Lance DISM sur l'image et rend son code de sortie.
    param([Parameter(Mandatory = $true)][string]$Arguments)
    $line = '/Image:{0} {1} {2}' -f (ConvertTo-NtlikeArgument $NtlImage), $Arguments, $NtlDismOptions
    Write-Host ('> dism.exe ' + $line)
    return Invoke-NtlikeProcess -FilePath $NtlDism -Arguments $line
}

function Test-NtlikeDismSuccess {
    param([Parameter(Mandatory = $true)][int]$Code)
    return ($Code -eq 0 -or $Code -eq 3010)
}

function Format-NtlikeCode {
    param([Parameter(Mandatory = $true)][int]$Code)
    if ($Code -lt 0) { return ('0x{0:X8}' -f $Code) }
    return [string]$Code
}

function Read-NtlikeDism {
    # Lignes données par une lecture de DISM (/Get-Packages, /Get-Capabilities…).
    param([Parameter(Mandatory = $true)][string]$Arguments)
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $NtlDism
    $startInfo.Arguments = '/Image:{0} {1} {2}' -f (ConvertTo-NtlikeArgument $NtlImage), $Arguments, $NtlDismOptions
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        $text = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if (-not (Test-NtlikeDismSuccess $process.ExitCode)) { throw ('DISM {0} : code {1}.' -f $Arguments, (Format-NtlikeCode $process.ExitCode)) }
        return ($text -split '\r?\n')
    }
    finally { $process.Dispose() }
}

function Get-NtlikePackages {
    # Paquets installés de l'image : identité et langue.
    $identity = $null
    foreach ($line in (Read-NtlikeDism '/Get-Packages /Format:List')) {
        $match = [regex]::Match($line, '^\s*(Package Identity|State)\s*:\s*(.+?)\s*$')
        if (-not $match.Success) { continue }
        if ($match.Groups[1].Value -eq 'Package Identity') { $identity = $match.Groups[2].Value; continue }
        if ($match.Groups[2].Value -match 'Pending') { $NtlState.Pending = $true }
        if ($identity -and $match.Groups[2].Value -match '^Install') {
            $parts = $identity -split '~'
            $language = ''
            if ($parts.Count -ge 4) { $language = $parts[3] }
            [pscustomobject]@{ Identity = $identity; Name = $parts[0]; Language = $language }
        }
        $identity = $null
    }
}

function Get-NtlikeCapabilities {
    # Capacités installées de l'image.
    $identity = $null
    foreach ($line in (Read-NtlikeDism '/Get-Capabilities /Format:List')) {
        $match = [regex]::Match($line, '^\s*(Capability Identity|State)\s*:\s*(.+?)\s*$')
        if (-not $match.Success) { continue }
        if ($match.Groups[1].Value -eq 'Capability Identity') { $identity = $match.Groups[2].Value; continue }
        if ($match.Groups[2].Value -match 'Pending') { $NtlState.Pending = $true }
        if ($identity -and $match.Groups[2].Value -match '^Install') { $identity }
        $identity = $null
    }
}

function Mount-NtlikeDisc {
    # Monte un ISO et rend sa racine ; un ISO déjà monté est réutilisé et le reste.
    param([Parameter(Mandatory = $true)][string]$Path)
    $image = $Path
    $attached = $false
    try { $attached = [bool](Get-DiskImage -ImagePath $Path -ErrorAction Stop).Attached } catch { $attached = $false }
    $disc = [pscustomobject]@{ Image = $null; Letter = $null; Copy = $null }
    if (-not $attached) {
        try {
            Mount-DiskImage -ImagePath $Path -PassThru -ErrorAction Stop | Out-Null
        }
        catch {
            # Chemin réseau, fichier fragmenté ou compressé : montage d'une copie locale.
            $image = Join-Path $NtlStaging (Split-Path -Leaf $Path)
            Write-Host ("Montage impossible ({0}) : copie locale de l'ISO." -f $_.Exception.Message)
            [System.IO.Directory]::CreateDirectory($NtlStaging) | Out-Null
            Copy-Item -LiteralPath $Path -Destination $image -Force
            $disc.Copy = $image
            Mount-DiskImage -ImagePath $image -PassThru -ErrorAction Stop | Out-Null
        }
        $disc.Image = $image
    }
    [void]$NtlDiscs.Add($disc)
    $volume = $null
    $letter = ''
    for ($i = 0; $i -lt 30; $i++) {
        $volume = Get-DiskImage -ImagePath $image | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($volume) {
            $letter = [string]$volume.DriveLetter
            if ($letter -match '^[A-Za-z]$') { break }
        }
        Start-Sleep -Milliseconds 500
    }
    if ($letter -notmatch '^[A-Za-z]$') {
        if (-not $volume -or -not $volume.Path) { throw "ISO monté, mais son volume est introuvable : $Path" }
        $letter = Get-NtlikeFreeDriveLetter
        $code = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: {1}' -f $letter, $volume.Path)
        if ($code -ne 0) { throw ("Lettre {0}: refusée au volume de l'ISO (mountvol, code {1})." -f $letter, $code) }
        $disc.Letter = $letter
    }
    return ('{0}:\' -f $letter)
}

function Dismount-NtlikeDiscs {
    foreach ($disc in @($NtlDiscs)) {
        if ($disc.Letter) { [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: /D' -f $disc.Letter)) }
        if ($disc.Image) {
            try { Dismount-DiskImage -ImagePath $disc.Image -ErrorAction Stop | Out-Null }
            catch { Write-Warning ('ISO resté monté : {0} ({1})' -f $disc.Image, $_.Exception.Message) }
        }
        if ($disc.Copy) { Remove-Item -LiteralPath $disc.Copy -Force -ErrorAction SilentlyContinue }
    }
    $NtlDiscs.Clear()
}

function Open-NtlikeSources {
    # Racine et fichiers de chaque source ; une source absente est signalée.
    foreach ($source in $NtlSources) {
        if ($source -match '\.iso$') {
            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { Write-Warning "Source introuvable : $source"; continue }
            $root = Mount-NtlikeDisc -Path $source
        }
        else {
            if (-not (Test-Path -LiteralPath $source -PathType Container)) { Write-Warning "Source introuvable : $source"; continue }
            $root = $source
        }
        [pscustomobject]@{
            Path = $source
            Root = $root
            Files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { @('.cab', '.appx', '.msix', '.xml') -contains $_.Extension })
        }
    }
}

function Find-NtlikeFile {
    # Premier fichier d'une source dont le nom correspond.
    param([object[]]$Sources, [Parameter(Mandatory = $true)][string]$Name)
    foreach ($source in $Sources) {
        foreach ($file in $source.Files) {
            if ($file.Name -like $Name) { return [pscustomobject]@{ File = $file; Source = $source } }
        }
    }
    return $null
}

function Test-NtlikeSetupText {
    # Le programme d'installation du support a des textes dans cette langue.
    param([Parameter(Mandatory = $true)][string]$Media, [Parameter(Mandatory = $true)][string]$Tag)
    return (Test-Path -LiteralPath (Join-Path $Media ('sources\{0}\setup.exe.mui' -f $Tag)) -PathType Leaf)
}

function Set-NtlikeSetupLanguage {
    # Langue au démarrage du programme d'installation, dans lang.ini. Rend le code de DISM.
    param([Parameter(Mandatory = $true)][string]$Media, [Parameter(Mandatory = $true)][string]$Tag)
    return (Invoke-NtlikeDism ('/Set-SetupUILang:{0} /Distribution:{1}' -f $Tag, (ConvertTo-NtlikeArgument $Media)))
}

function Repair-NtlikeSetupLanguage {
    # Quand la langue par défaut de lang.ini n'a pas de textes, une autre qui en a prend sa place. Rend le code de DISM.
    param([Parameter(Mandatory = $true)][string]$Media)
    $current = ''
    $other = ''
    foreach ($line in ([System.IO.File]::ReadAllText((Join-Path $Media 'sources\lang.ini')) -split '\r?\n')) {
        if ($line -match '^\s*\[Fallback') { break }
        if ($line -notmatch '^\s*([A-Za-z0-9-]+)\s*=\s*(\d+)') { continue }
        $tag = $Matches[1]
        # 3 : langue par défaut.
        if ($Matches[2] -eq '3') { $current = $tag }
        if (-not $other -and (Test-NtlikeSetupText -Media $Media -Tag $tag)) { $other = $tag }
    }
    if (-not $current -or -not $other -or (Test-NtlikeSetupText -Media $Media -Tag $current)) { return 0 }
    Write-Host ('lang.ini : {0} par défaut, {1} n''a pas de textes' -f $other, $current)
    return (Set-NtlikeSetupLanguage -Media $Media -Tag $other)
}
