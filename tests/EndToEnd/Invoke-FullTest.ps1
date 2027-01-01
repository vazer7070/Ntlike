<#
.SYNOPSIS
  Essai complet de NTLike sur une image Windows réelle : préparation, construction, contrôle de l'image, installation.
.DESCRIPTION
  -Variant extreme retire tous les ensembles du catalogue, toutes les applications et réduit le magasin de composants.
  -Variant leger modifie peu l'image, sans la contrôler : seules l'installation et la première session sont vérifiées.
  -ExportedScript construit l'image avec le script exporté (Windows PowerShell 5.1) au lieu de NTLike.
  -Launch change ce qui lance la phase système : afterOobe se passe de SetupComplete.cmd, comme un poste avec une clé OEM.
  -PowerCut éteint la machine installée pendant une étape de cette phase, puis la rallume : l'étape doit être refaite, elle seule.
  -Naming demande fait demander le nom pendant l'installation : l'essai le tape au clavier de la machine virtuelle.
  -DownloadWithProgram télécharge l'adresse de -Image avec NTLike (« ntlike download url ») au lieu de curl.
  Les parties sont indépendantes : l'échec de l'une n'empêche pas les suivantes, sauf si elles en ont besoin.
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
    # Sans disque virtuel, kit réseau ni snapins, et sans recompresser l'image : l'ISO est construite, contrôlée et installée.
    [switch] $Quick,
    [ValidateSet('', 'automatic', 'setupComplete', 'afterOobe', 'beforeOobe', 'firstLogon')] [string] $Launch = '',
    [switch] $PowerCut,
    [ValidateSet('modele', 'demande')] [string] $Naming = 'modele',
    [string] $WorkDirectory = 'D:\ntlike',
    [switch] $Wds,
    [switch] $Install,
    [switch] $Domain,
    [int] $InstallTimeoutMinutes = 60
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$inputs = Join-Path $WorkDirectory 'essai'
$workspace = Join-Path $WorkDirectory 'espace'
$ReportDirectory = Join-Path $WorkDirectory 'rapport'
$preset = Join-Path $inputs 'essai-complet.ntlike.json'
$original = Join-Path $WorkDirectory 'preset-prepare.json'
$downloaded = Join-Path $WorkDirectory 'source.iso'
$iso = Join-Path $workspace 'Output\essai.iso'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
$script:Failures = 0
$script:Prepared = $script:HasImage = $script:Valid = $false
$script:FromInternet = $Image -match '^https://'

