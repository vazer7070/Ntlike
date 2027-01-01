#requires -Version 5.1
#requires -RunAsAdministrator
# @@HEADER@@
# iPXE à la place des premiers programmes de WDS, à lancer sur le serveur WDS. Relançable ; -Remove remet ce qui était là.
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Dossier des programmes iPXE ; « ipxe » à côté de ce script par défaut.
    [string]$BootFiles,
    # Script lu par iPXE ; « autoexec.ipxe » à côté de ce script par défaut.
    [string]$Script,
    # Publie par IIS les images de démarrage de WDS, et WebFolder à l'adresse WebUrl.
    [switch]$Iis = @@IIS@@,
    [string]$WebUrl = @@WEBURL@@,
    [string]$WebFolder,
    [switch]$Remove,
    # Pour la tâche planifiée : suit les images de WDS, et remet iPXE quand WDS a remis ses programmes.
    [switch]$Refresh
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Pas dans param() : lancé par « powershell.exe -File », Windows PowerShell 5.1 y laisse $PSScriptRoot vide.
if ($BootFiles -eq '') { $BootFiles = Join-Path $PSScriptRoot 'ipxe' }
if ($Script -eq '') { $Script = Join-Path $PSScriptRoot 'autoexec.ipxe' }
if ($WebFolder -eq '') { $WebFolder = @@WEBFOLDER@@ }

# Programme de chaque type de poste, place que WDS annonce toujours en premier à ce poste, et fichiers que ce programme lit ensuite.
$programs = @(
@@PROGRAMS@@
)

# Entrée « Windows » du menu.
$windows = @@WINDOWS@@

# Par architecture des images de WDS : nom que lui donne iPXE, et programme qui démarre ces images en UEFI.
$wimboots = @{
    x86 = @{ Build = 'i386'; File = 'wimboot.i386' }
    x64 = @{ Build = 'x86_64'; File = 'wimboot' }
    arm64 = @{ Build = 'arm64'; File = 'wimboot.arm64' }
}

$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$tftpKey = $providers + '\WDSTFTP'
$serverKey = $providers + '\WDSPXE\Providers\BINLSVC'
$filters = @('boot\*', '\boot\*', 'boot/*', '/boot/*')
$mimeTypes = @('.', '.ipxe', '.squashfs', '.img', '.iso', '.efi', '.gz', '.xz', '.zst', '.lz4', '.deb', '.cfg', '.lz', '.bin', '.wim', '.sdi')
$systemFolder = Join-Path $env:SystemRoot 'System32'
$iisLibrary = Join-Path $systemFolder 'inetsrv\Microsoft.Web.Administration.dll'

# SYSTEM relance ce script et relit son état : seuls les administrateurs écrivent dans ce dossier.
$dataFolder = Join-Path $(if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }) 'NTLike\WDS'
$stateFile = Join-Path $dataFolder 'state.json'
$backupFolder = Join-Path $dataFolder 'backup'
$ownScript = Join-Path $dataFolder 'Set-NtlikeWdsBoot.ps1'
$taskName = 'NTLike-WDS'
$firstFolder = Join-Path $env:ProgramData 'NTLike'
$firstState = Join-Path $firstFolder 'wds-boot.json'

$script:changed = $false
$script:stopped = $false
$script:failed = $false
$script:notes = @()
$content = @{}
$wanted = New-Object 'System.Collections.Generic.List[string]'

function Write-NtlikeWarning {
    param([string]$Text)
    if ($script:notes -notcontains $Text) {
        $script:notes += $Text
        Write-Warning $Text
    }
}

function Invoke-NtlikeTool {
    param([string]$Tool, [string[]]$Arguments)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& $Tool @Arguments 2>&1 | ForEach-Object { [string]$_ })
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($code -ne 0) {
        throw ($Tool + ' ' + ($Arguments -join ' ') + ' : code ' + $code + ', ' + (@($output | Where-Object { $_ -match '\w' }) -join ' '))
    }

    return $output
}

# --- État ---

function Read-NtlikeState {
    $state = @{ Files = @(); Folders = @(); Images = @(); Filter = $null; Iis = $null }
    if (Test-Path -LiteralPath $stateFile) {
        $saved = [System.IO.File]::ReadAllText($stateFile) | ConvertFrom-Json
        foreach ($name in 'Files', 'Folders', 'Images') {
            $state[$name] = @($saved.$name | Where-Object { $null -ne $_ })
        }

        $state.Filter = $saved.Filter
        $state.Iis = $saved.Iis
    }

    return $state
}

function Save-NtlikeState {
    if (-not (Test-Path -LiteralPath $dataFolder)) {
        $null = New-Item -ItemType Directory -Path $dataFolder -Force
    }

    # Écrit à côté puis échangé d'un coup : une coupure ne laisse jamais un état absent ou incomplet.
    [System.IO.File]::WriteAllText($stateFile + '.new', (ConvertTo-Json -InputObject $state -Depth 6))
    if (Test-Path -LiteralPath $stateFile) {
        [System.IO.File]::Replace($stateFile + '.new', $stateFile, [NullString]::Value)
    }
    else {
        Move-Item -LiteralPath ($stateFile + '.new') -Destination $stateFile
    }
}

function Get-NtlikeValue {
    param([string]$Key, [string]$Name)
    if (-not (Test-Path -LiteralPath $Key)) {
        return $null
    }

    $item = Get-ItemProperty -LiteralPath $Key
    if ($null -eq $item -or $null -eq $item.PSObject.Properties[$Name]) {
        return $null
    }

    return , $item.PSObject.Properties[$Name].Value
}

# --- Fichiers de RemoteInstall ---

function Get-NtlikeHash {
    param([byte[]]$Bytes)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [System.BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '')
    }
    finally {
        $sha.Dispose()
    }
}

function Get-NtlikeFileHash {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    return Get-NtlikeHash -Bytes ([System.IO.File]::ReadAllBytes($Path))
}

function Invoke-NtlikeFile {
    # WDS tient ouvert le fichier qu'un poste est en train de lire.
    param([scriptblock]$Action)
    foreach ($attempt in 1..20) {
        try {
            & $Action
            return
        }
        catch [System.IO.IOException], [System.UnauthorizedAccessException] {
            if ($attempt -eq 20) {
                throw
            }

            if ($attempt -eq 5 -and -not $Refresh -and $null -ne $wdsService -and $wdsService.Status -eq 'Running') {
                Stop-Service -Name 'WDSServer' -Force
                $script:stopped = $true
            }

            Start-Sleep -Milliseconds 500
        }
    }
}

function Add-NtlikeFolder {
    param([string]$Path)
    if ($Path -eq '' -or (Test-Path -LiteralPath $Path)) {
        return
    }

    Add-NtlikeFolder -Path (Split-Path -Path $Path -Parent)
    $state.Folders = @($state.Folders) + $Path
    Save-NtlikeState
    $null = New-Item -ItemType Directory -Path $Path
}

function Get-NtlikeEntry {
    param([string]$Path)
    return @($state.Files | Where-Object { $_.Path -eq $Path }) | Select-Object -First 1
}

