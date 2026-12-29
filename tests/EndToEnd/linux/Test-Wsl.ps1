<#
.SYNOPSIS
  Essaie sur un vrai Windows tout ce que NTLike demande à WSL 2, avec le vrai ntlike.exe : une ligne par contrôle.
.DESCRIPTION
  Installe la distribution « NTLike », construit des images, coupe une construction, exporte, réinstalle sans Internet, puis retire tout.
  Les autres distributions et .wslconfig ne sont pas touchés ; les réglages de NTLike sont remis à la fin.
  Code de sortie : nombre d'échecs ; 3010 : WSL vient d'être installé, redémarrer Windows puis relancer.
.PARAMETER Program
  ntlike.exe à essayer.
.PARAMETER Image
  ISO Ubuntu Server ; sans elle, celle de releases.ubuntu.com est téléchargée et contrôlée.
.PARAMETER Quick
  Saute le script bash seul, le partage réseau, le chemin long, le compte SYSTEM et l'arrêt automatique.
.PARAMETER Force
  Refait la distribution « NTLike » si elle existe déjà.
.PARAMETER Keep
  Garde la distribution et le dossier de travail.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $Image,
    [string] $ImageUrl = 'https://releases.ubuntu.com/26.04.1/ubuntu-26.04.1-live-server-amd64.iso',
    [string] $WorkDirectory = (Join-Path $env:SystemDrive '\ntlike-wsl'),
    [string] $ReportDirectory,
    [switch] $Quick,
    [switch] $Force,
    [switch] $Keep
)
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'Common.ps1')

$distribution = 'NTLike'
$utf8 = New-Object System.Text.UTF8Encoding $false
$settingsFile = Join-Path $env:APPDATA 'NTLike\settings.json'
$wslConfig = Join-Path $env:USERPROFILE '.wslconfig'
$text = "Été à Nîmes « ça » € 'x'"
$secret = 'Été-7$x%&é' + [Guid]::NewGuid().ToString('N')
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath
# Espaces, accents, apostrophe et parenthèses : le dossier de travail les a tous.
$root = Join-Path $WorkDirectory "essai d'été (1)"

function ConvertTo-Argument([string] $Value) {
    if ($Value -and $Value -notmatch '[\s"]') { return $Value }
    '"' + ($Value -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}

function Start-Program([string] $FilePath, [string[]] $Arguments) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $FilePath
    $info.Arguments = ($Arguments | ForEach-Object { ConvertTo-Argument $_ }) -join ' '
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $utf8
    $info.StandardErrorEncoding = $utf8
    $info.WorkingDirectory = [Environment]::SystemDirectory
    $info.EnvironmentVariables['WSL_UTF8'] = '1'
    # Lancé depuis PowerShell 7, Windows PowerShell ne trouverait pas ses propres modules.
    $info.EnvironmentVariables.Remove('PSModulePath')
    [System.Diagnostics.Process]::Start($info)
}

# Lance un programme jusqu'au bout : code, sortie, erreurs, durée. -InputText part en UTF-8 sur son entrée.
function Invoke-Program {
    param([string] $FilePath, [string[]] $Arguments, [string] $InputText, [int] $TimeoutSeconds = 3600)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Program $FilePath $Arguments
    $output = $process.StandardOutput.ReadToEndAsync()
    $errors = $process.StandardError.ReadToEndAsync()
    try {
        if ($InputText) { $bytes = $utf8.GetBytes($InputText); $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length) }
        $process.StandardInput.BaseStream.Close()
    }
    catch [IO.IOException] { Write-Verbose "Entrée non lue par $FilePath." }
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) { $process.Kill(); throw "toujours en marche après $TimeoutSeconds s : $(Split-Path -Leaf $FilePath) $($Arguments -join ' ')" }
    $process.WaitForExit()
    [pscustomobject]@{ Code = $process.ExitCode; Text = $output.Result.Trim(); Errors = $errors.Result.Trim(); Seconds = $watch.Elapsed.TotalSeconds }
}

