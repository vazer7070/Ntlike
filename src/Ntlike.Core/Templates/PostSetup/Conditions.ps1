# =============================================================================
# Bibliothèque NTLike de post-installation : conditions et détection (Windows PowerShell 4.0 et suivants).
#
# Conditions : table générée (Architectures, Editions, MinimumBuild, MaximumBuild, Manufacturers, Models,
# ComputerKinds, ComputerNames), évaluée sur le poste ; une image unique sert ainsi à plusieurs modèles.
# Détection : table générée (Kind Msi, File, Registry ou Script), évaluée avant et après l'installation.
# =============================================================================

$script:NtlikeComputer = $null

function Test-NtlikeWildcard {
    # Comparaison entière, sans tenir compte de la casse ; seuls * et ? sont spéciaux.
    param([string]$Text, [string]$Pattern)
    $expression = '^' + [regex]::Escape($Pattern.Trim()).Replace('\*', '.*').Replace('\?', '.') + '$'
    return [regex]::IsMatch($Text.Trim(), $expression, 'IgnoreCase, CultureInvariant, Singleline')
}

function Test-NtlikeWildcardAny {
    param([string[]]$Texts, [string[]]$Patterns)
    foreach ($text in $Texts) {
        if (-not $text) { continue }
        foreach ($pattern in $Patterns) {
            if (Test-NtlikeWildcard -Text $text -Pattern $pattern) { return $true }
        }
    }

    return $false
}

function Open-NtlikeRegistryKey {
    # Clé ouverte dans la vue 32 ou 64 bits, ou $null si elle est absente. L'appelant la ferme.
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [int]$View = 64,
        [switch]$Writable
    )

    $parts = $Key.Trim().TrimEnd('\') -split '\\', 2
    $hive = switch -Regex ($parts[0].TrimEnd(':')) {
        '^(HKLM|HKEY_LOCAL_MACHINE)$' { 'LocalMachine' }
        '^(HKCU|HKEY_CURRENT_USER)$' { 'CurrentUser' }
        '^(HKCR|HKEY_CLASSES_ROOT)$' { 'ClassesRoot' }
        '^(HKU|HKEY_USERS)$' { 'Users' }
        default { throw ('Ruche inconnue : {0}' -f $parts[0]) }
    }
    $registryView = [Microsoft.Win32.RegistryView]::Registry64
    if ($View -eq 32) { $registryView = [Microsoft.Win32.RegistryView]::Registry32 }
    $root = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]$hive, $registryView)
    try {
        return $root.OpenSubKey($parts[1], [bool]$Writable)
    }
    finally {
        $root.Close()
    }
}

function Get-NtlikeRegistryValue {
    <#
    .SYNOPSIS
        Lit une clé dans la vue 32 ou 64 bits. Renvoie $null si la clé est absente, sinon une table : Exists (valeur
        présente ; $true sans nom de valeur), Data (texte) et, pour un nombre, Number (le même, sans signe).
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [AllowEmptyString()][AllowNull()]$Name,
        [int]$View = 64
    )

    $opened = Open-NtlikeRegistryKey -Key $Key -View $View
    if ($null -eq $opened) { return $null }
    try {
        if ($null -eq $Name) { return @{ Exists = $true; Data = $null } }
        $value = $opened.GetValue([string]$Name, $null)
        if ($null -eq $value) { return @{ Exists = $false; Data = $null } }
        # .NET rend en négatif un REG_DWORD à partir de 0x80000000.
        $number = $null
        if ($value -is [int]) { $number = [string][BitConverter]::ToUInt32([BitConverter]::GetBytes($value), 0) }
        elseif ($value -is [long]) { $number = [string][BitConverter]::ToUInt64([BitConverter]::GetBytes($value), 0) }
        elseif ($value -is [byte[]]) { $value = [BitConverter]::ToString($value).Replace('-', '') }
        return @{ Exists = $true; Data = (@($value) -join ';'); Number = $number }
    }
    finally {
        $opened.Close()
    }
}