if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
if ($Domain -and -not $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE) { $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE = 'Jonction-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
foreach ($secret in $env:NTLIKE_ESSAI_MOTDEPASSE, $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE) {
    if ($env:GITHUB_ACTIONS -and $secret) { Write-Host "::add-mask::$secret" }
}

# Contrôle d'un code de sortie ; rend vrai s'il est nul.
function Confirm-Code([string] $Name, $Code, [string] $Detail) {
    Add-Check $Name $(if ("$Code" -eq '0') { 'OK' } else { 'ECHEC' }) ("code $Code$(if ($Detail) { ", $Detail" })")
    "$Code" -eq '0'
}

# Lance un script de l'essai, qui enregistre ses propres contrôles.
function Invoke-Script([string] $Name, [hashtable] $Parameters) {
    & (Join-Path $PSScriptRoot $Name) @Parameters
    $script:Failures += $LASTEXITCODE
}

# Preset de New-TestInputs.ps1, réglé d'après les options de cet essai.
function Set-TestPreset([bool] $Joined) {
    $content = [IO.File]::ReadAllText($original) | ConvertFrom-Json
    if (-not $Wds) { $content.deployment.wds.runImport = $false }
    if ($Launch) { $content.postSetup | Add-Member -NotePropertyName launch -NotePropertyValue $Launch -Force }
    if ($PowerCut) {
        # La coupure prend la place du redémarrage demandé après « Démarrage 2 » : pas plus d'interruptions que sans elle.
        ($content.postSetup.software | Where-Object name -eq 'Étape coupée').enabled = $true
        ($content.postSetup.software | Where-Object name -eq 'Démarrage 2').restartAfter = 'atEnd'
    }
    if ($Naming -eq 'demande') {
        $content.unattend.computerNameMode = 'prompt'
        # Lue par Hyper-V : cette commande suit la question, qui a donc eu sa réponse.
        $content.unattend.specializeCommands += [pscustomobject]@{ commandLine = 'reg.exe add "HKLM\SOFTWARE\Microsoft\Virtual Machine\Guest" /v NTLikeNom /t REG_SZ /d saisi /f'; order = 2; description = 'Fin de la question du nom' }
    }
    if ($Quick) {
        $content.output.rebuildImage = $false
        $content.output.virtualDisk.enabled = $false
        $content.deployment.network.enabled = $false
        $content.deployment.fog.generateSnapins = $false
    }
    if ($Joined) {
        # Windows ajoute lui-même « Domain Admins » en joignant le domaine : l'étape doit l'accepter.
        $content.domain = [pscustomobject]@{
            mode = 'postSetup'; domain = $script:DomainName; organizationalUnit = 'OU=Postes,DC=essai,DC=ntlike,DC=test'
            username = 'jonction'; password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE_DOMAINE' }; localAdministrators = @('ESSAI\Support', 'ESSAI\Domain Admins')
        }
    }
    [IO.File]::WriteAllText($preset, ($content | ConvertTo-Json -Depth 20), $script:Utf8)
}

# D'abord ce qui prend quelques secondes : une image se télécharge et se construit pour rien si l'un de ces points manque.
Invoke-Part 'Programme, preset et machine' {
    if (-not (Confirm-Code 'ntlike version' (Invoke-Logged $Program @('version')))) { throw 'ntlike ne démarre pas.' }
    [void](Confirm-Code 'ntlike tools' (Invoke-Logged $Program @('tools')))
    & (Join-Path $PSScriptRoot 'New-TestInputs.ps1') -Directory $inputs -Variant $Variant
    Copy-Item -LiteralPath $preset -Destination $original -Force
    Set-TestPreset $Domain
    if (-not (Confirm-Code "ntlike validate, sans l'image" (Invoke-Logged $Program @('validate', $preset)))) { throw 'Preset refusé.' }
    if ($Install) { Write-Host ('Hyper-V : {0:N0} Mo de mémoire' -f ((Get-VMHost).MemoryCapacity / 1MB)) }
    $script:Prepared = $true
}

Invoke-Part 'Image de départ et serveurs' {
    $download = $null
    if ($script:FromInternet -and $DownloadWithProgram) {
        $code = Invoke-Logged $Program @('download', 'url', $Image, '--output', $downloaded, '--yes') -LogFile (Join-Path $ReportDirectory 'telechargement.txt')
        [void](Confirm-Code 'ntlike download url' $(if ($code -eq 0 -and -not (Test-Path -LiteralPath $downloaded)) { 'nul, sans fichier' } else { $code }))
    }
    elseif ($script:FromInternet -and $Domain) {
        # Pendant que le contrôleur de domaine se prépare.
        $download = Start-Job { param([string] $Common, [string] $Url, [string] $Path) . $Common; Save-Download $Url $Path } -ArgumentList (Join-Path $PSScriptRoot 'Common.ps1'), $Image, $downloaded
    }
    if ($Wds) { & (Join-Path $PSScriptRoot 'Test-Wds.ps1') -Install }
    if ($Domain) {
        try { & (Join-Path $PSScriptRoot 'domain\Start-DomainController.ps1') -WorkDirectory (Join-Path $WorkDirectory 'domaine') }
        catch {
            Add-Check "Contrôleur de domaine d'essai" 'ECHEC' $_.Exception.Message
            Write-Host 'Le poste restera dans un groupe de travail.'
            Set-TestPreset $false
        }
    }
    if ($download) { try { Receive-Job $download -Wait -AutoRemoveJob } catch { Write-Host "Téléchargement en arrière-plan : $($_.Exception.Message)" } }
    if ($script:FromInternet) {
        if (-not (Test-Path -LiteralPath $downloaded)) { Save-Download $Image $downloaded }
        $script:Image = $downloaded
    }
    Write-Host ('{0} : {1:N2} Go' -f $Image, ((Get-Item -LiteralPath $Image).Length / 1GB))
    $script:HasImage = $true
} $script:Prepared

$common = @($preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace)
$exported = Join-Path $ReportDirectory 'construction.ps1'
$clear = Join-Path $WorkDirectory 'secrets'
Invoke-Part 'Commandes de lecture' {
    [void](Confirm-Code 'ntlike info' (Invoke-Logged $Program @('info', $Image)))
    # Le même fichier sous un nom à crochets, apostrophe et accents, que PowerShell pourrait prendre pour un motif.
    $named = Join-Path $WorkDirectory "image [1] d'été.iso"
    $link = Invoke-Logged "$env:SystemRoot\System32\fsutil.exe" @('hardlink', 'create', $named, $Image) -Quiet
    if ($link -eq 0) { [void](Confirm-Code "ISO nommée « $(Split-Path -Leaf $named) »" (Invoke-Logged $Program @('info', $named) -Quiet)) }
    else { Add-Check "ISO nommée « $(Split-Path -Leaf $named) »" 'IGNORE' "pas de lien vers l'image, sur un autre disque" }
    Remove-Item -LiteralPath $named -Force -ErrorAction SilentlyContinue
    $valid = Confirm-Code 'ntlike validate' (Invoke-Logged $Program (@('validate') + $common))
    $plan = Join-Path $ReportDirectory 'plan.txt'
    $planned = Confirm-Code 'ntlike plan' (Invoke-Logged $Program (@('plan') + $common + '--commands') -LogFile $plan -Quiet)
    if (-not $planned) { Get-Content -LiteralPath $plan -Tail 60 -Encoding UTF8 | Write-Host }
    # Le script exporté ne contient pas les mots de passe : il les lit dans un dossier, supprimé après la construction.
    $written = Confirm-Code 'ntlike export-script' (Invoke-Logged $Program (@('export-script') + $common + @('--output', $exported) + @(if ($ExportedScript) { '--sensitive-dir', $clear })))
    $script:Valid = $valid -and $planned -and ($written -or -not $ExportedScript)
} $script:HasImage

Invoke-Part 'Construction' {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $console = Join-Path $ReportDirectory 'construction-console.txt'
    if ($ExportedScript) {
        try { $code = Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $exported, '-SensitiveContentDirectory', $clear, '-NtlikePath', $Program) -LogFile $console }
        finally { Remove-Item -LiteralPath $clear -Recurse -Force -ErrorAction SilentlyContinue }
        # Code 2 : terminé avec des étapes en échec. Celle que le preset tolère en fait partie ; toute autre est un échec.
        $wrong = @(Get-Content -LiteralPath (Join-Path $workspace 'Logs\ntlike-script.log') -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_ -match '\d+\. \[en échec\] ' -and $_ -notlike '*Échec toléré*' })
        $wrong | Write-Host
        if ($code -eq 2 -and -not $wrong) { $code = 0 }
    }
    else { $code = Invoke-Logged $Program (@('build') + $common + @('--yes', '--verbose', '--log', (Join-Path $ReportDirectory 'construction.log'))) -LogFile $console }
    $built = Confirm-Code $(if ($ExportedScript) { 'Construction par le script exporté' } else { 'ntlike build' }) $code ('{0:N0} min' -f $clock.Elapsed.TotalMinutes)
    Get-ChildItem -LiteralPath (Join-Path $workspace 'Output') -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { '{0,14:N0}  {1}' -f $_.Length, $_.FullName } | Write-Host
    Show-Build $workspace (-not $built)
    if (-not (Test-Path -LiteralPath $iso)) { Add-Check 'ISO construite' 'ECHEC' "absente : $iso"; return }
    # L'image de départ et le contenu de l'ISO ne servent plus : leur place va au contrôle de l'image et au disque de la machine.
    Clear-Work (@(if ($script:FromInternet) { $downloaded }) + (Join-Path $workspace 'Media'))
} $script:Valid

