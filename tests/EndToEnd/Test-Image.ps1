<#
.SYNOPSIS
  Contrôle l'ISO produite sans utiliser NTLike : support, image d'installation, registre hors ligne, images de démarrage et de récupération.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Iso,
    [Parameter(Mandatory)] [string] $Preset,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [Parameter(Mandatory)] [string] $ReportDirectory,
    [int] $Index = 1
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Removals.ps1')
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$utf8 = New-Object System.Text.UTF8Encoding $false
$options = [IO.File]::ReadAllText($Preset, $utf8) | ConvertFrom-Json
$output = Split-Path -Parent $Iso
$inputs = Split-Path -Parent $Preset
$dism = "$env:SystemRoot\System32\dism.exe"
$mount = Join-Path $WorkDirectory 'montage'
$scratch = Join-Path $WorkDirectory 'temporaire'
New-Item -ItemType Directory -Force -Path $mount, $scratch | Out-Null
$hives = @{}
$openKeys = New-Object System.Collections.Generic.List[Microsoft.Win32.RegistryKey]

function Mount-Hive([string] $Name, [string] $File) {
    # Copie : l'image est montée en lecture seule et une ruche chargée écrit dans ses journaux.
    $copy = Join-Path $scratch ('{0}-{1}.hiv' -f $Name, [Guid]::NewGuid().ToString('N').Substring(0, 8))
    Copy-Item -LiteralPath $File -Destination $copy -Force
    (Get-Item -LiteralPath $copy -Force).Attributes = 'Normal'
    $answer = & reg.exe load "HKLM\ESSAI_$Name" $copy 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Chargement de la ruche $Name impossible : $answer" }
    $hives[$Name] = $copy
}

# Clé lue plus tard : elle reste ouverte jusqu'au déchargement des ruches, qu'une clé oubliée empêcherait.
function Open-Key([string] $Path) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Path)
    if ($null -ne $key) { $openKeys.Add($key) }
    $key
}

function Dismount-Hives {
    foreach ($key in $openKeys) { $key.Close() }
    $openKeys.Clear()
    foreach ($name in @($hives.Keys)) {
        foreach ($attempt in 1..10) {
            [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            & reg.exe unload "HKLM\ESSAI_$name" 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($LASTEXITCODE -ne 0) { Add-Check "Déchargement de la ruche $name" 'ECHEC' 'ruche encore chargée' }
        $hives.Remove($name)
    }
}

# Clé « en ligne » vers la ruche copiée, écrite indépendamment du code de NTLike.
function Convert-Key([string] $Key) {
    $path = $Key -replace '^HKEY_LOCAL_MACHINE', 'HKLM' -replace '^HKEY_CURRENT_USER', 'HKCU' -replace '^HKEY_CLASSES_ROOT', 'HKCR' -replace '^HKEY_USERS', 'HKU'
    $hive = if ($script:readOrigin) { 'ESSAI_ORIGINE_' } else { 'ESSAI_' }
    switch -Regex ($path) {
        # Lien vers les classes 32 bits : suivi dans une ruche chargée, il mènerait au registre de cette machine.
        '^HKLM\\SOFTWARE\\WOW6432Node\\Classes(\\.*)?$' { return "${hive}SOFTWARE\Classes\WOW6432Node$($Matches[1])" }
        '^HKLM\\SOFTWARE\\(.*)$' { return "${hive}SOFTWARE\$($Matches[1])" }
        '^HKLM\\SYSTEM\\CurrentControlSet\\(.*)$' { return "${hive}SYSTEM\$script:controlSet\$($Matches[1])" }
        '^HKLM\\SYSTEM\\(.*)$' { return "${hive}SYSTEM\$($Matches[1])" }
        '^HKCU\\Software\\Classes(\\|$)' { return $null }
        '^HKCU\\(.*)$' { return "${hive}PROFIL\$($Matches[1])" }
        '^HKU\\\.DEFAULT\\(.*)$' { return "${hive}DEFAULT\$($Matches[1])" }
        '^HKCR\\(.*)$' { return "${hive}SOFTWARE\Classes\$($Matches[1])" }
    }
    return $null
}

# Tâches planifiées de l'image : chemin et identifiant (les définitions sont dans le registre, pas dans des fichiers).
function Get-TaskTree([string] $Path, [string] $Name) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Path)
    if ($null -eq $key) { return }
    try {
        $id = "$($key.GetValue('Id'))".TrimEnd([char]0)
        if ($id) { [pscustomobject]@{ Chemin = $Name; Id = $id } }
        foreach ($child in $key.GetSubKeyNames()) { Get-TaskTree "$Path\$child" "$Name\$child" }
    }
    finally { $key.Close() }
}

function Get-RawValue([string] $Path, [string] $Name) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Path)
    if ($null -eq $key) { return $null }
    try {
        $value = $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $value) { return $null }
        [pscustomobject]@{ Kind = "$($key.GetValueKind($Name))"; Value = $value }
    }
    finally { $key.Close() }
}

