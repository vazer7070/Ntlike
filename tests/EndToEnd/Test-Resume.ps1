<#
.SYNOPSIS
  Coupe une construction Windows réelle, la reprend et compare le résultat à une construction sans coupure.
.DESCRIPTION
  Une première construction sert de référence. La même, dans un autre espace de travail, est tuée pendant les retraits, reprise, tuée
  pendant une commande DISM, puis reprise jusqu'au bout. Les deux install.wim sont comparés sans NTLike. Une troisième est tuée puis
  abandonnée : ni image montée, ni ruche chargée ne doit rester.
  À lancer en administrateur sur une machine d'essai (45 Go libres, une à deux heures). Seul le dossier de travail est modifié.
.EXAMPLE
  .\Test-Resume.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\reprise
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-reprise',
    [string] $ReportDirectory = 'D:\ntlike\rapport'
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$dism = "$env:SystemRoot\System32\dism.exe"
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
$preset = Join-Path $WorkDirectory 'reprise.ntlike.json'
$utf8 = New-Object System.Text.UTF8Encoding $false

function Get-Journal([string] $Workspace) {
    $file = Get-ChildItem -Path (Join-Path $Workspace 'Constructions\*\journal.json') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $file) { return }
    # Le programme remplace le fichier pendant la lecture : la suivante sera la bonne.
    try { [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json } catch { }
}

function Get-BuildArguments([string] $Workspace) {
    @('build', $preset, '--source', $Image, '--index', "$Index", '--workspace', $Workspace, '--yes')
}

# Programmes lancés par un processus, à tous les niveaux.
function Get-Descendants([int] $Id) {
    foreach ($child in Get-CimInstance Win32_Process -Filter "ParentProcessId=$Id") {
        $child
        Get-Descendants $child.ProcessId
    }
}

# Construit, et tue le programme (lui seul) dès que la condition est vraie. Renvoie l'étape en cours, ou rien si la construction a fini avant.
function Stop-Build([string] $Workspace, [string] $Label, [scriptblock] $When, [string[]] $More = @()) {
    $log = Join-Path $ReportDirectory "reprise-$Label"
    $quoted = (Get-BuildArguments $Workspace) + $More | ForEach-Object { '"' + $_ + '"' }
    $process = Start-Process -FilePath $Program -ArgumentList $quoted -PassThru -NoNewWindow -RedirectStandardOutput "$log.txt" -RedirectStandardError "$log.erreurs.txt"
    $null = $process.Handle
    while (-not $process.HasExited) {
        $journal = Get-Journal $Workspace
        $step = if ($journal -and $journal.processId -eq $process.Id) { $journal.steps | Where-Object state -eq 'running' | Select-Object -First 1 }
        $children = @(Get-Descendants $process.Id)
        if ($step -and (& $When $step $children)) {
            Stop-Process -Id $process.Id -Force
            $process.WaitForExit()
            Write-Host "Tué pendant « $($step.title) » ($($children.Count) programme(s) lancé(s) par NTLike)."
            Start-Sleep -Seconds 3
            $alive = @($children | Where-Object { $_.Name -notmatch '^conhost' -and (Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue) })
            Add-Check "$Label : les programmes lancés s'arrêtent avec NTLike" $(if ($alive.Count -eq 0) { 'OK' } else { 'ECHEC' }) (($alive | ForEach-Object Name) -join ', ')
            return $step
        }
        Start-Sleep -Milliseconds 100
    }
    Add-Check "$Label : construction tuée" 'ECHEC' "terminée avant la coupure, code $($process.ExitCode)"
}

# Images montées, d'après DISM.
function Get-Mounts { @(& $dism /English /Get-MountedWimInfo | Where-Object { $_ -match '^Mount Dir : (.+)$' } | ForEach-Object { $Matches[1] }) }
function Get-Hives { @(& "$env:SystemRoot\System32\reg.exe" query HKLM | Where-Object { $_ -match 'NTLIKE' }) }

