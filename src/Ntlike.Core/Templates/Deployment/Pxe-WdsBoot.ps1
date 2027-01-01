#requires -Version 5.1
#requires -RunAsAdministrator
# @@HEADER@@
# iPXE comme programme de démarrage de WDS, à lancer sur le serveur WDS. Relançable ; -Remove remet ce qui était là.
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Dossier des programmes iPXE ; « ipxe » à côté de ce script par défaut.
    [string]$BootFiles,
    # Script lu par iPXE ; « autoexec.ipxe » à côté de ce script par défaut.
    [string]$Script,
    # Publie WebFolder par IIS à l'adresse WebUrl.
    [switch]$Iis = @@IIS@@,
    [string]$WebUrl = @@WEBURL@@,
    [string]$WebFolder,
    [switch]$Remove
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Pas dans param() : lancé par « powershell.exe -File », Windows PowerShell 5.1 y laisse $PSScriptRoot vide.
if ($BootFiles -eq '') { $BootFiles = Join-Path $PSScriptRoot 'ipxe' }
if ($Script -eq '') { $Script = Join-Path $PSScriptRoot 'autoexec.ipxe' }
if ($WebFolder -eq '') { $WebFolder = @@WEBFOLDER@@ }

# Architecture de WDS, programme, fichiers que ce programme lit ensuite (Optional : s'ils existent).
$programs = @(
@@PROGRAMS@@
)

