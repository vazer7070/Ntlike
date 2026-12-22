
    # --- Mode mains libres : activé seulement avec -Force ---
    if ($Settings.EnableHandsFree) {
        Write-Warning 'ACTIVATION DU MODE MAINS LIBRES WDS : tout poste du réseau pourra lire les fichiers de réponses du client WDS (CVE-2026-0386).'
        Write-Warning 'Remettez AllowHandsFreeFunctionality à 0 après le déploiement.'
        $handsFreeKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend'
        if (-not (Test-Path -LiteralPath $handsFreeKey)) {
            New-Item -Path $handsFreeKey -Force | Out-Null
        }

        New-ItemProperty -LiteralPath $handsFreeKey -Name 'AllowHandsFreeFunctionality' -PropertyType DWord -Value 1 -Force | Out-Null
        $logDirectory = Join-Path $env:ProgramData 'NTLike\Logs'
        New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
        Add-Content -LiteralPath (Join-Path $logDirectory 'wds-handsfree.log') -Value ((Get-Date).ToString('s') + ' AllowHandsFreeFunctionality=1 (CVE-2026-0386) par ' + $env:USERDOMAIN + '\' + $env:USERNAME)
        Write-NtlikeStep 'Redémarrage du service WDSServer'
        Restart-Service -Name 'WDSServer'
        $handsFree = 1
    }
