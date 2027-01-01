<#
.SYNOPSIS
  Essaie le relevé du matériel, le choix des pilotes, leur export, leur signature et leur ajout à une image sur un vrai Windows : une ligne par contrôle.
.DESCRIPTION
  Du plus court au plus long ; une partie qui échoue n'empêche pas les suivantes.
  1. Relève le matériel de cet ordinateur avec ntlike.exe et avec le script exporté (Windows PowerShell 5.1), puis importe les listes de
     Get-PnpDevice, de pnputil et de msinfo32 : toutes doivent donner ce que Windows donne.
  2. Demande à NTLike quel pilote chaque périphérique recevrait, d'après une copie des ruches de ce Windows : celui que Windows a choisi, au même rang.
  3. Exporte les pilotes tiers de cet ordinateur ; compare leurs fichiers à ceux de DISM, et leurs signatures à celles que Windows lit.
  4. Avec -Image : compare les pilotes de boot.wim et de l'édition à DISM et au registre, puis construit dans l'édition montée avec les pilotes
     exportés, un pilote abîmé que DISM doit refuser, et un pilote à retirer. L'ISO n'est pas modifiée.
  Sur deux processeurs : 6 min, 25 avec -Image (estimation) et 20 Go libres. Console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows : chemin, ou adresse https téléchargée après les parties qui s'en passent. Absente : cet ordinateur seul.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\pilotes',
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Image.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$scratch = Join-Path $WorkDirectory 'temporaire'
$lists = Join-Path $WorkDirectory 'listes'
$live = Join-Path $WorkDirectory 'ce-windows'
$exported = Join-Path $WorkDirectory 'exportes'
$apart = Join-Path $WorkDirectory 'a-retirer'
$workspace = Join-Path $WorkDirectory 'espace'
$download = Join-Path $WorkDirectory 'image.iso'
$edition = Join-Path $WorkDirectory 'install.wim'
$list = Join-Path $lists 'poste.materiel.json'
$fleet = Join-Path $lists 'parc.materiel.json'
$pnputilText = Join-Path $lists 'pnputil.txt'
$damagedName = 'abime.inf'
$build = [Environment]::OSVersion.Version.Build

# Bus dont les périphériques attendent un pilote ; les autres portent des périphériques logiciels, des disques ou des files d'impression.
$hardwareBus = '^(PCI|USB|ACPI|VMBUS|HID|HDAUDIO)\\'

# Ce qu'une partie laisse aux suivantes.
$script:devices = @()
$script:entities = @()
$script:instances = @()
$script:signed = @{}
$script:thirdParty = @()
$script:published = @{}
$script:isExported = $false
$script:isBuilt = $false

function Read-Json([string] $File) { [IO.File]::ReadAllText($File, $utf8) | ConvertFrom-Json }

# Périphériques d'une liste de matériel.
function Read-Device([string] $File) { @((Read-Json $File).computers)[0].devices | Select-Object name, class, instanceId, problem, isPresent, hardwareIds, compatibleIds, driverInf }

function Join-Id($Hardware, $Compatible) { '{0} / {1}' -f (@($Hardware) -join '|'), (@($Compatible) -join '|') }

function Get-FirstId($Device) { @(@($Device.hardwareIds) + @($Device.compatibleIds) | Where-Object { $_ })[0] }

# Début d'un fichier d'un autre outil, puis son premier périphérique : seul le journal dira ce que ce Windows écrit.
function Show-Sample([string] $File) {
    $text = [IO.File]::ReadAllText($File)
    $places = @(0)
    $first = [regex]::Match($text, '(PCI|VMBUS|ACPI|USB)\\\S').Index
    if ($first -gt 1200) { $places += $first - 600 }
    Write-Host ('--- {0} : {1:N0} caractères' -f (Split-Path -Leaf $File), $text.Length)
    foreach ($place in $places) { Write-Host ($text.Substring($place, [Math]::Min(1500, $text.Length - $place)) + ' [...]') }
}

# Importe la liste d'un autre outil et la compare à Windows. $Kind : 'complete', 'instances' (identifiants déduits) ou 'partial' (quelques catégories).
function Compare-Import([string] $Tool, [string] $File, [string] $Kind) {
    Copy-Item -LiteralPath $File -Destination $ReportDirectory -Force
    Show-Sample $File
    $result = Join-Path $scratch ((Split-Path -Leaf $File) + '.materiel.json')
    $answer = Invoke-Program @('drivers', 'hardware', 'import', $File, '--output', $result, '--force')
    if ($answer.Code -ne 0) { throw "import : code $($answer.Code)" }
    $found = @{}
    foreach ($device in Read-Device $result) { $found["$($device.instanceId)"] = $device }
    $expected = @($script:entities | Where-Object PNPDeviceID -match $hardwareBus)
    if ($Kind -eq 'partial') {
        # msinfo32 ne nomme les périphériques que de certaines catégories : au moins le réseau, et ceux qui ont un problème.
        $adapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | ForEach-Object PnPDeviceID)
        $expected = @($expected | Where-Object { $_.ConfigManagerErrorCode -or $adapters -contains $_.PNPDeviceID })
    }
    $hasDriver = @($found.Values | Where-Object driverInf).Count -gt 0
    $wrong = @(foreach ($entity in $expected) {
        $mine = $found[$entity.PNPDeviceID]
        if (-not $mine) { "$($entity.PNPDeviceID) absent"; continue }
        if ($Kind -ne 'complete') { continue }
        $ids = Join-Id $entity.HardwareID $entity.CompatibleID
        $given = Join-Id $mine.hardwareIds $mine.compatibleIds
        $inf = $script:signed[$entity.PNPDeviceID]
        if ($given -ne $ids) { "$($entity.PNPDeviceID) : $given au lieu de $ids" }
        elseif ($hasDriver -and $inf -and $mine.driverInf -ne $inf) { "$($entity.PNPDeviceID) : pilote « $($mine.driverInf) » au lieu de « $inf »" }
    })
    $known = @($script:instances) + @($script:devices | ForEach-Object instanceId) + @($script:entities | ForEach-Object PNPDeviceID)
    $wrong += @($found.Keys | Where-Object { $_ -match $hardwareBus -and $known -notcontains $_ } | ForEach-Object { "$_ inconnu de Windows" })
    Confirm-None "Import : $Tool" $wrong "$($found.Count) périphériques, $($expected.Count) comparés$(if (-not $hasDriver) { ', sans pilote dans le fichier' })"
}

