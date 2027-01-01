# =============================================================================
# Bibliothèque NTLike de post-installation : commandes de première session du preset (Windows PowerShell 4.0 et suivants).
#
# Windows lance celles d'un fichier de réponses pendant la première session, et peut les perdre si la phase système redémarre alors
# l'ordinateur. FirstLogon.ps1 les lance donc lui-même, après cette phase. Elles sont dans Scripts\FirstLogonCommands.txt, une par ligne ;
# aucun journal ne les cite, car elles peuvent contenir un mot de passe.
# =============================================================================

function Get-NtlikeLaunchedCommandsPath { return (Join-Path (Split-Path -Parent $script:NtlikeRunMarker) 'FirstLogon.commands') }

function Test-NtlikeCommandLaunched {
    # Vrai si cette commande a déjà été lancée : une phase refaite (échecs sans élévation, avancement illisible) ne la relance pas.
    param([Parameter(Mandatory = $true)][int]$Number)

    $path = Get-NtlikeLaunchedCommandsPath
    if (-not [System.IO.File]::Exists($path)) { return $false }
    try { return (@([System.IO.File]::ReadAllLines($path)) -contains ('{0} {1}' -f $script:NtlikeBuildStamp, $Number)) }
    catch { return $false }
}

function Add-NtlikeLaunchedCommand {
    # Noté avant le lancement : une commande qui redémarre elle-même l'ordinateur n'est pas relancée.
    param([Parameter(Mandatory = $true)][int]$Number)

    try {
        $path = Get-NtlikeLaunchedCommandsPath
        $null = [System.IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [System.IO.File]::AppendAllText($path, ('{0} {1}' -f $script:NtlikeBuildStamp, $Number) + "`r`n")
    }
    catch {
        Write-NtlikeLog -Message ('Lancement non noté : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeAnswerFileCommand {
    # Vrai si un fichier de réponses de l'ordinateur contient aussi cette commande (clone, fichier ajouté au déploiement) : Windows la lance.
    param([Parameter(Mandatory = $true)][string]$Line)

    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try {
            $document = New-Object System.Xml.XmlDocument
            $document.XmlResolver = $null
            $document.Load($file)
            foreach ($node in @($document.SelectNodes('//*[local-name()="FirstLogonCommands"]/*[local-name()="SynchronousCommand"]/*[local-name()="CommandLine"]'))) {
                if ($node.InnerText.Trim() -ceq $Line) { return $true }
            }
        }
        catch { }
    }

    return $false
}

function Get-NtlikeShutdownDelay {
    # Secondes avant l'arrêt de Windows, ou la fermeture de la session, que cette ligne demande ; $null si elle n'en demande pas.
    param([string]$Line)

    if ($Line -match '\b(Restart|Stop)-Computer\b|\blogoff(\.exe)?"?\s*$') { return 0 }
    if ($Line -notmatch '\bshutdown(\.exe)?"?\s+(?<options>.*)$') { return $null }
    $options = $Matches['options']
    if ($options -notmatch '(^|\s)[/-](?<action>r|g|sg|s|p|l)\b') { return $null }
    $action = $Matches['action']
    if ($options -match '(^|\s)[/-]t\s*(?<delay>\d{1,9})\b') { return [int]$Matches['delay'] }
    if (@('p', 'l') -contains $action) { return 0 }
    return 30
}

function Wait-NtlikeShutdown {
    # Une commande vient de demander l'arrêt de Windows : l'étape suivante ne commence qu'après lui, à la reprise de la phase.
    param([Parameter(Mandatory = $true)][int]$Seconds)

    Write-NtlikeLog -Message 'Cette commande arrête Windows ou ferme la session : la suite l''attend.'
    for ($waited = 0; $waited -lt $Seconds; $waited += 10) { Start-Sleep -Seconds 10 }
    Write-NtlikeLog -Message 'Windows ne s''est pas arrêté : la suite commence.' -Level Warning
}

function Start-NtlikeCommandLine {
    # Lance cette ligne dans sa propre console et l'attend. Renvoie son code de sortie ; $null si elle dure encore après ce délai.
    param([Parameter(Mandatory = $true)][string]$Line, [Parameter(Mandatory = $true)][int]$TimeoutMinutes)

    if (-not ('NtlikeCommand' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class NtlikeCommand
{
    private const uint NewConsole = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved;
        public string Desktop;
        public string Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int Columns;
        public int Rows;
        public int Fill;
        public int Flags;
        public short Show;
        public short ReservedSize;
        public IntPtr ReservedData;
        public IntPtr Input;
        public IntPtr Output;
        public IntPtr Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process; public IntPtr Thread; public int ProcessId; public int ThreadId; }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder line, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo startup, out ProcessInformation process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out int code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    public static int? Run(string line, string folder, uint milliseconds)
    {
        StartupInfo startup = new StartupInfo();
        startup.Size = Marshal.SizeOf(typeof(StartupInfo));
        ProcessInformation process;
        if (!CreateProcess(null, new StringBuilder(line), IntPtr.Zero, IntPtr.Zero, false, NewConsole, IntPtr.Zero, folder, ref startup, out process)) { throw new Win32Exception(); }
        CloseHandle(process.Thread);
        try
        {
            if (WaitForSingleObject(process.Process, milliseconds) != 0) { return null; }
            int code;
            if (!GetExitCodeProcess(process.Process, out code)) { throw new Win32Exception(); }
            return code;
        }
        finally
        {
            CloseHandle(process.Process);
        }
    }
}
'@
    }

    try {
        return [NtlikeCommand]::Run($Line, (Join-Path $env:SystemRoot 'System32'), [uint32](60000 * $TimeoutMinutes))
    }
    catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -isnot [System.ComponentModel.Win32Exception]) { throw }
        throw ('commande non lancée : {0} (erreur {1})' -f $cause.Message.Replace('%1', 'Ce fichier').TrimEnd('.'), $cause.NativeErrorCode)
    }
}

