# =============================================================================
# Bibliothèque NTLike de post-installation : lancement de la phase système (Windows PowerShell 4.0 et suivants).
#
# Windows n'exécute pas SetupComplete.cmd avec une clé OEM, sauf sur les éditions Entreprise et Server. D'autres
# déclencheurs, écrits dans l'image, lancent donc le même PostSetup.ps1 (paramètre -Trigger) :
#   SetupComplete  Windows\Setup\Scripts\SetupComplete.cmd ;
#   PostOobe       valeur « NTLike » de HKLM\SYSTEM\Setup\FirstBoot\PostOobe, au même moment que SetupComplete.cmd ;
#   PreOobe        valeur « NTLike » de HKLM\SYSTEM\Setup\FirstBoot\PreOobe, ou Specialize : commande du fichier de réponses ;
#   Startup        tâche SYSTEM \NTLike\PostSetupLaunch, au démarrage. Le service NTLikeLaunch, écrit dans l'image, crée la
#                  tâche au premier démarrage puis s'efface. La tâche attend la fin de l'installation et de l'OOBE.
# Le premier qui prend le verrou NTLike-PostSetup fait la phase. Dès que la reprise après redémarrage (Restart.ps1) est
# armée, les autres déclencheurs sont retirés. State\PostSetup.done empêche ensuite toute nouvelle exécution.
#
# Avant l'OOBE, Windows ne supporte pas d'être redémarré : le redémarrage est noté dans State\PostSetup.restart-owed, et la
# tâche le lance une fois l'OOBE terminée ; un redémarrage de Windows survenu entre-temps suffit : une clé volatile du
# Registre, que Windows perd en redémarrant, le constate.
# =============================================================================

$script:NtlikeLaunchService = 'HKLM:\SYSTEM\CurrentControlSet\Services\NTLikeLaunch'
$script:NtlikeRestartMarkKey = 'SOFTWARE\NTLikeRestartOwed'
$script:NtlikeFinalRestartKey = 'SOFTWARE\NTLikeFinalRestart'
$script:NtlikeFirstBootKeys = @('HKLM:\SYSTEM\Setup\FirstBoot\PostOobe', 'HKLM:\SYSTEM\Setup\FirstBoot\PreOobe')

function Get-NtlikeSetupValue {
    # Valeur du Registre qui décrit l'installation de Windows, ou $null.
    param([Parameter(Mandatory = $true)][string]$Key, [Parameter(Mandatory = $true)][string]$Name)
    try {
        $found = Get-NtlikeRegistryValue -Key $Key -Name $Name
        if ($found -and $found.Exists) { return $found.Data }
    }
    catch { }
    return $null
}

function Remove-NtlikeSetupValue {
    param([Parameter(Mandatory = $true)][string]$Name)
    Remove-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name $Name -Force -ErrorAction SilentlyContinue
}

function Test-NtlikeSetupProcess {
    # windeploy.exe conduit l'installation après le premier démarrage, SetupComplete.cmd compris.
    return (@(Get-Process -Name 'windeploy' -ErrorAction SilentlyContinue).Count -gt 0)
}

function Get-NtlikeSetupState {
    <#
    .SYNOPSIS
        État de l'installation de Windows : Setup, Audit, Oobe ou Complete.
    .DESCRIPTION
        ImageState absent (image capturée sans sysprep) ne prouve rien : Windows n'a alors rien à terminer.
    #>
    $state = Get-NtlikeSetupValue -Key 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State' -Name 'ImageState'
    if (-not $state) { $state = Get-NtlikeSetupValue -Key 'HKLM\SYSTEM\Setup\State' -Name 'ImageState' }
    if ($state -like '*_TO_AUDIT') { return 'Audit' }
    foreach ($name in @('SystemSetupInProgress', 'OOBEInProgress')) {
        $value = Get-NtlikeSetupValue -Key 'HKLM\SYSTEM\Setup' -Name $name
        if ($value -and ($value -ne '0')) {
            if ($name -eq 'OOBEInProgress') { return 'Oobe' }
            return 'Setup'
        }
    }

    if ($state -and ($state -ne 'IMAGE_STATE_COMPLETE')) { return 'Setup' }
    if (Test-NtlikeSetupProcess) { return 'Oobe' }
    return 'Complete'
}