function Get-NtlikeComputer {
    # Ce que les conditions comparent ; lu une seule fois.
    if ($script:NtlikeComputer) { return $script:NtlikeComputer }

    $system = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction SilentlyContinue
    $product = Get-CimInstance -ClassName Win32_ComputerSystemProduct -ErrorAction SilentlyContinue
    $chassis = @(Get-CimInstance -ClassName Win32_SystemEnclosure -ErrorAction SilentlyContinue | ForEach-Object { $_.ChassisTypes })
    $manufacturer = [string]$system.Manufacturer
    # Lenovo publie le nom commercial dans Win32_ComputerSystemProduct.Version, HP et Dell une référence dans SystemSKUNumber.
    $models = @($system.Model, $system.SystemFamily, $system.SystemSKUNumber, $product.Version, $product.Name) |
        Where-Object { $_ -and ([string]$_).Trim() } | ForEach-Object { ([string]$_).Trim() } | Select-Object -Unique
    $virtual = Test-NtlikeWildcardAny -Texts (@($manufacturer) + @($models)) -Patterns @(
        'Virtual Machine', 'VMware*', 'VirtualBox*', 'innotek*', 'QEMU*', 'KVM*', 'Xen*', 'HVM domU', 'Parallels*', 'Bochs*', 'Standard PC*', 'Google Compute Engine', 'Amazon EC2')
    $kind = 'Desktop'
    if ($virtual) { $kind = 'VirtualMachine' }
    elseif (@($chassis | Where-Object { @(8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32) -contains [int]$_ }).Count -gt 0) { $kind = 'Laptop' }
    elseif (($chassis.Count -eq 0) -and ($system.PCSystemType -eq 2)) { $kind = 'Laptop' }

    $version = 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $edition = Get-NtlikeRegistryValue -Key $version -Name 'EditionID'
    $build = Get-NtlikeRegistryValue -Key $version -Name 'CurrentBuildNumber'
    $script:NtlikeComputer = @{
        Architecture = (Get-NtlikeWingetArchitecture)
        Edition = $(if ($edition) { [string]$edition.Data } else { '' })
        Build = $(if ($build -and $build.Data) { [int]$build.Data } else { 0 })
        Manufacturer = $manufacturer
        Models = @($models)
        Kind = $kind
    }
    Write-NtlikeLog -Message ('Ordinateur : {0}, {1}, {2}, {3}, build {4}, {5}.' -f $manufacturer, (@($models) -join ' / '), $kind, $script:NtlikeComputer.Edition, $script:NtlikeComputer.Build, $script:NtlikeComputer.Architecture)
    return $script:NtlikeComputer
}

function Get-NtlikeComputerName {
    # Nom que l'ordinateur aura après son redémarrage : un renommage en attente compte déjà.
    $pending = Get-NtlikeRegistryValue -Key 'HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -Name 'ComputerName'
    if ($pending -and $pending.Data) { return [string]$pending.Data }
    return [string]$env:COMPUTERNAME
}

function Get-NtlikeUnmetCondition {
    # Première condition non remplie, en une phrase ; $null si l'élément doit être exécuté.
    param($Conditions)

    if (-not $Conditions) { return $null }
    $computer = Get-NtlikeComputer
    if ($Conditions.Architectures -and ($Conditions.Architectures -notcontains $computer.Architecture)) {
        return ('architecture {0}' -f $computer.Architecture)
    }

    if ($Conditions.Editions -and (-not (Test-NtlikeWildcardAny -Texts @($computer.Edition) -Patterns $Conditions.Editions))) {
        return ('édition {0}' -f $computer.Edition)
    }

    if (($null -ne $Conditions.MinimumBuild) -and ($computer.Build -lt $Conditions.MinimumBuild)) { return ('build {0}' -f $computer.Build) }
    if (($null -ne $Conditions.MaximumBuild) -and ($computer.Build -gt $Conditions.MaximumBuild)) { return ('build {0}' -f $computer.Build) }
    if ($Conditions.Manufacturers -and (-not (Test-NtlikeWildcardAny -Texts @($computer.Manufacturer) -Patterns $Conditions.Manufacturers))) {
        return ('fabricant {0}' -f $computer.Manufacturer)
    }

    if ($Conditions.Models -and (-not (Test-NtlikeWildcardAny -Texts $computer.Models -Patterns $Conditions.Models))) {
        return ('modèle {0}' -f ($computer.Models -join ' / '))
    }

    if ($Conditions.ComputerKinds -and ($Conditions.ComputerKinds -notcontains $computer.Kind)) { return ('type d''ordinateur {0}' -f $computer.Kind) }
    if ($Conditions.ComputerNames) {
        $name = Get-NtlikeComputerName
        if (-not (Test-NtlikeWildcardAny -Texts @($name) -Patterns $Conditions.ComputerNames)) { return ('nom {0}' -f $name) }
    }

    return $null
}

