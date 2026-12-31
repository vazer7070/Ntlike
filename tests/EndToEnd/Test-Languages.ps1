<#
.SYNOPSIS
  Essaie les langues et les fonctionnalités à la demande sur une vraie image : une ligne par contrôle.
.DESCRIPTION
  Du plus court au plus long ; une partie qui échoue n'empêche pas les suivantes.
  1. Compare à DISM les langues que « ntlike languages image » lit dans l'édition, dans WinRE et dans boot.wim.
  2. Obtient les fichiers de langue, et compare ce que NTLike y reconnaît à ce que Windows y voit.
  3. Ajoute une langue et des capacités à l'édition, à WinRE et au programme d'installation, puis relit tout avec DISM : langues, textes des
     fonctionnalités déjà présentes, capacités, langue par défaut, clavier, fuseau horaire, lang.ini.
  4. Retire de l'édition construite les langues d'origine. DISM le refuse à une image qui doit finir une installation à son premier démarrage :
     l'essai le dit alors, sans le compter pour un échec.
  Sur deux processeurs : une heure à deux heures, un quart d'heure à une demi-heure avec -Quick (estimations), et 40 Go libres. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows, avec un install.wim.
.PARAMETER Source
  Dossier ou ISO de langues déjà sur le disque.
.PARAMETER Download
  Sans -Source : télécharge l'ISO de langues que Microsoft publie pour cette version (5 à 10 Go), dans le sous-dossier supports.
.PARAMETER Language
  Langue à ajouter. Par défaut : de-DE, ou fr-FR dans une image qui a déjà l'allemand.
.PARAMETER Quick
  Ne construit rien.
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
    [string] $Language,
    [string[]] $Capabilities = @('OpenSSH.Server~~~~0.0.1.0', 'Rsat.Dns.Tools~~~~0.0.1.0'),
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Image.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$mount = Join-Path $WorkDirectory 'montage'
$inner = Join-Path $WorkDirectory 'winre'
$scratch = Join-Path $WorkDirectory 'temporaire'
$workspace = Join-Path $WorkDirectory 'espace'
$secondWorkspace = Join-Path $WorkDirectory 'espace2'
$sources = Join-Path $workspace 'Media\sources'
$built = Join-Path $sources 'install.wim'
$edition = "install.wim #$Index"

# Fuseau horaire que Windows donne à une langue, pour celles que l'essai choisit.
$zones = @{ 'de-DE' = 'W. Europe Standard Time'; 'fr-FR' = 'Romance Standard Time' }

# Ce qu'une partie laisse aux suivantes.
$script:build = 0
$script:isServer = $false
$script:before = @()
$script:oldPackages = @()
$script:oldCapabilities = @()
$script:files = @()
$script:setupTexts = @()
$script:setupBrought = @()
$script:setupAbsent = $false
$script:setupNotFound = $false
$script:isBuilt = $false
$script:isAdded = $false
$script:isPending = $false

# Paquets d'une image montée, selon DISM. Ajouté hors ligne, un paquet est installé, ou à finir au premier démarrage.
function Read-Package([string] $Path) {
    Get-WindowsPackage -Path $Path | Where-Object { "$($_.PackageState)" -in 'Installed', 'InstallPending' } | ForEach-Object {
        $parts = $_.PackageName -split '~'
        [pscustomobject]@{ Name = $_.PackageName; Key = $parts[0..2] -join '~'; Language = $parts[3]; State = "$($_.PackageState)"; Kind = "$($_.ReleaseType)" }
    }
}

function Read-Capability([string] $Path) {
    Get-WindowsCapability -Path $Path | Where-Object { "$($_.State)" -in 'Installed', 'InstallPending' } | ForEach-Object { [pscustomobject]@{ Name = $_.Name; State = "$($_.State)" } }
}