$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$tftpKey = $providers + '\WDSTFTP'
$serverKey = $providers + '\WDSPXE\Providers\BINLSVC'
$bootKey = $serverKey + '\BootPrograms'
$folderName = 'NTLike'
$filters = @('boot\*', '\boot\*', 'boot/*', '/boot/*') + @(foreach ($name in 'autoexec.ipxe', 'default.ipxe') { $name; ('\' + $name); ('/' + $name) })
$mimeTypes = @('.', '.ipxe', '.squashfs', '.img', '.iso', '.efi', '.gz', '.xz', '.zst', '.lz4', '.deb', '.cfg', '.lz', '.bin')
$dataFolder = Join-Path $env:ProgramData 'NTLike'
$iisLibrary = Join-Path $env:SystemRoot 'System32\inetsrv\Microsoft.Web.Administration.dll'
$stateFile = Join-Path $dataFolder 'wds-boot.json'
$backupFolder = Join-Path $dataFolder 'wds-boot'
$script:changed = $false
$script:failed = $false

function Read-NtlikeState {
    $state = @{ Boot = @(); Created = $null; Filter = $null; Files = @(); Iis = $null }
    if (Test-Path -LiteralPath $stateFile) {
        $saved = [System.IO.File]::ReadAllText($stateFile) | ConvertFrom-Json
        $state.Boot = @($saved.Boot | Where-Object { $null -ne $_ })
        if ($null -ne $saved.PSObject.Properties['Created']) {
            $state.Created = @($saved.Created | Where-Object { $_ })
        }

        $state.Filter = $saved.Filter
        $state.Files = @($saved.Files | Where-Object { $null -ne $_ })
        $state.Iis = $saved.Iis
    }

    return $state
}

function Save-NtlikeState {
    if (-not (Test-Path -LiteralPath $dataFolder)) {
        $null = New-Item -ItemType Directory -Path $dataFolder
    }

    # Écrit à côté puis renommé : une coupure ne laisse jamais un état illisible.
    [System.IO.File]::WriteAllText($stateFile + '.new', (ConvertTo-Json -InputObject $state -Depth 6))
    Move-Item -LiteralPath ($stateFile + '.new') -Destination $stateFile -Force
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

function Invoke-NtlikeWdsUtil {
    param([string[]]$Arguments)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # wdsutil écrit en UTF-16 dans un tube : PowerShell 7 laisse un caractère nul après chaque lettre.
        $output = @(& wdsutil.exe @Arguments 2>&1 | ForEach-Object { ([string]$_).Replace([string][char]0, '') } | Where-Object { $_ -match '\w' })
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($code -ne 0) {
        throw ('wdsutil ' + ($Arguments -join ' ') + ' : code ' + $code + ', ' + ($output -join ' '))
    }
}

function Test-NtlikeSame {
    param([string]$Left, [string]$Right)
    return $Left.Replace('/', '\').TrimStart('\') -eq $Right.Replace('/', '\').TrimStart('\')
}

# --- Fichiers de RemoteInstall ---

function Move-NtlikeItem {
    # Move-Item ne déplace pas un dossier d'un disque à l'autre. Destination n'existe que complète.
    param([string]$Path, [string]$Destination)
    if (-not (Get-Item -LiteralPath $Path -Force).PSIsContainer) {
        Move-Item -LiteralPath $Path -Destination $Destination
        return
    }

    $copy = $Destination + '.new'
    if (Test-Path -LiteralPath $copy) {
        Remove-Item -LiteralPath $copy -Recurse -Force
    }

    Copy-Item -LiteralPath $Path -Destination $copy -Recurse -Force
    Move-Item -LiteralPath $copy -Destination $Destination
    Remove-Item -LiteralPath $Path -Recurse -Force
}

function Add-NtlikePath {
    # Déplace ce qui porte déjà ce nom, et note la place à libérer.
    param([string]$Path)
    $entry = @($state.Files | Where-Object { $_.Path -eq $Path }) | Select-Object -First 1
    if ($null -eq $entry) {
        $entry = [pscustomobject]@{ Path = $Path; Backup = $null }
        if (Test-Path -LiteralPath $Path) {
            $entry.Backup = Join-Path $backupFolder ([System.Guid]::NewGuid().ToString('N'))
        }

        $state.Files = @($state.Files) + $entry
        Save-NtlikeState
    }

    # Un passage coupé a pu noter l'original sans le déplacer.
    if ($null -ne $entry.Backup -and -not (Test-Path -LiteralPath $entry.Backup) -and (Test-Path -LiteralPath $Path)) {
        if (-not (Test-Path -LiteralPath $backupFolder)) {
            $null = New-Item -ItemType Directory -Path $backupFolder -Force
        }

        Move-NtlikeItem -Path $Path -Destination $entry.Backup
    }
}

function Restore-NtlikePath {
    param($Entry)
    if ($null -ne $Entry.Backup -and -not (Test-Path -LiteralPath $Entry.Backup)) {
        # Jamais déplacé : l'original est encore à sa place.
        return
    }

    $parent = Split-Path -Path $Entry.Path -Parent
    if (-not (Test-Path -LiteralPath $parent)) {
        # RemoteInstall a disparu avec WDS.
        return
    }

    if ($null -eq $Entry.Backup -and (Split-Path -Path $Entry.Path -Leaf) -eq 'wdsmgfw.efi' -and
        @(Get-ChildItem -LiteralPath (Join-Path $parent 'Images') -Filter '*.wim' -ErrorAction SilentlyContinue).Count -gt 0) {
        # Une image de démarrage ajoutée depuis s'en sert.
        return
    }

    if (Test-Path -LiteralPath $Entry.Path) {
        Remove-Item -LiteralPath $Entry.Path -Recurse -Force
    }

    if ($null -ne $Entry.Backup) {
        Move-NtlikeItem -Path $Entry.Backup -Destination $Entry.Path
    }
}

function Write-NtlikeScript {
    param([string]$Path, [string]$Text)
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

# --- Programmes de démarrage ---

function Set-NtlikeBootProgram {
    param([string]$Architecture, [string]$Program)
    $key = $bootKey + '\' + $Architecture
    $entry = @($state.Boot | Where-Object { $_.Architecture -eq $Architecture }) | Select-Object -First 1
    if ($null -eq $entry) {
        $entry = $original[$Architecture]
        $state.Boot = @($state.Boot) + $entry
    }

    # Une barre « / » laisse iPXE trouver ce qui est à côté de lui ; selon la version de wdsutil, « \ » est seule admise.
    $current = [string](Get-NtlikeValue -Key $key -Name 'Default')
    $problem = $null
    foreach ($path in $Program.Replace('\', '/'), $Program.Replace('/', '\')) {
        $entry.Program = $path
        Save-NtlikeState
        try {
            Invoke-NtlikeWdsUtil -Arguments '/Set-Server', ('/BootProgram:' + $path), ('/Architecture:' + $Architecture)
        }
        catch {
            $problem = $_
            continue
        }

        $written = [string](Get-NtlikeValue -Key $key -Name 'Default')
        try {
            Invoke-NtlikeWdsUtil -Arguments '/Set-Server', ('/N12BootProgram:' + $path), ('/Architecture:' + $Architecture)
        }
        catch {
            # Refusé pour cette architecture : la valeur que WDS lit est écrite telle quelle.
            $null = New-ItemProperty -LiteralPath $key -Name 'N12' -Value $written -PropertyType String -Force
        }

        if (Test-NtlikeSame $written $path) {
            if ($written -ne $current) {
                $script:changed = $true
            }

            return $written
        }

        $problem = 'valeur lue : ' + $written
    }

    Write-Warning ('Architecture ' + $Architecture + ' inchangée : ' + $problem)
    Restore-NtlikeBootProgram -Entry $entry
    $state.Boot = @($state.Boot | Where-Object { $_.Architecture -ne $Architecture })
    Save-NtlikeState
    return $null
}

function Restore-NtlikeBootProgram {
    param($Entry)
    $key = $bootKey + '\' + $Entry.Architecture
    if (-not (Test-Path -LiteralPath $key)) {
        return
    }

    if ($Entry.Existed -and $null -eq $Entry.N12 -and $null -ne $Entry.Default) {
        # Jamais absente d'un vrai serveur : une première version de ce script la cherchait sous un autre nom.
        $Entry.N12 = $Entry.Default -replace '\.com$', '.n12'
    }

    $options = @{ Default = '/BootProgram:'; N12 = '/N12BootProgram:' }
    $kept = $false
    foreach ($name in 'Default', 'N12') {
        $previous = $Entry.$name
        $current = Get-NtlikeValue -Key $key -Name $name
        if ($current -ceq $previous) {
            continue
        }

        if ($null -ne $Entry.Program -and $null -ne $current -and -not (Test-NtlikeSame $current $Entry.Program)) {
            Write-Warning ('Programme {0} choisi depuis, gardé : {1}' -f $Entry.Architecture, $current)
            $kept = $true
            continue
        }

        $script:changed = $true
        if (-not [string]::IsNullOrEmpty($previous)) {
            try {
                Invoke-NtlikeWdsUtil -Arguments '/Set-Server', ($options[$name] + $previous), ('/Architecture:' + $Entry.Architecture)
            }
            catch {
                # Le fichier d'origine a pu disparaître : la valeur est remise telle quelle.
                Write-Verbose ([string]$_)
            }
        }

        if ((Get-NtlikeValue -Key $key -Name $name) -cne $previous) {
            if ($null -eq $previous) {
                Remove-ItemProperty -LiteralPath $key -Name $name
            }
            else {
                $null = New-ItemProperty -LiteralPath $key -Name $name -Value $previous -PropertyType String -Force
            }
        }
    }

    if (-not $Entry.Existed -and -not $kept) {
        Remove-Item -LiteralPath $key -Recurse
    }
}

function Remove-NtlikeCreatedKey {
    # Refaites à chaque appel de wdsutil : elles partent après le dernier, sauf si un autre programme y a été choisi.
    foreach ($name in @($state.Created | Where-Object { $_ })) {
        $key = $bootKey + '\' + $name
        if ((Test-Path -LiteralPath $key) -and @('Default', 'N12' | Where-Object { [string](Get-NtlikeValue -Key $key -Name $_) -notlike 'Boot\*\bootmgfw.efi' }).Count -eq 0) {
            Remove-Item -LiteralPath $key -Recurse
        }
    }
}

# --- Fichiers lisibles par TFTP ---

function Set-NtlikeFilter {
    $current = Get-NtlikeValue -Key $tftpKey -Name 'ReadFilter'
    $list = @($current | Where-Object { -not [string]::IsNullOrEmpty($_) })
    if ($null -eq $current) {
        $list = @('\boot\*', '\tmp\*', 'boot\*', 'tmp\*')
    }

    $missing = @($filters | Where-Object { $list -notcontains $_ })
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
    if (-not (Test-Path -LiteralPath $tftpKey)) {
        return
    }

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

function Set-NtlikeWeb {
    $uri = [System.Uri]$WebUrl
    $path = [System.Uri]::UnescapeDataString($uri.AbsolutePath).TrimEnd('/')
    if (-not (Test-Path -LiteralPath $WebFolder)) {
        $null = New-Item -ItemType Directory -Path $WebFolder -Force
    }

    $folder = (Resolve-Path -LiteralPath $WebFolder).ProviderPath
    if ($null -ne $state.Iis -and ($state.Iis.Folder -ne $folder -or $state.Iis.Url -ne $WebUrl)) {
        Restore-NtlikeWeb -KeepRole
    }

    if ($null -eq $state.Iis) {
        $state.Iis = [pscustomobject]@{ Folder = $folder; Url = $WebUrl; Features = @(); HadInetpub = $true; Site = $null; NewSite = $false; WasStopped = $false; Path = $null; Location = $null; Grants = @(); Firewall = $null; Services = @() }
    }

    $web = $state.Iis
    $web.Folder = $folder
    $web.Url = $WebUrl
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

        $root = Join-Path $dataFolder 'web'
        $null = New-Item -ItemType Directory -Path $root -Force
        $site = $manager.Sites.Add('NTLike', 'http', ('*:' + $uri.Port + ':'), $(if ($path -eq '') { $folder } else { $root }))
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
            $null = $directories.Add($path, $folder)
        }
        elseif ($web.Path -ne $path -and [System.Environment]::ExpandEnvironmentVariables($there.PhysicalPath) -ne $folder) {
            throw ('IIS publie déjà ' + $path + ' depuis ' + $there.PhysicalPath)
        }
    }
    elseif (-not $web.NewSite) {
        throw ('Le site ' + $site.Name + ' occupe déjà la racine : donnez un dossier dans l''adresse.')
    }

    if ($web.Path -eq $path -or $web.NewSite) {
        # Extensions qu'IIS refuse de servir, dont l'absence d'extension du noyau.
        $configuration = $manager.GetApplicationHostConfiguration()
        $types = $configuration.GetSection('system.webServer/staticContent', $location).GetCollection()
        $known = @(foreach ($type in $types) { [string]$type.GetAttributeValue('fileExtension') })
        $present = @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force | ForEach-Object { $_.Extension } | Where-Object { $_ -ne '' } | Sort-Object -Unique)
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
        if (-not (Test-NtlikeRead -Path $folder -Sid $sid)) {
            $web.Grants = @($web.Grants) + $sid
            Save-NtlikeState
            $null = & icacls.exe $folder '/grant' ('*' + $sid + ':(OI)(CI)RX')
            if ($LASTEXITCODE -ne 0) {
                Write-Warning ('Lecture de ' + $folder + ' non accordée au compte d''IIS : code ' + $LASTEXITCODE)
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
                Write-Warning ('Site ' + $web.Site + ' non démarré : ' + $_)
            }

            Start-Sleep -Milliseconds 500
        }
    }

    Write-Host ('IIS : ' + $WebUrl + ' = ' + $folder)
    Test-NtlikeWeb -Folder $folder
}

function Test-NtlikeWeb {
    # Lit un fichier du dossier à son adresse web, comme un poste.
    param([string]$Folder)
    $file = Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | Select-Object -First 1
    if ($null -eq $file) {
        Write-Warning ('Dossier vide : ' + $Folder)
        return
    }

    $parts = $file.FullName.Substring($Folder.TrimEnd('\', '/').Length) -split '[\\/]' | Where-Object { $_ -ne '' } | ForEach-Object { [System.Uri]::EscapeDataString($_) }
    $address = $WebUrl.TrimEnd('/') + '/' + ($parts -join '/')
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

    Write-Warning ($address + ' : ' + $problem)
}

function Restore-NtlikeWeb {
    param([switch]$KeepRole)
    $web = $state.Iis
    $foreign = $false
    if ($null -ne $web.Site) {
        $manager = Get-NtlikeIis
        $site = $manager.Sites[$web.Site]
        if ($null -ne $web.Location) {
            $manager.GetApplicationHostConfiguration().RemoveLocationPath($web.Location)
        }

        if ($null -ne $site) {
            if ($null -ne $web.Path -and $null -ne $site.Applications['/'].VirtualDirectories[$web.Path]) {
                $site.Applications['/'].VirtualDirectories.Remove($site.Applications['/'].VirtualDirectories[$web.Path])
            }

            if ($web.NewSite) {
                $manager.Sites.Remove($site)
            }
            elseif ($web.WasStopped) {
                $null = $site.Stop()
            }
        }

        $manager.CommitChanges()

        # Ce que l'administrateur a ajouté depuis à IIS le garde installé.
        foreach ($other in (Get-NtlikeIis).Sites) {
            if ($other.Name -ne 'Default Web Site' -or $other.Applications.Count -ne 1 -or $other.Applications['/'].VirtualDirectories.Count -ne 1) {
                $foreign = $true
            }
        }
    }

    foreach ($sid in @($web.Grants)) {
        if (Test-Path -LiteralPath $web.Folder) {
            $null = & icacls.exe $web.Folder '/remove:g' ('*' + $sid)
        }
    }

    # WAS arrêté arrête aussi W3SVC.
    foreach ($service in @($web.Services | Sort-Object)) {
        Stop-Service -Name $service -Force
    }

    if ($null -ne $web.Firewall) {
        Remove-NetFirewallRule -Name $web.Firewall -ErrorAction SilentlyContinue
    }

    $root = Join-Path $dataFolder 'web'
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }

    if ($KeepRole) {
        $state.Iis = [pscustomobject]@{ Folder = $web.Folder; Url = $web.Url; Features = @($web.Features); HadInetpub = $web.HadInetpub; Site = $null; NewSite = $false; WasStopped = $false; Path = $null; Location = $null; Grants = @(); Firewall = $null; Services = @() }
        Save-NtlikeState
        return
    }

    if (@($web.Features).Count -gt 0) {
        $inetpub = Join-Path $env:SystemDrive 'inetpub'
        $added = @(Get-ChildItem -LiteralPath $inetpub -Force -ErrorAction SilentlyContinue | Where-Object { @('custerr', 'history', 'logs', 'temp', 'wwwroot') -notcontains $_.Name })
        $added += @(Get-ChildItem -LiteralPath (Join-Path $inetpub 'wwwroot') -Force -ErrorAction SilentlyContinue | Where-Object { @('iisstart.htm', 'iisstart.png') -notcontains $_.Name })
        if (-not $web.HadInetpub -and $added.Count -gt 0) {
            $foreign = $true
        }

        if ($foreign) {
            Write-Warning 'IIS reste installé : d''autres sites ou fichiers y ont été ajoutés.'
        }
        else {
            Write-Host 'Désinstallation d''IIS…'
            $result = Uninstall-WindowsFeature -Name @($web.Features)
            if (-not $web.HadInetpub -and (Test-Path -LiteralPath $inetpub)) {
                Remove-Item -LiteralPath $inetpub -Recurse -Force -ErrorAction SilentlyContinue
            }

            if ([string]$result.RestartNeeded -eq 'Yes') {
                Write-Warning 'Redémarrez le serveur pour finir la désinstallation d''IIS.'
            }
        }
    }

    $state.Iis = $null
    Save-NtlikeState
}

function Invoke-NtlikeUndo {
    # Un échec n'empêche pas de remettre le reste ; l'état garde ce qui manque.
    param([string]$What, [scriptblock]$Action)
    try {
        $null = & $Action
        return $true
    }
    catch {
        $script:failed = $true
        Write-Warning ($What + ' : ' + $_)
        return $false
    }
}

function Restart-NtlikeWds {
    if ($script:changed -and $null -ne $wdsService -and $wdsService.Status -eq 'Running') {
        Restart-Service -Name 'WDSServer' -Force
    }
}

# --- Déroulement ---

$wdsService = Get-Service -Name 'WDSServer' -ErrorAction SilentlyContinue
if ($null -eq $wdsService -and -not $Remove) {
    throw 'Le rôle Services de déploiement Windows (WDSServer) n''est pas installé sur ce serveur.'
}

$state = Read-NtlikeState
if ($Remove) {
    if (-not (Test-Path -LiteralPath $stateFile)) {
        Write-Host 'Rien à retirer.'
        return
    }

    if (-not $PSCmdlet.ShouldProcess('WDS', 'Remettre les programmes de démarrage d''origine')) {
        return
    }

    foreach ($entry in @($state.Boot)) {
        if (Invoke-NtlikeUndo -What $entry.Architecture -Action { Restore-NtlikeBootProgram -Entry $entry }) {
            $state.Boot = @($state.Boot | Where-Object { $_.Architecture -ne $entry.Architecture })
            Save-NtlikeState
        }
    }

    $null = Invoke-NtlikeUndo -What 'BootPrograms' -Action { Remove-NtlikeCreatedKey }
    if ($null -ne $state.Filter -and (Invoke-NtlikeUndo -What 'ReadFilter' -Action { Restore-NtlikeFilter })) {
        $state.Filter = $null
        Save-NtlikeState
    }

    foreach ($entry in @($state.Files)) {
        if (Invoke-NtlikeUndo -What $entry.Path -Action { Restore-NtlikePath -Entry $entry }) {
            $state.Files = @($state.Files | Where-Object { $_.Path -ne $entry.Path })
            Save-NtlikeState
        }
    }

    if ($null -ne $state.Iis) {
        $null = Invoke-NtlikeUndo -What 'IIS' -Action { Restore-NtlikeWeb }
    }

    Restart-NtlikeWds
    if ($script:failed) {
        throw 'Tout n''a pas été remis : relancez -Remove.'
    }

    foreach ($path in $stateFile, $backupFolder) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }

    if (@(Get-ChildItem -LiteralPath $dataFolder -Force).Count -eq 0) {
        Remove-Item -LiteralPath $dataFolder -Force
    }

    Write-Host 'WDS remis comme avant.'
    return
}

$root = [string](Get-NtlikeValue -Key $tftpKey -Name 'RootFolder')
if ($root -eq '' -or -not (Test-Path -LiteralPath $root)) {
    throw 'Dossier RemoteInstall introuvable : initialisez WDS (wdsutil /Initialize-Server).'
}

if (-not (Test-Path -LiteralPath $Script)) {
    throw ('Script iPXE introuvable : ' + $Script)
}

$files = @($programs | ForEach-Object { $_.File; $_.Next } | Where-Object { $_ } | Select-Object -Unique)
$absent = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $BootFiles $_)) })
$files += @($programs | ForEach-Object { $_.Optional } | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $BootFiles $_)) } | Select-Object -Unique)
if ($absent.Count -gt 0) {
    throw ('Programme iPXE absent de ' + $BootFiles + ' : ' + ($absent -join ', '))
}