# Fichiers d'une image : chemin et taille, sauf ce que Windows et DISM écrivent eux-mêmes (journaux, ruches, caches du magasin).
function Get-Files([string] $Wim) {
    $mount = Join-Path $WorkDirectory 'controle'
    New-Item -ItemType Directory -Force -Path $mount | Out-Null
    & $dism /English /Mount-Image /ImageFile:$Wim /Index:1 /MountDir:$mount /ReadOnly | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Montage de $Wim : code $LASTEXITCODE" }
    try {
        $root = $mount.TrimEnd('\') + '\'
        $hives = 'ntlikeA', 'ntlikeB'
        $result = @{ Files = @{}; Services = @(); Build = $null; Packages = @() }
        $ignored = '^(Windows\\(Logs|Temp|CbsTemp|servicing\\(Sessions|LCU)|WinSxS\\(Temp|Backup|ManifestCache|pending)|INF\\setupapi|System32\\(config|LogFiles|catroot2?|DriverStore\\(infpub|infstor|infstrng|drvindex))|SoftwareDistribution)|ProgramData\\Microsoft\\Windows\\(AppRepository|WER)|.*\.(log|etl|blf|regtrans-ms|LOG1|LOG2)$|.*NTUSER\.DAT)'
        $pending = New-Object System.Collections.Generic.Stack[string]
        $pending.Push($root)
        while ($pending.Count) {
            foreach ($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force -ErrorAction SilentlyContinue) {
                $relative = $entry.FullName.Substring($root.Length)
                if ($relative -match $ignored) { continue }
                if ($entry.PSIsContainer) { if (-not ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { $pending.Push($entry.FullName) } }
                else { $result.Files[$relative] = $entry.Length }
            }
        }
        $copy = Join-Path $WorkDirectory 'ruches'
        New-Item -ItemType Directory -Force -Path $copy | Out-Null
        foreach ($name in 'SYSTEM', 'SOFTWARE') { Copy-Item -LiteralPath (Join-Path $mount "Windows\System32\config\$name") -Destination $copy -Force }
        & reg.exe load "HKLM\$($hives[0])" (Join-Path $copy 'SYSTEM') | Out-Null
        & reg.exe load "HKLM\$($hives[1])" (Join-Path $copy 'SOFTWARE') | Out-Null
        try {
            $result.Services = @(Get-ChildItem "Registry::HKEY_LOCAL_MACHINE\$($hives[0])\ControlSet001\Services" | ForEach-Object { '{0}={1}' -f $_.PSChildName, $_.GetValue('Start') })
            $result.Build = Get-ItemProperty "Registry::HKEY_LOCAL_MACHINE\$($hives[1])\NTLike\Build" -ErrorAction SilentlyContinue | Select-Object Id, Preset, Date, Version
        }
        finally {
            [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            foreach ($hive in $hives) { & reg.exe unload "HKLM\$hive" | Out-Null }
            Remove-Item -LiteralPath $copy -Recurse -Force -ErrorAction SilentlyContinue
        }
        $result.Packages = @(& $dism /English /Image:$mount /Get-Packages /Format:Table) + @(& $dism /English /Image:$mount /Get-ProvisionedAppxPackages) + @(& $dism /English /Image:$mount /Get-Features /Format:Table) + @(& $dism /English /Image:$mount /Get-Capabilities /Format:Table) |
            Where-Object { $_ -match '\||PackageName' }
        $result
    }
    finally { & $dism /English /Unmount-Image /MountDir:$mount /Discard | Out-Null }
}

function Compare-Lists([string] $Name, $Expected, $Actual) {
    $differences = @(Compare-Object @($Expected) @($Actual))
    Add-Check $Name $(if ($differences.Count -eq 0) { 'OK' } else { 'ECHEC' }) $(if ($differences.Count) { "$($differences.Count) différence(s) : " + (($differences | Select-Object -First 8 | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) -join ' ; ') } else { "$(@($Expected).Count) lignes" })
}

Write-Section 'Image de départ'
if ($Image -match '^https://') {
    $local = Join-Path $WorkDirectory 'source.iso'
    Save-Download $Image $local
    $Image = $local
}
[IO.File]::WriteAllText($preset, (@{
    schemaVersion = 1; name = 'Reprise'
    components = @{ removeAppx = @('Microsoft.BingNews*', 'Microsoft.BingWeather*', 'Microsoft.GetHelp*', 'Microsoft.WindowsFeedbackHub*', 'Microsoft.MicrosoftSolitaireCollection*'); removeCapabilities = @('Media.WindowsMediaPlayer*', 'Print.Fax.Scan*') }
    features = @{ enableFeatures = @('TelnetClient') }
    services = @{ changes = @(@{ name = 'SysMain'; startMode = 'disabled' }) }
    output = @{ rebuildImage = $true; removeOtherEditions = $true }
} | ConvertTo-Json -Depth 6), $utf8)

Write-Section 'Référence, sans coupure'
$reference = Join-Path $WorkDirectory 'reference'
$clock = [Diagnostics.Stopwatch]::StartNew()
$code = Invoke-Logged $Program (Get-BuildArguments $reference) -LogFile (Join-Path $ReportDirectory 'reprise-reference.txt') -Quiet
Add-Check 'Référence construite' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N1} min' -f $code, $clock.Elapsed.TotalMinutes)
$journal = Get-Journal $reference
foreach ($step in $journal.steps | Where-Object { $_.id -match ':inventory-' }) { Write-Host ('{0} : {1:N0} s' -f $step.title, $step.seconds) }
$inventory = ($journal.steps | Where-Object { $_.id -match ':inventory-' } | Measure-Object seconds -Sum).Sum
Add-Check 'Coût des inventaires' $(if ($inventory -gt 0) { 'OK' } else { 'ECHEC' }) ('{0:N0} s sur {1:N0} s, {2:P1}' -f $inventory, $journal.seconds, ($inventory / $journal.seconds))
foreach ($file in Get-ChildItem -Path (Join-Path $reference 'Constructions\*\rapport.*')) { Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory ('reprise-' + $file.Name)) -Force }

Write-Section 'Coupures'
$cut = Join-Path $WorkDirectory 'coupee'
$first = Stop-Build $cut 'premiere-coupure' { param($step, $children) $step.phase -eq 'removeComponents' }
if ($first) {
    Add-Check "Image restée montée" $(if ((Get-Mounts).Count) { 'OK' } else { 'ECHEC' }) ((Get-Mounts) -join ', ')
    $code = Invoke-Logged $Program (Get-BuildArguments $cut) -LogFile (Join-Path $ReportDirectory 'reprise-refus.txt')
    Confirm-Equal 'Nouvelle construction refusée' 2 $code
}
$second = Stop-Build $cut 'deuxieme-coupure' { param($step, $children) $step.phase -eq 'enableFeatures' -and @($children | Where-Object { $_.Name -match '^(dism|dismhost)' }).Count -gt 0 } @('--resume')
$code = Invoke-Logged $Program ((Get-BuildArguments $cut) + '--resume') -LogFile (Join-Path $ReportDirectory 'reprise-fin.txt')
Add-Check 'Reprise jusqu''au bout' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) "code $code"
$resumed = Get-Journal $cut
Confirm-Equal 'Reprises au journal' 2 @($resumed.resumed).Count
Confirm-Equal 'Images encore montées' 0 (Get-Mounts).Count

