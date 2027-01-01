<#
.SYNOPSIS
  Essaie « ntlike secureboot » avec les fichiers de Microsoft : cet ordinateur, les signatures d'une ISO, les chargeurs changés, puis une machine virtuelle.
.DESCRIPTION
  1. Cet ordinateur, avant que l'image soit là : « secureboot host » comparé avec Confirm-SecureBootUEFI, Get-SecureBootUEFI et le Registre ;
     « secureboot prepare deploy » simulé, puis lancé seulement quand Secure Boot est inactif, où il ne doit rien demander à Windows.
  2. « secureboot check » sur l'ISO : signataire, empreinte et numéro de version (SVN) de chaque chargeur comparés avec la signature lue par
     Windows, avec AppLocker et avec la ressource du fichier ; ceux de boot.wim et d'install.wim dans une image montée par DISM.
  3. « secureboot loader » sur le dossier, puis une ISO par choix de certificat (pca2011, uefica2023, both) : chaque résultat est relu sans NTLike,
     jusqu'à l'image d'amorçage de l'ISO, qui ne doit pas attendre de touche.
  4. Avec -Machine : Windows est appliqué sur un disque virtuel et démarré dans une machine Hyper-V avec Secure Boot. « secureboot host » y est
     comparé de la même façon, « secureboot prepare deploy » y est suivi de redémarrage en redémarrage, et les ISO y sont démarrées.
     Avec -Revoke : 2011 y est révoqué ; l'ISO de 2011 doit alors être refusée, et celle de 2023 démarrer encore.
  Console administrateur. Vingt minutes, téléchargement compris ; avec -Machine, quarante de plus, Hyper-V et 40 Go libres ; avec -Revoke,
  vingt de plus. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows, ou son adresse : elle n'est téléchargée qu'après les contrôles qui n'en ont pas besoin.
.PARAMETER Index
  Édition appliquée sur la machine virtuelle.
.PARAMETER WorkDirectory
  Dossier de l'essai, sur un disque qui a la place. L'image téléchargée et les journaux de NTLike y restent ; le reste est retiré à la fin.
.PARAMETER Revoke
  Révoque aussi 2011 dans la machine virtuelle : -Machine est alors sous-entendu.
.PARAMETER KeepMachine
  Garde la machine virtuelle, son disque, les ISO et le support, pour chercher la cause d'un échec.
.EXAMPLE
  .\Test-SecureBoot.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -Machine
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\secureboot',
    [string] $ReportDirectory,
    [int] $MemoryMegabytes = 4096,
    [switch] $Machine,
    [switch] $Revoke,
    [switch] $KeepMachine
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$vmName = 'ntlike-secureboot'
$scratch = Join-Path $WorkDirectory 'essai'
$space = Join-Path $WorkDirectory 'espace'
$media = Join-Path $WorkDirectory 'support'
$mount = Join-Path $WorkDirectory 'montage'
$disk = Join-Path $WorkDirectory 'machine.vhdx'
$screens = Join-Path $ReportDirectory 'ecrans-secureboot'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $scratch, $space, $mount, $screens | Out-Null
$address = ''
if ($Image -match '^https://') {
    $address = $Image
    $Image = Join-Path $WorkDirectory 'source.iso'
}
. (Join-Path $PSScriptRoot 'Image.ps1')
$old = 'Microsoft Windows Production PCA 2011'
$new = 'Windows UEFI CA 2023'
$withMachine = [bool]$Machine -or [bool]$Revoke
$guestFolder = 'C:\essai-ntlike'
$guestSpace = "$guestFolder\espace"
# Ce que les parties se passent : l'ISO lue par NTLike, les chargeurs de boot.wim, les ISO créées, la machine.
$trial = @{ Audit = $null; Loader = 'efi\boot\bootx64.efi'; Loaders = @{}; Managers = @{}; HasMedia = $false; Isos = @{}; Blocked = @{}; Svn = @{}; Waits = @{}; HyperV = $false; Memory = 0; Guest = $null; Started = @{} }

# Propriété d'un objet JSON, ou rien : NTLike n'écrit pas celles qui sont vides.
function Get-Field($Object, [string] $Name) {
    if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { $Object.$Name }
}

# Liste transportée en texte : un tableau ne traverse pas de la même façon JSON et une session.
function Get-List([string] $Text) { @($Text -split '\|' | Where-Object { $_ }) }

function Test-Failed([string] $Like) { @($script:Checks | Where-Object { $_.Etat -eq 'ECHEC' -and $_.Nom -like $Like }).Count -gt 0 }

# Windows PowerShell 5.1, comme dans la machine virtuelle et comme NTLike. Lancé depuis PowerShell 7, il hérite de son chemin de modules et ne
# charge plus ceux de Windows : la variable est retirée le temps de l'appel. Le résultat revient en JSON, à l'abri de l'encodage de la console.
function Invoke-Windows([Parameter(Mandatory)] [string] $Command) {
    $text = '$r = & { ' + $Command + ' }; [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $r -Compress -Depth 4)))'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($text))
    $errorFile = Join-Path $scratch 'windows-erreurs.txt'
    $modules = $env:PSModulePath
    $ErrorActionPreference = 'Continue'
    $env:PSModulePath = $null
    try { $lines = @(& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $encoded 2> $errorFile) }
    finally { $env:PSModulePath = $modules }
    $last = "$(@($lines | Where-Object { "$_".Trim() }) | Select-Object -Last 1)".Trim().TrimStart([char]0xFEFF)
    if ($last) {
        try { return ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($last))) }
        catch { Write-Host "  réponse illisible : $($_.Exception.Message)" }
    }
    Write-Host ('Windows PowerShell (code {0}) : {1}' -f $LASTEXITCODE, (@($lines | Select-Object -Last 5) -join ' ; '))
    Get-Content -LiteralPath $errorFile -ErrorAction SilentlyContinue | Select-Object -First 12 | Write-Host
}

# Ce que NTLike a écrit en JSON, ou une erreur qui le cite.
function ConvertFrom-ProgramJson([string] $Text) {
    try { return ConvertFrom-Json -InputObject $Text } catch { throw "JSON illisible : $Text" }
}

# Résultat de « secureboot check » : la première source.
function Read-Audit([string[]] $Arguments) {
    $run = Invoke-Program (@('secureboot', 'check') + $Arguments + '--json')
    if ($run.Code -ne 0) { throw "secureboot check $($Arguments -join ' ') : code $($run.Code)" }
    $sources = @(ConvertFrom-ProgramJson $run.Text | ForEach-Object { $_ })
    if ($sources.Count) { $sources[0] }
}

# « 2011 », « 2023 », ou le nom de l'autorité : Windows écrit « Microsoft Windows Production PCA 2011 », NTLike « Windows Production PCA 2011 ».
function ConvertTo-Year([string] $Authority) {
    if ($Authority -match '^(Microsoft )?Windows Production PCA 2011$') { return '2011' }
    if ($Authority -eq 'Windows UEFI CA 2023') { return '2023' }
    $Authority
}

# Autorité de la signature écrite dans un fichier, lue par Windows. Get-AuthenticodeSignature rend celle du catalogue de Windows quand le
# fichier en a une : elle ne sert que si l'autre lecture échoue.
function Get-SignerYear([Parameter(Mandatory)] [string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return 'absent' }
    $issuer = ''
    try { $issuer = [Security.Cryptography.X509Certificates.X509Certificate]::CreateFromSignedFile($Path).Issuer }
    catch {
        $signature = Get-AuthenticodeSignature -LiteralPath $Path
        if ($signature.SignerCertificate) { $issuer = $signature.SignerCertificate.Issuer }
    }
    if ("$issuer" -notmatch 'CN=([^,]+)') { return 'non signé' }
    ConvertTo-Year $Matches[1].Trim()
}

function Get-AuditYear($File) { @(@(Get-Field $File 'signatures') | Where-Object { $_ } | ForEach-Object { ConvertTo-Year "$($_.authority)" }) }

function Show-Audit($Audit) {
    foreach ($row in @(Get-Field $Audit 'files')) {
        Write-Host ('  {0} | {1} | {2} | SVN {3}{4}' -f $row.place, $row.file, ((Get-AuditYear $row) -join ', '), (Get-Field $row 'svn'), $(if ($row.isEntry) { ' | démarre' }))
    }
    foreach ($problem in @(Get-Field $Audit 'problems')) { Write-Host "  problème : $problem" }
}

