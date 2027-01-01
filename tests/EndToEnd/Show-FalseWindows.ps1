<#
.SYNOPSIS
  Ce que Windows PowerShell 5.1 sait encore faire quand %SystemRoot% désigne un faux Windows, comme dans les bancs d'essai.
.DESCRIPTION
  Chaque opération est jouée par des programmes neufs : avec le vrai dossier, avec un faux, puis avec un faux après l'amorce que le lanceur des essais
  pourrait faire. Lecture seule : rien n'est écrit hors du dossier de travail.
#>
[CmdletBinding()]
param([string] $WorkDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) 'ntlike-sonde'))
$ErrorActionPreference = 'Stop'
$utf8 = [System.Text.UTF8Encoding]::new($true)
$null = New-Item -ItemType Directory -Path $WorkDirectory, (Join-Path $WorkDirectory 'Windows') -Force

# Fonction du produit qui écrit le nom saisi dans le fichier de réponses.
$template = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../src/Ntlike.Core/Templates/Unattend/ComputerNamePrompt.ps1'))
$start = $template.IndexOf('function Set-NtlAnswerFile(')
$answerFunction = $template.Substring($start, $template.IndexOf('function Set-NtlAnswerFiles(') - $start)

[System.IO.File]::WriteAllText((Join-Path $WorkDirectory 'reponses.xml'), @'
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend">
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <ComputerName>*</ComputerName>
    </component>
  </settings>
</unattend>
'@)

$operations = [ordered]@{
    'console'            = { [Console]::Out.WriteLine('bonjour'); 'écrit' }
    'console-erreur'     = { [Console]::Error.WriteLine('bonjour'); 'écrit' }
    'hôte'               = { Write-Host 'bonjour'; 'écrit' }
    'xml-texte'          = { $d = New-Object System.Xml.XmlDocument; $d.LoadXml('<a>1</a>'); $d.OuterXml }
    'xml-fichier'        = { $d = New-Object System.Xml.XmlDocument; $d.Load($file); $d.DocumentElement.Name }
    'xml-écriture'       = { $d = New-Object System.Xml.XmlDocument; $d.LoadXml('<a>1</a>'); $m = New-Object System.IO.MemoryStream; $w = [System.Xml.XmlWriter]::Create($m, (New-Object System.Xml.XmlWriterSettings)); $d.Save($w); $w.Close(); $m.Length -gt 0 }
    'nom-demandé'        = { $r = Set-NtlAnswerFile $file 'PC-01'; "$r, $([System.IO.File]::ReadAllText($file) -match '<ComputerName>PC-01<')" }
    'sha256'             = { [System.Security.Cryptography.SHA256]::Create().ComputeHash([byte[]](1, 2, 3)).Length }
    'empreinte-sha256'   = { (Get-FileHash -LiteralPath $file).Hash.Length }
    'empreinte-md5'      = { (Get-FileHash -LiteralPath $file -Algorithm MD5).Hash.Length }
    'hasard'             = { $b = New-Object byte[] 4; [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); $b.Length }
    'csharp'             = { Add-Type -TypeDefinition 'public class NtlEssai { public static int Un() { return 1; } }'; [NtlEssai]::Un() }
    'csharp-méthodes'    = { $t = Add-Type -Namespace NtlEssai -Name Outil -PassThru -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint GetTickCount();'; $t::GetTickCount() -gt 0 }
    'assembly'           = { Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Application].Name }
    'dpapi'              = { Add-Type -AssemblyName System.Security; [System.Security.Cryptography.ProtectedData]::Protect([byte[]](1, 2), $null, 'LocalMachine').Length -gt 2 }
    'chaîne-protégée'    = { (ConvertTo-SecureString 'abc' -AsPlainText -Force | ConvertFrom-SecureString).Length -gt 10 }
    'json'               = { ('{"a":1}' | ConvertFrom-Json).a; (@{ b = 2 } | ConvertTo-Json -Compress) }
    'cim'                = { (Get-CimInstance -ClassName Win32_OperatingSystem).BuildNumber }
    'registre'           = { @((Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup').PSObject.Properties).Count -gt 5 }
    'service'            = { (Get-Service -Name Winmgmt).Status }
    'tâche'              = { @(Get-ScheduledTask -TaskPath '\Microsoft\Windows\Time Synchronization\').Count }
    'programme'          = { & (Join-Path $global:NtlTrueRoot 'System32\cmd.exe') /c echo bonjour }
    'powershell'         = { & (Join-Path $global:NtlTrueRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -Command "'bonjour'" }
    'web'                = { try { Invoke-WebRequest -Uri 'http://127.0.0.1:9/' -UseBasicParsing -TimeoutSec 10 } catch { $_.Exception.Message } }
    'tls'                = { (Invoke-WebRequest -Uri 'https://api.nuget.org/v3/index.json' -Method Head -UseBasicParsing -TimeoutSec 30).StatusCode }
    'archive'            = { Compress-Archive -LiteralPath $file -DestinationPath "$file.zip" -Force; (Get-Item -LiteralPath "$file.zip").Length -gt 0 }
    'com'                = { (New-Object -ComObject Scripting.FileSystemObject).GetTempName().Length -gt 0 }
    'droits'             = { (Get-Acl -LiteralPath $Folder).Owner.Length -gt 0 }
    'date'               = { (New-Object datetime 2027, 1, 1).ToString('D', [cultureinfo]'fr-FR') }
    'expression'         = { (New-Object regex 'a+', 'Compiled').IsMatch('aa') }
    'module'             = { (Get-Command Get-NetAdapter).Source }
    'travail'            = { Receive-Job -Job (Start-Job { 1 + 1 }) -Wait }
    'adresse'            = { [Uri]::EscapeDataString("l'!()* é") }
}

$child = @'
param([string] $Operation, [string] $Situation, [string] $Folder)
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$global:NtlTrueRoot = $env:SystemRoot
$file = Join-Path $Folder ("$Operation-$Situation.xml")
Copy-Item -LiteralPath (Join-Path $Folder 'reponses.xml') -Destination $file
if ($Situation -eq 'amorce') {
    $null = [Console]::Out
    $null = [Console]::Error
    $xml = New-Object System.Xml.XmlDocument
    $xml.Load($file)
    $memory = New-Object System.IO.MemoryStream
    $writer = [System.Xml.XmlWriter]::Create($memory, (New-Object System.Xml.XmlWriterSettings))
    $xml.Save($writer)
    $writer.Close()
    $null = [System.Security.Cryptography.SHA256]::Create().ComputeHash([byte[]](1, 2))
    $null = Get-FileHash -LiteralPath $file
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes((New-Object byte[] 4))
    function global:Add-Type {
        $fake = $env:SystemRoot
        $env:SystemRoot = $global:NtlTrueRoot
        try { Microsoft.PowerShell.Utility\Add-Type @args } finally { $env:SystemRoot = $fake }
    }
}
if ($Situation -ne 'vrai') { $env:SystemRoot = Join-Path $Folder 'Windows' }
@@FONCTION@@
try { $result = @(& { @@OPERATION@@ }); 'RESULTAT|OK|' + ($result -join ' ; ') }
catch {
    $text = @()
    for ($e = $_.Exception; $e; $e = $e.InnerException) { $text += ('{0} : {1}' -f $e.GetType().Name, $e.Message) }
    'RESULTAT|NON|' + (($text -join ' <- ') -replace '\s+', ' ')
}
'@

$runs = foreach ($name in $operations.Keys) {
    foreach ($situation in 'vrai', 'faux', 'amorce') {
        $script = Join-Path $WorkDirectory "$name-$situation.ps1"
        [System.IO.File]::WriteAllText($script, $child.Replace('@@FONCTION@@', $answerFunction).Replace('@@OPERATION@@', $operations[$name].ToString()), $utf8)
        [pscustomobject]@{ Name = $name; Situation = $situation; Script = $script }
    }
}

$answers = $runs | ForEach-Object -ThrottleLimit 4 -Parallel {
    $start = [System.Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe")
    foreach ($argument in '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $_.Script, $_.Name, $_.Situation, $using:WorkDirectory) { $start.ArgumentList.Add($argument) }
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $null = $start.Environment.Remove('PSModulePath')
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $process = [System.Diagnostics.Process]::Start($start)
    $output = $process.StandardOutput.ReadToEndAsync()
    $errors = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(90000)) { $process.Kill($true); $answer = 'RESULTAT|NON|sans réponse après 90 secondes' }
    elseif (-not $output.Wait(15000)) { $answer = 'RESULTAT|NON|sortie jamais fermée' }
    else { $answer = ($output.Result -split "\r?\n" | Where-Object { $_ -like 'RESULTAT|*' } | Select-Object -Last 1) }
    if (-not $answer) { $answer = "RESULTAT|NON|aucune réponse, code $($process.ExitCode) : $(if ($errors.Wait(5000)) { $errors.Result.Trim() -replace '\s+', ' ' })" }
    $part = $answer.Split('|', 3)
    [pscustomobject]@{ Name = $_.Name; Situation = $_.Situation; Good = $part[1] -eq 'OK'; Text = $part[2]; Seconds = $clock.Elapsed.TotalSeconds }
}

foreach ($name in $operations.Keys) {
    $line = foreach ($situation in 'vrai', 'faux', 'amorce') {
        $one = $answers | Where-Object { $_.Name -eq $name -and $_.Situation -eq $situation }
        '{0} {1} ({2:N1} s)' -f $situation, $(if ($one.Good) { 'OK' } else { 'NON' }), $one.Seconds
    }
    '{0,-18} {1}' -f $name, ($line -join ' | ')
    foreach ($one in $answers | Where-Object Name -EQ $name | Group-Object Text) { '    {0} : {1}' -f (($one.Group.Situation | Sort-Object) -join ', '), $one.Name }
}

"`n=== Sysmon dans ce Windows ==="
& "$env:SystemRoot\System32\dism.exe" /Online /English /Get-FeatureInfo /FeatureName:Sysmon | Where-Object { $_.Trim() } | Select-Object -First 14
