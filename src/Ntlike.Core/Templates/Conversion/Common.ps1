# Fonctions communes des conversions d'images de NTLike (Windows PowerShell 5.1).
# Variables attendues : $NtlState (dossier d'état : volumes des ISO et des disques ouverts).

function Write-NtlikeNotice {
    # Préfixe lu par l'exécution ; Write-Warning coupe les lignes.
    param([Parameter(Mandatory = $true)][string]$Text)
    Write-Host ('AVERTISSEMENT : ' + ($Text -replace '\s+', ' '))
}

function Get-NtlikeSourceState {
    param([Parameter(Mandatory = $true)][int]$Number)
    $file = Join-Path $NtlState ('source-' + $Number + '.json')
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $null }
    return (Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Set-NtlikeSourceState {
    param([Parameter(Mandatory = $true)][int]$Number, [Parameter(Mandatory = $true)]$State)
    New-Item -ItemType Directory -Force -Path $NtlState | Out-Null
    Set-Content -LiteralPath (Join-Path $NtlState ('source-' + $Number + '.json')) -Value (ConvertTo-Json -InputObject $State -Compress) -Encoding UTF8
}

function Resolve-NtlikeSource {
    # Chemin complet d'un fichier de la source : celui d'un ISO ou d'un disque dépend de la lettre reçue.
    param([Parameter(Mandatory = $true)][int]$Number, [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Path)
    $state = Get-NtlikeSourceState -Number $Number
    if ($null -eq $state) { return $Path }
    if (-not $state.root) { throw 'La source n''est plus ouverte : relancez la conversion.' }
    if (-not $Path) { return [string]$state.root }
    return (Join-Path ([string]$state.root) $Path)
}

function Add-NtlikeWimType {
    if ('Ntlike.WimFormat.WimContainer' -as [type]) { return }
    if ($PSVersionTable.PSEdition -eq 'Core') { Add-Type -TypeDefinition $NtlWimSource | Out-Null }
    else { Add-Type -TypeDefinition $NtlWimSource -ReferencedAssemblies 'System.Xml' | Out-Null }
}

function Get-NtlikeSplitParts {
    # Parties du jeu découpé qui commence par $Path, une par numéro ; le fichier seul s'il n'est pas découpé ou pas lisible. Celle qui porte le nom
    # attendu (<nom>.swm, <nom>2.swm…) l'emporte sur une copie, qui garde l'identifiant du jeu ; -SameName s'en tient à ces noms.
    param([Parameter(Mandatory = $true)][string]$Path, [switch]$SameName)
    try { $first = [Ntlike.WimFormat.WimContainer]::Read($Path) } catch { return @($Path) }
    if (-not $first.IsSplit) { return @($Path) }
    $stem = [System.IO.Path]::GetFileNameWithoutExtension((Split-Path -Leaf $Path))
    $parts = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath (Split-Path -Parent $Path) -Force -File | Where-Object { $_.Extension -eq '.swm' } | Sort-Object Name)) {
        try { $wim = [Ntlike.WimFormat.WimContainer]::Read($file.FullName) } catch { continue }
        if ($wim.Id -ne $first.Id) { continue }
        $expected = $stem + '.swm'
        if ($wim.Part -gt 1) { $expected = $stem + $wim.Part + '.swm' }
        if ($file.Name -eq $expected -or (-not $SameName -and -not $parts.ContainsKey($wim.Part))) { $parts[$wim.Part] = $file.FullName }
    }
    return @($parts.Keys | Sort-Object | ForEach-Object { $parts[$_] })
}
