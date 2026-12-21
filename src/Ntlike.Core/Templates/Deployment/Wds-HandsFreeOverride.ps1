
    # --- Dérogation explicite du preset (AllowHandsFreeOverride) : appliquée uniquement avec -Force ---
    if ($Settings.EnableHandsFree) {
        Write-Warning '=============================================================================='
        Write-Warning 'ACTIVATION DU MODE MAINS LIBRES WDS (AllowHandsFreeFunctionality = 1), demandée par -Force.'
        Write-Warning 'CVE-2026-0386 : tout poste du réseau local pourra récupérer sans authentification les fichiers de réponses du client WDS.'
        Write-Warning 'Microsoft le déconseille (KB5074952). Réservez ce mode à un réseau de déploiement isolé et remettez la valeur à 0 ensuite.'
        Write-Warning '=============================================================================='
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
