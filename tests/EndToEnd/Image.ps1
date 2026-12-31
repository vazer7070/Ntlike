# Fonctions communes aux essais qui montent une image (à charger après Common.ps1). Elles lisent $Program, $Image, $Index, $WorkDirectory,
# $ReportDirectory et $scratch du script qui les charge, et $mount et $inner pour WinRE. Compatible Windows PowerShell 5.1 et PowerShell 7.

$utf8 = New-Object System.Text.UTF8Encoding $false
$dismLog = Join-Path $env:SystemRoot 'Logs\DISM\dism.log'
$started = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
$script:mounts = New-Object 'System.Collections.Generic.Stack[string]'

function Get-FreeSpace { ([IO.DriveInfo][IO.Path]::GetPathRoot([IO.Path]::GetFullPath($WorkDirectory))).AvailableFreeSpace / 1GB }

# Une partie de l'essai : une erreur y met fin, sans empêcher les suivantes.
function Invoke-Part([string] $Title, [scriptblock] $Part) {
    Write-Section ('{0} ({1:N0} Go libres)' -f $Title, (Get-FreeSpace))
    try { & $Part }
    catch {
        Add-Check "$Title : jusqu'au bout" 'ECHEC' $_.Exception.Message
        Write-Host $_.ScriptStackTrace
        Show-ErrorLine $dismLog
    }
}

# Contrôle réussi quand la liste est vide ; sinon, ses premiers éléments disent pourquoi.
function Confirm-None([string] $Name, [object[]] $Wrong, [string] $Detail) {
    $Wrong = @($Wrong | Where-Object { $_ })
    if (-not $Wrong.Count) { Add-Check $Name 'OK' $Detail; return }
    $Wrong | Select-Object -Skip 10 -First 60 | ForEach-Object { "  $_" } | Write-Host
    Add-Check $Name 'ECHEC' ('{0} : {1}' -f $Wrong.Count, (($Wrong | Select-Object -First 10) -join ' ; '))
}

function Compare-List([object[]] $Expected, [object[]] $Actual) {
    $Expected | Where-Object { $_ -and $Actual -notcontains $_ } | ForEach-Object { "manque $_" }
    $Actual | Where-Object { $_ -and $Expected -notcontains $_ } | ForEach-Object { "en trop $_" }
}

# Lance ntlike et rend son code, sa sortie, ses messages et sa durée, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $scratch 'erreurs.txt'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim()
    Write-Host ('code {0}, {1:N0} s' -f $code, $clock.Elapsed.TotalSeconds)
    if ($errors) { Write-Host $errors }
    [pscustomobject]@{ Code = $code; Text = $lines -join [Environment]::NewLine; Errors = $errors; Seconds = $clock.Elapsed.TotalSeconds }
}

# Ouvre une ISO le temps d'une lecture, qui reçoit un de ses dossiers. Son lecteur peut apparaître un instant après elle.
function Use-Iso([scriptblock] $IsoReading, [string] $Disc = $Image, [string] $Child = 'sources') {
    if (-not (Get-DiskImage -ImagePath $Disc).Attached) { Mount-DiskImage -ImagePath $Disc | Out-Null }
    try {
        for ($try = 1; ; $try++) {
            $volume = Get-DiskImage -ImagePath $Disc | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
            $folder = "$(if ($volume) { $volume.DriveLetter }):\$Child"
            if ($folder -match '^[A-Z]:' -and (Test-Path -LiteralPath $folder)) { break }
            if ($try -ge 30) { throw "$Disc ouverte, sans lecteur ou sans dossier ($folder)" }
            Start-Sleep -Seconds 1
        }
        & $IsoReading $folder
    }
    finally { try { Dismount-DiskImage -ImagePath $Disc | Out-Null } catch { Write-Host "Fermeture de $Disc : $($_.Exception.Message)" } }
}

function Open-Image([string] $File, [int] $ImageIndex, [string] $Path, [switch] $ReadOnly) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $Path -ReadOnly:$ReadOnly | Out-Null
    $script:mounts.Push($Path)
}

# Démonte la dernière image ouverte, sans rien enregistrer. Un fichier encore ouvert un instant fait échouer un premier essai. Une image qui reste
# montée compte pour un échec, sans arrêter la partie : ce qui y a été lu reste bon.
function Close-Image {
    $path = $script:mounts.Pop()
    for ($try = 1; $try -le 3; $try++) {
        if ($try -gt 1) { Start-Sleep -Seconds 5 }
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        try { Dismount-WindowsImage -Path $path -Discard | Out-Null; return } catch { $message = $_.Exception.Message }
        Write-Host "Démontage de $path, essai $try : $message"
    }
    Add-Check "Démontage de $(Split-Path -Leaf $path)" 'ECHEC' $message
    Show-ErrorLine $dismLog
}

