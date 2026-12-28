<#
.SYNOPSIS
  Installe sur cette machine jetable des snapins produits par la construction, comme le client FOG historique : programme 32 bits,
  compte SYSTEM, dossier du nom du snapin, variables développées dans la commande.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path ${env:ProgramFiles(x86)} 'FOG (essai)\tmp'
$logs = Join-Path $env:SystemRoot 'Logs\NTLike'
$task = 'NTLike essai snapin'
New-Item -ItemType Directory -Force -Path $root, 'C:\Essai' | Out-Null

# Contenu : entrée attendue dans le paquet. Trace : texte attendu dans le journal. Verification : état de la machine ensuite.
$cases = @(
    @{ Name = '7-Zip (MSI)'; Codes = 0, 3010; Contenu = 'Files/7z-x64.msi'; Verification = { Test-Path "$env:ProgramFiles\7-Zip\7z.exe" } }
    @{ Name = '7-Zip (déjà présent)'; Codes = 0; Trace = 'Ignoré : le logiciel est déjà présent' }
    @{ Name = 'Condition refusée'; Codes = 0; Trace = 'condition non remplie'; Verification = { -not (Test-Path 'C:\Essai\condition-refusee.txt') } }
    @{ Name = 'Redémarrage demandé'; Codes = 3010; Verification = { Test-Path 'C:\Essai\avant-redemarrage.txt' } }
    @{ Name = 'Démarrage 2'; Codes = 3010; Verification = { Test-Path 'C:\Essai\demarrage-2.txt' } }
    @{ Name = '7zr (adresse intégrée)'; Codes = 0; Contenu = 'Files/7zr.exe'; Verification = { Test-Path 'C:\Essai\archive.7z' } }
    @{ Name = 'Everything (winget intégré)'; Codes = 0; Contenu = 'Files/ntlike-package.json'; Verification = { Test-Path "$env:ProgramFiles\Everything\Everything.exe" } }
)

function Invoke-Snapin($Definition) {
    $folder = Join-Path $root $Definition.name
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $Directory $Definition.file), $folder)
    $arguments = [Environment]::ExpandEnvironmentVariables($Definition.rwa.Replace('[FOG_SNAPIN_PATH]', $folder))
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\SysWOW64\$($Definition.rw)" -Argument $arguments -WorkingDirectory $folder
    Register-ScheduledTask -TaskName $task -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    try {
        Start-ScheduledTask -TaskName $task
        $limit = (Get-Date).AddMinutes(8)
        do {
            Start-Sleep -Seconds 1
            $code = (Get-ScheduledTaskInfo -TaskName $task).LastTaskResult
        } while ($code -in 267009, 267011 -and (Get-Date) -lt $limit) # en cours, jamais lancée
        [int]([uint32]$code -band 0x7FFFFFFF)
    }
    finally {
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    }
}

try {
    $definitions = @([IO.File]::ReadAllText((Join-Path $Directory 'snapins.json')) | ConvertFrom-Json | ForEach-Object { $_ })
    foreach ($definition in $definitions) {
        Confirm-That "Paquet « $($definition.name) »" {
            $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Directory $definition.file))
            try { $entries = @($archive.Entries | ForEach-Object FullName) } finally { $archive.Dispose() }
            $script = if ($definition.name -like 'NTLike - Rapport*') { 'Report.ps1' } else { 'ntlike-install.ps1' }
            $missing = @('ntlike-install.cmd', $script) + @($cases | Where-Object { $_.Name -eq $definition.name -and $_.Contenu } | ForEach-Object { $_.Contenu }) | Where-Object { $_ -notin $entries }
            if ($missing) { "absent : $($missing -join ', ') ; présent : $($entries -join ', ')" } else { $true }
        }
    }
    foreach ($case in $cases) {
        Write-Section "Snapin « $($case.Name) »"
        $definition = $definitions | Where-Object { $_.name -eq $case.Name }
        if (-not $definition) { Add-Check "Snapin « $($case.Name) »" 'ECHEC' 'absent de snapins.json'; continue }
        $start = Get-Date
        $code = Invoke-Snapin $definition
        # La transcription, à côté du journal, n'a pas ses messages.
        $log = Get-ChildItem -LiteralPath $logs -Filter 'Snapin-*.log' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $start -and $_.Name -notlike '*.transcript-*' } | Sort-Object LastWriteTime | Select-Object -Last 1
        $text = if ($log) { [IO.File]::ReadAllText($log.FullName) } else { '' }
        $ok = $code -in $case.Codes
        Add-Check "Code du snapin « $($case.Name) »" $(if ($ok) { 'OK' } else { 'ECHEC' }) $code
        if (-not $ok -or -not $text) { Write-Host $(if ($text) { $text } else { 'Aucun journal.' }) }
        Confirm-That "Journal du snapin « $($case.Name) »" { if (-not $text) { 'absent' } elseif ($case.Trace -and -not $text.Contains($case.Trace)) { "« $($case.Trace) » absent" } else { $true } }
        if ($case.Verification) { Confirm-That "Effet du snapin « $($case.Name) »" $case.Verification }
    }

    # Ordinateur dont l'image ne vient pas de NTLike : le script du paquet fait le rapport.
    Write-Section 'Snapin du rapport'
    $definition = $definitions | Where-Object { $_.name -like 'NTLike - Rapport*' }
    if ($definition) {
        Confirm-Equal 'Code du snapin du rapport' 0 (Invoke-Snapin $definition)
        Confirm-Equal "Nom dans le rapport" $env:COMPUTERNAME ([IO.File]::ReadAllText((Join-Path $logs 'Report.json')) | ConvertFrom-Json).name.current
    }
    else { Add-Check 'Snapin du rapport' 'ECHEC' 'absent de snapins.json' }
}
catch { Add-Check 'Déroulement du contrôle des snapins' 'ECHEC' ("{0} ({1})" -f $_.Exception.Message, $_.InvocationInfo.PositionMessage) }
finally { Remove-Item -LiteralPath (Split-Path -Parent $root) -Recurse -Force -ErrorAction SilentlyContinue }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'snapins'))
