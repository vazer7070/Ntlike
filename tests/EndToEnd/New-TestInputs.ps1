<#
.SYNOPSIS
  Prépare le dossier de l'essai complet : preset, pilotes, installateurs, images, certificats, police, stratégies, dossier $OEM$.
.DESCRIPTION
  Le preset copié reçoit tous les réglages du catalogue sans risque particulier (safe et caution) qui conviennent à Windows 11,
  pour vérifier ensuite un par un qu'ils se trouvent bien dans l'image.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [ValidateSet('complet', 'extreme', 'leger')] [string] $Variant = 'complet',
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
$task = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'donnees\tache.xml'), [Text.Encoding]::UTF8)
[IO.File]::WriteAllText((Join-Path $Directory 'tache.xml'), $task, [Text.Encoding]::Unicode)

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

Write-Section 'Images'
Add-Type -AssemblyName System.Drawing
function Save-Picture([string] $Name, [int] $Width, [int] $Height, [int[]] $Color, [System.Drawing.Imaging.ImageFormat] $Format) {
    $path = Join-Path $Directory $Name
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    $bitmap = New-Object System.Drawing.Bitmap $Width, $Height, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::FromArgb($Color[0], $Color[1], $Color[2]))
    $side = [Math]::Min($Width, $Height) / 2
    $graphics.FillEllipse([System.Drawing.Brushes]::White, [float](($Width - $side) / 2), [float](($Height - $side) / 2), [float]$side, [float]$side)
    $graphics.Dispose()
    $bitmap.Save($path, $Format)
    $bitmap.Dispose()
}
Save-Picture 'logo.bmp' 120 120 (37, 99, 235) ([System.Drawing.Imaging.ImageFormat]::Bmp)
Save-Picture 'Images\fond.jpg' 1920 1080 (22, 101, 52) ([System.Drawing.Imaging.ImageFormat]::Jpeg)
Save-Picture 'Images\verrouillage.jpg' 1920 1080 (127, 29, 29) ([System.Drawing.Imaging.ImageFormat]::Jpeg)
Save-Picture 'Images\compte.png' 448 448 (88, 28, 135) ([System.Drawing.Imaging.ImageFormat]::Png)

Write-Section 'Certificats'
function New-Certificate([string] $Subject, [bool] $Authority) {
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest $Subject, ([System.Security.Cryptography.RSA]::Create(2048)), ([System.Security.Cryptography.HashAlgorithmName]::SHA256), ([System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension $Authority, $false, 0, $true))
    $request.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddYears(5))
}
New-Item -ItemType Directory -Force -Path (Join-Path $Directory 'Certificats') | Out-Null
[IO.File]::WriteAllBytes((Join-Path $Directory 'Certificats\racine.cer'), (New-Certificate 'CN=NTLike Essai Racine' $true).Export('Cert'))
[IO.File]::WriteAllBytes((Join-Path $Directory 'Certificats\poste.pfx'), (New-Certificate 'CN=NTLike Essai Poste' $false).Export('Pfx', $env:NTLIKE_ESSAI_MOTDEPASSE))

Write-Section 'Stratégies'
function Save-Policy([string] $Name, [object[]] $Entries) {
    $path = Join-Path $Directory $Name
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    $stream = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter $stream
    $text = { param([string] $Value) $writer.Write([Text.Encoding]::Unicode.GetBytes($Value)) }
    $writer.Write([Text.Encoding]::ASCII.GetBytes('PReg'))
    $writer.Write([int]1)
    foreach ($entry in $Entries) {
        $type = if ($entry.Data -is [int]) { 4 } else { 1 }
        $data = if ($type -eq 4) { [BitConverter]::GetBytes([int]$entry.Data) } else { [Text.Encoding]::Unicode.GetBytes("$($entry.Data)`0") }
        & $text "[$($entry.Key)`0;$($entry.Name)`0;"
        $writer.Write([int]$type)
        & $text ';'
        $writer.Write([int]$data.Length)
        & $text ';'
        $writer.Write([byte[]]$data)
        & $text ']'
    }
    $writer.Flush()
    [IO.File]::WriteAllBytes($path, $stream.ToArray())
}
Save-Policy 'Strategies\ordinateur.pol' @(
    @{ Key = 'Software\Policies\NTLike\Essai'; Name = 'Ordinateur'; Data = 1 },
    @{ Key = 'Software\Policies\Microsoft\Windows\Personalization'; Name = 'NoLockScreenCamera'; Data = 1 }
)
Save-Policy 'Strategies\utilisateur.pol' @(, @{ Key = 'Software\Policies\NTLike\Essai'; Name = 'Utilisateur'; Data = 'stratégie é' })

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