# Empreintes Authenticode calculées par Windows (AppLocker, qui n'ouvre que certaines extensions) : chemin → empreinte, sans les fichiers qu'il
# n'a pas lus.
function Get-WindowsHash([string[]] $Paths) {
    $hashes = @{}
    $copies = @{}
    foreach ($item in $Paths) {
        $copy = Join-Path $scratch ('empreinte-{0}.exe' -f ($copies.Count + 1))
        Copy-Item -LiteralPath $item -Destination $copy -Force
        (Get-Item -LiteralPath $copy).IsReadOnly = $false
        $copies[$copy] = $item
    }
    if (-not $copies.Count) { return $hashes }
    try {
        $list = @($copies.Keys | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ', '
        $found = Invoke-Windows ('foreach ($file in @(' + $list + ')) { try { $i = Get-AppLockerFileInformation -Path $file -ErrorAction Stop; [pscustomobject]@{ Path = $file; Hash = "$($i.Hash.HashDataString) $($i.Hash)" } } catch { } }')
        foreach ($line in @($found | Where-Object { $_ })) {
            if ("$($line.Hash)" -match '0x([0-9A-Fa-f]{64})' -and $copies.ContainsKey("$($line.Path)")) { $hashes[$copies["$($line.Path)"]] = $Matches[1].ToUpperInvariant() }
        }
    }
    finally { $copies.Keys | ForEach-Object { Remove-Item -LiteralPath $_ -Force -ErrorAction SilentlyContinue } }
    $hashes
}

# Le numéro de version (SVN) d'un gestionnaire de démarrage est une ressource de données nommée, de deux entiers de 16 bits : le mineur, puis le
# majeur. Lue par le chargeur de ressources de Windows : « 7.0 », un texte vide sans cette ressource, rien quand Windows n'ouvre pas le fichier.
function Get-WindowsSvn([Parameter(Mandatory)] [string] $Path) {
    try {
        if (-not ('NtlikeEssai.Resource' -as [type])) {
            Add-Type -Namespace 'NtlikeEssai' -Name 'Resource' -MemberDefinition @'
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr FindResourceW(IntPtr module, string name, IntPtr type);
[DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
[DllImport("kernel32.dll")] public static extern IntPtr LockResource(IntPtr data);
[DllImport("kernel32.dll", SetLastError = true)] public static extern uint SizeofResource(IntPtr module, IntPtr resource);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeLibrary(IntPtr module);
'@
        }
        # Une copie : le fichier d'une image montée ne reste pas ouvert. 2 : le fichier est lu comme des données, sans être exécuté.
        $copy = Join-Path $scratch 'svn.efi'
        Copy-Item -LiteralPath $Path -Destination $copy -Force
        (Get-Item -LiteralPath $copy).IsReadOnly = $false
        $module = [NtlikeEssai.Resource]::LoadLibraryExW($copy, [IntPtr]::Zero, 2)
        if ($module -eq [IntPtr]::Zero) { return }
        try {
            # 10 : une ressource de données (RT_RCDATA).
            $resource = [NtlikeEssai.Resource]::FindResourceW($module, 'BOOTMGRSECURITYVERSIONNUMBER', [IntPtr]10)
            if ($resource -eq [IntPtr]::Zero -or [NtlikeEssai.Resource]::SizeofResource($module, $resource) -lt 4) { return '' }
            $data = [NtlikeEssai.Resource]::LockResource([NtlikeEssai.Resource]::LoadResource($module, $resource))
            if ($data -eq [IntPtr]::Zero) { return '' }
            $bytes = New-Object byte[] 4
            [Runtime.InteropServices.Marshal]::Copy($data, $bytes, 0, 4)
            '{0}.{1}' -f [BitConverter]::ToUInt16($bytes, 2), [BitConverter]::ToUInt16($bytes, 0)
        }
        finally { $null = [NtlikeEssai.Resource]::FreeLibrary($module) }
    }
    catch { Write-Host "  SVN lu par Windows : $($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath (Join-Path $scratch 'svn.efi') -Force -ErrorAction SilentlyContinue }
}

# Son nom, lui, se lit dans le fichier sans rien de Windows ni de NTLike.
function Test-SvnResource([Parameter(Mandatory)] [string] $Path) {
    $latin = [Text.Encoding]::GetEncoding(28591)
    $latin.GetString([IO.File]::ReadAllBytes($Path)).Contains($latin.GetString([Text.Encoding]::Unicode.GetBytes('BOOTMGRSECURITYVERSIONNUMBER')))
}

# Sous-système d'un exécutable : un micrologiciel n'ouvre que ceux de 10 à 13. 16 est un programme que le gestionnaire de démarrage de Windows
# ouvre lui-même.
function Get-Subsystem([Parameter(Mandatory)] [string] $Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    [int][BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 0x5C)
}

function Get-ContentHash([Parameter(Mandatory)] [string] $Path) {
    if (Test-Path -LiteralPath $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash } else { 'absent' }
}

# Un fichier vu par NTLike est celui que Windows lit : même autorité, même empreinte, même SVN.
function Confirm-File([Parameter(Mandatory)] [string] $Label, $Row, [Parameter(Mandatory)] [string] $Path, [hashtable] $Hashes) {
    if (-not $Row) { Add-Check $Label 'ECHEC' 'dans l''image ouverte par Windows, non trouvé par NTLike'; return }
    $windows = Get-SignerYear $Path
    $audit = @(Get-AuditYear $Row)
    Confirm-That "$Label : signataire" { $audit -contains $windows } "Windows : $windows ; NTLike : $($audit -join ', ')"
    if (-not $Hashes.ContainsKey($Path)) { Add-Check "$Label : empreinte" 'IGNORE' 'AppLocker ne l''a pas calculée' }
    elseif ($Hashes[$Path] -eq (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash) { Add-Check "$Label : empreinte" 'IGNORE' 'AppLocker a rendu celle du fichier entier, pas celle de la signature' }
    else { Confirm-Equal "$Label : empreinte" $Hashes[$Path] "$(Get-Field $Row 'hash')".ToUpperInvariant() }
    # Le SVN que NTLike lit est celui que Windows lit dans le fichier ; quand Windows ne le lit pas, NTLike en lit un si le fichier en nomme un.
    $svn = "$(Get-Field $Row 'svn')"
    $read = Get-WindowsSvn $Path
    if ($read) { Confirm-Equal "$Label : SVN" $read $svn; return }
    $named = Test-SvnResource $Path
    Confirm-That "$Label : SVN lu quand le fichier en porte un" { ($svn -match '^\d+\.\d+$') -eq $named } "NTLike : « $svn » ; ressource BOOTMGRSECURITYVERSIONNUMBER nommée dans le fichier : $named ; Windows : $(if ($null -eq $read) { 'fichier non ouvert' } else { 'ressource non trouvée' })"
}

# Ouvre une autre ISO que celle d'origine : Use-Iso lit $Image de qui l'appelle.
function Use-OtherIso([Parameter(Mandatory)] [string] $Image, [Parameter(Mandatory)] [scriptblock] $Reading) { Use-Iso $Reading }

# Image d'amorçage UEFI d'une ISO, lue dans le fichier sans NTLike ni Windows : un enregistrement d'amorçage (secteur 17) désigne le catalogue
# El Torito. Rend le nom de chaque efisys*.bin du support dont elle est la copie, « inconnue » si aucun ne lui ressemble, rien sans catalogue.
# Écrit aussi les descripteurs de volume : sans l'ADK, l'ISO est faite par Windows (IMAPI2) et n'a que l'UDF.
function Get-BootImage([Parameter(Mandatory)] [string] $Iso, [Parameter(Mandatory)] [string] $Folder) {
    $stream = [IO.File]::OpenRead($Iso)
    try {
        $read = {
            param([long] $Sector, [int] $Length)
            $bytes = New-Object byte[] $Length
            $stream.Position = $Sector * 2048
            $done = 0
            while ($done -lt $Length) {
                $count = $stream.Read($bytes, $done, $Length - $done)
                if ($count -le 0) { break }
                $done += $count
            }
            , $bytes
        }
        $ascii = [Text.Encoding]::ASCII
        $record = $null
        $seen = @()
        foreach ($sector in 16..23) {
            $descriptor = & $read $sector 2048
            $seen += '{0} {1}/{2}' -f $sector, ($ascii.GetString($descriptor, 1, 5) -replace '[^A-Z0-9]', '.'), $descriptor[0]
            if (-not $record -and $ascii.GetString($descriptor, 1, 5) -eq 'CD001' -and $ascii.GetString($descriptor, 7, 23) -eq 'EL TORITO SPECIFICATION') { $record = $descriptor }
        }
        Write-Host "  descripteurs de volume de $(Split-Path -Leaf $Iso) : $($seen -join ' ; ')"
        if (-not $record) { return }
        $catalog = & $read ([BitConverter]::ToUInt32($record, 0x47)) 2048
        if ($catalog[0] -ne 1 -or $catalog[30] -ne 0x55 -or $catalog[31] -ne 0xAA) { return }
        # L'entrée par défaut a la plate-forme de l'entrée de validation ; les suivantes, celle de leur section. 0xEF : UEFI ; 0x88 : amorçable.
        $entries = @()
        if ($catalog[1] -eq 0xEF -and $catalog[32] -eq 0x88) { $entries += 32 }
        $at = 64
        while ($at + 32 -le 2048 -and ($catalog[$at] -eq 0x90 -or $catalog[$at] -eq 0x91)) {
            $platform = $catalog[$at + 1]
            $count = [BitConverter]::ToUInt16($catalog, $at + 2)
            $last = $catalog[$at] -eq 0x91
            $at += 32
            for ($i = 0; $i -lt $count -and $at + 32 -le 2048; $i++) {
                if ($platform -eq 0xEF -and $catalog[$at] -eq 0x88) { $entries += $at }
                $at += 32
            }
            if ($last) { break }
        }
        if (-not $entries.Count) { return }
        $first = [long][BitConverter]::ToUInt32($catalog, $entries[0] + 8)
        $names = @()
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $Folder 'efi\microsoft\boot') -Filter 'efisys*.bin' -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
                if ($file.Length -le 0 -or $file.Length -gt 32MB) { continue }
                $written = & $read $first ([int]$file.Length)
                if ([BitConverter]::ToString($sha.ComputeHash($written)) -eq [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($file.FullName)))) { $names += $file.Name }
            }
        }
        finally { $sha.Dispose() }
        if ($names.Count) { $names } else { 'inconnue' }
    }
    finally { $stream.Dispose() }
}

# Une ISO dont l'image d'amorçage attend une touche rend la main au micrologiciel, qui passe au disque : rien ne la distinguerait d'une ISO refusée.
function Test-Waiting([Parameter(Mandatory)] [string] $Certificate, [Parameter(Mandatory)] [string] $Label) {
    if (-not $trial.Waits[$Certificate]) { return $false }
    Add-Check $Label 'IGNORE' 'l''image d''amorçage de l''ISO attend une touche : ce démarrage ne dit rien du micrologiciel'
    $true
}

# « install.wim #1-3 · Windows/Boot/EFI » : le fichier est-il dans cette image, hors de son WinRE ?
function Test-Place([string] $Place, [int] $Number) {
    if ($Place -match 'WinRE' -or $Place -notmatch '#([\d\-, ]+)') { return $false }
    foreach ($part in $Matches[1] -split ',') {
        $ends = @($part.Trim() -split '-')
        if ($ends[0] -and [int]$ends[0] -le $Number -and $Number -le [int]$ends[-1]) { return $true }
    }
    $false
}

# Chargeurs d'une image d'un WIM vus par NTLike dans l'ISO, comparés avec ceux de l'image montée par DISM.
function Confirm-Wim([Parameter(Mandatory)] [string] $Wim, [Parameter(Mandatory)] [int] $Number) {
    $leaf = Split-Path -Leaf $Wim
    $rows = @($trial.Audit.files | Where-Object { $_.place -like "$leaf #*" -and (Test-Place $_.place $Number) })
    Use-Image $Wim $Number $mount {
        $pairs = @()
        foreach ($loader in 'Windows\Boot\EFI\bootmgfw.efi', 'Windows\Boot\EFI_EX\bootmgfw_EX.efi') {
            $label = "$leaf $Number, $(Split-Path -Leaf $loader)"
            $row = $rows | Where-Object { $_.file -eq ($loader -replace '\\', '/') } | Select-Object -First 1
            $mounted = Join-Path $mount $loader
            if (-not (Test-Path -LiteralPath $mounted)) { Add-Check $label $(if ($row) { 'ECHEC' } else { 'IGNORE' }) 'absent de l''image montée'; continue }
            $pairs += [pscustomobject]@{ Label = $label; Row = $row; Path = $mounted }
            if ($leaf -eq 'boot.wim') { $trial.Loaders[$(if ($loader -match '_EX') { '2023' } else { '2011' })] = (Get-FileHash -LiteralPath $mounted -Algorithm SHA256).Hash }
        }
        $hashes = Get-WindowsHash @($pairs | ForEach-Object { $_.Path })
        foreach ($pair in $pairs) { Confirm-File $pair.Label $pair.Row $pair.Path $hashes }
        if ($leaf -ne 'boot.wim') { return }
        foreach ($manager in @('2011', 'Windows\Boot\EFI\bootmgr.efi'), @('2023', 'Windows\Boot\EFI_EX\bootmgr_EX.efi')) {
            $mounted = Join-Path $mount $manager[1]
            $there = Test-Path -LiteralPath $mounted
            if ($there) { $trial.Managers[$manager[0]] = Get-ContentHash $mounted }
            Write-Host ('  {0} {1}, {2} : {3}' -f $leaf, $Number, $manager[1], $(if ($there) { "sous-système $(Get-Subsystem $mounted), signé par $(Get-SignerYear $mounted)" } else { 'absent' }))
        }
    }
}