function Start-NtlikePause { param([int]$Seconds) Start-Sleep -Seconds $Seconds }

function Get-NtlikePhaseMarkerPath { return (Join-Path $NtlikeRoot 'State\PostSetup.done') }

function Get-NtlikeOwedRestartPath { return (Join-Path $NtlikeRoot 'State\PostSetup.restart-owed') }

function Test-NtlikePostSetupDone {
    # Vrai si la phase système de cette image est terminée. Un avancement enregistré prime : le nettoyage a pu être coupé.
    if (Test-Path -LiteralPath (Get-NtlikeProgressPath -Name 'PostSetup') -PathType Leaf) { return $false }
    try { return ([System.IO.File]::ReadAllText((Get-NtlikePhaseMarkerPath)).Trim() -eq $script:NtlikeBuildStamp) }
    catch { return $false }
}

function Set-NtlikePostSetupDone {
    # Témoin de fin de la phase système, écrit avant l'effacement de son avancement.
    try {
        $path = Get-NtlikePhaseMarkerPath
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
        [System.IO.File]::WriteAllText($path, $script:NtlikeBuildStamp)
    }
    catch {
        Write-NtlikeLog -Message ('Témoin de fin de la phase non écrit : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeLaunchRegistered {
    # Vrai si la tâche de lancement existe, ou si le service qui la crée est encore là.
    try {
        if (Test-Path -LiteralPath $script:NtlikeLaunchService) { return $true }
        return [bool](Get-ScheduledTask -TaskName 'PostSetupLaunch' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue)
    }
    catch {
        return $false
    }
}

function Remove-NtlikeLaunchTask {
    Remove-Item -LiteralPath $script:NtlikeLaunchService -Recurse -Force -ErrorAction SilentlyContinue
    if (Get-ScheduledTask -TaskName 'PostSetupLaunch' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName 'PostSetupLaunch' -TaskPath '\NTLike\' -Confirm:$false -ErrorAction Stop
    }
}

function Remove-NtlikeFirstBootValue {
    foreach ($key in $script:NtlikeFirstBootKeys) {
        Remove-ItemProperty -LiteralPath $key -Name 'NTLike' -Force -ErrorAction SilentlyContinue
    }
}

function Unregister-NtlikeLaunch {
    # Retire les déclencheurs de la phase système. -KeepTask : la tâche doit encore lancer un redémarrage après l'OOBE.
    param([switch]$KeepTask)

    try {
        Remove-NtlikeFirstBootValue
        if (-not $KeepTask) { Remove-NtlikeLaunchTask }
    }
    catch {
        Write-NtlikeLog -Message ('Déclencheurs non retirés : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeBeforeOobe {
    # Vrai si la phase s'exécute pendant l'installation de Windows, où un redémarrage la mettrait en échec.
    return (($script:NtlikeLaunch -eq 'BeforeOobe') -and ((Get-NtlikeSetupState) -ne 'Complete'))
}

function Set-NtlikeRestartMark {
    # Clé volatile : elle disparaît au redémarrage, mais pas à un arrêt hybride (démarrage rapide), qui n'en est pas un.
    # -Progress : redémarrage intermédiaire de ce script ; sans élévation, la clé est celle de l'utilisateur.
    # -Final : dernier redémarrage de la phase système, avec la durée de fonctionnement au moment où il est programmé.
    param([switch]$Progress, [switch]$Final)
    $name = $script:NtlikeRestartMarkKey
    $root = [Microsoft.Win32.Registry]::LocalMachine
    if ($Progress) {
        $name = 'SOFTWARE\NTLikeRestarting' + $script:NtlikeScriptName
        if (($script:NtlikeContext -ne 'System') -and (-not (Test-NtlikeElevated))) { $root = [Microsoft.Win32.Registry]::CurrentUser }
    }

    if ($Final) { $name = $script:NtlikeFinalRestartKey }

    $key = $root.CreateSubKey($name, [Microsoft.Win32.RegistryKeyPermissionCheck]::Default, [Microsoft.Win32.RegistryOptions]::Volatile)
    try { if ($Final) { $key.SetValue('Uptime', [int](Get-NtlikeUptime), [Microsoft.Win32.RegistryValueKind]::DWord) } }
    finally { $key.Close() }
}

function Get-NtlikeFinalRestartUptime {
    # Durée de fonctionnement au moment où le dernier redémarrage a été programmé, ou $null si Windows a redémarré depuis.
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($script:NtlikeFinalRestartKey)
    if ($null -eq $key) { return $null }
    try { return $key.GetValue('Uptime') } finally { $key.Close() }
}

function Test-NtlikeRestartMark {
    # Vrai si Windows n'a pas redémarré depuis Set-NtlikeRestartMark.
    param([switch]$Progress)
    $name = $script:NtlikeRestartMarkKey
    $roots = @([Microsoft.Win32.Registry]::LocalMachine)
    if ($Progress) {
        $name = 'SOFTWARE\NTLikeRestarting' + $script:NtlikeScriptName
        $roots += [Microsoft.Win32.Registry]::CurrentUser
    }

    foreach ($root in $roots) {
        $key = $root.OpenSubKey($name)
        if ($null -ne $key) { $key.Close(); return $true }
    }

    return $false
}

function Test-NtlikeRestartOwed {
    # Vrai si un redémarrage demandé avant l'OOBE reste à faire. Redémarré depuis, l'ordinateur ne le doit plus.
    $path = Get-NtlikeOwedRestartPath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    if (Test-NtlikeRestartMark) { return $true }
    Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    return $false
}

function Request-NtlikeShutdown {
    # Redémarrage de NTLike : aussitôt, ou après l'OOBE si Windows s'installe encore. Renvoie $false s'il est remis à plus tard.
    param([Parameter(Mandatory = $true)][string]$Comment)

    if (-not (Test-NtlikeBeforeOobe)) {
        Invoke-NtlikeShutdown -Comment $Comment
        return $true
    }

    $path = Get-NtlikeOwedRestartPath
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
    [System.IO.File]::WriteAllText($path, $script:NtlikeBuildStamp)
    Set-NtlikeRestartMark
    Write-NtlikeLog -Message 'Redémarrage remis à la fin de l''OOBE.'
    return $false
}

function Get-NtlikeSessionUser {
    # Comptes des sessions ouvertes, sur place ou à distance : la console seule (Get-NtlikeConsoleUser) ne montre ni le Bureau à
    # distance, ni une session déconnectée. Les services de session de Windows répondent sur toutes les éditions, Server Core compris.
    if (-not ('NtlikeSessions' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class NtlikeSessions
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo { public int Id; public IntPtr Station; public int State; }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
    private static extern bool Enumerate(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool Query(IntPtr server, int session, int kind, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")]
    private static extern void Free(IntPtr memory);

    public static string[] Users()
    {
        IntPtr sessions;
        int count;
        if (!Enumerate(IntPtr.Zero, 0, 1, out sessions, out count)) { throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
        List<string> users = new List<string>();
        try
        {
            for (int index = 0; index < count; index++)
            {
                SessionInfo info = (SessionInfo)Marshal.PtrToStructure(new IntPtr(sessions.ToInt64() + (long)index * Marshal.SizeOf(typeof(SessionInfo))), typeof(SessionInfo));
                IntPtr buffer;
                int bytes;
                // 5 : WTSUserName ; vide pour la session des services et pour un écran d'ouverture de session.
                if (!Query(IntPtr.Zero, info.Id, 5, out buffer, out bytes)) { continue; }
                string name = Marshal.PtrToStringUni(buffer);
                Free(buffer);
                if (!string.IsNullOrEmpty(name)) { users.Add(name); }
            }
        }
        finally { Free(sessions); }
        return users.ToArray();
    }
}
'@
    }

    return [NtlikeSessions]::Users()
}

function Test-NtlikeRealUser {
    # Vrai si une personne a une session ouverte ; defaultuser0 est le compte de l'OOBE.
    $users = @()
    try { $users = @(Get-NtlikeSessionUser) } catch { $users = @(Get-NtlikeConsoleUser) }
    foreach ($user in $users) { if ($user -and (($user -split '\\')[-1] -notlike 'defaultuser*')) { return $true } }
    return $false
}

function Wait-NtlikeSetupEnd {
    <#
    .SYNOPSIS
        Attente de la tâche de lancement. Renvoie $true quand la phase peut commencer ou reprendre, $false s'il n'y a rien à
        faire dans ce démarrage : phase terminée, mode audit, ou redémarrage dû lancé.
    .DESCRIPTION
        Deux lectures « Complete » de suite, à cinq secondes : Windows change ces valeurs l'une après l'autre. Personne devant
        l'OOBE : l'attente dure, sans limite. Une session ouverte par une personne depuis dix minutes prouve que l'installation est
        finie, même si Windows n'a jamais remis ces valeurs à zéro.
    #>
    $shown = ''
    $ready = 0
    $turns = 0
    $opened = 0
    while ($true) {
        if ((Test-NtlikePostSetupDone) -and (-not (Test-NtlikeRestartOwed))) {
            Write-NtlikeLog -Message 'La phase système est déjà terminée : les déclencheurs sont retirés.'
            Unregister-NtlikeLaunch
            return $false
        }

        $state = Get-NtlikeSetupState
        if ($state -eq 'Audit') {
            Write-NtlikeLog -Message 'Mode audit : la phase système attendra le prochain démarrage.'
            return $false
        }

        if ($state -eq 'Complete') { $ready++ } else { $ready = 0 }
        if ($ready -gt 0) { $opened = 0 }
        elseif (($turns % 12) -eq 0) {
            # Une fois par minute.
            if (Test-NtlikeRealUser) { $opened++ } else { $opened = 0 }
        }

        $turns++
        if ($opened -gt 10) {
            Write-NtlikeLog -Message ('Windows se dit toujours en cours d''installation ({0}) alors qu''une session est ouverte : la phase commence.' -f $state) -Level Warning
            $state = 'Complete'
            $ready = 2
        }

        if ($ready -ge 2) {
            if (($script:NtlikeLaunch -ne 'FirstLogon') -or (Test-NtlikeRealUser)) {
                if (Test-NtlikeRestartOwed) {
                    Remove-Item -LiteralPath (Get-NtlikeOwedRestartPath) -Force -ErrorAction SilentlyContinue
                    Write-NtlikeLog -Message 'OOBE terminée : le redémarrage demandé pendant l''installation a lieu.'
                    Invoke-NtlikeShutdown -Comment 'NTLike: redemarrage apres l''installation de Windows'
                    return $false
                }

                Write-NtlikeLog -Message 'Installation de Windows terminée : la phase système peut commencer.'
                return $true
            }

            $state = 'Logon'
        }

        if ($state -ne $shown) {
            $shown = $state
            $text = switch ($state) {
                'Setup' { 'Attente : Windows s''installe.' }
                'Oobe' { 'Attente : configuration initiale de Windows (OOBE).' }
                'Logon' { 'Attente de la première ouverture de session.' }
                default { 'Attente : vérification de la fin de l''installation.' }
            }
            Write-NtlikeLog -Message $text
        }

        Start-NtlikePause -Seconds 5
    }
}

function Enter-NtlikeStartupLaunch {
    # Déclencheur « Startup » : attend avant d'ouvrir le journal de la phase ; ses lignes vont dans Launch.log.
    $script:NtlikeWaitingSince = [DateTime]::UtcNow.Ticks
    try {
        foreach ($directory in @($NtlikeLogDir, (Join-Path $env:SystemRoot 'Logs\NTLike'))) {
            try {
                $null = New-Item -ItemType Directory -Path $directory -Force -ErrorAction Stop
                $script:NtlikeLogFile = Join-Path $directory 'Launch.log'
                break
            }
            catch { }
        }

        return (Wait-NtlikeSetupEnd)
    }
    catch {
        Write-NtlikeLog -Message ('Attente interrompue : {0}' -f $_.Exception.Message) -Level Warning
        return $true
    }
    finally {
        $script:NtlikeLogFile = $null
    }
}

function Invoke-NtlikeOriginalSetupComplete {
    # SetupComplete.cmd d'origine de l'image (constructeur, MDT), renommé à la construction : dans un cmd.exe distinct, car un
    # « exit » sans /b arrêterait ce script. Son code de sortie n'est que noté.
    param([Parameter(Mandatory = $true)][string]$Path)
    $code = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList ('/d /c ""{0}""' -f $Path) -WorkingDirectory (Split-Path -Parent $Path) -SuccessExitCodes @(0) -RetryExitCodes @() -TimeoutMinutes 0 -NoThrow
    if ($code -ne 0) { Write-NtlikeLog -Message ('{0} a renvoyé le code {1}.' -f (Split-Path -Leaf $Path), $code) -Level Warning }
}
