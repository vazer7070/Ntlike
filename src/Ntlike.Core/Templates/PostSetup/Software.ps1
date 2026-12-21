# =============================================================================
# Bibliothèque NTLike de post-installation : logiciels et scripts (Windows PowerShell 5.1).
#
# Chaque logiciel est décrit par une table générée ($script:NtlikeSoftware['NN-nom']) :
#   Key, Name, Kind (Msi, Exe, Msix, Winget, Chocolatey, PowerShell, Command), Folder (relatif à
#   $NtlikeRoot), File, Url, DisplayUrl, Arguments, PackageId, Version, SuccessExitCodes,
#   TimeoutMinutes, Sha256, NeedsNetwork, Deferrable.
# =============================================================================

$script:NtlikeChocoPath = $null

# Codes de retour winget (signés, tels que renvoyés par Process.ExitCode), d'après returnCodes.md.
$script:NtlikeWingetCodeNames = @{
    (-1978335230) = 'INVALID_CL_ARGUMENTS'
    (-1978335224) = 'DOWNLOAD_FAILED'
    (-1978335216) = 'NO_APPLICABLE_INSTALLER'
    (-1978335215) = 'INSTALLER_HASH_MISMATCH'
    (-1978335212) = 'NO_APPLICATIONS_FOUND'
    (-1978335210) = 'MULTIPLE_APPLICATIONS_FOUND'
    (-1978335207) = 'COMMAND_REQUIRES_ADMIN'
    (-1978335189) = 'UPDATE_NOT_APPLICABLE'
    (-1978335174) = 'BLOCKED_BY_POLICY'
    (-1978335167) = 'PACKAGE_AGREEMENTS_NOT_ACCEPTED'
    (-1978335163) = 'SOURCE_OPEN_FAILED'
    (-1978335162) = 'SOURCE_AGREEMENTS_NOT_ACCEPTED'
    (-1978335159) = 'MSI_INSTALL_FAILED'
    (-1978335146) = 'INSTALLER_PROHIBITS_ELEVATION'
    (-1978335135) = 'PACKAGE_ALREADY_INSTALLED'
    (-1978335123) = 'SERVICE_UNAVAILABLE'
    (-1978334975) = 'INSTALL_PACKAGE_IN_USE'
    (-1978334974) = 'INSTALL_INSTALL_IN_PROGRESS'
    (-1978334969) = 'INSTALL_NO_NETWORK'
    (-1978334967) = 'INSTALL_REBOOT_REQUIRED_TO_FINISH'
    (-1978334966) = 'INSTALL_REBOOT_REQUIRED_FOR_INSTALL'
    (-1978334965) = 'INSTALL_REBOOT_INITIATED'
    (-1978334963) = 'INSTALL_ALREADY_INSTALLED'
    (-1978334962) = 'INSTALL_DOWNGRADE'
    (-1978334961) = 'INSTALL_BLOCKED_BY_POLICY'
    (-1978334960) = 'INSTALL_DEPENDENCIES'
    (-1073741515) = 'STATUS_DLL_NOT_FOUND'
}

function Get-NtlikeWingetResult {
    <#
    .SYNOPSIS
        Classe un code de sortie winget : Success, Present, Reboot, Downgrade, Transient (réessayer),
        Deferrable (reporter : environnement pas encore prêt), Unconfirmed (version imposée non confirmée)
        ou Failed (définitif).
    .DESCRIPTION
        « Déjà installé » (0x8A150061, 0x8A15010D : une autre version, 0x8A15002B : aucune mise à jour
        applicable) et « version plus récente installée » (0x8A15010E) ne prouvent pas que la version imposée
        par -Version est présente : avec -VersionPinned, ces codes donnent Unconfirmed (échec).
    #>
    param(
        [Parameter(Mandatory = $true)]
        [int]$ExitCode,

        [int[]]$SuccessExitCodes = @(0),

        [switch]$VersionPinned
    )

    if ($ExitCode -eq 0) { return 'Success' }
    if (@(-1978335135, -1978334963, -1978335189, -1978334962) -contains $ExitCode) {
        if ($VersionPinned) { return 'Unconfirmed' }
        if ($ExitCode -eq -1978334962) { return 'Downgrade' }
        return 'Present'
    }

    if (@(-1978334967, -1978334965) -contains $ExitCode) { return 'Reboot' }
    if (@(-1978335123, -1978334974, -1978334969, -1978335224, -1978334975) -contains $ExitCode) { return 'Transient' }
    if (@(-1978335230, -1978335163, -1978334966, -1073741515) -contains $ExitCode) { return 'Deferrable' }
    if ($SuccessExitCodes -contains $ExitCode) {
        if (($ExitCode -eq 3010) -or ($ExitCode -eq 1641)) { return 'Reboot' }
        return 'Success'
    }

    return 'Failed'
}