# Langues et réglages internationaux d'une image montée, selon DISM. S'il refuse de les lire dans une image en lecture seule, ses paquets disent les langues.
function Read-Intl([string] $Path, [switch] $AfterRemoval) {
    $lines = @(& (Join-Path $env:SystemRoot 'System32\dism.exe') /English "/Image:$Path" /Get-Intl)
    $code = $LASTEXITCODE
    $lines | Where-Object { "$_" -match ' : |\): |Error' } | ForEach-Object { "  $("$_".Trim())" } | Write-Host
    $values = @{}
    $languages = @(foreach ($line in $lines) {
        if ("$line" -match '^\s*Installed language\(s\)\s*:\s*(\S+)') { $Matches[1] }
        elseif ("$line" -match '^\s*([^:]+?)\s*:\s*(.+?)\s*$') { $values[$Matches[1]] = $Matches[2] }
    })
    if (-not $languages.Count) {
        Write-Host "dism /Get-Intl : code $code, langues prises dans les paquets"
        $languages = @(Read-Package $Path | Where-Object { $_.Kind -eq 'LanguagePack' -and $_.Language } | ForEach-Object Language | Sort-Object -Unique)
    }
    if ($AfterRemoval) {
        # Un retrait que DISM a accepté et que le premier démarrage finira : la langue n'est plus de celles de l'image.
        $packs = @(try { Get-WindowsPackage -Path $Path | Where-Object { ($_.PackageName -split '~')[0] -match 'Language-?Pack' } } catch { Write-Host "Get-WindowsPackage : $($_.Exception.Message)" })
        $leaving = @($languages | Where-Object {
            $tag = $_
            $states = @($packs | Where-Object { ($_.PackageName -split '~')[3] -eq $tag } | ForEach-Object { "$($_.PackageState)" })
            $states -contains 'UninstallPending' -and $states -notcontains 'Installed' -and $states -notcontains 'InstallPending'
        })
        if ($leaving.Count) { Write-Host "Retrait que le premier démarrage finira : $($leaving -join ', ')"; $languages = @($languages | Where-Object { $leaving -notcontains $_ }) }
    }
    if (-not $languages.Count) { throw "DISM ne donne aucune langue de $Path" }
    [pscustomobject]@{
        Languages = $languages; Interface = $values['Default system UI language']; System = $values['System locale']; User = $values['User locale for default user']
        Zone = $values['Default time zone']; Keyboards = $values['Active keyboard(s)']; Capabilities = @()
    }
}

# Compare à DISM les langues que NTLike lit dans une image montée, et rend ce que DISM en dit. NTLike lit d'abord : DISM garde les ruches un instant.
function Compare-Language([string] $Name, [string] $Path, [switch] $WithCapability, [switch] $AfterRemoval) {
    $answer = Invoke-Program @('languages', 'image', $Path, '--json')
    $known = Read-Intl $Path -AfterRemoval:$AfterRemoval
    if ($WithCapability) { $known.Capabilities = @(Read-Capability $Path) }
    if ($answer.Code -ne 0) { Add-Check "Langues de $Name, comme DISM les donne" 'ECHEC' "ntlike : code $($answer.Code)"; return $known }
    $read = @($answer.Text | ConvertFrom-Json | ForEach-Object { $_ })
    Confirm-None "Langues de $Name, comme DISM les donne" (Compare-List $known.Languages @($read | Where-Object hasInterface | ForEach-Object tag)) ($known.Languages -join ', ')
    if ($WithCapability) {
        $expected = @($known.Capabilities | ForEach-Object { if ($_.Name -match '^Language\.([A-Za-z]+)~~~([^~]+)~') { "$($Matches[2]) $($Matches[1])" } })
        $found = @(foreach ($item in $read) { foreach ($feature in $item.features) { "$($item.tag) $feature" } })
        Confirm-None "Composants de langue de $Name, comme DISM les donne" (Compare-List $expected $found) ($expected -join ', ')
    }
    $known
}

# Lit la réponse JSON de NTLike, élément par élément.
function Read-Answer([string[]] $Arguments) {
    $answer = Invoke-Program $Arguments
    if ($answer.Code -ne 0) { throw "ntlike $($Arguments[0]) $($Arguments[1]) : code $($answer.Code)" }
    $answer.Text | ConvertFrom-Json | ForEach-Object { $_ }
}

