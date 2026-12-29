<#
.SYNOPSIS
  Essaie les langues et les fonctionnalités à la demande sur une vraie image, puis relit tout avec DISM. Une ligne par contrôle.
.DESCRIPTION
  1. Compare les langues que « ntlike languages image » lit dans l'édition, WinRE et boot.wim avec celles de DISM.
  2. Obtient les fichiers : ceux de -Source, ou l'ISO officielle que -Download fait télécharger par NTLike (signature et taille contrôlées).
  3. Construit avec la langue -Language et les capacités -Capabilities, dans l'édition, WinRE et le programme d'installation.
  4. Relit l'image avec DISM : paquets de langue, capacités, langue par défaut, clavier, fuseau, lang.ini, dossiers de « sources ».
  Une heure à une heure et demie, dont l'ISO de langues (5 à 10 Go). 60 Go libres. Console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows.
.PARAMETER Source
  Dossier ou ISO de langues déjà sur le disque.
.PARAMETER Download
  Télécharge l'ISO publique de Microsoft pour cette version, si -Source est vide.
.PARAMETER Server
  L'image est un Windows Server.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\langues',
    [string] $ReportDirectory,
    [string] $Source,
    [switch] $Download,
    [switch] $Server,
    [string] $Language = 'de-DE',
    [string[]] $Capabilities = @('OpenSSH.Server~~~~0.0.1.0')
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$utf8 = New-Object System.Text.UTF8Encoding $false
$mount = Join-Path $WorkDirectory 'montage'
$recoveryMount = Join-Path $WorkDirectory 'montage-winre'
$scratch = Join-Path $WorkDirectory 'temporaire'
New-Item -ItemType Directory -Force -Path $mount, $recoveryMount, $scratch, $ReportDirectory | Out-Null
$console = Join-Path $ReportDirectory 'langues-construction.txt'
if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
$script:mounts = New-Object 'System.Collections.Generic.Stack[string]'

# Exécute un bloc avec une image montée en lecture seule.
function Use-Image([string] $File, [int] $ImageIndex, [string] $Path, [scriptblock] $Action) {
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $Path -ReadOnly | Out-Null
    $script:mounts.Push($Path)
    try { & $Action }
    finally {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        Dismount-WindowsImage -Path $Path -Discard | Out-Null
        $null = $script:mounts.Pop()
    }
}

# Langues d'interface, d'après DISM : paquets « LanguagePack » installés.
function Get-InterfaceLanguages([string] $Path) {
    @(Get-WindowsPackage -Path $Path | Where-Object { $_.PackageState -eq 'Installed' -and $_.PackageName -match 'LanguagePack-Package~|WinPE-LanguagePack|Lip-Package|LanguageExperiencePack' } |
        ForEach-Object { ($_.PackageName -split '~')[3] } | Where-Object { $_ } | Sort-Object -Unique)
}

# Réglages de langue d'une image montée, tels que « dism /Get-Intl » les écrit en anglais.
function Get-Intl([string] $Path) {
    $lines = @(& "$env:SystemRoot\System32\dism.exe" /English "/Image:$Path" /Get-Intl)
    $values = @{ Text = $lines -join [Environment]::NewLine }
    foreach ($line in $lines) { if ($line -match '^\s*([^:]+?)\s*:\s*(.+?)\s*$') { $values[$Matches[1]] = $Matches[2] } }
    $values
}

# Langues que NTLike lit dans une image montée.
function Read-ProgramLanguages([string] $Path, [string] $Name) {
    $text = (& $Program languages image $Path --json) -join [Environment]::NewLine
    if ($LASTEXITCODE -ne 0) { throw "ntlike languages image : code $LASTEXITCODE" }
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "langues-$Name.json"), $text, $utf8)
    @(($text | ConvertFrom-Json) | Where-Object hasInterface | ForEach-Object tag | Sort-Object -Unique)
}

function Compare-Languages([string[]] $Expected, [string[]] $Actual) {
    if ((@($Expected) -join ',') -eq (@($Actual) -join ',')) { $true } else { "DISM : $(@($Expected) -join ', ') ; NTLike : $(@($Actual) -join ', ')" }
}

