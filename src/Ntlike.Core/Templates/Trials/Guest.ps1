# --- Contrôle d'un Windows installé, de l'intérieur (essai de NTLike, Windows PowerShell 4.0 et suivants) ---
# Lit seulement ; le rapport de l'ordinateur s'écrit dans son dossier de journaux, comme d'habitude.
param([switch]$Quick)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }

$NtlErrors = New-Object System.Collections.ArrayList
$NtlPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

function Read-NtlPart {
    # Une lecture qui échoue est dite, et n'empêche pas les autres.
    param([string]$Name, [scriptblock]$Block)
    try { return (& $Block) }
    catch { $null = $NtlErrors.Add($Name + ' : ' + ((([string]$_.Exception.Message) -replace '\s+', ' ').Trim())); return $null }
}

function Get-NtlRegistry {
    param([string]$Key, [string]$Name)
    return [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\' + $Key, $Name, $null)
}

function Get-NtlAccounts {
    # Le module LocalAccounts date de PowerShell 5.1. Le nom du groupe dépend de la langue.
    $group = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([System.Security.Principal.NTAccount]).Value
    $administrators = @{}
    foreach ($member in @(([ADSI]('WinNT://./' + $group.Substring($group.IndexOf('\') + 1) + ',group')).psbase.Invoke('Members'))) {
        $sid = New-Object System.Security.Principal.SecurityIdentifier ([byte[]]$member.GetType().InvokeMember('objectSid', 'GetProperty', $null, $member, $null)), 0
        $administrators[$sid.Value] = $true
    }
    foreach ($user in @(Get-CimInstance -ClassName Win32_UserAccount -Filter 'LocalAccount=TRUE')) { [ordered]@{ name = [string]$user.Name; enabled = (-not $user.Disabled); administrator = $administrators.ContainsKey([string]$user.SID) } }
}

function Get-NtlEvents {
    # Erreurs du journal Système depuis l'installation, une fois chacune.
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2 } -MaxEvents 400 -ErrorAction SilentlyContinue)
    foreach ($group in @($events | Group-Object -Property ProviderName, Id | Sort-Object -Property Count -Descending | Select-Object -First 15)) {
        $first = $group.Group[0]
        $text = (([string]$first.Message) -replace '\s+', ' ').Trim()
        if ($text.Length -gt 300) { $text = $text.Substring(0, 300) }
        [ordered]@{ source = [string]$first.ProviderName; id = [int]$first.Id; count = [int]$group.Count; message = $text }
    }
}

function Get-NtlLicense {
    $product = Get-CimInstance -ClassName SoftwareLicensingProduct -Filter "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL" | Select-Object -First 1
    if (-not $product) { return [ordered]@{ status = -1; name = '' } }
    return [ordered]@{ status = [int]$product.LicenseStatus; name = [string]$product.Description }
}

function Get-NtlServices {
    foreach ($service in @(Get-CimInstance -ClassName Win32_Service)) {
        # Un service à déclencheur attend le sien : arrêté, il est à sa place.
        $trigger = Test-Path -LiteralPath ('Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\' + $service.Name + '\TriggerInfo')
        $delayed = [int](Get-NtlRegistry -Key ('SYSTEM\CurrentControlSet\Services\' + $service.Name) -Name 'DelayedAutostart')
        [ordered]@{ name = [string]$service.Name; start = [string]$service.StartMode; running = ([string]$service.State -eq 'Running'); waits = ($trigger -or ($delayed -eq 1)); exitCode = [long]$service.ExitCode }
    }
}

function Invoke-NtlScript {
    param([string]$File, [string[]]$Arguments)
    # Avec « Stop », Windows PowerShell 5.1 arrêterait l'appel à la première ligne de la sortie d'erreur, avant le code de sortie.
    $ErrorActionPreference = 'Continue'
    $null = & $NtlPowerShell -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot $File) @Arguments 2>&1
    return $LASTEXITCODE
}

$NtlOs = Get-CimInstance -ClassName Win32_OperatingSystem
$NtlWindows = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$NtlDrive = New-Object System.IO.DriveInfo ($env:SystemDrive + '\')
$facts = [ordered]@{
    name = [string]$env:COMPUTERNAME
    system = [string]$NtlOs.Caption
    edition = [string](Get-NtlRegistry -Key $NtlWindows -Name 'EditionID')
    version = [string]$NtlOs.Version + '.' + [string](Get-NtlRegistry -Key $NtlWindows -Name 'UBR')
    buildId = [string](Get-NtlRegistry -Key 'SOFTWARE\NTLike\Build' -Name 'Id')
    installed = $NtlOs.InstallDate.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    size = [long]$NtlDrive.TotalSize
    free = [long]$NtlDrive.AvailableFreeSpace
}

if (-not $Quick) {
    $facts.userLocale = [string](Read-NtlPart 'Région' { (Get-Culture).Name })
    $facts.systemLocale = [string](Read-NtlPart 'Langue du système' { (Get-WinSystemLocale).Name })
    $facts.timeZone = [string](Read-NtlPart 'Fuseau horaire' { [TimeZoneInfo]::Local.Id })
    $facts.languages = @(Read-NtlPart 'Langues' { $NtlOs.MUILanguages })
    $facts.accounts = @(Read-NtlPart 'Comptes' { Get-NtlAccounts })
    $facts.services = @(Read-NtlPart 'Services' { Get-NtlServices })
    $facts.serviceNames = @(Read-NtlPart 'Noms des services' { [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services').GetSubKeyNames() })
    $facts.license = Read-NtlPart 'Activation' { Get-NtlLicense }
    $facts.events = @(Read-NtlPart 'Journal Système' { Get-NtlEvents })
    $facts.autoLogonPassword = ($null -ne (Get-NtlRegistry -Key ($NtlWindows + '\Winlogon') -Name 'DefaultPassword'))
    $facts.answerFiles = @(foreach ($file in @('Panther\unattend.xml', 'Panther\unattend-original.xml', 'Panther\Unattend\unattend.xml', 'System32\Sysprep\unattend.xml')) { $path = Join-Path $env:SystemRoot $file; if (Test-Path -LiteralPath $path) { $path } })
    $facts.applications = @(Read-NtlPart 'Applications' {
            # Server Core n'a pas d'applications.
            try { Get-AppxPackage -AllUsers | ForEach-Object { [string]$_.Name } | Sort-Object -Unique }
            catch { if ([string](Get-NtlRegistry -Key $NtlWindows -Name 'InstallationType') -ne 'Server Core') { throw } }
        })
    $facts.repeated = @(Read-NtlPart 'Étapes' {
            foreach ($file in @(Get-ChildItem -LiteralPath ([Environment]::ExpandEnvironmentVariables('@@LOGS@@')) -Filter '*.result.json' -File -ErrorAction SilentlyContinue)) {
                @(([System.IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json).steps | Group-Object -Property name | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
            }
        })

    # Secrets d'abord : la suite écrit des journaux.
    $secrets = @{}
    for ($i = 0; ; $i++) {
        $name = [Environment]::GetEnvironmentVariable('NTL_SECRET_NAME_' + $i)
        if (-not $name) { break }
        $secrets[$name] = [Environment]::GetEnvironmentVariable('NTL_SECRET_' + $i)
        [Environment]::SetEnvironmentVariable('NTL_SECRET_' + $i, $null)
    }
    $facts.secretsSearched = $secrets.Count
    if ($secrets.Count -gt 0) {
        # Les fichiers de Windows et des logiciels datent d'avant la construction de l'image. Sans son identité, tout est lu.
        $search = @{ Secrets = $secrets }
        $built = [string](Get-NtlRegistry -Key 'SOFTWARE\NTLike\Build' -Name 'Date') -as [DateTimeOffset]
        if ($built) { $search.Since = @($built.LocalDateTime, [DateTime]::Now.AddHours(-12)) | Sort-Object | Select-Object -First 1 }
        $facts.secrets = @(Read-NtlPart 'Recherche des secrets' { & (Join-Path $PSScriptRoot 'Find-Secrets.ps1') @search | ForEach-Object { [ordered]@{ secret = [string]$_.Secret; place = [string]$_.Lieu; form = [string]$_.Forme } } })
    }
    $secrets = $search = $null

    $comparison = Join-Path $PSScriptRoot 'comparaison.json'
    $code = Read-NtlPart 'Comparaison' { Invoke-NtlScript -File 'Installed.ps1' -Arguments @('-Action', 'Check', '-Output', $comparison) }
    if (Test-Path -LiteralPath $comparison) { $facts.comparison = [System.IO.File]::ReadAllText($comparison) }
    elseif ($null -ne $code) { $null = $NtlErrors.Add('Comparaison : code ' + $code) }

    $report = Join-Path ([Environment]::ExpandEnvironmentVariables('@@LOGS@@')) 'Report.json'
    $before = [DateTime]::UtcNow.AddSeconds(-2)
    $code = Read-NtlPart 'Rapport' { Invoke-NtlScript -File 'Report.ps1' -Arguments @('-Trigger', 'Request') }
    if ((Test-Path -LiteralPath $report) -and ((Get-Item -LiteralPath $report -Force).LastWriteTimeUtc -ge $before)) { $facts.report = [System.IO.File]::ReadAllText($report) }
    elseif ($null -ne $code) { $null = $NtlErrors.Add('Rapport : code ' + $code) }
}

$facts.errors = @($NtlErrors)
[Console]::Out.WriteLine('##ntlike result ' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $facts -Depth 5 -Compress))))