# ISO de langues que NTLike télécharge et contrôle. S'il échoue ou la refuse, elle est prise sans lui : le reste de l'essai la demande.
function Save-LanguageIso {
    if (-not $script:build) { throw 'Version de l''image inconnue : aucune ISO de langues n''est choisie' }
    $system = if ($script:isServer) { 'server' } else { 'client' }
    $offer = Read-Answer @('languages', 'media', '--json', '--build', "$($script:build)") |
        Where-Object { $_.system -eq $system -and $_.content -contains 'languages' -and $_.content -contains 'features' } | Select-Object -First 1
    if (-not $offer) { throw "NTLike ne connaît pas d'ISO de langues et de fonctionnalités pour la build $($script:build) ($system)" }
    & curl.exe --silent --show-error --head --location --max-time 60 $offer.address | Where-Object { $_ -match '^(HTTP/|Content-Length|Last-Modified)' } | Write-Host
    $folder = Join-Path $WorkDirectory 'supports'
    $answer = Invoke-Program @('languages', 'get', $offer.id, '--output', $folder, '--json')
    $file = if ($answer.Code -eq 0) { ($answer.Text | ConvertFrom-Json).path }
    if ($file -and (Test-Path -LiteralPath $file)) {
        Add-Check 'Téléchargement et signatures' 'OK' ('{0}, {1:N1} Go, {2:N0} min' -f $offer.id, ((Get-Item -LiteralPath $file).Length / 1GB), ($answer.Seconds / 60))
        return $file
    }
    Add-Check 'Téléchargement et signatures' 'ECHEC' "code $($answer.Code) $(@($answer.Errors -split '\r?\n')[-1])"
    # Ce que NTLike a commencé de recevoir ne sert qu'à lui.
    Get-ChildItem -LiteralPath $folder -File -Force -ErrorAction SilentlyContinue | Where-Object Name -like '*.recu*' | Remove-Item -Force
    # Une adresse de redirection n'a pas de nom de fichier.
    $name = [IO.Path]::GetFileName(([uri] $offer.address).AbsolutePath)
    if ($name -notlike '*.iso') { $name = "$($offer.id).iso" }
    $file = Join-Path $folder $name
    Save-Download $offer.address $file
    $file
}

# Fichiers que Windows voit dans la source, et signature de ceux que l'essai emploie.
function Read-Source([string] $Root) {
    $all = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force)
    $script:files = @($all | ForEach-Object { if ($_.Name -eq 'lp.cab') { "$($_.Directory.Parent.Name)\$($_.Directory.Name)" } else { $_.Name } })
    $all | Group-Object DirectoryName | Sort-Object Count -Descending | Select-Object -First 6 | ForEach-Object { '  {0} : {1} fichiers' -f $_.Name, $_.Count } | Write-Host
    $tag = [regex]::Escape($Language)
    foreach ($file in $all | Where-Object { $_.FullName -match "Language-Pack_\w+_$tag\.cab$|LanguageFeatures-Basic-$tag-|DNS-Tools-FoD.*~$tag~|WinPE_OCs\\$tag\\lp\.cab$" }) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
        Write-Host ('  {0} : {1:N1} Mo, signature {2} {3}' -f $file.Name, ($file.Length / 1MB), $signature.Status, $(if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject }))
    }

    # Textes du programme d'installation que ces paquets apportent : ceux de Windows PE vont dans boot.wim, et de là dans le support.
    $brought = @()
    $script:setupBrought = @()
    $script:setupAbsent = -not @($all | Where-Object { $_.Name -match "^WinPE-Setup(-Client|-Server)?_$tag\.cab$" }).Count
    foreach ($file in $all | Where-Object { $_.Name -match "^(Microsoft-Windows-\w+-Language-Pack_\w+|WinPE-Setup(-Client|-Server)?)_$tag\.cab$" }) {
        $names = @(& (Join-Path $env:SystemRoot 'System32\expand.exe') -D $file.FullName | ForEach-Object {
            if (($file.Name -like 'WinPE-*' -or $_ -match '\\sources\\|: [^\\]+$') -and $_ -match '([^\\: ][^\\:]*\.(?:mui|rtf|txt|htm|adml))\s*$') { $Matches[1] }
        } | Sort-Object -Unique)
        Write-Host "  $($file.Name) : $($names.Count) textes du programme d'installation : $($names -join ', ')"
        $brought += $names
        if ($file.Name -like 'WinPE-*') { $script:setupBrought += $names }
    }
    Write-Host "  absents de ces paquets : $(@($script:setupTexts | Where-Object { $brought -notcontains $_ }) -join ', ')"
    if ($script:setupAbsent) { Write-Host "  aucun paquet WinPE-Setup en $Language dans cette source" }
}

