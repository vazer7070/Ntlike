# ----- Tâche qui refait les retraits -----------------------------------------

# Windows mis à jour remet ce qui a été retiré : version de Windows à la dernière exécution, puis comparaison.
function Get-NtlKeepState {
    $path = Join-Path $NtlHome 'state.json'
    try {
        $state = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($path))
        return @{ Version = [string]$state.version; Failed = [int]$state.failed }
    }
    catch { return @{ Version = ''; Failed = 0 } }
}

function Save-NtlKeepState {
    param([string]$Version)
    $state = [ordered]@{ version = $Version; written = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture); removed = $script:NtlChanges; failed = $script:NtlFailures }
    [System.IO.File]::WriteAllText((Join-Path $NtlHome 'state.json'), (ConvertTo-Json -InputObject $state -Compress), (New-Object System.Text.UTF8Encoding($false)))
}

function Test-NtlServicing {
    # Une mise à jour en cours tient le magasin de composants.
    return [bool](Get-Process -Name 'TiWorker', 'wusa', 'SetupHost' -ErrorAction SilentlyContinue)
}

function Register-NtlKeepTask {
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $file = Join-Path $NtlHome 'Installed.ps1'
    $task = New-ScheduledTaskAction -Execute $powershell -Argument ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Action Again -IfUpdated' -f $file)
    $startup = New-ScheduledTaskTrigger -AtStartup
    $startup.Delay = 'PT5M'
    # Journal « Installation », pile de maintenance : 2 = paquet passé dans un nouvel état ; client Windows Update : 19 = mise à jour installée.
    $class = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskEventTrigger'
    $serviced = New-CimInstance -CimClass $class -ClientOnly
    $serviced.Enabled = $true
    $serviced.Delay = 'PT15M'
    $serviced.Subscription = '<QueryList><Query Id="0"><Select Path="Setup">*[System[Provider[@Name=''Microsoft-Windows-Servicing''] and EventID=2]]</Select><Select Path="System">*[System[Provider[@Name=''Microsoft-Windows-WindowsUpdateClient''] and EventID=19]]</Select></Query></QueryList>'
    $account = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([System.Security.Principal.NTAccount]).Value
    $principal = New-ScheduledTaskPrincipal -UserId $account -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances Queue -ExecutionTimeLimit (New-TimeSpan -Hours 2)
    $null = Register-ScheduledTask -TaskName 'Keep' -TaskPath '\NTLike\' -Action $task -Trigger @($startup, $serviced) -Principal $principal -Settings $settings -Force
}