function Close-AllImage { while ($script:mounts.Count) { Close-Image } }

function Use-Image([string] $File, [int] $ImageIndex, [string] $Path, [scriptblock] $Reading) {
    Open-Image $File $ImageIndex $Path -ReadOnly
    try { & $Reading } finally { Close-Image }
}

# Copie de WinRE, prise dans l'édition montée dans $mount, et ouverte dans $inner.
function Use-Recovery([scriptblock] $RecoveryReading) {
    $copy = Join-Path $scratch "$(Split-Path -Leaf $inner).wim"
    [IO.File]::Copy((Join-Path $mount 'Windows\System32\Recovery\Winre.wim'), $copy, $true)
    [IO.File]::SetAttributes($copy, 'Normal')
    Write-Host ('Winre.wim : {0:N0} Mo' -f ((Get-Item -LiteralPath $copy).Length / 1MB))
    try { Use-Image $copy 1 $inner $RecoveryReading } finally { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
}

# Dernières erreurs que DISM ou le magasin de composants ont écrites depuis le début de l'essai.
function Show-ErrorLine([string] $File) {
    if (-not (Test-Path -LiteralPath $File)) { return }
    Write-Host "--- $File (erreurs et avertissements)"
    Get-Content -LiteralPath $File -Tail 20000 | Where-Object { $_ -match '^(\S+ \S+), (Error|Warning)\s' -and $Matches[1] -ge $started } | Select-Object -Last 60 | Write-Host
}

# Fin des journaux d'une construction, après un échec.
function Show-Log([string] $Directory) {
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $Directory 'Logs') -File -Filter 'ntlike-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1)) {
        Write-Host "--- $($file.FullName)"
        Get-Content -LiteralPath $file.FullName -Tail 60 -Encoding UTF8 | Write-Host
    }
    foreach ($log in (Join-Path $Directory 'Logs\dism.log'), (Join-Path $env:SystemRoot 'Logs\CBS\CBS.log')) { Show-ErrorLine $log }
}

# Écrit un preset qui ne reconstruit ni l'image, ni l'ISO.
function Save-Preset([string] $Name, $Content) {
    $preset = [ordered]@{ schemaVersion = 1; name = $Name }
    foreach ($key in $Content.Keys) { $preset[$key] = $Content[$key] }
    $preset.output = [ordered]@{ rebuildImage = $false; createIso = $false }
    $path = Join-Path $ReportDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($path, ($preset | ConvertTo-Json -Depth 8), $utf8)
    $path
}

# Construit, montre les étapes longues ou en échec, et rend les lignes d'une rubrique du rapport. « $Codes » : codes de fin attendus.
function Invoke-Build([string] $Name, $Content, [string] $Section, [string[]] $Source, [string] $Workspace, [int[]] $Codes = @(0)) {
    $preset = Save-Preset $Name $Content
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Logged $Program (@('build', $preset) + $Source + @('--workspace', $Workspace, '--yes', '--verbose', '--continue-on-error')) -LogFile (Join-Path $ReportDirectory "$Name.txt")
    Add-Check $Name $(if ($Codes -contains $code) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
    if ($Codes -notcontains $code) { Show-Log $Workspace }
    $script:isBuilt = $code -in 0, 7
    $file = Get-ChildItem -LiteralPath (Join-Path $Workspace 'Constructions') -Recurse -File -Filter 'rapport.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $file) { throw "pas de rapport dans $Workspace\Constructions" }
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory "$Name.rapport.json") -Force
    $report = [IO.File]::ReadAllText($file.FullName, $utf8) | ConvertFrom-Json
    foreach ($step in $report.steps | Select-Object number, title, image, state, seconds, error, warnings) {
        if ($step.seconds -ge 20 -or $step.state -ne 'succeeded') { Write-Host ('  étape {0} | {1} | {2:N0} s | {3} | {4} {5} {6}' -f $step.number, $step.state, $step.seconds, $step.image, $step.title, $step.error, ($step.warnings -join ' ; ')) }
    }
    $lines = @($report.sections | Where-Object id -eq $Section | ForEach-Object { $_.entries } | Select-Object image, status, name, detail)
    foreach ($line in $lines) { Write-Host ('  {0} | {1} | {2} | {3}' -f $line.image, $line.status, $line.name, ("$($line.detail)" -replace '\s*\n\s*', ' ; ')) }
    $lines
}
