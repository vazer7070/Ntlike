# Anciennes versions d'applications : ni inscrites, ni membres d'un ensemble inscrit, ni nécessaires à une application inscrite.
# La version du paquet principal n'est pas celle de l'ensemble (.msixbundle) : seul son manifeste dit de quoi il est fait.
$store = $software + '\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore'
$folder = Join-Path (Join-Path $mount 'Program Files') 'WindowsApps'
$repository = $mount
foreach ($part in @('ProgramData', 'Microsoft', 'Windows', 'AppRepository')) {
    $repository = Join-Path $repository $part
}

# Nom complet : identité_version_architecture_ressource_éditeur.
function ConvertFrom-NtlPackageName {
    param([string]$Name)
    if ($Name -notmatch '^([^_]+)_([0-9.]+)_([^_]*)_([^_]*)_([0-9a-z]{13})$') {
        return $null
    }
    return @{ Name = $Name; Identity = $Matches[1]; Version = [version]$Matches[2]; Architecture = $Matches[3]; Resource = $Matches[4]; Publisher = $Matches[5]; Family = $Matches[1] + '_' + $Matches[5] }
}

function Read-NtlManifest {
    param([string]$Path)
    try {
        $document = New-Object System.Xml.XmlDocument
        $document.XmlResolver = $null
        $document.LoadXml([System.IO.File]::ReadAllText($Path))
        return $document.DocumentElement
    }
    catch {
        return $null
    }
}

$folders = @{}
foreach ($item in @(Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue)) {
    if ($item.PSIsContainer -and -not (Test-NtlLink $item)) {
        $package = ConvertFrom-NtlPackageName -Name $item.Name
        if ($null -ne $package) {
            $folders[$item.Name] = $package
        }
    }
}

# Applications inscrites : la version la plus haute de chacune, si son dossier est là.
$needed = @{}
$stale = @{}
$doubtful = @{}
$registered = @{}
$groups = @{}
foreach ($name in [Ntlike.Offline.Registry]::SubKeys($store + '\Applications')) {
    $package = ConvertFrom-NtlPackageName -Name $name
    if ($null -eq $package) {
        continue
    }
    $key = $package['Family'] + '_' + $package['Architecture'] + '_' + $package['Resource']
    $groups[$key] = @($groups[$key] | Where-Object { $_ }) + $package
    $registered[$package['Family']] = $true
}
foreach ($key in @($groups.Keys)) {
    $versions = @($groups[$key] | Sort-Object -Property { $_['Version'] } -Descending)
    $current = $versions[0]
    $needed[$current['Name']] = $true
    $path = Join-Path $folder $current['Name']
    $members = $null
    if ($current['Resource'] -eq '~') {
        $manifest = Read-NtlManifest -Path (Join-Path (Join-Path $path 'AppxMetadata') 'AppxBundleManifest.xml')
        if ($null -ne $manifest) {
            $members = @($manifest.GetElementsByTagName('*') | Where-Object { $_.LocalName -eq 'Package' -and $_.GetAttribute('Version') } | ForEach-Object {
                $architecture = $_.GetAttribute('Architecture')
                if (-not $architecture) {
                    $architecture = 'neutral'
                }
                $current['Identity'] + '_' + $_.GetAttribute('Version') + '_' + $architecture + '_' + $_.GetAttribute('ResourceId') + '_' + $current['Publisher']
            })
        }
    }
    elseif (Test-Path -LiteralPath (Join-Path $path 'AppxManifest.xml')) {
        $members = @($current['Name'])
    }
    # Contenu inconnu, ou application pas encore complète : rien de sa famille n'est touché.
    if ($null -eq $members -or @($members | Where-Object { $folders.ContainsKey($_) }).Count -eq 0) {
        $doubtful[$current['Family']] = $true
        continue
    }
    foreach ($member in $members) {
        $needed[$member] = $true
    }
    foreach ($old in @($versions | Select-Object -Skip 1)) {
        $stale[$old['Name']] = $old
    }
}

# Bibliothèques et applications des utilisateurs de l'image.
foreach ($name in [Ntlike.Offline.Registry]::SubKeys($store + '\Applications')) {
    if (-not $stale.ContainsKey($name)) {
        foreach ($library in [Ntlike.Offline.Registry]::SubKeys($store + '\Applications\' + $name)) {
            $needed[$library] = $true
        }
    }
}
foreach ($key in [Ntlike.Offline.Registry]::SubKeys($store)) {
    if ($key -like 'S-1-*') {
        foreach ($name in [Ntlike.Offline.Registry]::SubKeys($store + '\' + $key)) {
            $needed[$name] = $true
            $package = ConvertFrom-NtlPackageName -Name $name
            if ($null -ne $package) {
                $doubtful[$package['Family']] = $true
            }
        }
    }
}

$unused = @{}
foreach ($name in @($stale.Keys)) {
    if (-not $doubtful.ContainsKey($stale[$name]['Family'])) {
        $unused[$name] = $stale[$name]
    }
}
foreach ($package in @($folders.Values)) {
    if ($needed.ContainsKey($package['Name']) -or $doubtful.ContainsKey($package['Family'])) {
        continue
    }
    if (-not $registered.ContainsKey($package['Family'])) {
        # Bibliothèque : une version plus récente de même architecture doit la remplacer.
        $newer = @($folders.Values | Where-Object {
            $_['Family'] -eq $package['Family'] -and $_['Architecture'] -eq $package['Architecture'] -and $_['Resource'] -eq $package['Resource'] -and $_['Version'] -gt $package['Version']
        })
        if ($newer.Count -eq 0) {
            continue
        }
    }
    $unused[$package['Name']] = $package
}

foreach ($name in @($unused.Keys | Sort-Object)) {
    $family = $unused[$name]['Family']
    Invoke-NtlRemoval -NtlLabel $name -NtlAction {
        [void](Remove-NtlItem -Path (Join-Path $folder $name))
        [void](Remove-NtlItem -Path (Join-Path (Join-Path $repository 'Packages') $name))
        [void](Remove-NtlItem -Path (Join-Path $repository ($name + '.xml')))
        [void][Ntlike.Offline.Registry]::DeleteKey($store + '\Applications\' + $name)
        [void][Ntlike.Offline.Registry]::DeleteKey($store + '\Staged\' + $family + '\' + $name)
    }
}
if ($unused.Count -eq 0) {
    Write-NtlLine 'Aucune ancienne version d''application.'
}