function Get-NtlikeWingetCodeText {
    param([int]$ExitCode)
    $name = $script:NtlikeWingetCodeNames[$ExitCode]
    if ($name) { return ('{0} (0x{0:X8}, {1})' -f $ExitCode, $name) }
    return ('{0} (0x{0:X8})' -f $ExitCode)
}

function Get-NtlikeWingetArchitecture {
    $architecture = $env:PROCESSOR_ARCHITEW6432
    if (-not $architecture) { $architecture = $env:PROCESSOR_ARCHITECTURE }
    switch ($architecture) {
        'ARM64' { return 'arm64' }
        'x86' { return 'x86' }
        default { return 'x64' }
    }
}

function Get-NtlikeWingetPath {
    <#
    .SYNOPSIS
        Chemin de winget.exe. En SYSTEM : dossier d'App Installer le plus récent sous
        Program Files\WindowsApps\Microsoft.DesktopAppInstaller_*_<arch>__8wekyb3d8bbwe (recherché à
        chaque appel, car le dossier change à chaque mise à jour). Pour un utilisateur : alias d'exécution.
    #>
    if ($script:NtlikeContext -eq 'User') {
        $command = Get-Command -Name 'winget.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($command) { return $command.Path }
        if ($env:LOCALAPPDATA) {
            $alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\winget.exe'
            if (Test-Path -LiteralPath $alias) { return $alias }
        }

        return $null
    }

    $roots = @()
    if ($env:ProgramW6432) { $roots += $env:ProgramW6432 }
    if ($env:ProgramFiles -and ($roots -notcontains $env:ProgramFiles)) { $roots += $env:ProgramFiles }
    $patterns = @(('Microsoft.DesktopAppInstaller_*_{0}__8wekyb3d8bbwe' -f (Get-NtlikeWingetArchitecture)), 'Microsoft.DesktopAppInstaller_*__8wekyb3d8bbwe')
    foreach ($pattern in $patterns) {
        $best = $null
        $bestVersion = $null
        foreach ($root in $roots) {
            $apps = Join-Path $root 'WindowsApps'
            foreach ($directory in @(Get-ChildItem -LiteralPath $apps -Directory -Filter $pattern -ErrorAction SilentlyContinue)) {
                $exe = Join-Path $directory.FullName 'winget.exe'
                if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
                $version = New-Object System.Version(0, 0)
                $parts = $directory.Name.Split('_')
                if ($parts.Count -gt 1) {
                    try { $version = [System.Version]$parts[1] } catch { }
                }

                if (($null -eq $best) -or ($version -gt $bestVersion)) {
                    $best = $exe
                    $bestVersion = $version
                }
            }
        }

        if ($best) { return $best }
    }

    return $null
}

function Request-NtlikeDeferral {
    # Reporte un logiciel à la tâche planifiée \NTLike\PostSetupDeferred ; lève une exception si c'est impossible.
    param(
        [Parameter(Mandatory = $true)]
        [hashtable]$Item,

        [Parameter(Mandatory = $true)]
        [string]$Reason
    )

    if (-not $Item.Deferrable) {
        throw ('{0} : {1}' -f $Item.Name, $Reason)
    }

    if ($script:NtlikeContext -eq 'Deferred') {
        if ($script:NtlikeDeferredLastAttempt) {
            throw ('{0} : {1} (dernière tentative)' -f $Item.Name, $Reason)
        }
    }
    else {
        Add-NtlikeDeferredItem -Key $Item.Key -Reason $Reason
    }

    Set-NtlikeStepStatus -Status 'Deferred' -Message $Reason
    Write-NtlikeLog -Message ('Reporté : {0} ({1}).' -f $Item.Name, $Reason) -Level Warning
}