# État lu par Windows, sans NTLike : ici par Windows PowerShell, dans la machine par PowerShell Direct. Rien que des textes et des nombres.
$readState = {
    $authorities = 'Microsoft Windows Production PCA 2011', 'Windows UEFI CA 2023', 'Microsoft Corporation UEFI CA 2011', 'Microsoft UEFI CA 2023',
        'Microsoft Option ROM UEFI CA 2023', 'Microsoft Corporation KEK CA 2011', 'Microsoft Corporation KEK 2K CA 2023'
    # Les certificats de Microsoft portent leur nom en clair dans la variable du micrologiciel.
    function Get-Name([string] $Variable) {
        try { $text = [Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI -Name $Variable -ErrorAction Stop).Bytes) } catch { return '' }
        @($authorities | Where-Object { $text.Contains($_) }) -join '|'
    }
    $read = $true
    try { $null = Get-SecureBootUEFI -Name 'db' -ErrorAction Stop } catch { $read = $false }
    $enabled = $null
    try { $enabled = [bool](Confirm-SecureBootUEFI -ErrorAction Stop) } catch { $enabled = $null }
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot'
    $servicing = Get-ItemProperty -LiteralPath "$key\Servicing" -ErrorAction SilentlyContinue
    $windows = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction SilentlyContinue
    # Gestionnaire de démarrage de la partition EFI : l'autorité de la signature écrite dedans, et le fichier de Windows dont il est la copie.
    $issuer = ''
    $origin = ''
    $fallback = ''
    $reason = ''
    $copy = Join-Path $env:TEMP ('ntlike-essai-' + [guid]::NewGuid().ToString('N') + '.efi')
    try {
        $partition = Get-Partition -ErrorAction Stop | Where-Object { $_.GptType -eq '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}' -and $_.IsSystem } | Select-Object -First 1
        $root = $partition.AccessPaths | Where-Object { $_ -like '\\?\Volume*' } | Select-Object -First 1
        $sources = @{}
        foreach ($name in 'Boot\EFI\bootmgfw.efi', 'Boot\EFI_EX\bootmgfw_EX.efi') {
            $source = Join-Path $env:SystemRoot $name
            if (Test-Path -LiteralPath $source) { $sources[(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash] = $name }
        }
        foreach ($loader in 'EFI\Boot\bootx64.efi', 'EFI\Microsoft\Boot\bootmgfw.efi') {
            $signer = ''
            $same = ''
            try {
                Copy-Item -LiteralPath ($root + $loader) -Destination $copy -Force -ErrorAction Stop
                $same = "$($sources[(Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash])"
                $subject = [Security.Cryptography.X509Certificates.X509Certificate]::CreateFromSignedFile($copy).Issuer
                if ($subject -match 'CN=([^,]+)') { $signer = $Matches[1].Trim() }
            }
            catch { $reason = "$loader : $($_.Exception.Message)" }
            if ($loader -like '*bootx64.efi') { $fallback = $signer } else { $issuer = $signer; $origin = $same }
        }
    }
    catch { $reason = "$($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
    # SVN minimal du gestionnaire de démarrage, écrit dans dbx comme une empreinte : 1, l'application, mineur, majeur, puis des zéros.
    function Get-Svn([byte[]] $Bytes) {
        $application = ([guid]'9d132b61-59d5-4388-ab1c-185c3cb2eb92').ToByteArray()
        $svn = ''
        for ($i = 1; $i + 20 -le $Bytes.Length; $i++) {
            if ($Bytes[$i] -ne $application[0] -or $Bytes[$i - 1] -ne 1) { continue }
            $same = $true
            for ($j = 1; $j -lt 16 -and $same; $j++) { $same = $Bytes[$i + $j] -eq $application[$j] }
            if (-not $same) { continue }
            $found = New-Object System.Version ([int][BitConverter]::ToUInt16($Bytes, $i + 18)), ([int][BitConverter]::ToUInt16($Bytes, $i + 16))
            if (-not $svn -or $found -gt [version]$svn) { $svn = $found.ToString() }
        }
        $svn
    }
    # Un micrologiciel qui refuse (1795, 1802) depuis la dernière réussite (1808) : Microsoft demande de le mettre à jour d'abord.
    # $Ids : les événements, du plus récent au plus ancien.
    function Test-Refusal([int[]] $Ids) {
        $first = $Ids | Where-Object { 1795, 1802, 1808 -contains $_ } | Select-Object -First 1
        [bool]($first -and $first -ne 1808)
    }
    $svn = ''
    try { $svn = "$(Get-Svn (Get-SecureBootUEFI -Name 'dbx' -ErrorAction Stop).Bytes)" } catch { $svn = '' }
    $events = ''
    $blocked = $false
    try {
        $entries = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-TPM-WMI' } -MaxEvents 200 -ErrorAction Stop)
        $events = @($entries | Select-Object -First 40 | ForEach-Object { '{0} {1:HH:mm:ss}' -f $_.Id, $_.TimeCreated }) -join '|'
        $blocked = Test-Refusal @($entries | ForEach-Object { [int]$_.Id })
    }
    catch { $events = '' }
    $task = 'absente'
    try { $task = "$((Get-ScheduledTask -TaskPath '\Microsoft\Windows\PI\' -TaskName 'Secure-Boot-Update' -ErrorAction Stop).State)" } catch { $task = 'absente' }
    $boot = ''
    try { $boot = (Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime.ToString('s') } catch { $boot = '' }
    [pscustomobject]@{
        Computer = $env:COMPUTERNAME
        Build = '{0}.{1}' -f $windows.CurrentBuild, $windows.UBR
        # Microsoft documente ces étapes à partir des mises à jour du 11 novembre 2025 : 26100.7171 et 26200.7171.
        Old = (@('26100', '26200') -contains "$($windows.CurrentBuild)") -and ([int]$windows.UBR -lt 7171)
        Boot = $boot
        Enabled = $enabled
        Read = $read
        Names = $authorities -join '|'
        Db = Get-Name 'db'
        Kek = Get-Name 'KEK'
        Dbx = Get-Name 'dbx'
        Svn = $svn
        Status = "$($servicing.UEFICA2023Status)"
        Error = "$($servicing.UEFICA2023Error)"
        Pending = [int](Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).AvailableUpdates
        Origin = $origin
        Fallback = $fallback
        Issuer = $issuer
        Reason = $reason
        Task = $task
        Events = $events
        Blocked = $blocked
    }
}

function Read-HostState { Invoke-Windows $readState.ToString() }

function Show-State([string] $Label, $State) {
    Write-Host ('  {0} : Windows {1}, Secure Boot {2} ; db : {3} ; KEK : {4} ; dbx : {5}' -f $Label, $State.Build, $(if ($null -eq $State.Enabled) { 'absent' } elseif ($State.Enabled) { 'actif' } else { 'inactif' }),
            ((Get-List $State.Db) -join ', '), ((Get-List $State.Kek) -join ', '), ((Get-List $State.Dbx) -join ', '))
    Write-Host ('    avancement « {0} », erreur « {1} », en attente 0x{2:X}, tâche {3}, SVN de dbx « {8} » ; gestionnaire de démarrage signé par « {5} », copie de « {4} » ; efi\boot signé par « {6} » {7}' -f $State.Status, $State.Error,
            [int]$State.Pending, $State.Task, $State.Origin, $State.Issuer, $State.Fallback, $State.Reason, $State.Svn)
    if ($State.Events) { Write-Host "    événements TPM-WMI : $((Get-List $State.Events) -join ' ; ')" }
}

# « 2011 » ou « 2023 » : l'autorité de la signature écrite dans le gestionnaire de démarrage de la partition EFI ; rien quand Windows ne l'a pas lue.
function Get-ManagerYear($State) { ConvertTo-Year "$($State.Issuer)" }

# Les certificats de 2023 sont en place, d'après Windows : l'état que Microsoft écrit quand il existe, sinon la KEK, le gestionnaire de démarrage
# et les étapes finies.
function Test-Deployed($State) {
    if ((Get-List $State.Db) -notcontains $new) { return $false }
    if ($State.Status) { return "$($State.Status)" -eq 'Updated' }
    ((Get-List $State.Kek) -contains 'Microsoft Corporation KEK 2K CA 2023') -and (Get-ManagerYear $State) -eq '2023' -and -not ([int]$State.Pending -band 0x1944)
}

# Ce que NTLike doit décider d'une révocation, d'après Windows seul : $false, la refuser ; $true, la demander ; rien quand Windows n'a pas lu le
# gestionnaire de démarrage. Révoquer 2011 avant que 2023 soit en place empêcherait la machine de démarrer.
function Test-RevocationReady($State) {
    $year = Get-ManagerYear $State
    if ((Get-List $State.Db) -notcontains $new -or $State.Blocked -or ($year -and $year -ne '2023')) { return $false }
    if ("$($State.Status)" -and "$($State.Status)" -ne 'Updated') { return $false }
    if ($year) { Test-Deployed $State }
}

# Ce que Windows dit lui-même d'une étape qui n'aboutit pas ; rien quand il ne signale rien.
function Get-Obstacle($State) {
    # 1797 et 1798 n'en sont pas : Windows les écrit quand une étape est demandée avant celle qui la permet, ce que NTLike doit empêcher.
    $ids = @(Get-List $State.Events | ForEach-Object { [int]("$_" -split ' ')[0] } | Where-Object { 1032, 1033, 1795, 1796, 1802, 1803 -contains $_ } | Select-Object -Unique)
    $parts = @()
    if ($ids.Count) { $parts += "événements $($ids -join ', ') du journal de Windows" }
    if ("$($State.Error)" -and "$($State.Error)" -ne '0') { $parts += "UEFICA2023Error $($State.Error)" }
    if ($State.Old) { $parts += "Windows $($State.Build), antérieur aux mises à jour de novembre 2025 qui apportent ces étapes" }
    if ("$($State.Task)" -eq 'absente') { $parts += 'Windows n''a pas la tâche Secure-Boot-Update' }
    $parts -join ' ; '
}

# « prepare deploy » et ce que Windows a fait : 0 fini, 11 redémarrage attendu, 4 seulement si Windows a écrit pourquoi il ne finira pas.
function Test-DeployCode([int] $Code, $Done, [string] $Obstacle) { ($Code -eq 0 -and $Done) -or ($Code -eq 11 -and -not $Done) -or ($Code -eq 4 -and -not $Done -and $Obstacle -ne '') }

# Ce qui avance d'un passage à l'autre : identique après un redémarrage, Windows n'ira pas plus loin.
function Get-Progress($State) { '{0} / {1} / {2} / {3} / {4} / {5} / {6}' -f $State.Db, $State.Kek, $State.Dbx, $State.Status, [int]$State.Pending, (Get-ManagerYear $State), $State.Svn }

# L'état que NTLike rend est celui que Windows lit. $Earlier : l'état d'avant l'appel, quand la tâche de Windows peut l'avoir changé entre-temps.
function Confirm-State([Parameter(Mandatory)] [string] $Label, $Audit, $State, $Earlier) {
    if (-not $Earlier) { $Earlier = $State }
    if ($null -eq $State.Enabled -and -not $State.Read) {
        Confirm-That "$Label : sans UEFI, NTLike ne lit rien non plus" { $null -eq $Audit -or -not (Get-Field $Audit 'read') } "$($Audit | ConvertTo-Json -Depth 4 -Compress)"
        return
    }
    if ($null -eq $Audit) { Add-Check "$Label : état lu par NTLike" 'ECHEC' 'rien, alors que Windows lit Secure Boot'; return }
    if ($null -eq $State.Enabled) { Add-Check "$Label : Secure Boot actif" 'IGNORE' 'Confirm-SecureBootUEFI ne répond pas' }
    else { Confirm-Equal "$Label : Secure Boot actif" ([bool]$State.Enabled) (Get-Field $Audit 'enabled') }
    $names = Get-List $State.Names
    foreach ($list in @('db', 'Db', 'trusted'), @('KEK', 'Kek', 'keyExchange'), @('dbx', 'Dbx', 'revoked')) {
        $seen = @(@(Get-Field $Audit $list[2]) | Where-Object { $_ } | ForEach-Object { "$($_.name)" })
        $windows = Get-List $State.($list[1])
        Confirm-Equal "$Label : certificats de Microsoft dans $($list[0])" ($windows -join ', ') (@($names | Where-Object { $seen -contains $_ }) -join ', ')
    }
    $status = "$(Get-Field $Audit 'status')"
    Confirm-That "$Label : avancement" { $status -eq "$($State.Status)" -or $status -eq "$($Earlier.Status)" } "Windows : « $($State.Status) » ; NTLike : « $status »"
    $pending = [int](Get-Field $Audit 'pending')
    Confirm-That "$Label : étapes en attente" { $pending -eq [int]$State.Pending -or $pending -eq [int]$Earlier.Pending } ('Windows : 0x{0:X} ; NTLike : 0x{1:X}' -f [int]$State.Pending, $pending)
    Confirm-Equal "$Label : SVN du gestionnaire de démarrage dans dbx" "$($State.Svn)" "$(Get-Field (Get-Field $Audit 'svn') 'bootmgr')"
    $year = Get-ManagerYear $State
    $manager = ConvertTo-Year "$(Get-Field $Audit 'bootManager')"
    if (-not $year) { Add-Check "$Label : gestionnaire de démarrage" 'IGNORE' "Windows ne l'a pas lu ($($State.Reason))"; return }
    Confirm-That "$Label : gestionnaire de démarrage" { $manager -eq $year -or $manager -eq (Get-ManagerYear $Earlier) } "Windows : $year (signé par « $($State.Issuer) ») ; NTLike : $manager"
}

# Enregistre l'écran de la machine, l'écrit dans le journal de l'essai quand on le demande, et rend sa luminosité moyenne (0 à 255), ou rien.
function Get-Screen([Parameter(Mandatory)] [string] $Label, [switch] $Show) {
    $file = Join-Path $screens "$Label.jpg"
    Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $vmName -Path $file 2>&1 | Out-Null
    if (-not (Test-Path -LiteralPath $file)) { return }
    if ($Show) {
        $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
        Write-Host "##ECRAN $Label"
        for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
        Write-Host '##FIN'
    }
    $measure = 'Add-Type -AssemblyName System.Drawing; $b = New-Object System.Drawing.Bitmap ''@FICHIER@''; $s = New-Object System.Drawing.Bitmap $b, 32, 24; $t = 0; ' +
        'foreach ($x in 0..31) { foreach ($y in 0..23) { $c = $s.GetPixel($x, $y); $t += 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B } }; $s.Dispose(); $b.Dispose(); [int]($t / 768)'
    $light = Invoke-Windows $measure.Replace('@FICHIER@', $file.Replace("'", "''"))
    if ("$light" -match '^\d+$') { [int]$light }
}

# Hyper-V refuse parfois une commande un instant : elle est refaite, et le quatrième refus de suite arrête la partie.
function Invoke-Again([Parameter(Mandatory)] [string] $What, [Parameter(Mandatory)] [scriptblock] $Call) {
    for ($try = 1; ; $try++) {
        try { return (& $Call) }
        catch {
            if ($try -ge 4) { throw }
            Write-Host ('  {0}, essai {1} : {2}' -f $What, $try, $_.Exception.Message)
            Start-Sleep -Seconds 10
        }
    }
}

# Aucune de ces fonctions n'écrit dans le tube : ce qu'une commande de Hyper-V rendrait se mêlerait au résultat de celle qui les appelle.
function Stop-Machine([switch] $Gently) {
    if ("$(Invoke-Again 'État de la machine' { (Get-VM -Name $vmName).State })" -eq 'Off') { return }
    if ($Gently) { try { $null = Stop-VM -Name $vmName -Force -ErrorAction Stop; return } catch { Write-Host "  arrêt demandé à Windows refusé ($($_.Exception.Message)) : la machine est coupée" } }
    $null = Invoke-Again 'Arrêt de la machine' { if ("$((Get-VM -Name $vmName).State)" -ne 'Off') { Stop-VM -Name $vmName -TurnOff -Force } }
}

function Remove-Machine {
    if (-not (Get-VM -Name $vmName -ErrorAction SilentlyContinue)) { return }
    $null = Stop-VM -Name $vmName -TurnOff -Force -ErrorAction SilentlyContinue -WarningAction SilentlyContinue
    $null = Invoke-Again 'Retrait de la machine' { Remove-VM -Name $vmName -Force }
}

# Mot de passe d'une machine qui ne vit que le temps de l'essai.
$secret = 'Aa1!' + [guid]::NewGuid().ToString('N').Substring(0, 16)
$credential = New-Object System.Management.Automation.PSCredential '.\Testeur', (ConvertTo-SecureString $secret -AsPlainText -Force)

# Réponses du premier démarrage, comme NTLike les écrit : la langue de l'image, un administrateur local, aucune page à remplir.
function Get-AnswerText([string] $Language) {
    $component = 'processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"'
    # Sans la langue de l'image, des réglages régionaux quelconques évitent encore la page que le premier démarrage attendrait qu'on remplisse.
    $locale = if ($Language -match '^[A-Za-z]{2,3}(-[A-Za-z0-9]+)+$') { $Language } else { 'en-US' }
    $display = if ($locale -eq $Language) { "<UILanguage>$locale</UILanguage>" } else { '' }
    $international = "<component name=`"Microsoft-Windows-International-Core`" $component><InputLocale>$locale</InputLocale><SystemLocale>$locale</SystemLocale>$display<UserLocale>$locale</UserLocale></component>"
    # Mot de passe masqué à la façon de Windows : l'UTF-16 du mot de passe suivi de « Password », en base64.
    $hidden = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($secret + 'Password'))
    @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="oobeSystem">
    $international
    <component name="Microsoft-Windows-Shell-Setup" $component>
      <UserAccounts><LocalAccounts><LocalAccount wcm:action="add"><Name>Testeur</Name><Group>Administrators</Group><Password><Value>$hidden</Value><PlainText>false</PlainText></Password></LocalAccount></LocalAccounts></UserAccounts>
      <OOBE><HideEULAPage>true</HideEULAPage><HideLocalAccountScreen>true</HideLocalAccountScreen><HideOEMRegistrationScreen>true</HideOEMRegistrationScreen><HideOnlineAccountScreens>true</HideOnlineAccountScreens><HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE><ProtectYourPC>3</ProtectYourPC></OOBE>
    </component>
  </settings>
</unattend>
"@
}

# Disque virtuel démarrable, sans programme d'installation : la séquence de Microsoft (diskpart, DISM, bcdboot), puis les réponses et NTLike.
function New-SystemDisk {
    if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force }
    New-VHD -Path $disk -SizeBytes 64GB -Dynamic | Out-Null
    $number = (Mount-DiskImage -ImagePath $disk -Access ReadWrite -PassThru | Get-DiskImage).Number
    try {
        $used = @([IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() }) + @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Name.ToUpperInvariant() })
        $free = @(90..71 | ForEach-Object { [string][char]$_ } | Where-Object { $used -notcontains $_ })
        if ($free.Count -lt 2) { throw 'Il faut deux lettres de lecteur libres.' }
        $boot = "$($free[0]):"
        $root = "$($free[1]):"
        $commands = Join-Path $scratch 'diskpart.txt'
        $steps = @(, @("select disk $number", 'attributes disk clear readonly noerr', 'online disk noerr', 'convert gpt'))
        $steps += , @("select disk $number", 'create partition efi size=260', 'format quick fs=fat32 label="System"', "assign letter=$($free[0])", 'create partition msr size=16',
            'create partition primary', 'format quick fs=ntfs label="Windows"', "assign letter=$($free[1])")
        foreach ($step in 0, 1) {
            $lines = @($steps[$step])
            # Hors de WinPE, la conversion ajoute une partition réservée en tête : elle vient après la partition EFI.
            if ($step -eq 1 -and (Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue)) { $lines = @($lines[0], 'select partition 1', 'delete partition override') + @($lines | Select-Object -Skip 1) }
            [IO.File]::WriteAllLines($commands, [string[]]$lines, [Text.Encoding]::ASCII)
            $code = Invoke-Logged "$env:SystemRoot\System32\diskpart.exe" @('/s', $commands)
            if ($code -ne 0) { throw "diskpart : code $code" }
        }

        $timer = [Diagnostics.Stopwatch]::StartNew()
        $language = Use-Iso {
            param($sources)
            $wim = 'install.wim', 'install.esd' | ForEach-Object { Join-Path $sources $_ } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (-not $wim) { throw "$sources n'a ni install.wim ni install.esd." }
            $log = Join-Path $scratch 'dism-application.txt'
            Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue
            $applied = Invoke-Logged "$env:SystemRoot\System32\dism.exe" @('/English', '/Apply-Image', "/ImageFile:$wim", "/Index:$Index", "/ApplyDir:$root\") -LogFile $log -Quiet
            if ($applied -ne 0) {
                Get-Content -LiteralPath $log -Tail 15 -ErrorAction SilentlyContinue | Write-Host
                throw "DISM n'a pas appliqué l'image : code $applied"
            }
            # Langue de l'image : par le module de DISM, sinon par son texte (« fr-FR (Default) »).
            $language = ''
            try {
                $edition = Get-WindowsImage -ImagePath $wim -Index $Index
                $languages = @($edition.Languages)
                $default = [int]$edition.DefaultLanguageIndex
                if ($default -lt 0 -or $default -ge $languages.Count) { $default = 0 }
                $language = "$(if ($languages.Count) { $languages[$default] })" -replace '\s.*$', ''
            }
            catch { Write-Host "Get-WindowsImage : $($_.Exception.Message)" }
            if (-not $language) {
                $text = @(& "$env:SystemRoot\System32\dism.exe" /English /Get-ImageInfo "/ImageFile:$wim" "/Index:$Index" 2>&1) -join "`n"
                if ($text -match '(?m)^\s*([A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+) \(Default\)') { $language = $Matches[1] }
            }
            $language
        }
        Write-Host ('Windows appliqué en {0:N1} min, langue « {1} », {2:N1} Go sur le disque virtuel' -f $timer.Elapsed.TotalMinutes, $language, ((Get-Item -LiteralPath $disk).Length / 1GB))
        New-Item -ItemType Directory -Force -Path "$root\Windows\Panther" | Out-Null
        [IO.File]::WriteAllText("$root\Windows\Panther\unattend.xml", (Get-AnswerText "$language"), $utf8)
        # NTLike entre avec le disque : rien à copier par une session.
        $target = "$root\$(Split-Path -Leaf $guestFolder)"
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        # Le programme d'un seul fichier, avec les bibliothèques posées à côté de lui ; sinon tout son dossier.
        $source = Split-Path -Parent $Program
        if (Test-Path -LiteralPath (Join-Path $source 'ntlike.dll')) { Copy-Item -Path (Join-Path $source '*') -Destination $target -Recurse -Force }
        else { Get-ChildItem -LiteralPath $source -File | Where-Object { $_.FullName -eq (Get-Item -LiteralPath $Program).FullName -or $_.Extension -in '.dll', '.json' } | Copy-Item -Destination $target -Force }
        # Avec /offline, bcdboot pose le chargeur de 2011, que la machine devra remplacer ; sans, il peut le choisir d'après cet ordinateur.
        # L'option date de 2026 : un bcdboot qui ne la connaît pas est relancé sans elle, puis celui de l'image.
        $code = -1
        foreach ($attempt in @("$env:SystemRoot\System32\bcdboot.exe", '/offline'), @("$env:SystemRoot\System32\bcdboot.exe", ''), @("$root\Windows\System32\bcdboot.exe", '')) {
            try { $code = Invoke-Logged $attempt[0] (@("$root\Windows", '/s', $boot, '/f', 'UEFI') + @($attempt[1] | Where-Object { $_ })) }
            catch { Write-Host "bcdboot : $($_.Exception.Message)"; $code = -1 }
            if ($code -eq 0) { break }
        }
        if ($code -ne 0) { throw "bcdboot : code $code" }
        $loaded = "$boot\EFI\Microsoft\Boot\bootmgfw.efi"
        if (-not (Test-Path -LiteralPath $loaded)) { throw 'bcdboot n''a pas écrit le gestionnaire de démarrage sur la partition EFI.' }
        Write-Host "Gestionnaire de démarrage du disque : signé par $(Get-SignerYear $loaded) ; efi\boot : $(Get-SignerYear "$boot\EFI\Boot\bootx64.efi")"
    }
    finally {
        for ($try = 1; $try -le 3; $try++) {
            try { Dismount-DiskImage -ImagePath $disk | Out-Null; break } catch { Write-Host "Fermeture du disque virtuel, essai $try : $($_.Exception.Message)"; Start-Sleep -Seconds 5 }
        }
    }
}

