namespace Ntlike.Core.Domain;

/// <summary>
/// Étape de la post-installation qui attend le démarrage suivant quand aucun contrôleur de domaine ne répond, ou quand le nom de
/// l'ordinateur est impossible à calculer ou déjà pris : jonction au domaine, ou renommage seul. L'étape s'enregistre elle-même
/// (<c>$ntlSelf</c>), avec les fonctions dont elle a besoin, dans un dossier réservé à SYSTEM et aux administrateurs ; la tâche
/// <c>\NTLike\</c> la rejoue à chaque démarrage et à chaque connexion au réseau, puis la supprime avec son mot de passe, une fois
/// réussie, refusée par le domaine ou au bout de trente jours.
/// </summary>
internal static class DomainJoinWait
{
    /// <summary>Tâche planifiée et fichier de la jonction qui attend.</summary>
    public const string JoinTask = "DomainJoin";

    /// <summary>Tâche planifiée et fichier du renommage qui attend.</summary>
    public const string RenameTask = "ComputerName";

    /// <summary>Dossier des étapes en attente, relatif à la charge utile.</summary>
    public const string Folder = @"State\Waiting";

    /// <summary>
    /// Enregistrement (<c>Register-NtlikeWait</c>) et fin (<c>Complete-NtlikeWait</c>) de l'attente. Quand l'étape est rejouée,
    /// <c>$NtlikeWaiting</c> donne son nom : elle n'est pas enregistrée une seconde fois.
    /// </summary>
    public const string Functions = """
        function Register-NtlikeWait {
            param([Parameter(Mandatory = $true)][string]$Name, [Parameter(Mandatory = $true)][string]$Body)
            if ($NtlikeWaiting) { return }
            $folder = Join-Path $NtlikeRoot 'State\Waiting'
            try {
                # Dossier fermé avant d'y écrire : l'étape peut contenir le mot de passe de jonction.
                $null = New-Item -ItemType Directory -Path $folder -Force
                $icacls = Join-Path $env:SystemRoot 'System32\icacls.exe'
                $null = & $icacls $folder '/inheritance:r' '/grant:r' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F'
                if ($LASTEXITCODE -ne 0) { throw ('accès au dossier non restreint, icacls a renvoyé {0}' -f $LASTEXITCODE) }
                $path = Join-Path $folder ($Name + '.ps1')
                $utf8 = New-Object System.Text.UTF8Encoding($true)
                $hasSecrets = $Body -match 'NtlikeHookSecrets\[\d'
                if ($hasSecrets) {
                    # Secrets de l'étape : dans un fichier à côté d'elle, comme pendant la post-installation.
                    Copy-NtlikeHookSecrets -ScriptFile $path
                }
                $quote = { param([string]$Value) "'" + $Value.Replace("'", "''") + "'" }
                $text = New-Object System.Text.StringBuilder
                foreach ($line in @(
                    ('$NtlikeWaiting = ' + (& $quote $Name)),
                    ('$NtlikeRoot = ' + (& $quote $NtlikeRoot)),
                    ('$NtlikeLogDir = ' + (& $quote $NtlikeLogDir)),
                    ('$ntlDeadline = [datetime]::ParseExact(' + (& $quote (Get-Date).AddDays(30).ToString('yyyyMMddHHmmss')) + ', ''yyyyMMddHHmmss'', $null)'),
                    '$script:NtlikeUtf8Bom = New-Object System.Text.UTF8Encoding($true)',
                    ('$script:NtlikeWinlogonKey = ' + (& $quote ([string]$script:NtlikeWinlogonKey))),
                    '$script:NtlikeNetworkMissing = $false',
                    '$script:NtlikeMutexPrefixes = @(''Global\'', ''Local\'')',
                    '$script:ntlRestart = $false',
                    'function Write-NtlikeLog { param([string]$Message, [string]$Level = ''Info'') try { [System.IO.File]::AppendAllText((Join-Path $NtlikeLogDir ($NtlikeWaiting + ''.log'')), (''{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}{3}'' -f (Get-Date), $Level, $Message, "`r`n"), $script:NtlikeUtf8Bom) } catch { } }',
                    'function Set-NtlikeStepStatus { param([string]$Status, [string]$Message) }',
                    'function Request-NtlikeReboot { param([string]$Reason) $script:ntlRestart = $true }')) {
                    $null = $text.AppendLine($line)
                }
                foreach ($function in @('Read-NtlikeHookSecrets', 'Test-NtlikeMutexInUse', 'Get-NtlikeProgressPath', 'Test-NtlikeResumePending', 'Test-NtlikeNetwork', 'Wait-NtlikeNetwork', 'Open-NtlikeRegistryKey', 'Get-NtlikeRegistryValue', 'Get-NtlikeLogonValue',
                    'Set-NtlikeLogonValue', 'Get-NtlikeAutoLogon', 'Restore-NtlikeAutoLogon', 'Get-NtlikeSystemAccountName', 'ConvertTo-NtlikeQuoted', 'Add-NtlikeAdministrator',
                    'Register-NtlikeAdministratorRetry')) {
                    $command = Get-Command -Name $function -CommandType Function -ErrorAction SilentlyContinue
                    if ($command) { $null = $text.AppendLine('function ' + $function + ' {').AppendLine($command.Definition).AppendLine('}') }
                }
                if ($hasSecrets) { $null = $text.AppendLine('$script:NtlikeHookSecrets = @(Read-NtlikeHookSecrets -ScriptFile $PSCommandPath)') }
                $null = $text.AppendLine('$ntlStep = {').AppendLine($Body).AppendLine('}')
                $null = $text.AppendLine(@'
        # Le réseau peut revenir pendant la post-installation, ou après une coupure, avant qu'elle reprenne : elle finit d'abord, redémarrage final
        # compris. Une reprise qui ne vient pas est attendue un quart d'heure.
        $ntlTurn = 0
        $ntlIdle = 0
        while ($ntlIdle -lt 90) {
            if (Test-NtlikeMutexInUse -Name 'NTLike-PostSetup') { $ntlIdle = 0 } elseif (Test-NtlikeResumePending -Name 'PostSetup') { $ntlIdle++ } else { break }
            $ntlTurn++
            Start-Sleep -Seconds 10
        }
        if ($ntlTurn -gt 0) { Start-Sleep -Seconds 120 }
        # Sans réseau, l'horloge était peut-être fausse à l'enregistrement : le délai passé, un dernier essai a lieu.
        $ntlLast = (Get-Date) -gt $ntlDeadline
        Write-NtlikeLog -Message 'Nouvel essai.'
        # PowerShell ne redirige pas le flux d'erreur d'un programme vers une commande nommée Out-Default : sa première ligne n'arrête pas l'étape.
        function Out-Default { param([Parameter(ValueFromPipeline = $true)]$InputObject) process { } }
        # PowerShell 4.0 ne connaît pas le flux 6 et refuse tout un script où il est écrit.
        $ntlCall = '& $ntlStep 3>&1 4>&1 5>&1'
        if ($PSVersionTable.PSVersion.Major -ge 5) { $ntlCall += ' 6>&1' }
        try { . { $null = . ([scriptblock]::Create($ntlCall)) } 2>&1 | Out-Default }
        catch { Write-NtlikeLog -Message ('Échec : {0}' -f $_.Exception.Message) -Level Error }
        if ($ntlLast -and (Test-Path -LiteralPath $PSCommandPath)) {
            Write-NtlikeLog -Message 'Abandon après trente jours.' -Level Error
            Complete-NtlikeWait
        }
        if ($script:ntlRestart) {
            # Un logiciel reporté attendait peut-être le même réseau : son installation n'est pas coupée.
            $ntlTurn = 0
            while (($ntlTurn -lt 360) -and (Test-NtlikeMutexInUse -Name 'NTLike-Deferred')) { $ntlTurn++; Start-Sleep -Seconds 10 }
            # Une session à distance n'est pas dans UserName.
            $user = ''
            try { $user = [string](Get-CimInstance -ClassName Win32_ComputerSystem).UserName } catch { }
            if ($ntlTurn -eq 360) { Write-NtlikeLog -Message 'Effectif au prochain redémarrage : un logiciel s''installe.' }
            elseif ($user -or (Get-Process -Name 'explorer' -ErrorAction SilentlyContinue)) { Write-NtlikeLog -Message 'Effectif au prochain redémarrage : une session est ouverte.' }
            else { & (Join-Path $env:SystemRoot 'System32\shutdown.exe') /r /t 5 }
        }
        '@.Replace('Complete-NtlikeWait', 'Unregister-ScheduledTask -TaskName $NtlikeWaiting -TaskPath ''\NTLike\'' -Confirm:$false; Remove-Item -LiteralPath ($PSCommandPath + ''.secrets'') -Force -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $PSCommandPath -Force'))
                [System.IO.File]::WriteAllText($path, $text.ToString(), $utf8)
                $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
                $action = New-ScheduledTaskAction -Execute $powershell -Argument ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "{0}"' -f $path)
                $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
                $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
                $triggers = @(New-ScheduledTaskTrigger -AtStartup)
                try {
                    # Connexion à un réseau, sans attendre un démarrage : événement 10000 de NetworkProfile.
                    $connected = New-CimInstance -CimClass (Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger') -ClientOnly
                    $connected.Enabled = $true
                    $connected.Subscription = '<QueryList><Query Id="0" Path="Microsoft-Windows-NetworkProfile/Operational"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[EventID=10000]]</Select></Query></QueryList>'
                    $triggers += $connected
                }
                catch { }
                $null = Register-ScheduledTask -TaskName $Name -TaskPath '\NTLike\' -Action $action -Trigger $triggers -Principal $principal -Settings $settings -Force
                Write-NtlikeLog -Message ('Nouvel essai à chaque démarrage ou connexion au réseau, pendant trente jours (journal {0}.log).' -f $Name)
            }
            catch {
                if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
                Write-NtlikeLog -Message ('Aucun nouvel essai au prochain démarrage : {0}' -f $_.Exception.Message) -Level Error
            }
        }
        function Complete-NtlikeWait {
            if (-not $NtlikeWaiting) { return }
            Unregister-ScheduledTask -TaskName $NtlikeWaiting -TaskPath '\NTLike\' -Confirm:$false
            $file = Join-Path $NtlikeRoot ('State\Waiting\' + $NtlikeWaiting + '.ps1')
            Remove-Item -LiteralPath ($file + '.secrets') -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $file -Force
        }
        """;

