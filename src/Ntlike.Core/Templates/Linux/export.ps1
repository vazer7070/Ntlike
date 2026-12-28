# @@TITLE@@
# @@HEADER@@
# Construction dans WSL, sans NTLike. Exemple :
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File @@FILE@@
#requires -Version 5.1
[CmdletBinding()]
param(
    # Affiche les étapes et les secrets demandés, sans rien exécuter.
    [switch]$List,

    # Un fichier par secret, au nom donné par -List ; sans cette option, ils sont demandés.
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
$maps = @()
foreach ($pair in @($Map | ForEach-Object { $_ -split '\|' } | Where-Object { $_ })) {
    $old, $new = $pair -split '=', 2
    if (-not $old -or -not $new) { throw "Forme attendue : -Map 'ANCIEN=NOUVEAU'" }
    $maps += ,@($old.TrimEnd('\', '/'), $new.TrimEnd('\', '/'))
    $options += '--map', ($old + '=' + (ConvertTo-LinuxPath $new))
}
if ($Workspace) { $options += '--workspace', (ConvertTo-LinuxPath $Workspace) }
if ($Work) { $options += '--work', $Work }

# Secrets : nom, question, genre, variable d'environnement qui évite la question, employé par la construction.
$questions = @(
@@QUESTIONS@@
)

# Étapes de la construction ('1-6'), et opérations que ntlike réalise entre elles ou après elles :
# étape, titre, facultative, commande, variables d'environnement, avec confirmation.
$parts = @(
@@PARTS@@
)
$operations = @($parts | Where-Object { $_ -isnot [string] })

# Chemin de l'ordinateur d'origine, remplacé par celui de -Map.
function Resolve-Map([string]$Path) {
    foreach ($entry in $maps) {
        if ($Path -eq $entry[0] -or $Path.StartsWith($entry[0] + '\', [StringComparison]::OrdinalIgnoreCase)) { return $entry[1] + $Path.Substring($entry[0].Length) }
    }
    $Path
}

if (-not $List -and $operations) {
    if (-not $Ntlike) { $Ntlike = @(Get-Command ntlike -CommandType Application -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })[0] }
    if (-not $Ntlike) { throw 'Programme absent : ntlike (option -Ntlike)' }
    if (-not (Test-Path -LiteralPath $Ntlike -PathType Leaf)) { throw "Programme absent : $Ntlike (option -Ntlike)" }
    $Ntlike = (Resolve-Path -LiteralPath $Ntlike).ProviderPath
    if (-not $Preset) { $Preset = Resolve-Map @@PRESET@@ }
    if (-not (Test-Path -LiteralPath $Preset -PathType Leaf)) { throw "Preset introuvable : $Preset (option -Preset)" }
    $Preset = (Resolve-Path -LiteralPath $Preset).ProviderPath
}

if (-not (Get-Command wsl.exe -CommandType Application -ErrorAction SilentlyContinue)) { throw 'WSL absent : wsl.exe --install --no-distribution' }
& wsl.exe --distribution $Distribution --user root --exec /bin/true | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Distribution WSL absente ou en panne : $Distribution (option -Distribution)" }

# Réponses, en base64 : nom, valeur. Elles passent par l'entrée standard de la construction et l'environnement de ntlike.
$answers = @{}
if (-not $List) {
    $utf8 = New-Object Text.UTF8Encoding $false
    $absent = @()
    foreach ($question in $questions) {
        $name, $label, $kind, $variable, $null = $question
        if ($variable -and [Environment]::GetEnvironmentVariable($variable)) {
            $answers[$name] = [Convert]::ToBase64String($utf8.GetBytes([Environment]::GetEnvironmentVariable($variable)))
        }
        elseif ($Secrets) {
            $path = Join-Path $Secrets $name
            if (Test-Path -LiteralPath $path -PathType Leaf) { $answers[$name] = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $path).ProviderPath)) }
            else { $absent += "$path ($label)" }
        }
    }
    if ($absent) { throw 'Secret absent : ' + ($absent -join ', ') }
    foreach ($question in $questions) {
        $name, $label, $kind, $null = $question
        while (-not $answers.ContainsKey($name)) {
            if ($kind -eq 'fichier') {
                $path = Read-Host "$label (fichier)"
                if ($path -and (Test-Path -LiteralPath $path -PathType Leaf)) { $answers[$name] = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $path).ProviderPath)) }
                else { Write-Host "Introuvable : $path" }
                continue
            }
            $secure = Read-Host $label -AsSecureString
            if ($secure.Length -eq 0) { continue }
            $value = (New-Object Net.NetworkCredential('', $secure)).Password
            if ($kind -eq 'texte' -and $value -match '[\x00-\x1f\x7f-\x9f]') { Write-Host "$label : caractère de contrôle impossible"; continue }
            $answers[$name] = [Convert]::ToBase64String($utf8.GetBytes($value))
        }
    }
}
$given = @($questions | Where-Object { $_[4] -and $answers.ContainsKey($_[0]) } | ForEach-Object { $_[0] + '=' + $answers[$_[0]] })
if ($given) { $options += '--secrets', '-' }

