<#
.SYNOPSIS
  Essai complet de NTLike sur une image Windows réelle : préparation, construction, contrôle de l'image, installation.
.DESCRIPTION
  -Variant extreme retire tous les ensembles du catalogue, toutes les applications et réduit le magasin de composants.
  -Variant leger modifie peu l'image, sans la contrôler : seules l'installation et la première session sont vérifiées.
  -ExportedScript construit l'image avec le script exporté (Windows PowerShell 5.1) au lieu de NTLike.
  -Launch change ce qui lance la phase système : afterOobe se passe de SetupComplete.cmd, comme un poste avec une clé OEM.
  -PowerCut éteint la machine installée au milieu de cette phase, puis la rallume.
  -DownloadWithProgram télécharge l'adresse de -Image avec NTLike (« ntlike download url ») au lieu de curl.
  À lancer en administrateur sur une machine d'essai (Windows 11 ou Windows Server 2022 et ultérieur, 60 Go libres, Hyper-V pour -Install).
  Rien n'est modifié en dehors du dossier de travail, sauf avec -Wds (rôle WDS) et -Install (Hyper-V, DHCP, NAT) : réservez ces
  options à une machine jetable. -Domain ajoute un contrôleur de domaine d'essai (Samba, dans une machine virtuelle) que le poste
  installé doit rejoindre.
.EXAMPLE
  .\Invoke-FullTest.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\ntlike -Install
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [switch] $DownloadWithProgram,
    [int] $Index = 1,
    [ValidateSet('complet', 'extreme', 'leger')] [string] $Variant = 'complet',
    [switch] $ExportedScript,
    # Sans disque virtuel, kit réseau ni snapins : l'ISO est construite, contrôlée et installée.
    [switch] $Quick,
    [ValidateSet('', 'automatic', 'setupComplete', 'afterOobe', 'beforeOobe', 'firstLogon')] [string] $Launch = '',
    [switch] $PowerCut,
    [string] $WorkDirectory = 'D:\ntlike',
    [switch] $Wds,
    [switch] $Install,
    [switch] $Domain,
    [int] $InstallTimeoutMinutes = 60
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$inputs = Join-Path $WorkDirectory 'essai'
$workspace = Join-Path $WorkDirectory 'espace'
$report = Join-Path $WorkDirectory 'rapport'
$preset = Join-Path $inputs 'essai-complet.ntlike.json'
$iso = Join-Path $workspace 'Output\essai.iso'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $report | Out-Null
$failures = 0

if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
if ($Domain -and -not $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE) { $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE = 'Jonction-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
foreach ($secret in $env:NTLIKE_ESSAI_MOTDEPASSE, $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE) {
    if ($env:GITHUB_ACTIONS -and $secret) { Write-Host "::add-mask::$secret" }
}

Write-Section 'Image de départ'
if ($Image -match '^https://') {
    $local = Join-Path $WorkDirectory 'source.iso'
    if ($DownloadWithProgram) {
        $code = Invoke-Logged $Program @('download', 'url', $Image, '--output', $local, '--yes') -LogFile (Join-Path $report 'telechargement.txt')
        Add-Check 'ntlike download url' $(if ($code -eq 0 -and (Test-Path -LiteralPath $local)) { 'OK' } else { 'ECHEC' }) "code $code"
    }
    if (-not (Test-Path -LiteralPath $local)) { Save-Download $Image $local }
    $Image = $local
}
'{0} : {1:N2} Go' -f $Image, ((Get-Item -LiteralPath $Image).Length / 1GB) | Write-Host

& (Join-Path $PSScriptRoot 'New-TestInputs.ps1') -Directory $inputs -Variant $Variant
if ($Wds) { & (Join-Path $PSScriptRoot 'Test-Wds.ps1') -Install }
if ($Domain) {
    try { & (Join-Path $PSScriptRoot 'domain\Start-DomainController.ps1') -WorkDirectory (Join-Path $WorkDirectory 'domaine') }
    catch { Add-Check "Contrôleur de domaine d'essai" 'ECHEC' $_.Exception.Message }
}
if ($Domain -or $Quick -or $Launch -or -not $Wds) {
    $content = [IO.File]::ReadAllText($preset) | ConvertFrom-Json
    if (-not $Wds) { $content.deployment.wds.runImport = $false }
    if ($Launch) { $content.postSetup | Add-Member -NotePropertyName launch -NotePropertyValue $Launch -Force }
    if ($Quick) {
        $content.output.virtualDisk.enabled = $false
        $content.deployment.network.enabled = $false
        $content.deployment.fog.generateSnapins = $false
    }
    if ($Domain) {
        $content.domain = [pscustomobject]@{
            mode = 'postSetup'; domain = $script:DomainName; organizationalUnit = 'OU=Postes,DC=essai,DC=ntlike,DC=test'
            username = 'jonction'; password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE_DOMAINE' }; localAdministrators = @('ESSAI\Support')
        }
    }
    [IO.File]::WriteAllText($preset, ($content | ConvertTo-Json -Depth 20), (New-Object System.Text.UTF8Encoding $false))
}

Write-Section 'Commandes de lecture'
foreach ($command in @('version'), @('tools'), @('info', $Image)) {
    $code = Invoke-Logged $Program $command
    if ($code -eq 0) { Add-Check "ntlike $($command[0])" 'OK' } else { Add-Check "ntlike $($command[0])" 'ECHEC' "code $code" }
}
# Le même fichier sous un nom à crochets, apostrophe et accents, que PowerShell pourrait prendre pour un motif.
$named = Join-Path $WorkDirectory "image [1] d'été.iso"
& "$env:SystemRoot\System32\fsutil.exe" hardlink create $named $Image | Out-Null
$code = Invoke-Logged $Program @('info', $named)
Add-Check "ISO nommée « $(Split-Path -Leaf $named) »" $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) "code $code"
Remove-Item -LiteralPath $named -Force -ErrorAction SilentlyContinue
$common = @($preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace)
$code = Invoke-Logged $Program (@('validate') + $common)
Add-Check 'ntlike validate' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) "code $code"
$code = Invoke-Logged $Program (@('plan') + $common + '--commands') -LogFile (Join-Path $report 'plan.txt') -Quiet
Add-Check 'ntlike plan' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) "code $code"
$exported = Join-Path $report 'construction.ps1'
$code = Invoke-Logged $Program (@('export-script') + $common + @('--output', $exported))
Add-Check 'ntlike export-script' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) "code $code"