function Install-NtlikeWingetModulePackage {
    # Méthode prise en charge par Microsoft en SYSTEM : module Microsoft.WinGet.Client (PSGallery).
    # Renvoie $true si le paquet est installé, $false pour se rabattre sur winget.exe.
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    try {
        if (-not (Get-Module -ListAvailable -Name 'Microsoft.WinGet.Client')) {
            Write-NtlikeLog -Message 'Installation du module Microsoft.WinGet.Client depuis PSGallery...'
            Enable-NtlikeTls12
            $null = Install-PackageProvider -Name 'NuGet' -MinimumVersion '2.8.5.201' -Scope AllUsers -Force
            Install-Module -Name 'Microsoft.WinGet.Client' -Repository 'PSGallery' -Scope AllUsers -Force -AllowClobber
        }

        Import-Module -Name 'Microsoft.WinGet.Client' -ErrorAction Stop
    }
    catch {
        Write-NtlikeLog -Message ('Module Microsoft.WinGet.Client indisponible : {0} ; repli sur winget.exe.' -f $_.Exception.Message) -Level Warning
        return $false
    }

    if ($Item.Arguments) {
        Write-NtlikeLog -Message 'Les arguments supplémentaires ne sont pas transmis par le module Microsoft.WinGet.Client.' -Level Warning
    }

    try {
        $parameters = @{
            Id = $Item.PackageId
            MatchOption = 'Equals'
            Source = 'winget'
            Scope = 'SystemOrUnknown'
            Mode = 'Silent'
            Force = $true
        }
        if ($Item.Version) { $parameters.Version = $Item.Version }
        # -AcceptPackageAgreements et -AcceptSourceAgreements n'existent que dans les versions récentes du module
        # (absents de la 1.30.320) et deviendront obligatoires : transmis seulement s'ils existent.
        $command = Get-Command -Name 'Install-WinGetPackage' -ErrorAction Stop
        foreach ($name in @('AcceptPackageAgreements', 'AcceptSourceAgreements')) {
            if ($command.Parameters.ContainsKey($name)) { $parameters[$name] = $true }
        }

        Write-NtlikeLog -Message ('Install-WinGetPackage -Id {0}' -f $Item.PackageId)
        $result = Install-WinGetPackage @parameters
        if ($result -and $result.Succeeded()) {
            if ($result.RebootRequired) { Request-NtlikeReboot -Reason ('{0} (winget)' -f $Item.Name) }
            Write-NtlikeLog -Message ('Paquet installé par le module : {0}' -f $Item.PackageId)
            return $true
        }

        if ($result) {
            Write-NtlikeLog -Message ('Install-WinGetPackage : {0} (code de l''installateur {1}) ; repli sur winget.exe.' -f $result.ErrorMessage(), $result.InstallerErrorCode) -Level Warning
        }
    }
    catch {
        Write-NtlikeLog -Message ('Install-WinGetPackage a échoué : {0} ; repli sur winget.exe.' -f $_.Exception.Message) -Level Warning
    }

    return $false
}