$built = Test-Path -LiteralPath $iso
if ($Variant -ne 'leger') {
    Invoke-Part "Contrôle de l'image" { Invoke-Script 'Test-Image.ps1' @{ Iso = $iso; Preset = $preset; ReportDirectory = $ReportDirectory; WorkDirectory = (Join-Path $WorkDirectory 'controle') } } $built
}
if ($Wds) { Invoke-Part 'Contrôle de WDS' { Invoke-Script 'Test-Wds.ps1' @{ Check = $true; Preset = $preset; Iso = $iso; Scripts = (Join-Path $workspace 'Output\WDS'); WorkDirectory = (Join-Path $WorkDirectory 'wds'); ReportDirectory = $ReportDirectory } } $built }
if ($Install) {
    $snapins = Join-Path $workspace 'Output\FOG\Snapins'
    if (Test-Path -LiteralPath $snapins) { Invoke-Part 'Snapins' { Invoke-Script 'Test-Snapins.ps1' @{ Directory = $snapins; ReportDirectory = $ReportDirectory } } }
    $machine = @{ Preset = $preset; ReportDirectory = $ReportDirectory; WorkDirectory = (Join-Path $WorkDirectory 'machine'); TimeoutMinutes = $InstallTimeoutMinutes; MemoryMegabytes = $(if ($Domain) { 3584 } else { 4096 }); AskedName = $(if ($Naming -eq 'demande') { 'POSTECHOISI' } else { '' }) }
    Invoke-Part "Installation de l'ISO" { Invoke-Script 'Test-Installation.ps1' ($machine + @{ Iso = $iso; LateNetwork = $true; PowerCut = $PowerCut }) } $built
    $virtualDisk = Join-Path $workspace 'Output\essai.vhdx'
    if (Test-Path -LiteralPath $virtualDisk) { Invoke-Part 'Démarrage du disque virtuel' { Invoke-Script 'Test-Installation.ps1' ($machine + @{ VirtualDisk = $virtualDisk; WithoutNetwork = $true }) } }
}

