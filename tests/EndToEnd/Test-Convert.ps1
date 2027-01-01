<#
.SYNOPSIS
  Essaie les conversions d'images sur un vrai Windows : ISO, WIM, ESD, SWM, support d'installation et disque virtuel.
.DESCRIPTION
  Chaque résultat est relu sans NTLike : par DISM (éditions, liste des fichiers, montage avec contrôle de la table d'intégrité), dans le
  fichier lui-même (en-tête et description du format WIM), dans le registre du disque virtuel et dans les fichiers du support.

  D'abord la conversion de l'ISO entière en simulation, puis une petite image de Microsoft, son boot.wim (600 Mo, deux éditions, dont celle
  qui démarre) : chaque commande y dure quelques secondes.
    1. Copie telle quelle, refus d'écraser un résultat.
    2. Édition renommée et décrite sur place, copiée sur place, puis supprimée dans un autre fichier.
    3. Recompression, coupée en plein travail puis refaite.
    4. WIM découpé en SWM puis rassemblé, comparé fichier par fichier à l'édition d'origine ; jeu d'une seule partie.
    5. Support fait de deux sources, puis découpé sur place.
  Puis, sans -Quick, l'image d'installation entière (plus de 4 Go : table d'intégrité, clé FAT32) :
    6. ISO vers WIM, édition renommée sur place.
    7. Support de deux éditions, l'une de l'ISO et l'autre de boot.wim, découpé pour une clé FAT32.
    8. Disque virtuel fait depuis ce support découpé, puis capturé.
    9. ESD de la petite image, puis retour en WIM.
  À lancer en administrateur, dans un dossier de travail réservé à l'essai. Dix minutes et 10 Go avec -Quick ; une heure et 30 Go sans.
.EXAMPLE
  .\Test-Convert.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -Quick
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    # ISO de Windows, ou son adresse https : elle n'est téléchargée qu'après les contrôles qui s'en passent.
    [Parameter(Mandatory)] [string] $Image,
    # Édition de l'image d'installation dont sont faits le support et le disque virtuel.
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-conversion',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')

# Chemins entiers, à la façon de Windows : le montage d'une ISO et DISM n'en lisent pas d'autres.
$Program = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Program)
$WorkDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDirectory)
$ReportDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
if ($Image -notmatch '^https://') { $Image = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Image) }
$workspace = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$small = Join-Path $WorkDirectory 'petit.wim'
$copy = Join-Path $WorkDirectory 'copie.wim'
$kept = Join-Path $WorkDirectory 'sans.wim'
$fast = Join-Path $WorkDirectory 'rapide.wim'
$parts = Join-Path $WorkDirectory 'parties.swm'
$back = Join-Path $WorkDirectory 'retour.wim'
$single = Join-Path $WorkDirectory 'seule.swm'
$media = Join-Path $WorkDirectory 'support'
$first = Join-Path $WorkDirectory 'origine.wim'
$large = Join-Path $WorkDirectory 'grand-support'
$disk = Join-Path $WorkDirectory 'atelier.vhdx'
$captured = Join-Path $WorkDirectory 'capture.wim'
$archive = Join-Path $WorkDirectory 'atelier.esd'
$restored = Join-Path $WorkDirectory 'retour-esd.wim'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

# --- Lecture sans NTLike ---

# En-tête et description d'un fichier WIM, ESD ou SWM, lus dans le fichier lui-même, sans NTLike ni DISM (format publié par Microsoft).
function Read-Wim([string] $File) {
    $stream = [IO.File]::Open($File, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $header = New-Object byte[] 208
        if ($stream.Read($header, 0, 208) -ne 208 -or [Text.Encoding]::ASCII.GetString($header, 0, 5) -ne 'MSWIM') { throw "$File n'est pas une image WIM, ESD ou SWM" }
        # Une ressource de l'en-tête : sa taille sur sept octets, un octet de drapeaux, puis sa position. 72 : la description ; 124 : la table d'intégrité.
        $size = [long] 0
        $table = [long] 0
        foreach ($i in 6..0) { $size = $size * 256 + $header[72 + $i]; $table = $table * 256 + $header[124 + $i] }
        $offset = [BitConverter]::ToInt64($header, 80)
        # Les parties d'un jeu découpé qui suivent la première peuvent ne pas porter la description.
        $bytes = New-Object byte[] 0
        if ($size -ge 2) {
            if ($size -gt 64MB -or $offset -lt 208 -or $offset + $size -gt $stream.Length) { throw "$File : description des éditions illisible" }
            $bytes = New-Object byte[] $size
            $stream.Position = $offset
            $read = 0
            while ($read -lt $bytes.Length) {
                $count = $stream.Read($bytes, $read, $bytes.Length - $read)
                if ($count -le 0) { throw "$File : description des éditions coupée" }
                $read += $count
            }
        }
    }
    finally { $stream.Dispose() }
    $document = New-Object System.Xml.XmlDocument
    $document.LoadXml($(if ($bytes.Length) { [Text.Encoding]::Unicode.GetString($bytes).TrimStart([char] 0xFEFF).TrimEnd([char] 0) } else { '<WIM/>' }))
    $editions = foreach ($node in $document.SelectNodes('/WIM/IMAGE')) {
        $values = @{}
        foreach ($name in 'NAME', 'DESCRIPTION', 'DISPLAYNAME', 'FLAGS') {
            $found = $node.SelectSingleNode($name)
            $values[$name] = if ($null -ne $found) { $found.InnerText } else { '' }
        }
        [pscustomobject]@{ Index = [int] $node.GetAttribute('INDEX'); Name = $values['NAME']; Description = $values['DESCRIPTION']; DisplayName = $values['DISPLAYNAME']; Flags = $values['FLAGS'] }
    }
    $flags = [BitConverter]::ToUInt32($header, 16)
    [pscustomobject]@{
        Id = (New-Object Guid (, [byte[]] $header[24..39])).ToString()
        Part = [int] [BitConverter]::ToUInt16($header, 40)
        Parts = [int] [BitConverter]::ToUInt16($header, 42)
        Count = [BitConverter]::ToInt32($header, 44)
        # Édition qui démarre : 0 quand il n'y en a pas.
        Boot = [BitConverter]::ToInt32($header, 120)
        Integrity = $table -gt 0
        Compression = $(if (-not ($flags -band 2)) { 'aucune' } elseif ($flags -band 0x80000) { 'LZMS' } elseif ($flags -band 0x40000) { 'LZX' } elseif ($flags -band 0x20000) { 'XPRESS' } else { 'inconnue' })
        Editions = @($editions)
    }
}

# Une édition lue par DISM : ce qui doit rester le même d'un format à l'autre.
function Get-Edition([string] $File, [int] $Number) {
    $edition = Get-WindowsImage -ImagePath $File -Index $Number
    [pscustomobject]@{
        Name = "$($edition.ImageName)"; Description = "$($edition.ImageDescription)"; Size = [long] $edition.ImageSize; Files = [long] $edition.FileCount; Folders = [long] $edition.DirectoryCount
        Architecture = "$($edition.Architecture)"; Edition = "$($edition.EditionId)"; Version = "$($edition.Version)"; Languages = @($edition.Languages) -join ','
    }
}