function Install-NtlikeWingetPackage {
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    if (($script:NtlikeContext -ne 'User') -and $script:NtlikeWingetUseClientModule) {
        if (Install-NtlikeWingetModulePackage -Item $Item) { return }
    }

    $winget = Get-NtlikeWingetPath
    if (-not $winget) {
        Request-NtlikeDeferral -Item $Item -Reason 'winget.exe introuvable (App Installer absent ou pas encore enregistré)'
        return
    }

    Write-NtlikeLog -Message ('winget : {0}' -f $winget)
    $scope = 'machine'
    if ($script:NtlikeContext -eq 'User') { $scope = 'user' }
    $arguments = 'install --id {0} --exact --source winget --scope {1} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' -f $Item.PackageId, $scope
    if ($Item.Version) { $arguments += (' --version "{0}"' -f $Item.Version) }
    if ($Item.Arguments) { $arguments += (' ' + $Item.Arguments) }

    $delays = @(30, 60, 120)
    $attempt = 0
    while ($true) {
        $code = Invoke-NtlikeProcess -FilePath $winget -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $winget) -SuccessExitCodes @() -RetryExitCodes @() -TimeoutMinutes $Item.TimeoutMinutes -NoThrow
        $result = Get-NtlikeWingetResult -ExitCode $code -SuccessExitCodes $Item.SuccessExitCodes -VersionPinned:([bool]$Item.Version)
        $text = Get-NtlikeWingetCodeText -ExitCode $code
        if ($result -eq 'Success') {
            Write-NtlikeLog -Message ('Paquet installé : {0}' -f $Item.PackageId)
            return
        }

        if ($result -eq 'Present') {
            Write-NtlikeLog -Message ('Paquet déjà présent : {0} ({1})' -f $Item.PackageId, $text)
            return
        }

        if ($result -eq 'Reboot') {
            Request-NtlikeReboot -Reason ('{0} : {1}' -f $Item.Name, $text)
            return
        }

        if ($result -eq 'Downgrade') {
            Write-NtlikeLog -Message ('Une version plus récente de {0} est déjà installée ({1}).' -f $Item.PackageId, $text) -Level Warning
            return
        }

        if ($result -eq 'Unconfirmed') {
            throw ('winget : une version de {0} est déjà installée, mais la version {1} demandée n''est pas confirmée ({2}).' -f $Item.PackageId, $Item.Version, $text)
        }

        if (($result -eq 'Transient') -and ($attempt -lt $delays.Count)) {
            Write-NtlikeLog -Message ('winget : erreur temporaire {0} ; nouvelle tentative dans {1} s.' -f $text, $delays[$attempt]) -Level Warning
            Start-Sleep -Seconds $delays[$attempt]
            $attempt++
            continue
        }

        if (($result -eq 'Transient') -or ($result -eq 'Deferrable')) {
            if ($code -eq -1978334966) { Request-NtlikeReboot -Reason ('{0} : {1}' -f $Item.Name, $text) }
            Request-NtlikeDeferral -Item $Item -Reason ('winget : {0}' -f $text)
            return
        }

        throw ('winget a échoué pour {0} : {1}' -f $Item.PackageId, $text)
    }
}

function Initialize-NtlikeChocolatey {
    # Renvoie le chemin de choco.exe ; installe Chocolatey (script officiel, TLS 1.2) s'il est absent.
    if ($script:NtlikeChocoPath -and (Test-Path -LiteralPath $script:NtlikeChocoPath -PathType Leaf)) { return $script:NtlikeChocoPath }

    $candidates = @()
    if ($env:ChocolateyInstall) { $candidates += (Join-Path $env:ChocolateyInstall 'bin\choco.exe') }
    if ($env:ProgramData) { $candidates += (Join-Path $env:ProgramData 'chocolatey\bin\choco.exe') }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $script:NtlikeChocoPath = $candidate
            return $candidate
        }
    }

    if (-not (Test-NtlikeElevated)) {
        throw 'Chocolatey est absent et son installation nécessite des droits d''administrateur.'
    }

    Write-NtlikeLog -Message 'Chocolatey absent : installation par le script officiel.'
    $installer = Join-Path $env:TEMP ('ntlike-chocolatey-{0}.ps1' -f [Guid]::NewGuid().ToString('N'))
    try {
        Get-NtlikeFile -Uri $script:NtlikeChocolateyBootstrapUrl -OutFile $installer -DisplayUri $script:NtlikeChocolateyBootstrapUrl
        $arguments = '-NoLogo -NoProfile -NonInteractive -InputFormat None -ExecutionPolicy Bypass -File "{0}"' -f $installer
        $null = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList $arguments -SuccessExitCodes @(0) -RetryExitCodes @() -TimeoutMinutes 30
    }
    finally {
        Remove-Item -LiteralPath $installer -Force -ErrorAction SilentlyContinue
    }

    $bin = Join-Path $env:ProgramData 'chocolatey\bin'
    if (@($env:Path -split ';') -notcontains $bin) { $env:Path = $env:Path + ';' + $bin }
    $choco = Join-Path $bin 'choco.exe'
    if (-not (Test-Path -LiteralPath $choco -PathType Leaf)) {
        throw 'choco.exe est introuvable après l''installation de Chocolatey.'
    }

    $script:NtlikeChocoPath = $choco
    return $choco
}

function Install-NtlikeChocolateyPackage {
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    $choco = Initialize-NtlikeChocolatey
    $arguments = 'install {0} --yes --no-progress' -f $Item.PackageId
    if ($Item.Version) { $arguments += (' --version "{0}"' -f $Item.Version) }
    if ($Item.Arguments) { $arguments += (' ' + $Item.Arguments) }
    $null = Invoke-NtlikeProcess -FilePath $choco -ArgumentList $arguments -SuccessExitCodes $Item.SuccessExitCodes -RetryExitCodes @() -TimeoutMinutes $Item.TimeoutMinutes
}

