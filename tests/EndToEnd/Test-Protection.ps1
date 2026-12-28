<#
.SYNOPSIS
  Essaie sur une vraie image les fonctions protégées, les liens entre composants et le second retrait : une ligne par contrôle.
.DESCRIPTION
  1. Monte l'image, compare les liens lus par NTLike avec le registre et les manifestes, puis supprime le spouleur à la main :
     « ntlike image verify » doit le dire. Rien n'est enregistré.
  2. Construit une image dont le preset retire l'impression tout en la protégeant, avec .NET 3.5, une mise à jour cumulative et une capacité
     s'il y en a sur cette machine, puis relit le résultat avec DISM et le registre.
  Une demi-heure sans mise à jour, une heure avec. Console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows ; celle que l'essai complet a allégée convient.
.PARAMETER Updates
  Dossier de mises à jour (.msu, .cab). Absent ou vide : contrôle ignoré.
.PARAMETER Capabilities
  Dossier de capacités (support « Languages and Optional Features »). Absent ou vide : contrôle ignoré.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\protection',
    [string] $ReportDirectory,
    [string] $Updates = (Join-Path $WorkDirectory 'mises-a-jour'),
    [string] $Capabilities = (Join-Path $WorkDirectory 'capacites'),
    [string] $CapabilityName = 'RIP.Listener~~~~0.0.1.0',
    [switch] $ExportedScript
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$utf8 = New-Object System.Text.UTF8Encoding $false
$workspace = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$scratch = Join-Path $WorkDirectory 'temporaire'
$preset = Join-Path $WorkDirectory 'protection.ntlike.json'
$wim = Join-Path $scratch 'install.wim'
New-Item -ItemType Directory -Force -Path $mount, $scratch, $ReportDirectory | Out-Null
$console = Join-Path $ReportDirectory 'protection-construction.txt'
$script:mounted = $false

# Lance ntlike et rend son code, sa sortie et ses messages, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $scratch 'erreurs.txt'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    [pscustomobject]@{
        Code = $code; Text = $lines -join [Environment]::NewLine; Seconds = $clock.Elapsed.TotalSeconds
        Errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim()
    }
}

function Get-Dependencies([string] $Name, [string[]] $Options = @()) {
    $answer = Invoke-Program (@('image', 'dependencies', $mount, $Name, '--json') + $Options)
    if ($answer.Code -ne 0) { throw "code $($answer.Code) : $($answer.Errors)" }
    # Une variable : Windows PowerShell 5.1 rend sinon le tableau JSON d'un seul bloc.
    $items = $answer.Text | ConvertFrom-Json
    $items | ForEach-Object { $_ }
}

# Éléments attendus que la réponse n'a pas ; $true s'il n'en manque aucun.
function Compare-Expected([string[]] $Expected, [string[]] $Actual) {
    if (-not $Expected) { return 'rien à comparer dans cette image' }
    $missing = @($Expected | Where-Object { $Actual -notcontains $_ })
    if ($missing.Count -eq 0) { return $true }
    'manque : ' + (($missing | Select-Object -First 15) -join ', ')
}

function Mount-Install([string] $File, [int] $ImageIndex, [switch] $ReadOnly) {
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $mount -ReadOnly:$ReadOnly | Out-Null
    $script:mounted = $true
}

function Dismount-Install {
    if (-not $script:mounted) { return }
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    Dismount-WindowsImage -Path $mount -Discard | Out-Null
    $script:mounted = $false
}

