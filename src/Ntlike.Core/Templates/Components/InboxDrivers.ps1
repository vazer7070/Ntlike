# Pilotes fournis avec Windows : dossier du DriverStore, fichiers de Windows\INF et base de pilotes (ruches DRIVERS et SYSTEM).
$NtlSection = 'drivers'
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$windows = Join-Path $mount 'Windows'
$repository = Join-Path (Join-Path (Join-Path $windows 'System32') 'DriverStore') 'FileRepository'
$inf = Join-Path $windows 'INF'
$drivers = @{}

function Add-NtlDriver {
    param([string]$Name, [string[]]$Packages)
    # oem*.inf : pilotes tiers, retirés par DISM.
    if (-not $Name -or $Name -match '^oem\d+\.inf$') {
        return
    }
    if (-not $drivers.ContainsKey($Name)) {
        $drivers[$Name] = @()
    }
    foreach ($package in $Packages) {
        if ($package -and $drivers[$Name] -notcontains $package) {
            $drivers[$Name] += $package
        }
    }
}

# Nom d'origine et dossier des pilotes tiers : leur dossier du magasin porte lui aussi le nom du .inf d'origine.
$thirdParty = @{}
foreach ($database in $databases) {
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($database + '\DriverInfFiles')) {
        $packages = @([Ntlike.Offline.Registry]::Read($database + '\DriverInfFiles\' + $name, ''))
        if ($name -match '^oem\d+\.inf$') {
            $packages | Where-Object { $_ } | ForEach-Object { $thirdParty[$_] = $true }
        }
        else {
            Add-NtlDriver -Name $name -Packages $packages
        }
    }
}
foreach ($item in @(Get-ChildItem -LiteralPath $repository -Force -ErrorAction SilentlyContinue)) {
    if ($item.PSIsContainer -and -not $thirdParty.ContainsKey($item.Name) -and $item.Name -match '^(.+\.inf)_[^_]+_[0-9a-f]{16}$') {
        Add-NtlDriver -Name $Matches[1] -Packages @($item.Name)
    }
}

$gone = @{}
foreach ($name in @($drivers.Keys | Sort-Object)) {
    if ($null -eq (Find-NtlPattern -Set $set -Names @($name))) {
        continue
    }
    Invoke-NtlRemoval -NtlLabel $name -NtlAction {
        foreach ($package in $drivers[$name]) {
            [void](Remove-NtlItem -Path (Join-Path $repository $package))
            foreach ($database in $databases) {
                [void][Ntlike.Offline.Registry]::DeleteKey($database + '\DriverPackages\' + $package)
            }
            $gone[$package] = $true
        }
        foreach ($database in $databases) {
            [void][Ntlike.Offline.Registry]::DeleteKey($database + '\DriverInfFiles\' + $name)
        }
        [void](Remove-NtlItem -Path (Join-Path $inf $name))
        [void](Remove-NtlItem -Path (Join-Path $inf ([System.IO.Path]::ChangeExtension($name, '.pnf'))))
        foreach ($language in @(Get-ChildItem -LiteralPath $inf -Force -ErrorAction SilentlyContinue | Where-Object { $_.PSIsContainer })) {
            [void](Remove-NtlItem -Path (Join-Path $language.FullName ($name + '_loc')))
        }
        $gone[$name] = $true
    }
}

# Identifiants de matériel : une valeur par .inf ; une clé qui n'a plus aucun pilote est supprimée.
function Clear-NtlDeviceId {
    param([string]$Key)
    $children = @([Ntlike.Offline.Registry]::SubKeys($Key))
    foreach ($child in $children) {
        Clear-NtlDeviceId -Key ($Key + '\' + $child)
    }
    $found = @([Ntlike.Offline.Registry]::ValueNames($Key) | Where-Object { $gone.ContainsKey($_) })
    if ($found.Count -eq 0 -and $children.Count -eq 0) {
        return
    }
    foreach ($value in $found) {
        [void][Ntlike.Offline.Registry]::DeleteValue($Key, $value)
    }
    if (@([Ntlike.Offline.Registry]::ValueNames($Key)).Count -eq 0 -and @([Ntlike.Offline.Registry]::SubKeys($Key)).Count -eq 0) {
        [void][Ntlike.Offline.Registry]::DeleteKey($Key)
    }
}

if ($gone.Count -gt 0) {
    foreach ($database in $databases) {
        try {
            foreach ($child in [Ntlike.Offline.Registry]::SubKeys($database + '\DeviceIds')) {
                Clear-NtlDeviceId -Key ($database + '\DeviceIds\' + $child)
            }
            # Fichiers : la valeur par défaut nomme le .inf.
            foreach ($file in [Ntlike.Offline.Registry]::SubKeys($database + '\DriverFiles')) {
                $owner = [string][Ntlike.Offline.Registry]::Read($database + '\DriverFiles\' + $file, '')
                if ($owner -and $gone.ContainsKey($owner)) {
                    [void][Ntlike.Offline.Registry]::DeleteKey($database + '\DriverFiles\' + $file)
                }
            }
        }
        catch {
            Write-NtlWarning ('Base de pilotes : ' + $_.Exception.GetBaseException().Message)
        }
    }
}
Write-NtlSummary -Set $set
