# =============================================================================
# Bibliothèque NTLike de post-installation : report, nettoyage et redémarrage (Windows PowerShell 4.0 et suivants).
#
# Report : les logiciels qui dépendent du réseau (winget, Chocolatey, téléchargements) et la suppression
# des fichiers de réponses peuvent être confiés à la tâche planifiée SYSTEM \NTLike\PostSetupDeferred
# (Deferred.ps1 : au démarrage, à l'ouverture de session et toutes les heures pendant trois jours). Un
# logiciel est abandonné après $script:NtlikeDeferredMaxAttempts tentatives ; la suppression des fichiers
# de réponses attend la fin de la première ouverture de session (voir Test-NtlikeFirstLogonPending), sans limite
# du nombre de tentatives ; FirstLogon.ps1 lance la tâche en terminant. L'état est conservé dans
# $NtlikeRoot\State\Deferred.json (modifiable par les seuls administrateurs) ; la liste des logiciels vient
# du script généré, pas de ce fichier.
# =============================================================================

$script:NtlikeDeferredTaskName = 'PostSetupDeferred'
$script:NtlikeDeferredTaskPath = '\NTLike\'
$script:NtlikeDeferredTaskRegistered = $false
$script:NtlikeDeferredLastAttempt = $false
$script:NtlikeFirstLogonDone = $false

function Get-NtlikeStatePath {
    return (Join-Path $NtlikeRoot 'State\Deferred.json')
}

function Get-NtlikeDeferredState {
    # CleanupSince : report de la suppression des fichiers de réponses (SetupComplete) ; LogonSeen : première
    # ouverture de session constatée ensuite. Dates en ticks UTC (0 = inconnue). LogonPassword : suppression du mot de passe de
    # l'ouverture automatique, attendue même si les fichiers de réponses restent.
    $state = @{ Attempts = 0; Cleanup = 'None'; CleanupSince = [long]0; LogonSeen = [long]0; LogonPassword = 'None'; Items = @() }
    $path = Get-NtlikeStatePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $state }
    try {
        $json = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($path))
        $state.Attempts = [int]$json.Attempts
        if ($json.Cleanup) { $state.Cleanup = [string]$json.Cleanup }
        if ($json.CleanupSince) { $state.CleanupSince = [long]$json.CleanupSince }
        if ($json.LogonSeen) { $state.LogonSeen = [long]$json.LogonSeen }
        if ($json.LogonPassword) { $state.LogonPassword = [string]$json.LogonPassword }
        $items = @()
        foreach ($entry in @($json.Items)) {
            if ($null -eq $entry) { continue }
            $items += @{ Key = [string]$entry.Key; Status = [string]$entry.Status; Reason = [string]$entry.Reason }
        }

        $state.Items = $items
    }
    catch {
        Write-NtlikeLog -Message ('État de report illisible ({0}) : il est réinitialisé.' -f $_.Exception.Message) -Level Warning
    }

    return $state
}

function Save-NtlikeDeferredState {
    param([Parameter(Mandatory = $true)][hashtable]$State)

    $path = Get-NtlikeStatePath
    $directory = Split-Path -Parent $path
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }

    $document = [ordered]@{
        Attempts = $State.Attempts
        Cleanup = $State.Cleanup
        CleanupSince = [long]$State.CleanupSince
        LogonSeen = [long]$State.LogonSeen
        LogonPassword = $State.LogonPassword
        Items = @($State.Items | ForEach-Object { [ordered]@{ Key = $_.Key; Status = $_.Status; Reason = $_.Reason } })
    }
    [System.IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $document -Depth 4), $script:NtlikeUtf8Bom)
}

function Get-NtlikeSystemAccountName {
    # Nom localisé du compte SYSTEM (ex. « AUTORITE NT\Système »), à partir de son SID.
    try {
        $sid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
        return $sid.Translate([System.Security.Principal.NTAccount]).Value
    }
    catch {
        return 'SYSTEM'
    }
}

function Register-NtlikeDeferredTask {
    # La tâche a pu se supprimer elle-même entre-temps.
    if ($script:NtlikeDeferredTaskRegistered -and (Get-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction SilentlyContinue)) { return }
    $scriptPath = Join-Path $NtlikeRoot 'Scripts\Deferred.ps1'
    if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
        throw ('Report impossible : {0} est absent.' -f $scriptPath)
    }

    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f $scriptPath
    $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments
    $atStartup = New-ScheduledTaskTrigger -AtStartup
    $atStartup.Delay = 'PT2M'
    $atLogOn = New-ScheduledTaskTrigger -AtLogOn
    $atLogOn.Delay = 'PT5M'
    $hourly = New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(30)) -RepetitionInterval (New-TimeSpan -Hours 1) -RepetitionDuration (New-TimeSpan -Days 3)
    $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
    $null = Register-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -Action $action -Trigger @($atStartup, $atLogOn, $hourly) -Principal $principal -Settings $settings -Force
    $script:NtlikeDeferredTaskRegistered = $true
    Write-NtlikeLog -Message ('Tâche planifiée {0}{1} enregistrée (SYSTEM).' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName)
}