# Commande de ntlike : son code de sortie. Ses secrets ne sont que dans son environnement.
function Invoke-Ntlike($Operation) {
    $arguments = @($Operation[3]) + $Preset
    if ($Operation[5]) { $arguments += '--yes' }
    $folder = if ($Workspace) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Workspace) } else { Resolve-Map @@ROOT@@ }
    if ($folder -notmatch '^([A-Za-z]:|\\\\)' -and [IO.Path]::DirectorySeparatorChar -eq '\') { $folder = "\\wsl.localhost\$Distribution" + $folder.Replace('/', '\') }
    $arguments += '--workspace', $folder
    $defined = @()
    try {
        foreach ($pair in $Operation[4]) {
            $variable, $name = $pair -split '=', 2
            $defined += ,@($variable, [Environment]::GetEnvironmentVariable($variable))
            [Environment]::SetEnvironmentVariable($variable, $utf8.GetString([Convert]::FromBase64String($answers[$name])).TrimEnd("`r", "`n"))
        }
        & $Ntlike @arguments | Out-Host
        $LASTEXITCODE
    }
    finally {
        foreach ($pair in $defined) {
            # $null y devient une chaîne vide, que PowerShell 7 garde comme valeur.
            if ($null -eq $pair[1]) { Remove-Item -LiteralPath "Env:$($pair[0])" -ErrorAction SilentlyContinue }
            else { [Environment]::SetEnvironmentVariable($pair[0], $pair[1]) }
        }
    }
}

$folder = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-' + [Guid]::NewGuid().ToString('N'))
$code = 0
try {
    New-Item -ItemType Directory -Path $folder | Out-Null
    $file = Join-Path $folder 'construction.sh'
    [IO.File]::WriteAllText($file, $build + "`n", (New-Object Text.UTF8Encoding $false))
    foreach ($part in $(if ($List) { ,'' } else { $parts })) {
        if ($part -is [string]) {
            $steps = if ($operations -and -not $List) { @('--steps', $part) } else { @() }
            $run = @('--distribution', $Distribution, '--user', 'root', '--exec', '/bin/bash', (ConvertTo-LinuxPath $file)) + $options + $steps
            if ($given) {
                $OutputEncoding = New-Object Text.ASCIIEncoding
                $given | & wsl.exe @run
            }
            else { & wsl.exe @run }
            $result = $LASTEXITCODE
            if ($result -ne 0) { $code = $result }
            # 2 : une étape facultative a échoué.
            if ($result -notin 0, 2) { break }
        }
        else {
            Write-Host ('[{0:D3}/@@COUNT@@] {1}' -f $part[0], $part[1])
            if ((Invoke-Ntlike $part) -ne 0) {
                Write-Host ('[{0:D3}] ÉCHEC' -f $part[0]) -ForegroundColor Red
                $code = 2
                if (-not $part[2]) { $code = 1; break }
            }
        }
    }
    if ($List -and $operations) {
        $others = @($questions | Where-Object { -not $_[4] })
        if ($others) { Write-Host "`nSecrets demandés pour ntlike :"; $others | ForEach-Object { Write-Host ('  ' + $_[0] + '  ' + $_[1]) } }
    }
    if (-not $List -and $operations -and $code -eq 0) { Write-Host 'Terminé.' }
}
finally {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
exit $code
