<#
.SYNOPSIS
  Nom de l'ordinateur sur une vraie machine Windows : carte choisie par chaque règle, adresses ignorées, adresse déposée par FOG, puis
  étape en attente rejouée par le planificateur de tâches et supprimée. L'ordinateur n'est ni renommé ni joint.
.DESCRIPTION
  À lancer en administrateur depuis le dépôt : les fonctions sont celles que NTLike écrit dans l'image, lues par un essai du projet, et
  tournent dans Windows PowerShell 5.1. -NoBuild : le projet est déjà compilé dans la configuration donnée.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $ReportDirectory, [string] $Configuration = 'Debug', [switch] $NoBuild)
. (Join-Path $PSScriptRoot 'Common.ps1')
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$work = Join-Path $env:SystemDrive 'NTLike essai nom'
$hostFile = Join-Path $env:SystemRoot 'Setup\ntlike-fog-host.txt'
$waitTask = 'EssaiAttente'
$writesHost = $false
$utf8Bom = New-Object System.Text.UTF8Encoding $true

# Exécute un texte dans Windows PowerShell 5.1, avec les fonctions de NTLike et un journal ; rend la dernière ligne écrite.
function Invoke-Naming([string] $Text) {
    $path = Join-Path $work 'appel.ps1'
    $prefix = @"
`$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding `$false
`$NtlikeRoot = '$work'
`$NtlikeLogDir = '$work'
`$script:NtlikeWinlogonKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
function Write-NtlikeLog { param([string]`$Message, [string]`$Level = 'Info') [Console]::Out.WriteLine('JOURNAL ' + `$Message) }
function Get-NtlikeSystemAccountName { return (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([System.Security.Principal.NTAccount]).Value }
. '$(Join-Path $work 'nom.ps1')'
. '$(Join-Path $work 'attente.ps1')'
. '$(Join-Path $work 'secrets.ps1')'
"@
    [IO.File]::WriteAllText($path, $prefix + [Environment]::NewLine + $Text, $utf8Bom)
    $lines = @(& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $path 2>&1 | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw ($lines -join [Environment]::NewLine) }
    $lines | Where-Object { $_ -like 'JOURNAL *' } | ForEach-Object { Write-Host "  $($_.Substring(8))" }
    "$($lines | Where-Object { $_ -notlike 'JOURNAL *' } | Select-Object -Last 1)".Trim()
}

try {
    if (Test-Path -LiteralPath $hostFile) { throw "$hostFile existe déjà : essai prévu pour un ordinateur jetable." }
    New-Item -ItemType Directory -Force -Path $work | Out-Null

    Write-Section 'Fonctions de NTLike'
    $env:NTLIKE_WRITE_NAMING_SCRIPTS = $work
    $project = Join-Path $root 'tests/Ntlike.Core.Tests/Ntlike.Core.Tests.csproj'
    $code = Invoke-Logged 'dotnet' (@('test', $project, '--nologo', '-c', $Configuration, '--filter', 'FullyQualifiedName~NamingScripts_AreWrittenForTheEndToEndTest') + @(if ($NoBuild) { '--no-build' })) -Quiet
    if ($code -ne 0 -or -not (Test-Path (Join-Path $work 'nom.ps1'))) { throw "Fonctions non écrites (code $code)." }

    Write-Section 'Cartes réseau'
    # Même choix, fait autrement : commandes Net* au lieu des classes Win32.
    $cards = @(Get-NetAdapter -Physical -IncludeHidden | Where-Object { $_.PnPDeviceID -notmatch '^(ROOT|SWD|BTH)\\' -and ($_.MacAddress -replace '[^0-9A-F]') -match '^[0-9A-F]{12}$' } | ForEach-Object {
        [pscustomobject]@{
            Adresse = $_.MacAddress -replace '[^0-9A-F]'
            Integree = $_.PnPDeviceID -notlike 'USB\*'
            Filaire = $_.NdisPhysicalMedium -notin 1, 8, 9, 10, 12
            Connectee = $_.Status -eq 'Up'
            Nom = $_.InterfaceDescription
        }
    })
    $cards | Format-Table | Out-String | Write-Host
    if (-not $cards) { throw 'Aucune carte réseau physique.' }
    $rules = [ordered]@{
        BuiltInWiredFirst = $cards
        BuiltInWiredOnly = @($cards | Where-Object { $_.Integree -and $_.Filaire })
        AnyConnected = @($cards | Where-Object Connectee)
    }
    foreach ($rule in $rules.Keys) {
        $actual = Invoke-Naming "Get-NtlikeReferenceAddress -Rule $rule"
        # Plusieurs cartes du même rang : l'ordre de Windows tranche, toutes conviennent.
        $best = @($rules[$rule] | Group-Object { '{0}{1}{2}' -f [int]$_.Integree, [int]$_.Filaire, [int]$_.Connectee } | Sort-Object Name -Descending | Select-Object -First 1).Group.Adresse
        Confirm-That "Carte de la règle $rule" { if ($actual -in @($best) -or (-not $best -and -not $actual)) { $true } else { "attendu $($best -join ' ou '), obtenu « $actual »" } } $actual
    }

    $first = Invoke-Naming 'Get-NtlikeReferenceAddress'
    Confirm-Equal 'Nom calculé' "UC$first" (Invoke-Naming "Get-NtlikeComputerNameFromPattern -Pattern 'UC{MAC:12}'")
    $all = ($cards.Adresse | Select-Object -Unique | ForEach-Object { "'$($_.Substring(0, 6))'" }) -join ', '
    Confirm-Equal 'Toutes les cartes ignorées, sans nom de repli' '' (Invoke-Naming "Get-NtlikeComputerNameFromPattern -Pattern 'UC{MAC:12}' -Ignore @($all) -Strict")
    Confirm-That 'Toutes les cartes ignorées, avec un nom de repli' {
        $name = Invoke-Naming "Get-NtlikeComputerNameFromPattern -Pattern 'UC{MAC:12}' -Ignore @($all)"
        if ($name -match '^UC[A-Z0-9-]{1,13}$' -and $name -ne "UC$first") { $true } else { "obtenu « $name »" }
    }

    Write-Section 'Adresse déposée par FOG'
    Confirm-Equal 'Hôte FOG inconnu, sans nom de repli' '' (Invoke-Naming "Get-NtlikeReferenceAddress -Rule FogHost -Strict")
    $writesHost = $true
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $hostFile) | Out-Null
    [IO.File]::WriteAllText($hostFile, "name=UCA4BB6D010203`nmac=a4:bb:6d:01:02:03`n")
    Confirm-Equal 'Adresse de l''hôte FOG' 'UCA4BB6D010203' (Invoke-Naming "Get-NtlikeComputerNameFromPattern -Pattern 'UC{MAC:12}' -Address FogHost -Strict")
    [IO.File]::WriteAllText($hostFile, "name=PC-DOCK`nmac=02:bb:6d:01:02:03`n")
    Confirm-Equal 'Adresse fabriquée par FOG refusée' '' (Invoke-Naming "Get-NtlikeReferenceAddress -Rule FogHost -Strict")

    Write-Section 'Étape en attente'
    # L'étape note le compte qui la rejoue et son secret, puis se termine.
    $done = Join-Path $work 'rejouee.txt'
    $null = Invoke-Naming @"