function Test-NtlikeConditions {
    # Renvoie $true si l'élément doit être exécuté ; sinon l'étape est notée « ignorée ».
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    $unmet = Get-NtlikeUnmetCondition -Conditions $Item.Conditions
    if ($null -eq $unmet) { return $true }
    Set-NtlikeStepStatus -Status 'Skipped' -Message ('condition non remplie : {0}' -f $unmet)
    Write-NtlikeLog -Message ('Ignoré, condition non remplie : {0}.' -f $unmet)
    return $false
}

function ConvertTo-NtlikeVersion {
    # Nombres d'une version (« 24.08 », « 1, 2, 0, 5 », « v3.1-beta ») ; une partie absente vaut 0.
    param([string]$Text)
    $numbers = @(0, 0, 0, 0, 0, 0)
    $index = 0
    foreach ($match in [regex]::Matches([string]$Text, '\d+')) {
        if ($index -ge $numbers.Count) { break }
        $numbers[$index] = [decimal]$match.Value
        $index++
    }

    return , $numbers
}

function Test-NtlikeMinimumVersion {
    param([string]$Actual, [string]$Minimum)
    if (-not $Minimum) { return $true }
    if (-not [regex]::IsMatch([string]$Actual, '\d')) { return $false }
    $left = ConvertTo-NtlikeVersion -Text $Actual
    $right = ConvertTo-NtlikeVersion -Text $Minimum
    for ($i = 0; $i -lt $left.Count; $i++) {
        if ($left[$i] -gt $right[$i]) { return $true }
        if ($left[$i] -lt $right[$i]) { return $false }
    }

    return $true
}

function Get-NtlikeFileVersion {
    param([string]$Path)
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    return ('{0}.{1}.{2}.{3}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
}

function Invoke-NtlikeDetectionScript {
    # Processus distinct : un « exit » du script n'arrête pas la post-installation.
    param([string]$Text)
    $file = Join-Path $env:TEMP ('ntlike-detection-{0}.ps1' -f [Guid]::NewGuid().ToString('N'))
    try {
        [System.IO.File]::WriteAllText($file, $Text, $script:NtlikeUtf8Bom)
        # Avec « Stop », Windows PowerShell 5.1 arrêterait l'appel à la première ligne écrite sur la sortie d'erreur, même ignorée.
        $ErrorActionPreference = 'Continue'
        $output = & (Get-NtlikePowerShellPath) -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $file 2>$null
        $code = $LASTEXITCODE
        $lines = @($output | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
        return (($code -eq 0) -and ($lines.Count -gt 0) -and ($lines[-1] -ne 'False'))
    }
    finally {
        Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    }
}

function Test-NtlikeDetection {
    # Vrai si le logiciel est présent (avec la version minimale demandée).
    param([Parameter(Mandatory = $true)][hashtable]$Detection)

    switch ($Detection.Kind) {
        'Msi' {
            $key = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + $Detection.ProductCode
            foreach ($place in @(@('HKLM', 64), @('HKLM', 32), @('HKCU', 64))) {
                $found = Get-NtlikeRegistryValue -Key ($place[0] + '\' + $key) -Name 'DisplayVersion' -View $place[1]
                if ($found -and (Test-NtlikeMinimumVersion -Actual $found.Data -Minimum $Detection.MinimumVersion)) { return $true }
            }

            return $false
        }
        'File' {
            $path = [Environment]::ExpandEnvironmentVariables($Detection.Path)
            if (-not (Test-Path -LiteralPath $path)) { return $false }
            if (-not $Detection.MinimumVersion) { return $true }
            return (Test-NtlikeMinimumVersion -Actual (Get-NtlikeFileVersion -Path $path) -Minimum $Detection.MinimumVersion)
        }
        'Registry' {
            $found = Get-NtlikeRegistryValue -Key $Detection.Key -Name $Detection.Name -View $Detection.View
            if ((-not $found) -or (-not $found.Exists)) { return $false }
            $actual = $(if ($found.Number) { $found.Number } else { $found.Data })
            $expected = $Detection.Data
            if ($found.Number -and ($expected -match '^0x[0-9a-f]{1,16}$')) { $expected = [string][Convert]::ToUInt64($expected, 16) }
            if (($null -ne $expected) -and (@($found.Data, $actual) -notcontains $expected)) { return $false }
            return (Test-NtlikeMinimumVersion -Actual $actual -Minimum $Detection.MinimumVersion)
        }
        'Script' {
            return (Invoke-NtlikeDetectionScript -Text $Detection.Script)
        }
        default {
            throw ('Détection inconnue : {0}' -f $Detection.Kind)
        }
    }
}