function Add-NtlikeAdministrator {
    # Ajoute un compte aux administrateurs locaux ; faux s'il en faisait déjà partie. Le groupe est trouvé par son SID (son nom dépend de la
    # langue), le compte est donné par le sien. ADSI : Add-LocalGroupMember n'existe pas avant PowerShell 5.1.
    param([Parameter(Mandatory = $true)][string]$Member)

    $name = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([System.Security.Principal.NTAccount]).Value
    $sid = $Member
    if ($Member -notmatch '^S-1-\d') { $sid = (New-Object System.Security.Principal.NTAccount($Member)).Translate([System.Security.Principal.SecurityIdentifier]).Value }
    $group = New-Object System.DirectoryServices.DirectoryEntry('WinNT://./' + $name.Substring($name.IndexOf('\') + 1) + ',group')
    try { $null = $group.psbase.Invoke('Add', 'WinNT://' + $sid) }
    catch {
        # ERROR_MEMBER_IN_ALIAS (1378)
        if ($_.Exception.GetBaseException().HResult -eq -2147023518) { return $false }
        throw
    }

    return $true
}

function Register-NtlikeAdministratorRetry {
    <#
    .SYNOPSIS
        Ajoute des comptes du domaine aux administrateurs locaux au prochain démarrage : avant le redémarrage qui suit la
        jonction, Windows ne résout pas toujours leurs noms. La tâche SYSTEM attend le domaine jusqu'à dix minutes et se supprime
        une fois tous les comptes ajoutés, ou au bout de sept jours.
    #>
    param([Parameter(Mandatory = $true)][string[]]$Members)

    $text = @'
param([string]$LogPath)
for ($try = 1; ($remaining.Count -gt 0) -and ($try -le 20); $try++) {
    if ($try -gt 1) { Start-Sleep -Seconds 30 }
    $remaining = @(foreach ($member in $remaining) {
        $text = "$member est déjà administrateur local."
        try { if (Add-NtlikeAdministrator -Member $member) { $text = "$member ajouté aux administrateurs locaux." } }
        catch {
            $member
            $text = ''
            if ($try -eq 20) { $text = "Impossible d'ajouter $member aux administrateurs locaux : $($_.Exception.Message)" }
        }
        if ($text) { try { [System.IO.File]::AppendAllText($LogPath, ('{0:yyyy-MM-dd HH:mm:ss} {1}{2}' -f (Get-Date), $text, "`r`n"), [System.Text.Encoding]::UTF8) } catch { } }
    })
}
if ($remaining.Count -eq 0) {
    Unregister-ScheduledTask -TaskName 'LocalAdministrators' -TaskPath '\NTLike\' -Confirm:$false
    Remove-Item -LiteralPath $PSCommandPath -Force
}
'@
    try {
        $quoted = @($Members | ForEach-Object { ConvertTo-NtlikeQuoted -Text $_ })
        $text = $text.Replace('param([string]$LogPath)', ('param([string]$LogPath)' + "`r`n" + '$remaining = @(' + ($quoted -join ', ') + ')' + "`r`n" + 'function Add-NtlikeAdministrator {' + ${function:Add-NtlikeAdministrator} + '}'))
        $scriptPath = Join-Path $NtlikeRoot 'Scripts\LocalAdministrators.ps1'
        [System.IO.File]::WriteAllText($scriptPath, $text, $script:NtlikeUtf8Bom)
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -LogPath "{1}"' -f $scriptPath, (Join-Path $NtlikeLogDir 'LocalAdministrators.log')
        $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments
        $trigger = New-ScheduledTaskTrigger -AtStartup
        $trigger.EndBoundary = (Get-Date).AddDays(7).ToString('s')
        $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -DeleteExpiredTaskAfter (New-TimeSpan -Hours 1)
        $null = Register-ScheduledTask -TaskName 'LocalAdministrators' -TaskPath '\NTLike\' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force
        Write-NtlikeLog -Message ('Administrateurs locaux : nouvel essai après le redémarrage pour {0}.' -f ($Members -join ', '))
    }
    catch {
        Write-NtlikeLog -Message ('Administrateurs locaux : nouvel essai impossible à préparer ({0}).' -f $_.Exception.Message) -Level Warning
    }
}

function Start-NtlikeDeferredTask {
    # Fin de la première session : les copies du fichier de réponses (mots de passe) partent aussitôt, sans attendre le
    # prochain horaire de la tâche. Le verrou de FirstLogon.ps1 doit être rendu avant.
    try {
        if (-not (Get-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction SilentlyContinue)) { return }
        Start-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -ErrorAction Stop
    }
    catch {
        Write-NtlikeLog -Message ('Tâche planifiée {0}{1} non démarrée : {2}' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName, $_.Exception.Message) -Level Warning
    }
}

function Unregister-NtlikeDeferredTask {
    try {
        Unregister-ScheduledTask -TaskName $script:NtlikeDeferredTaskName -TaskPath $script:NtlikeDeferredTaskPath -Confirm:$false -ErrorAction Stop
        Write-NtlikeLog -Message ('Tâche planifiée {0}{1} supprimée.' -f $script:NtlikeDeferredTaskPath, $script:NtlikeDeferredTaskName)
    }
    catch {
        Write-NtlikeLog -Message ('Suppression de la tâche planifiée impossible : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Add-NtlikeDeferredItem {
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [string]$Reason
    )

    Register-NtlikeDeferredTask
    $state = Get-NtlikeDeferredState
    $existing = @($state.Items | Where-Object { $_.Key -eq $Key })
    if ($existing.Count -gt 0) {
        $existing[0].Status = 'Pending'
        $existing[0].Reason = $Reason
    }
    else {
        $state.Items = @($state.Items) + @(@{ Key = $Key; Status = 'Pending'; Reason = $Reason })
    }

    Save-NtlikeDeferredState -State $state
}

function Get-NtlikePendingDeferredKeys {
    $state = Get-NtlikeDeferredState
    return @($state.Items | Where-Object { $_.Status -eq 'Pending' } | ForEach-Object { $_.Key })
}

function Get-NtlikeAnswerFiles {
    # Copies du fichier de réponses : emplacements où Windows le cherche, copies qu'il garde (reconnues à leur contenu) et
    # fichier désigné par HKLM\SYSTEM\Setup!UnattendFile.
    $files = New-Object System.Collections.Generic.List[string]
    foreach ($path in @(
            (Join-Path $env:SystemRoot 'Panther\unattend.xml')
            (Join-Path $env:SystemRoot 'Panther\unattend-original.xml')
            (Join-Path $env:SystemRoot 'Panther\Unattend\unattend.xml')
            (Join-Path $env:SystemRoot 'Panther\Unattend\autounattend.xml')
            (Join-Path $env:SystemRoot 'System32\Sysprep\unattend.xml')
            (Join-Path $env:SystemDrive 'unattend.xml')
            (Join-Path $env:SystemDrive 'autounattend.xml')
        )) { $files.Add($path) }

    foreach ($folder in @((Join-Path $env:SystemRoot 'Panther'), (Join-Path $env:SystemRoot 'System32\Sysprep'), (Join-Path $env:SystemDrive '$WINDOWS.~BT\Sources\Panther'))) {
        foreach ($file in @(Get-ChildItem -LiteralPath $folder -Filter '*.xml' -File -Recurse -Force -ErrorAction SilentlyContinue)) {
            if ($files.Contains($file.FullName) -or ($file.Length -gt 5MB)) { continue }
            try {
                if ([System.IO.File]::ReadAllText($file.FullName).Contains('urn:schemas-microsoft-com:unattend')) { $files.Add($file.FullName) }
            }
            catch { }
        }
    }

    $pointer = Get-NtlikeAnswerFilePointer
    if ($pointer -and (-not $files.Contains($pointer))) { $files.Add($pointer) }
    return $files.ToArray()
}

function Get-NtlikeAnswerFilePointer {
    # Fichier désigné par HKLM\SYSTEM\Setup!UnattendFile, ou $null.
    $pointer = [Environment]::ExpandEnvironmentVariables([string](Get-NtlikeSetupValue -Key 'HKLM\SYSTEM\Setup' -Name 'UnattendFile'))
    if ($pointer -like '*.xml') { return $pointer }
    return $null
}

function Clear-NtlikeAnswerFilePointer {
    # Le fichier désigné n'existe plus : la valeur ne désigne plus rien.
    $pointer = Get-NtlikeAnswerFilePointer
    if ($pointer -and (-not (Test-Path -LiteralPath $pointer))) {
        Remove-NtlikeSetupValue -Name 'UnattendFile'
    }
}

# Texte que Windows écrit lui-même à la place des secrets des passes terminées.
$script:NtlikeMaskedSecret = '*SENSITIVE*DATA*DELETED*'

function Get-NtlikeAnswerFileSecret {
    # Éléments d'un fichier de réponses qui contiennent encore un secret : mots de passe et blob de jonction.
    param([Parameter(Mandatory = $true)][System.Xml.XmlDocument]$Document)

    $names = @('Password', 'AdministratorPassword', 'OfflineAdministratorPassword', 'MachinePassword', 'DomainAccountPassword', 'AccountData')
    foreach ($node in @($Document.SelectNodes('//*'))) {
        if ($names -notcontains $node.LocalName) { continue }
        # <Password><Value>…</Value><PlainText>…</PlainText></Password>, ou le texte seul (compte de jonction, blob).
        $text = $node.InnerText
        $value = @($node.ChildNodes | Where-Object { $_.LocalName -eq 'Value' })
        if ($value.Count -gt 0) { $text = $value[0].InnerText }
        elseif (@($node.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] }).Count -gt 0) { continue }
        if ($text -and ($text.Trim() -ne $script:NtlikeMaskedSecret)) { $node }
    }
}

function Hide-NtlikeAnswerFileSecrets {
    <#
    .SYNOPSIS
        Remplace les mots de passe des copies gardées jusqu'à la première ouverture de session.
    .DESCRIPTION
        L'OOBE terminée, Windows a créé les comptes et rangé le mot de passe de l'ouverture automatique : il ne relit plus que les
        commandes. Personne n'ouvrira peut-être jamais de session sur ce poste, et les mots de passe n'attendent pas.
    #>
    if ((Get-NtlikeSetupState) -ne 'Complete') { return }
    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try {
            $document = New-Object System.Xml.XmlDocument
            $document.PreserveWhitespace = $true
            $document.XmlResolver = $null
            $document.Load($file)
            $secrets = @(Get-NtlikeAnswerFileSecret -Document $document)
            if ($secrets.Count -eq 0) { continue }
            foreach ($secret in $secrets) { $secret.InnerText = $script:NtlikeMaskedSecret }
            $document.Save($file)
            Write-NtlikeLog -Message ('Mots de passe effacés dans {0}.' -f $file)
        }
        catch {
            Write-NtlikeLog -Message ('Mots de passe non effacés dans {0} ({1}).' -f $file, $_.Exception.GetType().Name) -Level Warning
        }
    }
}

function Remove-NtlikeLogonSecret {
    # Secret LSA « DefaultPassword », où Windows range le mot de passe de l'ouverture automatique : LsaStorePrivateData sans donnée
    # le supprime. Renvoie le code Win32 ; 2 : il n'existe pas.
    if (-not ('NtlikeLsa' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NtlikeLsa
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public int Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }

    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr system, ref ObjectAttributes attributes, uint access, out IntPtr policy);

    [DllImport("advapi32.dll")]
    private static extern uint LsaStorePrivateData(IntPtr policy, ref UnicodeString name, IntPtr data);

    [DllImport("advapi32.dll")]
    private static extern int LsaNtStatusToWinError(uint status);

    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr policy);

    public static int Delete(string name)
    {
        ObjectAttributes attributes = new ObjectAttributes();
        attributes.Length = Marshal.SizeOf(typeof(ObjectAttributes));
        IntPtr policy;
        uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x20, out policy);
        if (status != 0) { return LsaNtStatusToWinError(status); }
        UnicodeString text = new UnicodeString();
        text.Buffer = Marshal.StringToHGlobalUni(name);
        text.Length = (ushort)(name.Length * 2);
        text.MaximumLength = (ushort)(text.Length + 2);
        try { return LsaNtStatusToWinError(LsaStorePrivateData(policy, ref text, IntPtr.Zero)); }
        finally { Marshal.FreeHGlobal(text.Buffer); LsaClose(policy); }
    }
}
'@
    }

    return [NtlikeLsa]::Delete('DefaultPassword')
}