# Fichiers et dossiers d'une édition, d'après DISM. Le cmdlet qui les donne, Get-WindowsImageContent, ouvre l'image en écriture : dans une ISO, Windows
# le lui refuse.
function Get-EditionContent([string] $File, [int] $Number) {
    $lines = @(& (Join-Path $env:SystemRoot 'System32\dism.exe') /English /List-Image "/ImageFile:$File" "/Index:$Number")
    if ($LASTEXITCODE -ne 0) { throw "DISM ne donne pas les fichiers de l'édition $Number de $File : code $LASTEXITCODE. $(@($lines | Where-Object { $_ } | Select-Object -Last 3) -join ' ')" }
    $lines | Where-Object { $_.StartsWith('\') }
}

# Ce qui n'est que dans une des deux listes : « - » pour la première, « + » pour la seconde.
function Compare-List([string[]] $Expected, [string[]] $Actual) {
    $left = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $right = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in $Expected) { $null = $left.Add($line) }
    foreach ($line in $Actual) { $null = $right.Add($line) }
    foreach ($line in $left) { if (-not $right.Contains($line)) { "- $line" } }
    foreach ($line in $right) { if (-not $left.Contains($line)) { "+ $line" } }
}

# Deux éditions de même contenu, d'après DISM : taille, nombres de fichiers et de dossiers, architecture, édition, version et langues.
function Confirm-Same([string] $Label, $Expected, $Actual) {
    $wrong = foreach ($name in 'Size', 'Files', 'Folders', 'Architecture', 'Edition', 'Version', 'Languages') {
        if ("$($Expected.$name)" -ne "$($Actual.$name)") { '{0} : {1} au lieu de {2}' -f $name, $Actual.$name, $Expected.$name }
    }
    Confirm-None $Label @($wrong) 7 ('valeurs, {0:N0} fichiers' -f $Actual.Files)
}

# Deux éditions qui ont les mêmes fichiers et dossiers, d'après la liste qu'en donne DISM.
function Confirm-SameList([string] $Label, [string] $Source, [int] $SourceNumber, [string] $Result, [int] $ResultNumber) {
    $expected = @(Get-EditionContent $Source $SourceNumber)
    $found = @(Get-EditionContent $Result $ResultNumber)
    Confirm-None $Label @(Compare-List $expected $found) $expected.Count 'fichiers et dossiers'
}

# Un fichier d'images relu de deux façons : par DISM, et dans le fichier lui-même. $Names : noms écrits dans le fichier ; ceux que DISM montre
# sont ceux qu'il a montrés de la source. $Boot : édition qui doit démarrer ; -1 : sans objet.
function Confirm-Wim([string] $Label, [string] $File, [string[]] $Names, [int] $Boot = -1) {
    $wim = Read-Wim $File
    $visible = @($Names | ForEach-Object { if ($script:ShownNames.ContainsKey($_)) { $script:ShownNames[$_] } else { $_ } })
    Write-Host ('{0} : {1:N0} Mo, compression {2}, {3} édition(s), démarre sur {4}' -f (Split-Path -Leaf $File), ((Get-Item -LiteralPath $File).Length / 1MB), $wim.Compression, $wim.Count, $wim.Boot)
    Confirm-Equal "$Label : éditions lues par DISM" ($visible -join ' | ') (@(Get-WindowsImage -ImagePath $File | Sort-Object ImageIndex | ForEach-Object ImageName) -join ' | ')
    Confirm-Equal "$Label : éditions écrites dans le fichier" ($Names -join ' | ') (@($wim.Editions | Sort-Object Index | ForEach-Object Name) -join ' | ')
    Confirm-That "$Label : table d'intégrité écrite" { $wim.Integrity }
    if ($Boot -lt 0) { return }
    Confirm-Equal "$Label : édition qui démarre" $Boot $wim.Boot
    # Ce que DISM en dit lui-même, s'il le dit : affiché, pour lire un échec.
    $told = foreach ($number in 1..$Names.Count) {
        $property = (Get-WindowsImage -ImagePath $File -Index $number).PSObject.Properties['ImageBootable']
        if ($null -ne $property) { "$number : $($property.Value)" }
    }
    if ($told) { Write-Host "DISM, édition qui démarre : $(@($told) -join ', ')" }
}

# Monte l'ISO le temps d'un bloc, qui reçoit son lecteur (« E: »).
function Use-Iso([scriptblock] $Reading) {
    $mounted = Mount-DiskImage -ImagePath $Image -PassThru
    try {
        $letter = ''
        foreach ($attempt in 1..20) {
            $letter = "$($mounted | Get-Volume -ErrorAction SilentlyContinue | ForEach-Object DriveLetter)".Trim([char[]] @(0, 32))
            if ($letter) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $letter) { throw "Aucune lettre de lecteur pour $Image" }
        & $Reading "${letter}:"
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
}

# Ouvre un disque virtuel en lecture seule le temps d'un bloc, qui reçoit la racine de son Windows (« F:\ ») et ses partitions.
function Use-Disk([string] $File, [scriptblock] $Reading) {
    Mount-DiskImage -ImagePath $File -Access ReadOnly | Out-Null
    try {
        $root = ''
        $refusal = ''
        $partitions = @()
        foreach ($attempt in 1..20) {
            $found = Get-DiskImage -ImagePath $File | Get-Disk -ErrorAction SilentlyContinue
            if ($found) {
                # Selon ses réglages, Windows laisse hors ligne un disque qu'il découvre : ses partitions n'ont alors pas de lettre.
                if ($found.IsOffline) {
                    Write-Host "Disque $($found.Number) hors ligne : mis en ligne."
                    try { Set-Disk -Number $found.Number -IsOffline $false -ErrorAction Stop } catch { $refusal = $_.Exception.Message }
                }
                $partitions = @(Get-Partition -DiskNumber $found.Number -ErrorAction SilentlyContinue)
                foreach ($partition in $partitions | Where-Object { 'System', 'Reserved', 'Recovery' -notcontains "$($_.Type)" }) {
                    $letter = "$($partition.DriveLetter)".Trim([char[]] @(0, 32))
                    if ($letter -and (Test-Path -LiteralPath "${letter}:\Windows\System32\config\SOFTWARE")) { $root = "${letter}:\" }
                    # Windows ne donne pas toujours de lettre aux partitions d'un disque ouvert en lecture seule.
                    elseif (-not $letter -and $attempt -gt 4) {
                        try { Add-PartitionAccessPath -DiskNumber $found.Number -PartitionNumber $partition.PartitionNumber -AssignDriveLetter -ErrorAction Stop } catch { $refusal = $_.Exception.Message }
                    }
                }
            }
            if ($root) { break }
            Start-Sleep -Milliseconds 500
        }
        foreach ($partition in $partitions) {
            Write-Host ('  partition {0} : {1}, {2:N0} Mo à partir de {3:N0} Mo, lettre « {4} »' -f $partition.PartitionNumber, $partition.Type, ($partition.Size / 1MB), ($partition.Offset / 1MB), "$($partition.DriveLetter)".Trim([char[]] @(0, 32)))
        }
        if (-not $root) { throw "Aucun Windows lisible dans $File. $refusal" }
        & $Reading $root $partitions
    }
    finally { Dismount-DiskImage -ImagePath $File | Out-Null }
}

# Monte une édition en lecture seule le temps d'un bloc, qui reçoit son dossier. -Verified : DISM contrôle d'abord la table d'intégrité.
function Use-Edition([string] $File, [int] $Number, [scriptblock] $Reading, [switch] $Verified) {
    if ($Verified) {
        New-Item -ItemType Directory -Force -Path $mount | Out-Null
        $watch = [Diagnostics.Stopwatch]::StartNew()
        Mount-WindowsImage -ImagePath $File -Index $Number -Path $mount -ReadOnly -CheckIntegrity | Out-Null
        $script:Mounts.Push($mount)
        Write-Host ('{0}, index {1}, contrôlée et montée en {2:N0} s' -f $File, $Number, $watch.Elapsed.TotalSeconds)
    }
    else { Mount-Install $File $Number $mount -ReadOnly }
    try { & $Reading $mount } finally { Dismount-Install }
}

# Empreinte d'un dossier : tous ses fichiers (« chemin|taille ») et le SHA-256 d'un sur quarante, choisi d'après son nom.
function Get-Fingerprint([string] $Root) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $list = @(Get-FileList $Root)
    $hashes = foreach ($line in $list) {
        $name, $length = $line -split '\|', 2
        if ($length -notmatch '^\d+$') { continue }
        $sum = 0
        foreach ($character in $name.ToUpperInvariant().ToCharArray()) { $sum = ($sum + [int] $character) % 40 }
        if ($sum -ne 0) { continue }
        try { '{0}|{1}' -f $name, (Get-FileHash -LiteralPath (Join-Path $Root $name) -Algorithm SHA256).Hash } catch { "$name|illisible" }
    }
    Write-Host ('{0} fichiers relevés, {1} empreintes calculées, en {2:N0} s' -f $list.Count, @($hashes).Count, $watch.Elapsed.TotalSeconds)
    [pscustomobject]@{ Files = $list; Hashes = @($hashes) }
}

# Une édition a, fichier par fichier, ce que l'édition 2 de boot.wim a dans l'ISO : mêmes chemins, mêmes tailles, mêmes données pour un
# fichier sur quarante. DISM ne la monte qu'après avoir contrôlé la table d'intégrité du fichier.
function Confirm-Content([string] $Label, [string] $File, [int] $Number) {
    if ($null -eq $script:Reference) { Use-Edition $small 2 { param($root) $script:Reference = Get-Fingerprint $root } }
    Use-Edition $File $Number -Verified {
        param($root)
        $found = Get-Fingerprint $root
        Confirm-None "$Label : mêmes fichiers, mêmes tailles" @(Compare-List $script:Reference.Files $found.Files) $script:Reference.Files.Count 'fichiers'
        Confirm-None "$Label : mêmes données" @(Compare-List $script:Reference.Hashes $found.Hashes) $script:Reference.Hashes.Count 'empreintes SHA-256'
    }
}

# Ce que dit le registre d'un Windows hors ligne : édition, version, et état laissé par sysprep.
function Get-OfflineWindows([string] $Root) {
    $script:Offline = $null
    Use-Hive $Root 'SOFTWARE' {
        param($key)
        $state = $key.OpenSubKey('Microsoft\Windows\CurrentVersion\Setup\State')
        $version = $key.OpenSubKey('Microsoft\Windows NT\CurrentVersion')
        try {
            $script:Offline = [pscustomobject]@{
                Edition = "$(if ($null -ne $version) { $version.GetValue('EditionID') })"
                Build = "$(if ($null -ne $version) { $version.GetValue('CurrentBuild') })"
                State = "$(if ($null -ne $state) { $state.GetValue('ImageState') })"
            }
        }
        finally { foreach ($opened in $state, $version) { if ($null -ne $opened) { $opened.Close() } } }
    }
    Write-Host "Registre de $Root : édition $($script:Offline.Edition), version $($script:Offline.Build), état « $($script:Offline.State) »"
    $script:Offline
}

# ei.cfg : l'édition qu'il impose (la ligne qui suit [EditionID]) et tout le reste.
function Split-EditionFile([string] $Text) {
    $others = @()
    $id = ''
    $inside = $false
    foreach ($line in @($Text -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        if ($line -match '^\[') { $inside = $line -eq '[EditionID]'; $others += $line }
        elseif ($inside -and -not $id) { $id = $line }
        else { $others += $line }
    }
    [pscustomobject]@{ Id = $id; Others = $others -join ' ' }
}

# Un support dont les éditions ne sont plus celles de l'ISO ne doit plus en imposer une : ei.cfg garde tout le reste. Un support fait de
# plusieurs sources en reçoit un s'il n'en avait pas ; PID.txt, qui choisit aussi, s'en va dès qu'il y a le choix.
function Confirm-EditionFile([string] $Label, [string] $Folder, [int] $Sources, [int] $Count) {
    $file = Join-Path $Folder 'sources\ei.cfg'
    $found = if (Test-Path -LiteralPath $file) { Split-EditionFile ([IO.File]::ReadAllText($file)) } else { $null }
    if ($null -ne $script:EditionFile) {
        $original = Split-EditionFile $script:EditionFile
        Confirm-That "$Label : ei.cfg n'impose plus d'édition" { $null -ne $found -and -not $found.Id } "l'ISO imposait « $($original.Id) »"
        Confirm-That "$Label : le reste d'ei.cfg est gardé" { $null -ne $found -and $found.Others -eq $original.Others } $original.Others
    }
    elseif ($Sources -gt 1) { Confirm-That "$Label : ei.cfg ajouté, sans édition imposée" { $null -ne $found -and -not $found.Id -and $found.Others -match '^\[Channel\] \S' } $(if ($null -ne $found) { $found.Others } else { 'absent' }) }
    else { Confirm-That "$Label : aucun ei.cfg ajouté" { $null -eq $found } }
    if ($script:IsoFiles -match '^sources\\PID\.txt\|') {
        Confirm-Equal "$Label : PID.txt, gardé pour une seule édition" ($Count -eq 1) (Test-Path -LiteralPath (Join-Path $Folder 'sources\PID.txt'))
    }
}

# Les fichiers du support, hors image d'installation et fichiers qui choisissent l'édition, sont ceux de l'ISO.
function Confirm-MediaFiles([string] $Label, [string] $Folder) {
    $skipped = '^sources\\(install\d*\.(wim|esd|swm)|ei\.cfg|PID\.txt)\|'
    $expected = @($script:IsoFiles | Where-Object { $_ -notmatch $skipped })
    Confirm-None "$Label : les autres fichiers sont ceux de l'ISO" @(Compare-List $expected @(Get-FileList $Folder | Where-Object { $_ -notmatch $skipped })) $expected.Count 'fichiers'
}

# --- NTLike ---

# Avertissements qu'une conversion a affichés pour ses étapes, sur une ligne chacun.
function Get-Notice($Answer) { @("$($Answer.Text)`n$($Answer.Errors)" -split '\r?\n' | Where-Object { $_ -match '^\s*Avertissement\s*:' } | ForEach-Object { $_.Trim() }) }

# Lance une commande de conversion et rend sa réponse. Son texte va dans le journal de l'essai. Un code inattendu arrête la partie, après la
# fin des journaux : ce qui suit ne jugerait rien.
function Invoke-Conversion([string] $Label, [string[]] $Arguments, [int] $Expected = 0) {
    $answer = Invoke-Program (@('image') + $Arguments + @('--workspace', $workspace, '--yes'))
    if ($answer.Text) { Write-Host $answer.Text }
    Confirm-Equal "$Label : code de sortie" $Expected $answer.Code
    if ($answer.Code -ne $Expected) {
        Show-Build $workspace $true
        # La cause que donne NTLike, code de DISM compris : le résumé des échecs, à la fin du journal, la reprend.
        $cause = if ($answer.Text -match '(?m)^\s*Étape en échec[^\n]*\n\s*(\S[^\r\n]*)') { $Matches[1] } else { ($answer.Errors -split '\r?\n')[0] }
        throw "$Label : code $($answer.Code) au lieu de $Expected. $cause"
    }
    $answer
}

# Après une conversion, finie ou refusée : ni dossier de travail ou original mis de côté près du résultat, ni fichiers temporaires.
function Confirm-NoRemains([string] $Label) {
    $left = @(Get-ChildItem -LiteralPath $WorkDirectory -Force -Recurse -Depth 2 -ErrorAction SilentlyContinue | Where-Object Name -match '\.ntlike(-ancien(-\d+)?)?(\.vhdx?)?$' | ForEach-Object FullName)
    $temporary = Join-Path $workspace 'Temp\conversion'
    if (Test-Path -LiteralPath $temporary) { $left += $temporary }
    Confirm-Equal "$Label : rien ne reste près du résultat" '' ($left -join ', ')
}

# Programmes lancés par un autre, puis par ceux-là, dans un relevé de Win32_Process. Windows réemploie les numéros : un programme n'est jamais
# plus ancien que celui qui l'a lancé.
function Get-Descendant($All, [int] $Id, [DateTime] $Since) {
    $family = @([pscustomobject]@{ ProcessId = $Id; CreationDate = $Since })
    for ($i = 0; $i -lt $family.Count; $i++) {
        $parent = $family[$i]
        foreach ($child in $All | Where-Object { $_.ParentProcessId -eq $parent.ProcessId -and $_.CreationDate -ge $parent.CreationDate -and $family.ProcessId -notcontains $_.ProcessId }) {
            $family += $child
            $child
        }
    }
}

# Lance une conversion et tue NTLike, lui seul, quand DISM écrit le résultat depuis deux secondes. $script:Cut dit si la coupure a eu lieu.
function Stop-Conversion([string] $Label, [string[]] $Arguments) {
    $script:Cut = $false
    $log = Join-Path $ReportDirectory 'conversion-coupee'
    $line = @('image') + $Arguments + @('--workspace', $workspace, '--yes')
    Write-Host ('> ntlike {0}' -f ($line -join ' '))
    $begun = Get-Date
    $process = Start-Process -FilePath $Program -ArgumentList @($line | ForEach-Object { '"' + $_ + '"' }) -PassThru -NoNewWindow -RedirectStandardOutput "$log.txt" -RedirectStandardError "$log.erreurs.txt"
    # Sans cette lecture, le code de sortie n'est plus connu après la fin.
    $null = $process.Handle
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $working = $false
    while (-not $working -and -not $process.WaitForExit(200) -and $watch.Elapsed.TotalMinutes -lt 20) {
        $working = [bool] @(Get-Process -Name 'dism' -ErrorAction SilentlyContinue | Where-Object { try { $_.StartTime -ge $begun -and ((Get-Date) - $_.StartTime).TotalSeconds -ge 2 } catch { $false } }).Count
    }
    $finished = $process.HasExited
    $all = @(Get-CimInstance Win32_Process)
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    $process.WaitForExit()
    $children = @(Get-Descendant $all $process.Id $begun | Where-Object Name -notmatch '^conhost')
    $alive = @()
    foreach ($attempt in 1..20) {
        $alive = @($children | Where-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue })
        if (-not $alive.Count) { break }
        Start-Sleep -Milliseconds 500
    }
    Write-Host ('Arrêt après {0:N0} s, code {1}. Programmes lancés : {2}' -f $watch.Elapsed.TotalSeconds, $process.ExitCode, (@($children | ForEach-Object Name) -join ', '))
    foreach ($name in "$log.txt", "$log.erreurs.txt") { Get-Content -LiteralPath $name -Tail 15 -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host }
    foreach ($child in $alive) { Stop-Process -Id $child.ProcessId -Force -ErrorAction SilentlyContinue }
    if (-not $working) {
        # Sans coupure, la reprise n'est pas essayée : un échec, que la conversion ait fini trop vite pour l'essai ou se soit arrêtée seule.
        Add-Check "$Label : coupée en plein travail" 'ECHEC' $(if ($finished) { "conversion finie avant la coupure, code $($process.ExitCode)" } else { 'DISM jamais lancé en vingt minutes' })
        if (-not $finished -or $process.ExitCode -ne 0) { Show-Build $workspace $true }
        return
    }
    $script:Cut = $true
    Add-Check "$Label : coupée en plein travail" 'OK' ('{0:N0} s après le départ' -f $watch.Elapsed.TotalSeconds)
    Confirm-None "$Label : les programmes lancés s'arrêtent avec NTLike" @($alive | ForEach-Object Name) $children.Count 'programmes'
    Write-Host "Restes de la coupure : $(@(Get-ChildItem -LiteralPath $WorkDirectory -Force | Where-Object Name -match '\.ntlike' | ForEach-Object Name) -join ', ')"
}

# Détache et supprime ce que l'essai, ou un essai précédent arrêté avant la fin, a laissé : ses fichiers et dossiers, ce que NTLike a posé à
# côté d'eux (« .ntlike », « .ntlike-ancien ») et les copies de ruches. L'ISO téléchargée reste, comme tout ce qui n'est pas à l'essai.
function Clear-Trial {
    foreach ($file in $disk, "$disk.ntlike.vhdx") {
        try { if ((Test-Path -LiteralPath $file) -and (Get-DiskImage -ImagePath $file).Attached) { Dismount-DiskImage -ImagePath $file | Out-Null } }
        catch { Write-Host "Détachement de $file : $($_.Exception.Message)" }
    }
    $own = @($workspace, $mount, $small, $copy, $kept, $fast, $back, $single, $media, $first, $large, $disk, $captured, $archive, $restored | ForEach-Object { [regex]::Escape((Split-Path -Leaf $_)) }) + @('parties\d*\.swm', 'rien\.wim', 'texte\.wim')
    $pattern = '^(' + ($own -join '|') + ')(\.ntlike.*)?$|\.hiv(\.|$)'
    Clear-Work @(Get-ChildItem -LiteralPath $WorkDirectory -Force | Where-Object Name -match $pattern | ForEach-Object FullName)
}

$script:ProgramWorks = $script:IsoRead = $script:CopyDone = $script:EditDone = $script:MediaDone = $script:GatherDone = $false
$script:RoomFound = $script:LargeDone = $script:MergeDone = $script:SplitDone = $script:DiskDone = $script:Cut = $false
$script:Reference = $script:EditionFile = $script:Offline = $script:InImage = $script:OnDisk = $null
$script:IsoFiles = $script:IsoEditions = $script:IsoNames = $script:BootNames = @()
# Nom écrit dans l'image (NAME) : nom que DISM en montre (DISPLAYNAME). Un Windows traduit garde le premier en anglais.
$script:ShownNames = @{}
$script:BootIndex = 0
try {
    # Un essai arrêté avant la fin a pu laisser un disque attaché ou une image montée.
    Clear-Trial

    Invoke-Part 'Programme' {
        $answer = Invoke-Program @('version')
        Write-Host $answer.Text
        Confirm-Equal 'ntlike démarre' 0 $answer.Code
        $script:ProgramWorks = $answer.Code -eq 0
        # Refus qui se passent d'image : rien ne doit être écrit.
        $nothing = Join-Path $WorkDirectory 'rien.wim'
        $null = Invoke-Conversion 'Source absente' @('convert', (Join-Path $WorkDirectory 'absente.wim'), '-o', $nothing) 2
        $wrong = Join-Path $WorkDirectory 'texte.wim'
        [IO.File]::WriteAllText($wrong, 'Ceci est un texte, pas une image.')
        $null = Invoke-Conversion 'Fichier qui n''est pas une image' @('convert', $wrong, '-o', $nothing) 2
        $null = Invoke-Conversion 'Compression inconnue' @('convert', $wrong, '-o', $nothing, '--compression', 'zip') 2
        Confirm-That 'Refus : aucun résultat écrit' { -not (Test-Path -LiteralPath $nothing) }
        Confirm-NoRemains 'Refus'
        Remove-Item -LiteralPath $wrong -Force
    }

    if ($Image -match '^https://') {
        Invoke-Part "Téléchargement de l'ISO" {
            $local = Join-Path $WorkDirectory 'source.iso'
            Save-Download $Image $local
            Write-Host ('{0} : {1:N1} Go' -f $local, ((Get-Item -LiteralPath $local).Length / 1GB))
            $script:Image = $local
        } $script:ProgramWorks
    }

    Invoke-Part "Lecture de l'ISO" {
        Assert-Input
        Use-Iso {
            param($drive)
            $install = Get-ChildItem -LiteralPath "$drive\sources" -File | Where-Object Name -match '^install\.(wim|esd|swm)$' | Select-Object -First 1
            if (-not $install) { throw "Pas d'image d'installation dans $Image" }
            Write-Host ('{0} : {1:N1} Go' -f $install.FullName, ($install.Length / 1GB))
            $script:IsoEditions = @(Get-WindowsImage -ImagePath $install.FullName | Sort-Object ImageIndex | ForEach-Object { Get-Edition $install.FullName $_.ImageIndex })
            $script:IsoNames = @((Read-Wim $install.FullName).Editions | Sort-Object Index | ForEach-Object Name)
            $script:IsoFiles = @(Get-FileList "$drive\")
            $config = Join-Path "$drive\sources" 'ei.cfg'
            if (Test-Path -LiteralPath $config) { $script:EditionFile = [IO.File]::ReadAllText($config) }
            Copy-Item -LiteralPath "$drive\sources\boot.wim" -Destination $small
            [IO.File]::SetAttributes($small, 'Normal')
        }
        Confirm-That 'ISO détachée après sa lecture' { -not (Get-DiskImage -ImagePath $Image).Attached }
        $number = 0
        foreach ($edition in $script:IsoEditions) {
            $script:ShownNames[$script:IsoNames[$number]] = $edition.Name
            $number++
            Write-Host ('  {0} : {1} (dans le fichier : {2}), {3}, {4}, {5:N1} Go, {6:N0} fichiers' -f $number, $edition.Name, $script:IsoNames[$number - 1], $edition.Edition, $edition.Version, ($edition.Size / 1GB), $edition.Files)
        }
        Write-Host "ei.cfg de l'ISO : $(if ($null -ne $script:EditionFile) { ($script:EditionFile -split '\r?\n' | Where-Object { $_ }) -join ' ' } else { 'absent' }) ; $($script:IsoFiles.Count) fichiers"
        if ($Index -lt 1 -or $Index -gt $script:IsoEditions.Count) { throw "Pas d'édition $Index dans $Image, qui en a $($script:IsoEditions.Count)" }
        $wim = Read-Wim $small
        $names = @($wim.Editions | ForEach-Object Name) -join ' | '
        Write-Host ('boot.wim : {0:N0} Mo, compression {1}, démarre sur {2}, table d''intégrité : {3} ; éditions : {4}' -f ((Get-Item -LiteralPath $small).Length / 1MB), $wim.Compression, $wim.Boot, $wim.Integrity, $names)
        if ($wim.Count -lt 2) { throw "boot.wim n'a qu'une édition : l'essai en demande deux" }
        $script:BootNames = @($wim.Editions | Sort-Object Index | ForEach-Object Name)
        foreach ($number in 1..$wim.Count) {
            $edition = Get-Edition $small $number
            $script:ShownNames[$script:BootNames[$number - 1]] = $edition.Name
            Write-Host ('  {0} : {1}, {2}, {3}, {4:N2} Go, {5:N0} fichiers' -f $number, $edition.Name, $edition.Edition, $edition.Version, ($edition.Size / 1GB), $edition.Files)
        }
        $script:BootIndex = $wim.Boot
        $script:IsoRead = $true
    } $script:ProgramWorks

    Invoke-Part "Conversion de l'ISO, simulée" {
        # NTLike lit lui-même toute l'ISO de Microsoft, sans la monter : il ne doit rien reprocher à ses éditions, ni écrire quoi que ce soit.
        $answer = Invoke-Conversion 'Simulation' @('convert', $Image, '-o', $media, '--format', 'swm', '--what-if')
        Confirm-Equal "Simulation : rien à redire à l'ISO de Microsoft" '' (@([regex]::Matches($answer.Text, 'NTL-IMG-\d+') | ForEach-Object Value | Sort-Object -Unique) -join ', ')
        Confirm-That 'Simulation : rien écrit' { -not (Test-Path -LiteralPath $media) }
        Confirm-NoRemains 'Simulation'
    } $script:IsoRead

    Invoke-Part 'Petite image : copie telle quelle' {
        $null = Invoke-Conversion 'Copie' @('convert', $small, '-o', $copy)
        Confirm-NoRemains 'Copie'
        Confirm-Wim 'Copie' $copy $script:BootNames $script:BootIndex
        Confirm-Equal 'Copie : compression gardée' (Read-Wim $small).Compression (Read-Wim $copy).Compression
        $script:CopyDone = $true
        # Un résultat déjà là n'est pas remplacé sans --force.
        $before = Get-Item -LiteralPath $copy
        $answer = Invoke-Conversion 'Résultat déjà là' @('convert', $small, '-o', $copy) 3
        Confirm-That 'Résultat déjà là : le refus dit pourquoi' { $answer.Text -match 'NTL-IMG-004' } 'NTL-IMG-004'
        $after = Get-Item -LiteralPath $copy
        Confirm-That 'Résultat déjà là : fichier intact' { $after.Length -eq $before.Length -and $after.LastWriteTimeUtc -eq $before.LastWriteTimeUtc }
        Confirm-NoRemains 'Résultat déjà là'
        # La table d'intégrité d'une copie est celle de sa source ou, quand la source n'en a pas, celle que NTLike a calculée lui-même.
        Confirm-Content 'Copie, édition 2' $copy 2
    } $script:IsoRead

    Invoke-Part 'Petite image : édition renommée et décrite sur place' {
        $null = Invoke-Conversion 'Édition renommée' @('edit', $copy, '--name', '1=Référence', '--describe', "1=Poste de l'atelier, été")
        Confirm-NoRemains 'Édition renommée'
        Confirm-Wim 'Édition renommée' $copy (@('Référence') + @($script:BootNames | Select-Object -Skip 1)) $script:BootIndex
        Confirm-Equal 'Édition renommée : description lue par DISM' "Poste de l'atelier, été" (Get-Edition $copy 1).Description
        Confirm-Equal "Édition renommée : nom montré par le programme d'installation" 'Référence' "$((Read-Wim $copy).Editions | Where-Object Index -eq 1 | ForEach-Object DisplayName)"
        $script:EditDone = $true
        # NTLike a refait la description et déplacé la table d'intégrité, que DISM contrôle ici ; l'édition 2 n'a pas dû changer.
        Confirm-Content 'Édition renommée, édition 2' $copy 2
    } $script:CopyDone

    Invoke-Part 'Petite image : édition copiée sur place' {
        # DISM refait tout le fichier, qui a ensuite deux fois le même contenu sous deux noms.
        $names = @((Read-Wim $copy).Editions | Sort-Object Index | ForEach-Object Name) + @("Atelier d'Étienne")
        $null = Invoke-Conversion 'Édition copiée' @('edit', $copy, '--duplicate', "1=Atelier d'Étienne")
        Confirm-NoRemains 'Édition copiée'
        Confirm-Wim 'Édition copiée' $copy $names $script:BootIndex
        Confirm-Same 'Édition copiée : le contenu de son modèle' (Get-Edition $small 1) (Get-Edition $copy $names.Count)
        Confirm-SameList 'Édition copiée : les fichiers de son modèle' $small 1 $copy $names.Count
    } $script:EditDone

    Invoke-Part 'Petite image : édition supprimée, dans un autre fichier' {
        # Le fichier de départ a, ou non, l'édition copiée plus haut : ce qui est attendu se lit dans le fichier.
        $before = Read-Wim $copy
        $names = @($before.Editions | Sort-Object Index | ForEach-Object Name)
        $null = Invoke-Conversion 'Édition supprimée' @('edit', $copy, '--delete', '1', '-o', $kept)
        Confirm-NoRemains 'Édition supprimée'
        Confirm-Wim 'Édition supprimée' $kept @($names | Select-Object -Skip 1) ([Math]::Max(0, $before.Boot - 1))
        Confirm-Equal "Édition supprimée : le fichier d'origine garde ses éditions" ($names -join ' | ') (@((Read-Wim $copy).Editions | Sort-Object Index | ForEach-Object Name) -join ' | ')
    } $script:EditDone
    Clear-Work @($copy, $kept)

    Invoke-Part 'Petite image : recompression, coupée puis refaite' {
        $line = @('convert', $small, '-o', $fast, '--compression', 'fast')
        Stop-Conversion 'Coupure' $line
        if ($script:Cut) { Confirm-That 'Coupure : rien à la place du résultat' { -not (Test-Path -LiteralPath $fast) } }
        elseif (Test-Path -LiteralPath $fast) { Remove-Item -LiteralPath $fast -Force }
        # La conversion suivante retire d'abord ce que la coupure a laissé.
        $null = Invoke-Conversion 'Recompression' $line
        Confirm-NoRemains 'Recompression'
        Confirm-Wim 'Recompression' $fast $script:BootNames $script:BootIndex
        Confirm-Equal 'Recompression : compression rapide' 'XPRESS' (Read-Wim $fast).Compression
        Confirm-Same 'Recompression : même contenu' (Get-Edition $small 1) (Get-Edition $fast 1)
        Remove-Item -LiteralPath $fast -Force
    } $script:IsoRead

    Invoke-Part 'Petite image : découpée, puis rassemblée' {
        $null = Invoke-Conversion 'Découpage' @('convert', $small, '-o', $parts, '--part-size', '100')
        Confirm-NoRemains 'Découpage'
        $files = @(Get-ChildItem -Path (Join-Path $WorkDirectory 'parties*.swm') | Sort-Object { [int] ($_.BaseName -replace '\D') })
        $headers = @($files | ForEach-Object { Read-Wim $_.FullName })
        foreach ($file in $files) { Write-Host ('  {0} : {1:N1} Mo' -f $file.Name, ($file.Length / 1MB)) }
        Confirm-That 'Découpage : plusieurs parties' { $files.Count -ge 2 } "$($files.Count) partie(s)"
        # DISM ne dépasse la taille demandée que pour un fichier plus grand qu'elle : boot.wim n'en a pas.
        Confirm-That 'Découpage : parties de 100 Mo' { ($files | Measure-Object Length -Maximum).Maximum -le 150MB } ('la plus grande : {0:N1} Mo' -f (($files | Measure-Object Length -Maximum).Maximum / 1MB))
        Confirm-Equal 'Découpage : parties numérotées dans l''ordre' (@(1..$files.Count) -join ' ') (@($headers | ForEach-Object Part) -join ' ')
        Confirm-That 'Découpage : un seul jeu' { @($headers | ForEach-Object { "$($_.Id) $($_.Parts)" } | Sort-Object -Unique).Count -eq 1 -and $headers[0].Parts -eq $files.Count }
        Confirm-Equal 'Découpage : éditions écrites dans la première partie' ($script:BootNames -join ' | ') (@($headers[0].Editions | ForEach-Object Name) -join ' | ')
        # Fait de Windows que seul un vrai DISM établit : lit-il un jeu par sa première partie ? Le rassemblement, lui, est jugé plus bas.
        try { Write-Host "DISM lit la première partie seule : $(@(Get-WindowsImage -ImagePath $parts | ForEach-Object ImageName) -join ' | ')" }
        catch { Write-Host "DISM ne lit pas la première partie seule : $($_.Exception.Message)" }
        Write-Host "La première partie dit démarrer sur l'édition $($headers[0].Boot)."

        $null = Invoke-Conversion 'Rassemblement' @('convert', $parts, '-o', $back)
        Confirm-NoRemains 'Rassemblement'
        $script:GatherDone = $true
        # L'édition qui démarre est celle que le jeu désigne : DISM peut ne pas l'avoir gardée en découpant.
        Confirm-Wim 'Rassemblement' $back $script:BootNames $(if ($headers[0].Boot -ge 1 -and $headers[0].Boot -le $script:BootNames.Count) { $headers[0].Boot } else { 0 })
        foreach ($number in 1..$script:BootNames.Count) {
            Confirm-Same "Rassemblement : édition $number, même contenu" (Get-Edition $small $number) (Get-Edition $back $number)
            Confirm-SameList "Rassemblement : édition $number, mêmes fichiers" $small $number $back $number
        }
        Remove-Item -Path (Join-Path $WorkDirectory 'parties*.swm') -Force
    } $script:IsoRead

    Invoke-Part 'Petite image : fichier par fichier' {
        Confirm-Content 'Rassemblement' $back 2
        Remove-Item -LiteralPath $back -Force
    } $script:GatherDone

    Invoke-Part 'Petite image : jeu d''une seule partie' {
        # DISM refuse de découper une image qui tient dans une partie : NTLike en fait la seule du jeu, que DISM doit lire.
        $null = Invoke-Conversion 'Une seule partie' @('convert', $small, '-o', $single, '--index', '2', '--compression', 'fast')
        Confirm-NoRemains 'Une seule partie'
        Confirm-Equal 'Une seule partie : un fichier' 'seule.swm' (@(Get-ChildItem -Path (Join-Path $WorkDirectory 'seule*.swm') | ForEach-Object Name) -join ', ')
        Confirm-Wim 'Une seule partie' $single @($script:BootNames[1]) $(if ($script:BootIndex -eq 2) { 1 } else { 0 })
        Confirm-SameList 'Une seule partie : les fichiers de son modèle' $small 2 $single 1
        Remove-Item -LiteralPath $single -Force
    } $script:IsoRead

    Invoke-Part 'Support fait de deux sources' {
        # Le support vient de l'ISO ; son image d'installation, de la seule édition demandée à la seconde source.
        $null = Invoke-Conversion 'Support' @('merge', $Image, $small, '-o', $media, '--index', '2:2')
        Confirm-NoRemains 'Support'
        Confirm-That 'Support : ISO détachée' { -not (Get-DiskImage -ImagePath $Image).Attached }
        Confirm-Wim 'Support' (Join-Path $media 'sources\install.wim') @($script:BootNames[1])
        Confirm-MediaFiles 'Support' $media
        Confirm-Equal "Support : boot.wim est celui de l'ISO" (Get-FileHash -LiteralPath $small -Algorithm SHA256).Hash (Get-FileHash -LiteralPath (Join-Path $media 'sources\boot.wim') -Algorithm SHA256).Hash
        Confirm-EditionFile 'Support' $media 1 1
        $script:MediaDone = $true
    } $script:IsoRead

    Invoke-Part 'Support découpé sur place' {
        $config = Join-Path $media 'sources\ei.cfg'
        $before = if (Test-Path -LiteralPath $config) { [IO.File]::ReadAllText($config) } else { '' }
        $null = Invoke-Conversion 'Support découpé' @('convert', $media, '-o', $media, '--format', 'swm', '--part-size', '100', '--force')
        Confirm-NoRemains 'Support découpé'
        $files = @(Get-ChildItem -LiteralPath (Join-Path $media 'sources') -File | Where-Object Name -match '^install\d*\.(wim|esd|swm)$' | Sort-Object Name)
        foreach ($file in $files) { Write-Host ('  {0} : {1:N1} Mo' -f $file.Name, ($file.Length / 1MB)) }
        $names = @($files | ForEach-Object Name)
        Confirm-That 'Support découpé : install.wim remplacé par ses parties' { @($files | Where-Object Extension -ne '.swm').Count -eq 0 -and $files.Count -ge 2 -and $names -contains 'install.swm' } ($names -join ', ')
        Confirm-Equal 'Support découpé : éditions écrites dans la première partie' $script:BootNames[1] (@((Read-Wim (Join-Path $media 'sources\install.swm')).Editions | ForEach-Object Name) -join ' | ')
        Confirm-MediaFiles 'Support découpé' $media
        Confirm-Equal 'Support découpé : ei.cfg inchangé' $before $(if (Test-Path -LiteralPath $config) { [IO.File]::ReadAllText($config) } else { '' })
    } $script:MediaDone
    Clear-Work @($media)

    if ($Quick) { Write-Host "Variante légère : ni l'image d'installation entière (ISO vers WIM, support FAT32, disque virtuel, capture), ni l'ESD." }
    else {
        Invoke-Part "Image d'installation : ISO vers WIM" {
            # Au plus fort, le disque virtuel (13 Go), sa capture (10 Go) et ce qui est déjà là.
            $free = Get-FreeSpace $WorkDirectory
            if ($free -lt 30) { throw ('{0:N0} Go libres dans {1} : la suite en demande 30' -f $free, $WorkDirectory) }
            $script:RoomFound = $true
            $null = Invoke-Conversion 'ISO vers WIM' @('convert', $Image, '-o', $first)
            Confirm-NoRemains 'ISO vers WIM'
            Confirm-That 'ISO vers WIM : ISO détachée' { -not (Get-DiskImage -ImagePath $Image).Attached }
            Confirm-Wim 'ISO vers WIM' $first $script:IsoNames
            Confirm-Same "ISO vers WIM : même contenu que l'ISO" $script:IsoEditions[$Index - 1] (Get-Edition $first $Index)
            $script:LargeDone = $true
        } $script:IsoRead

        Invoke-Part "Image d'installation : édition renommée sur place" {
            $null = Invoke-Conversion 'Grand fichier' @('edit', $first, '--name', "$Index=Référence")
            Confirm-NoRemains 'Grand fichier'
            $names = @($script:IsoNames | ForEach-Object { $_ })
            $names[$Index - 1] = 'Référence'
            Confirm-Wim 'Grand fichier' $first $names
            Confirm-Same 'Grand fichier : même contenu' $script:IsoEditions[$Index - 1] (Get-Edition $first $Index)
            # La table d'intégrité d'un fichier de plus de 4 Go, écrite puis refaite par NTLike, est contrôlée par DISM. Le registre de
            # l'image, lu ici, dira plus bas si le disque virtuel porte bien ce Windows.
            Use-Edition $first $Index -Verified {
                param($root)
                Confirm-That 'Grand fichier : monté par DISM, table d''intégrité contrôlée' { Test-Path -LiteralPath (Join-Path $root 'Windows\System32\ntoskrnl.exe') }
                $script:InImage = Get-OfflineWindows $root
            }
        } $script:LargeDone
        Clear-Work @($first)

        Invoke-Part 'Support de deux éditions, de deux sources' {
            $null = Invoke-Conversion 'Grand support' @('merge', $Image, $small, '-o', $large, '--index', "1:$Index", '--index', '2:1')
            Confirm-NoRemains 'Grand support'
            Confirm-That 'Grand support : ISO détachée' { -not (Get-DiskImage -ImagePath $Image).Attached }
            $install = Join-Path $large 'sources\install.wim'
            Confirm-Wim 'Grand support' $install @($script:IsoNames[$Index - 1], $script:BootNames[0])
            Confirm-Same "Grand support : édition 1, même contenu que l'ISO" $script:IsoEditions[$Index - 1] (Get-Edition $install 1)
            Confirm-Same 'Grand support : édition 2, même contenu que boot.wim' (Get-Edition $small 1) (Get-Edition $install 2)
            Confirm-MediaFiles 'Grand support' $large
            Confirm-EditionFile 'Grand support' $large 2 2
            $script:MergeDone = $true
        } $script:RoomFound

        Invoke-Part 'Support découpé pour une clé FAT32' {
            $null = Invoke-Conversion 'Clé FAT32' @('convert', $large, '-o', $large, '--format', 'swm', '--force')
            Confirm-NoRemains 'Clé FAT32'
            $files = @(Get-ChildItem -LiteralPath (Join-Path $large 'sources') -File | Where-Object Name -match '^install\d*\.(wim|esd|swm)$' | Sort-Object Name)
            foreach ($file in $files) { Write-Host ('  {0} : {1:N2} Go' -f $file.Name, ($file.Length / 1GB)) }
            $names = @($files | ForEach-Object Name)
            Confirm-That 'Clé FAT32 : install.wim remplacé par ses parties' { @($files | Where-Object Extension -ne '.swm').Count -eq 0 -and $names -contains 'install.swm' } ($names -join ', ')
            $big = @(Get-ChildItem -LiteralPath $large -Recurse -File -Force | Where-Object Length -ge 4GB | ForEach-Object Name)
            Confirm-Equal 'Clé FAT32 : aucun fichier de 4 Go ou plus' '' ($big -join ', ')
            Confirm-Equal 'Clé FAT32 : éditions écrites dans la première partie' (@($script:IsoNames[$Index - 1], $script:BootNames[0]) -join ' | ') (@((Read-Wim (Join-Path $large 'sources\install.swm')).Editions | ForEach-Object Name) -join ' | ')
            Confirm-MediaFiles 'Clé FAT32' $large
            $script:SplitDone = $true
        } $script:MergeDone

        Invoke-Part 'Disque virtuel, fait depuis le support découpé' {
            # DISM applique lui-même l'image découpée : la preuve que le jeu de parties est bon.
            $answer = Invoke-Conversion 'Disque virtuel' @('convert', $large, '-o', $disk, '--index', '1')
            Confirm-NoRemains 'Disque virtuel'
            $script:DiskDone = $true
            # NTLike ne fait qu'avertir quand bcdboot ou reagentc laissent le disque sans démarrage ou sans récupération.
            Confirm-Equal 'Disque virtuel : construit sans avertissement' '' ((Get-Notice $answer) -join ' ; ')
            Confirm-That 'Disque virtuel : détaché' { -not (Get-DiskImage -ImagePath $disk).Attached } ('{0:N1} Go' -f ((Get-Item -LiteralPath $disk).Length / 1GB))
            Clear-Work @($large)
            Use-Disk $disk {
                param($root, $partitions)
                $types = @($partitions | ForEach-Object { "$($_.Type)" })
                Confirm-That 'Disque virtuel : partitions de démarrage, de Windows et de récupération' { @('System', 'Basic', 'Recovery' | Where-Object { $types -notcontains $_ }).Count -eq 0 } ($types -join ', ')
                $script:OnDisk = Get-OfflineWindows $root
                Confirm-Equal "Disque virtuel : édition de l'image, d'après son registre" $script:IsoEditions[$Index - 1].Edition $script:OnDisk.Edition
                # Le registre de l'image elle-même, quand il a été lu : même édition, même version, même état laissé par sysprep.
                if ($null -ne $script:InImage) { Confirm-Equal "Disque virtuel : registre de l'image appliquée" ($script:InImage.PSObject.Properties.Value -join ' ') ($script:OnDisk.PSObject.Properties.Value -join ' ') }
                else { Confirm-That "Disque virtuel : version de l'image, d'après son registre" { ".$($script:IsoEditions[$Index - 1].Version)." -like "*.$($script:OnDisk.Build).*" } $script:IsoEditions[$Index - 1].Version }
                # Ce que reagentc a écrit pour l'image de récupération : affiché, sa forme exacte n'est établie que par un vrai Windows.
                $recovery = Join-Path $root 'Windows\System32\Recovery\ReAgent.xml'
                if (Test-Path -LiteralPath $recovery) { Get-Content -LiteralPath $recovery | Where-Object { $_ -match 'ImageLocation' } | ForEach-Object { Write-Host "ReAgent.xml : $($_.Trim())" } }
            }
            Confirm-That 'Disque virtuel : détaché après sa lecture' { -not (Get-DiskImage -ImagePath $disk).Attached }
        } $script:SplitDone

        Invoke-Part 'Disque virtuel capturé' {
            $answer = Invoke-Conversion 'Capture' @('convert', $disk, '-o', $captured, '--name', 'Capturé', '--compression', 'fast')
            Confirm-NoRemains 'Capture'
            Confirm-That 'Capture : disque détaché' { -not (Get-DiskImage -ImagePath $disk).Attached }
            Confirm-Wim 'Capture' $captured @('Capturé')
            $origin = $script:IsoEditions[$Index - 1]
            $found = Get-Edition $captured 1
            Write-Host ('Capture : {0:N1} Go et {1:N0} fichiers ; image appliquée : {2:N1} Go et {3:N0} fichiers' -f ($found.Size / 1GB), $found.Files, ($origin.Size / 1GB), $origin.Files)
            Confirm-Equal 'Capture : édition et architecture' "$($origin.Edition) $($origin.Architecture)" "$($found.Edition) $($found.Architecture)"
            # Le numéro de version d'un Windows 25H2 n'est que dans son registre (26200) : ses fichiers sont ceux de 24H2 (26100). Seul un vrai DISM
            # dit lequel il écrit dans une capture ; la révision est la même des deux façons.
            Confirm-Equal 'Capture : version de Windows, hors numéro de version' ($origin.Version -replace '^(\d+\.\d+)\.\d+', '$1') ($found.Version -replace '^(\d+\.\d+)\.\d+', '$1')
            Write-Host "Capture : version $($found.Version) ; image appliquée : $($origin.Version)"
            # Windows écrit quelques fichiers sur un volume qu'il prépare, et DISM n'en capture pas certains (fichier d'échange, corbeille).
            Confirm-That 'Capture : autant de fichiers, à 2 % près' { [Math]::Abs($found.Files - $origin.Files) -le 0.02 * $origin.Files } "$($found.Files) au lieu de $($origin.Files)"
            Confirm-That 'Capture : même taille, à 6 % près' { [Math]::Abs($found.Size - $origin.Size) -le 0.06 * $origin.Size } ('{0:N2} Go au lieu de {1:N2}' -f ($found.Size / 1GB), ($origin.Size / 1GB))
            # NTLike prévient quand le Windows capturé n'a pas été généralisé : le registre du disque, lu plus haut, dit ce qu'il en est ; à défaut,
            # celui de l'image appliquée.
            $told = "$($answer.Text) $($answer.Errors)"
            $said = if ($told -match 'de sysprep est illisible') { 'état illisible' } elseif ($told -match 'par sysprep : ses copies') { 'non généralisé' } else { 'rien' }
            $registry = if ($null -ne $script:OnDisk) { $script:OnDisk } else { $script:InImage }
            if ($null -eq $registry) { Add-Check 'Capture : avertissement de sysprep' 'IGNORE' "registre jamais lu ; NTLike a dit : $said" }
            else {
                $expected = if ($registry.State -like 'IMAGE_STATE_GENERALIZE_*') { 'rien' } elseif ($registry.State -match '^IMAGE_STATE_\w') { 'non généralisé' } else { 'état illisible' }
                Confirm-Equal "Capture : avertissement de sysprep pour l'état « $($registry.State) »" $expected $said
            }
            # Ce qui manque à la capture et ce qu'elle a de plus, fichier par fichier : affiché, pour resserrer plus tard les deux contrôles à peu près.
            try {
                $watch = [Diagnostics.Stopwatch]::StartNew()
                $list = @(Get-EditionContent $captured 1)
                Use-Iso {
                    param($drive)
                    $install = Get-ChildItem -LiteralPath "$drive\sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
                    if (-not $install) { throw "l'image d'installation de l'ISO est découpée" }
                    $changes = @(Compare-List @(Get-EditionContent $install.FullName $Index) $list)
                    foreach ($sign in '-', '+') {
                        $lines = @($changes | Where-Object { $_.StartsWith($sign) })
                        $title = if ($sign -eq '-') { "fichiers et dossiers de l'image qui manquent" } else { 'fichiers et dossiers en plus' }
                        Write-Host ('Capture, {0} : {1} sur {2} ; {3}' -f $title, $lines.Count, $list.Count, (($lines | Select-Object -First 15) -join ' ; '))
                    }
                }
                Write-Host ('Listes comparées en {0:N0} s' -f $watch.Elapsed.TotalSeconds)
            }
            catch { Write-Host "Capture : listes de fichiers non comparées : $($_.Exception.Message)" }
        } $script:DiskDone
        Clear-Work @($disk, $captured, $large)

        Invoke-Part 'Petite image : ESD, puis retour en WIM' {
            $null = Invoke-Conversion 'ESD' @('convert', $small, '-o', $archive)
            Confirm-NoRemains 'ESD'
            Confirm-Wim 'ESD' $archive $script:BootNames
            Confirm-Equal 'ESD : compression des ESD de Microsoft' 'LZMS' (Read-Wim $archive).Compression
            Write-Host ('ESD : {0:N0} Mo ; le WIM : {1:N0} Mo. Il dit démarrer sur l''édition {2}.' -f ((Get-Item -LiteralPath $archive).Length / 1MB), ((Get-Item -LiteralPath $small).Length / 1MB), (Read-Wim $archive).Boot)
            $marked = (Read-Wim $archive).Boot
            $null = Invoke-Conversion 'Retour en WIM' @('convert', $archive, '-o', $restored)
            Confirm-NoRemains 'Retour en WIM'
            Confirm-Wim 'Retour en WIM' $restored $script:BootNames $(if ($marked -ge 1 -and $marked -le $script:BootNames.Count) { $marked } else { 0 })
            Confirm-Equal 'Retour en WIM : compression des WIM' 'LZX' (Read-Wim $restored).Compression
            foreach ($number in 1..$script:BootNames.Count) { Confirm-Same "Retour en WIM : édition $number, même contenu" (Get-Edition $small $number) (Get-Edition $restored $number) }
            Confirm-SameList 'Retour en WIM : édition 2, mêmes fichiers' $small 2 $restored 2
            Confirm-Content 'Retour en WIM, édition 2' $restored 2
        } $script:IsoRead
    }

    Invoke-Part 'Ce qui reste sur cet ordinateur' {
        Confirm-Equal 'Aucune image montée' '' (@(Get-MountUnder $WorkDirectory | ForEach-Object Path) -join ', ')
        Confirm-Equal 'Aucune ruche chargée' '' (@(Get-HiveUnder $WorkDirectory) -join ', ')
        Confirm-That 'ISO détachée à la fin' { -not (Get-DiskImage -ImagePath $Image).Attached }
        Confirm-NoRemains 'Fin'
    } $script:IsoRead
}
catch {
    Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message
    Write-Host $_.ScriptStackTrace
}
finally { Clear-Trial }

exit [Math]::Min(1, (Save-Checks $ReportDirectory 'conversion'))