Write-Section 'Police et installateurs'
$archive = Join-Path $Directory 'police.tgz'
Save-Download 'https://registry.npmjs.org/dejavu-fonts-ttf/-/dejavu-fonts-ttf-2.37.3.tgz' $archive
New-Item -ItemType Directory -Force -Path (Join-Path $Directory 'Polices') | Out-Null
& "$env:SystemRoot\System32\tar.exe" -xzf $archive -C (Join-Path $Directory 'Polices') --strip-components 2 package/ttf/DejaVuSansMono.ttf
if ($LASTEXITCODE -ne 0) { throw "Extraction de la police impossible ($LASTEXITCODE)." }
Remove-Item -LiteralPath $archive
$short = $SevenZipVersion.Replace('.', '')
Save-Download "https://www.7-zip.org/a/7z$short-x64.msi" (Join-Path $Directory 'Logiciels\7z-x64.msi')
Save-Download "https://www.7-zip.org/a/7z$short-x64.exe" (Join-Path $Directory 'Logiciels\7z-x64.exe')

# Code de produit d'un .msi, lu dans sa table Property (l'objet COM n'a pas de description de type : appels par réflexion).
function Get-ProductCode([string] $Path) {
    $call = { param($Object, [string] $Member, [string] $Kind, $Arguments) $Object.GetType().InvokeMember($Member, $Kind, $null, $Object, $Arguments) }
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = & $call $installer 'OpenDatabase' 'InvokeMethod' @($Path, 0)
    $view = & $call $database 'OpenView' 'InvokeMethod' @(, 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductCode''')
    [void](& $call $view 'Execute' 'InvokeMethod' $null)
    $record = & $call $view 'Fetch' 'InvokeMethod' $null
    & $call $record 'StringData' 'GetProperty' @(, 1)
}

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
foreach ($software in $preset.postSetup.software | Where-Object { $_.kind -eq 'msi' -and $_.detection }) {
    $software.detection.productCode = try { Get-ProductCode ($software.source.Replace('{preset}', $Directory)) }
    catch { Write-Host "Code de produit illisible ($($_.Exception.Message)) : celui que 7-Zip publie."; "{23170F69-40C1-2702-$short-000001000000}" }
    Write-Host "$($software.name) : code de produit $($software.detection.productCode)"
}
$preset.PSObject.Properties.Remove('$schema')
if ($Variant -eq 'extreme') {
    # Tout ce que le catalogue sait retirer, toutes les applications, puis le magasin de composants réduit.
    $bundles = [IO.File]::ReadAllText((Join-Path $repository 'src\Ntlike.Core\Catalog\Data\bundles.json'), $utf8) | ConvertFrom-Json
    if ($bundles.PSObject.Properties['bundles']) { $bundles = $bundles.bundles }
    $preset.components.removeBundles = @($bundles.id)
    $preset.components.removeAppx = @('*')
    $preset.components | Add-Member -NotePropertyName trimComponentStore -NotePropertyValue $true -Force
    # Ce qui dépend d'éléments retirés : impression, winget, disque virtuel (déjà essayé par la variante complète).
    $preset.additions.printers = @()
    $preset.postSetup.software = @($preset.postSetup.software | Where-Object kind -notin 'winget', 'chocolatey')
    $preset.output.virtualDisk.enabled = $false
    $preset.deployment.wds.enabled = $false
}
if ($Variant -eq 'leger') {
    # Construite en une dizaine de minutes : ni retraits, ni pilotes, ni étapes libres. De boot.wim, seul le programme d'installation est
    # traité : la machine n'a pas de TPM, et le fichier de réponses pourrait passer après la vérification du matériel.
    $preset.components = [pscustomobject]@{ disableFeatures = @('WorkFolders-Client') }
    $preset.PSObject.Properties.Remove('drivers')
    $preset.commands = @()
    $preset.bootImage.processWinPE = $preset.bootImage.serviceWinRE = $false
    $preset.output.rebuildImage = $false
    foreach ($part in $preset.output.virtualDisk, $preset.deployment.fog, $preset.deployment.wds, $preset.deployment.network) { $part.enabled = $false }
}
[IO.File]::WriteAllText((Join-Path $Directory 'essai-complet.ntlike.json'), ($preset | ConvertTo-Json -Depth 20), $utf8)
'{0} réglages retenus ; écartés : {1}' -f $chosen.Count, ($refused -join ', ') | Write-Host
Get-ChildItem -LiteralPath $Directory -Recurse -File | ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.FullName.Substring($Directory.Length + 1) } | Write-Host