Write-Section 'Comparaison'
$a = Get-Files (@($journal.outputs | Where-Object { $_.path -match 'install\.(wim|esd)$' })[0].path)
$b = Get-Files (@($resumed.outputs | Where-Object { $_.path -match 'install\.(wim|esd)$' })[0].path)
Compare-Lists 'Mêmes fichiers' ($a.Files.Keys | Sort-Object) ($b.Files.Keys | Sort-Object)
Compare-Lists 'Mêmes tailles' ($a.Files.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" } | Sort-Object) ($b.Files.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" } | Sort-Object)
Compare-Lists 'Mêmes services' $a.Services $b.Services
Compare-Lists 'Mêmes paquets, applications, capacités et fonctionnalités' $a.Packages $b.Packages
Confirm-Equal 'Identité dans l''image' $resumed.id $b.Build.Id
$code = Invoke-Logged $Program @('report', 'compare', (Join-Path $reference 'Constructions\*\rapport.json' | Get-Item).FullName, (Join-Path $cut 'Constructions\*\rapport.json' | Get-Item).FullName) -LogFile (Join-Path $ReportDirectory 'reprise-comparaison.txt')
Confirm-Equal 'ntlike report compare' 0 $code

Write-Section 'Abandon'
$abandoned = Join-Path $WorkDirectory 'abandonnee'
$third = Stop-Build $abandoned 'troisieme-coupure' { param($step, $children) $step.phase -in 'registry', 'enableFeatures' }
$code = Invoke-Logged $Program @('image', 'cleanup', '--workspace', $abandoned) -LogFile (Join-Path $ReportDirectory 'reprise-abandon.txt')
Confirm-Equal 'ntlike image cleanup' 0 $code
Confirm-Equal 'Images montées après l''abandon' 0 (Get-Mounts).Count
Confirm-Equal 'Ruches chargées après l''abandon' 0 (Get-Hives).Count
Confirm-Equal 'État au journal' 'abandoned' (Get-Journal $abandoned).state

exit (Save-Checks $ReportDirectory 'reprise')
