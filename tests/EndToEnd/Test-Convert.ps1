<#
.SYNOPSIS
  Convertit, modifie et réunit de vraies images Windows, et relit chaque résultat avec DISM, sans NTLike.
.DESCRIPTION
  1. ISO vers WIM, puis édition copiée, renommée, décrite et supprimée. Un fichier déjà là n'est pas remplacé sans --force.
  2. WIM vers ESD, coupée une fois : rien ne doit rester. Puis ESD vers SWM, et SWM vers WIM.
  3. L'ISO réunie avec elle-même dans un support, dont l'image est ensuite découpée sur place.
  4. WIM vers un disque virtuel, et disque virtuel vers WIM.
  Chaque image relue doit avoir le nombre d'éditions, les noms, la version, l'identifiant et le contenu de celle de l'ISO.
  Quarante minutes, un quart d'heure avec -Quick. Quatre fois la taille de l'ISO. Console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Quick
  Sans ESD, SWM ni disque virtuel.
.EXAMPLE
  .\Test-Convert.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\conversion
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-conversion',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$workspace = Join-Path $WorkDirectory 'espace'
$first = Join-Path $WorkDirectory 'origine.wim'
$edited = Join-Path $WorkDirectory 'atelier.wim'
$archive = Join-Path $WorkDirectory 'atelier.esd'
$split = Join-Path $WorkDirectory 'atelier.swm'
$back = Join-Path $WorkDirectory 'retour.wim'
$media = Join-Path $WorkDirectory 'support'
$disk = Join-Path $WorkDirectory 'atelier.vhdx'
$captured = Join-Path $WorkDirectory 'capture.wim'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

function Get-Letter($Mounted) {
    foreach ($attempt in 1..20) {
        $letter = "$($Mounted | Get-Volume -ErrorAction SilentlyContinue | ForEach-Object DriveLetter)".Trim([char[]] @(0, 32))
        if ($letter) { return $letter }
        Start-Sleep -Milliseconds 500
    }
    throw "Aucune lettre de lecteur pour $Image"
}

# Une conversion : son code, et l'absence de tout reste à côté du résultat.
function Convert-Image([string] $Name, [string[]] $Arguments, [string] $Result, [int] $Expected = 0) {
    $answer = Invoke-Program (@('image') + $Arguments + @('--workspace', $workspace, '--yes'))
    Confirm-Equal "$Name : code" $Expected $answer.Code
    if ($answer.Code -ne $Expected) {
        Write-Host $answer.Text
        foreach ($log in Get-ChildItem -Path (Join-Path $workspace 'Logs\ntlike-*.log') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1) { Get-Content -LiteralPath $log.FullName -Tail 80 -Encoding UTF8 | Write-Host }
        throw "$Name : code $($answer.Code)"
    }
    $answer
    if ($Result) { Confirm-NoRemains $Name $Result }
}

function Confirm-NoRemains([string] $Name, [string] $Result) {
    $remains = @("$Result.ntlike") + @(Get-ChildItem -LiteralPath (Split-Path -Parent $Result) -Force | Where-Object Name -match '\.ntlike(-ancien(-\d+)?)?$' | ForEach-Object FullName) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique
    Confirm-None "$Name : aucun reste" @($remains) 1 'dossier'
}

# Ce que DISM dit d'une image, édition par édition.
function Read-Edition([string] $File) {
    foreach ($entry in Get-WindowsImage -ImagePath $File) {
        $detail = Get-WindowsImage -ImagePath $File -Index $entry.ImageIndex
        [pscustomobject]@{
            Name = $detail.ImageName; Description = $detail.ImageDescription; Bytes = [long]$detail.ImageSize; Files = [long]$detail.FileCount
            Folders = [long]$detail.DirectoryCount; Identity = '{0} {1} {2} {3}' -f $detail.Architecture, $detail.EditionId, $detail.Version, ($detail.Languages -join ',')
        }
    }
}

# Noms attendus, et même Windows que celui de l'ISO.
function Confirm-Image([string] $Name, [string] $File, [string[]] $Names, [switch] $Captured) {
    $editions = @(Read-Edition $File)
    Confirm-Equal "$Name : éditions" ($Names -join ' | ') ($editions.Name -join ' | ')
    $wrong = foreach ($edition in $editions) {
        if ($edition.Identity -ne $script:origin.Identity) { "$($edition.Name) : $($edition.Identity) au lieu de $($script:origin.Identity)" }
        if ($Captured) {
            # Un disque a reçu en plus le magasin de démarrage et ce que Windows y range : un centième d'écart au plus.
            if ([Math]::Abs($edition.Files - $script:origin.Files) -gt $script:origin.Files / 100) { "$($edition.Name) : $($edition.Files) fichiers au lieu de $($script:origin.Files)" }
        }
        elseif ("$($edition.Files) $($edition.Folders) $($edition.Bytes)" -ne "$($script:origin.Files) $($script:origin.Folders) $($script:origin.Bytes)") {
            "$($edition.Name) : $($edition.Files) fichiers, $($edition.Folders) dossiers, $($edition.Bytes) octets au lieu de $($script:origin.Files), $($script:origin.Folders), $($script:origin.Bytes)"
        }
    }
    Confirm-None "$Name : même Windows que l'ISO" @($wrong) $editions.Count 'édition(s)'
}