$script:Failures += Save-Checks $ReportDirectory 'commandes'
Write-Section 'Bilan'
$all = foreach ($file in Get-ChildItem -LiteralPath $ReportDirectory -Filter '*.controles.json') {
    $part = $file.Name -replace '\.controles\.json$', ''
    foreach ($check in ([IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json)) { [pscustomobject]@{ Partie = $part; Etat = $check.Etat; Nom = $check.Nom; Detail = $check.Detail } }
}
$all | Group-Object Partie, Etat | ForEach-Object { '{0,5}  {1}' -f $_.Count, $_.Name } | Write-Host
foreach ($check in $all | Where-Object Etat -eq 'ECHEC') { Write-Host ('  - {0} : {1} : {2}' -f $check.Partie, $check.Nom, $check.Detail) }
if ($env:GITHUB_STEP_SUMMARY) {
    $lines = @("## Essai complet de NTLike", '', '| Partie | Réussis | Échecs | Ignorés |', '|---|---|---|---|')
    foreach ($group in $all | Group-Object Partie) {
        $lines += '| {0} | {1} | {2} | {3} |' -f $group.Name, @($group.Group | Where-Object Etat -eq 'OK').Count, @($group.Group | Where-Object Etat -eq 'ECHEC').Count, @($group.Group | Where-Object Etat -eq 'IGNORE').Count
    }
    $lines += ''
    foreach ($check in $all | Where-Object Etat -eq 'ECHEC') { $lines += '- **{0}** — {1} : {2}' -f $check.Partie, $check.Nom, ("$($check.Detail)" -replace '\r?\n', ' ') }
    [IO.File]::AppendAllLines($env:GITHUB_STEP_SUMMARY, [string[]]$lines)
}
exit [Math]::Min(1, $script:Failures)