function Remove-NtlikeLogonPassword {
    # Mot de passe de l'ouverture automatique : valeur de Winlogon et secret LSA.
    Set-NtlikeLogonValue -Name 'DefaultPassword' -Value $null
    try {
        $code = Remove-NtlikeLogonSecret
        if ($code -eq 0) { Write-NtlikeLog -Message 'Mot de passe de l''ouverture automatique supprimé (secret LSA DefaultPassword).' }
        elseif ($code -ne 2) { Write-NtlikeLog -Message ('Secret LSA DefaultPassword non supprimé (code {0}).' -f $code) -Level Warning }
    }
    catch {
        Write-NtlikeLog -Message ('Secret LSA DefaultPassword non supprimé : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeLogonPasswordPending {
    <#
    .SYNOPSIS
        Supprime le mot de passe d'une ouverture automatique terminée. Vrai si elle doit encore servir (nombre d'ouvertures restant).
    .DESCRIPTION
        Une ouverture automatique sans nombre est un choix sans fin de l'administrateur : elle n'est ni attendue ni touchée.
    #>
    try {
        return (Update-NtlikeLogonPassword)
    }
    catch {
        Write-NtlikeLog -Message ('Mot de passe de l''ouverture automatique : {0}' -f $_.Exception.Message) -Level Warning
        return $false
    }
}

function Request-NtlikeLogonPasswordRemoval {
    # Ouverture automatique au nombre limité, fichiers de réponses gardés : la tâche de report supprime son mot de passe après la
    # dernière. Un fichier de réponses de l'administrateur (-Unknown) n'en demande pas forcément une.
    param([switch]$Unknown)

    if ($Unknown -and (-not (Test-NtlikeCountedLogon))) {
        $wanted = $false
        foreach ($file in (Get-NtlikeAnswerFiles)) {
            try { if ([System.IO.File]::ReadAllText($file) -match '<AutoLogon\b') { $wanted = $true } } catch { }
        }

        if (-not $wanted) { return }
    }

    Register-NtlikeDeferredTask
    $state = Get-NtlikeDeferredState
    $state.LogonPassword = 'Pending'
    Save-NtlikeDeferredState -State $state
    Write-NtlikeLog -Message 'Le mot de passe de l''ouverture automatique sera supprimé après la dernière.'
}

function Update-NtlikeLogonPassword {
    # Avant la fin de l'installation, Windows n'a pas encore préparé l'ouverture automatique attendue.
    if ((Get-NtlikeSetupState) -ne 'Complete') { return (($null -ne $script:NtlikeDeferredState) -and ($script:NtlikeDeferredState.LogonPassword -eq 'Pending')) }
    if (Test-NtlikeCountedLogon) { return $true }
    if (([string](Get-NtlikeLogonValue -Name 'AutoAdminLogon') -eq '1') -and ($null -eq (Get-NtlikeLogonValue -Name 'AutoLogonCount'))) { return $false }
    Remove-NtlikeLogonPassword
    return $false
}

function Test-NtlikeCountedLogon {
    # Vrai si une ouverture automatique au nombre limité doit encore servir : son mot de passe part après la dernière.
    $count = Get-NtlikeLogonValue -Name 'AutoLogonCount'
    return (([string](Get-NtlikeLogonValue -Name 'AutoAdminLogon') -eq '1') -and ($null -ne $count) -and ([int]$count -gt 0))
}

function Test-NtlikeSensitiveScriptLogged {
    # Vrai si le journal de PowerShell contient des commandes ou le texte d'un script sensible : Windows y note aussi, sans aucune
    # stratégie, un script qu'il juge suspect. Chaque événement nomme son script.
    param([Parameter(Mandatory = $true)][hashtable]$Log)

    try {
        $paths = @(foreach ($relative in $script:NtlikeSecretScripts) { Join-Path $NtlikeRoot $relative })
        foreach ($text in @(Get-NtlikeEventText -Filter @{ LogName = $Log.LogName; Id = $Log.Id })) {
            foreach ($path in $paths) { if ($text.IndexOf($path, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true } }
        }
    }
    catch { }

    return $false
}

function Get-NtlikeRemainingSecrets {
    # Emplacements qui contiennent encore un secret, avec leur raison ; jamais sa valeur.
    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try {
            $document = New-Object System.Xml.XmlDocument
            $document.XmlResolver = $null
            $document.Load($file)
            if (@(Get-NtlikeAnswerFileSecret -Document $document).Count -gt 0) { $file }
        }
        catch { '{0} (illisible)' -f $file }
    }

    foreach ($name in @('Scripts\Secrets', 'Scripts\LogonSecrets', 'Scripts\UserHooks', 'Additions\Wifi', 'Additions\Certificates')) {
        $folder = Join-Path $NtlikeRoot $name
        if (@(Get-ChildItem -LiteralPath $folder -File -Recurse -Force -ErrorAction SilentlyContinue).Count -gt 0) { $folder }
    }

    # Scripts sensibles des phases d'ouverture de session, dans Scripts\Custom (ceux de Secrets sont comptés avec leur dossier).
    foreach ($relative in $script:NtlikeSecretScripts) {
        $file = Join-Path $NtlikeRoot $relative
        if (($relative -notlike 'Scripts\Secrets\*') -and (Test-Path -LiteralPath $file -PathType Leaf)) { $file }
    }

    if (-not (Test-NtlikeCountedLogon)) {
        if ($null -ne (Get-NtlikeLogonValue -Name 'DefaultPassword')) { $script:NtlikeWinlogonKey + '!DefaultPassword' }
        # Après la dernière ouverture comptée, Windows laisse AutoAdminLogon à 1 et le nombre à 0 jusqu'au démarrage suivant.
        if (([string](Get-NtlikeLogonValue -Name 'AutoAdminLogon') -eq '1') -and ($null -eq (Get-NtlikeLogonValue -Name 'AutoLogonCount'))) { 'Secret LSA DefaultPassword (ouverture automatique sans fin)' }
    }

    # Écrits par Windows : trouvés après chaque processus aux arguments secrets, ou commandes et texte d'un script sensible.
    $traces = @()
    if (Test-Path -LiteralPath (Get-NtlikeSecretTracePath) -PathType Leaf) { $traces = @([System.IO.File]::ReadAllLines((Get-NtlikeSecretTracePath))) }
    $traces
    if ($script:NtlikeSecretScripts.Count -eq 0) { return }
    $log = $script:NtlikeTraceLogs[2]
    if (($traces -notcontains $log.Place) -and (Test-NtlikeSensitiveScriptLogged -Log $log)) { $log.Place }
    if ((Get-NtlikeSetupValue -Key 'HKLM\SOFTWARE\Policies\Microsoft\Windows\PowerShell\Transcription' -Name 'EnableTranscripting') -eq '1') { 'Transcriptions PowerShell (imposées par stratégie)' }
}

function Write-NtlikeRemainingSecrets {
    # Contrôle final : ce qui reste est dit par son emplacement. Une suppression reportée est contrôlée par Deferred.ps1.
    try {
        $state = Get-NtlikeDeferredState
        if (($script:NtlikeContext -ne 'Deferred') -and (($state.Cleanup -eq 'Pending') -or ($state.LogonPassword -eq 'Pending') -or (@(Get-NtlikePendingDeferredKeys).Count -gt 0))) { return }
        $places = @(Get-NtlikeRemainingSecrets)
        if (Test-NtlikeCountedLogon) { Write-NtlikeLog -Message 'Le mot de passe de l''ouverture automatique sert encore ; il part après la dernière.' }
        $other = ''
        if (Test-Path -LiteralPath (Join-Path $NtlikeRoot 'State\Waiting\DomainJoin.ps1.secrets') -PathType Leaf) {
            Write-NtlikeLog -Message 'Le mot de passe de jonction sert encore ; il part après la jonction.'
            $other = 'autre '
        }
        if ($places.Count -eq 0) {
            Write-NtlikeLog -Message ('Contrôle des secrets : aucun {0}ne reste aux emplacements connus.' -f $other)
            return
        }

        foreach ($place in $places) { Write-NtlikeLog -Message ('Secret encore présent : {0}' -f $place) -Level Warning }
    }
    catch {
        Write-NtlikeLog -Message ('Contrôle des secrets impossible : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Get-NtlikeUserProfile {
    # Profils des utilisateurs réels (ni spéciaux, ni comptes temporaires de l'OOBE) ; lève une exception si la liste
    # est illisible.
    return @(Get-CimInstance -ClassName Win32_UserProfile -ErrorAction Stop | Where-Object {
            (-not $_.Special) -and ($_.SID -like 'S-1-5-21-*') -and ($_.LocalPath -notlike '*\defaultuser*')
        })
}

function Test-NtlikeLogonSince {
    <#
    .SYNOPSIS
        Vrai si un utilisateur réel a ouvert une session depuis $SinceTicks (UTC) : profil créé ou utilisé depuis
        cette date. Sans date (0), l'existence d'un profil d'utilisateur réel suffit. Un profil présent dans l'image
        (ex. Administrateur du mode audit) ne compte donc pas tant qu'il n'est pas utilisé.
    #>
    param([long]$SinceTicks)

    try {
        $since = New-Object System.DateTime($SinceTicks, ([System.DateTimeKind]::Utc))
        foreach ($entry in @(Get-NtlikeUserProfile)) {
            if ($SinceTicks -le 0) { return $true }
            if (($null -ne $entry.LastUseTime) -and ($entry.LastUseTime.ToUniversalTime() -gt $since)) { return $true }
            try {
                if ((Get-Item -LiteralPath $entry.LocalPath -Force -ErrorAction Stop).CreationTimeUtc -gt $since) { return $true }
            }
            catch { }
        }
    }
    catch { }

    return $false
}

function Get-NtlikeCommandsPath {
    # Commandes de première session du preset, que FirstLogon.ps1 lance.
    return (Join-Path $NtlikeRoot 'Scripts\FirstLogonCommands.txt')
}

function Test-NtlikeFirstLogonPending {
    <#
    .SYNOPSIS
        Vrai tant que la première ouverture de session peut encore dépendre du fichier de réponses.
    .DESCRIPTION
        Seules comptent les copies qui contiennent des commandes de première ouverture de session (FirstLogonCommands,
        LogonCommands) ou une ouverture de session automatique (AutoLogon), et les commandes que FirstLogon.ps1 lance lui-même.
        Dans ce cas, la suppression attend :
          - en SetupComplete (contexte System), toujours : la première ouverture de session n'a pas encore eu lieu, sauf si le
            témoin de FirstLogon.ps1 (effacé à la construction) prouve le contraire ;
          - qu'un utilisateur réel ait ouvert une session depuis le report (date notée dans l'état) ;
          - que FirstLogon.ps1 ne soit plus en cours d'exécution ;
          - si une copie lance FirstLogon.ps1 (dernière commande, ordre 1000), ou s'il a des commandes : son témoin, ou au plus
            $script:NtlikeFirstLogonGraceHours heures (valeur générée) après l'ouverture de session constatée ; le
            témoin manque aussi quand FirstLogon.ps1 a échoué sans élévation, d'où cette attente bornée.
        Les copies sont ainsi supprimées après la dernière commande de la première ouverture de session.
        Met à jour $State.LogonSeen à la première ouverture de session constatée.
    #>
    param([Parameter(Mandatory = $true)][hashtable]$State)

    $hasCommands = $false
    $launchesFirstLogon = $false
    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try {
            $text = [System.IO.File]::ReadAllText($file)
            if ($text -match '<(FirstLogonCommands|LogonCommands|AutoLogon)\b') { $hasCommands = $true }
            if ($text -match 'FirstLogon\.ps1') { $launchesFirstLogon = $true }
        }
        catch { }
    }

    if (Test-Path -LiteralPath (Get-NtlikeCommandsPath) -PathType Leaf) {
        $hasCommands = $true
        $launchesFirstLogon = $true
    }

    if (-not $hasCommands) { return $false }
    $finished = Test-Path -LiteralPath $script:NtlikeFirstLogonMarker -PathType Leaf
    if (($script:NtlikeContext -eq 'System') -and (-not $finished)) { return $true }
    if (Test-NtlikeMutexInUse -Name 'NTLike-FirstLogon') { return $true }
    if ([long]$State.LogonSeen -le 0) {
        if ((-not $finished) -and (-not (Test-NtlikeLogonSince -SinceTicks ([long]$State.CleanupSince)))) { return $true }
        $State.LogonSeen = [DateTime]::UtcNow.Ticks
        Write-NtlikeLog -Message 'Première ouverture de session constatée.'
    }

    if ($launchesFirstLogon -and (-not $finished)) {
        $elapsed = [DateTime]::UtcNow - (New-Object System.DateTime(([long]$State.LogonSeen), ([System.DateTimeKind]::Utc)))
        if ($elapsed.TotalHours -lt $script:NtlikeFirstLogonGraceHours) { return $true }
        Write-NtlikeLog -Message ('Témoin de FirstLogon.ps1 absent {0} heures après l''ouverture de session : suppression quand même.' -f $script:NtlikeFirstLogonGraceHours) -Level Warning
    }

    return $false
}

function Remove-NtlikeAnswerFiles {
    <#
    .SYNOPSIS
        Supprime les copies du fichier de réponses (secrets) ; reportée tant que la première ouverture de session en
        dépend encore (la tâche planifiée de report réessaie au démarrage, à l'ouverture de session et toutes les
        heures). Dans Deferred.ps1, l'état chargé ($script:NtlikeDeferredState) est mis à jour puis enregistré par
        l'appelant.
    #>
    $state = $null
    if ($script:NtlikeContext -eq 'Deferred') { $state = $script:NtlikeDeferredState }
    if ($null -eq $state) { $state = Get-NtlikeDeferredState }
    # Avant l'OOBE, Windows doit encore lire les fichiers.
    if ((Test-NtlikeBeforeOobe) -or (Test-NtlikeFirstLogonPending -State $state)) {
        if ($script:NtlikeContext -eq 'System') {
            Register-NtlikeDeferredTask
            $state.Cleanup = 'Pending'
            # Après un redémarrage intermédiaire, ou avec un autre déclencheur que SetupComplete.cmd, une session a pu s'ouvrir avant
            # cette étape : la phase compte depuis son début, attente de la fin de l'installation comprise.
            if ([long]$state.CleanupSince -le 0) {
                $state.CleanupSince = [DateTime]::UtcNow.Ticks
                if (($script:NtlikeRestartCount -gt 0) -or ($Trigger -ne 'SetupComplete')) { $state.CleanupSince = $script:NtlikeStartTime.ToUniversalTime().Ticks }
                if ([long]$script:NtlikeWaitingSince -gt 0) { $state.CleanupSince = [long]$script:NtlikeWaitingSince }
                # La session attendue est déjà ouverte : c'est elle qui a lancé la phase.
                if ($script:NtlikeLaunch -eq 'FirstLogon') { $state.CleanupSince = $script:NtlikeStartTime.ToUniversalTime().AddHours(-1).Ticks }
            }
            Save-NtlikeDeferredState -State $state
        }

        Hide-NtlikeAnswerFileSecrets
        Set-NtlikeStepStatus -Status 'Deferred' -Message 'première ouverture de session en attente'
        Write-NtlikeLog -Message 'Suppression des fichiers de réponses reportée après la première ouverture de session.' -Level Warning
        return $false
    }

    foreach ($file in (Get-NtlikeAnswerFiles)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-NtlikePath -Path $file }
    }

    # Un premier utilisateur sans élévation ne peut pas supprimer les siennes ; sans témoin, elles restent à lancer.
    if (Test-Path -LiteralPath $script:NtlikeFirstLogonMarker -PathType Leaf) { Remove-NtlikePath -Path (Get-NtlikeCommandsPath) }
    Clear-NtlikeAnswerFilePointer
    return $true
}