`$script:NtlikeHookSecrets = @('2026-12-28', 'Mot#de "passe" d''été')
`$body = [IO.File]::ReadAllText('$(Join-Path $work 'attente.ps1')') + [Environment]::NewLine + '[IO.File]::WriteAllText(''$done'', [Security.Principal.WindowsIdentity]::GetCurrent().User.Value + '' '' + `$script:NtlikeHookSecrets[0] + '' '' + `$script:NtlikeHookSecrets[1]); Complete-NtlikeWait'
Register-NtlikeWait -Name '$waitTask' -Body `$body
"@
    $file = Join-Path $work "State\Waiting\$waitTask.ps1"
    $task = Get-ScheduledTask -TaskName $waitTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue
    Confirm-That 'Tâche enregistrée' { [bool]$task }
    Confirm-That 'Fichier de l''étape' { Test-Path -LiteralPath $file }
    Confirm-That 'Secrets hors du texte de l''étape' { (Test-Path -LiteralPath "$file.secrets") -and -not [IO.File]::ReadAllText($file).Contains('Mot#de') }
    if ($task) {
        Confirm-That 'Au démarrage' { $task.Triggers[0].CimClass.CimClassName -eq 'MSFT_TaskBootTrigger' }
        Confirm-That 'À la connexion au réseau' { $task.Triggers[1].CimClass.CimClassName -eq 'MSFT_TaskEventTrigger' -and $task.Triggers[1].Subscription -like '*EventID=10000*' }
        $readers = @((Get-Acl -LiteralPath $file).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
        Confirm-Equal 'Accès au fichier de l''étape' 'S-1-5-18 S-1-5-32-544' ($readers -join ' ')
        $readers = @((Get-Acl -LiteralPath "$file.secrets").Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
        Confirm-Equal 'Accès au fichier des secrets' 'S-1-5-18 S-1-5-32-544' ($readers -join ' ')
        Start-ScheduledTask -TaskName $waitTask -TaskPath '\NTLike\'
        $limit = (Get-Date).AddMinutes(3)
        while ((Get-Date) -lt $limit -and ((Test-Path -LiteralPath $file) -or -not (Test-Path -LiteralPath $done))) { Start-Sleep -Seconds 1 }
        Confirm-Equal 'Étape rejouée par SYSTEM avec ses secrets' 'S-1-5-18 2026-12-28 Mot#de "passe" d''été' $(if (Test-Path -LiteralPath $done) { [IO.File]::ReadAllText($done) })
        Confirm-That 'Fichiers supprimés après réussite' { -not (Test-Path -LiteralPath $file) -and -not (Test-Path -LiteralPath "$file.secrets") }
        Confirm-That 'Tâche supprimée après réussite' { -not (Get-ScheduledTask -TaskName $waitTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue) }
        $log = Join-Path $work "$waitTask.log"
        Confirm-That 'Journal de l''étape' { (Test-Path -LiteralPath $log) -and [IO.File]::ReadAllText($log).Contains('Nouvel essai.') }
    }
}
catch { Add-Check 'Déroulement de l''essai du nom' 'ECHEC' ("{0} ({1})" -f $_.Exception.Message, $_.InvocationInfo.PositionMessage) }
finally {
    Get-ScheduledTask -TaskName $waitTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    if ($writesHost) { Remove-Item -LiteralPath $hostFile -Force -ErrorAction SilentlyContinue }
    $env:NTLIKE_WRITE_NAMING_SCRIPTS = $null
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'nom'))