function Get-NtlikeDownloadRoot {
    # Les téléchargements vont sous $NtlikeRoot en SYSTEM, sous %LOCALAPPDATA%\NTLike sinon.
    if (($script:NtlikeContext -eq 'System') -or ($script:NtlikeContext -eq 'Deferred')) { return $NtlikeRoot }
    if (($script:NtlikeContext -eq 'FirstLogon') -and (Test-NtlikeElevated)) { return $NtlikeRoot }
    if ($env:LOCALAPPDATA) { return (Join-Path $env:LOCALAPPDATA 'NTLike') }
    return (Join-Path $env:TEMP 'NTLike')
}

function Get-NtlikeSoftwareFile {
    # Chemin de l'installateur : fichier copié dans l'image ou téléchargé (https) ; vérifie l'empreinte SHA-256.
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    if (-not $Item.File) { return $null }
    if ($Item.Url) {
        $path = Join-Path (Join-Path (Get-NtlikeDownloadRoot) $Item.Folder) $Item.File
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Get-NtlikeFile -Uri $Item.Url -OutFile $path -DisplayUri $Item.DisplayUrl
        }
    }
    else {
        $path = Join-Path (Join-Path $NtlikeRoot $Item.Folder) $Item.File
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw ('Installateur introuvable : {0}' -f $path)
        }
    }

    if ($Item.Sha256) { Assert-NtlikeFileHash -Path $path -Sha256 $Item.Sha256 }
    return $path
}

function Install-NtlikeMsi {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $msiexec = Join-Path $env:SystemRoot 'System32\msiexec.exe'
    $log = Join-Path $NtlikeLogDir ('msi-{0}.log' -f $Item.Key)
    $verb = '/i'
    if ([System.IO.Path]::GetExtension($Path) -eq '.msp') { $verb = '/p' }
    $arguments = '{0} "{1}" /qn /norestart /l*v "{2}"' -f $verb, $Path, $log
    if ($Item.Arguments) { $arguments += (' ' + $Item.Arguments) }
    $null = Invoke-NtlikeProcess -FilePath $msiexec -ArgumentList $arguments -SuccessExitCodes $Item.SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes
}

function Install-NtlikeMsix {
    # SYSTEM ou administrateur élevé : provisionnement (enregistré pour chaque utilisateur à sa prochaine ouverture
    # de session). Sinon : installation pour l'utilisateur courant. Dépendances : autres paquets du dossier et du
    # sous-dossier Dependencies ; licence : fichier *license*.xml du dossier (sinon -SkipLicense).
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $folder = Split-Path -Parent $Path
    $extensions = @('.appx', '.msix', '.appxbundle', '.msixbundle')
    $dependencies = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue)) {
        if (($file.FullName -ne $Path) -and ($extensions -contains $file.Extension.ToLowerInvariant())) { $dependencies += $file.FullName }
    }

    $dependencyFolder = Join-Path $folder 'Dependencies'
    if (Test-Path -LiteralPath $dependencyFolder -PathType Container) {
        foreach ($file in @(Get-ChildItem -LiteralPath $dependencyFolder -File -Recurse -ErrorAction SilentlyContinue)) {
            if ($extensions -contains $file.Extension.ToLowerInvariant()) { $dependencies += $file.FullName }
        }
    }

    $license = @(Get-ChildItem -LiteralPath $folder -File -Filter '*.xml' -ErrorAction SilentlyContinue | Where-Object { $_.Name -like '*license*' }) | Select-Object -First 1
    $provision = ($script:NtlikeContext -eq 'System') -or ($script:NtlikeContext -eq 'Deferred') -or (($script:NtlikeContext -eq 'FirstLogon') -and (Test-NtlikeElevated))
    if ($provision) {
        $parameters = @{ Online = $true; PackagePath = $Path }
        if ($dependencies.Count -gt 0) { $parameters.DependencyPackagePath = $dependencies }
        if ($license) { $parameters.LicensePath = $license.FullName } else { $parameters.SkipLicense = $true }
        $null = Add-AppxProvisionedPackage @parameters
        Write-NtlikeLog -Message 'Paquet provisionné : il sera enregistré pour chaque utilisateur à sa prochaine ouverture de session.'
    }
    else {
        $parameters = @{ Path = $Path }
        if ($dependencies.Count -gt 0) { $parameters.DependencyPath = $dependencies }
        Add-AppxPackage @parameters
        Write-NtlikeLog -Message 'Paquet installé pour l''utilisateur courant.'
    }
}