function Remove-NtlikeSoftwarePayload {
    # Supprime les dossiers Software\<clé> (sauf ceux encore reportés), puis Software s'il est vide.
    param([string[]]$Keys)

    $pending = @(Get-NtlikePendingDeferredKeys)
    foreach ($key in @($Keys)) {
        if (-not $key) { continue }
        if ($pending -contains $key) {
            Write-NtlikeLog -Message ('Conservé (reporté) : Software\{0}' -f $key)
            continue
        }

        Remove-NtlikePath -Path (Join-Path $NtlikeRoot ('Software\' + $key))
    }

    Remove-NtlikeEmptyDirectory -Path (Join-Path $NtlikeRoot 'Software')
}

function Remove-NtlikePayloadFiles {
    # Supprime des fichiers ou dossiers de la charge utile (chemins relatifs à $NtlikeRoot).
    param([string[]]$Paths)

    foreach ($relative in @($Paths)) {
        if ($relative) { Remove-NtlikePath -Path (Join-Path $NtlikeRoot $relative) }
    }

    Remove-NtlikeEmptyDirectory -Path (Join-Path $NtlikeRoot 'Scripts\Custom')
}

function Remove-NtlikeSecrets {
    # Supprime Scripts\Secrets ; les arguments secrets des logiciels encore reportés restent jusqu'à leur installation. Les
    # profils Wi-Fi et les certificats restent si leur étape n'a pas eu lieu (arrêt après un échec bloquant).
    foreach ($name in @('Additions\Wifi', 'Additions\Certificates')) { Remove-NtlikePath -Path (Join-Path $NtlikeRoot $name) }
    $folder = Join-Path $NtlikeRoot 'Scripts\Secrets'
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) { return }
    $kept = @()
    foreach ($key in @(Get-NtlikePendingDeferredKeys)) {
        $item = $script:NtlikeSoftware[$key]
        if ($item -and $item.SecretFile) { $kept += (Split-Path -Leaf (Join-Path $NtlikeRoot $item.SecretFile)) }
    }

    if ($kept.Count -eq 0) {
        Remove-NtlikePath -Path $folder
        return
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $folder -Force)) {
        if ($kept -notcontains $file.Name) { Remove-NtlikePath -Path $file.FullName }
    }
}

