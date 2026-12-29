# ----- Ce que seul le compte SYSTEM peut faire --------------------------------

# Son profil est celui de l'écran d'accueil, et le pont WMI de la gestion des appareils ne répond qu'à lui. Une tâche planifiée d'une seule
# exécution relance ce script, dans un dossier que seuls SYSTEM et les administrateurs peuvent ouvrir ; elle est supprimée ensuite.

function Test-NtlSystem { return [System.Security.Principal.WindowsIdentity]::GetCurrent().IsSystem }

function Get-NtlSystemAccount { return (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([System.Security.Principal.NTAccount]).Value }

function Protect-NtlPrivateFolder {
    param([string]$Path)
    $null = & (Join-Path $env:SystemRoot 'System32\icacls.exe') $Path '/inheritance:r' '/grant:r' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '/Q'
    if ($LASTEXITCODE -ne 0) { throw ('Dossier non protégé : ' + $Path) }
}

function Clear-NtlSystemTasks {
    # Tâches et dossiers d'un NTLike arrêté en cours de route.
    param([string]$Root)
    try {
        $tasks = @(Get-ScheduledTask -TaskPath '\' -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^NTLike-[0-9a-f]{32}$' })
        $running = @($tasks | Where-Object { $_.State -in @('Running', 'Queued') })
        foreach ($task in @($tasks | Where-Object { $_.State -notin @('Running', 'Queued') })) { Unregister-ScheduledTask -TaskName $task.TaskName -TaskPath '\' -Confirm:$false }
        if ($running.Count -gt 0 -or -not (Test-Path -LiteralPath $Root)) { return }
        $folders = @(Get-ChildItem -LiteralPath $Root -Directory -Force | Where-Object { $_.Name -match '^System-[0-9a-f]{32}$' })
        foreach ($folder in $folders) { Remove-Item -LiteralPath $folder.FullName -Recurse -Force }
        if ($folders.Count -gt 0 -and @(Get-ChildItem -LiteralPath $Root -Force).Count -eq 0) { Remove-Item -LiteralPath $Root -Force }
    }
    catch { Write-NtlWarning ('Reste d''un travail précédent : ' + (Get-NtlMessage $_)) }
}

function New-NtlPrivateFolder {
    $root = Split-Path -Path $NtlHome -Parent
    Clear-NtlSystemTasks -Root $root
    $created = -not (Test-Path -LiteralPath $root)
    $folder = Join-Path $root ('System-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $folder -Force
    try { Protect-NtlPrivateFolder -Path $folder }
    catch { Remove-Item -LiteralPath $folder -Recurse -Force; throw }
    return @{ Path = $folder; Root = $(if ($created) { $root }) }
}

function Remove-NtlPrivateFolder {
    param($Folder)
    try {
        Remove-Item -LiteralPath $Folder.Path -Recurse -Force
        if ($Folder.Root -and @(Get-ChildItem -LiteralPath $Folder.Root -Force).Count -eq 0) { Remove-Item -LiteralPath $Folder.Root -Force }
    }
    catch { Write-NtlWarning ('Dossier resté : ' + $Folder.Path + ' (' + (Get-NtlMessage $_) + ')') }
}

function Start-NtlSystemTask {
    # Lance « -Action System » et attend son résultat ; $null s'il n'en a pas rendu.
    param([string]$Work, [string]$Folder, [int]$Minutes)
    $script = Join-Path $Folder 'Installed.ps1'
    $output = Join-Path $Folder 'resultat.json'
    Copy-Item -LiteralPath $NtlScript -Destination $script
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Action System -Section {1} -Output "{2}"' -f $script, $Work, $output
    if ($Work -eq 'edition' -and $NtlSecrets['productKey']) {
        $secret = Join-Path $Folder 'secret.txt'
        [System.IO.File]::WriteAllText($secret, 'productKey=' + $NtlSecrets['productKey'])
        $arguments += ' -SecretFile "' + $secret + '"'
    }
    $name = 'NTLike-' + [Guid]::NewGuid().ToString('N')
    $action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -Argument $arguments
    $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlSystemAccount) -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes $Minutes)
    $null = Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Force
    try {
        Start-ScheduledTask -TaskName $name
        $limit = [DateTime]::UtcNow.AddMinutes($Minutes + 1)
        do { Start-Sleep -Seconds 1 } while (-not (Test-Path -LiteralPath $output) -and [DateTime]::UtcNow -lt $limit -and (Get-ScheduledTask -TaskName $name).State -in @('Running', 'Queued'))
        # Le fichier paraît d'un coup : il est écrit à côté, puis renommé.
        if (-not (Test-Path -LiteralPath $output)) { throw ('la tâche SYSTEM s''est arrêtée (code {0})' -f (Get-ScheduledTaskInfo -TaskName $name).LastTaskResult) }
        return (ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($output)))
    }
    finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
}

function Invoke-NtlAsSystem {
    # Rend le résultat du travail ; son erreur devient celle de l'appelant.
    param([string]$Work, [int]$Minutes = 5)
    if (Test-NtlSystem) { $result = Invoke-NtlSystemWork -Work $Work }
    else {
        $folder = New-NtlPrivateFolder
        try { $result = Start-NtlSystemTask -Work $Work -Folder $folder.Path -Minutes $Minutes }
        finally { Remove-NtlPrivateFolder -Folder $folder }
    }
    if ($null -eq $result) { throw 'la tâche SYSTEM n''a rien rendu' }
    if ($result.error) { throw ([string]$result.error) }
    return $result
}

function Invoke-NtlSystemWork {
    # Travail fait par SYSTEM : « languages », « edition », ou « edition-check » qui ne modifie rien.
    param([string]$Work)
    try {
        switch ($Work) {
            'languages' { return (Set-NtlSystemAccountLanguage) }
            'edition' { return (Set-NtlEditionAsSystem) }
            'edition-check' {
                if (-not (Test-NtlEditionKey)) { throw 'clé de produit non fournie' }
                $check = Test-NtlEditionApplicable
                return @{ applicable = $check.Applicable; text = $check.Text; status = [int](Get-NtlLicensing).Status }
            }
        }
        throw ('travail inconnu : ' + $Work)
    }
    catch { return @{ error = (Get-NtlMessage $_) } }
}

function Write-NtlSystemResult {
    $text = ConvertTo-Json -InputObject (Invoke-NtlSystemWork -Work $Section) -Compress
    [System.IO.File]::WriteAllText($Output + '.tmp', $text, (New-Object System.Text.UTF8Encoding($false)))
    [System.IO.File]::Move($Output + '.tmp', $Output)
}