# Compare ce que NTLike reconnaît dans la source aux noms que Windows y voit.
function Compare-Source {
    $expected = @($script:files | ForEach-Object {
        if ($_ -match '^Microsoft-Windows-(?:Client|Server|Lip)-Language-Pack_\w+?_(.+)\.cab$' -or $_ -match '^LanguageExperiencePack\.(.+)\.Neutral\.(?:appx|msix)$') { "langue $($Matches[1])" }
        elseif ($_ -match '^WinPE_OCs\\(.+)$') { "Windows PE $($Matches[1])" }
        elseif ($_ -match '^Microsoft-Windows-LanguageFeatures-(Basic|OCR|Handwriting|TextToSpeech|Speech)-(.+)-Package~') { "Language.$($Matches[1])~~~$($Matches[2])~0.0.1.0" }
    } | Sort-Object -Unique)
    $others = @($script:files -match '-Package~[0-9a-f]+~\w+~~\.cab$' -notmatch '^Microsoft-Windows-LanguageFeatures-(Basic|OCR|Handwriting|TextToSpeech|Speech|Fonts-\w{4})-').Count
    $known = Read-Answer @('languages', 'sources', $Source, '--json') | Select-Object languages, winPE, languageFeatures, otherFeatures, build -First 1
    $found = @($known.languages | ForEach-Object { "langue $_" }) + @($known.winPE | ForEach-Object { "Windows PE $_" }) + @($known.languageFeatures | Where-Object { $_ -notlike 'Language.Fonts.*' })
    $counts = @('langue *', 'Windows PE *', 'Language.*' | ForEach-Object { @($expected -like $_).Count })
    $wrong = @(Compare-List $expected $found)
    if ($others -ne $known.otherFeatures) { $wrong += "$($known.otherFeatures) autres fonctionnalités au lieu de $others" }
    $detail = '{0} langues, {1} de Windows PE, {2} composants, {3} autres fonctionnalités, build {4}' -f ($counts + $others + $known.build)
    Confirm-None 'Contenu de la source, comme Windows le voit' $wrong $detail
    $unknown = @($script:files -match '\.(cab|appx|msix)$' -notmatch '-Package~|-Language-Pack_|^LanguageExperiencePack\.|^WinPE-')
    if ($unknown.Count) { Write-Host "$($unknown.Count) paquets d'une autre forme : $(($unknown | Select-Object -First 10) -join ', ')" }
    Write-Host "Fichiers en $Language :"
    $script:files | Where-Object { $_ -match "[-_~\\.]$([regex]::Escape($Language))([-~._]|$)" } | Sort-Object -Unique | ForEach-Object { "  $_" } | Write-Host
}

function Read-Name([string] $Folder) { Get-ChildItem -LiteralPath $Folder -File -Force -ErrorAction SilentlyContinue | ForEach-Object Name }

# Une construction peut réussir malgré un refus : ses journaux, montrés seulement après un échec, disent alors pourquoi.
function Show-Refusal([string] $Folder) {
    if (($script:Checks | Where-Object Nom -in 'Construction', 'Retrait' | Select-Object -Last 1).Etat -eq 'OK') { Show-Log $Folder }
}

# Lignes du rapport qui disent un refus.
function Confirm-Line([string] $Name, [object[]] $Lines, [string] $Folder) {
    $wrong = @($Lines | Where-Object status -in 'refused', 'notFound', 'failed', 'notRun' | ForEach-Object { '{0}, {1} : {2}' -f $_.image, $_.name, $_.detail })
    Confirm-None $Name $wrong
    if ($wrong.Count) { Show-Refusal $Folder }
}

