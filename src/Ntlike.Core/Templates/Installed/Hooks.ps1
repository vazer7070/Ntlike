# Fonctions que les réglages en ligne attendent de la post-installation.
$ErrorActionPreference = 'Stop'
function Write-NtlikeLog {
    param([Parameter(Mandatory = $true)][string]$Message, [string]$Level = 'Info')
    if ($Level -eq 'Info') { Write-Host $Message } else { Write-Warning $Message }
}
function Invoke-NtlikeProcess {
    param([Parameter(Mandatory = $true)][string]$FilePath, [string]$ArgumentList = '', [int[]]$SuccessExitCodes = @(0, 3010, 1641), [int]$TimeoutMinutes = 60)
    $start = @{ FilePath = $FilePath; PassThru = $true; NoNewWindow = $true }
    if ($ArgumentList) { $start['ArgumentList'] = $ArgumentList }
    $process = Start-Process @start
    $null = $process.Handle
    if (-not $process.WaitForExit($TimeoutMinutes * 60000)) { $process.Kill(); throw ('{0} : délai dépassé.' -f $FilePath) }
    if ($SuccessExitCodes -notcontains $process.ExitCode) { throw ('{0} : code {1}.' -f $FilePath, $process.ExitCode) }
    return $process.ExitCode
}
