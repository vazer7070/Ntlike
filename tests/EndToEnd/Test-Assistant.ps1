<#
.SYNOPSIS
  Serveur d'assistants (« ntlike mcp ») du vrai programme : entrée et sortie standard, droits, accord de la personne, secrets, et modification
  du preset ouvert dans la fenêtre de NTLike puis son annulation. Rien n'est changé sur l'ordinateur.
.DESCRIPTION
  -Program : ntlike.exe publié. -Window : NTLikeGui.exe publié ; sans lui, ou sans session interactive, la fenêtre n'est pas essayée.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Program, [Parameter(Mandatory)] [string] $ReportDirectory, [string] $Window)
. (Join-Path $PSScriptRoot 'Common.ps1')
$work = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-essai-assistant-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$password = 'Mot#de-passe-2026'
$changing = 'build_run', 'compose_run', 'download_get', 'fog_run', 'host_run', 'preset_edit', 'trial_run'
$utf8 = New-Object System.Text.UTF8Encoding $false
$opened = New-Object 'System.Collections.Generic.List[object]'

# Lance le serveur et se présente ; l'application d'essai ne sait pas interroger la personne.
function Open-Assistant([string[]] $Arguments) {
    $start = New-Object Diagnostics.ProcessStartInfo $Program
    $start.Arguments = (@('mcp') + $Arguments) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.StandardOutputEncoding = $utf8
    $session = [pscustomobject]@{ Process = [Diagnostics.Process]::Start($start); Id = 0; Text = (New-Object Text.StringBuilder) }
    $opened.Add($session)
    $answer = Send-Request $session 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'essai'; version = '1' } }
    Write-Message $session @{ jsonrpc = '2.0'; method = 'notifications/initialized' }
    Confirm-Equal 'Présentation du serveur' 'ntlike' $answer.result.serverInfo.name
    $session
}

function Write-Message($Session, [hashtable] $Message) {
    $bytes = $utf8.GetBytes((ConvertTo-Json -InputObject $Message -Depth 20 -Compress) + "`n")
    $Session.Process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $Session.Process.StandardInput.BaseStream.Flush()
}

function Send-Request($Session, [string] $Method, [hashtable] $Parameters) {
    $Session.Id++
    Write-Message $Session @{ jsonrpc = '2.0'; id = $Session.Id; method = $Method; params = $Parameters }
    while ($true) {
        $read = $Session.Process.StandardOutput.ReadLineAsync()
        if (-not $read.Wait(120000)) { throw "Aucune réponse à $Method." }
        if ($null -eq $read.Result) { throw "Le serveur s'est arrêté pendant $Method." }
        [void] $Session.Text.AppendLine($read.Result)
        # Une ligne qui n'est pas du JSON arrête l'essai : la sortie standard n'appartient qu'au protocole.
        $answer = $read.Result | ConvertFrom-Json
        if ("$($answer.id)" -eq "$($Session.Id)") { return $answer }
    }
}

function Invoke-Tool($Session, [string] $Name, [hashtable] $Arguments) { Send-Request $Session 'tools/call' @{ name = $Name; arguments = $Arguments } }

function Get-Text($Answer) { (@($Answer.result.content | ForEach-Object { $_.text }) -join "`n") + "$($Answer.error.message)" }

function Test-Failure($Answer) { $null -ne $Answer.error -or $Answer.result.isError -eq $true }

