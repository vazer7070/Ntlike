# Pilotes du modele, deposes ici par FOG. Appele par la passe specialize, SetupComplete.cmd, la post-installation et la tache des
# clones : une seule execution a la fois, puis le dossier disparait. Avec "specialize", il reste pour le passage suivant.
param([string]$Mode = '')
$folder = Join-Path $env:SystemRoot 'Setup\NTLikeDrivers'
$logs = Join-Path $env:SystemRoot 'Logs\NTLike'

function Write-NtlikeDriverLog {
    param([string[]]$Lines)
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    [IO.File]::AppendAllText((Join-Path $logs 'Drivers.log'), ($Lines -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding($true)))
}

function Install-NtlikeModelDrivers {
    $code = 0
    if ((& pnputil.exe '/?' | Out-String) -match '/add-driver') {
        $output = @(& pnputil.exe /add-driver (Join-Path $folder '*.inf') /subdirs /install 2>&1 | ForEach-Object { [string]$_ })
        $code = $LASTEXITCODE
    }
    else {
        $output = @(foreach ($inf in @(Get-ChildItem -LiteralPath $folder -Filter '*.inf' -Recurse -File)) { & pnputil.exe -i -a $inf.FullName 2>&1 | ForEach-Object { [string]$_ } })
    }

    Write-NtlikeDriverLog ($output + ('Code ' + $code))
    # Le redemarrage demande par un pilote est laisse a la post-installation, ou a la tache des clones.
    if ($code -eq 3010) {
        [IO.File]::WriteAllText($folder + '.restart', '3010')
        # Cle volatile : elle disparait au redemarrage, qui n'est alors plus a faire.
        try { [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\NTLikeDriversRestart', [Microsoft.Win32.RegistryKeyPermissionCheck]::Default, [Microsoft.Win32.RegistryOptions]::Volatile).Close() }
        catch { Write-NtlikeDriverLog ('Redemarrage a faire a la main : ' + $_.Exception.Message) }
    }
    & reg.exe add 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion' /v DevicePath /t REG_EXPAND_SZ /d '%SystemRoot%\inf' /f | Out-Null
}

$mutex = New-Object System.Threading.Mutex($false, 'Global\NTLike-ModelDrivers')
try { $owner = $mutex.WaitOne(3600000) } catch [System.Threading.AbandonedMutexException] { $owner = $true }
if (-not $owner) { exit 1 }
try {
    # Absent : un autre declencheur vient de finir.
    if (Test-Path -LiteralPath (Join-Path $folder 'install.cmd')) {
        Write-NtlikeDriverLog ('[' + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') + '] Pilotes du modele ' + $Mode)
        try { Install-NtlikeModelDrivers } catch { Write-NtlikeDriverLog ('Echec : ' + $_.Exception.Message) }
        for ($i = 0; ($i -lt 5) -and ($Mode -ne 'specialize') -and (Test-Path -LiteralPath $folder); $i++) {
            if ($i -gt 0) { Start-Sleep -Seconds 2 }
            Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
finally {
    $mutex.ReleaseMutex()
}
