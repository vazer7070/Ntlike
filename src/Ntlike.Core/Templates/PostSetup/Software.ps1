# =============================================================================
# Bibliothèque NTLike de post-installation : logiciels et scripts (Windows PowerShell 4.0 et suivants).
#
# Chaque logiciel est décrit par une table générée ($script:NtlikeSoftware['NN-nom']) :
#   Key, Name, Kind (Msi, Exe, Msix, Winget, Chocolatey, PowerShell, Command, Registry), Folder (relatif à
#   $NtlikeRoot), File, Url, DisplayUrl, Arguments, PackageId, Version, SuccessExitCodes,
#   TimeoutMinutes, Sha256, NeedsNetwork, Deferrable, Embedded (récupéré à la construction), RegistryView,
#   WorkingDirectory, SecretFile, Conditions, Detection.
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

function Get-NtlikeItemArguments {
    <#
    .SYNOPSIS
        Arguments complets d'un élément : le contenu de son fichier secret remplace {secret}, ou s'ajoute à la fin. L'appelant
        les transmet à Invoke-NtlikeProcess avec -SensitiveArguments si $Item.SecretFile est renseigné.
    #>
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [string]$Text = $Item.Arguments
    )

    if (-not $Item.SecretFile) { return $Text }
    $path = Join-Path $NtlikeRoot $Item.SecretFile
    try { $secret = [System.IO.File]::ReadAllText($path) }
    catch { throw ('Arguments secrets illisibles ({0}) : ils sont réservés aux administrateurs.' -f $_.Exception.GetType().Name) }
    $script:NtlikeItemSecret = $secret
    if ($Text -and $Text.Contains('{secret}')) { return $Text.Replace('{secret}', $secret) }
    if ($Text -and $secret) { return ($Text + ' ' + $secret) }
    return ($Text + $secret)
}

# Lanceur d'un script PowerShell aux arguments secrets. Windows PowerShell écrit toujours sa ligne de commande dans le journal
# « Windows PowerShell » (événements 400, 403 et 600) : elle ne nomme que ce lanceur, qui lit le secret puis appelle le script comme
# le ferait « -File » : mêmes règles de découpe, noms de paramètres, code de sortie.
$script:NtlikeLauncherText = @'
$ErrorActionPreference = 'Stop'
$ntlSecret = [System.IO.File]::ReadAllText($ntlSecretFile)
if ($ntlText.Contains('{secret}')) { $ntlText = $ntlText.Replace('{secret}', $ntlSecret) } else { $ntlText += ' ' + $ntlSecret }

