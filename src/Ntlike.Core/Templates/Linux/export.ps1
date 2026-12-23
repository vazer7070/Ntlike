# @@TITLE@@
# @@HEADER@@
# Construction dans WSL, sans NTLike. Exemple :
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File @@FILE@@
#requires -Version 5.1
[CmdletBinding()]
param(
    # Affiche les étapes sans rien exécuter.
    [switch]$List,

    # Un fichier par secret demandé, nommé comme lui ; sans cette option, ils sont demandés.
    [string]$Secrets,

    # Remplace un dossier de l'ordinateur d'origine : 'D:\ISO=E:\ISO' ; plusieurs : séparés par |.
    [string[]]$Map = @(),

    # Espace de travail et résultats ; par défaut @@WORKSPACE@@.
    [string]$Workspace,

    # Dossier Linux temporaire et cache ; par défaut /var/tmp/ntlike.
    [string]$Work,

    # Preset donné aux commandes de ntlike.
    [string]$Preset,

    # Programme ntlike.
    [string]$Ntlike,

    # Distribution WSL qui construit.
    [string]$Distribution = '@@DISTRIBUTION@@'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

function ConvertTo-LinuxPath([string]$Path) {
    if ($Path.StartsWith('/')) { return $Path }
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if ($full.StartsWith('\\')) { throw "WSL ne lit pas ce dossier du réseau : $Path" }
    if ($full -match '^([A-Za-z]):(.*)$') { $full = '/mnt/' + $Matches[1].ToLowerInvariant() + $Matches[2] }
    $full.Replace('\', '/').TrimEnd('/')
}

$build = @'
@@SCRIPT@@
'@@@RESTORE@@
# Un éditeur ou git peut avoir changé les fins de ligne ; bash n'accepte que celles de Linux.
if ($build -match '^[^\n]*\r\n') { $build = $build.Replace("`r`n", "`n") }

$options = @()
if ($List) { $options += '--list' }
if ($Secrets) { $options += '--secrets', (ConvertTo-LinuxPath $Secrets) }
foreach ($pair in @($Map | ForEach-Object { $_ -split '\|' } | Where-Object { $_ })) {
    $old, $new = $pair -split '=', 2
    if (-not $old -or -not $new) { throw "Forme attendue : -Map 'ANCIEN=NOUVEAU'" }
    $options += '--map', ($old + '=' + (ConvertTo-LinuxPath $new))
}
if ($Workspace) { $options += '--workspace', (ConvertTo-LinuxPath $Workspace) }
if ($Work) { $options += '--work', $Work }
if ($Preset) { $options += '--preset', (ConvertTo-LinuxPath $Preset) }
if ($Ntlike) { $options += '--ntlike', (ConvertTo-LinuxPath $Ntlike) }

if (-not (Get-Command wsl.exe -CommandType Application -ErrorAction SilentlyContinue)) { throw 'WSL absent : wsl.exe --install --no-distribution' }
& wsl.exe --distribution $Distribution --user root --exec /bin/true | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Distribution WSL absente ou en panne : $Distribution (option -Distribution)" }

$folder = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-' + [Guid]::NewGuid().ToString('N'))
$code = 1
try {
    New-Item -ItemType Directory -Path $folder | Out-Null
    $file = Join-Path $folder 'construction.sh'
    [IO.File]::WriteAllText($file, $build + "`n", (New-Object Text.UTF8Encoding $false))
    & wsl.exe --distribution $Distribution --user root --exec /bin/bash (ConvertTo-LinuxPath $file) @options
    $code = $LASTEXITCODE
}
finally {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
exit $code