# Exécute un bloc dans la machine ; une session refusée un instant est redemandée.
function Invoke-Guest([Parameter(Mandatory)] [scriptblock] $Block, [object[]] $Arguments = @(), [int] $Tries = 6) {
    for ($try = 1; ; $try++) {
        try { return Invoke-Command -VMName $vmName -Credential $credential -ScriptBlock $Block -ArgumentList $Arguments -ErrorAction Stop }
        catch {
            if ($try -ge $Tries) { throw }
            Write-Host ('  session refusée, essai {0} : {1}' -f $try, $_.Exception.Message)
            Start-Sleep -Seconds 10
        }
    }
}

# L'heure du démarrage que Windows rend bouge d'une seconde quand Hyper-V règle l'horloge de la machine : seul un écart net désigne un autre démarrage.
function Test-NewBoot([string] $Boot, [string] $After) {
    if (-not $After) { return $true }
    try { return ([datetime]$Boot - [datetime]$After).TotalSeconds -gt 20 } catch { return $Boot -ne $After }
}

# Attend Windows de la machine en suivant son état, son battement et son écran. Rend l'état lu par Windows, ou rien après le délai.
# $After : démarrage à ne plus compter, quand on attend la fin d'un redémarrage.
function Wait-Guest([double] $Minutes, [Parameter(Mandatory)] [string] $Label, [string] $After) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $refusals = 0
    $picture = 0.0
    $shown = ''
    $reason = ''
    while ($timer.Elapsed.TotalMinutes -lt $Minutes) {
        Start-Sleep -Seconds 10
        # Un refus passager de Hyper-V ne fait pas perdre l'essai : le tour suivant recommence.
        try {
            $vm = Get-VM -Name $vmName
            if ("$($vm.State)" -eq 'Off') { Start-TestMachine $vmName $trial.Memory; continue }
            $refusals = 0
        }
        catch {
            Write-Host "  refus de Hyper-V ($($_.Exception.Message))"
            if (++$refusals -ge 8) { throw }
            continue
        }
        $now = '{0}, {1}' -f $vm.State, $vm.Heartbeat
        if ($now -ne $shown) { Write-Host ('  [{0:N1} min] {1}' -f $timer.Elapsed.TotalMinutes, $now); $shown = $now }
        if ("$($vm.Heartbeat)" -like 'Ok*') {
            try {
                $state = Invoke-Command -VMName $vmName -Credential $credential -ScriptBlock $readState -ErrorAction Stop
                if ($state -and (Test-NewBoot "$($state.Boot)" $After)) {
                    Write-Host ('  Windows répond après {0:N1} min' -f $timer.Elapsed.TotalMinutes)
                    return $state
                }
            }
            catch { if ("$($_.Exception.Message)" -ne $reason) { $reason = "$($_.Exception.Message)"; Write-Host "  pas encore de session ($reason)" } }
        }
        if ($timer.Elapsed.TotalMinutes - $picture -ge 4) { $picture = $timer.Elapsed.TotalMinutes; $null = Get-Screen ('{0}-{1:00}-min' -f $Label, [int]$picture) -Show }
    }
    Write-Host ('  aucune réponse de Windows en {0:N0} min' -f $Minutes)
    $null = Get-Screen "$Label-fin" -Show
}

