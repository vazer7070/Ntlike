<#
.SYNOPSIS
  Essaie « ntlike secureboot » avec les fichiers de Microsoft : signatures d'une ISO, chargeurs changés, cet ordinateur, puis une machine virtuelle.
.DESCRIPTION
  1. « secureboot check » sur l'ISO : signataire et empreinte de chaque chargeur comparés avec Get-AuthenticodeSignature et Get-AppLockerFileInformation,
     boot.wim et install.wim comparés avec une image montée.
  2. « secureboot loader » sur le dossier, puis une ISO par choix de certificat (pca2011, uefica2023, both) : chaque résultat est relu sans NTLike.
  3. « secureboot host » comparé avec Confirm-SecureBootUEFI, Get-SecureBootUEFI et le registre. Rien n'est modifié.
  4. Avec -Machine : Windows est appliqué sur un disque virtuel et démarré dans une machine Hyper-V avec Secure Boot. Le contrôle y est refait, les
     certificats de 2023 sont installés, et chaque ISO est démarrée. Avec -Revoke : 2011 y est révoqué, et l'ISO de 2011 doit alors être refusée.
  Dix minutes ; avec -Machine, trente à quarante de plus, Hyper-V et 40 Go ; avec -Revoke, quinze de plus. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows.
.PARAMETER Index
  Édition appliquée sur la machine virtuelle.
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
$name = 'ntlike-secureboot'
$space = Join-Path $WorkDirectory 'espace'
$media = Join-Path $WorkDirectory 'support'
$mount = Join-Path $WorkDirectory 'montage'
$screens = Join-Path $ReportDirectory 'ecrans-secureboot'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $space, $media, $mount, $screens | Out-Null
$console = Join-Path $ReportDirectory 'secureboot-console.txt'
if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
$utf8 = New-Object System.Text.UTF8Encoding $false
$old = 'Microsoft Windows Production PCA 2011'
$new = 'Windows UEFI CA 2023'

function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $WorkDirectory 'erreurs.txt'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $run = [pscustomobject]@{ Code = $code; Text = $lines -join [Environment]::NewLine; Errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim() }
    [IO.File]::AppendAllText($console, ("> ntlike {0}`r`n{1}`r`n{2}`r`n[code {3}]`r`n`r`n" -f ($Arguments -join ' '), $run.Text, $run.Errors, $code), $utf8)
    $run
}

# Résultat JSON de « secureboot check » : la première source.
function Read-Audit([string[]] $Arguments) {
    $run = Invoke-Program (@('secureboot', 'check') + $Arguments + '--json')
    try { return @(ConvertFrom-Json -InputObject $run.Text)[0] }
    catch { throw ('sortie JSON illisible (code {0}) : {1}' -f $run.Code, $run.Errors) }
}

# « 2011 » ou « 2023 », d'après l'autorité qui a signé le fichier, sans NTLike.
function Get-SignerYear([Parameter(Mandatory)] [string] $Path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if (-not $signature.SignerCertificate) { return 'non signé' }
    if ($signature.SignerCertificate.Issuer -match [regex]::Escape($old)) { '2011' } elseif ($signature.SignerCertificate.Issuer -match [regex]::Escape($new)) { '2023' } else { $signature.SignerCertificate.Issuer }
}

function Get-AuditYear($File) {
    $names = @($File.signatures | ForEach-Object authority)
    if ($names -match 'PCA 2011') { '2011' } elseif ($names -match 'UEFI CA 2023') { '2023' } else { $names -join ', ' }
}