$ntlTokens = New-Object 'System.Collections.Generic.List[string]'
$ntlToken = New-Object System.Text.StringBuilder
$ntlQuoted = $false
$ntlStarted = $false
for ($ntlIndex = 0; $ntlIndex -lt $ntlText.Length; $ntlIndex++) {
    $ntlChar = $ntlText[$ntlIndex]
    if (($ntlChar -eq '\') -or ($ntlChar -eq '"')) {
        $ntlStarted = $true
        $ntlSlashes = 0
        while (($ntlIndex -lt $ntlText.Length) -and ($ntlText[$ntlIndex] -eq '\')) { $ntlSlashes++; $ntlIndex++ }
        if (($ntlIndex -ge $ntlText.Length) -or ($ntlText[$ntlIndex] -ne '"')) {
            [void]$ntlToken.Append('\', $ntlSlashes)
            $ntlIndex--
        }
        else {
            [void]$ntlToken.Append('\', [int][Math]::Floor($ntlSlashes / 2))
            if ($ntlSlashes % 2) { [void]$ntlToken.Append('"') }
            elseif ($ntlQuoted -and ($ntlIndex + 1 -lt $ntlText.Length) -and ($ntlText[$ntlIndex + 1] -eq '"')) { [void]$ntlToken.Append('"'); $ntlIndex++ }
            else { $ntlQuoted = -not $ntlQuoted }
        }
    }
    elseif ((-not $ntlQuoted) -and (($ntlChar -eq ' ') -or ($ntlChar -eq "`t"))) {
        if ($ntlStarted) { $ntlTokens.Add($ntlToken.ToString()); [void]$ntlToken.Clear(); $ntlStarted = $false }
    }
    else {
        [void]$ntlToken.Append($ntlChar)
        $ntlStarted = $true
    }
}
if ($ntlStarted) { $ntlTokens.Add($ntlToken.ToString()) }

$ntlCommand = $ExecutionContext.InvokeCommand.GetCommand($ntlTarget, [System.Management.Automation.CommandTypes]::ExternalScript)
$ntlNamed = @{}
$ntlValues = New-Object 'System.Collections.Generic.List[object]'
$ntlDeclared = ($null -ne $ntlCommand.Parameters) -and ($ntlCommand.Parameters.Count -gt 0)
for ($ntlIndex = 0; $ntlIndex -lt $ntlTokens.Count; $ntlIndex++) {
    $ntlItem = $ntlTokens[$ntlIndex]
    $ntlParameter = $null
    if ($ntlDeclared -and ($ntlItem.Length -gt 1) -and ($ntlItem[0] -eq '-')) {
        $ntlName, $ntlValue = $ntlItem.Substring(1).Split([char[]]':', 2)
        try { $ntlParameter = $ntlCommand.ResolveParameter($ntlName) } catch { }
    }

    if ($null -eq $ntlParameter) { $ntlValues.Add($ntlItem) }
    elseif ($ntlValue) {
        if (@('$true', '$false') -contains $ntlValue) { $ntlValue = ($ntlValue -eq '$true') }
        $ntlNamed[$ntlParameter.Name] = $ntlValue
    }
    elseif ($ntlParameter.SwitchParameter) { $ntlNamed[$ntlParameter.Name] = $true }
    else {
        $ntlIndex++
        if ($ntlIndex -ge $ntlTokens.Count) { throw ('Valeur absente : -{0}' -f $ntlParameter.Name) }
        $ntlNamed[$ntlParameter.Name] = $ntlTokens[$ntlIndex]
    }
}

$ntlSecret = $ntlText = $ntlTokens = $ntlToken = $ntlItem = $ntlValue = $null
$ErrorActionPreference = 'Continue'
$global:LASTEXITCODE = 0
. $ntlTarget @ntlNamed @ntlValues
if ($?) { exit 0 }
exit $LASTEXITCODE
'@

function New-NtlikeSecretLauncher {
    # Écrit le lanceur d'un script aux arguments secrets ; il ne contient que leur emplacement.
    param([Parameter(Mandatory = $true)][hashtable]$Item, [Parameter(Mandatory = $true)][string]$Path)

    # Un secret illisible est signalé ici, avec sa raison.
    $null = Get-NtlikeItemArguments -Item $Item
    $text = ''
    foreach ($pair in @(@('ntlTarget', $Path), @('ntlSecretFile', (Join-Path $NtlikeRoot $Item.SecretFile)), @('ntlText', [string]$Item.Arguments))) {
        $text += "`${0} = {1}`r`n" -f $pair[0], (ConvertTo-NtlikeQuoted -Text $pair[1])
    }

    $launcher = Join-Path $env:TEMP ('ntlike-{0}.ps1' -f [Guid]::NewGuid().ToString('N'))
    [System.IO.File]::WriteAllText($launcher, $text + $script:NtlikeLauncherText, $script:NtlikeUtf8Bom)
    return $launcher
}

function Invoke-NtlikePowerShellFile {
    # Exécute un .ps1 avec ses arguments dans un processus distinct.
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Path,
        [int[]]$SuccessExitCodes,
        [string]$WorkingDirectory
    )

    $file = $Path
    if ($Item.SecretFile) { $file = New-NtlikeSecretLauncher -Item $Item -Path $Path }
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $file
    if ($Item.Arguments -and (-not $Item.SecretFile)) { $arguments += (' ' + $Item.Arguments) }
    try {
        $null = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList $arguments -SuccessExitCodes $SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory $WorkingDirectory -RetryExitCodes @() -SensitiveArguments:([bool]$Item.SecretFile)
    }
    finally {
        if ($Item.SecretFile) { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
    }
}

function Remove-NtlikeSecretFile {
    # Un élément terminé n'a plus besoin de son secret ; reporté, il le garde. Phase de chaque utilisateur : le suivant s'en sert.
    param([Parameter(Mandatory = $true)][hashtable]$Item)
    $script:NtlikeItemSecret = $null
    if ((-not $Item.SecretFile) -or ($script:NtlikeContext -eq 'User')) { return }
    if ($script:NtlikeCurrentStep -and ($script:NtlikeCurrentStep.Status -eq 'Deferred')) { return }
    Remove-NtlikePath -Path (Join-Path $NtlikeRoot $Item.SecretFile)
}

function Get-NtlikeWorkingDirectory {
    # Dossier de travail : celui de l'élément (relatif au dossier du fichier), sinon le dossier du fichier.
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [string]$Default
    )

    if (-not $Item.WorkingDirectory) { return $Default }
    $path = [Environment]::ExpandEnvironmentVariables($Item.WorkingDirectory)
    if (-not [System.IO.Path]::IsPathRooted($path)) {
        $base = $Default
        if (-not $base) { $base = $NtlikeRoot }
        $path = Join-Path $base $path
    }

    if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw ('Dossier de travail introuvable : {0}' -f $path) }
    return $path
}

function Import-NtlikeRegFile {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $reg = Join-Path $env:SystemRoot 'System32\reg.exe'
    $null = Invoke-NtlikeProcess -FilePath $reg -ArgumentList ('import "{0}" /reg:{1}' -f $Path, $Item.RegistryView) -SuccessExitCodes @(0) -RetryExitCodes @() -TimeoutMinutes $Item.TimeoutMinutes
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

    if ($Item.Arguments -or $Item.SecretFile) {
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
    $arguments = ''
    if ($Item.Version) { $arguments += (' --version "{0}"' -f $Item.Version) }
    $extra = Get-NtlikeItemArguments -Item $Item
    if ($extra) { $arguments += (' ' + $extra) }

    # Une portée donnée dans les arguments l'emporte.
    $scope = ''
    if ($extra -notmatch '(^|\s)--scope([\s=]|$)') {
        $scope = ' --scope machine'
        if ($script:NtlikeContext -eq 'User') { $scope = ' --scope user' }
    }

    $delays = @(30, 60, 120)
    $attempt = 0
    while ($true) {
        $command = 'install --id {0} --exact --source winget{1} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' -f $Item.PackageId, $scope
        $code = Invoke-NtlikeProcess -FilePath $winget -ArgumentList ($command + $arguments) -WorkingDirectory (Get-NtlikeWorkingDirectory -Item $Item -Default (Split-Path -Parent $winget)) -SuccessExitCodes @() -RetryExitCodes @() -TimeoutMinutes $Item.TimeoutMinutes -NoThrow -SensitiveArguments:([bool]$Item.SecretFile)
        $result = Get-NtlikeWingetResult -ExitCode $code -SuccessExitCodes $Item.SuccessExitCodes -VersionPinned:([bool]$Item.Version)
        $text = Get-NtlikeWingetCodeText -ExitCode $code
        if ($result -eq 'Success') {
            Write-NtlikeLog -Message ('Paquet installé : {0}' -f $Item.PackageId)
            return
        }

        if ($result -eq 'Present') {
            Set-NtlikeStepStatus -Status 'Skipped' -Message 'déjà présent'
            Write-NtlikeLog -Message ('Paquet déjà présent : {0} ({1})' -f $Item.PackageId, $text)
            return
        }

        if ($result -eq 'Reboot') {
            Request-NtlikeReboot -Reason ('{0} : {1}' -f $Item.Name, $text)
            return
        }

        if ($result -eq 'Downgrade') {
            Set-NtlikeStepStatus -Status 'Skipped' -Message 'version plus récente déjà présente'
            Write-NtlikeLog -Message ('Une version plus récente de {0} est déjà installée ({1}).' -f $Item.PackageId, $text) -Level Warning
            return
        }

        if ($result -eq 'Unconfirmed') {
            $script:NtlikeFailedExitCode = $code
            throw ('winget : une version de {0} est déjà installée, mais la version {1} demandée n''est pas confirmée ({2}).' -f $Item.PackageId, $Item.Version, $text)
        }

        if (($result -eq 'Transient') -and ($attempt -lt $delays.Count)) {
            Write-NtlikeLog -Message ('winget : erreur temporaire {0} ; nouvelle tentative dans {1} s.' -f $text, $delays[$attempt]) -Level Warning
            Start-Sleep -Seconds $delays[$attempt]
            $attempt++
            continue
        }

        if (($code -eq -1978335216) -and $scope) {
            Write-NtlikeLog -Message ('winget : aucun installateur avec{0} (portée souvent absente du manifeste) ; nouvel essai sans cette option.' -f $scope)
            $scope = ''
            continue
        }

        $script:NtlikeFailedExitCode = $code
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
    $extra = Get-NtlikeItemArguments -Item $Item
    if ($extra) { $arguments += (' ' + $extra) }
    $null = Invoke-NtlikeProcess -FilePath $choco -ArgumentList $arguments -SuccessExitCodes $Item.SuccessExitCodes -RetryExitCodes @() -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory (Get-NtlikeWorkingDirectory -Item $Item) -SensitiveArguments:([bool]$Item.SecretFile)
}

function Test-NtlikeMachineScope {
    # SYSTEM ou administrateur élevé : installé pour tous les utilisateurs. Sinon : pour l'utilisateur courant.
    if (($script:NtlikeContext -eq 'System') -or ($script:NtlikeContext -eq 'Deferred')) { return $true }
    return (($script:NtlikeContext -eq 'FirstLogon') -and (Test-NtlikeElevated))
}

function Get-NtlikeDownloadRoot {
    # Les téléchargements vont sous $NtlikeRoot en SYSTEM, sous %LOCALAPPDATA%\NTLike sinon.
    if (Test-NtlikeMachineScope) { return $NtlikeRoot }
    if ($env:LOCALAPPDATA) { return (Join-Path $env:LOCALAPPDATA 'NTLike') }
    return (Join-Path $env:TEMP 'NTLike')
}

function Get-NtlikeSoftwareFile {
    # Chemin de l'installateur : fichier copié dans l'image ou téléchargé (https) ; vérifie l'empreinte SHA-256.
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    if (-not $Item.File) { return $null }
    $copied = Join-Path (Join-Path $NtlikeRoot $Item.Folder) $Item.File
    if ($Item.Embedded -and (-not (Test-Path -LiteralPath $copied -PathType Leaf))) {
        Write-NtlikeLog -Message 'Installateur non récupéré à la construction : il est téléchargé.' -Level Warning
    }

    if ($Item.Url -and (-not ($Item.Embedded -and (Test-Path -LiteralPath $copied -PathType Leaf)))) {
        $path = Join-Path (Join-Path (Get-NtlikeDownloadRoot) $Item.Folder) $Item.File
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Get-NtlikeFile -Uri $Item.Url -OutFile $path -DisplayUri $Item.DisplayUrl
        }
    }
    else {
        $path = $copied
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw ('Installateur introuvable : {0}' -f $path)
        }
    }

    if ($Item.Sha256) { Assert-NtlikeFileHash -Path $path -Sha256 $Item.Sha256 }
    return $path
}

function Test-NtlikeOneUserPackage {
    # Paquet fait pour un seul utilisateur : sans ALLUSERS dans sa table Property, et dit installable sans élévation (bit 3 du « Word
    # Count » de son résumé). Un paquet qui ne se lit pas est pour tous.
    param([Parameter(Mandatory = $true)][string]$Path)

    $held = New-Object System.Collections.ArrayList
    $call = {
        param($Target, [string]$Member, [string]$Kind, [object[]]$Values)
        $result = $Target.GetType().InvokeMember($Member, $Kind, $null, $Target, $Values)
        if ($null -ne $result -and [System.Runtime.InteropServices.Marshal]::IsComObject($result)) { [void]$held.Add($result) }
        return $result
    }
    try {
        $installer = New-Object -ComObject 'WindowsInstaller.Installer'
        [void]$held.Add($installer)
        $database = & $call $installer 'OpenDatabase' 'InvokeMethod' @($Path, 0)
        $summary = & $call $database 'SummaryInformation' 'GetProperty' @(0)
        if (([int](& $call $summary 'Property' 'GetProperty' @(15)) -band 8) -eq 0) { return $false }
        $view = & $call $database 'OpenView' 'InvokeMethod' @('SELECT `Value` FROM `Property` WHERE `Property` = ''ALLUSERS''')
        $null = & $call $view 'Execute' 'InvokeMethod' $null
        return ($null -eq (& $call $view 'Fetch' 'InvokeMethod' $null))
    }
    catch { return $false }
    finally {
        # msiexec ouvre ensuite le même fichier.
        for ($i = $held.Count - 1; $i -ge 0; $i--) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($held[$i]) }
    }
}

function Install-NtlikeMsi {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $msiexec = Join-Path $env:SystemRoot 'System32\msiexec.exe'
    $verb = '/i'
    if ([System.IO.Path]::GetExtension($Path) -eq '.msp') { $verb = '/p' }
    $arguments = '{0} "{1}" /qn /norestart' -f $verb, $Path
    if ($Item.SecretFile) {
        # Le journal de Windows Installer recopie la ligne de commande et chaque propriété.
        Write-NtlikeLog -Message 'Arguments secrets : pas de journal Windows Installer.'
    }
    else {
        $arguments += (' /l*v "{0}"' -f (Join-Path $NtlikeLogDir ('msi-{0}.log' -f $Item.Key)))
    }

    $extra = Get-NtlikeItemArguments -Item $Item
    # Sans ALLUSERS, Windows Installer n'installe que pour le compte qui l'appelle : SYSTEM, que personne n'ouvre, ou le premier administrateur.
    # Dans une session, un paquet fait pour un seul utilisateur s'installe pour elle.
    if (($verb -eq '/i') -and (Test-NtlikeMachineScope) -and ($extra -notmatch '(^|\s)(ALLUSERS|MSIINSTALLPERUSER)\s*=') -and
        (($script:NtlikeContext -ne 'FirstLogon') -or (-not (Test-NtlikeOneUserPackage -Path $Path)))) { $arguments += ' ALLUSERS=1' }
    if ($extra) { $arguments += (' ' + $extra) }
    $null = Invoke-NtlikeProcess -FilePath $msiexec -ArgumentList $arguments -SuccessExitCodes $Item.SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory (Get-NtlikeWorkingDirectory -Item $Item) -SensitiveArguments:([bool]$Item.SecretFile)
}

function Install-NtlikeMsix {
    # Pour tous : provisionnement (enregistré pour chaque utilisateur à sa prochaine ouverture de session). Sinon :
    # installation pour l'utilisateur courant. Dépendances : autres paquets du dossier et du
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
    if (Test-NtlikeMachineScope) {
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

function Install-NtlikeEmbeddedPackage {
    <#
    .SYNOPSIS
        Installe sans winget un paquet récupéré à la construction (ntlike-package.json) : dépendances, puis installateur.
    #>
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Description
    )

    $folder = Split-Path -Parent $Description
    $package = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($Description))
    if ($package.id -ne $Item.PackageId) { throw ('Paquet intégré inattendu : {0} au lieu de {1}.' -f $package.id, $Item.PackageId) }
    Write-NtlikeLog -Message ('Paquet {0} {1}, récupéré à la construction.' -f $package.id, $package.version)

    # Contrôler tout le paquet avant de modifier le poste en installant la première dépendance.
    $hasMain = $false
    foreach ($installer in @($package.installers)) {
        if ($installer.main -isnot [bool]) { throw 'Indicateur d''installateur principal incorrect.' }
        if ($installer.main) { $hasMain = $true }
        if ($installer.kind -notin @('Msi', 'Msix', 'Exe')) { throw ('Type d''installateur inconnu : {0}' -f $installer.kind) }
        if ([string]::IsNullOrWhiteSpace($installer.file) -or $installer.file -match '^[\\/]|:|(^|[\\/])\.\.?([\\/]|$)') {
            throw ('Chemin d''installateur incorrect : {0}' -f $installer.file)
        }
        $path = Join-Path $folder $installer.file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw ('Installateur introuvable : {0}' -f $path) }
        if ((Get-Item -LiteralPath $path -Force -ErrorAction Stop).Length -eq 0) { throw ('Installateur vide : {0}' -f $path) }
        if ($installer.sha256) { Assert-NtlikeFileHash -Path $path -Sha256 $installer.sha256 }
    }

    if (-not $hasMain) { throw ('Paquet sans installateur principal : {0}' -f $package.id) }

    foreach ($installer in @($package.installers)) {
        $path = Join-Path $folder $installer.file
        $reboot = @($installer.rebootExitCodes | ForEach-Object { [int]$_ })
        $codes = @(0, 3010, 1641) + @($installer.successExitCodes | ForEach-Object { [int]$_ }) + $reboot
        $part = @{ Key = $Item.Key; Name = $Item.Name; Arguments = [string]$installer.arguments; TimeoutMinutes = $Item.TimeoutMinutes; SecretFile = $null; WorkingDirectory = $null }
        if ($installer.main) {
            $codes += @($Item.SuccessExitCodes)
            $part.SecretFile = $Item.SecretFile
            $part.WorkingDirectory = $Item.WorkingDirectory
        }
        else {
            $part.Key = '{0}-{1}' -f $Item.Key, ([System.IO.Path]::GetFileNameWithoutExtension($path) -replace '[^A-Za-z0-9._-]', '_')
        }

        $part.SuccessExitCodes = @($codes | Select-Object -Unique)
        switch ($installer.kind) {
            'Msi' { Install-NtlikeMsi -Item $part -Path $path }
            'Msix' { Install-NtlikeMsix -Item $part -Path $path }
            default {
                $code = Invoke-NtlikeProcess -FilePath $path -ArgumentList (Get-NtlikeItemArguments -Item $part) -SuccessExitCodes $part.SuccessExitCodes -TimeoutMinutes $part.TimeoutMinutes -WorkingDirectory (Get-NtlikeWorkingDirectory -Item $part -Default (Split-Path -Parent $path)) -SensitiveArguments:([bool]$part.SecretFile)
                if (($reboot -contains $code) -and (@(3010, 1641) -notcontains $code)) { Request-NtlikeReboot -Reason ('{0} a renvoyé {1}' -f $Item.Name, $code) }
            }
        }
    }
}

function Install-NtlikeSoftware {
    <#
    .SYNOPSIS
        Installe un logiciel décrit par sa table générée (voir l'en-tête de cette bibliothèque), si ses conditions sont
        remplies et s'il n'est pas déjà présent ; vérifie ensuite sa présence.
    #>
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    Write-NtlikeLog -Message ('Logiciel : {0} ({1})' -f $Item.Name, $Item.Kind)
    try {
        if (-not (Test-NtlikeConditions -Item $Item)) { return }
        if ($Item.Detection -and (Test-NtlikeDetection -Detection $Item.Detection)) {
            Set-NtlikeStepStatus -Status 'Skipped' -Message 'déjà présent'
            Write-NtlikeLog -Message 'Ignoré : le logiciel est déjà présent.'
            return
        }

        if ($Item.NeedsNetwork -and ($script:NtlikeNetworkAvailable -eq $false) -and $Item.Deferrable) {
            Request-NtlikeDeferral -Item $Item -Reason 'réseau indisponible'
            return
        }

        Invoke-NtlikeSoftwareInstaller -Item $Item
        if (-not $Item.Detection) { return }
        if ($script:NtlikeCurrentStep -and ($script:NtlikeCurrentStep.Status -eq 'Deferred')) { return }
        if (-not (Test-NtlikeDetection -Detection $Item.Detection)) { throw 'Installation terminée, mais le logiciel n''est pas détecté.' }
        Write-NtlikeLog -Message 'Le logiciel est détecté.'
    }
    finally {
        Remove-NtlikeSecretFile -Item $Item
    }
}

function Invoke-NtlikeSoftwareInstaller {
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    if ($Item.Kind -eq 'Winget') {
        $description = Join-Path (Join-Path $NtlikeRoot $Item.Folder) 'ntlike-package.json'
        if ($Item.Embedded -and (Test-Path -LiteralPath $description -PathType Leaf)) {
            Install-NtlikeEmbeddedPackage -Item $Item -Description $description
            return
        }

        if ($Item.Embedded) { Write-NtlikeLog -Message 'Paquet non récupéré à la construction : winget le télécharge.' -Level Warning }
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
        $workingDirectory = Get-NtlikeWorkingDirectory -Item $Item -Default $workingDirectory
        $given = $null
        if (@('Exe', 'Command') -contains $Item.Kind) { $given = Get-NtlikeItemArguments -Item $Item }
        $secret = [bool]$Item.SecretFile
        switch ($Item.Kind) {
            'Msi' {
                Install-NtlikeMsi -Item $Item -Path $path
            }
            'Exe' {
                $null = Invoke-NtlikeProcess -FilePath $path -ArgumentList $given -SuccessExitCodes $Item.SuccessExitCodes -TimeoutMinutes $Item.TimeoutMinutes -WorkingDirectory $workingDirectory -SensitiveArguments:$secret
            }
            'Msix' {
                Install-NtlikeMsix -Item $Item -Path $path
            }
            'Registry' {
                Import-NtlikeRegFile -Item $Item -Path $path
            }
            'PowerShell' {
                Invoke-NtlikePowerShellFile -Item $Item -Path $path -SuccessExitCodes $Item.SuccessExitCodes -WorkingDirectory $workingDirectory
            }
            'Command' {
                $line = $given
                if ($path) {
                    $line = '"{0}"' -f $path
                    if ($given) { $line += (' ' + $given) }
                }

                $cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
                $parameters = @{
                    FilePath = $cmd
                    ArgumentList = ('/d /s /c "{0}"' -f $line)
                    SuccessExitCodes = $Item.SuccessExitCodes
                    TimeoutMinutes = $Item.TimeoutMinutes
                    RetryExitCodes = @()
                    SensitiveArguments = $secret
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
        $downloaded = Join-Path (Get-NtlikeDownloadRoot) $Item.Folder
        if ($Item.Url -and $path -and ((Get-NtlikeDownloadRoot) -ne $NtlikeRoot) -and ((Split-Path -Parent $path) -eq $downloaded)) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
    }
}

function Invoke-NtlikeScriptItem {
    <#
    .SYNOPSIS
        Exécute un script personnalisé (.ps1 ou .cmd) dans un processus distinct, ou importe un fichier .reg, si ses
        conditions sont remplies ; codes acceptés : 0, 3010 et 1641 (redémarrage).
    #>
    param([Parameter(Mandatory = $true)][hashtable]$Item)

    $path = Join-Path $NtlikeRoot $Item.File
    try {
        if (-not (Test-NtlikeConditions -Item $Item)) { return }
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw ('Script introuvable : {0}' -f $path)
        }

        if ($Item.Kind -eq 'Registry') {
            Import-NtlikeRegFile -Item $Item -Path $path
            return
        }

        # Les arguments d'un script sensible le sont aussi.
        if ($script:NtlikeSensitiveDepth -gt 0) { $script:NtlikeItemSecret = $Item.Arguments }
        $directory = Get-NtlikeWorkingDirectory -Item $Item -Default (Split-Path -Parent $path)
        if ($Item.Kind -ne 'Cmd') {
            Invoke-NtlikePowerShellFile -Item $Item -Path $path -SuccessExitCodes @(0, 3010, 1641) -WorkingDirectory $directory
            return
        }

        $given = Get-NtlikeItemArguments -Item $Item
        $line = '"{0}"' -f $path
        if ($given) { $line += (' ' + $given) }
        $null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList ('/d /s /c "{0}"' -f $line) -SuccessExitCodes @(0, 3010, 1641) -TimeoutMinutes $Item.TimeoutMinutes -RetryExitCodes @() -WorkingDirectory $directory -SensitiveArguments:([bool]$Item.SecretFile)
    }
    finally {
        if ($Item.RemoveAfterRun) { Remove-NtlikePath -Path $path }
        Remove-NtlikeSecretFile -Item $Item
    }
}