if ($Iis -and $WebUrl -eq '') {
    throw 'Adresse web inconnue : ajoutez -WebUrl.'
}

if (-not $PSCmdlet.ShouldProcess($root, 'Faire démarrer iPXE par WDS')) {
    return
}

# wdsutil crée ces clés dès son premier appel, avec les programmes de Windows.
if ($null -eq $state.Created) {
    $state.Created = @('x86uefi', 'x64uefi' | Where-Object { -not (Test-Path -LiteralPath ($bootKey + '\' + $_)) })
}

# Programmes de Windows, rendus par l'entrée « Windows » du menu : ceux qui ne redemandent rien à WDS, qui donnerait encore iPXE.
$text = [System.IO.File]::ReadAllText($Script)
foreach ($windows in @(
        @{ Setting = 'bios'; Architecture = 'x64'; Name = 'N12' }
        @{ Setting = 'i386'; Architecture = 'x86uefi'; Name = 'Default' }
        @{ Setting = 'x86_64'; Architecture = 'x64uefi'; Name = 'Default' }
        @{ Setting = 'arm64'; Architecture = 'arm64'; Name = 'Default' })) {
    $entry = @($state.Boot | Where-Object { $_.Architecture -eq $windows.Architecture }) | Select-Object -First 1
    $previous = $(if ($null -ne $entry) { [string]$entry.($windows.Name) } else { [string](Get-NtlikeValue -Key ($bootKey + '\' + $windows.Architecture) -Name $windows.Name) })
    if ($previous -ne '') {
        $line = 'set ntl-wds-' + $windows.Setting + ' ' + ($previous -replace 'wdsmgfw\.efi$', 'bootmgfw.efi')
        $text = [regex]::Replace($text, '(?m)^set ntl-wds-' + $windows.Setting + ' [^\r\n]*', $line.Replace('$', '$$'))
    }
}

$text = $text -replace '\r\n', "`n"
$folder = Join-Path (Join-Path $root 'Boot') $folderName
Add-NtlikePath -Path $folder
if (Test-Path -LiteralPath $folder) {
    Remove-Item -LiteralPath $folder -Recurse -Force
}

foreach ($file in $files) {
    $target = Join-Path $folder $file
    $parent = Split-Path -Path $target -Parent
    $null = New-Item -ItemType Directory -Path $parent -Force
    Copy-Item -LiteralPath (Join-Path $BootFiles $file) -Destination $target
    Write-NtlikeScript -Path (Join-Path $parent 'autoexec.ipxe') -Text $text
}

# autoexec.ipxe : demandé à la racine quand WDS écrit « \ ». default.ipxe : lu par l'iPXE de FOG.
$wanted = @('autoexec.ipxe', 'default.ipxe') | ForEach-Object { Join-Path $root $_ }
foreach ($path in $wanted) {
    Add-NtlikePath -Path $path
    Write-NtlikeScript -Path $path -Text $text
}

# Lu avant le premier appel de wdsutil.
$original = @{}
foreach ($program in $programs) {
    $key = $bootKey + '\' + $program.Architecture
    $original[$program.Architecture] = [pscustomobject]@{
        Architecture = $program.Architecture
        Existed = [bool](Test-Path -LiteralPath $key)
        Default = Get-NtlikeValue -Key $key -Name 'Default'
        N12 = Get-NtlikeValue -Key $key -Name 'N12'
        Program = $null
    }
}

$used = @{}
$ready = @()
foreach ($program in $programs) {
    $written = Set-NtlikeBootProgram -Architecture $program.Architecture -Program ('Boot/' + $folderName + '/' + $program.File)
    if ($null -eq $written) {
        continue
    }

    $ready += $program.Architecture
    if ($written.Contains('\')) {
        # Le programme cherche alors la suite à la racine.
        foreach ($next in @($program.Next + $program.Optional | Where-Object { $files -contains $_ })) {
            $name = Split-Path -Path $next -Leaf
            if ($used.ContainsKey($name) -and $used[$name] -ne $next) {
                Write-Warning ('Architecture {0} : {1} sert déjà à une autre architecture.' -f $program.Architecture, $name)
                continue
            }

            $used[$name] = $next
            $path = Join-Path $root $name
            $wanted += $path
            Add-NtlikePath -Path $path
            Copy-Item -LiteralPath (Join-Path $BootFiles $next) -Destination $path -Force
            $filters += @($name, ('\' + $name), ('/' + $name))
        }
    }
}

# Un poste UEFI demande d'abord ce programme, que WDS ne reçoit qu'avec une image de démarrage.
if ($ready -contains 'x64uefi') {
    $loader = Join-Path $root 'Boot\x64\wdsmgfw.efi'
    $own = Join-Path $env:SystemRoot 'Boot\PXE\wdsmgfw.efi'
    $wanted += $loader
    if (-not (Test-Path -LiteralPath $loader) -and (Test-Path -LiteralPath $own)) {
        Add-NtlikePath -Path $loader
        Copy-Item -LiteralPath $own -Destination $loader
    }

    if (-not (Test-Path -LiteralPath $loader)) {
        Write-Warning 'Boot\x64\wdsmgfw.efi manque : les postes UEFI ne démarreront qu''après l''ajout d''une image de démarrage à WDS.'
    }
}

# Ce qu'un passage précédent avait fait et que ce script ne demande plus.
foreach ($entry in @($state.Boot | Where-Object { @($programs | ForEach-Object { $_.Architecture }) -notcontains $_.Architecture })) {
    Restore-NtlikeBootProgram -Entry $entry
    $state.Boot = @($state.Boot | Where-Object { $_.Architecture -ne $entry.Architecture })
}

foreach ($entry in @($state.Files | Where-Object { ($wanted + $folder) -notcontains $_.Path })) {
    Restore-NtlikePath -Entry $entry
    $state.Files = @($state.Files | Where-Object { $_.Path -ne $entry.Path })
}

Save-NtlikeState
if ($ready.Count -eq 0) {
    throw 'Aucune architecture configurée : -Remove remet ce qui était là.'
}

Set-NtlikeFilter
if ($Iis) {
    Set-NtlikeWeb
}
elseif ($null -ne $state.Iis) {
    Restore-NtlikeWeb
}

Restart-NtlikeWds
if ([string](Get-NtlikeValue -Key $serverKey -Name 'netbootAnswerRequests') -eq 'FALSE') {
    Write-Warning 'WDS ne répond à aucun poste : wdsutil /Set-Server /AnswerClients:All'
}

# Le script d'un autre serveur est attendu : celui de ce dossier s'appellerait lui-même.
$match = [regex]::Match($text, '(?m)^set ntl-script tftp://([^/\r\n]+)/+(autoexec|default)\.ipxe\s*$')
if ($match.Success) {
    $mine = @([System.Net.Dns]::GetHostAddresses([System.Net.Dns]::GetHostName()) | ForEach-Object { $_.ToString() })
    $target = @(try { [System.Net.Dns]::GetHostAddresses($match.Groups[1].Value) | ForEach-Object { $_.ToString() } } catch { @() })
    if (@($target | Where-Object { $mine -contains $_ }).Count -gt 0) {
        Write-Warning ('Ce serveur est aussi celui du script iPXE : les postes tourneraient en boucle. Changez l''adresse du serveur.')
    }
}

Write-Host ('iPXE servi par WDS : ' + ($ready -join ', '))