function Unregister-NtlKeepTask {
    if (Get-ScheduledTask -TaskName 'Keep' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName 'Keep' -TaskPath '\NTLike\' -Confirm:$false }
}

function Install-NtlKeep {
    $null = New-Item -ItemType Directory -Path $NtlHome -Force
    $file = Join-Path $NtlHome 'Installed.ps1'
    if ([System.IO.Path]::GetFullPath($NtlScript) -ne [System.IO.Path]::GetFullPath($file)) { Copy-Item -LiteralPath $NtlScript -Destination $file -Force }
    Save-NtlKeepState -Version (Get-NtlComputer).version
    Register-NtlKeepTask
    Write-NtlLine 'Tâche \NTLike\Keep enregistrée.'
}

function Uninstall-NtlKeep {
    Unregister-NtlKeepTask
    # Le rapport de l'ordinateur compare avec ce même script : il le garde.
    $kept = Test-Path -LiteralPath (Join-Path (Split-Path -Path $NtlHome -Parent) 'Report\Report.ps1') -PathType Leaf
    foreach ($path in @((Join-Path $NtlHome 'state.json'), $(if (-not $kept) { $NtlHome }))) {
        if ($path -and (Test-Path -LiteralPath $path)) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    Write-NtlLine 'Tâche \NTLike\Keep retirée.'
}

function Invoke-NtlAgain {
    # Refait les seuls retraits du preset. La tâche ne le fait que pour un Windows mis à jour, ou après un échec : ce qu'une personne a
    # réinstallé entre-temps reste.
    for ($wait = 0; $wait -lt 60 -and (Test-NtlServicing); $wait++) { Start-Sleep -Seconds 60 }
    $version = (Get-NtlComputer).version
    $state = Get-NtlKeepState
    $before = $state.Version
    if ($IfUpdated -and $before -eq $version -and $state.Failed -eq 0) { Write-NtlLine 'Windows n''a pas été mis à jour.'; return }
    foreach ($list in @('addApps', 'addCapabilities', 'enableFeatures', 'services', 'registry', 'updates')) { $NtlReference.$list = @() }
    $NtlReference.checkDevices = $false
    $NtlReference.PSObject.Properties.Remove('sysmon')
    $script:NtlOnlyRemovals = $true
    if ($NtlReference.languages) {
        foreach ($list in @('add', 'features')) { $NtlReference.languages.$list = @() }
        # La langue par défaut n'est pas réglée de nouveau, mais celle qu'elle remplace reste tant qu'elle ne l'est pas.
        $script:NtlAwaitedLanguage = [string]$NtlReference.languages.default.interface
        $NtlReference.languages.PSObject.Properties.Remove('default')
    }
    if ($before -and $before -ne $version) { Write-NtlLine ('Windows est passé de ' + $before + ' à ' + $version + '.') }
    Invoke-NtlSections -Names $NtlRemovals -Apply $true
    Save-NtlKeepState -Version $version
    if ($script:NtlChanges -eq 0 -and $script:NtlFailures -eq 0) { Write-NtlLine 'Rien n''est revenu.' }
}

# ----- Exécution -------------------------------------------------------------

function Start-NtlLog {
    # Journal gardé sur l'ordinateur ; il recommence à 1 Mo.
    $null = New-Item -ItemType Directory -Path $NtlLogs -Force
    $path = Join-Path $NtlLogs 'Installed.log'
    $log = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    if ($log -and $log.Length -gt 1MB) { Remove-Item -LiteralPath $path -Force }
    $script:NtlLog = $path
    Write-NtlLine ('----- ' + $Action + ' : ' + [string]$NtlReference.preset)
}

function Open-NtlHives {
    # Ruches d'un Windows éteint, sauf celles qui sont déjà ouvertes ; rien à faire pour celui qui est démarré.
    # $Tries : DISM les rend quelquefois un instant après avoir fini.
    param([int]$Tries = 1)
    if ($NtlHost.Online) { return }
    foreach ($hive in @('SOFTWARE', 'SYSTEM')) {
        $name = 'NTLIKE_' + $hive
        if ($script:NtlHives -contains $name) { continue }
        for ($try = 1; $script:NtlHives -notcontains $name; $try++) {
            try {
                Mount-NtlUserHive -Name $name -File (Join-Path $NtlHost.Mount ('Windows\System32\config\' + $hive))
                [void]$script:NtlHives.Add($name)
            }
            catch { if ($try -ge $Tries) { throw }; Start-Sleep -Seconds 1 }
        }
    }
}

function Close-NtlHives {
    foreach ($name in @($script:NtlHives)) {
        try {
            Dismount-NtlUserHive -Name $name
            $script:NtlHives.Remove($name)
        }
        catch { Write-NtlWarning ('Ruche ' + $name + ' encore chargée : ' + (Get-NtlMessage $_)) }
    }
}

function Write-NtlComparison {
    param($Comparison)
    foreach ($item in $Comparison.differences) {
        $text = switch ($item.kind) { 'present' { 'présent' } 'missing' { 'absent' } default { $item.expected + ' attendu, ' + $item.actual } }
        Write-NtlLine ('  ' + $item.name + ' : ' + $text)
    }
    foreach ($note in $Comparison.notes) { Write-NtlLine ('  ' + $note) }
    $incomplete = $(if ($Comparison.incomplete) { ', lecture incomplète' } else { '' })
    if ($Comparison.differences.Count -gt 0) { Write-NtlLine ($Comparison.computer.name + ' : ' + $Comparison.differences.Count + ' différence(s) avec ' + $Comparison.preset + $incomplete + '.') }
    elseif ($incomplete) { Write-NtlLine ($Comparison.computer.name + ' : lecture incomplète, conformité à ' + $Comparison.preset + ' inconnue.') }
    else { Write-NtlLine ($Comparison.computer.name + ' : conforme à ' + $Comparison.preset + '.') }
}

function Invoke-NtlMain {
    $script:NtlHives = New-Object System.Collections.ArrayList
    $mutex = $null
    $left = @()
    try {
        if ($Action -in @('Apply', 'Again')) {
            $mutex = New-Object System.Threading.Mutex($false, $NtlMutex)
            try { $free = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $free = $true }
            if (-not $free) { $mutex = $null; Write-NtlLine 'Une autre correction est en cours.'; return 9 }
            if (-not $Report -and $NtlHost.Online) { try { Start-NtlLog } catch { Write-NtlWarning ('Journal impossible : ' + (Get-NtlMessage $_)) } }
        }
        elseif ($Action -eq 'Check') {
            # Deux comparaisons chargeraient les mêmes copies de ruches.
            $mutex = New-Object System.Threading.Mutex($false, ($NtlMutex + '-Check'))
            try { $free = $mutex.WaitOne([TimeSpan]::FromMinutes(5)) } catch [System.Threading.AbandonedMutexException] { $free = $true }
            if (-not $free) { $mutex = $null; Write-NtlLine 'Une autre comparaison est en cours.'; return 9 }
        }
        if ($Action -eq 'Unregister') { Uninstall-NtlKeep; return 0 }
        if ($Action -eq 'System') { Write-NtlSystemResult; return 0 }
        Open-NtlHives
        if ($Computer) {
            $name = [string](Get-NtlComputer).name
            if ($name -ne $Computer) { throw ('Cet ordinateur est ' + $name + ', pas ' + $Computer + '.') }
        }
        switch ($Action) {
            'Register' { Install-NtlKeep; return 0 }
            'Again' { Invoke-NtlAgain }
            'Apply' {
                $names = @($NtlSections.Keys)
                if ($Section) { $names = @($Section -split ',' | Where-Object { $_ }) }
                Invoke-NtlSections -Names $names -Apply $true
                $left = @()
                if (-not $Section) { $left = @(Get-NtlLeft) }
                if ($left.Count -gt 0) { Write-NtlLine ('Non fait par ce script : ' + ($left -join ', ') + '.') }
                elseif ($script:NtlChanges -eq 0 -and $script:NtlFailures -eq 0 -and -not $script:NtlErrors) { Write-NtlLine 'Déjà conforme.' }
            }
            default {
                $comparison = Get-NtlComparison
                if ($Output) { [System.IO.File]::WriteAllText($Output, (ConvertTo-Json -InputObject $comparison -Depth 5), (New-Object System.Text.UTF8Encoding($false))) }
                else { Write-NtlComparison $comparison }
                if ($comparison.differences.Count -gt 0 -or $comparison.incomplete) { return 10 }
                return 0
            }
        }
        foreach ($note in $script:NtlNotes) { Write-NtlLine $note }
        if ($Marker -and $script:NtlFromMedia) { [System.IO.File]::WriteAllText($Marker, '') }
        if ($script:NtlFailures -gt 0 -and -not $Report) { return 7 }
        if ($script:NtlRestart) { return 3010 }
        if (-not $Report -and ($left.Count -gt 0 -or $script:NtlErrors)) { return 10 }
        return 0
    }
    catch {
        [Console]::Error.WriteLine((Get-NtlMessage $_))
        if ($script:NtlLog) { Write-NtlWarning (Get-NtlMessage $_) }
        return 1
    }
    finally {
        Close-NtlHives
        if ($mutex) { $mutex.ReleaseMutex(); $mutex.Dispose() }
    }
}