function Install-NtlikeSoftware {
    <#
    .SYNOPSIS
        Installe un logiciel décrit par sa table générée (voir l'en-tête de cette bibliothèque).
    #>
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    Write-NtlikeLog -Message ('Logiciel : {0} ({1})' -f $Item.Name, $Item.Kind)
    if ($Item.NeedsNetwork -and ($script:NtlikeNetworkAvailable -eq $false) -and $Item.Deferrable) {
        Request-NtlikeDeferral -Item $Item -Reason 'réseau indisponible'
        return
    }

    if ($Item.Kind -eq 'Winget') {
        Install-NtlikeWingetPackage -Item $Item
        return
    }

    if ($Item.Kind -eq 'Chocolatey') {
        Install-NtlikeChocolateyPackage -Item $Item
        return
    }

    $path = Get-NtlikeSoftwareFile -Item $Item
    try {
        $workingDirectory = $null
        if ($path) { $workingDirectory = Split-Path -Parent $path }
        switch ($Item.Kind) {
            'Msi' {
                Install-NtlikeMsi -Item $Item -Path $path
            }
            'Exe' {
                $null = Invoke-NtlikeProcess -FilePath $path -ArgumentList $Item.Arguments -SuccessExitCodes $Item.SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory $workingDirectory
            }
            'Msix' {
                Install-NtlikeMsix -Item $Item -Path $path
            }
            'PowerShell' {
                $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $path
                if ($Item.Arguments) { $arguments += (' ' + $Item.Arguments) }
                $null = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList $arguments -SuccessExitCodes $Item.SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory $workingDirectory -RetryExitCodes @()
            }
            'Command' {
                $line = $Item.Arguments
                if ($path) {
                    $line = '"{0}"' -f $path
                    if ($Item.Arguments) { $line += (' ' + $Item.Arguments) }
                }

                $cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
                $parameters = @{
                    FilePath = $cmd
                    ArgumentList = ('/d /s /c "{0}"' -f $line)
                    SuccessExitCodes = $Item.SuccessExitCodes
                    TimeoutMinutes = $Item.TimeoutMinutes
                    RetryExitCodes = @()
                }
                if ($workingDirectory) { $parameters.WorkingDirectory = $workingDirectory }
                $null = Invoke-NtlikeProcess @parameters
            }
            default {
                throw ('Type de logiciel inconnu : {0}' -f $Item.Kind)
            }
        }
    }
    finally {
        if ($Item.Url -and $path -and ((Get-NtlikeDownloadRoot) -ne $NtlikeRoot)) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
    }
}

function Invoke-NtlikeScriptItem {
    <#
    .SYNOPSIS
        Exécute un script personnalisé (.ps1 ou .cmd) dans un processus distinct ; codes acceptés : 0 et 3010 (redémarrage).
    #>
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    $path = Join-Path $NtlikeRoot $Item.File
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw ('Script introuvable : {0}' -f $path)
    }

    try {
        if ($Item.Kind -eq 'Cmd') {
            $line = '"{0}"' -f $path
            if ($Item.Arguments) { $line += (' ' + $Item.Arguments) }
            $file = Join-Path $env:SystemRoot 'System32\cmd.exe'
            $arguments = '/d /s /c "{0}"' -f $line
        }
        else {
            $file = Get-NtlikePowerShellPath
            $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $path
            if ($Item.Arguments) { $arguments += (' ' + $Item.Arguments) }
        }

        $null = Invoke-NtlikeProcess -FilePath $file -ArgumentList $arguments -SuccessExitCodes @(0, 3010) -TimeoutMinutes $Item.TimeoutMinutes -RetryExitCodes @() -WorkingDirectory (Split-Path -Parent $path)
    }
    finally {
        if ($Item.RemoveAfterRun) { Remove-NtlikePath -Path $path }
    }
}