function Complete-NtlikeFirstLogon {
    # Fin de la phase FirstLogon : témoin (sauf échecs sans élévation, à rejouer) et suppression des arguments secrets.
    # Une commande du preset ne se lance qu'une fois : son échec ne fait pas rejouer la phase.
    param([string]$RetryMessage)

    $failed = @($script:NtlikeSteps.ToArray() | Where-Object { ($_.Status -eq 'Failed') -and ($_.Name -notmatch '^Commande \d{2,}( : |$)') })
    $elevated = Test-NtlikeElevated
    if ($elevated -or ($failed.Count -eq 0)) {
        Set-NtlikeRunMarker -Path $script:NtlikeRunMarker
        Remove-NtlikePath -Path (Join-Path $NtlikeRoot 'Scripts\LogonSecrets')
        # Sans élévation, Deferred.ps1 le fait.
        if ($elevated) { Remove-NtlikePath -Path (Get-NtlikeCommandsPath) }
        $script:NtlikeFirstLogonDone = $elevated
    }
    else {
        Write-NtlikeLog -Message $RetryMessage -Level Warning
    }
}

function Invoke-NtlikeRestart {
    # Redémarrage différé de 30 s (SetupComplete se termine avant) si demandé ; jamais hors du contexte SYSTEM.
    if (-not ($script:NtlikeRebootWhenDone -or $script:NtlikeRebootRequested)) {
        Write-NtlikeLog -Message 'Aucun redémarrage demandé.'
        return
    }

    if ($script:NtlikeContext -ne 'System') {
        Write-NtlikeLog -Message 'Un redémarrage est nécessaire ; il n''est pas lancé automatiquement dans ce contexte.' -Level Warning
        return
    }

    if (-not (Request-NtlikeShutdown -Comment 'NTLike: redemarrage apres la post-installation')) { return }
    # FirstLogon.ps1 ne commence rien avant ce redémarrage ; le témoin daté sert au rapport de l'ordinateur.
    try { Set-NtlikeRestartMark -Final }
    catch { Write-NtlikeLog -Message ('Redémarrage non noté dans le registre : {0}' -f $_.Exception.Message) -Level Warning }
    Set-NtlikeRunMarker -Path (Get-NtlikeFinalRestartPath)
}