# Arborescence d'une image, telle que DISM la donne.
function Get-ContentHash([string] $File, [int] $ImageIndex) {
    $text = (Get-WindowsImageContent -ImagePath $File -Index $ImageIndex | Sort-Object) -join "`n"
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))) } finally { $sha.Dispose() }
}

try {
    Assert-Input

    Invoke-Part 'ISO vers WIM' {
        $mounted = Mount-DiskImage -ImagePath $Image -PassThru
        try {
            $letter = Get-Letter $mounted
            $source = Get-ChildItem -LiteralPath "${letter}:\sources" -File | Where-Object Name -match '^install\.(wim|esd|swm)$' | Select-Object -First 1
            $script:origin = @(Read-Edition $source.FullName)[$Index - 1]
            $script:tree = Get-ContentHash $source.FullName $Index
            $script:boot = (Get-FileHash -LiteralPath "${letter}:\sources\boot.wim").Hash
        }
        finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
        Write-Host ($script:origin | Format-List | Out-String)
        $null = Convert-Image 'ISO vers WIM' @('convert', $Image, '-o', $first, '--index', "$Index") $first
        Confirm-Image 'ISO vers WIM' $first @($script:origin.Name)
        Confirm-Equal "ISO vers WIM : même arborescence" $script:tree (Get-ContentHash $first 1)
        Confirm-That 'ISO démontée' { -not (Get-DiskImage -ImagePath $Image).Attached }

        $written = (Get-Item -LiteralPath $first).LastWriteTimeUtc
        $answer = Convert-Image 'Fichier déjà là' @('convert', $Image, '-o', $first, '--index', "$Index") '' 3
        Confirm-That 'Fichier déjà là : code du refus' { $answer.Errors -match 'NTL-IMG-004' -or $answer.Text -match 'NTL-IMG-004' }
        Confirm-Equal 'Fichier déjà là : intact' $written (Get-Item -LiteralPath $first).LastWriteTimeUtc
        $script:converted = $true
    }

    Invoke-Part "Éditions d'un fichier" -Possible ([bool]$script:converted) {
        # Accents et apostrophe : ils passent par le XML de l'image et par la ligne de commande de DISM.
        $null = Convert-Image 'Copie et renommage sur place' @('edit', $first, '--name', '1=Référence', '--describe', "1=Poste de l'atelier, été", '--duplicate', "1=Atelier d'Étienne") $first
        Confirm-Image 'Copie et renommage sur place' $first @('Référence', "Atelier d'Étienne")
        Confirm-Equal 'Description relue' "Poste de l'atelier, été" @(Read-Edition $first)[0].Description
        $null = Convert-Image 'Ordre et suppression, dans une copie' @('edit', $first, '--delete', '1', '-o', $edited) $edited
        Confirm-Image 'Ordre et suppression, dans une copie' $edited @("Atelier d'Étienne")
        Confirm-Image "L'original garde ses éditions" $first @('Référence', "Atelier d'Étienne")
        Remove-Item -LiteralPath $first -Force
        $script:changed = $true
    }

    if (-not $Quick) {
        Invoke-Part 'WIM vers ESD, coupée puis refaite' -Possible ([bool]$script:changed) {
            $clock = Get-Date
            $process = Start-Process -FilePath $Program -ArgumentList ('image convert "{0}" -o "{1}" --workspace "{2}" --yes' -f $edited, $archive, $workspace) -PassThru -WindowStyle Hidden
            foreach ($attempt in 1..240) {
                if ($process.HasExited -or (Test-Path -LiteralPath "$archive.ntlike\*")) { break }
                Start-Sleep -Milliseconds 500
            }
            Start-Sleep -Seconds 10
            Confirm-That 'Conversion en cours au moment de la coupure' { -not $process.HasExited }
            if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
            Start-Sleep -Seconds 3
            Confirm-None 'DISM arrêté avec NTLike' @(Get-Process -Name 'dism', 'dismhost' -ErrorAction SilentlyContinue | Where-Object { try { $_.StartTime -ge $clock } catch { $false } } | ForEach-Object ProcessName) 1 'conversion'
            Confirm-That 'Aucun résultat à moitié écrit' { -not (Test-Path -LiteralPath $archive) }
            Confirm-Image 'Source intacte' $edited @("Atelier d'Étienne")

            $null = Convert-Image 'WIM vers ESD' @('convert', $edited, '-o', $archive) $archive
            Confirm-Image 'WIM vers ESD' $archive @("Atelier d'Étienne")
            Write-Host ('{0:N2} Go en WIM, {1:N2} Go en ESD' -f ((Get-Item -LiteralPath $edited).Length / 1GB), ((Get-Item -LiteralPath $archive).Length / 1GB))
            $script:compressed = $true
        }

        Invoke-Part 'ESD vers SWM, puis SWM vers WIM' -Possible ([bool]$script:compressed) {
            $null = Convert-Image 'ESD vers SWM' @('convert', $archive, '-o', $split, '--part-size', '1500') $split
            $parts = @(Get-ChildItem -LiteralPath $WorkDirectory -Filter 'atelier*.swm')
            Confirm-That 'Parties de 1500 Mo au plus' { $parts.Count -gt 1 -and -not @($parts | Where-Object Length -gt 1501MB).Count } (($parts | ForEach-Object { '{0} {1:N0} Mo' -f $_.Name, ($_.Length / 1MB) }) -join ', ')
            Remove-Item -LiteralPath $archive -Force
            # La deuxième partie suffit à désigner le jeu.
            $null = Convert-Image 'SWM vers WIM' @('convert', (Join-Path $WorkDirectory 'atelier2.swm'), '-o', $back) $back
            Confirm-Image 'SWM vers WIM' $back @("Atelier d'Étienne")
            Confirm-Equal 'Même arborescence après trois conversions' $script:tree (Get-ContentHash $back 1)
            $parts | Remove-Item -Force
            Remove-Item -LiteralPath $back -Force
        }

        Invoke-Part 'Disque virtuel, puis capture' -Possible ([bool]$script:changed) {
            $null = Convert-Image 'WIM vers VHDX' @('convert', $edited, '-o', $disk) $disk
            $answer = Convert-Image 'VHDX vers WIM' @('convert', $disk, '-o', $captured, '--name', 'Capturé') $captured
            # Une image d'installation appliquée est généralisée : aucun avertissement attendu.
            Confirm-That 'Disque généralisé reconnu' { -not ("$($answer.Text) $($answer.Errors)" -match 'pas généralisé|sysprep est illisible') }
            Confirm-Image 'VHDX vers WIM' $captured @('Capturé') -Captured
            Confirm-That 'Disque virtuel détaché' { -not (Get-DiskImage -ImagePath $disk).Attached }
            Remove-Item -LiteralPath $disk, $captured -Force
        }
    }

    Invoke-Part 'Deux sources dans un support' -Possible ([bool]$script:changed) {
        $null = Convert-Image 'Sources réunies' @('merge', $Image, $edited, '-o', $media, '--index', "1:$Index", '--index', '2:1') $media
        $install = Join-Path $media 'sources\install.wim'
        Confirm-Image 'Sources réunies' $install @($script:origin.Name, "Atelier d'Étienne")
        Confirm-Equal 'boot.wim du support' $script:boot (Get-FileHash -LiteralPath (Join-Path $media 'sources\boot.wim')).Hash
        $config = Join-Path $media 'sources\ei.cfg'
        Confirm-That 'Aucune édition imposée' { -not (Test-Path -LiteralPath $config) -or (Get-Content -LiteralPath $config -Raw) -notmatch '(?im)^\s*\[EditionID\]\s*\r?\n\s*\w' }
        Confirm-That 'Aucune clé imposée' { -not (Test-Path -LiteralPath (Join-Path $media 'sources\PID.txt')) }

        # Le même support, dont seule l'image d'installation change.
        $others = Get-ChildItem -LiteralPath $media -Recurse -File -Force | Where-Object Name -notmatch '^install\d*\.(wim|swm)$' | ForEach-Object { '{0} {1} {2:o}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc }
        $null = Convert-Image 'Image du support découpée sur place' @('convert', $media, '-o', $media, '--format', 'swm', '--force') $media
        Confirm-That "install.wim a laissé sa place" { -not (Test-Path -LiteralPath $install) }
        Confirm-Image 'Image du support découpée sur place' (Join-Path $media 'sources\install.swm') @($script:origin.Name, "Atelier d'Étienne")
        Confirm-None 'Tout tient sur une clé FAT32' @(Get-ChildItem -LiteralPath $media -Recurse -File -Force | Where-Object Length -ge 4GB | ForEach-Object Name) 1 'support'
        $after = Get-ChildItem -LiteralPath $media -Recurse -File -Force | Where-Object Name -notmatch '^install\d*\.(wim|swm)$' | ForEach-Object { '{0} {1} {2:o}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc }
        Confirm-None 'Autres fichiers du support intacts' @(Compare-Object @($others) @($after) | ForEach-Object InputObject) @($others).Count 'fichiers'
    }

    Confirm-That 'ISO détachée à la fin' { -not (Get-DiskImage -ImagePath $Image).Attached }
    Confirm-None 'Fichiers temporaires' @(Get-ChildItem -LiteralPath (Join-Path $workspace 'Temp') -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object FullName) 1 'espace de travail'
    Confirm-That 'Aucune source laissée ouverte' { -not (Test-Path -LiteralPath (Join-Path $workspace 'Temp\conversion')) }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally { Clear-Work (@($workspace, $first, $edited, $archive, $back, $media, $disk, $captured) + @(Get-ChildItem -LiteralPath $WorkDirectory -Filter 'atelier*.swm' -ErrorAction SilentlyContinue | ForEach-Object FullName)) }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'conversion'))