# Textes que la source a pour les paquets d'une image, présents ou non dans celle-ci.
function Read-Text([object[]] $Packages, [string[]] $Tags) {
    $names = @($Packages | ForEach-Object { "$($_.Key)~$($_.Language)" })
    foreach ($key in $Packages | ForEach-Object Key | Sort-Object -Unique) {
        foreach ($tag in $Tags) { if ($script:files -contains "$key~$tag~.cab") { [pscustomobject]@{ Key = $key; Name = "$key~$tag"; IsThere = $names -contains "$key~$tag" } } }
    }
}

# Langue d'une image Windows PE construite, et textes de ses composants que la source a.
function Confirm-WindowsPE([string] $Name, [string] $Path) {
    $known = Compare-Language "$Name, après l'ajout" $Path
    Confirm-None "$Name : langue ajoutée, les autres gardées" @(@($script:before) + $Language | Where-Object { $known.Languages -notcontains $_ }) ($known.Languages -join ', ')
    if ($known.Interface) { Confirm-Equal "$Name : langue par défaut" $Language $known.Interface } else { Add-Check "$Name : langue par défaut" 'IGNORE' 'DISM ne la donne pas' }
    $packages = @(Read-Package $Path)
    $added = @($packages | Where-Object Language -eq $Language)
    Write-Host ('  {0} : {1}' -f $Name, (@($added | ForEach-Object { "$(($_.Key -split '~')[0]) $($_.State)" }) -join ', '))
    $wanted = @($packages | Where-Object { -not $_.Language -and $_.Key -match '^(WinPE-.+)-Package~' -and $script:files -contains "$($Matches[1])_$Language.cab" } | ForEach-Object Key)
    if ($wanted.Count) { Confirm-None "$Name : textes des composants" @($wanted | Where-Object { @($added | ForEach-Object Key) -notcontains $_ }) "$($wanted.Count) composants" }
    else { Add-Check "$Name : textes des composants" 'IGNORE' 'la source n''en a pas' }
}

