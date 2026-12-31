# =============================================================================
# Tâche qui refait les retraits : est-elle là, et qu'a-t-elle fait la dernière fois (Windows PowerShell 4.0 et suivants).
# =============================================================================

function Get-NtlKeep {
    $folder = Join-Path $env:SystemRoot 'Setup\NTLike\Installed'
    $task = Get-ScheduledTask -TaskName 'Keep' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue
    $state = $null
    try { $state = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText((Join-Path $folder 'state.json'))) } catch { $state = $null }
    $log = Join-Path $NtlKeepLogs 'Installed.log'
    return [ordered]@{
        registered = [bool]$task; preset = Get-NtlKeepPreset (Join-Path $folder 'Installed.ps1')
        version = $(if ($state) { [string]$state.version } else { '' }); written = $(if ($state) { ([DateTime]$state.written).ToUniversalTime().ToString('o') } else { $null })
        removed = $(if ($state) { [int]$state.removed } else { 0 }); failed = $(if ($state) { [int]$state.failed } else { 0 }); log = $(if (Test-Path -LiteralPath $log) { $log } else { '' })
    }
}

function Get-NtlKeepPreset {
    # Troisième ligne du script : « # Windows installé et preset X. Sans argument… ».
    param([string]$Path)
    try { foreach ($line in [System.IO.File]::ReadLines($Path)) { if ($line -match '^# Windows installé et preset (.+)\. Sans argument') { return $Matches[1] }; if (-not $line.StartsWith('#')) { break } } } catch { return '' }
    return ''
}