# Exécute un bloc avec une ruche de l'image chargée ; le bloc reçoit sa clé. Une copie, sauf pour écrire.
function Use-Hive([string] $Name, [scriptblock] $Action, [switch] $Write) {
    $file = Join-Path $mount "Windows\System32\config\$Name"
    if (-not $Write) {
        $copy = Join-Path $scratch ('{0}-{1}.hiv' -f $Name, [Guid]::NewGuid().ToString('N').Substring(0, 8))
        Copy-Item -LiteralPath $file -Destination $copy -Force
        (Get-Item -LiteralPath $copy -Force).Attributes = 'Normal'
        $file = $copy
    }
    $answer = & reg.exe load 'HKLM\ESSAI_PROTECTION' $file 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Chargement de la ruche $Name impossible : $answer" }
    try {
        $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('ESSAI_PROTECTION', [bool] $Write)
        try { & $Action $key } finally { $key.Close() }
    }
    finally {
        foreach ($attempt in 1..20) {
            [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            & reg.exe unload 'HKLM\ESSAI_PROTECTION' 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($LASTEXITCODE -ne 0) { throw "Ruche $Name encore chargée." }
    }
}

# Services et leurs dépendances directes, lus sans NTLike.
function Get-ServiceLinks {
    Use-Hive 'SYSTEM' {
        param($Root)
        $select = $Root.OpenSubKey('Select')
        $set = 'ControlSet{0:000}' -f $select.GetValue('Current')
        $select.Close()
        $services = $Root.OpenSubKey("$set\Services")
        foreach ($name in $services.GetSubKeyNames()) {
            $service = $services.OpenSubKey($name)
            if ($null -ne $service.GetValue('Type')) { [pscustomobject]@{ Name = $name; Needs = @($service.GetValue('DependOnService')) } }
            $service.Close()
        }
        $services.Close()
    }
}

# Applications de WindowsApps : identité, version, dossier et dépendances de leur manifeste.
function Get-AppManifests {
    foreach ($folder in [IO.Directory]::GetDirectories((Join-Path $mount 'Program Files\WindowsApps'))) {
        $file = Join-Path $folder 'AppxManifest.xml'
        if (-not (Test-Path -LiteralPath $file)) { continue }
        $document = New-Object System.Xml.XmlDocument
        $document.XmlResolver = $null
        $document.LoadXml([IO.File]::ReadAllText($file))
        $package = $document.DocumentElement
        $isResource = @($package.ChildNodes | Where-Object LocalName -eq 'Properties' | ForEach-Object { $_.ChildNodes } | Where-Object { $_.LocalName -eq 'ResourcePackage' -and $_.InnerText -eq 'true' }).Count -gt 0
        $identity = $package.ChildNodes | Where-Object LocalName -eq 'Identity'
        [pscustomobject]@{
            Folder = Split-Path -Leaf $folder; Name = $identity.GetAttribute('Name'); IsResource = $isResource
            Needs = @($package.ChildNodes | Where-Object LocalName -eq 'Dependencies' | ForEach-Object { $_.ChildNodes } | Where-Object LocalName -eq 'PackageDependency' | ForEach-Object { $_.GetAttribute('Name') })
        }
    }
}

# Applications inscrites pour tous les utilisateurs, dont le dossier est là.
function Get-RegisteredApps {
    Use-Hive 'SOFTWARE' {
        param($Root)
        $key = $Root.OpenSubKey('Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications')
        $names = @($key.GetSubKeyNames())
        $key.Close()
        $names | Where-Object { Test-Path -LiteralPath (Join-Path $mount "Program Files\WindowsApps\$_") }
    }
}

# Familles présentes en plusieurs versions pour la même architecture.
function Get-OldVersions {
    @([IO.Directory]::GetDirectories((Join-Path $mount 'Program Files\WindowsApps')) | ForEach-Object { Split-Path -Leaf $_ } |
        Where-Object { $_ -match '^([^_]+)_([0-9.]+)_([^_]*)_([^_]*)_([0-9a-z]{13})$' } | Group-Object { ($_ -split '_')[0, 2, 3, 4] -join '_' } | Where-Object Count -gt 1 | ForEach-Object Name)
}

function Get-StoreSize { @([IO.Directory]::GetDirectories((Join-Path $mount 'Windows\WinSxS'))).Count }

function Get-FirstPresent([string[]] $Candidates, [string[]] $Present) {
    $Candidates | Where-Object { $Present -contains $_ } | Select-Object -First 1
}

try {
    if (-not (Test-Path -LiteralPath $Image)) { throw "Image introuvable : $Image" }
    Write-Section 'Image'
    $disk = Mount-DiskImage -ImagePath $Image -PassThru
    try {
        $letter = ($disk | Get-Volume).DriveLetter
        $source = Get-ChildItem -LiteralPath "${letter}:\sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        if (-not $source) { throw "Pas d'install.wim ni d'install.esd dans $Image" }
        if (Test-Path -LiteralPath $wim) { Remove-Item -LiteralPath $wim -Force }
        Export-WindowsImage -SourceImagePath $source.FullName -SourceIndex $Index -DestinationImagePath $wim -CompressionType fast | Out-Null
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
    Mount-Install $wim 1
    $apps = @(Get-AppxProvisionedPackage -Path $mount | ForEach-Object DisplayName)
    $capabilities = @(Get-WindowsCapability -Path $mount | Where-Object State -eq 'Installed' | ForEach-Object Name)
    $features = @(Get-WindowsOptionalFeature -Path $mount | Where-Object State -eq 'Enabled' | ForEach-Object FeatureName)
    $packages = @(Get-WindowsPackage -Path $mount | Where-Object PackageState -eq 'Installed' | ForEach-Object PackageName)
    '{0} applications, {1} capacités, {2} fonctionnalités, {3} paquets' -f $apps.Count, $capabilities.Count, $features.Count, $packages.Count | Write-Host

    Write-Section 'Liens entre composants'
    $services = @(Get-ServiceLinks)
    foreach ($name in 'RpcSs', 'HTTP') {
        Confirm-That "Services qui dépendent de $name" {
            $found = Get-Dependencies $name
            $actual = @($found | Where-Object { $_.kind -eq 'service' -and $_.name -eq $name } | ForEach-Object { $_.requiredBy } | Where-Object kind -eq 'service' | ForEach-Object name)
            Compare-Expected @($services | Where-Object { $_.Needs -contains $name } | ForEach-Object Name) $actual
        } "$(@($services | Where-Object { $_.Needs -contains $name }).Count) dans le registre"
    }
    $manifests = @(Get-AppManifests)
    $framework = $manifests | ForEach-Object { $_.Needs } | Group-Object | Sort-Object Count -Descending | Select-Object -First 1 -ExpandProperty Name
    Confirm-That 'Applications qui ont besoin de la bibliothèque la plus demandée' {
        $actual = @(Get-Dependencies $framework | Where-Object kind -eq 'app' | ForEach-Object { $_.requiredBy } | ForEach-Object name)
        Compare-Expected @($manifests | Where-Object { $_.Needs -contains $framework -and -not $_.IsResource } | ForEach-Object Name | Select-Object -Unique) $actual
    } $framework
    $store = Join-Path $mount 'Windows\servicing\Packages'
    $tested = 0
    $wrong = @()
    foreach ($package in $packages) {
        if ($tested -ge 5) { break }
        $file = Join-Path $store "$package.mum"
        if (-not (Test-Path -LiteralPath $file)) { continue }
        $document = New-Object System.Xml.XmlDocument
        $document.XmlResolver = $null
        $document.LoadXml([IO.File]::ReadAllText($file))
        $parents = @($document.SelectNodes("/*[local-name()='assembly']/*[local-name()='package']/*[local-name()='parent']/*[local-name()='assemblyIdentity']") | ForEach-Object { $_.GetAttribute('name') } | Select-Object -Unique |
            Where-Object { @([IO.Directory]::GetFiles($store, "$_~*.mum")).Count -gt 0 })
        if ($parents.Count -eq 0) { continue }
        $tested++
        $actual = @(Get-Dependencies $package | Where-Object name -eq $package | ForEach-Object { $_.dependsOn } | Where-Object kind -eq 'package' | ForEach-Object { ($_.name -split '~')[0] })
        $answer = Compare-Expected $parents $actual
        if ($answer -isnot [bool]) { $wrong += "$package : $answer" }
    }
    if ($tested -eq 0) { Add-Check 'Paquets parents' 'IGNORE' 'aucun paquet installé ne cite un parent présent' }
    else { Add-Check 'Paquets parents' $(if ($wrong.Count -eq 0) { 'OK' } else { 'ECHEC' }) $(if ($wrong.Count -eq 0) { "$tested paquets" } else { $wrong -join ' ; ' }) }
    $all = Invoke-Program @('image', 'dependencies', $mount, 'printing', '--all', '--json')
    [IO.File]::WriteAllText((Join-Path $ReportDirectory 'liens-impression.json'), $all.Text, $utf8)
    Confirm-That "Tous les manifestes de l'image sont lus" { if ($all.Code -eq 0 -and -not $all.Errors) { $true } else { "code $($all.Code) : $($all.Errors)" } } ('{0:N0} s pour toute l''image' -f $all.Seconds)

    Write-Section 'Contrôle des fonctions protégées'
    $content = [ordered]@{ schemaVersion = 1; name = 'Contrôle'; components = [ordered]@{ protect = @('printing', 'domain', 'network') } }
    $check = Join-Path $scratch 'controle.ntlike.json'
    [IO.File]::WriteAllText($check, ($content | ConvertTo-Json -Depth 5), $utf8)
    $verify = @('image', 'verify', $check, '--mounted', $mount, '--workspace', (Join-Path $WorkDirectory 'controle'))
    $before = Invoke-Program ($verify + '--before')
    Confirm-Equal "État de l'image gardé" 0 $before.Code
    $answer = Invoke-Program $verify
    Confirm-That "Rien ne manque à l'image intacte" { if ($answer.Code -eq 0 -and $answer.Text -match 'Impression : rien ne manque') { $true } else { "code $($answer.Code) : $($answer.Text) $($answer.Errors)" } } ('{0:N0} s' -f $answer.Seconds)
    Confirm-That "Tout a pu être contrôlé" { if ($answer.Errors -match 'non contrôlé') { $answer.Errors } else { $true } }
    if ($services.Name -contains 'Spooler') {
        $null = Invoke-Program ($verify + '--before')
        Use-Hive 'SYSTEM' -Write {
            param($Root)
            foreach ($set in @($Root.GetSubKeyNames() | Where-Object { $_ -match '^ControlSet\d+$' })) { $Root.DeleteSubKeyTree("$set\Services\Spooler", $false) }
        }
        $answer = Invoke-Program $verify
        Confirm-That 'Spouleur supprimé à la main : signalé' { if ($answer.Code -eq 10 -and "$($answer.Text) $($answer.Errors)" -match 'Impression : il manque [^\r\n]*Spooler') { $true } else { "code $($answer.Code) : $($answer.Text) $($answer.Errors)" } }
    }
    else { Add-Check 'Spouleur supprimé à la main : signalé' 'IGNORE' 'cette image n''a pas de spouleur' }
    $oldVersions = @(Get-OldVersions)
    $registered = @(Get-RegisteredApps)
    $storeBefore = Get-StoreSize
    Dismount-Install

    Write-Section 'Construction'
    $app = Get-FirstPresent @('Microsoft.WindowsCalculator', 'Microsoft.Paint', 'Microsoft.WindowsNotepad', 'Microsoft.ScreenSketch', 'Microsoft.WindowsCamera') $apps
    $capability = $capabilities | Where-Object { $_ -match '^(Microsoft\.Windows\.PowerShell\.ISE|Browser\.InternetExplorer|MathRecognizer|App\.StepsRecorder|OpenSSH\.Client)~' } | Select-Object -First 1
    $feature = Get-FirstPresent @('SmbDirect', 'WorkFolders-Client', 'MSRDC-Infrastructure', 'WindowsMediaPlayer') $features
    $service = Get-FirstPresent @('MapsBroker', 'Fax', 'PhoneSvc', 'lfsvc', 'SysMain') $services.Name
    $updateFiles = @(if (Test-Path -LiteralPath $Updates) { Get-ChildItem -LiteralPath $Updates -Recurse -File | Where-Object Extension -match '^\.(msu|cab)$' })
    $hasCapabilities = (Test-Path -LiteralPath $Capabilities) -and @(Get-ChildItem -LiteralPath $Capabilities -Recurse -File -Filter '*.cab').Count -gt 0
    $content = [ordered]@{
        schemaVersion = 1
        name = 'Essai des protections'
        components = [ordered]@{
            protect = @('printing', 'windows-update')
            removeBundles = @('printing')
            removeAppx = @($app | Where-Object { $_ })
            removeCapabilities = @($capability | Where-Object { $_ })
            disableFeatures = @(@('Printing-*', $feature) | Where-Object { $_ })
            trimComponentStore = $true
            cleanApps = $true
        }
        services = [ordered]@{ remove = @(@('Spooler', $service) | Where-Object { $_ }) }
        features = [ordered]@{ enableFeatures = @('NetFx3'); featureSource = '{media}\sources\sxs' }
        output = [ordered]@{ rebuildImage = $false; createIso = $false }
    }
    if ($updateFiles) { $content.updates = [ordered]@{ packages = @([ordered]@{ path = $Updates; recurse = $true }) } }
    if ($hasCapabilities) { $content.features.addCapabilities = @($CapabilityName); $content.features.capabilitySource = $Capabilities }
    [IO.File]::WriteAllText($preset, ($content | ConvertTo-Json -Depth 8), $utf8)
    Copy-Item -LiteralPath $preset -Destination $ReportDirectory -Force
    $common = @($preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace)
    Confirm-Equal 'ntlike validate' 0 (Invoke-Logged $Program (@('validate') + $common))
    $clock = [Diagnostics.Stopwatch]::StartNew()
    if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
    if ($ExportedScript) {
        $exported = Join-Path $ReportDirectory 'protection.ps1'
        Confirm-Equal 'ntlike export-script' 0 (Invoke-Logged $Program (@('export-script') + $common + @('--output', $exported)))
        $code = Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $exported) -LogFile $console
    }
    else { $code = Invoke-Logged $Program (@('build') + $common + @('--yes', '--verbose')) -LogFile $console }
    Add-Check 'Construction' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
    $log = [IO.File]::ReadAllText($console, $utf8)
    Confirm-That "Le journal dit ce qui est conservé pour l'impression" { $log -match "Conservé pour l'impression : [^\r\n]*Spooler" }
    $lines = @([regex]::Matches($log, "(Rien n'est revenu parmi les [^\r\n]*|Revenus ou restés après les ajouts, retirés : [^\r\n]*)") | ForEach-Object { $_.Value.Trim() } | Select-Object -Unique)
    Add-Check 'Second retrait après les ajouts' $(if ($lines) { 'OK' } else { 'ECHEC' }) ($lines -join ' ')

    Write-Section 'Image construite'
    $result = Get-ChildItem -LiteralPath (Join-Path $workspace 'Media\sources') -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
    if (-not $result) { throw "Pas d'image construite dans $workspace" }
    Mount-Install $result.FullName $Index -ReadOnly
    $after = @(Get-ServiceLinks | ForEach-Object Name)
    foreach ($name in 'Spooler', 'HTTP') { if ($services.Name -contains $name) { Confirm-That "Service $name conservé" { $after -contains $name } } }
    if ($service) { Confirm-That "Service $service retiré" { $after -notcontains $service } }
    $left = @(Get-WindowsOptionalFeature -Path $mount | Where-Object State -eq 'Enabled' | ForEach-Object FeatureName)
    Confirm-That "Fonctionnalités d'impression conservées" { Compare-Expected @($features -like 'Printing-*') $left }
    if ($feature) { Confirm-That "Fonctionnalité $feature désactivée" { $left -notcontains $feature } }
    Confirm-That '.NET 3.5 activé' { $left -contains 'NetFx3' }
    if ($app) { Confirm-That "Application $app retirée" { @(Get-AppxProvisionedPackage -Path $mount | Where-Object DisplayName -eq $app).Count -eq 0 } }
    $installed = @(Get-WindowsCapability -Path $mount | Where-Object State -eq 'Installed' | ForEach-Object Name)
    if ($capability) { Confirm-That "Capacité $capability retirée" { $installed -notcontains $capability } }
    if ($hasCapabilities) { Confirm-That "Capacité $CapabilityName ajoutée" { $installed -contains $CapabilityName } }
    else { Add-Check 'Capacité ajoutée' 'IGNORE' "aucun .cab dans $Capabilities" }
    if ($updateFiles) {
        $build = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $mount 'Windows\System32\ntoskrnl.exe')).FilePrivatePart
        $rollup = @(Get-WindowsPackage -Path $mount | Where-Object { $_.PackageState -match 'Install' -and $_.PackageName -like 'Package_for_RollupFix~*' } | ForEach-Object PackageName)
        Add-Check 'Mise à jour cumulative' $(if ($rollup) { 'OK' } else { 'ECHEC' }) "$($rollup -join ', ') ; noyau .$build"
    }
    else { Add-Check 'Mise à jour cumulative' 'IGNORE' "aucun .msu ni .cab dans $Updates" }
    $storeAfter = Get-StoreSize
    Confirm-That 'Magasin de composants conservé pour Windows Update' { $storeAfter -ge 0.9 * $storeBefore } "$storeBefore dossiers avant, $storeAfter après"
    $kept = @(Get-RegisteredApps)
    Confirm-That 'Applications inscrites encore là' { Compare-Expected @($registered | Where-Object { -not $app -or $_ -notlike "${app}_*" }) $kept } "$($kept.Count) applications"
    $versions = @(Get-OldVersions)
    Confirm-That 'Anciennes versions des applications' { if ($versions.Count -le $oldVersions.Count) { $true } else { $versions -join ', ' } } "$($oldVersions.Count) avant, $($versions.Count) après"
    $file = Join-Path $workspace "Logs\protections-$Index.json"
    Confirm-That 'Vérification des fonctions protégées' {
        $written = [IO.File]::ReadAllText($file, $utf8) | ConvertFrom-Json
        Copy-Item -LiteralPath $file -Destination $ReportDirectory -Force
        $bad = @($written.functions | Where-Object state -eq 'incomplete' | ForEach-Object { '{0} : {1}' -f $_.name, (@($_.missing | ForEach-Object name) -join ', ') })
        if ($bad.Count -eq 0 -and @($written.functions).Count -gt 0) { $true } else { "fonctions incomplètes : $($bad -join ' ; ')" }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    try { Dismount-Install } catch { Add-Check "Démontage de l'image" 'ECHEC' $_.Exception.Message }
    foreach ($item in @(Get-ChildItem -LiteralPath $scratch -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'protection'))
