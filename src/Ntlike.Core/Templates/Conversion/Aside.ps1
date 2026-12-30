# Mise en place d'un résultat : ce qu'il remplace attend dans <résultat>.ntlike-ancien, hors du dossier de travail, avec la liste de ce qui bouge.
# Une annulation ou la conversion suivante y retrouve l'original.

function Get-NtlikeAsideFolder {
    param([Parameter(Mandatory = $true)][string]$Place)
    $parent = Split-Path -Parent $Place
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) { return }
    $name = [regex]::Escape((Split-Path -Leaf $Place) + '.ntlike-ancien')
    Get-ChildItem -LiteralPath $parent -Force -Directory | Where-Object { $_.Name -match ('^' + $name + '(-\d+)?$') } | Sort-Object Name | ForEach-Object { $_.FullName }
}

function Read-NtlikeAsideList {
    # Liste de ce qui bouge ; $null si elle manque ou ne se lit pas.
    param([Parameter(Mandatory = $true)][string]$Aside)
    $file = Join-Path $Aside 'ntlike-liste.json'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $null }
    try { return (Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}

function Test-NtlikePlaced {
    # L'élément qui est à cette place est celui de la conversion : il a quitté le dossier de travail, et n'a pas changé depuis.
    param([Parameter(Mandatory = $true)]$Item)
    if ((Test-Path -LiteralPath $Item.from) -or -not (Test-Path -LiteralPath $Item.path)) { return $false }
    if ($Item.folder) { return $true }
    $file = Get-Item -LiteralPath $Item.path -Force
    return -not $file.PSIsContainer -and [string]$file.Length -eq $Item.length -and [string]$file.LastWriteTimeUtc.Ticks -eq $Item.time
}

function Clear-NtlikeAside {
    # Efface ce qui a été remplacé, la liste en dernier : une coupure ici ne ferait pas croire à un remplacement incomplet.
    param([Parameter(Mandatory = $true)][string]$Aside)
    try {
        foreach ($child in @(Get-ChildItem -LiteralPath $Aside -Force | Where-Object { 'ntlike-liste.json', 'ntlike-complet' -notcontains $_.Name })) { Remove-Item -LiteralPath $child.FullName -Recurse -Force -ErrorAction Stop }
        foreach ($name in 'ntlike-liste.json', 'ntlike-complet') {
            $file = Join-Path $Aside $name
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force -ErrorAction Stop }
        }
        Remove-Item -LiteralPath $Aside -Force -ErrorAction Stop
    }
    catch { Write-NtlikeNotice ('L''ancien résultat n''a pas pu être effacé : {0} ({1})' -f $Aside, $_.Exception.Message) }
}

function Restore-NtlikeOriginal {
    # Remet ce qu'une mise en place inachevée a déplacé ; achevée, il n'en reste que l'ancien résultat à effacer.
    param([Parameter(Mandatory = $true)][string]$Place)
    foreach ($aside in @(Get-NtlikeAsideFolder -Place $Place)) {
        $list = Read-NtlikeAsideList -Aside $aside
        if ($null -eq $list) {
            # Rien ne bouge avant que la liste soit écrite.
            if (@(Get-ChildItem -LiteralPath $aside -Force | Where-Object { 'ntlike-liste.json', 'ntlike-liste.tmp', 'ntlike-complet' -notcontains $_.Name }).Count -eq 0) { Remove-Item -LiteralPath $aside -Recurse -Force }
            else { Write-NtlikeNotice ('Des fichiers mis de côté restent dans ' + $aside) }
            continue
        }
        $old = @($list.old | Where-Object { $_ })
        $new = @($list.new | Where-Object { $_ })
        $done = Test-Path -LiteralPath (Join-Path $aside 'ntlike-complet')
        if (-not $done) {
            $done = @($new | Where-Object { -not (Test-NtlikePlaced -Item $_) }).Count -eq 0 -and @($old | Where-Object { -not (Test-Path -LiteralPath (Join-Path $aside $_.kept)) }).Count -eq 0
        }
        if ($done) { Clear-NtlikeAside -Aside $aside; continue }
        foreach ($item in $new) {
            if (@($old | Where-Object { $_.path -eq $item.path }).Count -eq 0 -and (Test-NtlikePlaced -Item $item)) { Remove-Item -LiteralPath $item.path -Recurse -Force -ErrorAction Stop }
        }
        $left = $false
        foreach ($item in $old) {
            $kept = Join-Path $aside $item.kept
            if (-not (Test-Path -LiteralPath $kept)) { continue }
            if (Test-Path -LiteralPath $item.path) {
                if (@($new | Where-Object { $_.path -eq $item.path -and (Test-NtlikePlaced -Item $_) }).Count -eq 0) {
                    # Mis là par quelqu'un d'autre depuis : les deux restent.
                    Write-NtlikeNotice ('{0} a été remplacé entre-temps : l''original reste dans {1}' -f $item.path, $aside)
                    $left = $true
                    continue
                }
                Remove-Item -LiteralPath $item.path -Recurse -Force -ErrorAction Stop
            }
            Move-Item -LiteralPath $kept -Destination $item.path -ErrorAction Stop
            Write-Host ('Original remis : ' + $item.path)
        }
        Remove-Item -LiteralPath (Join-Path $aside 'ntlike-liste.json') -Force
        if (-not $left) { Remove-Item -LiteralPath $aside -Recurse -Force }
    }
}

