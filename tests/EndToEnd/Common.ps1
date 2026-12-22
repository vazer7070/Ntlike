# Fonctions communes aux scripts de l'essai complet (à charger avec « . .\Common.ps1 »).
# Compatible Windows PowerShell 5.1 et PowerShell 7.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$OutputEncoding = New-Object System.Text.UTF8Encoding $false

if (-not $script:Checks) { $script:Checks = New-Object 'System.Collections.Generic.List[object]' }
$script:Clock = [Diagnostics.Stopwatch]::StartNew()

function Write-Section([string] $Title) {
    Write-Host ''
    Write-Host ('=== [{0:hh\:mm\:ss}] {1} ===' -f $script:Clock.Elapsed, $Title)
}

function Add-Check {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [ValidateSet('OK', 'ECHEC', 'IGNORE')] [string] $State,
        [string] $Detail
    )
    $script:Checks.Add([pscustomobject]@{ Nom = $Name; Etat = $State; Detail = $Detail })
    $line = '[{0}] {1}' -f $State.PadRight(6), $Name
    if ($Detail) { $line += " : $Detail" }
    Write-Host $line
}

# Contrôle : le bloc renvoie $true (réussite) ou autre chose (affiché comme explication de l'échec).
function Confirm-That {
    param([Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [scriptblock] $Test, [string] $Detail)
    try {
        $value = & $Test
        if ($value -is [bool] -and $value) { Add-Check $Name 'OK' $Detail }
        else { Add-Check $Name 'ECHEC' $(if ($value -is [bool] -or $null -eq $value) { $Detail } else { ($value | Out-String).Trim() }) }
    }
    catch { Add-Check $Name 'ECHEC' "erreur : $($_.Exception.Message)" }
}

function Confirm-Equal {
    param([Parameter(Mandatory)] [string] $Name, $Expected, $Actual)
    if ("$Expected" -eq "$Actual") { Add-Check $Name 'OK' "$Actual" }
    else { Add-Check $Name 'ECHEC' "attendu « $Expected », obtenu « $Actual »" }
}

# Enregistre les contrôles de ce script dans le rapport commun et renvoie le nombre d'échecs.
function Save-Checks([Parameter(Mandatory)] [string] $ReportDirectory, [Parameter(Mandatory)] [string] $Part) {
    New-Item -ItemType Directory -Force -Path $ReportDirectory | Out-Null
    $path = Join-Path $ReportDirectory "$Part.controles.json"
    $json = ConvertTo-Json -InputObject @($script:Checks.ToArray()) -Depth 4
    [IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding $false))
    $failed = @($script:Checks | Where-Object Etat -eq 'ECHEC')
    Write-Host ''
    Write-Host ('{0} : {1} contrôles, {2} échec(s), {3} ignoré(s)' -f $Part, $script:Checks.Count, $failed.Count, @($script:Checks | Where-Object Etat -eq 'IGNORE').Count)
    foreach ($check in $failed) { Write-Host ('  - {0} : {1}' -f $check.Nom, $check.Detail) }
    $failed.Count
}

# Lance un programme, affiche et enregistre sa sortie, et renvoie son code de sortie.
function Invoke-Logged {
    param([Parameter(Mandatory)] [string] $FilePath, [string[]] $Arguments = @(), [string] $LogFile, [switch] $Quiet)
    Write-Host ('> {0} {1}' -f (Split-Path -Leaf $FilePath), ($Arguments -join ' '))
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $FilePath @Arguments 2>&1 | ForEach-Object {
            $text = "$_"
            if ($LogFile) { [IO.File]::AppendAllText($LogFile, $text + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding $false)) }
            if (-not $Quiet) { Write-Host $text }
        }
        $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
}

# Téléchargement avec reprise.
function Save-Download([Parameter(Mandatory)] [string] $Url, [Parameter(Mandatory)] [string] $Path) {
    if (Test-Path -LiteralPath $Path) { return }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    & curl.exe --fail --location --silent --show-error --retry 5 --retry-delay 5 --output "$Path.partiel" $Url
    if ($LASTEXITCODE -ne 0) { throw "Téléchargement impossible ($LASTEXITCODE) : $Url" }
    Move-Item -LiteralPath "$Path.partiel" -Destination $Path
}
