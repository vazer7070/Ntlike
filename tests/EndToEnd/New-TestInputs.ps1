<#
.SYNOPSIS
  Prépare le dossier de l'essai complet : preset, pilotes, installateurs, logo, associations, dossier $OEM$.
.DESCRIPTION
  Le preset copié reçoit tous les réglages du catalogue sans risque particulier (safe et caution) qui conviennent à Windows 11,
  pour vérifier ensuite un par un qu'ils se trouvent bien dans l'image.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [string] $SevenZipVersion = '25.01'
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

Write-Section "Dossier de l'essai : $Directory"
New-Item -ItemType Directory -Force -Path $Directory | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot 'donnees\*') -Destination $Directory -Recurse -Force

# Le fichier .reg d'un éditeur Windows est en UTF-16 LE.
$reg = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'donnees\essai.reg'), [Text.Encoding]::UTF8) -replace "(?<!`r)`n", "`r`n"
[IO.File]::WriteAllText((Join-Path $Directory 'essai.reg'), $reg, [Text.Encoding]::Unicode)

Write-Section 'Fichiers à copier et dossier $OEM$'
$files = @{
    'Fichiers\lisez-moi.txt'              = 'Fichier copié dans l''image (é à ç).'
    'Fichiers\Sous dossier\été.txt'       = 'Nom accentué dans un sous-dossier.'
    'oem\$$\Web\Essai\dossier-windows.txt' = 'Copié dans Windows par $OEM$\$$.'
    'oem\$1\Essai\racine.txt'             = 'Copié à la racine du disque par $OEM$\$1.'
}
foreach ($name in $files.Keys) {
    $path = Join-Path $Directory $name
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    [IO.File]::WriteAllText($path, $files[$name], (New-Object System.Text.UTF8Encoding $true))
}

Write-Section 'Logo OEM'
Add-Type -AssemblyName System.Drawing
$bitmap = New-Object System.Drawing.Bitmap 120, 120, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.Clear([System.Drawing.Color]::FromArgb(37, 99, 235))
$graphics.FillEllipse([System.Drawing.Brushes]::White, 30, 30, 60, 60)
$graphics.Dispose()
$bitmap.Save((Join-Path $Directory 'logo.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
$bitmap.Dispose()

Write-Section 'Associations par défaut'
$associations = Join-Path $Directory 'associations.xml'
if (Test-Path -LiteralPath $associations) { Remove-Item -LiteralPath $associations }
$code = Invoke-Logged "$env:SystemRoot\System32\dism.exe" @('/English', '/Online', "/Export-DefaultAppAssociations:$associations") -Quiet
if ($code -ne 0) { throw "Export des associations impossible ($code)." }

Write-Section 'Pilotes tiers de cette machine'
$drivers = Join-Path $Directory 'Pilotes'
New-Item -ItemType Directory -Force -Path $drivers | Out-Null
$wanted = Get-WindowsDriver -Online | Where-Object { $_.OriginalFileName -match '(stornvme_asap|manavf|mana_bus_vf|ipoib6x|mlx5)\.inf$' }
if (-not $wanted) { $wanted = Get-WindowsDriver -Online | Select-Object -First 3 }
foreach ($driver in $wanted) {
    $name = [IO.Path]::GetFileNameWithoutExtension($driver.OriginalFileName)
    $target = Join-Path $drivers $name
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $code = Invoke-Logged "$env:SystemRoot\System32\pnputil.exe" @('/export-driver', $driver.Driver, $target) -Quiet
    '{0} ({1}, {2}) : code {3}, {4} fichier(s)' -f $name, $driver.ClassName, $driver.Version, $code, @(Get-ChildItem -LiteralPath $target -Recurse -File).Count | Write-Host
}

Write-Section 'Installateurs 7-Zip'
$short = $SevenZipVersion.Replace('.', '')
Save-Download "https://github.com/ip7z/7zip/releases/download/$SevenZipVersion/7z$short-x64.msi" (Join-Path $Directory 'Logiciels\7z-x64.msi')
Save-Download "https://github.com/ip7z/7zip/releases/download/$SevenZipVersion/7z$short-x64.exe" (Join-Path $Directory 'Logiciels\7z-x64.exe')

Write-Section 'Preset'
$utf8 = New-Object System.Text.UTF8Encoding $false
$catalog = [IO.File]::ReadAllText((Join-Path $repository 'src\Ntlike.Core\Catalog\Data\tweaks.json'), $utf8) | ConvertFrom-Json
$chosen = New-Object 'System.Collections.Generic.List[string]'
$refused = New-Object 'System.Collections.Generic.List[string]'
foreach ($tweak in $catalog.tweaks) {
    $conflict = @($tweak.conflicts | Where-Object { $_ -and $chosen.Contains([string]$_) }).Count -gt 0
    if ($tweak.risk -in 'risky', 'dangerous' -or $conflict -or ($tweak.maxBuild -and $tweak.maxBuild -lt 26100)) { $refused.Add($tweak.id) }
    else { $chosen.Add($tweak.id) }
}
$preset = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'essai-complet.ntlike.json'), $utf8) | ConvertFrom-Json
$preset.registry.tweaks = @($chosen)
$preset.PSObject.Properties.Remove('$schema')
[IO.File]::WriteAllText((Join-Path $Directory 'essai-complet.ntlike.json'), ($preset | ConvertTo-Json -Depth 20), $utf8)
'{0} réglages retenus ; écartés : {1}' -f $chosen.Count, ($refused -join ', ') | Write-Host
Get-ChildItem -LiteralPath $Directory -Recurse -File | ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.FullName.Substring($Directory.Length + 1) } | Write-Host