try {
    New-Item -ItemType Directory -Force -Path $work, $ReportDirectory | Out-Null
    $preset = Join-Path $work 'atelier.ntlike.json'
    $content = @{ schemaVersion = 1; name = 'Atelier élève'; unattend = @{ timeZone = 'UTC'; localAccounts = @(@{ name = 'Technicien'; password = @{ storage = 'plain'; data = $password } }) } }
    [IO.File]::WriteAllText($preset, (ConvertTo-Json -InputObject $content -Depth 10), $utf8)

    Write-Section 'Lecture seule'
    $reader = Open-Assistant @()
    $names = @((Send-Request $reader 'tools/list' @{}).result.tools | ForEach-Object { $_.name })
    Confirm-That 'Outils de lecture' { 'preset' -in $names -and 'image' -in $names -and 'host' -in $names } ($names -join ', ')
    Confirm-That 'Aucun outil qui change' { @($names | Where-Object { $_ -match '_' }).Count -eq 0 }
    Confirm-That 'Un outil absent est refusé' { Test-Failure (Invoke-Tool $reader 'preset_edit' @{ action = 'undo' }) }
    $read = Invoke-Tool $reader 'preset' @{ action = 'read'; preset = $preset }
    Confirm-That 'Preset lu' { -not (Test-Failure $read) -and (Get-Text $read).Contains('UTC') }
    Confirm-That 'Documentation, accents compris' { (Get-Text (Invoke-Tool $reader 'catalogue' @{ action = 'documentation'; search = 'réponses' })).Contains('réponses') }
    if ([Environment]::OSVersion.Platform -eq 'Win32NT') {
        $build = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild
        Confirm-That 'Version de ce Windows' { (Get-Text (Invoke-Tool $reader 'host' @{ action = 'info' })).Contains($build) } $build
    }

    Write-Section 'Avec le droit de changer'
    $writer = Open-Assistant @('--allow-changes')
    $names = @((Send-Request $writer 'tools/list' @{}).result.tools | ForEach-Object { $_.name })
    Confirm-Equal 'Outils qui changent' ($changing -join ', ') (@($names | Where-Object { $_ -match '_' } | Sort-Object) -join ', ')
    $change = @{ action = 'edit'; preset = $preset; operations = @(@{ op = 'replace'; path = 'unattend.timeZone'; value = 'Tokyo Standard Time' }) }
    Confirm-That 'Preset modifié' { -not (Test-Failure (Invoke-Tool $writer 'preset_edit' $change)) -and ([IO.File]::ReadAllText($preset) | ConvertFrom-Json).unattend.timeZone -eq 'Tokyo Standard Time' }
    Confirm-That 'Mot de passe gardé dans le fichier' { ([IO.File]::ReadAllText($preset) | ConvertFrom-Json).unattend.localAccounts[0].password.data -eq $password }
    $refused = Invoke-Tool $writer 'host_run' @{ action = 'apply'; preset = $preset }
    Confirm-That 'Sans accord, ce Windows ne change pas' { Test-Failure $refused } (Get-Text $refused)
    Confirm-That 'Modification annulée' { -not (Test-Failure (Invoke-Tool $writer 'preset_edit' @{ action = 'undo'; preset = $preset })) -and ([IO.File]::ReadAllText($preset) | ConvertFrom-Json).unattend.timeZone -eq 'UTC' }

    Write-Section 'Preset ouvert dans NTLike'
    if ($Window -and [Environment]::UserInteractive) {
        $gui = Start-Process -FilePath $Window -ArgumentList ('"{0}"' -f $preset) -PassThru
        $opened.Add([pscustomobject]@{ Process = $gui; Text = $null })
        $read = $null
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Seconds 2
            $read = Invoke-Tool $writer 'preset' @{ action = 'read' }
            if (-not (Test-Failure $read) -and (Get-Text $read).Contains('UTC')) { break }
        }

        Confirm-That 'Preset de la fenêtre lu' { -not (Test-Failure $read) } (Get-Text $read).Substring(0, [Math]::Min(200, (Get-Text $read).Length))
        [void] $change.Remove('preset')
        Confirm-That 'Preset de la fenêtre modifié' { -not (Test-Failure (Invoke-Tool $writer 'preset_edit' $change)) -and (Get-Text (Invoke-Tool $writer 'preset' @{ action = 'read' })).Contains('Tokyo') }
        Confirm-Equal 'Le fichier attend un enregistrement' 'UTC' ([IO.File]::ReadAllText($preset) | ConvertFrom-Json).unattend.timeZone
        Confirm-That 'Modification de la fenêtre annulée' { -not (Test-Failure (Invoke-Tool $writer 'preset_edit' @{ action = 'undo' })) -and -not (Get-Text (Invoke-Tool $writer 'preset' @{ action = 'read' })).Contains('Tokyo') }
    }
    else { Add-Check 'Preset ouvert dans NTLike' 'IGNORE' 'aucune fenêtre' }

    Write-Section 'Secrets'
    Confirm-That 'Aucun mot de passe dans les réponses' { @($opened | Where-Object { $_.Text -and $_.Text.ToString().Contains($password) }).Count -eq 0 }
    $reader.Process.StandardInput.Close()
    Confirm-That "Le serveur s'arrête avec l'application" { $reader.Process.WaitForExit(20000) }
}
catch { Add-Check 'Assistants' 'ECHEC' "$($_.Exception.Message) $($_.ScriptStackTrace)" }
finally {
    foreach ($item in $opened) { if (-not $item.Process.HasExited) { $item.Process.Kill(); [void] $item.Process.WaitForExit(10000) } }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

exit [Math]::Min(1, (Save-Checks $ReportDirectory 'assistant'))