# Empreinte Authenticode, calculée par Windows (AppLocker n'ouvre que certaines extensions).
function Get-WindowsHash([Parameter(Mandatory)] [string] $Path) {
    $copy = Join-Path $WorkDirectory 'empreinte.exe'
    Copy-Item -LiteralPath $Path -Destination $copy -Force
    try {
        (Get-Item -LiteralPath $copy).IsReadOnly = $false
        "$((Get-AppLockerFileInformation -Path $copy).Hash.HashDataString)" -replace '^0x', ''
    }
    finally { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
}

# Un fichier vu par NTLike est celui que Windows lit.
function Confirm-File([Parameter(Mandatory)] [string] $Label, $File, [Parameter(Mandatory)] [string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { Add-Check $Label $(if ($File) { 'ECHEC' } else { 'IGNORE' }) 'absent de l''image'; return }
    if (-not $File) { Add-Check $Label 'ECHEC' 'non trouvé par NTLike'; return }
    Confirm-Equal "$Label : signataire" (Get-SignerYear $Path) (Get-AuditYear $File)
    Confirm-Equal "$Label : empreinte" (Get-WindowsHash $Path) "$($File.hash)".ToUpperInvariant()
}

function Use-Iso([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [scriptblock] $Block) {
    $drive = (Mount-DiskImage -ImagePath $Path -PassThru | Get-Volume).DriveLetter
    try { & $Block "${drive}:" } finally { Dismount-DiskImage -ImagePath $Path | Out-Null }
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

# Fichiers d'une image d'un WIM, comparés avec ceux de l'image montée.
function Confirm-Wim([Parameter(Mandatory)] [string] $Label, [Parameter(Mandatory)] [string] $Wim, [Parameter(Mandatory)] [int] $Number) {
    $audit = Read-Audit @($Wim)
    if (@($audit.problems).Count) { @($audit.problems) | ForEach-Object { "  $_" } | Write-Host }
    Mount-WindowsImage -ImagePath $Wim -Index $Number -Path $mount -ReadOnly | Out-Null
    try {
        foreach ($file in 'Windows\Boot\EFI\bootmgfw.efi', 'Windows\Boot\EFI_EX\bootmgfw_EX.efi') {
            $found = @($audit.files | Where-Object { $_.file -eq ($file -replace '\\', '/') -and (Test-Place $_.place $Number) })[0]
            Confirm-File "$Label, $(Split-Path -Leaf $file)" $found (Join-Path $mount $file)
            if ($found) { Confirm-That "$Label, $(Split-Path -Leaf $file) : SVN lu" { "$($found.svn)" -match '^\d+\.\d+$' } "$($found.svn)" }
        }
    }
    finally { Dismount-WindowsImage -Path $mount -Discard | Out-Null }
}

function Show-Screen([Parameter(Mandatory)] [string] $Label) {
    $file = Join-Path $screens "$Label.jpg"
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $name -Path $file 2>&1 | Out-Null
    if (-not (Test-Path -LiteralPath $file)) { return }
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

function Remove-Machine {
    if (-not (Get-VM -Name $name -ErrorAction SilentlyContinue)) { return }
    Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
    Remove-VM -Name $name -Force
}

# Mot de passe d'une machine qui ne vit que le temps de l'essai.
$secret = 'Aa1!' + [guid]::NewGuid().ToString('N').Substring(0, 16)
$credential = New-Object System.Management.Automation.PSCredential '.\Testeur', (ConvertTo-SecureString $secret -AsPlainText -Force)

function Get-AnswerText([Parameter(Mandatory)] [string] $Language) {
    $component = 'processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"'
    @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-International-Core" $component>
      <InputLocale>$Language</InputLocale><SystemLocale>$Language</SystemLocale><UILanguage>$Language</UILanguage><UserLocale>$Language</UserLocale>
    </component>
    <component name="Microsoft-Windows-Shell-Setup" $component>
      <OOBE><HideEULAPage>true</HideEULAPage><HideOnlineAccountScreens>true</HideOnlineAccountScreens><HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE><ProtectYourPC>3</ProtectYourPC></OOBE>
      <UserAccounts><LocalAccounts><LocalAccount wcm:action="add"><Name>Testeur</Name><Group>Administrators</Group><Password><Value>$secret</Value><PlainText>true</PlainText></Password></LocalAccount></LocalAccounts></UserAccounts>
    </component>
  </settings>
</unattend>
"@
}

# Disque virtuel démarrable, sans programme d'installation.
function New-SystemDisk([Parameter(Mandatory)] [string] $Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
    New-VHD -Path $Path -SizeBytes 64GB -Dynamic | Out-Null
    $number = (Mount-DiskImage -ImagePath $Path -Access ReadWrite -PassThru | Get-DiskImage).Number
    try {
        Initialize-Disk -Number $number -PartitionStyle GPT
        Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Remove-Partition -Confirm:$false
        $system = New-Partition -DiskNumber $number -Size 260MB -GptType '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}' -AssignDriveLetter
        $system | Format-Volume -FileSystem FAT32 -NewFileSystemLabel 'SYSTEM' | Out-Null
        New-Partition -DiskNumber $number -Size 16MB -GptType '{e3c9e316-0b5c-4db8-817d-f92df00215ae}' | Out-Null
        $windows = New-Partition -DiskNumber $number -UseMaximumSize -AssignDriveLetter
        $windows | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Windows' | Out-Null
        $root = "$((Get-Partition -DiskNumber $number -PartitionNumber $windows.PartitionNumber).DriveLetter):"
        $boot = "$((Get-Partition -DiskNumber $number -PartitionNumber $system.PartitionNumber).DriveLetter):"
        $language = Use-Iso $Image {
            param($drive)
            $wim = @(Get-ChildItem -LiteralPath "$drive\sources" -Filter 'install.*' | Where-Object Extension -in '.wim', '.esd')[0].FullName
            Expand-WindowsImage -ImagePath $wim -Index $Index -ApplyPath "$root\" | Out-Null
            @((Get-WindowsImage -ImagePath $wim -Index $Index).Languages)[0] -replace '\s.*$', ''
        }
        New-Item -ItemType Directory -Force -Path "$root\Windows\Panther" | Out-Null
        [IO.File]::WriteAllText("$root\Windows\Panther\unattend.xml", (Get-AnswerText $language), $utf8)
        $code = Invoke-Logged "$root\Windows\System32\bcdboot.exe" @("$root\Windows", '/s', $boot, '/f', 'UEFI')
        if ($code) { throw "bcdboot : code $code" }
    }
    finally { Dismount-DiskImage -ImagePath $Path | Out-Null }
}

# Windows de la machine répond-il ? Rend l'ordinateur prêt, ou rien après le délai.
function Wait-Guest([int] $Minutes) {
    $limit = (Get-Date).AddMinutes($Minutes)
    while ((Get-Date) -lt $limit) {
        try { return Invoke-Command -VMName $name -Credential $credential -ScriptBlock { $env:COMPUTERNAME } -ErrorAction Stop }
        catch { Start-Sleep -Seconds 10 }
    }
}

function Restart-Guest {
    try { Invoke-Command -VMName $name -Credential $credential -ScriptBlock { Restart-Computer -Force } -ErrorAction Stop } catch { Write-Verbose "$_" }
    Start-Sleep -Seconds 30
    if (-not (Wait-Guest 15)) { Show-Screen 'redemarrage'; throw 'La machine ne répond plus après le redémarrage.' }
}

# Lance NTLike dans la machine.
function Invoke-GuestProgram([string[]] $Arguments) {
    Write-Host ('machine > ntlike {0}' -f ($Arguments -join ' '))
    $run = Invoke-Command -VMName $name -Credential $credential -ArgumentList (, $Arguments) -ErrorAction Stop -ScriptBlock {
        param($List)
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        $ErrorActionPreference = 'Continue'
        $lines = @(& C:\ntlike.exe @List 2> C:\ntlike-erreurs.txt)
        [pscustomobject]@{ Code = $LASTEXITCODE; Text = $lines -join "`r`n"; Errors = "$(Get-Content -LiteralPath C:\ntlike-erreurs.txt -Raw)" }
    }
    [IO.File]::AppendAllText($console, ("machine > ntlike {0}`r`n{1}`r`n{2}`r`n[code {3}]`r`n`r`n" -f ($Arguments -join ' '), $run.Text, $run.Errors, $run.Code), $utf8)
    $run
}

# État lu par Windows, sans NTLike.
$readState = {
    function Get-Text([string] $Name) { try { [Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI -Name $Name -ErrorAction Stop).Bytes) } catch { '' } }
    $enabled = $null
    try { $enabled = Confirm-SecureBootUEFI -ErrorAction Stop } catch { $enabled = $null }
    $servicing = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\Servicing' -ErrorAction SilentlyContinue
    [pscustomobject]@{
        Enabled = $enabled
        Db = Get-Text 'db'
        Dbx = Get-Text 'dbx'
        Kek = Get-Text 'KEK'
        Status = "$($servicing.UEFICA2023Status)"
        Pending = [int](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot' -ErrorAction SilentlyContinue).AvailableUpdates
    }
}

function Confirm-State([Parameter(Mandatory)] [string] $Label, $Audit, $State) {
    if ($null -eq $State.Enabled) {
        Confirm-That "$Label : pas d'UEFI" { $null -eq $Audit -or -not $Audit.read } "$($Audit | ConvertTo-Json -Depth 4 -Compress)"
        return
    }
    Confirm-Equal "$Label : Secure Boot actif" $State.Enabled $Audit.enabled
    foreach ($authority in $old, $new, 'Microsoft Corporation UEFI CA 2011', 'Microsoft UEFI CA 2023') {
        Confirm-Equal "$Label : $authority dans db" ($State.Db.Contains($authority)) (@($Audit.trusted | Where-Object name -like "*$authority*").Count -gt 0)
    }
    Confirm-Equal "$Label : 2011 dans dbx" ($State.Dbx.Contains($old)) (@($Audit.revoked | Where-Object name -like "*$old*").Count -gt 0)
    Confirm-Equal "$Label : KEK 2023" ($State.Kek.Contains('Microsoft Corporation KEK 2K CA 2023')) (@($Audit.keyExchange | Where-Object name -like '*KEK 2K CA 2023*').Count -gt 0)
    Confirm-Equal "$Label : avancement" $State.Status $Audit.status
    Confirm-Equal "$Label : étapes en attente" $State.Pending $Audit.pending
}

# Démarre la machine avec l'ISO d'abord, le disque ensuite : si Windows répond, le micrologiciel a refusé l'ISO.
function Test-IsoStart([Parameter(Mandatory)] [string] $Iso, [Parameter(Mandatory)] [string] $Label) {
    Stop-VM -Name $name -TurnOff -Force
    Set-VMDvdDrive -VMName $name -Path $Iso
    Set-VMFirmware -VMName $name -BootOrder (Get-VMDvdDrive -VMName $name), (Get-VMHardDiskDrive -VMName $name)
    Start-VM -Name $name
    $answered = [bool](Wait-Guest 5)
    Show-Screen $Label
    Stop-VM -Name $name -TurnOff -Force
    Set-VMDvdDrive -VMName $name -Path $null
    Set-VMFirmware -VMName $name -BootOrder (Get-VMHardDiskDrive -VMName $name), (Get-VMDvdDrive -VMName $name)
    Start-VM -Name $name
    if (-not (Wait-Guest 15)) { throw 'La machine ne redémarre pas sur son disque.' }
    -not $answered
}

$isos = @{}
$failures = 0
try {
    Write-Section 'ISO d''origine'
    $audit = Read-Audit @($Image)
    @($audit.files) | ForEach-Object { '  {0} {1} : {2}, SVN {3}' -f $_.place, $_.file, (Get-AuditYear $_), $_.svn } | Write-Host
    @($audit.problems) | ForEach-Object { "  $_" } | Write-Host
    Confirm-That 'Fichiers trouvés, image El Torito comprise' { @($audit.files).Count -ge 4 -and [bool](@($audit.files | Where-Object place -like 'El Torito*').Count) } "$(@($audit.files).Count) fichiers"
    Use-Iso $Image {
        param($drive)
        foreach ($file in 'efi\boot\bootx64.efi', 'bootmgr.efi') {
            $found = @($audit.files | Where-Object { $_.file -eq ($file -replace '\\', '/') -and $_.place -notmatch 'El Torito|#' })[0]
            Confirm-File $file $found "$drive\$file"
        }
        & robocopy.exe "$drive\" $media /E /XF install.wim install.esd install*.swm /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy : code $LASTEXITCODE" }
    }
    Get-ChildItem -LiteralPath $media -Recurse -File | ForEach-Object { $_.IsReadOnly = $false }
    # L'ISO n'est faite que pour démarrer : le contenu de install.wim ne compte pas.
    [IO.File]::WriteAllText((Join-Path $media 'sources\install.wim'), 'essai', $utf8)

    Write-Section 'boot.wim et install.wim'
    Confirm-Wim 'boot.wim 1' (Join-Path $media 'sources\boot.wim') 1
    Use-Iso $Image {
        param($drive)
        $wim = "$drive\sources\install.wim"
        if (Test-Path -LiteralPath $wim) { Confirm-Wim "install.wim $Index" $wim $Index } else { Add-Check 'install.wim' 'IGNORE' 'install.esd : compression solide' }
    }

    Write-Section 'Chargeur d''un support'
    # Finit par 2011 : « iso create --certificate pca2011 » garde les fichiers du dossier.
    foreach ($choice in '2011', '2023', 'both', '2011') {
        $changed = Invoke-Program @('secureboot', 'loader', $media, '--use', $choice)
        Confirm-Equal "loader $choice : code" 0 $changed.Code
        Confirm-Equal "loader $choice : bootx64.efi" $(if ($choice -eq '2011') { '2011' } else { '2023' }) (Get-SignerYear (Join-Path $media 'efi\boot\bootx64.efi'))
        Confirm-Equal "loader $choice : efi\boot2011" ($choice -eq 'both') (Test-Path -LiteralPath (Join-Path $media 'efi\boot2011\bootx64.efi'))
    }

    Write-Section 'ISO de chaque certificat'
    foreach ($certificate in 'pca2011', 'uefica2023', 'both') {
        $iso = Join-Path $WorkDirectory "$certificate.iso"
        if (Test-Path -LiteralPath $iso) { Remove-Item -LiteralPath $iso -Force }
        $made = Invoke-Program @('iso', 'create', $media, '-o', $iso, '--certificate', $certificate, '--no-prompt', '-w', $space)
        Confirm-Equal "ISO $certificate : code" 0 $made.Code
        if ($made.Code) { $made.Errors | Write-Host; continue }
        $isos[$certificate] = $iso
        $year = if ($certificate -eq 'pca2011') { '2011' } else { '2023' }
        Use-Iso $iso {
            param($drive)
            Confirm-Equal "ISO $certificate : bootx64.efi" $year (Get-SignerYear "$drive\efi\boot\bootx64.efi")
            if ($certificate -eq 'both') { Confirm-Equal 'ISO both : efi\boot2011' '2011' (Get-SignerYear "$drive\efi\boot2011\bootx64.efi") }
        }
        $check = Read-Audit @($iso)
        $first = @($check.files | Where-Object place -like 'El Torito*')[0]
        Confirm-Equal "ISO $certificate : chargeur El Torito" $year (Get-AuditYear $first)
        $code = (Invoke-Program @('secureboot', 'check', $iso, '--require', 'revoked')).Code
        # Depuis avril 2026, la révocation impose aussi le SVN 5.0 : une image plus ancienne peut être refusée avec le certificat de 2023.
        $svn = "$(@($check.files | Where-Object { $_.file -eq 'efi/boot/bootx64.efi' -and $_.place -notlike 'El Torito*' })[0].svn)"
        $expected = if ($certificate -eq 'pca2011' -or ($svn -and [version]$svn -lt [version]'5.0')) { 10 } else { 0 }
        Confirm-That "ISO $certificate : --require revoked" { $code -eq $expected } "code $code, attendu $expected, SVN $svn"
    }

    Write-Section 'Cet ordinateur'
    $state = & $readState
    $run = Invoke-Program @('secureboot', 'host', '--json', '-w', $space)
    Confirm-Equal 'secureboot host : code' 0 $run.Code
    Confirm-State 'Cet ordinateur' (ConvertFrom-Json -InputObject $run.Text) $state

    if ($Machine) {
        Write-Section 'Machine virtuelle avec Secure Boot'
        $disk = Join-Path $WorkDirectory 'machine.vhdx'
        Remove-Machine
        New-SystemDisk $disk
        $memory = Get-VmMemory $MemoryMegabytes
        New-VM -Name $name -Generation 2 -MemoryStartupBytes ($memory * 1MB) -VHDPath $disk -Path $WorkDirectory | Out-Null
        Add-VMDvdDrive -VMName $name
        Set-VM -Name $name -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
        Set-VMFirmware -VMName $name -BootOrder (Get-VMHardDiskDrive -VMName $name), (Get-VMDvdDrive -VMName $name) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
        Start-TestMachine $name $memory
        $guest = Wait-Guest 25
        Show-Screen 'demarrage'
        Confirm-That 'Windows démarre avec Secure Boot' { [bool]$guest } "$guest"
        if (-not $guest) { throw 'La machine ne répond pas.' }

        $session = New-PSSession -VMName $name -Credential $credential
        try { Copy-Item -LiteralPath $Program -Destination 'C:\ntlike.exe' -ToSession $session } finally { Remove-PSSession $session }
        $state = Invoke-Command -VMName $name -Credential $credential -ScriptBlock $readState
        $audit = ConvertFrom-Json -InputObject (Invoke-GuestProgram @('secureboot', 'host', '--json')).Text
        Confirm-State 'Machine' $audit $state

        Write-Section 'Certificats de 2023'
        $before = Test-IsoStart $isos['pca2011'] 'iso-2011-avant'
        Confirm-Equal 'L''ISO de 2011 démarre avant la révocation' $true $before
        for ($pass = 1; $pass -le 4; $pass++) {
            $done = Invoke-GuestProgram @('secureboot', 'prepare', 'deploy', '--yes')
            Confirm-That "Passage $pass : code 0 ou 11" { $done.Code -in 0, 11 } "code $($done.Code)"
            $audit = ConvertFrom-Json -InputObject (Invoke-GuestProgram @('secureboot', 'host', '--json')).Text
            if ("$($audit.status)" -eq 'Updated') { break }
            Restart-Guest
        }
        $state = Invoke-Command -VMName $name -Credential $credential -ScriptBlock $readState
        Confirm-State 'Machine à jour' $audit $state
        $ready = "$($audit.status)" -eq 'Updated' -and "$($audit.bootManager)" -like "*$new*" -and $state.Db.Contains($new)
        $events = @($audit.events | ForEach-Object id) -join ', '
        Confirm-That 'Certificat et gestionnaire de démarrage de 2023 en place' { $ready } "avancement « $($audit.status) », gestionnaire « $($audit.bootManager) », événements $events"
        if ($state.Db.Contains($new)) { Confirm-Equal 'L''ISO de 2023 démarre' $true (Test-IsoStart $isos['uefica2023'] 'iso-2023') }

        if ($Revoke) {
            Write-Section 'Révocation de 2011'
            $done = Invoke-GuestProgram @('secureboot', 'prepare', 'revoke', '--yes')
            if (-not $ready) { Confirm-That 'Révocation refusée sans les certificats de 2023' { $done.Code -ne 0 } "code $($done.Code)" }
            else {
                Restart-Guest
                $null = Invoke-GuestProgram @('secureboot', 'prepare', 'revoke', '--yes')
                Restart-Guest
                $audit = ConvertFrom-Json -InputObject (Invoke-GuestProgram @('secureboot', 'host', '--json')).Text
                $state = Invoke-Command -VMName $name -Credential $credential -ScriptBlock $readState
                Confirm-State 'Machine révoquée' $audit $state
                Confirm-That '2011 révoqué' { $state.Dbx.Contains($old) }
                Confirm-Equal 'L''ISO de 2011 est refusée' $false (Test-IsoStart $isos['pca2011'] 'iso-2011-apres')
                Confirm-Equal 'L''ISO de 2023 démarre encore' $true (Test-IsoStart $isos['uefica2023'] 'iso-2023-apres')
            }
        }
    }
}
catch { Add-Check 'Essai de Secure Boot' 'ECHEC' "$($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber))" }
finally {
    if ($Machine -and -not $KeepMachine) {
        Remove-Machine
        Remove-Item -LiteralPath (Join-Path $WorkDirectory 'machine.vhdx') -Force -ErrorAction SilentlyContinue
    }
    if (Get-WindowsImage -Mounted | Where-Object Path -eq $mount) { Dismount-WindowsImage -Path $mount -Discard | Out-Null }
}
$failures += Save-Checks $ReportDirectory 'secureboot'
exit [Math]::Min(1, $failures)