New-Item -ItemType Directory -Force -Path $ReportDirectory, $scratch | Out-Null
foreach ($item in $workspace, $secondWorkspace) { if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item -Recurse -Force } }
try {
    if (-not (Test-Path -LiteralPath $Image)) { throw "Image introuvable : $Image" }

    Invoke-Part 'Langues déjà dans l''image' {
        Use-Iso {
            param($Folder)
            $wim = Join-Path $Folder 'install.wim'
            $info = Get-WindowsImage -ImagePath $wim -Index $Index
            $script:build = ([version] "$($info.Version)").Build
            $script:isServer = "$($info.InstallationType)" -like 'Server*'
            Write-Host "$($info.ImageName), $($info.Version), $($info.InstallationType)"
            Use-Image (Join-Path $Folder 'boot.wim') 2 "$mount-boot" {
                $known = Compare-Language 'boot.wim #2' "$mount-boot"
                $script:setupTexts = @($known.Languages | ForEach-Object { Read-Name "$mount-boot\sources\$_"; Read-Name (Join-Path $Folder $_) } | Sort-Object -Unique)
            }
            Use-Image $wim $Index $mount {
                $known = Compare-Language $edition $mount -WithCapability
                $script:before = @($known.Languages)
                $script:oldCapabilities = @($known.Capabilities | ForEach-Object Name)
                $script:oldPackages = @(Read-Package $mount)
                Use-Recovery { $null = Compare-Language 'WinRE' $inner }
            }
        }
    }
    if (-not $Language) { $Language = if ($script:before -contains 'de-DE') { 'fr-FR' } else { 'de-DE' } }
    if ($script:isServer) { $Capabilities = @($Capabilities -notlike 'Rsat.*') }

    Invoke-Part 'Fichiers de langue' {
        if (-not $Source -and $Download) { $script:Source = Save-LanguageIso }
        if (-not $Source) { Add-Check 'Fichiers de langue' 'IGNORE' 'ni -Source, ni -Download'; return }
        if (-not (Test-Path -LiteralPath $Source)) { $absent = $Source; $script:Source = ''; throw "Source introuvable : $absent" }
        if ([IO.Path]::GetExtension($Source) -eq '.iso') { Use-Iso { param($Folder) Read-Source $Folder } $Source '' } else { Read-Source $Source }
        Compare-Source
    }

    if (-not $Quick -and $Source) {
        Invoke-Part 'Ajout' {
            $content = [ordered]@{
                features = [ordered]@{ addCapabilities = @($Capabilities) }
                languages = [ordered]@{
                    sources = @($Source); add = @($Language); features = @('basic', 'ocr'); default = $Language; retailDefaults = $true; recovery = $true; setup = $true
                }
                bootImage = [ordered]@{ enabled = $true; serviceWinRE = $true }
            }
            # Des textes du programme d'installation que la source n'a pas : la construction finit avec des erreurs (code 7).
            $lines = @(Invoke-Build 'Construction' $content 'features' @('--source', $Image, '--index', "$Index") $workspace $(if ($script:setupAbsent) { 0, 7 } else { 0 }))
            $script:setupNotFound = @($lines | Where-Object { $_.status -eq 'notFound' -and $_.image -like 'boot.wim #2*' -and $_.name -like "*($Language)" }).Count -gt 0
            Confirm-Line 'Rien de refusé ni de manquant' $lines $workspace
            Confirm-None 'Rapport : la langue, dans chaque image' @('install.wim', 'Winre.wim', 'boot.wim #1', 'boot.wim #2' | Where-Object {
                $part = $_
                -not @($lines | Where-Object { $_.status -eq 'added' -and $_.image -like "$part*" -and $_.name -like "*($Language)" }).Count
            })
            Confirm-None 'NTLike a démonté ses images' @(Get-WindowsImage -Mounted | Where-Object { $_.Path -like "$workspace*" } | ForEach-Object Path)
            if ([IO.Path]::GetExtension($Source) -eq '.iso') { Confirm-That 'NTLike a fermé l''ISO de langues' { -not (Get-DiskImage -ImagePath $Source).Attached } }
        }
    }

    if ($script:isBuilt) {
        # D'autres dossiers : une image d'origine qui ne se démonte pas n'empêche pas d'examiner celle qui vient d'être construite.
        $mount = "$mount-construit"
        $inner = "$inner-construit"
        Invoke-Part 'Édition construite' {
            Write-Host "Langues que donne install.wim : $((Get-WindowsImage -ImagePath $built -Index $Index).Languages -join ', ')"
            Open-Image $built $Index $mount
            $known = Compare-Language "$edition, après l'ajout" $mount -WithCapability
            if (-not $script:before.Count) { $script:before = @($known.Languages | Where-Object { $_ -ne $Language }) }
            $script:isAdded = $known.Languages -contains $Language
            Confirm-None 'Langue ajoutée, les autres gardées' (Compare-List (@($script:before) + $Language) $known.Languages) ($known.Languages -join ', ')
            Confirm-Equal 'Langue du système' $Language $known.Interface
            Confirm-Equal 'Paramètres régionaux du système' $Language $known.System
            Confirm-Equal 'Paramètres régionaux des comptes' $Language $known.User
            Confirm-That 'Clavier' { "$($known.Keyboards)" -like ('{0:x4}:*' -f [Globalization.CultureInfo]::GetCultureInfo($Language).LCID) } $known.Keyboards
            if ($zones[$Language]) { Confirm-Equal 'Fuseau horaire' $zones[$Language] $known.Zone }

            $names = @($known.Capabilities | ForEach-Object Name)
            $wanted = @("Language.Basic~~~$Language~0.0.1.0", "Language.OCR~~~$Language~0.0.1.0") + $Capabilities
            Confirm-None 'Capacités ajoutées' @($wanted | Where-Object { $names -notcontains $_ }) (@($known.Capabilities | Where-Object { $wanted -contains $_.Name } | ForEach-Object { "$($_.Name) $($_.State)" }) -join ', ')
            Confirm-None 'Aucune capacité perdue' @($script:oldCapabilities | Where-Object { $names -notcontains $_ }) "$($script:oldCapabilities.Count)"

            $packages = @(Read-Package $mount)
            $old = @($script:oldPackages | ForEach-Object Name)
            $packages | Where-Object { $old -notcontains $_.Name } | ForEach-Object { "  nouveau : $($_.Name) | $($_.State)" } | Write-Host
            $script:isPending = @(@($known.Capabilities) + $packages | Where-Object State -eq 'InstallPending').Count -gt 0

            # DISM prend lui-même ces textes à côté de la langue ou de la capacité. Ceux que l'image d'origine n'avait pas dans sa langue ne comptent pas.
            $without = @(Read-Text $script:oldPackages $script:before | Where-Object { -not $_.IsThere } | ForEach-Object Key)
            $texts = @(Read-Text $packages (@($script:before) + $Language) | Where-Object { $without -notcontains $_.Key })
            if ($texts.Count) { Confirm-None 'Textes des fonctionnalités, dans chaque langue' @($texts | Where-Object { -not $_.IsThere } | ForEach-Object Name) "$($texts.Count) paquets" }
            else { Add-Check 'Textes des fonctionnalités, dans chaque langue' 'IGNORE' 'la source n''en a pas' }
            Confirm-Equal 'État du magasin de composants' 'Healthy' (Repair-WindowsImage -Path $mount -CheckHealth).ImageHealthState
        }

        Invoke-Part 'WinRE construit' {
            if (-not $script:mounts.Count) { Add-Check 'WinRE construit' 'IGNORE' 'l''édition n''est pas montée'; return }
            Use-Recovery { Confirm-WindowsPE 'WinRE' $inner }
        }

        Invoke-Part 'Programme d''installation construit' {
            $boot = Join-Path $sources 'boot.wim'
            Use-Image $boot 1 "$mount-boot1" { Confirm-WindowsPE 'boot.wim #1' "$mount-boot1" }
            $setup = "$mount-boot2"
            Use-Image $boot 2 $setup {
                Confirm-WindowsPE 'boot.wim #2' $setup

                # Le programme d'installation doit avoir dans la nouvelle langue les textes qu'il a dans l'ancienne ; le support a en plus ses licences.
                $inBoot = @(Read-Name (Join-Path $setup "sources\$Language"))
                $onMedia = @(Read-Name (Join-Path $sources $Language))
                $wanted = @($script:before | ForEach-Object { Read-Name (Join-Path $setup "sources\$_") } | Where-Object { $_ -like '*.mui' } | Sort-Object -Unique)
                $missing = @($wanted | Where-Object { $inBoot -notcontains $_ })
                # Un texte que les paquets de la source n'ont pas ne peut pas être ajouté : il est nommé, sans compter pour un échec. Une source sans aucun
                # paquet du programme d'installation ne laisse rien à comparer si le rapport de NTLike dit ces textes introuvables : sa ligne est alors
                # le seul échec. S'il ne le dit pas, la comparaison reste, et elle échoue.
                $absent = @(if ($script:setupBrought.Count) { $missing | Where-Object { $script:setupBrought -notcontains $_ } })
                $detail = "$($inBoot.Count) fichiers" + $(if ($absent.Count) { " ; $($absent.Count) que la source n'a pas : $($absent -join ', ')" })
                if (-not $wanted.Count) { Add-Check 'Textes du programme d''installation dans boot.wim' 'IGNORE' 'aucun dans la langue d''origine' }
                elseif ($script:setupAbsent -and $script:setupNotFound -and -not $inBoot.Count) {
                    Add-Check 'Textes du programme d''installation dans boot.wim' 'IGNORE' "la source n'a aucun paquet WinPE-Setup en $Language, et le rapport dit ces textes introuvables"
                }
                else { Confirm-None 'Textes du programme d''installation dans boot.wim' @($missing | Where-Object { $absent -notcontains $_ }) $detail }
                if ($inBoot.Count) { Confirm-None 'Textes du programme d''installation dans le support' @($inBoot | Where-Object { $onMedia -notcontains $_ }) "$($onMedia.Count) fichiers" }
                else { Add-Check 'Textes du programme d''installation dans le support' 'IGNORE' "boot.wim n'en a aucun en $Language" }
                Write-Host "  absents de sources\$Language : $(@($script:before | ForEach-Object { Read-Name (Join-Path $sources $_) } | Where-Object { $onMedia -notcontains $_ }) -join ', ')"

                $ini = [IO.File]::ReadAllText((Join-Path $sources 'lang.ini'))
                Write-Host $ini.Trim()
                $listed = @(if ($ini -match '(?s)\[Available UI Languages\](.*?)(?=\n\s*\[|$)') { [regex]::Matches($Matches[1], '(?m)^\s*([\w-]+)\s*=') | ForEach-Object { $_.Groups[1].Value } })
                Confirm-None 'lang.ini : langues de l''édition' (Compare-List (@($script:before) + $Language) $listed) ($listed -join ', ')
                Confirm-That 'lang.ini : le même dans boot.wim' { [IO.File]::ReadAllText((Join-Path $setup 'sources\lang.ini')) -eq $ini }
            }
        }

        Invoke-Part 'Retrait' {
            $removed = @($script:before | Where-Object { $_ -ne $Language })
            if (-not $script:mounts.Count) { Add-Check 'Retrait' 'IGNORE' 'l''édition n''est pas montée'; return }
            if (-not $script:isAdded -or -not $removed.Count) { Add-Check 'Retrait' 'IGNORE' 'l''édition n''a qu''une langue'; return }
            # Microsoft : DISM ne retire pas une langue d'une image qui a une installation à finir à son premier démarrage.
            $pending = $script:isPending -or (Test-Path -LiteralPath (Join-Path $mount 'Windows\WinSxS\pending.xml'))
            Write-Host "Installation à finir au premier démarrage : $(if ($pending) { 'oui' } else { 'non' })"
            $lines = @(Invoke-Build 'Retrait' ([ordered]@{ languages = [ordered]@{ remove = $removed } }) 'features' @('--source', $built, '--index', "$Index", '--mounted', $mount) $secondWorkspace $(if ($pending) { 0, 7 } else { 0 }))
            $known = Compare-Language "$edition, après le retrait" $mount -WithCapability -AfterRemoval
            $kept = @($removed | Where-Object { $known.Languages -contains $_ })
            if ($pending -and $kept.Count) {
                # Ce refus est celui de DISM : NTLike doit le dire, sans annoncer un retrait.
                Add-Check 'Seule la langue ajoutée reste' 'IGNORE' "DISM garde $($kept -join ', ') : l'image a une installation à finir au premier démarrage"
                Confirm-None 'Rapport : le refus de DISM' @($kept | Where-Object { $tag = $_; -not @($lines | Where-Object { $_.status -eq 'refused' -and $_.name -eq $tag }).Count })
                Show-Refusal $secondWorkspace
            }
            else {
                Confirm-Line 'Aucun retrait refusé' $lines $secondWorkspace
                Confirm-None 'Seule la langue ajoutée reste' (Compare-List @($Language) $known.Languages)
                Confirm-None 'Composants de langue retirés' @($known.Capabilities | ForEach-Object Name | Where-Object { $_ -match '^Language\.\w+~~~([^~]+)~' -and $removed -contains $Matches[1] })
            }
            Confirm-Equal 'Langue du système inchangée' $Language $known.Interface
            # Ce que DISM garde des langues retirées : les textes des fonctionnalités, et ce qu'il n'a pas fini de retirer.
            Get-WindowsPackage -Path $mount | Where-Object { "$($_.PackageState)" -ne 'Staged' -and $_.PackageName -match "~($(($removed | ForEach-Object { [regex]::Escape($_) }) -join '|'))~" } |
                ForEach-Object { "  reste : $($_.PackageName) | $($_.PackageState)" } | Write-Host
            Confirm-Equal 'État du magasin de composants, après le retrait' 'Healthy' (Repair-WindowsImage -Path $mount -CheckHealth).ImageHealthState
        }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Close-AllImage
    foreach ($item in $scratch, $secondWorkspace) { Remove-Item -LiteralPath $item -Recurse -Force -ErrorAction SilentlyContinue }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'langues'))