try {
    if (-not (Test-Path -LiteralPath $Image)) { throw "Image introuvable : $Image" }
    Write-Section 'Langues déjà dans l''image'
    $wim = Join-Path $scratch 'install.wim'
    $boot = Join-Path $scratch 'boot.wim'
    $originalIni = Join-Path $ReportDirectory 'lang.ini.origine'
    $disk = Mount-DiskImage -ImagePath $Image -PassThru
    try {
        $letter = ($disk | Get-Volume).DriveLetter
        $install = Get-ChildItem -LiteralPath "${letter}:\sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        if (-not $install) { throw "Pas d'install.wim ni d'install.esd dans $Image" }
        if (Test-Path -LiteralPath $wim) { Remove-Item -LiteralPath $wim -Force }
        Export-WindowsImage -SourceImagePath $install.FullName -SourceIndex $Index -DestinationImagePath $wim -CompressionType fast | Out-Null
        Copy-Item -LiteralPath "${letter}:\sources\boot.wim" -Destination $boot -Force
        Copy-Item -LiteralPath "${letter}:\sources\lang.ini" -Destination $originalIni -Force
        foreach ($item in $boot, $originalIni) { (Get-Item -LiteralPath $item).IsReadOnly = $false }
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
    $edition = Get-WindowsImage -ImagePath $wim -Index 1
    $build = [int] $edition.Build
    Use-Image $wim 1 $mount {
        $script:before = Get-InterfaceLanguages $mount
        Confirm-That "Langues de l'édition, comme DISM les donne" { Compare-Languages $script:before (Read-ProgramLanguages $mount 'edition') } ($script:before -join ', ')
        $recovery = Join-Path $mount 'Windows\System32\Recovery\Winre.wim'
        if (Test-Path -LiteralPath $recovery) {
            Copy-Item -LiteralPath $recovery -Destination (Join-Path $scratch 'winre.wim') -Force
            (Get-Item -LiteralPath (Join-Path $scratch 'winre.wim') -Force).Attributes = 'Normal'
        }
    }
    foreach ($pair in @(@('winre', (Join-Path $scratch 'winre.wim'), 1), @('boot', $boot, 2))) {
        if (-not (Test-Path -LiteralPath $pair[1])) { Add-Check "Langues de $($pair[0])" 'IGNORE' 'image absente'; continue }
        Use-Image $pair[1] $pair[2] $recoveryMount {
            $expected = Get-InterfaceLanguages $recoveryMount
            Confirm-That "Langues de $($pair[0]), comme DISM les donne" { Compare-Languages $expected (Read-ProgramLanguages $recoveryMount $pair[0]) } ($expected -join ', ')
        }
    }

    Write-Section 'Fichiers'
    if (-not $Source -and $Download) {
        $arguments = @('languages', 'media', '--build', "$build", '--json') + $(if ($Server) { '--windows-server' })
        $media = @(((& $Program @arguments) -join '' | ConvertFrom-Json) | Where-Object { $_.system -eq $(if ($Server) { 'server' } else { 'client' }) -and $_.content -contains 'languages' -and $_.content -contains 'features' }) | Select-Object -First 1
        if (-not $media) { throw "Microsoft ne publie pas d'ISO de langues pour la build $build : donnez -Source." }
        Write-Host "> ntlike languages get $($media.id)"
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $Source = @(& $Program languages get $media.id --output (Join-Path $WorkDirectory 'supports')) | Select-Object -Last 1
        Add-Check 'Téléchargement' $(if ($LASTEXITCODE -eq 0) { 'OK' } else { 'ECHEC' }) ('{0}, {1:N0} min' -f $media.id, $clock.Elapsed.TotalMinutes)
    }
    if (-not $Source -or -not (Test-Path -LiteralPath $Source)) { throw 'Pas de fichiers de langue : -Source ou -Download.' }
    $text = (& $Program languages sources $Source --json) -join [Environment]::NewLine
    [IO.File]::WriteAllText((Join-Path $ReportDirectory 'langues-source.json'), $text, $utf8)
    $known = ($text | ConvertFrom-Json) | Select-Object -First 1
    Confirm-That 'Contenu de la source reconnu' { @($known.languages) -contains $Language -and $known.otherFeatures } "$(@($known.languages).Count) langues, build $($known.build)"

    Write-Section 'Construction'
    $workspace = Join-Path $WorkDirectory 'espace'
    $preset = Join-Path $WorkDirectory 'langues.ntlike.json'
    $content = [ordered]@{
        schemaVersion = 1
        name = 'Essai des langues'
        features = [ordered]@{ addCapabilities = $Capabilities }
        languages = [ordered]@{ sources = @($Source); add = @($Language); features = @('basic', 'ocr'); default = $Language; retailDefaults = $true; recovery = $true; setup = $true }
        bootImage = [ordered]@{ enabled = $true; serviceWinRE = $true }
        output = [ordered]@{ rebuildImage = $false; createIso = $false }
    }
    [IO.File]::WriteAllText($preset, ($content | ConvertTo-Json -Depth 8), $utf8)
    Copy-Item -LiteralPath $preset -Destination $ReportDirectory -Force
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Logged $Program @('build', $preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace, '--yes', '--verbose') -LogFile $console
    Add-Check 'Construction' $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
    $file = Get-ChildItem -LiteralPath $workspace -Recurse -File -Filter '*.rapport.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($file) {
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory 'langues.rapport.json') -Force
        $entries = @(([IO.File]::ReadAllText($file.FullName, $utf8) | ConvertFrom-Json).sections | Where-Object id -eq 'features' | ForEach-Object { $_.entries })
        foreach ($entry in $entries) { Write-Host ('  {0} | {1} | {2} | {3}' -f $entry.image, $entry.status, $entry.name, ("$($entry.detail)" -replace '\s*\n\s*', ' ; ')) }
        # Le rapport donne le nom d'une capacité, pas son identité.
        $features = @((& $Program languages features --json) -join '' | ConvertFrom-Json | ForEach-Object { $_ })
        $labels = @($Capabilities | ForEach-Object { $identity = $_; $feature = @($features | Where-Object identity -eq $identity) | Select-Object -First 1; if ($feature) { $feature.name } else { $identity } })
        Confirm-That 'Le rapport nomme la langue et chaque capacité' {
            $all = ($entries | ForEach-Object { "$($_.name) $($_.detail)" }) -join "`n"
            $absent = @(@($Language) + $labels | Where-Object { $all -notmatch [regex]::Escape($_) })
            if ($absent.Count) { 'manque : ' + ($absent -join ', ') } else { $true }
        }
        Confirm-That 'Rien de refusé ni de manquant' { $bad = @($entries | Where-Object { $_.status -eq 'refused' -or $_.status -eq 'notFound' } | ForEach-Object { "$($_.name) : $($_.detail)" }); if ($bad.Count) { $bad -join ' ; ' } else { $true } }
    }
    else { Add-Check 'Rapport' 'ECHEC' "aucun dans $workspace" }

    Write-Section 'Relecture avec DISM'
    $sources = Join-Path $workspace 'Media\sources'
    Use-Image (Join-Path $sources 'install.wim') $Index $mount {
        $after = Get-InterfaceLanguages $mount
        Confirm-That 'Langue ajoutée, les autres gardées' { Compare-Languages @(@($script:before) + $Language | Sort-Object -Unique) $after } ($after -join ', ')
        foreach ($name in @("Language.Basic~~~$Language~0.0.1.0", "Language.OCR~~~$Language~0.0.1.0") + $Capabilities) {
            Confirm-Equal "Capacité $name" 'Installed' (Get-WindowsCapability -Path $mount -Name $name -LimitAccess).State
        }
        $intl = Get-Intl $mount
        [IO.File]::WriteAllText((Join-Path $ReportDirectory 'langues-intl.txt'), $intl.Text, $utf8)
        Confirm-Equal "Langue d'interface par défaut" $Language $intl['Default system UI language']
        Confirm-Equal 'Paramètres régionaux du système' $Language $intl['System locale']
        $zone = @{ 'de-DE' = 'W. Europe Standard Time'; 'fr-FR' = 'Romance Standard Time' }[$Language]
        if ($zone) { Confirm-Equal 'Fuseau horaire' $zone $intl['Default time zone'] }
        $culture = [Globalization.CultureInfo]::GetCultureInfo($Language)
        Confirm-That 'Clavier de la langue' { $intl['Active keyboard(s)'] -match ('^{0:x4}:' -f $culture.LCID) } $intl['Active keyboard(s)']
        Confirm-That "Magasin de composants sain" { "$((Repair-WindowsImage -Path $mount -CheckHealth).ImageHealthState)" -eq 'Healthy' }
        $recovery = Join-Path $mount 'Windows\System32\Recovery\Winre.wim'
        if (Test-Path -LiteralPath $recovery) {
            Copy-Item -LiteralPath $recovery -Destination (Join-Path $scratch 'winre-apres.wim') -Force
            (Get-Item -LiteralPath (Join-Path $scratch 'winre-apres.wim') -Force).Attributes = 'Normal'
        }
    }
    if (Test-Path -LiteralPath (Join-Path $scratch 'winre-apres.wim')) {
        Use-Image (Join-Path $scratch 'winre-apres.wim') 1 $recoveryMount {
            $found = Get-InterfaceLanguages $recoveryMount
            Confirm-That 'Langue dans WinRE' { @($found) -contains $Language } ($found -join ', ')
        }
    }
    Use-Image (Join-Path $sources 'boot.wim') 2 $recoveryMount {
        $found = Get-InterfaceLanguages $recoveryMount
        Confirm-That "Langue dans boot.wim" { @($found) -contains $Language } ($found -join ', ')
        $inImage = [IO.File]::ReadAllText((Join-Path $recoveryMount 'sources\lang.ini'))
        $onMedia = [IO.File]::ReadAllText((Join-Path $sources 'lang.ini'))
        Copy-Item -LiteralPath (Join-Path $sources 'lang.ini') -Destination (Join-Path $ReportDirectory 'lang.ini') -Force
        Confirm-That 'lang.ini, le même sur le support et dans boot.wim' { $inImage -eq $onMedia } ($onMedia.Trim() -replace '\s*\r?\n\s*', ' ; ')
        Confirm-That 'lang.ini connaît la langue ajoutée et les anciennes' { $absent = @(@($script:before) + $Language | Where-Object { $onMedia -notmatch "(?im)^\s*$([regex]::Escape($_))\s*=" }); if ($absent.Count) { 'manque : ' + ($absent -join ', ') } else { $true } }
        Confirm-That 'lang.ini garde les sections de celui de Microsoft' {
            $names = { param($text) @([regex]::Matches($text, '(?m)^\s*\[([^\]]+)\]') | ForEach-Object { $_.Groups[1].Value.Trim() } | Sort-Object) -join ',' }
            (& $names $onMedia) -eq (& $names ([IO.File]::ReadAllText($originalIni)))
        }
        Confirm-That "Textes du programme d'installation" { Test-Path -LiteralPath (Join-Path $sources "$Language\setup.exe.mui") }
    }
    Confirm-That 'Aucune image ne reste montée' { @(Get-WindowsImage -Mounted | Where-Object { $_.Path -like "$workspace*" }).Count -eq 0 }
    if ($Source -like '*.iso') { Confirm-That 'ISO de langues démontée' { -not (Get-DiskImage -ImagePath $Source).Attached } }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    while ($script:mounts.Count) { $path = $script:mounts.Pop(); try { Dismount-WindowsImage -Path $path -Discard | Out-Null } catch { Add-Check "Démontage de $path" 'ECHEC' $_.Exception.Message } }
    foreach ($item in @(Get-ChildItem -LiteralPath $scratch -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'langues'))