function Invoke-NtlikeFirstLogonCommand {
    <#
    .SYNOPSIS
        Lance une commande de première session du preset, comme Windows lance celles d'un fichier de réponses : une seule fois, dans sa
        propre fenêtre, et sans que son code de sortie arrête quoi que ce soit.
    #>
    param([Parameter(Mandatory = $true)][int]$Number, [int]$TimeoutMinutes = 60)

    $reason = $null
    $line = $null
    # Une coupure pendant l'étape la fait recommencer, commande comprise.
    $cut = ($script:NtlikeInterruptedStep -gt 0) -and ($script:NtlikeInterruptedStep -eq $script:NtlikeStepNumber)
    if ((-not $cut) -and (Test-NtlikeCommandLaunched -Number $Number)) { $reason = 'déjà lancée' }
    elseif ((Get-NtlikeSetupState) -eq 'Audit') { $reason = 'mode audit' }
    else {
        $line = @([System.IO.File]::ReadAllLines((Get-NtlikeCommandsPath)))[$Number - 1]
        if (-not $line) { throw 'commande absente de Scripts\FirstLogonCommands.txt' }
        if (Test-NtlikeAnswerFileCommand -Line $line) { $reason = 'lancée par Windows, depuis un fichier de réponses' }
    }

    if ($reason) {
        Write-NtlikeLog -Message ('Commande ignorée : {0}.' -f $reason)
        Set-NtlikeStepStatus -Status 'Skipped' -Message $reason
        return
    }

    Add-NtlikeLaunchedCommand -Number $Number
    $code = Start-NtlikeCommandLine -Line ([Environment]::ExpandEnvironmentVariables($line)) -TimeoutMinutes $TimeoutMinutes
    if ($null -eq $code) {
        Write-NtlikeLog -Message ('Toujours en cours après {0} min : la suite commence.' -f $TimeoutMinutes) -Level Warning
        return
    }

    Write-NtlikeLog -Message ('Code de sortie : {0}' -f $code)
    $delay = Get-NtlikeShutdownDelay -Line $line
    if (($code -eq 0) -and ($null -ne $delay) -and ($delay -le 600)) { Wait-NtlikeShutdown -Seconds ($delay + 120) }
}
