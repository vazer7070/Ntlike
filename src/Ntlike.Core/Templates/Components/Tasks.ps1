# Tâches planifiées : fichier XML de System32\Tasks et clés TaskCache. L'une des deux inscriptions peut manquer.
$NtlSection = 'tasks'
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$cache = $software + '\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache'
$folder = Join-Path (Join-Path (Join-Path $mount 'Windows') 'System32') 'Tasks'
$tasks = @{}

function Add-NtlTreeTask {
    param([string]$Path)
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($cache + '\Tree' + $Path)) {
        $child = $Path + '\' + $name
        $id = [string][Ntlike.Offline.Registry]::Read($cache + '\Tree' + $child, 'Id')
        if ($id) {
            $tasks[$child] = $id
        }
        Add-NtlTreeTask -Path $child
    }
}

function Add-NtlFileTask {
    param([string]$Path, [string]$Directory)
    foreach ($item in @(Get-ChildItem -LiteralPath $Directory -Force -ErrorAction SilentlyContinue)) {
        $child = $Path + '\' + $item.Name
        if (-not $item.PSIsContainer) {
            if (-not $tasks.ContainsKey($child)) {
                $tasks[$child] = ''
            }
        }
        elseif (-not (Test-NtlLink $item)) {
            Add-NtlFileTask -Path $child -Directory $item.FullName
        }
    }
}

function Get-NtlTaskFile {
    param([string]$Path)
    $file = $folder
    foreach ($part in $Path.Trim('\') -split '\\') {
        $file = Join-Path $file $part
    }
    return $file
}

Add-NtlTreeTask -Path ''
Add-NtlFileTask -Path '' -Directory $folder
$parents = @{}
foreach ($path in @($tasks.Keys | Sort-Object)) {
    if ($null -eq (Find-NtlPattern -Set $set -Names @($path, $path.TrimStart('\')))) {
        continue
    }
    Invoke-NtlRemoval -NtlLabel $path -NtlAction {
        $id = $tasks[$path]
        [void](Remove-NtlItem -Path (Get-NtlTaskFile $path))
        if ($id -match '^\{[0-9A-Fa-f-]+\}$') {
            foreach ($list in @('Plain', 'Logon', 'Boot', 'Maintenance', 'Tasks')) {
                [void][Ntlike.Offline.Registry]::DeleteKey($cache + '\' + $list + '\' + $id)
            }
        }
        [void][Ntlike.Offline.Registry]::DeleteKey($cache + '\Tree' + $path)
        $parent = $path.Substring(0, $path.LastIndexOf('\'))
        while ($parent) {
            $parents[$parent] = $true
            $parent = $parent.Substring(0, $parent.LastIndexOf('\'))
        }
    }
}

# Dossiers devenus vides, du plus profond au moins profond.
foreach ($parent in @($parents.Keys | Sort-Object -Property Length -Descending)) {
    try {
        $directory = Get-NtlTaskFile $parent
        if ((Test-Path -LiteralPath $directory) -and @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) {
            [void](Remove-NtlItem -Path $directory)
        }
        $node = $cache + '\Tree' + $parent
        if (@([Ntlike.Offline.Registry]::SubKeys($node)).Count -eq 0 -and -not [Ntlike.Offline.Registry]::Read($node, 'Id')) {
            [void][Ntlike.Offline.Registry]::DeleteKey($node)
        }
    }
    catch {
        Write-NtlWarning ($parent + ' : ' + $_.Exception.GetBaseException().Message)
    }
}
Write-NtlSummary -Set $set