# Redémarre Windows de la machine, et rend son état une fois revenu.
function Restart-Guest([Parameter(Mandatory)] [string] $Label) {
    $boot = "$($trial.Guest.Boot)"
    try { $null = Invoke-Command -VMName $vmName -Credential $credential -ScriptBlock { Restart-Computer -Force } -ErrorAction Stop } catch { Write-Host "  redémarrage demandé : $($_.Exception.Message)" }
    # Sans l'heure du démarrage précédent, rien ne distingue le nouveau : Windows a une minute pour s'arrêter.
    if (-not $boot) { Start-Sleep -Seconds 60 }
    $state = Wait-Guest 12 $Label $boot
    $trial.Guest = $state
    if (-not $state) { throw 'La machine ne répond plus après le redémarrage.' }
    $state
}

# Lance NTLike dans la machine, et rend son code, sa sortie et ses messages.
function Invoke-GuestProgram([string[]] $Arguments) {
    Write-Host ('machine > ntlike {0}' -f ($Arguments -join ' '))
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $run = Invoke-Guest {
        param($File, $List)
        $ErrorActionPreference = 'Continue'
        try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { $ErrorActionPreference = 'Continue' }
        $errors = Join-Path (Split-Path -Parent $File) 'erreurs.txt'
        $items = @($List | ForEach-Object { "$_" })
        $lines = @(& $File @items 2> $errors)
        [pscustomobject]@{ Code = $LASTEXITCODE; Text = $lines -join "`r`n"; Errors = "$(Get-Content -LiteralPath $errors -Raw -ErrorAction SilentlyContinue)".Trim() }
    } @((Join-Path $guestFolder (Split-Path -Leaf $Program)), $Arguments) -Tries 2
    Write-Host ('code {0}, {1:N0} s' -f $run.Code, $timer.Elapsed.TotalSeconds)
    foreach ($text in $run.Text, $run.Errors) { if ($text) { Write-Host $text } }
    $run
}

function Show-GuestLog {
    try {
        Invoke-Guest {
            param($Folder)
            Get-ChildItem -LiteralPath (Join-Path $Folder 'Logs') -Filter 'ntlike-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1 |
                ForEach-Object { Get-Content -LiteralPath $_.FullName -Tail 60 -Encoding UTF8 }
        } @($guestSpace) -Tries 2 | Write-Host
    }
    catch { Write-Host "Journal de NTLike dans la machine illisible : $($_.Exception.Message)" }
}

# État de Secure Boot que NTLike lit dans la machine, comparé avec celui que Windows y lit.
function Confirm-GuestState([Parameter(Mandatory)] [string] $Label, $Earlier) {
    $run = Invoke-GuestProgram @('secureboot', 'host', '--json', '-w', $guestSpace)
    Confirm-Equal "$Label : secureboot host, code" 0 $run.Code
    if ($run.Code -ne 0) { Show-GuestLog; return }
    Confirm-State $Label (ConvertFrom-ProgramJson $run.Text) (Invoke-Guest $readState) $Earlier
}

# Démarre la machine avec une ISO avant son disque. « démarre » : le programme d'installation s'affiche, et Windows du disque ne répond pas.
# « refusée » : le micrologiciel est passé au disque, et Windows répond ; la machine reste alors en marche, et son état est relu.
function Test-IsoStart([Parameter(Mandatory)] [string] $Iso, [Parameter(Mandatory)] [string] $Label) {
    Stop-Machine -Gently
    $null = Invoke-Again 'ISO dans le lecteur' { Get-VMDvdDrive -VMName $vmName | Set-VMDvdDrive -Path $Iso }
    $null = Invoke-Again 'Ordre de démarrage' { Set-VMFirmware -VMName $vmName -FirstBootDevice (Get-VMDvdDrive -VMName $vmName) }
    Start-TestMachine $vmName $trial.Memory
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $verdict = ''
    $bright = 0
    $measured = $false
    $refusals = 0
    while (-not $verdict -and $timer.Elapsed.TotalMinutes -lt 6) {
        Start-Sleep -Seconds 15
        try {
            $vm = Get-VM -Name $vmName
            $refusals = 0
        }
        catch {
            Write-Host "  refus de Hyper-V ($($_.Exception.Message))"
            if (++$refusals -ge 8) { throw }
            continue
        }
        if ("$($vm.Heartbeat)" -like 'Ok*') { $verdict = 'refusée'; break }
        $light = Get-Screen "$Label-essai"
        if ($null -ne $light) { $measured = $true }
        # Le programme d'installation reste affiché, sans battement ; l'écran de Windows du disque est suivi de son battement en moins d'une minute.
        if ($null -ne $light -and $light -ge 40) { $bright++ } else { $bright = 0 }
        if ($bright -ge 6) { $verdict = 'démarre' }
    }
    # Sans mesure de l'écran, six minutes sans Windows du disque valent un démarrage sur l'ISO ; un écran resté noir ne prouve rien.
    if (-not $verdict) { $verdict = if ($measured) { 'ni l''ISO ni le disque en 6 min' } else { 'démarre' } }
    Write-Host ('  {0} : {1} après {2:N1} min' -f (Split-Path -Leaf $Iso), $verdict, $timer.Elapsed.TotalMinutes)
    $null = Get-Screen $Label -Show
    if ($verdict -eq 'refusée') { $trial.Guest = Wait-Guest 10 "$Label-disque" }
    else {
        Stop-Machine
        $trial.Guest = $null
        $null = Invoke-Again 'Ordre de démarrage' { Set-VMFirmware -VMName $vmName -FirstBootDevice (Get-VMHardDiskDrive -VMName $vmName) }
    }
    $null = Invoke-Again 'Lecteur vidé' { Get-VMDvdDrive -VMName $vmName | Set-VMDvdDrive -Path $null }
    $verdict
}