Write-Section 'Construction'
$clock = [Diagnostics.Stopwatch]::StartNew()
if ($ExportedScript) {
    $code = Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $exported) -LogFile (Join-Path $report 'construction-console.txt')
}
else { $code = Invoke-Logged $Program (@('build') + $common + @('--yes', '--verbose', '--log', (Join-Path $report 'construction.log'))) -LogFile (Join-Path $report 'construction-console.txt') }
Add-Check $(if ($ExportedScript) { 'Construction par le script exporté' } else { 'ntlike build' }) $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
Get-ChildItem -LiteralPath (Join-Path $workspace 'Output') -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { '{0,14:N0}  {1}' -f $_.Length, $_.FullName } | Write-Host
$failures += Save-Checks $report 'commandes'

if (Test-Path -LiteralPath $iso) {
    $arguments = @{ Iso = $iso; Preset = $preset; ReportDirectory = $report }
    if ($Variant -ne 'leger') {
        & (Join-Path $PSScriptRoot 'Test-Image.ps1') @arguments -WorkDirectory (Join-Path $WorkDirectory 'controle')
        $failures += $LASTEXITCODE
    }
    if ($Wds) {
        & (Join-Path $PSScriptRoot 'Test-Wds.ps1') -Check -Preset $preset -ReportDirectory $report
        $failures += $LASTEXITCODE
    }
    if ($Install) {
        $snapins = Join-Path $workspace 'Output\FOG\Snapins'
        if (Test-Path -LiteralPath $snapins) {
            & (Join-Path $PSScriptRoot 'Test-Snapins.ps1') -Directory $snapins -ReportDirectory $report
            $failures += $LASTEXITCODE
        }
        $machine = @{ Preset = $preset; ReportDirectory = $report; WorkDirectory = (Join-Path $WorkDirectory 'machine'); TimeoutMinutes = $InstallTimeoutMinutes; MemoryMegabytes = $(if ($Domain) { 3584 } else { 4096 }) }
        & (Join-Path $PSScriptRoot 'Test-Installation.ps1') @machine -Iso $iso -LateNetwork -PowerCut:$PowerCut
        $failures += $LASTEXITCODE
        $virtualDisk = Join-Path $workspace 'Output\essai.vhdx'
        if (Test-Path -LiteralPath $virtualDisk) {
            & (Join-Path $PSScriptRoot 'Test-Installation.ps1') @machine -VirtualDisk $virtualDisk -WithoutNetwork
            $failures += $LASTEXITCODE
        }
    }
}
else { Write-Host "Pas d'ISO à contrôler : $iso"; $failures++ }

Write-Section 'Bilan'
$all = foreach ($file in Get-ChildItem -LiteralPath $report -Filter '*.controles.json') {
    $part = $file.Name -replace '\.controles\.json$', ''
    foreach ($check in ([IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json)) { [pscustomobject]@{ Partie = $part; Etat = $check.Etat; Nom = $check.Nom; Detail = $check.Detail } }
}
$all | Group-Object Partie, Etat | ForEach-Object { '{0,5}  {1}' -f $_.Count, $_.Name } | Write-Host
if ($env:GITHUB_STEP_SUMMARY) {
    $lines = @("## Essai complet de NTLike", '', '| Partie | Réussis | Échecs | Ignorés |', '|---|---|---|---|')
    foreach ($group in $all | Group-Object Partie) {
        $lines += '| {0} | {1} | {2} | {3} |' -f $group.Name, @($group.Group | Where-Object Etat -eq 'OK').Count, @($group.Group | Where-Object Etat -eq 'ECHEC').Count, @($group.Group | Where-Object Etat -eq 'IGNORE').Count
    }
    $lines += ''
    foreach ($check in $all | Where-Object Etat -eq 'ECHEC') { $lines += '- **{0}** — {1} : {2}' -f $check.Partie, $check.Nom, ("$($check.Detail)" -replace '\r?\n', ' ') }
    [IO.File]::AppendAllLines($env:GITHUB_STEP_SUMMARY, [string[]]$lines)
}
exit [Math]::Min(1, $failures)