# Différence entre une opération du catalogue et l'image ; $null si elle est bien appliquée.
function Get-OperationProblem($Operation) {
    $path = Convert-Key $Operation.key
    if (-not $path) { return $null }
    $kind = if ($Operation.kind) { $Operation.kind } else { 'setValue' }
    $exists = $null -ne (Open-Key $path)
    if ($kind -eq 'deleteKey') { return $(if ($exists) { "$($Operation.key) existe encore" }) }
    if ($kind -eq 'createKey') { return $(if (-not $exists) { "$($Operation.key) absente" }) }
    $name = "$($Operation.name)"
    $current = Get-RawValue $path $name
    if ($kind -eq 'deleteValue') { return $(if ($current) { "$($Operation.key)!$name existe encore" }) }
    if (-not $current) {
        if ($Operation.onlyIfKeyExists -and -not $exists) { return $null }
        return "$($Operation.key)!$name absente"
    }
    $type = if ($Operation.type) { "$($Operation.type)" } else { 'dWord' }
    $expected = "$($Operation.data)"
    $actual = switch ($type) {
        'dWord' { ([uint32]([int64]$current.Value -band 0xFFFFFFFFL)).ToString() }
        'qWord' { ([uint64]$current.Value).ToString() }
        'multiString' { @($current.Value) -join "`n" }
        'binary' { (@($current.Value) | ForEach-Object { '{0:x2}' -f $_ }) -join '' }
        default { "$($current.Value)" }
    }
    if ($type -in 'dWord', 'qWord') {
        if ($expected -match '^0x') { $expected = [Convert]::ToUInt64($expected.Substring(2), 16).ToString() }
        elseif ($type -eq 'dWord') { $expected = ([uint32]([int64]$expected -band 0xFFFFFFFFL)).ToString() }
    }
    if ($type -eq 'binary') { $expected = $expected -replace '[,\s]', '' }
    if ($current.Kind -ne $type) { return "$($Operation.key)!$name est de type $($current.Kind) au lieu de $type" }
    if ($actual -ne $expected) { return "$($Operation.key)!$name vaut « $actual » au lieu de « $expected »" }
    return $null
}