function Set-NtlikeResult {
    # $Old : chemins remplacés. $New : paires (chemin de travail, chemin définitif). Tout prend sa place, ou rien.
    param([Parameter(Mandatory = $true)][string]$Place, [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Old, [Parameter(Mandatory = $true)][object[]]$New)
    $aside = $Place + '.ntlike-ancien'
    for ($n = 2; Test-Path -LiteralPath $aside; $n++) { $aside = '{0}.ntlike-ancien-{1}' -f $Place, $n }
    $list = [pscustomobject]@{
        old = @($Old | ForEach-Object { [pscustomobject]@{ kept = (Split-Path -Leaf $_); path = $_ } })
        new = @($New | ForEach-Object {
            $item = Get-Item -LiteralPath $_[0] -Force
            $length = ''
            if (-not $item.PSIsContainer) { $length = [string]$item.Length }
            [pscustomobject]@{ from = $_[0]; path = $_[1]; folder = [bool]$item.PSIsContainer; length = $length; time = [string]$item.LastWriteTimeUtc.Ticks }
        })
    }
    try {
        New-Item -ItemType Directory -Path $aside -ErrorAction Stop | Out-Null
        # La liste est sur le disque, entière, avant que rien ne bouge.
        $bytes = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $list -Depth 4 -Compress))
        $stream = [System.IO.File]::Open((Join-Path $aside 'ntlike-liste.tmp'), 'Create', 'Write', 'None')
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        Move-Item -LiteralPath (Join-Path $aside 'ntlike-liste.tmp') -Destination (Join-Path $aside 'ntlike-liste.json') -ErrorAction Stop
        # Chaque nouveau suit aussitôt l'ancien du même nom ; les autres anciens partent à la fin.
        $moved = @()
        foreach ($item in $list.new) {
            foreach ($previous in @($list.old | Where-Object { $_.path -eq $item.path })) {
                Move-Item -LiteralPath $previous.path -Destination (Join-Path $aside $previous.kept) -ErrorAction Stop
                $moved += $previous.path
            }
            Move-Item -LiteralPath $item.from -Destination $item.path -ErrorAction Stop
        }
        foreach ($previous in @($list.old | Where-Object { $moved -notcontains $_.path })) { Move-Item -LiteralPath $previous.path -Destination (Join-Path $aside $previous.kept) -ErrorAction Stop }
        Set-Content -LiteralPath (Join-Path $aside 'ntlike-complet') -Value '' -ErrorAction Stop
    }
    catch {
        $reason = $_.Exception.Message
        try { Restore-NtlikeOriginal -Place $Place }
        catch { throw ('Le résultat n''a pas pris sa place : {0} L''original reste dans {1} ({2})' -f $reason, $aside, $_.Exception.Message) }
        throw ('Le résultat n''a pas pris sa place, rien n''a changé : ' + $reason)
    }
    Clear-NtlikeAside -Aside $aside
}