    /// <summary>
    /// Modèle sans nom de repli : aucun nom, ou un autre nom choisi dans FOG, fait attendre la jonction. Un hôte nommé d'après son
    /// adresse, comme FOG le fait à l'inscription, n'a pas de nom choisi. La fiche date du déploiement : le journal dit comment sortir
    /// de l'attente.
    /// </summary>
    public const string StrictNameBlock = """
        $ntlWait = ''
        $ntlFogName = (Get-NtlikeFogHost).Name
        if (-not $ntlDesiredName) { $ntlWait = 'aucun identifiant ne donne le nom de l''ordinateur' }
        elseif ($ntlFogName -match '^[0-9A-Fa-f]{12}$') { if ($ntlFogName -ne $ntlDesiredName) { Write-NtlikeLog -Message "FOG nomme cet ordinateur $ntlFogName, NTLike $ntlDesiredName." -Level Warning } }
        elseif ($ntlFogName -and ($ntlFogName -ne $ntlDesiredName)) {
            $ntlWait = "FOG nomme cet ordinateur $ntlFogName, le modèle donne $ntlDesiredName"
            Write-NtlikeLog -Message "Pour le joindre sous le nom $ntlDesiredName, supprimez $env:SystemRoot\Setup\ntlike-fog-host.txt ; sinon, corrigez le nom dans FOG et redéployez." -Level Warning
        }
        """;

    /// <summary>Autres noms : un nom différent dans FOG est seulement signalé.</summary>
    public const string OtherNameBlock = """
        $ntlWait = ''
        $ntlFogName = (Get-NtlikeFogHost).Name
        if ($ntlFogName -and ($ntlFogName -ne $ntlDesiredName)) { Write-NtlikeLog -Message "FOG nomme cet ordinateur $ntlFogName, NTLike $ntlDesiredName." -Level Warning }
        """;

    /// <summary>Nom aléatoire sans nom de repli : seul un nom impossible à calculer fait attendre.</summary>
    public const string RandomNameBlock = OtherNameBlock + "\n" + """
        if (-not $ntlDesiredName) { $ntlWait = 'aucun identifiant ne donne le nom de l''ordinateur' }
        """;

    /// <summary>Attente : raison au journal, étape reportée, aucun compte créé.</summary>
    public const string WaitBlock = """
        if ($ntlWait) {
            Write-NtlikeLog -Message "Jonction au domaine $ntlDomainName en attente : $ntlWait." -Level Error
            Register-NtlikeWait -Name 'DomainJoin' -Body $ntlSelf
            Set-NtlikeStepStatus -Status Deferred -Message $ntlWait
            return
        }
        """;
}
