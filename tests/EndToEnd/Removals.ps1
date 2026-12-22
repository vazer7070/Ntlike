# Ce que le preset retire, relu dans le catalogue des ensembles sans passer par le code de NTLike (à charger après Common.ps1).

$script:Bundles = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\src\Ntlike.Core\Catalog\Data\bundles.json'), (New-Object System.Text.UTF8Encoding $false)) | ConvertFrom-Json
if ($script:Bundles.PSObject.Properties['bundles']) { $script:Bundles = $script:Bundles.bundles }

# Ensembles choisis et ceux qu'ils demandent, pour cette version de Windows.
function Get-RemovalBundles($Preset, [int] $Build) {
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $seen = @{}
    foreach ($id in @($Preset.components.removeBundles)) { if ($id) { $queue.Enqueue($id) } }
    while ($queue.Count -gt 0) {
        $id = $queue.Dequeue()
        if ($seen.ContainsKey($id)) { continue }
        $seen[$id] = $true
        $bundle = $script:Bundles | Where-Object id -eq $id
        if (-not $bundle) { throw "Ensemble inconnu : $id" }
        if (($bundle.minBuild -and $Build -lt $bundle.minBuild) -or ($bundle.maxBuild -and $Build -gt $bundle.maxBuild)) { continue }
        $bundle
        foreach ($other in @($bundle.requires)) { if ($other) { $queue.Enqueue($other) } }
    }
}

# Motifs d'une liste (removeAppx, removeTasks, removeServices…) : ceux du preset, puis ceux des ensembles.
function Get-RemovalPatterns($Preset, [string] $List, [int] $Build) {
    $own = switch ($List) {
        'removeServices' { $Preset.services.remove }
        'removeInboxDrivers' { $Preset.drivers.removeInboxDrivers }
        default { $Preset.components.$List }
    }
    @(@($own) + @(Get-RemovalBundles $Preset $Build | ForEach-Object { $_.$List }) | Where-Object { $_ } | Select-Object -Unique)
}

# Éléments encore présents alors qu'un motif les retire ; « ! » conserve. Chaque élément a un ou plusieurs noms.
function Get-Remaining([object[]] $Items, [string[]] $Patterns, [scriptblock] $Names = { $_ }) {
    $remove = @($Patterns | Where-Object { $_ -notlike '!*' })
    $keep = @($Patterns | Where-Object { $_ -like '!*' } | ForEach-Object { $_.Substring(1) })
    foreach ($item in $Items) {
        $labels = @($item | ForEach-Object $Names)
        if (@($labels | Where-Object { $label = $_; @($keep | Where-Object { $label -like $_ }).Count -gt 0 }).Count -gt 0) { continue }
        if (@($labels | Where-Object { $label = $_; @($remove | Where-Object { $label -like $_ }).Count -gt 0 }).Count -gt 0) { $labels[0] }
    }
}

function Confirm-Removed([string] $Name, [object[]] $Items, [string[]] $Patterns, [scriptblock] $Names = { $_ }) {
    if (-not $Patterns) { return }
    $left = @(Get-Remaining $Items $Patterns $Names)
    if ($left.Count -eq 0) { Add-Check $Name 'OK' ('{0} motif(s)' -f $Patterns.Count) }
    else { Add-Check $Name 'ECHEC' ('{0} restant(s) : {1}' -f $left.Count, (($left | Select-Object -First 15) -join ', ')) }
}