# Lance une commande par l'invite de commandes, qui écrit la réponse telle quelle dans un fichier. Un refus est affiché, avec l'aide de la commande.
function Invoke-Redirected([string] $Command, [string] $File) {
    $code = Invoke-Logged cmd.exe @('/d', '/s', '/c', "$Command > `"$File`"")
    if ($code -eq 0) { return $true }
    Write-Host "code $code"
    Get-Content -LiteralPath $File -TotalCount 20 -ErrorAction SilentlyContinue | Write-Host
    & pnputil.exe '/?' | Select-String -SimpleMatch '/enum-devices' -Context 0, 24 | Out-String | Write-Host
    $false
}

# Lit une liste de pnputil avec une commande que donne la documentation. Une option refusée par un Windows qui devrait la connaître est une faute.
function Import-PnpUtil([string] $Tool, [string] $Options, [string] $File, [int] $Since) {
    if (Invoke-Redirected "pnputil.exe /enum-devices $Options" $File) { Compare-Import $Tool $File 'complete'; return }
    Add-Check "Import : $Tool" $(if ($build -lt $Since) { 'IGNORE' } else { 'ECHEC' }) "pnputil refuse « $Options » (Windows $build)"
    Remove-Item -LiteralPath $File -Force -ErrorAction SilentlyContinue
}

# Pilotes correspondants de chaque périphérique, l'identifiant reconnu et leur rang, selon « pnputil /drivers ». Les libellés sont traduits : seules la
# place et la forme comptent ; l'identifiant est sur la ligne qui précède le rang.
function Read-Rank([string] $File) {
    $ranks = @{}
    $instance = ''
    $isStart = $true
    $wasName = $false
    $previous = ''
    foreach ($line in [IO.File]::ReadAllLines($File)) {
        if (-not $line.Trim()) { $isStart = $true; continue }
        $isIndented = $line -match '^\s'
        $value = ($line -replace '^\s*[^:\\]{2,60}:\s').Trim()
        if ($isStart -and -not $isIndented -and $value -match '^\S+\\.*\\') { $instance = $value; $ranks[$instance] = @() }
        $isStart = $false
        $isName = $isIndented -and $value -match '^[\w.\-]+\.inf$'
        if ($isName -and -not $wasName) { $ranks[$instance] += [pscustomobject]@{ Names = @(); Rank = ''; Id = '' } }
        if ($isName) { $ranks[$instance][-1].Names += $value }
        elseif ($isIndented -and $value -match '^(?:0x)?([0-9A-Fa-f]{8})$' -and $ranks[$instance]) { $ranks[$instance][-1].Rank = $Matches[1]; $ranks[$instance][-1].Id = $previous }
        $wasName = $isName
        $previous = $value
    }
    $ranks
}

# Copie une ruche de ce Windows. Rien ne dit si la base des pilotes est chargée (HKLM\DRIVERS), ni si son fichier est libre : plusieurs voies.
function Save-Hive([string] $Hive) {
    $source = Join-Path $env:SystemRoot "System32\config\$Hive"
    $target = Join-Path $live "Windows\System32\config\$Hive"
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    $save = @('save', "HKLM\$Hive", $target, '/y')
    $ways = @(
        { Invoke-Logged reg.exe $save }
        { $null = Invoke-Logged pnputil.exe @('/enum-drivers') -Quiet; Invoke-Logged reg.exe $save }
        { [IO.File]::Copy($source, $target, $true); 0 }
        { Invoke-Logged esentutl.exe @('/y', '/vss', $source, '/d', $target) }
    )
    foreach ($way in $ways) {
        try { $code = & $way } catch { $code = $_.Exception.Message }
        if ("$code" -eq '0' -and (Test-Path -LiteralPath $target)) { Write-Host ('  {0} : {1:N0} Mo' -f $Hive, ((Get-Item -LiteralPath $target).Length / 1MB)); return }
        Write-Host "  $Hive : $code"
        Remove-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue
    }
    throw "ruche $Hive : aucune copie possible"
}

# Réponse de « drivers coverage » pour une image, par premier identifiant.
function Read-Coverage([string] $Label, [string] $Hardware, [string[]] $Options) {
    $answer = Invoke-Program (@('drivers', 'coverage', '--hardware', $Hardware, '--json') + $Options)
    if ($answer.Code -notin 0, 10) { throw "drivers coverage : code $($answer.Code)" }
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "couverture-$Label.json"), $answer.Text, $utf8)
    $models = $answer.Text | ConvertFrom-Json
    $found = @{}
    foreach ($device in @(@($models)[0].images)[0].devices | Select-Object name, class, isPresent, state, ids, driver, others, extensions, refused) { $found[@($device.ids)[0]] = $device }
    Write-Host ("  $Label : " + (($found.Values | Group-Object state | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', '))
    $missing = @($found.Values | Where-Object { $_.isPresent -and $_.state -eq 'missing' })
    if (($missing.Count -gt 0) -ne ($answer.Code -eq 10)) { Add-Check "Code de sortie de la couverture ($Label)" 'ECHEC' "$($answer.Code), $($missing.Count) périphérique(s) sans pilote" }
    $found
}

# Pilotes que la réponse donne à un périphérique, choisi ou non.
function Get-Candidate($Device) { @($Device.driver) + @($Device.others) + @($Device.extensions) | Where-Object { $_ } }

function Format-Choice($Device) {
    if (-not $Device) { 'absent de la réponse' }
    elseif ($Device.driver) { "$($Device.state) $($Device.driver.infName) $($Device.driver.rank)" }
    else { "$($Device.state)" }
}

# Compare le choix de NTLike à celui de ce Windows, et ses rangs à ceux de pnputil. Un .inf qui reconnaît deux identifiants y figure deux fois : son
# meilleur rang décide.
function Compare-Choice([hashtable] $Coverage, [hashtable] $Ranks) {
    $choices = @()
    $differences = @()
    $compared = 0
    $ranked = 0
    $shown = @{}
    foreach ($device in $script:devices | Where-Object { $_.isPresent -and $_.driverInf -and $_.instanceId -match $hardwareBus }) {
        $id = Get-FirstId $device
        $mine = $Coverage[$id]
        $title = "$($device.name) [$id]"
        $names = @($device.driverInf, $script:published[$device.driverInf] | Where-Object { $_ })
        $compared++
        if (-not $mine) { $choices += "$title : absent de la réponse"; continue }
        $candidates = @(Get-Candidate $mine)
        $listed = @($Ranks[$device.instanceId] | Where-Object { $_ -and $_.Rank })
        $groups = @($listed | Group-Object { $_.Names -join ' = ' } | ForEach-Object { $_.Group | Sort-Object { $_.Rank } | Select-Object -First 1 })
        $before = $differences.Count
        foreach ($group in $groups) {
            $ranked++
            $same = @($candidates | Where-Object { $group.Names -contains $_.infName })
            if (-not $same.Count) { $differences += "$title : $($group.Names -join ' = ') ($($group.Rank)) inconnu de NTLike" }
            elseif (@($same | ForEach-Object { $_.rank.Substring(4) }) -notcontains $group.Rank.Substring(2)) { $differences += "$title : $($group.Names -join ' = ') au rang $($group.Rank), $($same[0].rank) selon NTLike" }
        }
        if ($differences.Count -gt $before -and -not $shown[$id]) {
            $shown[$id] = $true
            Write-Host "  $title"
            Write-Host "    matériel : $(@($device.hardwareIds) -join ' | ')"
            Write-Host "    compatibles : $(@($device.compatibleIds) -join ' | ')"
            foreach ($entry in $listed) { Write-Host "    Windows : $($entry.Names -join ' = ') $($entry.Rank) par $($entry.Id)" }
            foreach ($entry in $candidates) { Write-Host "    NTLike : $($entry.infName) $($entry.rank) par $($entry.id)" }
        }
        if ($mine.driver -and $names -contains $mine.driver.infName) { continue }

        # Un pilote ajouté après l'installation du périphérique peut attendre : pnputil le classe alors premier, sans qu'il soit installé.
        $now = $groups | Where-Object { $group = $_; @($names | Where-Object { $group.Names -contains $_ }).Count } | Select-Object -First 1
        $best = $groups | Sort-Object Rank | Select-Object -First 1
        $text = "$title : Windows $($names -join ' = ')$(if ($now) { " $($now.Rank)" }), NTLike $(Format-Choice $mine)"
        if ($now -and $best.Rank -ne $now.Rank -and $mine.driver -and $best.Names -contains $mine.driver.infName) { Write-Host "  $text, que pnputil classe premier aussi" }
        else { $choices += $text }
    }
    Confirm-None 'Même pilote que Windows' $choices "$compared périphériques"
    if ($ranked) { Confirm-None 'Mêmes rangs que Windows' $differences "$ranked pilotes de $compared périphériques" }
    else { Add-Check 'Mêmes rangs que Windows' 'ECHEC' 'aucun rang dans la liste de pnputil' }

    # Un périphérique peut fonctionner sans pilote : Windows ne lui donne alors ni .inf, ni problème.
    $present = @($script:devices | Where-Object isPresent)
    $open = @($present | Where-Object { $_.problem -eq 28 -and ($_.instanceId -match $hardwareBus -or $Coverage[(Get-FirstId $_)]) } | ForEach-Object { Get-FirstId $_ } | Sort-Object -Unique)
    $raw = @($present | Where-Object { -not $_.driverInf -and $_.problem -ne 28 } | ForEach-Object { Get-FirstId $_ })
    $missing = @($Coverage.Values | Where-Object { $_.isPresent -and $_.state -eq 'missing' } | ForEach-Object { @($_.ids)[0] } | Where-Object { $raw -notcontains $_ })
    Confirm-None 'Périphériques sans pilote, les mêmes que Windows (code 28)' (Compare-List $open $missing) "$($open.Count)"
}

# Fichiers d'un dossier, sans les premiers niveaux de leur chemin, et leur taille.
function Get-FileText([string] $Folder, [int] $Depth) {
    foreach ($file in Get-ChildItem -LiteralPath $Folder -Recurse -File -Force) { '{0} {1}' -f (($file.FullName.Substring($Folder.Length + 1) -split '[\\/]' | Select-Object -Skip $Depth) -join '\'), $file.Length }
}

# « 1.2.3 » et « 1.2.3.0 » sont la même version.
function Format-Driver([string] $Name, [string] $Class, [string] $Version) {
    '{0} ({1}) {2}' -f $Name, $Class, ((@($Version -split '\.') + @('0', '0', '0') | Select-Object -First 4 | ForEach-Object { [int]$_ }) -join '.')
}

# Pilotes exportés, du plus petit au plus gros, sans le pilote abîmé.
function Get-ExportedDriver {
    Get-ChildItem -LiteralPath $exported -Recurse -File -Filter '*.inf' | Where-Object Name -ne $damagedName | ForEach-Object {
        [pscustomobject]@{ Name = $_.Name; File = $_.FullName; Folder = $_.DirectoryName; Size = (Get-ChildItem -LiteralPath $_.DirectoryName -Recurse -File -Force | Measure-Object Length -Sum).Sum }
    } | Sort-Object Size
}

# Copie, dans un dossier accentué, d'un pilote à qui une ligne vide de plus suffit à perdre sa signature.
function New-DamagedDriver {
    $model = Get-ExportedDriver | Where-Object { @(Get-ChildItem -LiteralPath $_.Folder -File -Filter '*.cat').Count } | Select-Object -First 1
    $folder = Join-Path (New-Item -ItemType Directory -Force -Path (Join-Path $exported 'Abîmé')).FullName 'essai'
    Copy-Item -LiteralPath $model.Folder -Destination $folder -Recurse
    $file = Join-Path $folder $damagedName
    Move-Item -LiteralPath (Join-Path $folder $model.Name) -Destination $file
    $bytes = [IO.File]::ReadAllBytes($file)
    [IO.File]::WriteAllBytes($file, [byte[]]($bytes + $(if ($bytes[0] -eq 0xFF) { 13, 0, 10, 0 } else { 13, 10 })))
    Write-Host "  $damagedName : $($model.Name), avec une ligne vide de plus"
}

# Compare la signature que NTLike lit dans le dossier d'un pilote à celle que Windows y voit : le .inf par les catalogues installés, puis son .cat.
function Compare-Signature($Driver) {
    $name = Split-Path -Leaf $Driver.path
    $inf = Get-AuthenticodeSignature -LiteralPath $Driver.path
    $catalogs = @(Get-ChildItem -LiteralPath (Split-Path -Parent $Driver.path) -File -Filter '*.cat' | ForEach-Object { Get-AuthenticodeSignature -LiteralPath $_.FullName })
    $states = @(@($inf) + $catalogs | ForEach-Object { "$($_.Status)" })
    $signers = @(@($inf) + $catalogs | Where-Object SignerCertificate | ForEach-Object { $_.SignerCertificate.GetNameInfo('SimpleName', $false) } | Select-Object -Unique)
    Write-Host ('  {0} | NTLike : {1}, {2}, {3} {4} | Windows : {5}, {6}' -f $name, $Driver.signature, $Driver.signer, $Driver.isTrusted, $Driver.reason, ($states -join ' + '), ($signers -join ' ou '))
    if ($name -eq $damagedName) {
        if ($Driver.signature -ne 'broken' -or $states[0] -eq 'Valid') { "$name : $($Driver.signature) au lieu de broken, Windows $($states[0])" }
        return
    }
    $isValid = $Driver.signature -in 'microsoft', 'attestation', 'vendor'
    if ($isValid -ne ($states -contains 'Valid')) { "$name : $($Driver.signature) $($Driver.reason), Windows $($states -join ' + ')" }
    elseif ($isValid -and $signers -notcontains $Driver.signer) { "$name : signataire « $($Driver.signer) », Windows « $($signers -join ' ou ') »" }
    elseif ($isValid -and -not $Driver.isTrusted) { "$name : autorité inconnue selon NTLike" }
}

# Fait lire par Windows, dans une copie des ruches de l'image montée, les pilotes qui reconnaissent chaque liste d'identifiants.
function Read-Registry([object[]] $IdLists) {
    $loaded = @()
    try {
        foreach ($hive in 'SYSTEM', 'DRIVERS') {
            $source = Join-Path $mount "Windows\System32\config\$hive"
            if (-not (Test-Path -LiteralPath $source)) { Write-Host "  Pas de ruche $hive dans l'image"; continue }
            $copy = Join-Path $scratch "$hive.hiv"
            [IO.File]::Copy($source, $copy, $true)
            [IO.File]::SetAttributes($copy, 'Normal')
            if ((Invoke-Logged reg.exe @('load', "HKLM\ESSAI_$hive", $copy)) -ne 0) { throw "ruche $hive de l'image illisible" }
            $loaded += $hive
        }
        $found = @{}
        foreach ($ids in $IdLists) {
            $names = foreach ($id in $ids) {
                foreach ($hive in $loaded) {
                    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("ESSAI_$hive\DriverDatabase\DeviceIds\$id")
                    if ($key) { $key.GetValueNames(); $key.Close() }
                }
            }
            $found[@($ids)[0]] = @($names | Where-Object { $_ -like '*.inf' } | Sort-Object -Unique)
        }
        $found
    }
    finally {
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        foreach ($hive in $loaded) { $null = Invoke-Logged reg.exe @('unload', "HKLM\ESSAI_$hive") }
    }
}

# Compare les pilotes que NTLike trouve dans l'image montée à DISM et au registre ; rend la réponse de NTLike.
function Compare-Image([string] $Label, [string] $Target, [string] $Hardware, [string[]] $Options = @()) {
    # Un pilote ajouté peut porter le nom d'un pilote fourni avec Windows : chaque nom garde toutes ses provenances.
    $originals = @{}
    $origins = @{}
    foreach ($driver in Get-WindowsDriver -Path $mount -All) {
        $name = Split-Path -Leaf $driver.OriginalFileName
        $originals["$($driver.Driver)"] = $name
        $origins[$name] = @($origins[$name]) + $(if ($driver.Inbox) { 'Windows' } else { $driver.Driver })
    }
    $coverage = Read-Coverage $Label $Hardware (@('--mounted', $mount, '--image', $Target) + $Options)
    $registry = Read-Registry @($coverage.Values | ForEach-Object { , @($_.ids) })
    $all = @($registry.Values | ForEach-Object { $_ })
    $added = @($originals.Keys | Where-Object { $_ -like 'oem*' })
    $isIndexed = -not $added.Count -or @($all | Where-Object { $added -contains $_ }).Count -gt 0
    if (-not $isIndexed) { Add-Check "$Label : identifiants des pilotes ajoutés" 'IGNORE' 'DISM ne les inscrit pas dans la base de l''image : NTLike lit les .inf' }
    $wrong = @(foreach ($device in $coverage.Values) {
        $candidates = @(Get-Candidate $device)
        $expected = @($registry[@($device.ids)[0]] | ForEach-Object { if ($originals[$_]) { $originals[$_] } else { $_ } })
        Compare-List $expected @($candidates | Where-Object { $isIndexed -or $_.source -eq 'Windows' } | ForEach-Object infName) | ForEach-Object { "$($device.name) : $_" }
        foreach ($candidate in $candidates) {
            $from = @($origins[$candidate.infName] | Where-Object { $_ })
            if (-not @($from | Where-Object { ($_ -eq 'Windows') -eq ($candidate.source -eq 'Windows') }).Count) { "$($candidate.infName) : source « $($candidate.source) », $(if ($from.Count) { "« $($from -join ', ') »" } else { 'inconnu' }) selon DISM" }
        }
    })
    Confirm-None "$Label : pilotes de l'image, comme le registre et DISM les donnent" ($wrong | Select-Object -Unique) "$($all.Count) pour $($coverage.Count) périphériques, $($originals.Count) pilotes dans l'image, dont $($added.Count) ajoutés"
    $coverage
}

# Identifiants des sections de modèles d'un .inf : « nom = section, identifiant, identifiants compatibles ».
function Read-InfId([string] $File) {
    foreach ($line in [IO.File]::ReadAllLines($File)) {
        if (($line -split ';')[0] -match '^[^=]+=[^,]+,(.+)$') { $Matches[1] -split ',' | ForEach-Object { $_.Trim().Trim('"') } | Where-Object { $_ -match $hardwareBus -and $_ -notmatch '[%\s]' } }
    }
}

foreach ($item in $scratch, $lists, $live, $exported, $apart, $workspace, $edition) { if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item -Recurse -Force } }
New-Item -ItemType Directory -Force -Path $scratch, $lists, $ReportDirectory | Out-Null
try {
    Invoke-Part 'Matériel de cet ordinateur' {
        $script:thirdParty = @(Get-WindowsDriver -Online)
        foreach ($driver in $script:thirdParty) {
            $script:published["$($driver.Driver)"] = Split-Path -Leaf $driver.OriginalFileName
            Write-Host ('  {0} = {1} | {2} | {3} {4}' -f $driver.Driver, $script:published["$($driver.Driver)"], $driver.ClassName, $driver.ProviderName, $driver.Version)
        }
        foreach ($driver in Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceID -and $_.InfName }) { $script:signed[$driver.DeviceID] = $driver.InfName }

        # SWD : des programmes créent et retirent ces périphériques à tout moment ; deux relevés n'ont pas toujours les mêmes.
        $script:entities = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.HardwareID -and $_.ConfigManagerErrorCode -ne 45 -and $_.PNPDeviceID -notlike 'SWD\*' } | Select-Object PNPDeviceID, Name, HardwareID, CompatibleID, ConfigManagerErrorCode)
        foreach ($entity in $script:entities | Sort-Object PNPDeviceID) { Write-Host ('  {0} | {1} | {2} | {3}' -f $entity.PNPDeviceID, $entity.Name, $script:signed[$entity.PNPDeviceID], $entity.ConfigManagerErrorCode) }

        $answer = Invoke-Program @('drivers', 'hardware', 'export', '--output', $list)
        if ($answer.Code -ne 0) { throw "relevé : code $($answer.Code)" }
        $script:devices = @(Read-Device $list)
        $computer = @((Read-Json $list).computers)[0]
        $system = Get-CimInstance Win32_ComputerSystem
        Confirm-Equal 'Fabricant et modèle' "$("$($system.Manufacturer)".Trim()) / $("$($system.Model)".Trim())" "$($computer.manufacturer) / $($computer.model)"
        $known = @{}
        foreach ($device in $script:devices) { $known[$device.instanceId] = $device }
        $seen = @($script:entities | Where-Object { $known[$_.PNPDeviceID] })
        Confirm-None 'Aucun périphérique branché oublié' @($script:entities | Where-Object { -not $known[$_.PNPDeviceID] } | ForEach-Object PNPDeviceID) "$($seen.Count), sur $($script:devices.Count) relevés"
        Confirm-None 'Identifiants, dans l''ordre de Windows' @($seen | Where-Object { (Join-Id $_.HardwareID $_.CompatibleID) -ne (Join-Id $known[$_.PNPDeviceID].hardwareIds $known[$_.PNPDeviceID].compatibleIds) } | ForEach-Object PNPDeviceID)
        Confirm-None 'Pilote employé' @($seen | Where-Object { $script:signed[$_.PNPDeviceID] -and $script:signed[$_.PNPDeviceID] -ne $known[$_.PNPDeviceID].driverInf } | ForEach-Object { "$($_.PNPDeviceID) : « $($known[$_.PNPDeviceID].driverInf) » au lieu de « $($script:signed[$_.PNPDeviceID]) »" })

        # Win32_DiskDrive arrondit la taille au cylindre inférieur.
        $disks = @(Get-Disk | Sort-Object Number)
        $wrong = foreach ($disk in $disks) {
            $mine = $computer.disks | Where-Object number -eq $disk.Number
            if (-not $mine) { "disque $($disk.Number) absent" }
            elseif ($mine.sizeBytes -gt $disk.Size -or $disk.Size - $mine.sizeBytes -ge 255 * 63 * $disk.LogicalSectorSize) { "disque $($disk.Number) : $($mine.sizeBytes) octets au lieu de $($disk.Size)" }
            elseif ([bool]$mine.isRemovable -ne ($disk.BusType -in 'USB', '1394', 'SD', 'File Backed Virtual')) { "disque $($disk.Number) : $($mine.bus), amovible = $($mine.isRemovable), $($disk.BusType) selon Windows" }
        }
        Confirm-None 'Disques' $wrong (($disks | ForEach-Object { '{0} : {1:N0} Go, {2}' -f $_.Number, ($_.Size / 1GB), $_.BusType }) -join ' ; ')
    }

    Invoke-Part 'Script exporté, sous Windows PowerShell 5.1' {
        $exporter = Join-Path $scratch 'Export-NtlikeHardware.ps1'
        $other = Join-Path $lists 'script.materiel.json'
        $answer = Invoke-Program @('drivers', 'hardware', 'script', '--output', $exporter)
        if ($answer.Code -ne 0) { throw "script : code $($answer.Code)" }
        Confirm-Equal 'Exécution du script' 0 (Invoke-Logged powershell.exe @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $exporter, '-Path', $other))
        if (-not $script:devices.Count) { Add-Check 'Même liste que ntlike' 'IGNORE' 'matériel non relevé'; return }
        $mine, $theirs = $script:devices, @(Read-Device $other) | ForEach-Object { , @($_ | Where-Object instanceId -notlike 'SWD\*' | ForEach-Object { '{0} [{1}] {2}' -f $_.instanceId, (Join-Id $_.hardwareIds $_.compatibleIds), $_.driverInf }) }
        Confirm-None 'Même liste que ntlike' (Compare-List $mine $theirs) "$($mine.Count) périphériques"
    }

    # Get-PnpDevice donne aussi les périphériques débranchés, que pnputil peut lister.
    Invoke-Part 'Liste de Get-PnpDevice' {
        $file = Join-Path $lists 'pnpdevice.csv'
        $code = Invoke-Logged powershell.exe @('-NoProfile', '-NonInteractive', '-Command', "Get-PnpDevice | Export-Csv '$($file -replace "'", "''")'")
        if ($code -ne 0) { throw "Get-PnpDevice : code $code" }
        $script:instances = @(Import-Csv -LiteralPath $file | ForEach-Object InstanceId)
        Compare-Import 'Get-PnpDevice, CSV' $file 'instances'
    }
    Invoke-Part 'Liste de pnputil, en texte' {
        Import-PnpUtil 'pnputil, texte' '/connected /deviceids /drivers' $pnputilText 22000

        # Avant Windows 11, l'option s'appelait autrement.
        if (-not (Test-Path -LiteralPath $pnputilText)) { Import-PnpUtil 'pnputil, texte' '/connected /ids /drivers' $pnputilText 19041 }
    }
    Invoke-Part 'Liste de pnputil, en XML' { Import-PnpUtil 'pnputil, XML' '/deviceids /format xml' (Join-Path $lists 'pnputil.xml') 26100 }
    Invoke-Part 'Liste de pnputil, en CSV' { Import-PnpUtil 'pnputil, CSV' '/deviceids /format csv' (Join-Path $lists 'pnputil.csv') 26100 }
    Invoke-Part 'Rapport de msinfo32' {
        $file = Join-Path $lists 'systeme.nfo'
        $process = Start-Process msinfo32.exe -ArgumentList '/nfo', "`"$file`"" -PassThru
        if (-not $process.WaitForExit(240000)) { $process.Kill(); Add-Check 'Import : msinfo32' 'IGNORE' 'msinfo32 n''a pas fini en 4 minutes'; return }
        if (-not (Test-Path -LiteralPath $file)) { Add-Check 'Import : msinfo32' 'IGNORE' "aucun fichier, code $($process.ExitCode)"; return }
        Compare-Import 'msinfo32' $file 'partial'
    }

    Invoke-Part 'Choix de NTLike et choix de Windows' {
        if (-not $script:devices.Count) { Add-Check 'Même pilote que Windows' 'IGNORE' 'matériel non relevé'; return }
        Save-Hive 'SYSTEM'
        Save-Hive 'DRIVERS'
        $ranks = if (Test-Path -LiteralPath $pnputilText) { Read-Rank $pnputilText } else { @{} }
        Compare-Choice (Read-Coverage 'ce-windows' $list @('--mounted', $live, '--built')) $ranks
    }

    Invoke-Part 'Export des pilotes tiers' {
        if (-not $script:thirdParty.Count) { Add-Check 'Export des pilotes tiers' 'IGNORE' 'aucun lu sur cet ordinateur'; return }
        $answer = Invoke-Program @('drivers', 'export', '--output', $exported, '--json')
        if ($answer.Code -ne 0) { throw "export : code $($answer.Code)" }
        $script:isExported = $true
        $drivers = ($answer.Text | ConvertFrom-Json).drivers | Select-Object infName, class, version
        Confirm-None 'Un pilote exporté par pilote tiers' (Compare-List @($script:thirdParty | ForEach-Object { Format-Driver (Split-Path -Leaf $_.OriginalFileName) $_.ClassName $_.Version }) @($drivers | ForEach-Object { Format-Driver $_.infName $_.class $_.version })) "$(@($drivers).Count)"
        $reference = (New-Item -ItemType Directory -Force -Path (Join-Path $scratch 'export-dism')).FullName
        Export-WindowsDriver -Online -Destination $reference | Out-Null
        $files = @(Get-FileText $reference 0)
        Confirm-None 'Fichiers de l''export de DISM, rangés par classe' (Compare-List $files @(Get-FileText $exported 1)) "$($files.Count) fichiers ; $(@(Get-ChildItem -LiteralPath $exported -Directory | ForEach-Object Name) -join ', ')"

        $answer = Invoke-Program @('drivers', 'export', '--output', (Join-Path $scratch 'employes'), '--used', '--json')
        if ($answer.Code -ne 0) { throw "export --used : code $($answer.Code)" }
        $result = $answer.Text | ConvertFrom-Json | Select-Object drivers, leftOut
        $kept = @($result.drivers | ForEach-Object infName)
        $used = @($script:entities | Where-Object PNPDeviceID -match $hardwareBus | ForEach-Object { $script:published["$($script:signed[$_.PNPDeviceID])"] } | Where-Object { $_ } | Sort-Object -Unique)
        if ($used.Count) { Confirm-None '« --used » garde les pilotes employés' @($used | Where-Object { $kept -notcontains $_ }) ($used -join ', ') }
        else { Add-Check '« --used » garde les pilotes employés' 'IGNORE' 'aucun périphérique n''emploie un pilote tiers' }
        Confirm-Equal '« --used » : gardés et laissés' $script:thirdParty.Count ($kept.Count + $result.leftOut)
    }

    if ($script:isExported) {
        Invoke-Part 'Signature des pilotes tiers' {
            New-DamagedDriver
            $answer = Invoke-Program @('drivers', 'signature', $exported, '--json')
            Confirm-Equal 'Code de sortie, avec un pilote abîmé' 10 $answer.Code
            $drivers = $answer.Text | ConvertFrom-Json
            Confirm-None 'Mêmes signatures que Windows' @($drivers | Select-Object path, signature, signer, reason, isTrusted | ForEach-Object { Compare-Signature $_ }) "$(@($drivers).Count) pilotes"
        }
    }

    $isAddress = $Image -match '^https?://'
    if ($isAddress) { Invoke-Part 'Téléchargement de l''image' { Save-Download $Image $download; $script:Image = $download } }
    if (-not $Image) { Add-Check 'Image de Windows' 'IGNORE' 'sans -Image' }
    elseif (-not (Test-Path -LiteralPath $Image)) { Add-Check 'Image de Windows' 'ECHEC' "introuvable : $Image" }
    else {
        # Un dossier de montage par image : celle qui ne se démonte pas ne gêne pas les suivantes.
        foreach ($boot in @{ Name = 'bootWinPE'; Index = 1 }, @{ Name = 'bootSetup'; Index = 2 }) {
            $mount = Join-Path $WorkDirectory "montage-$($boot.Name)"
            Invoke-Part "boot.wim #$($boot.Index)" {
                Use-Iso {
                    param($Sources)
                    Use-Image (Join-Path $Sources 'boot.wim') $boot.Index $mount {
                        $coverage = Compare-Image $boot.Name $boot.Name $list

                        # Windows PE a besoin du réseau et du stockage : aucune de ces cartes ne doit manquer à la réponse.
                        $needed = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object MediaType -eq '802.3' | ForEach-Object PnPDeviceID) + @('Win32_SCSIController', 'Win32_IDEController' | ForEach-Object { Get-CimInstance $_ } | ForEach-Object PNPDeviceID)
                        $needed = @($needed | Where-Object { $_ -match $hardwareBus })
                        Confirm-None "$($boot.Name) : cartes réseau et de stockage examinées" @($script:devices | Where-Object { $needed -contains $_.instanceId -and -not $coverage[(Get-FirstId $_)] } | ForEach-Object instanceId) "$($needed.Count)"
                    }
                }
            }
        }

        $mount = Join-Path $WorkDirectory 'montage'
        Invoke-Part "Édition $Index" {
            Use-Iso {
                param($Sources)
                $wim = Join-Path $Sources 'install.wim'
                if (Test-Path -LiteralPath $wim) { Copy-Item -LiteralPath $wim -Destination $edition; (Get-Item -LiteralPath $edition).IsReadOnly = $false }
                else { Export-WindowsImage -SourceImagePath (Join-Path $Sources 'install.esd') -SourceIndex $Index -DestinationImagePath $edition -CompressionType fast | Out-Null; $script:Index = 1 }
            }
            if ($isAddress) { Remove-Item -LiteralPath $Image -Force -ErrorAction SilentlyContinue }
            Open-Image $edition $Index $mount
            $null = Compare-Image 'edition' 'install' $list
        }

        if ($script:mounts.Count -and $script:isExported) {
            Invoke-Part 'Construction avec les pilotes exportés' {
                # Un pilote déjà dans l'image, à retirer : le premier, hors démarrage, que DISM accepte.
                $before = @(Get-WindowsDriver -Path $mount | ForEach-Object Driver)
                $critical = @($script:thirdParty | Where-Object BootCritical | ForEach-Object { Split-Path -Leaf $_.OriginalFileName })
                $old = $null
                foreach ($driver in Get-ExportedDriver | Where-Object { $critical -notcontains $_.Name }) {
                    try { Add-WindowsDriver -Path $mount -Driver $driver.File | Out-Null; $old = $driver; break }
                    catch { Write-Host "$($driver.Name) : $($_.Exception.Message)" }
                }
                if ($old) { Move-Item -LiteralPath $old.Folder -Destination $apart }
                else { Add-Check 'Pilote retiré, selon le rapport et selon DISM' 'IGNORE' 'aucun pilote à retirer dans l''image' }

                # Un « périphérique » par identifiant des autres pilotes : cet ordinateur n'en a peut-être aucun.
                $good = @(Get-ExportedDriver)
                $ids = @($good | ForEach-Object { Read-InfId $_.File } | Sort-Object -Unique)
                $computer = [ordered]@{ name = 'parc'; manufacturer = 'Essai'; model = 'Parc'; devices = @($ids | ForEach-Object { [ordered]@{ name = $_; instanceId = "$_\1"; isPresent = $true; hardwareIds = @($_); compatibleIds = @() } }) }
                [IO.File]::WriteAllText($fleet, ([ordered]@{ format = 'ntlike-materiel'; version = 1; computers = @($computer) } | ConvertTo-Json -Depth 8), $utf8)
                $promise = if ($ids.Count) { Read-Coverage 'promesse' $fleet @('--mounted', $mount, '--image', 'install', '--drivers', $exported) } else { @{} }

                $wanted = [ordered]@{ sources = @([ordered]@{ path = $exported; recurse = $true; targets = 'install'; label = 'Pilotes exportés' }); hardware = @($list) }
                if ($old) { $wanted.removeDrivers = @($old.Name) }
                $entries = @(Invoke-Build 'Construction' ([ordered]@{ drivers = $wanted }) 'drivers' @('--source', $edition, '--index', "$Index", '--mounted', $mount) $workspace)
                if (-not $script:isBuilt) { return }
                $present = @(Get-WindowsDriver -Path $mount | Where-Object { $before -notcontains $_.Driver } | ForEach-Object { Split-Path -Leaf $_.OriginalFileName })
                if ($old) { Confirm-That 'Pilote retiré, selon le rapport et selon DISM' { $present -notcontains $old.Name -and @($entries | Where-Object { $_.status -eq 'removed' -and $_.name -like "*$($old.Name)*" }).Count -eq 1 } $old.Name }
                Confirm-That 'Pilote abîmé, refusé par DISM' { $present -notcontains $damagedName } $damagedName
                Confirm-That 'Rapport : chemin accentué, tel que DISM l''écrit' { @($entries | Where-Object { $_.name -eq $damagedName -and $_.detail -like '*Abîmé*' }).Count -eq 1 } 'Abîmé'
                $added = @($present | Where-Object { -not $old -or $_ -ne $old.Name })
                $refused = @(@($good | ForEach-Object Name) + $damagedName | Where-Object { $present -notcontains $_ })
                Confirm-None 'Rapport : pilotes ajoutés, ceux que DISM voit' (Compare-List $added @($entries | Where-Object status -eq 'added' | ForEach-Object name)) "$($added.Count)"
                Confirm-None 'Rapport : pilotes refusés, ceux qui manquent selon DISM' (Compare-List $refused @($entries | Where-Object status -eq 'refused' | ForEach-Object name)) ($refused -join ', ')

                # Un pilote intact que DISM refuse aussi sans NTLike n'est pas une faute de NTLike.
                $unusable = @(if ($old) { $old.Name })
                foreach ($driver in $good | Where-Object { $refused -contains $_.Name }) {
                    try { Add-WindowsDriver -Path $mount -Driver $driver.File | Out-Null; Add-Check "Pilote $($driver.Name)" 'ECHEC' 'absent de l''image, mais DISM l''accepte sans NTLike' }
                    catch { $unusable += $driver.Name; Add-Check "Pilote $($driver.Name)" 'IGNORE' "DISM le refuse, avec ou sans NTLike : $($_.Exception.Message)" }
                }

                if ($ids.Count) {
                    $result = Compare-Image 'resultat' 'install' $fleet @('--built')
                    $judged = @($promise.Keys | Where-Object { -not $promise[$_].driver -or $unusable -notcontains $promise[$_].driver.infName })
                    Confirm-None 'Pilotes choisis, ceux que NTLike annonçait avant la construction' @($judged | Where-Object { (Format-Choice $promise[$_]) -ne (Format-Choice $result[$_]) } | ForEach-Object { "$_ : $(Format-Choice $promise[$_]) annoncé, $(Format-Choice $result[$_])" }) "$($judged.Count) identifiants, $(@($result.Values | Where-Object state -eq 'covered').Count) servis par ces pilotes"
                }
                $own = Compare-Image 'poste' 'install' $list @('--built')
                $missing = @($own.Values | Where-Object { $_.isPresent -and $_.state -eq 'missing' } | ForEach-Object name)
                Confirm-None 'Rapport : périphériques de cet ordinateur sans pilote' (Compare-List $missing @($entries | Where-Object { $_.status -eq 'notFound' -and $_.name -like '* : *' } | ForEach-Object { ($_.name -split ' : ', 2)[1] })) "$($missing.Count)"
            }
        }
        elseif (-not $script:isExported) { Add-Check 'Construction avec les pilotes exportés' 'IGNORE' 'aucun pilote exporté' }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Close-AllImage
    foreach ($item in $edition, $scratch, $live) { Remove-Item -LiteralPath $item -Recurse -Force -ErrorAction SilentlyContinue }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'pilotes'))