# Annulation des réglages comparée aux ruches d'origine de l'image : un écart est une information, pas un échec.
function Show-UndoDifferences($Tweaks, [string] $Origin) {
    $script:readOrigin = $true
    try {
        foreach ($name in 'SOFTWARE', 'SYSTEM', 'DEFAULT', 'PROFIL') { Mount-Hive "ORIGINE_$name" (Join-Path $Origin $name) }
        $same = 0
        foreach ($tweak in $Tweaks | Where-Object { -not $_.irreversible }) {
            $undo = @($tweak.revert | Where-Object { $_ })
            foreach ($operation in @(@($tweak.operations) + @($tweak.variants | ForEach-Object { $_.operations }) | Where-Object { $_ })) {
                $known = @($undo | Where-Object {
                    if ($_.kind -eq 'deleteKey') { "$($operation.key)\".StartsWith("$($_.key)\", [StringComparison]::OrdinalIgnoreCase) }
                    else { $_.key -eq $operation.key -and "$($_.name)" -eq "$($operation.name)" }
                })
                if ($known.Count) { continue }
                $undo += [pscustomobject]@{ kind = $(if ($operation.kind -eq 'createKey') { 'deleteKey' } else { 'deleteValue' }); key = $operation.key; name = $operation.name }
            }
            foreach ($operation in $undo) {
                $path = Convert-Key $operation.key
                if (-not $path) { continue }
                try {
                    $problem = Get-OperationProblem $operation
                    if (-not $problem) { $same++; continue }
                    $value = if ($operation.kind -ne 'deleteKey') { Get-RawValue $path "$($operation.name)" }
                }
                catch { Write-Host "MESURE : annulation de $($tweak.id) non comparée : $($_.Exception.Message)"; continue }
                Write-Host "MESURE : annulation de $($tweak.id) [$($tweak.minBuild)-$($tweak.maxBuild)] : $problem ; origine : $(if ($value) { "$($value.Kind) $(@($value.Value) -join ',')" } else { 'rien' })"
            }
        }
        Write-Host "MESURE : $same valeurs d'origine retrouvées par l'annulation des réglages"
    }
    catch { Write-Host "MESURE : annulation des réglages non comparée : $($_.Exception.Message)" }
    finally { $script:readOrigin = $false }
}

$disk = $null
try {
    Write-Section 'Support'
    Confirm-That "L'ISO existe" { Test-Path -LiteralPath $Iso } $Iso
    $disk = Mount-DiskImage -ImagePath $Iso -PassThru
    $volume = $disk | Get-Volume
    $media = "$($volume.DriveLetter):\"
    '{0:N2} Go, étiquette {1}, système de fichiers {2}' -f ((Get-Item -LiteralPath $Iso).Length / 1GB), $volume.FileSystemLabel, $volume.FileSystem | Write-Host
    Confirm-Equal "Étiquette de l'ISO" $options.output.isoLabel $volume.FileSystemLabel
    foreach ($file in 'autounattend.xml', 'setup.exe', 'bootmgr', 'bootmgr.efi', 'efi\boot\bootx64.efi', 'boot\etfsboot.com', 'sources\boot.wim', 'sources\install.wim') {
        Confirm-That "Le support contient $file" { Test-Path -LiteralPath (Join-Path $media $file) }
    }
    foreach ($file in $options.media.files) {
        Confirm-That "Ajouté au support : $($file.destination)" { @(Get-ChildItem -LiteralPath (Join-Path $media $file.destination) -Recurse -File).Count -gt 0 }
    }
    foreach ($path in $options.media.removePaths) { Confirm-That "Retiré du support : $path" { @(Get-Item -Path (Join-Path $media $path) -ErrorAction SilentlyContinue).Count -eq 0 } }

    Write-Section 'Commandes libres'
    $steps = Join-Path $output 'etapes.txt'
    $builds = @{}
    $trace = @(if (Test-Path -LiteralPath $steps) { [IO.File]::ReadAllLines($steps) | ForEach-Object { $words = $_ -split '\|'; $builds[$words[0]] = $words[1]; $words[0] } })
    Write-Host ('Témoins : ' + ($trace -join ', '))
    foreach ($command in $options.commands | Where-Object path) { Confirm-That "Commande $($command.stage) exécutée" { @($trace | Where-Object { $_ -eq $command.stage }).Count -eq 1 } }
    Confirm-That 'La première commande est « beforeBuild », la dernière « afterBuild »' { if ($trace.Count -gt 1 -and $trace[0] -eq 'beforeBuild' -and $trace[-1] -eq 'afterBuild') { $true } else { $trace -join ', ' } }
    Confirm-That "Le témoin de « mediaReady » est dans l'ISO" { Test-Path -LiteralPath (Join-Path $media 'commande.txt') }

    $answer = Join-Path $media 'autounattend.xml'
    if (Test-Path -LiteralPath $answer) {
        Confirm-That 'autounattend.xml est lisible et contient les passes attendues' {
            $xml = New-Object System.Xml.XmlDocument
            $xml.Load($answer)
            $passes = @($xml.DocumentElement.settings | ForEach-Object { $_.pass })
            Write-Host ('  passes : ' + ($passes -join ', '))
            ('windowsPE' -in $passes) -and ('specialize' -in $passes) -and ('oobeSystem' -in $passes)
        }
        Confirm-That 'Aucun mot de passe en clair dans autounattend.xml' {
            -not $env:NTLIKE_ESSAI_MOTDEPASSE -or -not [IO.File]::ReadAllText($answer).Contains($env:NTLIKE_ESSAI_MOTDEPASSE)
        }
        Write-Host ([IO.File]::ReadAllText($answer) -replace '(?s)(<Value>)[^<]*(</Value>)', '$1***$2')
    }

    $wim = Join-Path $media 'sources\install.wim'
    & $dism /English /Get-ImageInfo "/ImageFile:$wim" "/Index:$Index" | Write-Host

    Write-Section "Image d'installation"
    & $dism /English /Mount-Image "/ImageFile:$wim" "/Index:$Index" "/MountDir:$mount" /ReadOnly /Quiet
    if ($LASTEXITCODE -ne 0) { throw "Montage impossible ($LASTEXITCODE)." }
    & $dism /English "/Image:$mount" /Cleanup-Image /CheckHealth | Write-Host

    $build = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $mount 'Windows\System32\ntoskrnl.exe')).ProductBuildPart
    Write-Host ("Ensembles retirés pour la version {0} : {1}" -f $build, (@(Get-RemovalBundles $options $build | ForEach-Object id) -join ', '))
    $appx = @(Get-AppxProvisionedPackage -Path $mount)
    Write-Host ('Applications provisionnées restantes ({0}) : {1}' -f $appx.Count, (($appx.DisplayName | Sort-Object) -join ', '))
    $appPatterns = @(Get-RemovalPatterns $options 'removeAppx' $build)
    Confirm-Removed 'Applications retirées' $appx $appPatterns { $_.DisplayName; $_.PackageName }
    foreach ($name in 'Microsoft.WindowsStore', 'Microsoft.BingWeather') {
        if ($name -notin @(Get-Remaining $name $appPatterns)) { Confirm-That "Application conservée : $name" { @($appx | Where-Object DisplayName -eq $name).Count -eq 1 } }
    }

    $capabilities = @(Get-WindowsCapability -Path $mount | Where-Object { "$($_.State)" -eq 'Installed' })
    Confirm-Removed 'Capacités retirées' $capabilities (Get-RemovalPatterns $options 'removeCapabilities' $build) { $_.Name }
    $packages = @(Get-WindowsPackage -Path $mount | Where-Object { "$($_.PackageState)" -eq 'Installed' })
    Confirm-Removed 'Paquets retirés' $packages (Get-RemovalPatterns $options 'removePackages' $build) { $_.PackageName }
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\SystemApps') -Directory -Force | ForEach-Object Name)
    Confirm-Removed 'Applications système retirées' $folders (Get-RemovalPatterns $options 'removeSystemApps' $build)
    $features = @(Get-WindowsOptionalFeature -Path $mount)
    Confirm-Removed 'Fonctionnalités désactivées' @($features | Where-Object { "$($_.State)" -like 'Enable*' }) (Get-RemovalPatterns $options 'disableFeatures' $build) { $_.FeatureName }
    foreach ($name in $options.features.enableFeatures) {
        Confirm-That "Fonctionnalité activée : $name" { $f = $features | Where-Object FeatureName -eq $name; if (-not $f) { "absente de l'image" } elseif ("$($f.State)" -like 'Enable*') { $true } else { "état $($f.State)" } }
    }
    $expectedDrivers = @(Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $Preset) 'Pilotes') -Recurse -Filter *.inf | ForEach-Object Name | Sort-Object -Unique)
    $drivers = @(Get-WindowsDriver -Path $mount)
    foreach ($name in $expectedDrivers) {
        Confirm-That "Pilote intégré : $name" { @($drivers | Where-Object { (Split-Path -Leaf $_.OriginalFileName) -eq $name }).Count -ge 1 }
    }

    Write-Section 'Fichiers'
    $paths = @(Get-RemovalPatterns $options 'removePaths' $build)
    $left = @($paths | Where-Object { $_ -notlike '!*' } | ForEach-Object { Get-Item -Path (Join-Path $mount $_) -Force -ErrorAction SilentlyContinue } | ForEach-Object { $_.FullName.Substring($mount.Length + 1) })
    if ($left) { Add-Check 'Fichiers et dossiers supprimés' 'ECHEC' ($left -join ', ') } else { Add-Check 'Fichiers et dossiers supprimés' 'OK' "$($paths.Count) motif(s)" }
    $inf = @(Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\INF') -Filter *.inf -File -Force | ForEach-Object Name)
    $store = @(Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\System32\DriverStore\FileRepository') -Directory -Force | ForEach-Object { $_.Name -replace '(\.inf)_.*$', '$1' })
    $inbox = @(Get-RemovalPatterns $options 'removeInboxDrivers' $build)
    Confirm-Removed "Pilotes d'origine retirés (INF)" $inf $inbox
    Confirm-Removed "Pilotes d'origine retirés (magasin)" $store $inbox
    Confirm-That "Pilote d'origine conservé : mdmgen.inf" { ('mdmgen.inf' -in $inf) -and ('mdmgen.inf' -in $store) }
    $hosts = [IO.File]::ReadAllLines((Join-Path $mount 'Windows\System32\drivers\etc\hosts'))
    foreach ($entry in $options.additions.hosts) {
        $known = @(foreach ($line in $hosts) { $words = @(($line -replace '#.*$', '').Trim() -split '\s+'); if ($words[0] -eq $entry.address) { $words | Select-Object -Skip 1 } })
        Confirm-That "Fichier hosts : $($entry.address)" { $missing = @($entry.names | Where-Object { $known -notcontains $_ }); if ($missing) { "absent : $($missing -join ', ')" } else { $true } }
    }
    $shell = New-Object -ComObject WScript.Shell
    $places = @{ publicDesktop = 'Users\Public\Desktop'; startMenu = 'ProgramData\Microsoft\Windows\Start Menu\Programs'; startup = 'ProgramData\Microsoft\Windows\Start Menu\Programs\Startup' }
    foreach ($shortcut in $options.additions.shortcuts) {
        Confirm-That "Raccourci $($shortcut.name)" {
            $folder = Join-Path $mount $places[$(if ($shortcut.location) { $shortcut.location } else { 'publicDesktop' })]
            $file = Get-ChildItem -LiteralPath $folder -File -Force | Where-Object { $_.BaseName -eq $shortcut.name }
            if (-not $file) { return "absent de $folder" }
            if ($file.Extension -eq '.url') { return $(if ([IO.File]::ReadAllText($file.FullName).Contains($shortcut.target)) { $true } else { [IO.File]::ReadAllText($file.FullName) }) }
            $link = $shell.CreateShortcut($file.FullName)
            Write-Host ('  {0} {1} ({2})' -f $link.TargetPath, $link.Arguments, $link.WorkingDirectory)
            if ((Split-Path -Leaf $link.TargetPath) -eq (Split-Path -Leaf $shortcut.target) -and "$($link.Arguments)" -eq "$($shortcut.arguments)" -and "$($link.WorkingDirectory)" -eq "$($shortcut.workingDirectory)") { $true } else { "$($link.TargetPath) $($link.Arguments)" }
        }
    }
    Confirm-That 'Police copiée' { Test-Path -LiteralPath (Join-Path $mount 'Windows\Fonts\DejaVuSansMono.ttf') }
    # Comparée après l'installation : une mise à jour de Windows peut remettre sa propre image.
    [IO.File]::WriteAllText((Join-Path $ReportDirectory 'ecran-verrouillage.txt'), "$((Get-FileHash -LiteralPath (Join-Path $mount 'Windows\Web\Screen\img100.jpg') -ErrorAction SilentlyContinue).Hash)")
    foreach ($path in 'Essai\Fichiers\lisez-moi.txt', 'Essai\Fichiers\Sous dossier\été.txt', 'Windows\Web\Essai\dossier-windows.txt', 'Essai\racine.txt',
        $(if ("$($options.postSetup.launch)" -in '', 'automatic', 'setupComplete') { 'Windows\Setup\Scripts\SetupComplete.cmd' } else { 'Windows\Setup\NTLike\Scripts\Launch.cmd' }), 'Windows\Setup\NTLike\Scripts\PostSetup.ps1', 'Windows\Setup\NTLike\Scripts\FirstLogon.ps1',
        'Windows\Setup\NTLike\Scripts\UserFirstLogon.ps1', 'Users\Default\AppData\Local\Microsoft\Windows\Shell\LayoutModification.json',
        'Essai\partout.txt', 'Essai\commande-imageMounted.txt', 'Essai\commande-registryLoaded.txt', 'Essai\commande-cmd.txt') {
        Confirm-That "L'image contient $path" { Test-Path -LiteralPath (Join-Path $mount $path) }
    }
    $payload = Join-Path $mount 'Windows\Setup\NTLike\Software'
    foreach ($software in $options.postSetup.software | Where-Object embed) {
        Confirm-That "Logiciel téléchargé pendant la construction : $($software.name)" {
            if ($software.source) { return @(Get-ChildItem -LiteralPath $payload -Recurse -File -Filter (Split-Path -Leaf ([uri]$software.source).AbsolutePath)).Count -eq 1 }
            $packages = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Filter 'ntlike-package.json' | ForEach-Object { [IO.File]::ReadAllText($_.FullName) | ConvertFrom-Json })
            $package = $packages | Where-Object id -eq $software.packageId
            if (@($package.installers).Count -ge 1) { Write-Host ('  {0} {1} : {2}' -f $package.id, $package.version, (($package.installers | ForEach-Object { "$($_.file) $($_.arguments)" }) -join ' ; ')); $true } else { "paquets trouvés : $($packages.id -join ', ')" }
        }
    }
    foreach ($script in @(Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\Setup') -Recurse -Filter *.ps1 -ErrorAction SilentlyContinue)) {
        Confirm-That "Script valide pour Windows PowerShell 5.1 : $($script.Name)" {
            $result = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "`$e=`$null;`$t=`$null;[void][System.Management.Automation.Language.Parser]::ParseFile('$($script.FullName.Replace("'", "''"))',[ref]`$t,[ref]`$e);if(`$e.Count){`$e|%{`$_.Message}}else{'valide'}"
            if ("$result" -eq 'valide') { $true } else { "$result" }
        }
    }
    Confirm-That 'Mots de passe : seulement dans des dossiers réservés à SYSTEM et aux administrateurs' {
        $exposed = foreach ($file in Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\Setup') -Recurse -File) {
            $text = [IO.File]::ReadAllText($file.FullName)
            if (-not @($env:NTLIKE_ESSAI_MOTDEPASSE, $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE | Where-Object { $_ -and $text.Contains($_) }).Count) { continue }
            $readers = @((Get-Acl -LiteralPath $file.FullName).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value } | Where-Object { $_ -notin 'S-1-5-18', 'S-1-5-32-544' })
            if ($readers) { '{0} ({1})' -f $file.FullName.Substring($mount.Length), ($readers -join ', ') } else { Write-Host "  réservé : $($file.FullName.Substring($mount.Length))" }
        }
        if ($exposed) { $exposed -join ' ; ' } else { $true }
    }

    Write-Section 'Registre hors ligne'
    $config = Join-Path $mount 'Windows\System32\config'
    Mount-Hive 'SOFTWARE' (Join-Path $config 'SOFTWARE')
    Mount-Hive 'SYSTEM' (Join-Path $config 'SYSTEM')
    Mount-Hive 'DEFAULT' (Join-Path $config 'DEFAULT')
    Mount-Hive 'PROFIL' (Join-Path $mount 'Users\Default\NTUSER.DAT')
    $script:controlSet = 'ControlSet{0:d3}' -f (Get-RawValue 'ESSAI_SYSTEM\Select' 'Current').Value
    $edition = (Get-RawValue 'ESSAI_SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'EditionID').Value
    $build = [int](Get-RawValue 'ESSAI_SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'CurrentBuildNumber').Value
    $schedule = 'ESSAI_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache'
    $tree = @(Get-TaskTree "$schedule\Tree" '')
    $taskPatterns = @(Get-RemovalPatterns $options 'removeTasks' $build)
    Write-Host "$($tree.Count) tâches planifiées restantes"
    Confirm-Removed 'Tâches retirées (arborescence)' $tree $taskPatterns { $_.Chemin }
    $known = @($tree | ForEach-Object Id)
    $orphans = @(@((Open-Key "$schedule\Tasks").GetSubKeyNames()) | ForEach-Object { [pscustomobject]@{ Id = $_; Chemin = "$((Get-RawValue "$schedule\Tasks\$_" 'Path').Value)" } } | Where-Object { $_.Id.TrimEnd([char]0) -notin $known })
    Confirm-Removed 'Tâches retirées (définitions)' $orphans $taskPatterns { $_.Chemin }
    Confirm-That 'Tâche conservée par « ! »' { @($tree | Where-Object Chemin -eq '\Microsoft\Windows\Shell\IndexerAutomaticMaintenance').Count -eq 1 }
    foreach ($set in @((Open-Key 'ESSAI_SYSTEM').GetSubKeyNames() | Where-Object { $_ -like 'ControlSet*' })) {
        Confirm-Removed "Services retirés ($set)" @((Open-Key "ESSAI_SYSTEM\$set\Services").GetSubKeyNames()) (Get-RemovalPatterns $options 'removeServices' $build)
    }
    $inboxApps = Open-Key 'ESSAI_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications'
    Confirm-Removed 'Applications système retirées (registre)' @($inboxApps.GetSubKeyNames()) (Get-RemovalPatterns $options 'removeSystemApps' $build)
    Write-Host "Édition $edition, build $build, jeu de contrôle $script:controlSet"

    $catalog = [IO.File]::ReadAllText((Join-Path $repository 'src\Ntlike.Core\Catalog\Data\tweaks.json'), $utf8) | ConvertFrom-Json
    $written = @{}
    foreach ($operation in $options.registry.operations) { $written["$($operation.key)!$($operation.name)"] = $true }
    foreach ($id in $options.registry.tweaks) {
        $tweak = $catalog.tweaks | Where-Object id -eq $id
        if (($tweak.minBuild -and $build -lt $tweak.minBuild) -or ($tweak.maxBuild -and $build -gt $tweak.maxBuild)) { Add-Check "Réglage $id" 'IGNORE' 'hors des versions concernées'; continue }
        if ($tweak.editions -and -not @($tweak.editions | Where-Object { $edition -like "$_*" -or ($_ -eq 'Client' -and $edition -notlike 'Server*') }).Count) { Add-Check "Réglage $id" 'IGNORE' 'hors des éditions concernées'; continue }
        $sets = @(, @($tweak.operations))
        foreach ($variant in @($tweak.variants)) { if ($variant -and @($variant.editions | Where-Object { $edition -like "$_*" }).Count) { $sets = @(, @($variant.operations)) + $sets } }
        @($sets[0]) | Where-Object { $_ } | ForEach-Object { $written["$($_.key)!$($_.name)"] = $true }
        $problems = @(@($sets[0]) | Where-Object { $_ } | ForEach-Object { Get-OperationProblem $_ } | Where-Object { $_ })
        if (-not $problems) { Add-Check "Réglage $id" 'OK' }
        elseif ($sets.Count -gt 1 -and -not @(@($sets[-1]) | ForEach-Object { Get-OperationProblem $_ } | Where-Object { $_ })) { Add-Check "Réglage $id" 'ECHEC' "variante générale appliquée au lieu de celle de l'édition $edition" }
        else { Add-Check "Réglage $id" 'ECHEC' ($problems -join ' ; ') }
    }
    $origin = Join-Path $output 'origine'
    if (Test-Path -LiteralPath $origin) { Show-UndoDifferences $catalog.tweaks $origin }
    # Ce que le preset écrit lui-même l'emporte sur les valeurs des ensembles.
    foreach ($bundle in Get-RemovalBundles $options $build) {
        $problems = @(@($bundle.registry) | Where-Object { $_ -and -not $written.ContainsKey("$($_.key)!$($_.name)") } | ForEach-Object { Get-OperationProblem $_ } | Where-Object { $_ })
        if ($problems) { Add-Check "Registre de l'ensemble $($bundle.id)" 'ECHEC' ($problems -join ' ; ') } elseif ($bundle.registry) { Add-Check "Registre de l'ensemble $($bundle.id)" 'OK' }
    }
    foreach ($operation in $options.registry.operations) { Confirm-That "Opération $($operation.key)!$($operation.name)" { $p = Get-OperationProblem $operation; if ($p) { $p } else { $true } } }
    Confirm-That 'Classes 32 bits de cette machine intactes' { $null -eq (Open-Key 'SOFTWARE\Classes\WOW6432Node\NTLike.Essai') }
    Confirm-That 'Service absent non créé' { $null -eq (Open-Key "ESSAI_SYSTEM\$script:controlSet\Services\ServiceAbsent") }
    $regFile = @(
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = ''; type = 'string'; data = 'valeur par défaut' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'Texte'; type = 'string'; data = 'Accents : é à ç œ € — "guillemets" et \barres\' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'Nombre'; type = 'dWord'; data = '42' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'GrandNombre'; type = 'qWord'; data = '0x1122334455667788' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'Binaire'; type = 'binary'; data = 'deadbeef' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'Extensible'; type = 'expandString'; data = '%SystemRoot%\Essai' },
        @{ key = 'HKLM\SOFTWARE\NTLike\Essai'; name = 'Liste'; type = 'multiString'; data = "un`ndeux" },
        @{ key = 'HKLM\SYSTEM\CurrentControlSet\Control\NTLikeEssai'; name = 'Systeme'; type = 'dWord'; data = '1' },
        @{ key = 'HKCU\Software\NTLike\Essai'; name = 'Utilisateur'; type = 'string'; data = 'profil par défaut' },
        @{ key = 'HKU\.DEFAULT\Software\NTLike\Essai'; name = 'EcranOuverture'; type = 'dWord'; data = '7' },
        @{ key = 'HKCR\.ntlikeessai'; name = ''; type = 'string'; data = 'NTLike.Essai' }
    )
    foreach ($item in $regFile) { Confirm-That "Fichier .reg : $($item.key)!$($item.name)" { $p = Get-OperationProblem ([pscustomobject]$item); if ($p) { $p } else { $true } } }
    $modes = @{ disabled = 4; manual = 3; automatic = 2; automaticDelayed = 2; system = 1; boot = 0 }
    foreach ($change in $options.services.changes) {
        $path = "ESSAI_SYSTEM\$script:controlSet\Services\$($change.name)"
        Confirm-That "Service $($change.name) : $($change.startMode)" {
            $start = Get-RawValue $path 'Start'
            if (-not $start) { 'service absent' }
            elseif ($start.Value -ne $modes[$change.startMode]) { "Start = $($start.Value)" }
            elseif ($change.startMode -eq 'automaticDelayed' -and (Get-RawValue $path 'DelayedAutostart').Value -ne 1) { 'DelayedAutostart absent' }
            else { $true }
        }
    }
    Confirm-Equal 'Fabricant OEM' $options.settings.oem.manufacturer (Get-RawValue 'ESSAI_SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation' 'Manufacturer').Value
    Confirm-That 'Logo OEM présent' { $logo = (Get-RawValue 'ESSAI_SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation' 'Logo').Value; $file = "$logo" -replace '^(%SystemDrive%|C:)\\', '' -replace '^%SystemRoot%', 'Windows' -replace '^%windir%', 'Windows'; if (Test-Path -LiteralPath (Join-Path $mount $file)) { $true } else { "introuvable : $logo" } }
    Confirm-Equal 'Fuseau horaire hors ligne' 'Romance Standard Time' (Get-RawValue "ESSAI_SYSTEM\$script:controlSet\Control\TimeZoneInformation" 'TimeZoneKeyName').Value

    Write-Section 'Ajouts hors ligne'
    Confirm-Equal 'Commande « registryLoaded »' 'registryLoaded' (Get-RawValue 'ESSAI_SOFTWARE\NTLike\Commande' 'Etape').Value
    $root = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, [IO.File]::ReadAllBytes((Join-Path $inputs 'Certificats\racine.cer')))
    Confirm-That 'Certificat racine' { $null -ne (Get-RawValue "ESSAI_SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates\$($root.Thumbprint)" 'Blob') }
    $rules = Open-Key "ESSAI_SYSTEM\$script:controlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules"
    foreach ($rule in $options.additions.firewallRules) {
        Confirm-That "Règle du pare-feu : $($rule.name)" { $line = @($rules.GetValueNames() | ForEach-Object { "$($rules.GetValue($_))" } | Where-Object { $_.Contains("|Name=$($rule.name)|") }); if ($line.Count -eq 1) { Write-Host "  $($line[0])"; $true } else { "$($line.Count) valeur(s)" } }
    }
    $environment = "ESSAI_SYSTEM\$script:controlSet\Control\Session Manager\Environment"
    foreach ($variable in $options.additions.environmentVariables) {
        $current = Get-RawValue $environment $variable.name
        if ($variable.mode -eq 'append') { Confirm-That "Variable $($variable.name) complétée" { if ($current.Kind -eq 'ExpandString' -and $current.Value -like '%SystemRoot%\system32;*' -and ($current.Value -split ';') -contains $variable.value) { $true } else { "$($current.Kind) : $($current.Value)" } } }
        else { Confirm-Equal "Variable $($variable.name)" $variable.value $current.Value }
    }
    foreach ($service in $options.additions.services) {
        $path = "ESSAI_SYSTEM\$script:controlSet\Services\$($service.name)"
        Confirm-That "Service créé : $($service.name)" {
            $found = 'ImagePath', 'Start', 'Type', 'ObjectName', 'DisplayName', 'DependOnService' | ForEach-Object { (Get-RawValue $path $_).Value }
            Write-Host "  $($found -join ' | ')"
            ((Get-RawValue $path 'ImagePath').Value -eq $service.commandLine) -and ((Get-RawValue $path 'Start').Value -eq $modes[$service.startMode]) -and ((Get-RawValue $path 'ObjectName').Value -eq 'NT AUTHORITY\LocalService')
        }
    }
    $fonts = Open-Key 'ESSAI_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'
    Confirm-That 'Police déclarée' { $names = @($fonts.GetValueNames() | Where-Object { "$($fonts.GetValue($_))" -eq 'DejaVuSansMono.ttf' }); if ($names.Count -eq 1) { Write-Host "  $($names[0])"; $true } else { "$($names.Count) valeur(s)" } }
    Confirm-Equal "Stratégie de l'ordinateur" 1 (Get-RawValue 'ESSAI_SOFTWARE\Policies\NTLike\Essai' 'Ordinateur').Value
    Confirm-That "Stratégies visibles dans l'éditeur (Registry.pol)" { (Test-Path -LiteralPath (Join-Path $mount 'Windows\System32\GroupPolicy\Machine\Registry.pol')) -and (Test-Path -LiteralPath (Join-Path $mount 'Windows\System32\GroupPolicy\User\Registry.pol')) }
    Dismount-Hives

    Write-Section 'Environnement de récupération'
    $winre = Join-Path $mount 'Windows\System32\Recovery\Winre.wim'
    if (@(Get-RemovalBundles $options $build | Where-Object id -eq 'windows-re').Count -eq 0) { Confirm-That 'Winre.wim est présent' { Test-Path -LiteralPath $winre } }
    if (Test-Path -LiteralPath $winre) {
        $copy = Join-Path $scratch 'Winre.wim'
        Copy-Item -LiteralPath $winre -Destination $copy -Force
        Set-ItemProperty -LiteralPath $copy -Name IsReadOnly -Value $false
        $mountRe = Join-Path $WorkDirectory 'montage-re'
        New-Item -ItemType Directory -Force -Path $mountRe | Out-Null
        & $dism /English /Mount-Image "/ImageFile:$copy" /Index:1 "/MountDir:$mountRe" /ReadOnly /Quiet
        try {
            $list = @(Get-WindowsDriver -Path $mountRe)
            foreach ($name in $expectedDrivers) { Confirm-That "Pilote dans WinRE : $name" { @($list | Where-Object { (Split-Path -Leaf $_.OriginalFileName) -eq $name }).Count -ge 1 } }
            foreach ($file in 'partout.txt', 'commande-winREMounted.txt') { Confirm-That "WinRE contient $file" { Test-Path -LiteralPath (Join-Path $mountRe "Essai\$file") } }
        }
        finally { & $dism /English /Unmount-Image "/MountDir:$mountRe" /Discard /Quiet }
    }
    & $dism /English /Unmount-Image "/MountDir:$mount" /Discard /Quiet

    if ($options.output.virtualDisk.enabled) {
        Write-Section 'Disque virtuel'
        $file = Join-Path $output 'essai.vhdx'
        Confirm-That 'Le disque virtuel existe' { Test-Path -LiteralPath $file } $file
        if (Test-Path -LiteralPath $file) {
            $number = (Mount-DiskImage -ImagePath $file -Access ReadOnly -PassThru | Get-DiskImage).Number
            try {
                $partitions = @(Get-Partition -DiskNumber $number)
                $partitions | ForEach-Object { '  {0} : {1}, {2:N0} Mo' -f $_.PartitionNumber, $_.Type, ($_.Size / 1MB) } | Write-Host
                foreach ($type in 'System', 'Reserved', 'Basic', 'Recovery') { Confirm-That "Partition $type" { @($partitions | Where-Object { "$($_.Type)" -eq $type }).Count -eq 1 } }
                Confirm-Equal 'Taille du disque virtuel (Go)' $options.output.virtualDisk.sizeGb ([Math]::Round((Get-Disk -Number $number).Size / 1GB))
            }
            finally { Dismount-DiskImage -ImagePath $file | Out-Null }
        }
    }

    Write-Section 'Images de démarrage'
    foreach ($bootIndex in 1, 2) {
        & $dism /English /Mount-Image "/ImageFile:$(Join-Path $media 'sources\boot.wim')" "/Index:$bootIndex" "/MountDir:$mount" /ReadOnly /Quiet
        if ($LASTEXITCODE -ne 0) { Add-Check "Montage de boot.wim, index $bootIndex" 'ECHEC' "code $LASTEXITCODE"; continue }
        try {
            $list = @(Get-WindowsDriver -Path $mount)
            foreach ($name in $expectedDrivers) { Confirm-That "Pilote dans boot.wim, index $bootIndex : $name" { @($list | Where-Object { (Split-Path -Leaf $_.OriginalFileName) -eq $name }).Count -ge 1 } }
            $stage = if ($bootIndex -eq 1) { 'winPEMounted' } else { 'setupMounted' }
            foreach ($file in 'partout.txt', "commande-$stage.txt") { Confirm-That "boot.wim, index $bootIndex, contient $file" { Test-Path -LiteralPath (Join-Path $mount "Essai\$file") } }
            Confirm-Equal "NTLIKE_BUILD de boot.wim, index $bootIndex" ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $mount 'Windows\System32\ntoskrnl.exe')).ProductBuildPart) $builds[$stage]
            if ($bootIndex -eq 2) {
                Mount-Hive 'SYSTEM' (Join-Path $mount 'Windows\System32\config\SYSTEM')
                foreach ($value in 'BypassTPMCheck', 'BypassSecureBootCheck', 'BypassRAMCheck', 'BypassStorageCheck', 'BypassCPUCheck') { Confirm-That "Contournement : $value" { (Get-RawValue 'ESSAI_SYSTEM\Setup\LabConfig' $value).Value -eq 1 } }
                Dismount-Hives
            }
        }
        finally { & $dism /English /Unmount-Image "/MountDir:$mount" /Discard /Quiet }
    }
}
catch { Add-Check "Déroulement du contrôle de l'image" 'ECHEC' ("{0} ({1})" -f $_.Exception.Message, $_.InvocationInfo.PositionMessage) }
finally {
    Dismount-Hives
    & $dism /English /Unmount-Image "/MountDir:$mount" /Discard /Quiet 2>$null | Out-Null
    if ($disk) { Dismount-DiskImage -ImagePath $Iso | Out-Null }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'image'))
