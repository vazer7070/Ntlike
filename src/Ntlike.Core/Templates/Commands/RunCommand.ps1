# Commande libre du preset : variables d'environnement, puis exécution dans un processus séparé.
foreach ($variable in $NtlVariables) {
    [Environment]::SetEnvironmentVariable($variable.Name, $variable.Value, 'Process')
}

if ($NtlSystemHive) {
    $select = Get-ItemProperty -LiteralPath ('Registry::' + $NtlSystemHive + '\Select')
    $env:NTLIKE_CONTROLSET = 'ControlSet{0:d3}' -f [int]$select.Current
}

$parameters = @{ FilePath = $NtlProgram; ArgumentList = $NtlArguments; NoNewWindow = $true; PassThru = $true }
if ($NtlWorkingDirectory -and (Test-Path -LiteralPath $NtlWorkingDirectory -PathType Container)) {
    # Le chemin de WorkingDirectory est lu comme un motif : les crochets sont échappés.
    $parameters.WorkingDirectory = [System.Management.Automation.WildcardPattern]::Escape($NtlWorkingDirectory)
}

$process = Start-Process @parameters
# Lire Handle garde le code de sortie disponible après la fin du processus.
$null = $process.Handle
$process.WaitForExit()
$code = $process.ExitCode
if ($NtlSuccessCodes -notcontains $code) {
    throw ('Code de sortie {0} : {1}' -f $code, $NtlName)
}
Write-Host ('Terminé (code {0}) : {1}' -f $code, $NtlName)