function Get-NtlikeBackup {
    # Copie de ce qui portait ce nom avant ce script ; rien si elle n'existe pas ou plus.
    param($Entry)
    $path = $(if ($null -ne $Entry -and $null -ne $Entry.Backup) { Join-Path $backupFolder $Entry.Backup })
    return $(if ($null -ne $path -and (Test-Path -LiteralPath $path)) { $path })
}

function Get-NtlikeOriginal {
    # Programme que Windows Server garde pour WDS, à la même place sous RemInst.
    param([string]$Path)
    if ($null -eq $root -or -not $Path.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $null
    }

    $original = Join-Path (Join-Path $systemFolder 'RemInst') $Path.Substring($root.Length).Trim('\', '/')
    return $(if (Test-Path -LiteralPath $original) { $original })
}

function Test-NtlikeWindowsProgram {
    # Programme de Windows, que WDS remet avec une image ou une mise à jour.
    param([string]$Path)
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $original = Get-NtlikeOriginal -Path $Path
    return ($null -ne $original -and (Get-NtlikeFileHash -Path $original) -eq (Get-NtlikeHash -Bytes $bytes)) -or
        [System.Text.Encoding]::Unicode.GetString($bytes) -match 'CompanyName\0+Microsoft' -or [System.Text.Encoding]::ASCII.GetString($bytes) -match 'WDSNBP'
}

function Set-NtlikeFile {
    # Ce qui porte déjà ce nom est gardé pour -Remove, sauf si ce script l'a écrit.
    param([string]$Path, [byte[]]$Bytes)
    $wanted.Add($Path)
    $hash = Get-NtlikeHash -Bytes $Bytes
    $there = Get-NtlikeFileHash -Path $Path
    $entry = Get-NtlikeEntry -Path $Path
    if ($null -ne $entry -and $there -eq $hash -and $entry.Hash -eq $hash) {
        return
    }

    $foreign = $null -ne $there -and ($null -eq $entry -or ($there -ne $hash -and $there -ne $entry.Hash))
    $backup = Get-NtlikeBackup -Entry $entry
    $original = $foreign -and ($null -eq $entry -or ($null -ne $backup -and (Get-NtlikeFileHash -Path $backup) -eq $there) -or (Test-NtlikeWindowsProgram -Path $Path))
    if ($foreign -and -not $original) {
        # Changé depuis par un administrateur : la tâche planifiée le laisse, un nouveau lancement en garde une copie.
        if ($Refresh) {
            Write-NtlikeWarning ('Changé depuis, gardé : ' + $Path)
            return
        }

        Copy-Item -LiteralPath $Path -Destination ($Path + '.old') -Force
        Write-NtlikeWarning ('Changé depuis, remplacé : ' + $Path + ' ; copie : ' + $Path + '.old')
    }

    if ($null -eq $entry) {
        $entry = [pscustomobject]@{ Path = $Path; Backup = $null; Hash = $null }
        $state.Files = @($state.Files) + $entry
    }

    if ($original) {
        $name = $Path.Substring($root.Length).Trim('\', '/') -replace '[\\/]', '_'
        if (-not (Test-Path -LiteralPath $backupFolder)) {
            $null = New-Item -ItemType Directory -Path $backupFolder -Force
        }

        Copy-Item -LiteralPath $Path -Destination (Join-Path $backupFolder $name) -Force
        $entry.Backup = $name
    }

    $entry.Hash = $hash
    Save-NtlikeState
    if ($there -ne $hash) {
        Add-NtlikeFolder -Path (Split-Path -Path $Path -Parent)
        [System.IO.File]::WriteAllBytes($Path + '.new', $Bytes)
        Invoke-NtlikeFile { Move-Item -LiteralPath ($Path + '.new') -Destination $Path -Force }
        if ($Path -match '\.(com|efi)$') {
            $script:changed = $true
        }
    }
}

function Restore-NtlikeFile {
    # Ce qu'un autre a mis à cette place depuis reste là.
    param($Entry)
    $there = Get-NtlikeFileHash -Path $Entry.Path
    $previous = Get-NtlikeBackup -Entry $Entry
    if (($null -eq $there -or $there -eq $Entry.Hash) -and (Test-Path -LiteralPath (Split-Path -Path $Entry.Path -Parent))) {
        $images = Join-Path (Split-Path -Path $Entry.Path -Parent) 'Images'
        if ($null -eq $previous -and ($null -ne $Entry.Backup -or @(Get-ChildItem -LiteralPath $images -Filter '*.wim' -ErrorAction SilentlyContinue).Count -gt 0)) {
            # Copie perdue, ou image de démarrage ajoutée depuis, qui a besoin du programme de Windows.
            $previous = Get-NtlikeOriginal -Path $Entry.Path
        }

        if ($null -ne $previous) {
            Copy-Item -LiteralPath $previous -Destination ($Entry.Path + '.new') -Force
            Invoke-NtlikeFile { Move-Item -LiteralPath ($Entry.Path + '.new') -Destination $Entry.Path -Force }
        }
        elseif ($null -ne $there) {
            Invoke-NtlikeFile { Remove-Item -LiteralPath $Entry.Path -Force }
        }

        $script:changed = $true
    }
    elseif ($null -ne $there -and ($null -eq $previous -or (Get-NtlikeFileHash -Path $previous) -ne $there)) {
        $note = 'Changé depuis, gardé : ' + $Entry.Path
        if ($null -ne $previous -and $null -eq (Get-NtlikeOriginal -Path $Entry.Path)) {
            Copy-Item -LiteralPath $previous -Destination ($Entry.Path + '.old') -Force
            $note += ' ; celui d''avant : ' + $Entry.Path + '.old'
        }

        Write-NtlikeWarning $note
    }

    foreach ($rest in @(($Entry.Path + '.new'); Get-NtlikeBackup -Entry $Entry)) {
        if (Test-Path -LiteralPath $rest) {
            Remove-Item -LiteralPath $rest -Force
        }
    }

    $state.Files = @($state.Files | Where-Object { $_.Path -ne $Entry.Path })
    Save-NtlikeState
}

function Remove-NtlikeEmptyFolder {
    foreach ($folder in @($state.Folders | Sort-Object -Property Length -Descending)) {
        if ((Test-Path -LiteralPath $folder) -and @(Get-ChildItem -LiteralPath $folder -Force).Count -gt 0) {
            continue
        }

        if (Test-Path -LiteralPath $folder) {
            Remove-Item -LiteralPath $folder -Force
        }

        $state.Folders = @($state.Folders | Where-Object { $_ -ne $folder })
        Save-NtlikeState
    }
}

# --- Retour à Windows ---

function Get-NtlikeImageInfo {
    # Ce qui manque à une image pour wimboot, et si elle ouvre l'installation de Windows, qui cherche alors WDS dans la réponse PXE.
    param([System.IO.FileInfo]$File)
    $stamp = [string]$File.Length + '-' + $File.LastWriteTimeUtc.Ticks
    $known = @($state.Images | Where-Object { $_.Path -eq $File.FullName -and $_.Stamp -eq $stamp }) | Select-Object -First 1
    if ($null -ne $known) {
        return $known
    }

    $info = [pscustomobject]@{ Path = $File.FullName; Stamp = $stamp; Setup = $false; Missing = @() }
    try {
        $header = New-Object byte[] 124
        $stream = New-Object System.IO.FileStream($File.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try { $null = $stream.Read($header, 0, $header.Length) }
        finally { $stream.Dispose() }

        # Image de démarrage que nomme l'en-tête du fichier .wim.
        $index = [Math]::Max(1, [System.BitConverter]::ToInt32($header, 120))
        $names = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($line in Invoke-NtlikeTool -Tool 'dism.exe' -Arguments '/English', '/List-Image', ('/ImageFile:' + $File.FullName), ('/Index:' + $index)) {
            $null = $names.Add($line.Trim())
        }

        $info.Setup = $names.Contains('\sources\setup.exe') -and -not $names.Contains('\Windows\System32\winpeshl.ini')
        $info.Missing = @(
            if (-not $names.Contains('\Windows\Boot\DVD\EFI\BCD')) { 'BCD' }
            if (-not $names.Contains('\Windows\Boot\DVD\EFI\boot.sdi') -and -not $names.Contains('\sms\boot\boot.sdi')) { 'boot.sdi' }
            if (-not $names.Contains('\Windows\Boot\EFI\bootmgfw.efi')) { 'bootmgfw.efi' })
    }
    catch {
        Write-NtlikeWarning ('Contenu non lu : ' + $File.FullName + ' : ' + $_)
        return $info
    }

    $state.Images = @($state.Images | Where-Object { $_.Path -ne $File.FullName }) + $info
    Save-NtlikeState
    return $info
}

function Get-NtlikePlainText {
    # Le menu d'iPXE ne montre que l'ASCII ; « | », « & » et « $ » y ont un sens.
    param([string]$Text)
    $plain = -join @($Text.Normalize([System.Text.NormalizationForm]::FormD).ToCharArray() | Where-Object { [int]$_ -ge 32 -and [int]$_ -le 126 })
    return ($plain -replace '[|&$]', ' ' -replace '\s+', ' ').Trim()
}

function Get-NtlikeImage {
    # Images de démarrage activées : celle par défaut de WDS, puis son ordre.
    param([string]$Architecture)
    $files = @(Get-ChildItem -LiteralPath (Join-Path $root ('Boot\' + $Architecture + '\Images')) -Filter '*.wim' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -eq '.wim' } | Sort-Object -Property Name)
    if ($files.Count -eq 0) {
        return
    }

    $listed = $null
    try {
        $listed = @(Get-WdsBootImage -Architecture $Architecture -ErrorAction Stop)
    }
    catch {
        Write-Verbose ([string]$_)
    }

    $found = @(foreach ($file in $files) {
        $image = $null
        if ($null -ne $listed) {
            $image = @($listed | Where-Object { $_.FileName -eq $file.Name }) | Select-Object -First 1
            if ($null -eq $image -or ($null -ne $image.PSObject.Properties['Enabled'] -and -not $image.Enabled)) {
                continue
            }
        }

        $name = ''
        $order = 0
        if ($null -ne $image) {
            $property = @('ImageName', 'Name' | Where-Object { $null -ne $image.PSObject.Properties[$_] -and [string]$image.$_ -ne '' }) | Select-Object -First 1
            $name = $(if ($null -ne $property) { [string]$image.$property } else { '' })
            $order = $(if ($null -ne $image.PSObject.Properties['DisplayOrder']) { [long]$image.DisplayOrder } else { 0 })
        }

        $shown = @($name, [System.IO.Path]::GetFileNameWithoutExtension($file.Name), 'Windows' | ForEach-Object { Get-NtlikePlainText -Text $_ } | Where-Object { $_ -ne '' }) | Select-Object -First 1
        [pscustomobject]@{ File = $file; Name = $shown; Order = $order }
    })

    $default = @(($Architecture + 'uefi'), $Architecture | ForEach-Object { Get-NtlikeValue -Key ($serverKey + '\BootImages\' + $_) -Name 'BootImagePath' } | Where-Object { [string]$_ -ne '' }) | Select-Object -First 1
    $default = "$default".Replace('/', '\').TrimStart('\')
    return $found | Sort-Object -Property { 'Boot\' + $Architecture + '\Images\' + $_.File.Name -ne $default }, Order, Name
}

function Get-NtlikeWindowsScript {
    # Menu des images de WDS pour les postes UEFI : leur programme d'origine, lancé par iPXE, n'irait pas au bout.
    param([string[]]$Architectures)
    $own = 'tftp://${ntl-wds}/Boot/NTLike/'
    $web = @(if ($null -ne $state.Iis) { $state.Iis.Folders | Where-Object { $_.Folder -eq (Join-Path $root 'Boot') } }) | Select-Object -First 1
    $webUrl = $(if ($null -ne $web) { $web.Url -replace '^http://localhost(?=[:/])', 'http://$${ntl-wds}' })
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $lines.Add('#!ipxe')
    $lines.Add('imgfree')
    foreach ($architecture in $Architectures) {
        $lines.Add('iseq ${buildarch} ' + $wimboots[$architecture].Build + ' && goto ' + $architecture + ' ||')
    }

    $lines.Add('goto none')
    foreach ($architecture in $Architectures) {
        $images = @(Get-NtlikeImage -Architecture $architecture | Where-Object {
                # Un serveur TFTP de Windows ne lit pas un nom accentué écrit en UTF-8 ; IIS, si.
                if ($null -eq $webUrl -and $_.File.Name -match '[^\x20-\x7E]') {
                    Write-NtlikeWarning ('Image ignorée sans IIS, nom accentué : ' + $_.File.FullName)
                    return $false
                }

                return $true
            })
        $lines.Add(':' + $architecture)
        if ($images.Count -eq 0) {
            $lines.Add('goto none')
            continue
        }

        if ($images.Count -gt 1) {
            $lines.Add('menu Windows (WDS)')
            for ($i = 0; $i -lt $images.Count; $i++) {
                $lines.Add('item ' + $architecture + '-' + $i + ' ' + $images[$i].Name)
            }

            $lines.Add('choose --default ' + $architecture + '-0 --timeout 30000 ntl-image || exit')
            $lines.Add('goto ${ntl-image}')
        }

        for ($i = 0; $i -lt $images.Count; $i++) {
            $file = $images[$i].File
            $info = Get-NtlikeImageInfo -File $file
            $path = $architecture + '/Images/' + [System.Uri]::EscapeDataString($file.Name)
            $lines.Add(':' + $architecture + '-' + $i)
            $lines.Add('kernel --name wimboot ' + $own + $wimboots[$architecture].File + ' || goto failed')
            foreach ($name in $info.Missing) {
                $address = $(if ($name -eq 'bootmgfw.efi') { 'tftp://${ntl-wds}/Boot/' + $architecture + '/' + $name } else { $own + $name })
                $source = $(if ($name -eq 'bootmgfw.efi') { Join-Path $root ('Boot\' + $architecture + '\' + $name) } else { Join-Path $env:SystemRoot ('Boot\DVD\PCAT\' + $name) })
                if (-not (Test-Path -LiteralPath $source)) {
                    Write-NtlikeWarning ($name + ' manque à ' + $file.FullName + ' et à ce serveur.')
                    continue
                }

                if ($name -ne 'bootmgfw.efi') {
                    Set-NtlikeFile -Path (Join-Path $root ('Boot\NTLike\' + $name)) -Bytes ([System.IO.File]::ReadAllBytes($source))
                }

                $lines.Add('initrd --name ' + $name + ' ' + $address + ' ' + $name + ' || goto failed')
            }

            if ($info.Setup) {
                $lines.Add('initrd --name winpeshl.ini ' + $own + 'winpeshl-${ntl-wds}.ini winpeshl.ini || goto failed')
            }

            $tftp = 'initrd --name boot.wim tftp://${ntl-wds}/Boot/' + $path + ' boot.wim || goto failed'
            $lines.Add($(if ($null -ne $webUrl) { 'initrd --name boot.wim ' + $webUrl + '/' + $path + ' boot.wim || ' + $tftp } else { $tftp }))
            $lines.Add('boot || goto failed')
        }
    }

    foreach ($line in ':none', 'echo Aucune image de demarrage dans WDS', 'prompt --timeout 10000 ||', 'exit', ':failed', 'imgfree', 'exit 1') {
        $lines.Add($line)
    }

    return ($lines -join "`n") + "`n"
}

function Set-NtlikeWindows {
    $folder = Join-Path $root 'Boot\NTLike'
    if (@($programs | Where-Object { $_.Place -like '*.com' }).Count -gt 0) {
        # Ce programme d'origine redemande à WDS la suite, qu'iPXE ne remplace pas.
        $place = Join-Path $root 'Boot\x86\wdsnbp.com'
        $original = Get-NtlikeOriginal -Path $place
        $entry = Get-NtlikeEntry -Path $place
        if ($null -eq $original -and $null -ne $entry -and $null -ne $entry.Backup) {
            $original = Join-Path $backupFolder $entry.Backup
        }

        if ($null -ne $original) {
            Set-NtlikeFile -Path (Join-Path $folder 'wds\x86\wdsnbp.com') -Bytes ([System.IO.File]::ReadAllBytes($original))
        }
        else {
            Write-NtlikeWarning 'wdsnbp.com d''origine introuvable : en BIOS, le menu ne rendra pas le poste à WDS.'
        }
    }

    $architectures = @($programs | Where-Object { $_.Place -like '*.efi' } | ForEach-Object { $_.Architecture })
    $ready = @($architectures | Where-Object { $content.ContainsKey($wimboots[$_].File) })
    foreach ($architecture in @($architectures | Where-Object { $ready -notcontains $_ })) {
        Write-NtlikeWarning ($wimboots[$architecture].File + ' absent de ' + $BootFiles + ' : en UEFI ' + $architecture + ', le menu ne démarrera pas les images de WDS.')
    }

    if ($architectures.Count -eq 0) {
        return
    }

    foreach ($architecture in $ready) {
        Set-NtlikeFile -Path (Join-Path $folder $wimboots[$architecture].File) -Bytes $content[$wimboots[$architecture].File]
    }

    # Le poste nomme le serveur par l'adresse qui lui a répondu.
    foreach ($address in @([System.Net.Dns]::GetHostAddresses([System.Net.Dns]::GetHostName()) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | Sort-Object -Property { $_.ToString() } -Unique)) {
        $text = "[LaunchApps]`r`n%SYSTEMDRIVE%\sources\setup.exe, `"/wds /wdsdiscover /wdsserver:" + $address + "`"`r`n"
        Set-NtlikeFile -Path (Join-Path $folder ('winpeshl-' + $address + '.ini')) -Bytes ([System.Text.Encoding]::ASCII.GetBytes($text))
    }

    # Refait tant qu'une image change pendant la lecture : la tâche ignore un événement reçu pendant qu'elle tourne.
    $text = Get-NtlikeWindowsScript -Architectures $ready
    do {
        $written = $text
        Set-NtlikeFile -Path (Join-Path $folder 'windows.ipxe') -Bytes ([System.Text.Encoding]::ASCII.GetBytes($written))
        $text = Get-NtlikeWindowsScript -Architectures $ready
    } while ($Refresh -and $text -cne $written)
}

# --- Tâche planifiée ---

function Set-NtlikeTask {
    # BINLSVC 1305 : WDS a refait les données de démarrage, à son lancement ou pour une image ajoutée.
    $query = '<QueryList><Query Id="0" Path="Application"><Select Path="Application">*[System[Provider[@Name=''BINLSVC''] and EventID=1305]]</Select></Query></QueryList>'
    $command = Join-Path $systemFolder 'WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $ownScript + '" -Refresh'
    $xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$([System.Security.SecurityElement]::Escape($query))</Subscription>
      <Delay>PT15S</Delay>
    </EventTrigger>
    <TimeTrigger>
      <Repetition>
        <Interval>PT1H</Interval>
      </Repetition>
      <StartBoundary>2027-01-01T00:20:00</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>$([System.Security.SecurityElement]::Escape($command))</Command>
      <Arguments>$([System.Security.SecurityElement]::Escape($arguments))</Arguments>
    </Exec>
  </Actions>
</Task>
"@
    $file = Join-Path $dataFolder 'task.xml'
    [System.IO.File]::WriteAllText($file, $xml, [System.Text.Encoding]::Unicode)
    try {
        $null = Invoke-NtlikeTool -Tool 'schtasks.exe' -Arguments '/Create', '/TN', $taskName, '/XML', $file, '/F'
    }
    catch {
        Write-NtlikeWarning ('Images ajoutées plus tard à WDS non suivies : ' + $_)
    }
}

# --- Fichiers lisibles par TFTP ---

function Set-NtlikeFilter {
    $current = Get-NtlikeValue -Key $tftpKey -Name 'ReadFilter'
    $list = @($current | Where-Object { -not [string]::IsNullOrEmpty($_) })
    if ($null -eq $current) {
        $list = @('\boot\*', '\tmp\*', 'boot\*', 'tmp\*')
    }

    # Les fichiers de la racine, demandés sous trois formes selon le programme.
    $names = @($wanted | Where-Object { (Split-Path -Path $_ -Parent) -eq $root.TrimEnd('\', '/') } | ForEach-Object { Split-Path -Path $_ -Leaf })
    $missing = @($filters + @($names | ForEach-Object { $_; ('\' + $_); ('/' + $_) }) | Where-Object { $list -notcontains $_ } | Select-Object -Unique)
    if ($missing.Count -eq 0) {
        return
    }

    if ($null -eq $state.Filter) {
        $state.Filter = [pscustomobject]@{ Existed = ($null -ne $current); Added = @() }
    }

    $state.Filter.Added = @($state.Filter.Added) + $missing
    Save-NtlikeState
    $null = New-ItemProperty -LiteralPath $tftpKey -Name 'ReadFilter' -Value ([string[]]($list + $missing)) -PropertyType MultiString -Force
    $script:changed = $true
}

function Restore-NtlikeFilter {
    if (Test-Path -LiteralPath $tftpKey) {
        if (-not $state.Filter.Existed) {
            Remove-ItemProperty -LiteralPath $tftpKey -Name 'ReadFilter' -ErrorAction SilentlyContinue
        }
        else {
            $added = @($state.Filter.Added)
            $current = Get-NtlikeValue -Key $tftpKey -Name 'ReadFilter'
            $kept = @($current | Where-Object { $added -notcontains $_ })
            $null = New-ItemProperty -LiteralPath $tftpKey -Name 'ReadFilter' -Value ([string[]]$kept) -PropertyType MultiString -Force
        }

        $script:changed = $true
    }

    $state.Filter = $null
    Save-NtlikeState
}

# --- IIS ---

function Get-NtlikeIis {
    Add-Type -Path $iisLibrary
    return New-Object -TypeName 'Microsoft.Web.Administration.ServerManager'
}

function Test-NtlikeRead {
    # Vrai si ce compte a déjà un droit propre à ce dossier.
    param([string]$Path, [string]$Sid)
    $rules = (Get-Acl -LiteralPath $Path).GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier])
    return @($rules | Where-Object { $_.IdentityReference.Value -eq $Sid }).Count -gt 0
}

function Install-NtlikeIis {
    if ($null -eq $state.Iis) {
        $state.Iis = [pscustomobject]@{ Features = @(); HadInetpub = $true; Services = @(); Folders = @() }
    }

    $web = $state.Iis
    foreach ($needed in @('Web-Static-Content', 'Web-Filtering'), @('Web-Scripting-Tools')) {
        # Les outils de script ne servent que si IIS est là sans sa bibliothèque de configuration.
        $absent = $(if ($needed.Count -eq 1) { -not (Test-Path -LiteralPath $iisLibrary) } else { @(Get-WindowsFeature -Name $needed | Where-Object { -not $_.Installed }).Count -gt 0 })
        if (-not $absent) {
            continue
        }

        $before = @(Get-WindowsFeature | Where-Object { $_.Installed } | ForEach-Object { $_.Name })
        if (@($web.Features).Count -eq 0) {
            $web.HadInetpub = [bool](Test-Path -LiteralPath (Join-Path $env:SystemDrive 'inetpub'))
        }

        Write-Host 'Installation d''IIS…'
        $result = Install-WindowsFeature -Name $needed
        $web.Features = @($web.Features) + @(Get-WindowsFeature | Where-Object { $_.Installed -and $before -notcontains $_.Name } | ForEach-Object { $_.Name })
        Save-NtlikeState
        if (-not $result.Success) {
            throw 'IIS ne s''est pas installé.'
        }
    }

    foreach ($service in 'WAS', 'W3SVC') {
        if ((Get-Service -Name $service).Status -ne 'Running') {
            $web.Services = @($web.Services) + $service
            Save-NtlikeState
            Start-Service -Name $service
        }
    }
}

function Publish-NtlikeFolder {
    param([string]$Url, [string]$Folder)
    $web = @($state.Iis.Folders | Where-Object { $_.Url -eq $Url }) | Select-Object -First 1
    if ($null -eq $web) {
        $web = [pscustomobject]@{ Url = $Url; Folder = $Folder; Site = $null; NewSite = $false; Root = $null; WasStopped = $false; Path = $null; Location = $null; Grants = @(); Firewall = $null }
        $state.Iis.Folders = @($state.Iis.Folders) + $web
    }

    $uri = [System.Uri]$Url
    $path = [System.Uri]::UnescapeDataString($uri.AbsolutePath).TrimEnd('/')
    $manager = Get-NtlikeIis
    $site = $null
    foreach ($candidate in $manager.Sites) {
        foreach ($binding in $candidate.Bindings) {
            if ($null -eq $site -and $binding.Protocol -eq $uri.Scheme -and $null -ne $binding.EndPoint -and $binding.EndPoint.Port -eq $uri.Port -and ($binding.Host -eq '' -or $binding.Host -eq $uri.Host)) {
                $site = $candidate
            }
        }
    }

    if ($null -eq $site) {
        if ($uri.Scheme -ne 'http') {
            throw ('Aucun site IIS n''écoute en https sur le port ' + $uri.Port + ' : créez-le avec son certificat.')
        }

        if ($path -ne '') {
            $web.Root = Join-Path $dataFolder 'web'
            $null = New-Item -ItemType Directory -Path $web.Root -Force
        }

        $site = $manager.Sites.Add('NTLike', 'http', ('*:' + $uri.Port + ':'), $(if ($path -eq '') { $Folder } else { $web.Root }))
        $web.NewSite = $true
    }

    $web.Site = $site.Name
    $location = $site.Name + $path
    $directories = $site.Applications['/'].VirtualDirectories
    if ($path -ne '') {
        $there = $directories[$path]
        if ($null -eq $there) {
            $web.Path = $path
            Save-NtlikeState
            $null = $directories.Add($path, $Folder)
        }
        elseif ($web.Path -ne $path -and [System.Environment]::ExpandEnvironmentVariables($there.PhysicalPath) -ne $Folder) {
            throw ('IIS publie déjà ' + $path + ' depuis ' + $there.PhysicalPath)
        }
    }
    elseif (-not $web.NewSite) {
        throw ('Le site ' + $site.Name + ' occupe déjà la racine : donnez un dossier dans l''adresse.')
    }

    if ($web.Path -eq $path -or $web.NewSite) {
        # Extensions qu'IIS refuse de servir, dont l'absence d'extension du noyau et de wimboot.
        $configuration = $manager.GetApplicationHostConfiguration()
        $types = $configuration.GetSection('system.webServer/staticContent', $location).GetCollection()
        $known = @(foreach ($type in $types) { [string]$type.GetAttributeValue('fileExtension') })
        $present = @(if ($Folder -ne (Join-Path $root 'Boot')) { Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | ForEach-Object { $_.Extension } | Where-Object { $_ -ne '' } | Sort-Object -Unique })
        foreach ($extension in @($mimeTypes + $present | ForEach-Object { $_.ToLowerInvariant() } | Select-Object -Unique)) {
            if ($known -notcontains $extension) {
                $type = $types.CreateElement('mimeMap')
                $type.SetAttributeValue('fileExtension', $extension)
                $type.SetAttributeValue('mimeType', 'application/octet-stream')
                $null = $types.Add($type)
            }
        }

        # « + » figure dans des noms de paquets ; « bin » et « .config », qu'IIS refuse aussi, dans des dossiers d'images.
        $filtering = $configuration.GetSection('system.webServer/security/requestFiltering', $location)
        $filtering.SetAttributeValue('allowDoubleEscaping', $true)
        foreach ($refused in 'hiddenSegments', 'fileExtensions') {
            $list = $filtering.GetCollection($refused)
            if ($list.Count -gt 0) {
                $list.Clear()
            }
        }

        $web.Location = $location
    }

    Save-NtlikeState
    $manager.CommitChanges()

    foreach ($sid in 'S-1-5-17', 'S-1-5-32-568') {
        if (-not (Test-NtlikeRead -Path $Folder -Sid $sid)) {
            $web.Grants = @($web.Grants) + $sid
            Save-NtlikeState
            $null = & icacls.exe $Folder '/grant' ('*' + $sid + ':(OI)(CI)RX')
            if ($LASTEXITCODE -ne 0) {
                Write-NtlikeWarning ('Lecture de ' + $Folder + ' non accordée au compte d''IIS : code ' + $LASTEXITCODE)
            }
        }
    }

    if ($web.NewSite -and @(80, 443) -notcontains $uri.Port -and $null -eq $web.Firewall) {
        $web.Firewall = 'NTLike-Web-' + $uri.Port
        Save-NtlikeState
        $null = New-NetFirewallRule -Name $web.Firewall -DisplayName ('NTLike (HTTP ' + $uri.Port + ')') -Direction Inbound -Protocol TCP -LocalPort $uri.Port -Action Allow
    }

    # Un site ajouté met un instant à paraître dans le service.
    foreach ($attempt in 1..20) {
        $started = (Get-NtlikeIis).Sites[$web.Site]
        try {
            if ([string]$started.State -eq 'Started') {
                break
            }

            if (-not $web.NewSite -and -not $web.WasStopped) {
                $web.WasStopped = $true
                Save-NtlikeState
            }

            $null = $started.Start()
        }
        catch {
            if ($attempt -eq 20) {
                Write-NtlikeWarning ('Site ' + $web.Site + ' non démarré : ' + $_)
            }

            Start-Sleep -Milliseconds 500
        }
    }

    Write-Host ('IIS : ' + $Url + ' = ' + $Folder)
    Test-NtlikeWeb -Url $Url -Folder $Folder
}

function Test-NtlikeWeb {
    # Lit un fichier du dossier à son adresse web, comme un poste ; de WDS, seules les images sont lues ainsi.
    param([string]$Url, [string]$Folder)
    $isWds = $Folder -eq (Join-Path $root 'Boot')
    $file = Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | Where-Object { -not $isWds -or $_.Extension -eq '.wim' } | Select-Object -First 1
    if ($null -eq $file) {
        if (-not $isWds) {
            Write-NtlikeWarning ('Dossier vide : ' + $Folder)
        }

        return
    }

    $parts = $file.FullName.Substring($Folder.TrimEnd('\', '/').Length) -split '[\\/]' | Where-Object { $_ -ne '' } | ForEach-Object { [System.Uri]::EscapeDataString($_) }
    $address = $Url.TrimEnd('/') + '/' + ($parts -join '/')
    [System.Net.WebRequest]::DefaultWebProxy = New-Object System.Net.WebProxy
    foreach ($attempt in 1..6) {
        try {
            $null = Invoke-WebRequest -Uri $address -Method Head -UseBasicParsing -TimeoutSec 15
            return
        }
        catch {
            $problem = $_
            Start-Sleep -Milliseconds 500
        }
    }

    Write-NtlikeWarning ($address + ' : ' + $problem)
}

function Unpublish-NtlikeFolder {
    param($Web)
    if ($null -ne $Web.Site) {
        $manager = Get-NtlikeIis
        $site = $manager.Sites[$Web.Site]
        if ($null -ne $Web.Location) {
            $manager.GetApplicationHostConfiguration().RemoveLocationPath($Web.Location)
        }

        if ($null -ne $site) {
            if ($null -ne $Web.Path -and $null -ne $site.Applications['/'].VirtualDirectories[$Web.Path]) {
                $site.Applications['/'].VirtualDirectories.Remove($site.Applications['/'].VirtualDirectories[$Web.Path])
            }

            if ($Web.NewSite) {
                $manager.Sites.Remove($site)
            }
            elseif ($Web.WasStopped) {
                $null = $site.Stop()
            }
        }

        $manager.CommitChanges()
    }

    foreach ($sid in @($Web.Grants)) {
        if (Test-Path -LiteralPath $Web.Folder) {
            $null = & icacls.exe $Web.Folder '/remove:g' ('*' + $sid)
        }
    }

    if ($null -ne $Web.Firewall) {
        Remove-NetFirewallRule -Name $Web.Firewall -ErrorAction SilentlyContinue
    }

    if ($null -ne $Web.Root -and (Test-Path -LiteralPath $Web.Root)) {
        Remove-Item -LiteralPath $Web.Root -Recurse -Force
    }

    $state.Iis.Folders = @($state.Iis.Folders | Where-Object { $_.Url -ne $Web.Url })
    Save-NtlikeState
}

function Set-NtlikeWeb {
    # Folders : adresse et dossier de chaque publication. Une adresse changée fait tout republier.
    param([object[]]$Folders)
    $noted = @(if ($null -ne $state.Iis) { $state.Iis.Folders })
    $same = @($noted | ForEach-Object { $_.Url + '|' + $_.Folder }) -join "`n"
    if ($noted.Count -gt 0 -and $same -ne (@($Folders | ForEach-Object { $_.Url + '|' + $_.Folder }) -join "`n")) {
        for ($i = $noted.Count - 1; $i -ge 0; $i--) {
            Unpublish-NtlikeFolder -Web $noted[$i]
        }
    }

    Install-NtlikeIis
    foreach ($item in $Folders) {
        Publish-NtlikeFolder -Url $item.Url -Folder $item.Folder
    }
}

function Restore-NtlikeWeb {
    $web = $state.Iis
    $noted = @($web.Folders)
    for ($i = $noted.Count - 1; $i -ge 0; $i--) {
        Unpublish-NtlikeFolder -Web $noted[$i]
    }

    # Ce que l'administrateur a ajouté depuis à IIS le garde installé.
    $foreign = $false
    if (@($web.Features).Count -gt 0 -and (Test-Path -LiteralPath $iisLibrary)) {
        foreach ($other in (Get-NtlikeIis).Sites) {
            if ($other.Name -ne 'Default Web Site' -or $other.Applications.Count -ne 1 -or $other.Applications['/'].VirtualDirectories.Count -ne 1) {
                $foreign = $true
            }
        }
    }

    # WAS arrêté arrête aussi W3SVC.
    foreach ($service in @($web.Services | Sort-Object)) {
        Stop-Service -Name $service -Force
    }

    if (@($web.Features).Count -gt 0) {
        $inetpub = Join-Path $env:SystemDrive 'inetpub'
        $added = @(Get-ChildItem -LiteralPath $inetpub -Force -ErrorAction SilentlyContinue | Where-Object { @('custerr', 'history', 'logs', 'temp', 'wwwroot') -notcontains $_.Name })
        $added += @(Get-ChildItem -LiteralPath (Join-Path $inetpub 'wwwroot') -Force -ErrorAction SilentlyContinue | Where-Object { @('iisstart.htm', 'iisstart.png') -notcontains $_.Name })
        if (-not $web.HadInetpub -and $added.Count -gt 0) {
            $foreign = $true
        }

        if ($foreign) {
            Write-NtlikeWarning 'IIS reste installé : d''autres sites ou fichiers y ont été ajoutés.'
        }
        else {
            Write-Host 'Désinstallation d''IIS…'
            $result = Uninstall-WindowsFeature -Name @($web.Features)
            if (-not $web.HadInetpub -and (Test-Path -LiteralPath $inetpub)) {
                Remove-Item -LiteralPath $inetpub -Recurse -Force -ErrorAction SilentlyContinue
            }

            if ([string]$result.RestartNeeded -eq 'Yes') {
                Write-NtlikeWarning 'Redémarrez le serveur pour finir la désinstallation d''IIS.'
            }
        }
    }

    $state.Iis = $null
    Save-NtlikeState
}

# --- Première version de ce script ---

function Undo-NtlikeFirstVersion {
    # Elle changeait les programmes choisis dans WDS : WDS reprend les siens, et ses fichiers leur place. IIS et le filtre restent suivis.
    if (-not (Test-Path -LiteralPath $firstState)) {
        return
    }

    # Un autre compte a le droit d'écrire sous ProgramData : seul un état écrit par un administrateur compte.
    $owner = (Get-Acl -LiteralPath $firstState).GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if (@('S-1-5-18', 'S-1-5-32-544') -notcontains $owner) {
        Write-NtlikeWarning ('Ignoré, son propriétaire n''est pas administrateur : ' + $firstState)
        return
    }

    $first = [System.IO.File]::ReadAllText($firstState) | ConvertFrom-Json
    $same = { param($Left, $Right) ([string]$Left).Replace('/', '\').TrimStart('\') -eq ([string]$Right).Replace('/', '\').TrimStart('\') }
    foreach ($entry in @($first.Boot | Where-Object { $null -ne $_ })) {
        $key = $serverKey + '\BootPrograms\' + $entry.Architecture
        foreach ($name in 'Default', 'N12') {
            if ($null -eq $entry.Program -or -not (& $same (Get-NtlikeValue -Key $key -Name $name) $entry.Program)) {
                continue
            }

            $previous = $entry.$name
            if ($name -eq 'N12' -and $entry.Existed -and $null -eq $previous) {
                $previous = ([string]$entry.Default) -replace '\.com$', '.n12'
            }

            if ([string]::IsNullOrEmpty($previous)) {
                Remove-ItemProperty -LiteralPath $key -Name $name
            }
            else {
                $null = New-ItemProperty -LiteralPath $key -Name $name -Value $previous -PropertyType String -Force
            }

            $script:changed = $true
        }
    }

    # Clés que wdsutil créait à son premier appel, avec les programmes de Windows.
    $created = @(if ($null -ne $first.PSObject.Properties['Created']) { $first.Created | Where-Object { $_ } }) + @($first.Boot | Where-Object { $null -ne $_ -and -not $_.Existed } | ForEach-Object { $_.Architecture })
    foreach ($name in @($created | Select-Object -Unique)) {
        $key = $serverKey + '\BootPrograms\' + $name
        if ((Test-Path -LiteralPath $key) -and @('Default', 'N12' | Where-Object { $value = [string](Get-NtlikeValue -Key $key -Name $_); $value -ne '' -and $value -notlike 'Boot\*\bootmgfw.efi' }).Count -eq 0) {
            Remove-Item -LiteralPath $key -Recurse
        }
    }

    foreach ($entry in @($first.Files | Where-Object { $null -ne $_ })) {
        $moved = $null -ne $entry.Backup -and (Test-Path -LiteralPath $entry.Backup)
        if (-not (Test-Path -LiteralPath (Split-Path -Path $entry.Path -Parent)) -or ($null -ne $entry.Backup -and -not $moved)) {
            # RemoteInstall a disparu, ou l'original n'a jamais été déplacé.
            continue
        }

        if (Test-Path -LiteralPath $entry.Path) {
            Remove-Item -LiteralPath $entry.Path -Recurse -Force
        }

        if ($moved) {
            Copy-Item -LiteralPath $entry.Backup -Destination $entry.Path -Recurse -Force
        }
    }

    $state.Filter = $first.Filter
    if ($null -ne $first.Iis) {
        $old = $first.Iis
        $site = Join-Path $firstFolder 'web'
        $state.Iis = [pscustomobject]@{ Features = @($old.Features); HadInetpub = $old.HadInetpub; Services = @($old.Services); Folders = @() }
        if ($null -ne $old.Site) {
            $state.Iis.Folders = @([pscustomobject]@{ Url = $old.Url; Folder = $old.Folder; Site = $old.Site; NewSite = $old.NewSite; Root = $(if (Test-Path -LiteralPath $site) { $site }); WasStopped = $old.WasStopped; Path = $old.Path; Location = $old.Location; Grants = @($old.Grants); Firewall = $old.Firewall })
        }
    }

    Save-NtlikeState
    foreach ($path in $firstState, (Join-Path $firstFolder 'wds-boot')) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }

    if (@(Get-ChildItem -LiteralPath $firstFolder -Force).Count -eq 0) {
        Remove-Item -LiteralPath $firstFolder -Force
    }
}

# --- Déroulement ---

function Invoke-NtlikeUndo {
    # Un échec n'empêche pas de remettre le reste ; l'état garde ce qui manque.
    param([string]$What, [scriptblock]$Action)
    try {
        $null = & $Action
    }
    catch {
        $script:failed = $true
        Write-NtlikeWarning ($What + ' : ' + $_)
    }
}

function Restart-NtlikeWds {
    if ($script:stopped) {
        Start-Service -Name 'WDSServer'
        $script:stopped = $false
    }
    elseif ($script:changed -and -not $Refresh -and $null -ne $wdsService -and $wdsService.Status -eq 'Running') {
        Restart-Service -Name 'WDSServer' -Force
    }
}

function Remove-NtlikeAll {
    Invoke-NtlikeUndo -What $taskName -Action {
        if (Test-Path -LiteralPath (Join-Path $systemFolder ('Tasks\' + $taskName))) {
            $null = Invoke-NtlikeTool -Tool 'schtasks.exe' -Arguments '/Delete', '/TN', $taskName, '/F'
        }
    }

    Invoke-NtlikeUndo -What $firstState -Action { Undo-NtlikeFirstVersion }

    # Les programmes de Windows d'abord, notés en dernier.
    $entries = @($state.Files)
    for ($i = $entries.Count - 1; $i -ge 0; $i--) {
        $entry = $entries[$i]
        Invoke-NtlikeUndo -What $entry.Path -Action { Restore-NtlikeFile -Entry $entry }
    }

    Invoke-NtlikeUndo -What 'Boot' -Action { Remove-NtlikeEmptyFolder }
    if ($null -ne $state.Filter) {
        Invoke-NtlikeUndo -What 'ReadFilter' -Action { Restore-NtlikeFilter }
    }

    if ($null -ne $state.Iis) {
        Invoke-NtlikeUndo -What 'IIS' -Action { Restore-NtlikeWeb }
    }

    Restart-NtlikeWds
    if ($script:failed) {
        throw 'Tout n''a pas été remis : relancez -Remove.'
    }

    if (Test-Path -LiteralPath $dataFolder) {
        Remove-Item -LiteralPath $dataFolder -Recurse -Force
    }

    $parent = Split-Path -Path $dataFolder -Parent
    if ((Test-Path -LiteralPath $parent) -and @(Get-ChildItem -LiteralPath $parent -Force).Count -eq 0) {
        Remove-Item -LiteralPath $parent -Force
    }

    Write-Host 'WDS remis comme avant.'
}

function Save-NtlikeKit {
    # Ce que la tâche planifiée relit ; tout est déjà en mémoire, le dossier lu peut être celui-ci.
    $folder = Join-Path $dataFolder 'ipxe'
    if (Test-Path -LiteralPath $folder) {
        Remove-Item -LiteralPath $folder -Recurse -Force
    }

    foreach ($file in $content.Keys) {
        $target = Join-Path $folder $file
        $null = New-Item -ItemType Directory -Path (Split-Path -Path $target -Parent) -Force
        [System.IO.File]::WriteAllBytes($target, $content[$file])
    }

    [System.IO.File]::WriteAllText((Join-Path $dataFolder 'autoexec.ipxe'), $text, (New-Object System.Text.UTF8Encoding($false)))
    if ($PSCommandPath -ne $ownScript) {
        Copy-Item -LiteralPath $PSCommandPath -Destination $ownScript -Force
    }
}

function Write-NtlikeJournal {
    # Dernier passage de la tâche planifiée.
    param([string[]]$Lines)
    [System.IO.File]::WriteAllLines((Join-Path $dataFolder 'journal.txt'), [string[]](@((Get-Date).ToString('s')) + $Lines), (New-Object System.Text.UTF8Encoding($true)))
}

$wdsService = Get-Service -Name 'WDSServer' -ErrorAction SilentlyContinue
if ($null -eq $wdsService -and $Refresh) {
    return
}

if ($null -eq $wdsService -and -not $Remove) {
    throw 'Le rôle Services de déploiement Windows (WDSServer) n''est pas installé sur ce serveur.'
}

$root = Get-NtlikeValue -Key $tftpKey -Name 'RootFolder'
if ($null -ne $root) {
    $root = ([string]$root).TrimEnd('\', '/')
}

# La tâche planifiée et un administrateur ne travaillent pas en même temps.
$mutex = New-Object System.Threading.Mutex($false, 'Global\NTLike-WDS')
try {
    $owned = $mutex.WaitOne([TimeSpan]::FromMinutes(15))
}
catch [System.Threading.AbandonedMutexException] {
    $owned = $true
}

if (-not $owned) {
    throw 'Ce script tourne déjà sur ce serveur.'
}

try {
    $state = Read-NtlikeState
    if ($Remove) {
        if (-not (Test-Path -LiteralPath $stateFile) -and -not (Test-Path -LiteralPath $firstState)) {
            Write-Host 'Rien à retirer.'
        }
        elseif ($PSCmdlet.ShouldProcess('WDS', 'Remettre les programmes de démarrage d''origine')) {
            Remove-NtlikeAll
        }

        return
    }

    # Retiré pendant que la tâche attendait son tour.
    if ($Refresh -and -not (Test-Path -LiteralPath $stateFile)) {
        return
    }

    if ([string]::IsNullOrEmpty($root) -or -not (Test-Path -LiteralPath $root)) {
        throw 'Dossier RemoteInstall introuvable : initialisez WDS (wdsutil /Initialize-Server).'
    }

    if (-not (Test-Path -LiteralPath $Script)) {
        throw ('Script iPXE introuvable : ' + $Script)
    }

    $text = [System.IO.File]::ReadAllText($Script) -replace '\r\n', "`n"
    $absent = @()
    foreach ($program in $programs) {
        foreach ($item in @(@{ File = $program.File; Optional = $false }) + @($program.Next)) {
            $file = Join-Path $BootFiles $item.File
            if (Test-Path -LiteralPath $file) {
                $content[$item.File] = [System.IO.File]::ReadAllBytes($file)
            }
            elseif (-not $item.Optional) {
                $absent += $item.File
            }
        }
    }

    if ($absent.Count -gt 0) {
        throw ('Programme iPXE absent de ' + $BootFiles + ' : ' + (@($absent | Select-Object -Unique) -join ', '))
    }

    if ($windows) {
        foreach ($name in @($wimboots.Values | ForEach-Object { $_.File })) {
            if (Test-Path -LiteralPath (Join-Path $BootFiles $name)) {
                $content[$name] = [System.IO.File]::ReadAllBytes((Join-Path $BootFiles $name))
            }
        }
    }

    if (-not $PSCmdlet.ShouldProcess($root, 'Faire démarrer iPXE par WDS')) {
        return
    }

    if (-not $Refresh) {
        Undo-NtlikeFirstVersion
        Save-NtlikeState
        Save-NtlikeKit

        # Avant le menu des images, qui nomme l'adresse publiée.
        $folders = @()
        if ($Iis) {
            if ($WebUrl -ne '') {
                if (-not (Test-Path -LiteralPath $WebFolder)) {
                    $null = New-Item -ItemType Directory -Path $WebFolder -Force
                }

                $folders += @{ Url = $WebUrl.TrimEnd('/'); Folder = (Resolve-Path -LiteralPath $WebFolder).ProviderPath }
            }

            if ($windows -and @($programs | Where-Object { $_.Place -like '*.efi' }).Count -gt 0) {
                $base = $(if ($WebUrl -ne '') { ([System.Uri]$WebUrl).GetLeftPart([System.UriPartial]::Authority) } else { 'http://localhost' })
                $folders += @{ Url = $base + '/ntlike-wds'; Folder = (Join-Path $root 'Boot') }
            }
        }

        if ($folders.Count -gt 0) {
            Set-NtlikeWeb -Folders $folders
        }
        elseif ($null -ne $state.Iis) {
            Restore-NtlikeWeb
        }
    }

    # Les premiers programmes en dernier : un poste qui démarre pendant ce temps trouve toujours une suite.
    if ($windows) {
        Set-NtlikeWindows
    }

    # default.ipxe : lu par l'iPXE de FOG en BIOS.
    foreach ($name in 'autoexec.ipxe', 'default.ipxe') {
        Set-NtlikeFile -Path (Join-Path $root $name) -Bytes ((New-Object System.Text.UTF8Encoding($false)).GetBytes($text))
    }

    foreach ($program in $programs) {
        foreach ($item in @($program.Next | Where-Object { $content.ContainsKey($_.File) })) {
            foreach ($place in $item.Places) {
                Set-NtlikeFile -Path (Join-Path $root $place) -Bytes $content[$item.File]
            }
        }

        Set-NtlikeFile -Path (Join-Path $root $program.Place) -Bytes $content[$program.File]
    }

    # Ce qu'un passage précédent avait fait et que ce script ne demande plus.
    foreach ($entry in @($state.Files | Where-Object { $wanted -notcontains $_.Path })) {
        Restore-NtlikeFile -Entry $entry
    }

    Remove-NtlikeEmptyFolder
    if ($Refresh) {
        Write-NtlikeJournal -Lines $script:notes
        return
    }

    Set-NtlikeFilter
    Set-NtlikeTask
    Restart-NtlikeWds
    if ([string](Get-NtlikeValue -Key $serverKey -Name 'netbootAnswerRequests') -eq 'FALSE') {
        Write-NtlikeWarning 'WDS ne répond à aucun poste : wdsutil /Set-Server /AnswerClients:All'
    }

    # Le script d'un autre serveur est attendu : celui de ce dossier s'appellerait lui-même.
    $match = [regex]::Match($text, '(?m)^set ntl-script tftp://([^/\r\n]+)/+(autoexec|default)\.ipxe\s*$')
    if ($match.Success) {
        $mine = @([System.Net.Dns]::GetHostAddresses([System.Net.Dns]::GetHostName()) | ForEach-Object { $_.ToString() })
        $target = @(try { [System.Net.Dns]::GetHostAddresses($match.Groups[1].Value) | ForEach-Object { $_.ToString() } } catch { @() })
        if (@($target | Where-Object { $mine -contains $_ }).Count -gt 0) {
            Write-NtlikeWarning 'Ce serveur est aussi celui du script iPXE : les postes tourneraient en boucle. Changez l''adresse du serveur.'
        }
    }

    Write-Host ('iPXE servi par WDS : ' + (@($programs | ForEach-Object { $_.Name }) -join ', '))
}
catch {
    if ($Refresh) {
        Write-NtlikeJournal -Lines @([string]$_)
    }

    throw
}
finally {
    if ($script:stopped) {
        Start-Service -Name 'WDSServer'
    }

    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