function Invoke-Ntlike([string[]] $Arguments) {
    Write-Host "> ntlike $($Arguments -join ' ')"
    $result = Invoke-Program $Program $Arguments
    if ($result.Code -ne 0) { Write-Host (@($result.Text, $result.Errors) -join "`n") }
    $result
}

function Get-Status { (Invoke-Program $Program @('linux', 'status', '--linux-host', 'wsl', '--json') -TimeoutSeconds 300).Text | ConvertFrom-Json }

# Script bash joué en root dans la distribution, sans NTLike.
function Invoke-Linux([string] $Script, [int] $TimeoutSeconds = 600) {
    Invoke-Program $wsl @('--distribution', $distribution, '--user', 'root', '--exec', '/bin/bash', '-s') ($Script -replace "`r`n", "`n") $TimeoutSeconds
}

# Sortie entière d'un script exporté, dans le journal de l'essai s'il échoue : l'erreur n'en montre que la fin.
function Assert-Script($Result) {
    if ($Result.Code -ne 0) { Write-Host (@($Result.Text, $Result.Errors) -join "`n") }
    Assert-Success $Result
}

function ConvertTo-LinuxPath([string] $Path) { '/mnt/' + $Path.Substring(0, 1).ToLowerInvariant() + $Path.Substring(2).Replace('\', '/') }
function ConvertTo-BashText([string] $Value) { "'" + $Value.Replace("'", "'\''") + "'" }
function Get-Sessions { [int](Invoke-Linux 'pgrep -cf "^/bin/bash /run/ntlike/[.]ntlike-session" || true').Text }
function Get-Distributions { @((Invoke-Program $wsl @('--list', '--quiet') -TimeoutSeconds 60).Text -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ -and $_ -ne $distribution } | Sort-Object) }
function Get-Fingerprint([string] $Path) { if (Test-Path -LiteralPath $Path) { (Get-FileHash -LiteralPath $Path).Hash } else { 'absent' } }

# Contrôle qui réussit quand son bloc ne lève rien ; ce qu'il rend est affiché.
function Confirm-Step([string] $StepName, [scriptblock] $StepTest) {
    $stepWatch = [Diagnostics.Stopwatch]::StartNew()
    try { $stepDetail = @(& $StepTest) -join ' ; '; $stepState = 'OK' }
    catch { $stepDetail = $_.Exception.Message; $stepState = 'ECHEC' }
    Add-Check $StepName $stepState ('{0:n1} s{1}' -f $stepWatch.Elapsed.TotalSeconds, $(if ($stepDetail) { " ; $stepDetail" }))
}
function Assert-That($Condition, [string] $Otherwise) { if (-not $Condition) { throw $Otherwise } }
function Assert-Success($Result) { Assert-That ($Result.Code -eq 0) "code $($Result.Code) : $((@($Result.Text -split '\r?\n') + @($Result.Errors -split '\r?\n') | Where-Object { $_ } | Select-Object -Last 3) -join ' ')" }

function Write-Preset([string] $Path, [switch] $WithSecret) {
    $preset = [ordered]@{
        schemaVersion = 1; name = 'Essai WSL'; system = 'linux'
        linux = [ordered]@{
            packages = [ordered]@{ install = @('tree'); remove = @('snapd') }
            files = [ordered]@{ write = @(@{ path = '/etc/ntlike-essai'; content = "$text`n" }); remove = @('/usr/share/doc') }
        }
    }
    if ($WithSecret) { $preset.linux.scripts = @{ items = @(@{ name = 'Secret'; content = 'printf %s "$1" > /etc/ntlike-secret'; secretArguments = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_SECRET' } }) } }
    [IO.File]::WriteAllText($Path, ($preset | ConvertTo-Json -Depth 8), $utf8)
}

# Résultat d'une construction : ISO, ou couche seule.
function Get-Result([string] $Workspace) {
    $result = Get-ChildItem -LiteralPath (Join-Path $Workspace 'Output') -Recurse -File | Where-Object { $_.Extension -in '.iso', '.squashfs', '.erofs' } | Sort-Object Length -Descending | Select-Object -First 1
    Assert-That $result 'aucun résultat dans Output'
    $result.FullName
}

# Lit le résultat avec les outils de Linux : le fichier, le paquet et le secret demandés sont dans une couche.
function Confirm-Result([string] $LinuxPath, [string] $Secret) {
    $check = Invoke-Linux @"
set -euo pipefail
result=$(ConvertTo-BashText $LinuxPath)
expected=$(ConvertTo-BashText $text)
secret=$(ConvertTo-BashText $Secret)
layers=("`$result")
if [[ `$result == *.iso ]]; then
    mkdir -p /run/essai-iso
    mount -o loop,ro "`$result" /run/essai-iso
    trap 'umount /run/essai-iso' EXIT
    mapfile -t layers < <(find /run/essai-iso -name '*.squashfs')
    xorriso -indev "`$result" -report_el_torito plain 2>/dev/null | grep -i 'boot img' | head -4 || true
fi
for layer in "`${layers[@]}"; do
    [[ `$(unsquashfs -cat "`$layer" etc/ntlike-essai 2>/dev/null) == "`$expected" ]] || continue
    [[ `$(unsquashfs -l "`$layer" usr/bin/tree 2>/dev/null) == *usr/bin/tree* ]] || { echo "paquet tree absent de `${layer##*/}"; exit 1; }
    [[ -z "`$secret" || `$(unsquashfs -cat "`$layer" etc/ntlike-secret 2>/dev/null) == "`$secret" ]] || { echo "secret absent de `${layer##*/}, ou changé"; exit 1; }
    echo "fichier et paquet lus dans `${layer##*/}"
    exit 0
done
echo "fichier absent de `${#layers[@]} couche(s)"
exit 1
"@
    Assert-Success $check
    $check.Text
}

function Invoke-Build([string] $Workspace, [string] $Source) {
    $build = Invoke-Ntlike @('build', $presetFile, '--source', $Source, '--workspace', $Workspace, '--linux-host', 'wsl', '--yes')
    Assert-Success $build
    $file = Get-Result $Workspace
    Confirm-Result (ConvertTo-LinuxPath $file)
    '{0:n0} Mo en {1:n0} s' -f ((Get-Item -LiteralPath $file).Length / 1MB), $build.Seconds
}

function Complete-Test {
    if (-not $ReportDirectory) { $script:ReportDirectory = Join-Path $WorkDirectory 'rapport' }
    Save-Checks $script:ReportDirectory 'wsl' | Select-Object -Last 1
}

New-Item -ItemType Directory -Force -Path $root | Out-Null
$savedSettings = if (Test-Path -LiteralPath $settingsFile) { [IO.File]::ReadAllBytes($settingsFile) }
$configBefore = Get-Fingerprint $wslConfig
$wsl = Join-Path $env:SystemRoot 'System32\wsl.exe'
$presetFile = Join-Path $root 'essai.ntlike.json'
Write-Preset $presetFile

Write-Section 'Installation'
$status = Get-Status
Write-Host ($status | Format-List | Out-String).Trim()
Add-Check 'État lu avant toute installation' $(if ($status.state -in 'wslMissing', 'platformOff', 'distributionMissing', 'ready', 'distributionOutdated') { 'OK' } else { 'ECHEC' }) "$($status.state) : $($status.message)"
if ($status.state -in 'ready', 'distributionOutdated', 'distributionBroken' -and -not $Force) { throw 'La distribution « NTLike » existe déjà : relancez avec -Force pour la refaire.' }
$others = if ($status.state -in 'wslMissing', 'platformOff') { @() } else { Get-Distributions }

$install = Invoke-Ntlike @('linux', $(if ($Force -and $status.state -notin 'wslMissing', 'platformOff', 'distributionMissing') { 'repair' } else { 'install' }), '--linux-host', 'wsl', '--yes')
if ($install.Code -eq 11) {
    Add-Check 'Installation de WSL' 'OK' 'redémarrage nécessaire'
    [void](Complete-Test)
    exit 3010
}

try {
    Confirm-Step 'Installation de WSL et de la distribution' { Assert-Success $install; '{0:n0} s' -f $install.Seconds }
    $status = Get-Status
    Confirm-Equal 'Système prêt' 'ready' $status.state
    if ($status.state -ne 'ready') { throw "WSL 2 inutilisable : $($status.state), $($status.message) $($status.detail)" }
    Confirm-That 'Ubuntu 26.04, noyau et version de WSL lus' { $status.system -like 'Ubuntu 26.04*' -and $status.kernel -and $status.wslVersion } "$($status.system), $($status.kernel), WSL $($status.wslVersion)"
    Confirm-Equal 'Aucun programme absent' 0 @($status.missingPrograms).Count
    Confirm-That 'Place libre et cache lus' { $status.freeSpace -gt 0 -and $null -ne $status.cacheSize } ('{0:n1} Go libres' -f ($status.freeSpace / 1GB))
    Confirm-Step 'Deuxième installation : rien à faire' { $again = Invoke-Ntlike @('linux', 'install', '--linux-host', 'wsl', '--yes'); Assert-Success $again; Assert-That ($again.Seconds -lt 60) 'trop longue' }
    Confirm-Step 'ntlike tools montre le système Linux' { $tools = Invoke-Ntlike @('tools', '--json'); Assert-Success $tools; Assert-That (($tools.Text | ConvertFrom-Json).linux) 'absent' }
    Confirm-Step 'État affiché avec ses accents' { $shown = Invoke-Ntlike @('linux', 'status', '--linux-host', 'wsl'); Assert-Success $shown; Assert-That ($shown.Text -cmatch 'Système' -and $shown.Text -cmatch 'Prêt') $shown.Text }

    Write-Section 'Distribution'
    Confirm-Step 'Aucun programme Windows ne démarre depuis Linux' { $interop = Invoke-Linux '/mnt/c/Windows/System32/cmd.exe /c ver'; Assert-That ($interop.Code -ne 0) 'cmd.exe a démarré' }
    Confirm-Step 'Réglages de la distribution' { $settings = Invoke-Linux 'id -un; hostname; cat /proc/1/comm; mount | grep " /mnt/c "'; Assert-Success $settings; Assert-That ($settings.Text -match '^root\s') $settings.Text; ($settings.Text -split '\r?\n') -join ', ' }
    foreach ($kind in 'overlay', 'squashfs', 'erofs', 'iso9660', 'vfat', 'ext4') {
        Confirm-Step "Noyau : $kind" { Assert-Success (Invoke-Linux "grep -qw $kind /proc/filesystems || modprobe $kind") }
    }
    Confirm-Step 'Noyau : périphériques en boucle' { Assert-Success (Invoke-Linux 'losetup -f >/dev/null') }
    Confirm-Step 'Noyau : programmes d''un autre processeur (binfmt_misc)' { Assert-Success (Invoke-Linux 'unshare -m sh -c "mountpoint -q /proc/sys/fs/binfmt_misc || mount -t binfmt_misc x /proc/sys/fs/binfmt_misc; test -w /proc/sys/fs/binfmt_misc/register"') }

    Write-Section 'Constructions'
    if (-not $Image) {
        $Image = Join-Path $WorkDirectory (Split-Path -Leaf $ImageUrl)
        Save-Download $ImageUrl $Image
        $sums = (Invoke-WebRequest -UseBasicParsing -Uri ($ImageUrl.Substring(0, $ImageUrl.LastIndexOf('/')) + '/SHA256SUMS')).Content
        if ($sums -is [byte[]]) { $sums = $utf8.GetString($sums) }
        Confirm-That 'Image téléchargée intacte' { $sums -match ('(?im)^' + (Get-FileHash -LiteralPath $Image).Hash + ' .*' + [regex]::Escape((Split-Path -Leaf $Image)) + '\s*$') }
    }
    $Image = (Resolve-Path -LiteralPath $Image).ProviderPath
    Confirm-Step 'Première construction' { Invoke-Build (Join-Path $root 'un') $Image }
    Confirm-Step 'Deuxième construction, avec le cache' { Invoke-Build (Join-Path $root 'deux') $Image }
    Confirm-That 'Aucune session, aucun montage, aucune boucle après une construction' {
        $left = Invoke-Linux 'losetup -l -n; grep -c ntlike /proc/mounts || true'
        (Get-Sessions) -eq 0 -and $left.Text -eq '0'
    }
    Confirm-Step 'Script PowerShell exporté, joué sans NTLike' {
        $workspace = Join-Path $root 'powershell'; $script = Join-Path $root 'construction.ps1'; $preset = Join-Path $root 'secret.ntlike.json'; $secrets = Join-Path $root 'secrets'
        Write-Preset $preset -WithSecret
        Assert-Success (Invoke-Ntlike @('export-script', $preset, '--source', $Image, '--workspace', $workspace, '--linux-host', 'wsl', '-o', $script))
        $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'; $arguments = '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script
        $steps = Invoke-Program $shell ($arguments + '-List') -TimeoutSeconds 120
        Assert-Script $steps
        Assert-That (@($steps.Text -split '\r?\n' | Where-Object { $_ -match '^\d{3}  \S' }).Count -gt 9) "étapes mal affichées par -List : $($steps.Text)"
        Assert-That ($steps.Text -match '(?m)^\s+NTLIKE_ESSAI_SECRET\s') "secret absent de -List : $($steps.Text)"
        Assert-That (-not (Test-Path -LiteralPath $workspace)) '-List a écrit dans l''espace de travail'
        New-Item -ItemType Directory -Path $secrets | Out-Null
        [IO.File]::WriteAllText((Join-Path $secrets 'NTLIKE_ESSAI_SECRET'), $secret, $utf8)
        $run = Invoke-Program $shell ($arguments + '-Secrets' + $secrets) -TimeoutSeconds 1500
        Assert-That (-not ($run.Text + $run.Errors).Contains($secret)) 'le secret est dans la sortie du script'
        Assert-Script $run
        Confirm-Result (ConvertTo-LinuxPath (Get-Result $workspace)) $secret; '{0:n0} s' -f $run.Seconds
    }
    if (-not $Quick) { Confirm-Step 'Script bash exporté, joué dans la distribution' {
        $workspace = Join-Path $root 'script'; $script = Join-Path $root 'construction.sh'
        Assert-Success (Invoke-Ntlike @('export-script', $presetFile, '--source', $Image, '--workspace', $workspace, '--linux-host', 'wsl', '-o', $script))
        $run = Invoke-Linux ('bash ' + (ConvertTo-BashText (ConvertTo-LinuxPath $script)) + ' </dev/null') 1500
        Assert-Script $run
        Confirm-Result (ConvertTo-LinuxPath (Get-Result $workspace)); '{0:n0} s' -f $run.Seconds
    } }

    Write-Section 'Construction coupée'
    Confirm-Step 'ntlike.exe tué : la session Linux disparaît' {
        $build = Start-Program $Program @('build', $presetFile, '--source', $Image, '--workspace', (Join-Path $root 'coupe'), '--linux-host', 'wsl', '--yes')
        [void]$build.StandardOutput.ReadToEndAsync(); [void]$build.StandardError.ReadToEndAsync()
        try {
            $limit = (Get-Date).AddMinutes(5)
            while ((Invoke-Linux 'pgrep -c "^(dpkg|apt-get)$" || true').Text -eq '0') {
                Assert-That (-not $build.HasExited) "construction finie avant la coupure, code $(if ($build.HasExited) { $build.ExitCode })"
                Assert-That ((Get-Date) -lt $limit) 'le retrait du paquet n''a pas commencé'
                Start-Sleep -Milliseconds 300
            }
        }
        finally { if (-not $build.HasExited) { $build.Kill() } }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while ((Get-Sessions) -ne 0) { Assert-That ($watch.Elapsed.TotalSeconds -lt 60) 'encore là après 60 s'; Start-Sleep -Milliseconds 300 }
        'disparue en {0:n1} s' -f $watch.Elapsed.TotalSeconds
        $programs = Invoke-Linux 'pgrep -c "^(dpkg|apt-get|unsquashfs|mksquashfs)$" || true'; Assert-That ($programs.Text -eq '0') "$($programs.Text) programme(s) encore en marche"
    }
    Confirm-That 'Aucun wsl.exe oublié sous Windows' { Start-Sleep -Seconds 3; @(Get-CimInstance Win32_Process -Filter "Name='wsl.exe'" | Where-Object { $_.CommandLine -match "\b$distribution\b" }).Count -eq 0 }
    Confirm-Step 'Nettoyage : cache et restes effacés' {
        $before = Get-Status
        Assert-Success (Invoke-Ntlike @('linux', 'clean', '--linux-host', 'wsl'))
        $after = Get-Status
        Assert-That ($after.cacheSize + $after.leftoverSize -lt 1MB) "$($after.cacheSize) + $($after.leftoverSize) octets restants"
        '{0:n0} Mo de cache et {1:n0} Mo de restes avant' -f ($before.cacheSize / 1MB), ($before.leftoverSize / 1MB)
    }
    Confirm-Step 'Construction suivante' { Invoke-Build (Join-Path $root 'trois') $Image }

    if (-not $Quick) {
        Write-Section 'Chemins et compte'
        Confirm-Step 'Image lue sur un partage réseau' { Invoke-Build (Join-Path $root 'partage') ('\\localhost\{0}${1}' -f $Image.Substring(0, 1), $Image.Substring(2)) }
        Confirm-Step 'Espace de travail de plus de 260 caractères' {
            $long = Join-Path $root 'long'; 1..5 | ForEach-Object { $long += '\' + ('d' * 50) }
            $build = Invoke-Ntlike @('build', $presetFile, '--source', $Image, '--workspace', $long, '--linux-host', 'wsl', '--yes')
            Assert-Success $build
            $found = Invoke-Linux ('ls ' + (ConvertTo-BashText (ConvertTo-LinuxPath "$long\Output")))
            Assert-Success $found; Assert-That $found.Text 'Output est vide'; "$($long.Length) caractères"
        }
        $isAdministrator = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if ($isAdministrator) {
            Confirm-Step 'Compte SYSTEM reconnu et expliqué' {
                $task = 'ntlike-essai-systeme'; $answer = Join-Path $env:SystemRoot "Temp\$task.json"; $command = Join-Path $env:SystemRoot "Temp\$task.cmd"
                [IO.File]::WriteAllLines($command, @('@echo off', 'chcp 65001 >nul', "`"$Program`" linux status --linux-host wsl --json >`"$answer`" 2>&1", "echo fin >`"$answer.fin`""), $utf8)
                try {
                    & schtasks.exe /Create /F /TN $task /SC ONCE /ST 23:59 /RU SYSTEM /TR $command | Out-Null
                    & schtasks.exe /Run /TN $task | Out-Null
                    for ($i = 0; $i -lt 60 -and -not (Test-Path -LiteralPath "$answer.fin"); $i++) { Start-Sleep -Seconds 1 }
                    $reply = [IO.File]::ReadAllText($answer) | ConvertFrom-Json
                    Assert-That ($reply.state -eq 'systemAccount') "$($reply.state) : $($reply.message) $($reply.detail)"
                    $reply.message
                }
                finally { & schtasks.exe /Delete /F /TN $task | Out-Null; Remove-Item -LiteralPath $answer, "$answer.fin", $command -ErrorAction SilentlyContinue }
            }
        }
        else { Add-Check 'Compte SYSTEM reconnu et expliqué' 'IGNORE' 'console sans droits d''administrateur' }
        Confirm-Step 'Construction après l''arrêt automatique de WSL' {
            Start-Sleep -Seconds 90
            $running = (Invoke-Program $wsl @('--list', '--running', '--quiet') -TimeoutSeconds 60).Text
            $state = Get-Status; Assert-That $state.ready $state.message
            'en marche après 90 s : {0}' -f $(if ($running) { ($running -split '\r?\n') -join ', ' } else { 'aucune' })
        }
    }

    Write-Section 'Sans Internet, réparation, retrait'
    $archive = Join-Path $root 'ntlike-linux.tar.gz'
    Confirm-Step 'Distribution exportée' { Assert-Success (Invoke-Ntlike @('linux', 'export', '-o', $archive)); '{0:n0} Mo' -f ((Get-Item -LiteralPath $archive).Length / 1MB) }
    Confirm-Step 'Distribution refaite à partir de l''export' { Assert-Success (Invoke-Ntlike @('linux', 'repair', '--linux-host', 'wsl', '--distribution', $archive, '--yes')); $state = Get-Status; Assert-That $state.ready $state.message }
    $folder = Join-Path $env:LOCALAPPDATA 'NTLike\Linux'
    Confirm-Step 'Distribution retirée, disque compris' {
        Assert-Success (Invoke-Ntlike @('linux', 'remove', '--linux-host', 'wsl', '--yes'))
        Assert-That ((Get-Status).state -eq 'distributionMissing') (Get-Status).state
        Assert-That (-not (Test-Path -LiteralPath (Join-Path $folder 'ext4.vhdx'))) 'ext4.vhdx est encore là'
    }
    Confirm-Step 'Installation dans un autre dossier, sans Internet' {
        $elsewhere = Join-Path $root 'Linux'
        Assert-Success (Invoke-Ntlike @('linux', 'set', '--wsl-dir', $elsewhere))
        Assert-Success (Invoke-Ntlike @('linux', 'install', '--linux-host', 'wsl', '--distribution', $archive, '--yes'))
        Assert-That (Test-Path -LiteralPath (Join-Path $elsewhere 'ext4.vhdx')) 'le disque n''est pas dans ce dossier'
        $state = Get-Status; Assert-That $state.ready $state.message
    }
    Confirm-Step 'Construction dans la distribution réinstallée' { Invoke-Build (Join-Path $root 'quatre') $Image }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Write-Section 'Remise en état'
    if (-not $Keep) {
        Confirm-Step 'Distribution retirée' {
            if ((Get-Status).state -ne 'distributionMissing') { Assert-Success (Invoke-Ntlike @('linux', 'remove', '--linux-host', 'wsl', '--yes')) }
            Assert-That ((Get-Status).state -eq 'distributionMissing') (Get-Status).state
        }
        # Le préfixe \\?\ permet de retirer les chemins longs.
        & "$env:SystemRoot\System32\cmd.exe" /c rd /s /q "\\?\$root"
    }
    if ($savedSettings) { [IO.File]::WriteAllBytes($settingsFile, $savedSettings) } elseif (Test-Path -LiteralPath $settingsFile) { Remove-Item -LiteralPath $settingsFile }
    Confirm-Equal 'Autres distributions intactes' ($others -join ', ') ((Get-Distributions) -join ', ')
    Confirm-Equal '.wslconfig intact' $configBefore (Get-Fingerprint $wslConfig)
}
exit (Complete-Test)