# Remet Windows du disque en marche après l'essai d'une ISO, quand il ne tourne pas déjà.
function Start-Guest([Parameter(Mandatory)] [string] $Label) {
    if ($trial.Guest) { return }
    if ("$((Get-VM -Name $vmName).State)" -eq 'Off') { Start-TestMachine $vmName $trial.Memory }
    $trial.Guest = Wait-Guest 12 $Label
    if (-not $trial.Guest) { throw 'La machine ne redémarre pas sur son disque.' }
}

Invoke-Part 'Programme' {
    $run = Invoke-Program @('--version')
    Confirm-That 'ntlike se lance, et dit sa version' { $run.Code -eq 0 -and "$($run.Text)".Trim() -match '^\d+\.\d+' } "code $($run.Code) : $($run.Text)"
}
if (Test-Failed '*') {
    # Rien d'autre ne peut réussir, et l'image n'est pas encore téléchargée.
    $null = Save-Checks $ReportDirectory 'secureboot'
    exit 1
}

Invoke-Part 'Cet ordinateur' {
    $before = Read-HostState
    if (-not $before) { Add-Check 'Secure Boot de cet ordinateur lu par Windows' 'ECHEC' 'Windows PowerShell n''a rien rendu'; return }
    Show-State 'Windows' $before
    $run = Invoke-Program @('secureboot', 'host', '--json', '-w', $space)
    Confirm-Equal 'Cet ordinateur : secureboot host, code' 0 $run.Code
    if ($run.Code -ne 0) { Show-Log $space; return }
    $after = Read-HostState
    if (-not $after) { $after = $before }
    Confirm-State 'Cet ordinateur' (ConvertFrom-ProgramJson $run.Text) $after $before
    if ($null -eq $after.Enabled) { Add-Check 'secureboot prepare sur cet ordinateur' 'IGNORE' 'pas d''UEFI'; return }

    $simulated = Invoke-Program @('secureboot', 'prepare', 'deploy', '--what-if', '-w', $space)
    $unchanged = Read-HostState
    Confirm-That 'prepare deploy --what-if : code 0, et rien n''est demandé à Windows' {
        $simulated.Code -eq 0 -and $null -ne $unchanged -and [int]$unchanged.Pending -eq [int]$after.Pending -and "$($unchanged.Task)" -eq "$($after.Task)"
    } ('code {0}, en attente 0x{1:X}, tâche {2}' -f $simulated.Code, [int]$after.Pending, $after.Task)
    if ($after.Enabled) { Add-Check 'prepare deploy sur cet ordinateur' 'IGNORE' 'Secure Boot y est actif : l''étape ne se fait que dans la machine virtuelle'; return }
    # Secure Boot inactif : l'étape ne doit rien demander à Windows, et le dire par le code 0.
    $done = Invoke-Program @('secureboot', 'prepare', 'deploy', '--yes', '--verbose', '-w', $space)
    Write-Host $done.Text
    $unchanged = Read-HostState
    Confirm-That 'prepare deploy sans Secure Boot : code 0, et rien n''est demandé à Windows' {
        $done.Code -eq 0 -and $null -ne $unchanged -and [int]$unchanged.Pending -eq [int]$after.Pending -and "$($unchanged.Task)" -eq "$($after.Task)"
    } ('code {0}, en attente 0x{1:X}, tâche {2}' -f $done.Code, [int]$after.Pending, $after.Task)
    if ($done.Code -ne 0) { Show-Log $space }
}

if ($withMachine) {
    Invoke-Part 'Hyper-V' {
        # Disque de la machine, quatre ISO et le support ; l'image d'abord quand elle est à télécharger.
        $needed = if (Test-Path -LiteralPath $Image) { 33 } else { 40 }
        $free = Get-FreeSpace
        Confirm-That "Hyper-V répond, et $needed Go sont libres pour la machine" { $null = Get-VMHost; $free -ge $needed } ('{0:N0} Go libres' -f $free)
        $trial.HyperV = -not (Test-Failed 'Hyper-V*')
    }
}

Invoke-Part 'Image' {
    if (-not (Test-Path -LiteralPath $Image)) {
        if (-not $address) { throw "$Image est absente." }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        Save-Download $address $Image
        Write-Host ('Image téléchargée en {0:N1} min' -f $timer.Elapsed.TotalMinutes)
    }
    Write-Host ('{0} : {1:N0} Mo' -f $Image, ((Get-Item -LiteralPath $Image).Length / 1MB))
}
if (-not (Test-Path -LiteralPath $Image)) {
    Add-Check 'ISO, chargeurs et machine' 'IGNORE' 'sans image'
    exit [Math]::Min(1, (Save-Checks $ReportDirectory 'secureboot'))
}

try {
    Invoke-Part 'ISO d''origine' {
        $audit = Read-Audit @($Image)
        if (-not $audit) { throw "secureboot check n'a rien lu dans $Image." }
        Show-Audit $audit
        $rows = @(Get-Field $audit 'files')
        $entry = $rows | Where-Object { $_.place -eq 'efi/boot' -and $_.isEntry } | Select-Object -First 1
        Confirm-That 'Chargeurs trouvés : image El Torito, efi\boot et boot.wim' {
            @($rows | Where-Object { $_.place -like 'El Torito*' }).Count -gt 0 -and $null -ne $entry -and @($rows | Where-Object { $_.place -like 'boot.wim #*' }).Count -gt 0
        } "$($rows.Count) fichiers"
        if ($entry) { $trial.Loader = "$($entry.file)" -replace '/', '\' }
        $trial.Audit = $audit
        Use-Iso {
            param($sources)
            $root = Split-Path -Parent $sources
            $pairs = @()
            foreach ($loader in $trial.Loader, 'bootmgr.efi') {
                $row = $rows | Where-Object { $_.file -eq ($loader -replace '\\', '/') -and $_.place -notmatch 'El Torito|#|\.bin' } | Select-Object -First 1
                $opened = Join-Path $root $loader
                if (-not (Test-Path -LiteralPath $opened)) { Add-Check $loader $(if ($row) { 'ECHEC' } else { 'IGNORE' }) 'absent de l''ISO ouverte par Windows'; continue }
                # NTLike ne cite que ce qu'un micrologiciel ouvre : citer les autres ferait croire qu'une vieille signature y bloque le démarrage.
                $subsystem = Get-Subsystem $opened
                if ($subsystem -lt 10 -or $subsystem -gt 13) {
                    Confirm-That "$loader : pas cité, aucun micrologiciel ne l'ouvre" { $null -eq $row } "sous-système $subsystem, signé par $(Get-SignerYear $opened)"
                    continue
                }
                $pairs += [pscustomobject]@{ Label = $loader; Row = $row; Path = $opened }
            }
            $hashes = Get-WindowsHash @($pairs | ForEach-Object { $_.Path })
            foreach ($pair in $pairs) { Confirm-File $pair.Label $pair.Row $pair.Path $hashes }
        }
    }

    # À part : ce que NTLike lit dans l'ISO ne décide pas des parties qui n'ont besoin que d'un support.
    Invoke-Part 'Support de l''essai' {
        Use-Iso {
            param($sources)
            # Tout, sauf l'image de Windows, qui ne sert pas à démarrer.
            if (Test-Path -LiteralPath $media) { Remove-Item -LiteralPath $media -Recurse -Force }
            $copied = Invoke-Logged "$env:SystemRoot\System32\robocopy.exe" @((Split-Path -Parent $sources), $media, '/E', '/XF', 'install.wim', 'install.esd', 'install*.swm', '/R:2', '/W:5', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
            # Jusqu'à 7, robocopy a copié ; à partir de 8, des fichiers manquent. Un code négatif est celui d'un programme qui a planté.
            if ($copied -lt 0 -or $copied -ge 8) { throw "robocopy : code $copied" }
        }
        Get-ChildItem -LiteralPath $media -Recurse -File | ForEach-Object { $_.IsReadOnly = $false }
        # NTLike exige une image de Windows dans un support ; son contenu ne sert pas à créer une ISO.
        [IO.File]::WriteAllText((Join-Path $media 'sources\install.wim'), 'essai', $utf8)
        $trial.HasMedia = Test-Path -LiteralPath (Join-Path $media 'sources\boot.wim')
        Write-Host ('Support : {0:N0} Mo' -f ((Get-ChildItem -LiteralPath $media -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
    }

    Invoke-Part 'boot.wim et install.wim' {
        if (-not $trial.Audit) { Add-Check 'boot.wim et install.wim' 'IGNORE' 'l''ISO n''a pas été lue'; return }
        Use-Iso {
            param($sources)
            # L'une ne dépend pas de l'autre : une image que DISM ne monte pas n'empêche pas de lire la suivante.
            foreach ($pair in @('boot.wim', 1), @('install.wim', $Index)) {
                $file = Join-Path $sources $pair[0]
                if (-not (Test-Path -LiteralPath $file)) { Add-Check $pair[0] 'IGNORE' "absent de l'ISO (install.esd : DISM ne le monte pas)"; continue }
                try { Confirm-Wim $file $pair[1] }
                catch {
                    Add-Check "$($pair[0]) : jusqu'au bout" 'ECHEC' $_.Exception.Message
                    Write-Host $_.ScriptStackTrace
                    Show-ErrorLine $dismLog
                }
            }
        }
    }

    Invoke-Part 'Chargeur d''un support' {
        if (-not $trial.HasMedia) { Add-Check 'secureboot loader' 'IGNORE' 'le support n''a pas été copié'; return }
        # Finit par 2011 : « iso create --certificate pca2011 » garde les fichiers du dossier.
        $manager = Join-Path $media 'bootmgr.efi'
        foreach ($choice in '2011', '2023', 'both', '2011') {
            $former = Get-ContentHash $manager
            $changed = Invoke-Program @('secureboot', 'loader', $media, '--use', $choice)
            Confirm-Equal "loader $choice : code" 0 $changed.Code
            if ($changed.Code -ne 0) { continue }
            Write-Host $changed.Text
            $year = if ($choice -eq '2011') { '2011' } else { '2023' }
            $loader = Join-Path $media $trial.Loader
            Confirm-Equal "loader $choice : $($trial.Loader) signé par" $year (Get-SignerYear $loader)
            if ($trial.Loaders[$year] -and (Test-Path -LiteralPath $loader)) { Confirm-Equal "loader $choice : $($trial.Loader) est le fichier de boot.wim" $trial.Loaders[$year] (Get-FileHash -LiteralPath $loader -Algorithm SHA256).Hash }
            # La signature n'est pas contrôlée : Microsoft laisse celle de 2011 à bootmgr.efi, même parmi les fichiers de 2023.
            if ($trial.Managers[$year]) { Confirm-Equal "loader $choice : bootmgr.efi est le fichier de boot.wim" $trial.Managers[$year] (Get-ContentHash $manager) }
            elseif ($trial.Managers.Count) { Confirm-Equal "loader $choice : bootmgr.efi reste le même, boot.wim n'en a pas de $year" $former (Get-ContentHash $manager) }
            Confirm-Equal "loader $choice : efi\boot2011" ($choice -eq 'both') (Test-Path -LiteralPath (Join-Path $media 'efi\boot2011'))
        }
    }

    Invoke-Part 'ISO de chaque certificat' {
        if (-not $trial.HasMedia) { Add-Check 'iso create' 'IGNORE' 'le support n''a pas été copié'; return }
        foreach ($certificate in 'pca2011', 'uefica2023', 'both') {
            $iso = Join-Path $WorkDirectory "$certificate.iso"
            # Une ISO qui échoue n'empêche pas les suivantes.
            try {
                if (Test-Path -LiteralPath $iso) { Remove-Item -LiteralPath $iso -Force }
                $made = Invoke-Program @('iso', 'create', $media, '-o', $iso, '--certificate', $certificate, '--no-prompt', '-w', $space)
                Confirm-That "ISO $certificate : créée" { $made.Code -eq 0 -and (Test-Path -LiteralPath $iso) } ('code {0}, {1:N0} s' -f $made.Code, $made.Seconds)
                # Ce que NTLike a écrit : ses avertissements disent ce qu'il a remplacé.
                Write-Host $made.Text
                if ($made.Code -ne 0 -or -not (Test-Path -LiteralPath $iso)) { Show-Log $space; continue }
                # Seules celles de 2011 et de 2023 démarrent ensuite la machine.
                if ($withMachine -and $certificate -ne 'both') { $trial.Isos[$certificate] = $iso }
                $year = if ($certificate -eq 'pca2011') { '2011' } else { '2023' }
                Use-OtherIso $iso {
                    param($sources)
                    $root = Split-Path -Parent $sources
                    Confirm-Equal "ISO $certificate : $($trial.Loader) signé par" $year (Get-SignerYear (Join-Path $root $trial.Loader))
                    if ($certificate -eq 'both') { Confirm-Equal 'ISO both : le chargeur de efi\boot2011 signé par' '2011' (Get-SignerYear (Join-Path $root ($trial.Loader -replace '\\boot\\', '\boot2011\'))) }
                    # Le SVN du chargeur de l'ISO, lu par Windows : c'est lui qui dit ce que « --require revoked » doit répondre.
                    $trial.Svn[$certificate] = "$(Get-WindowsSvn (Join-Path $root $trial.Loader))"
                }
                # « --no-prompt » : l'image d'amorçage est celle qui n'attend pas de touche. Lue dans le fichier, sans NTLike.
                $written = @()
                $why = ''
                try { $written = @(Get-BootImage $iso $media) } catch { $why = "lecture impossible : $($_.Exception.Message)" }
                if (-not $why -and -not $written.Count) { $why = 'pas de catalogue El Torito' }
                if (-not $why -and $written[0] -eq 'inconnue') { $why = 'aucun efisys*.bin du support ne lui ressemble' }
                $wanted = if ($certificate -eq 'pca2011') { 'efisys_noprompt.bin' } else { 'efisys_noprompt_EX.bin' }
                $name = "ISO $certificate : image d'amorçage UEFI sans attente d'une touche"
                if ($why) { Add-Check $name 'IGNORE' "l'essai ne l'a pas reconnue ($why)" }
                else {
                    Confirm-That $name { $written -contains $wanted } "$wanted attendue ; image écrite : $($written -join ' = ')"
                    $trial.Waits[$certificate] = @($written | Where-Object { $_ -like 'efisys_noprompt*' }).Count -eq 0
                }
                $read = Read-Audit @($iso)
                Show-Audit $read
                $files = @(Get-Field $read 'files')
                $first = $files | Where-Object { $_.place -like 'El Torito*' } | Select-Object -First 1
                Confirm-That "ISO $certificate : chargeur de l'image El Torito" { $null -ne $first -and (Get-AuditYear $first) -contains $year } "$(if ($first) { (Get-AuditYear $first) -join ', ' })"
                $code = (Invoke-Program @('secureboot', 'check', $iso, '--require', 'revoked')).Code
                # Depuis avril 2026, la révocation impose aussi le SVN 5.0 : une image plus ancienne est alors refusée même avec le certificat de 2023.
                $svn = "$($trial.Svn[$certificate])"
                $reader = 'Windows'
                if ($svn -notmatch '^\d+\.\d+$') {
                    # Windows ne l'a pas lu : celui que NTLike a lu, et le contrôle ne vérifie plus que la règle.
                    $svn = "$(Get-Field ($files | Where-Object { $_.isEntry -and $_.place -eq 'efi/boot' } | Select-Object -First 1) 'svn')"
                    $reader = 'NTLike'
                }
                $expected = if ($certificate -eq 'pca2011' -or ($svn -match '^\d+\.\d+$' -and [version]$svn -lt [version]'5.0')) { 10 } else { 0 }
                Confirm-That "ISO $certificate : --require revoked" { $code -eq $expected } "code $code, attendu $expected, SVN $svn lu par $reader"
                $trial.Blocked[$certificate] = $code -eq 10
                $trial.Svn[$certificate] = $svn
            }
            catch {
                Add-Check "ISO $certificate : jusqu'au bout" 'ECHEC' $_.Exception.Message
                Write-Host $_.ScriptStackTrace
            }
            finally { if (-not $trial.Isos[$certificate] -and -not $KeepMachine) { Remove-Item -LiteralPath $iso -Force -ErrorAction SilentlyContinue } }
        }
        if (-not $KeepMachine) { Remove-Item -LiteralPath $media -Recurse -Force -ErrorAction SilentlyContinue }
    }

    if ($withMachine -and -not $trial.HyperV) { Add-Check 'Machine virtuelle' 'IGNORE' 'Hyper-V ne répond pas, ou la place manque' }
    elseif ($withMachine) {
        Invoke-Part 'Machine virtuelle : disque' {
            Remove-Machine
            New-SystemDisk
            $trial.Memory = Get-VmMemory $MemoryMegabytes
            New-VM -Name $vmName -Generation 2 -MemoryStartupBytes ($trial.Memory * 1MB) -VHDPath $disk -Path $WorkDirectory | Out-Null
            Add-VMDvdDrive -VMName $vmName
            Set-VM -Name $vmName -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
            Set-VMFirmware -VMName $vmName -FirstBootDevice (Get-VMHardDiskDrive -VMName $vmName) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
            Start-TestMachine $vmName $trial.Memory
            $trial.Memory = [int]((Get-VM -Name $vmName).MemoryStartup / 1MB)
        }

        Invoke-Part 'Machine virtuelle : premier démarrage' {
            if (-not (Get-VM -Name $vmName -ErrorAction SilentlyContinue)) { Add-Check 'Windows démarre avec Secure Boot' 'IGNORE' 'la machine n''a pas été créée'; return }
            $state = Wait-Guest 25 'demarrage'
            if ($state) {
                # Windows peut redémarrer une dernière fois juste après avoir créé le compte : l'état est relu une fois la machine posée.
                Start-Sleep -Seconds 30
                $settled = Wait-Guest 6 'demarrage-pose'
                if ($settled) { $state = $settled }
            }
            $trial.Guest = $state
            Confirm-That 'Windows démarre avec Secure Boot, et répond' { $null -ne $state -and $state.Enabled -eq $true } "Secure Boot d'après Windows : $(if ($state) { $state.Enabled })"
            if (-not $state) { return }
            Show-State 'Windows de la machine' $state
            Confirm-GuestState 'Machine' $state
        }

        Invoke-Part 'ISO avant la révocation' {
            if (-not $trial.Guest) { Add-Check 'Les ISO démarrent la machine' 'IGNORE' 'la machine ne répond pas'; return }
            # Les deux ISO se suivent sans repasser par le disque : ce que Windows a lu du micrologiciel est gardé.
            $trusted = Get-List $trial.Guest.Db
            $forbidden = Get-List $trial.Guest.Dbx
            foreach ($certificate in 'pca2011', 'uefica2023') {
                $label = if ($certificate -eq 'pca2011') { 'L''ISO de 2011 démarre' } else { 'L''ISO de 2023 démarre' }
                if (-not $trial.Isos[$certificate]) { Add-Check $label 'IGNORE' 'l''ISO n''a pas été créée'; continue }
                if (Test-Waiting $certificate $label) { continue }
                if ($certificate -eq 'uefica2023' -and $trusted -notcontains $new) { Write-Host "L'ISO de 2023 attend que le micrologiciel ait le certificat de 2023."; continue }
                if ($certificate -eq 'pca2011' -and $forbidden -contains $old) { Add-Check $label 'IGNORE' '2011 est déjà révoqué dans cette machine'; continue }
                Confirm-Equal $label 'démarre' (Test-IsoStart $trial.Isos[$certificate] "iso-$certificate")
                $trial.Started[$certificate] = $true
            }
            Start-Guest 'retour'
        }

        Invoke-Part 'Certificats de 2023' {
            if (-not $trial.Guest) { Add-Check 'secureboot prepare deploy' 'IGNORE' 'la machine ne répond pas'; return }
            $state = $trial.Guest
            $ready = Test-Deployed $state
            $code = -1
            $progress = ''
            $stuck = $false
            for ($pass = 1; $pass -le 4; $pass++) {
                $before = $state
                $code = (Invoke-GuestProgram @('secureboot', 'prepare', 'deploy', '--yes', '--verbose', '-w', $guestSpace)).Code
                $state = Invoke-Guest $readState
                $trial.Guest = $state
                Show-State "Passage $pass" $state
                if ($pass -eq 1 -and -not $ready -and "$($state.Task)" -eq 'absente') {
                    # Sans la tâche de Windows, rien ne se ferait : NTLike doit refuser, sans laisser de demande que Windows ferait un autre jour.
                    Confirm-That 'prepare deploy sans la tâche Secure-Boot-Update : refusé, et rien n''est demandé à Windows' { $code -notin 0, 11 -and [int]$state.Pending -eq [int]$before.Pending } ('code {0}, en attente 0x{1:X} après 0x{2:X}' -f $code, [int]$state.Pending, [int]$before.Pending)
                }
                elseif ($pass -eq 1 -and -not $ready) {
                    Confirm-That 'prepare deploy : Windows a reçu la demande' { ([int]$state.Pending -band 0x5944) -ne 0 -or "$($state.Status)" -ne "$($before.Status)" -or (Test-Deployed $state) } ('en attente 0x{0:X}, avancement « {1} » après « {2} »' -f [int]$state.Pending, $state.Status, $before.Status)
                }
                # Un redémarrage qui n'a rien fait avancer : Windows n'ira pas plus loin.
                $stuck = (Get-Progress $state) -eq $progress
                if ($code -ne 11 -or $pass -eq 4 -or (Test-Deployed $state) -or $stuck) { break }
                $progress = Get-Progress $state
                $state = Restart-Guest "deploy-$pass"
            }
            if ($code -eq 11 -and (Test-Deployed $state)) {
                # Windows a fini entre la réponse de NTLike et la relecture : la commande est redemandée, sans redémarrer.
                $code = (Invoke-GuestProgram @('secureboot', 'prepare', 'deploy', '--yes', '--verbose', '-w', $guestSpace)).Code
                $state = Invoke-Guest $readState
                $trial.Guest = $state
            }
            if ($code -notin 0, 11) { Show-GuestLog }
            $done = Test-Deployed $state
            $year = Get-ManagerYear $state
            $obstacle = Get-Obstacle $state
            $detail = 'code {0} ; avancement « {1} », en attente 0x{2:X}, gestionnaire de démarrage {3} ; {4}' -f $code, $state.Status, [int]$state.Pending, $year, $obstacle
            # Le code de la commande dit ce que Windows dit : 0 quand tout est en place, 11 tant qu'un redémarrage est attendu, 4 quand Windows ne
            # finira pas et dit pourquoi. Sans la tâche de Windows, le refus a été jugé au premier passage.
            if ($done -or "$($state.Task)" -ne 'absente') { Confirm-That 'prepare deploy : le code suit l''état de Windows' { Test-DeployCode $code $done $obstacle } $detail }
            $name = 'Certificats et gestionnaire de démarrage de 2023 en place'
            if ($ready) { Add-Check $name 'IGNORE' "ils l'étaient avant la première demande ; $detail" }
            elseif ($done -and $year -eq '2023') { Add-Check $name 'OK' $detail }
            elseif ($done -and -not $year) { Add-Check $name 'IGNORE' "gestionnaire de démarrage non lu ($($state.Reason)) ; $detail" }
            elseif (-not $done -and $obstacle) { Add-Check $name 'IGNORE' $detail }
            elseif (-not $done -and $code -eq 11 -and -not $stuck) { Add-Check $name 'IGNORE' "Windows avançait encore après trois redémarrages ; $detail" }
            else { Add-Check $name 'ECHEC' $detail }
            Confirm-GuestState 'Machine après deploy' $state
        }

        Invoke-Part 'ISO de 2023 après les certificats' {
            if ($trial.Started['uefica2023']) { Write-Host 'Déjà démarrée.'; return }
            if ($trial.Waits['uefica2023']) { Write-Host 'Déjà écartée : son image d''amorçage attend une touche.'; return }
            if (-not $trial.Guest -or -not $trial.Isos['uefica2023']) { Add-Check 'L''ISO de 2023 démarre' 'IGNORE' 'sans machine ou sans ISO'; return }
            if ((Get-List $trial.Guest.Db) -notcontains $new) { Add-Check 'L''ISO de 2023 démarre' 'IGNORE' 'le micrologiciel de la machine n''a pas reçu le certificat de 2023'; return }
            Confirm-Equal 'L''ISO de 2023 démarre' 'démarre' (Test-IsoStart $trial.Isos['uefica2023'] 'iso-uefica2023')
            $trial.Started['uefica2023'] = $true
            if ($Revoke) { Start-Guest 'retour' }
        }

        if ($Revoke) {
            Invoke-Part 'Révocation de 2011' {
                if (-not $trial.Guest) { Add-Check 'secureboot prepare revoke' 'IGNORE' 'la machine ne répond pas'; return }
                $state = $trial.Guest
                $already = (Get-List $state.Dbx) -contains $old
                $ready = Test-RevocationReady $state
                Write-Host ('Prête pour la révocation, d''après Windows : {0} (certificats de 2023 en place : {1} ; gestionnaire de démarrage : {2} ; micrologiciel qui refuse : {3})' -f $(if ($null -eq $ready) { 'inconnu' } else { $ready }),
                    (Test-Deployed $state), (Get-ManagerYear $state), $state.Blocked)
                $code = -1
                $progress = ''
                $stuck = $false
                for ($pass = 1; $pass -le 3; $pass++) {
                    $code = (Invoke-GuestProgram @('secureboot', 'prepare', 'revoke', '--yes', '--verbose', '-w', $guestSpace)).Code
                    $state = Invoke-Guest $readState
                    $trial.Guest = $state
                    Show-State "Passage $pass" $state
                    # Une révocation acceptée à tort n'est pas poursuivie : la machine ne démarrerait plus.
                    $stuck = (Get-Progress $state) -eq $progress
                    if ($code -ne 11 -or $pass -eq 3 -or ($ready -eq $false -and -not $already) -or (Get-List $state.Dbx) -contains $old -or $stuck) { break }
                    $progress = Get-Progress $state
                    $state = Restart-Guest "revoke-$pass"
                }
                if ($code -eq 11 -and (Get-List $state.Dbx) -contains $old) {
                    # Windows a fini entre la réponse de NTLike et la relecture : la commande est redemandée, sans redémarrer.
                    $code = (Invoke-GuestProgram @('secureboot', 'prepare', 'revoke', '--yes', '--verbose', '-w', $guestSpace)).Code
                    $state = Invoke-Guest $readState
                    $trial.Guest = $state
                }
                $revoked = (Get-List $state.Dbx) -contains $old
                $obstacle = Get-Obstacle $state
                $detail = 'code {0} ; dbx : {1} ; en attente 0x{2:X} ; {3}' -f $code, ((Get-List $state.Dbx) -join ', '), [int]$state.Pending, $obstacle
                if (-not $revoked -and "$($state.Task)" -eq 'absente') {
                    Confirm-That 'prepare revoke sans la tâche Secure-Boot-Update : refusé, et rien n''est demandé à Windows' { $code -notin 0, 11 -and -not ([int]$state.Pending -band 0x80) } $detail
                    return
                }
                if ($ready -eq $false -and -not $already) {
                    Confirm-That 'Révocation refusée tant que 2023 n''est pas en place, et rien n''est demandé à Windows' { $code -notin 0, 11 -and -not $revoked -and -not ([int]$state.Pending -band 0x80) } $detail
                    return
                }
                if ($code -notin 0, 11) { Show-GuestLog }
                if ($null -eq $ready -and $code -notin 0, 11 -and -not $revoked) {
                    Add-Check 'prepare revoke : le code suit l''état de Windows' 'IGNORE' "Windows n'a pas lu le gestionnaire de démarrage ($($state.Reason)) : ce refus ne peut pas être jugé ; $detail"
                    return
                }
                Confirm-That 'prepare revoke : le code suit l''état de Windows' { ($code -eq 0 -and $revoked) -or ($code -eq 11 -and -not $revoked) } $detail
                $name = '2011 révoqué dans le micrologiciel'
                if ($already) { Add-Check $name 'IGNORE' "il l'était avant la demande ; $detail" }
                elseif ($revoked) { Add-Check $name 'OK' $detail }
                elseif ($obstacle) { Add-Check $name 'IGNORE' $detail }
                elseif ($code -eq 11 -and -not $stuck) { Add-Check $name 'IGNORE' "Windows avançait encore après deux redémarrages ; $detail" }
                else { Add-Check $name 'ECHEC' $detail }
                Confirm-GuestState 'Machine révoquée' $state
                if (-not $revoked) { return }
                # Le micrologiciel juge : il refuse le chargeur de 2011 et passe au disque, dont le gestionnaire de démarrage est celui de 2023.
                if ($trial.Isos['pca2011'] -and -not (Test-Waiting 'pca2011' 'L''ISO de 2011 est refusée, et Windows démarre de son disque')) {
                    Confirm-Equal 'L''ISO de 2011 est refusée, et Windows démarre de son disque' 'refusée' (Test-IsoStart $trial.Isos['pca2011'] 'iso-pca2011-revoque')
                    if ($trial.Blocked.ContainsKey('pca2011')) { Confirm-Equal '« --require revoked » avait prévu ce refus' $true $trial.Blocked['pca2011'] }
                    else { Add-Check '« --require revoked » avait prévu ce refus' 'IGNORE' 'la prévision n''a pas été obtenue' }
                }
                if ($trial.Isos['uefica2023'] -and -not (Test-Waiting 'uefica2023' 'L''ISO de 2023 après la révocation')) {
                    # Le chargeur de 2023 démarre encore, sauf si son SVN est plus ancien que celui que Windows vient d'écrire dans dbx.
                    $minimum = "$($state.Svn)"
                    $svn = "$($trial.Svn['uefica2023'])"
                    $expected = if ($minimum -match '^\d+\.\d+$' -and $svn -match '^\d+\.\d+$' -and [version]$svn -lt [version]$minimum) { 'refusée' } else { 'démarre' }
                    $verdict = Test-IsoStart $trial.Isos['uefica2023'] 'iso-uefica2023-revoque'
                    $name = "L'ISO de 2023 après la révocation (SVN $svn, minimum de dbx « $minimum »)"
                    # Un gestionnaire de démarrage plus ancien que le minimum se refuse lui-même : s'il s'arrête sur son écran au lieu de rendre la
                    # main au micrologiciel, rien ne le distingue ici du programme d'installation.
                    if ($expected -eq 'démarre' -or $verdict -eq 'refusée') { Confirm-Equal $name $expected $verdict }
                    else { Add-Check $name 'IGNORE' "$verdict, alors que ce SVN est plus ancien que le minimum : voir l'écran iso-uefica2023-revoque" }
                }
            }
        }
    }
}
finally {
    if ($withMachine -and -not $KeepMachine) {
        try { Remove-Machine } catch { Write-Host "Retrait de la machine : $($_.Exception.Message)" }
        Remove-Item -LiteralPath $disk -Force -ErrorAction SilentlyContinue
    }
    Close-AllImage
    if (-not $KeepMachine) {
        # Rien que ce que l'essai a créé : l'image d'origine reste, même rangée dans ce dossier.
        foreach ($certificate in 'pca2011', 'uefica2023', 'both') { Remove-Item -LiteralPath (Join-Path $WorkDirectory "$certificate.iso") -Force -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $media, $scratch -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'secureboot'))
