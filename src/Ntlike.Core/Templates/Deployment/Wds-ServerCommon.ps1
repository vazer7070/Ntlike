    # --- Fonctions exécutées sur le serveur WDS (définies dans le bloc de script envoyé par Invoke-Command) ---

    function Write-NtlikeStep {
        param([string]$Message)
        Write-Host ('[NTLike] ' + $Message)
    }

    function Assert-NtlikeWdsServer {
        $service = Get-Service -Name 'WDSServer' -ErrorAction SilentlyContinue
        if ($null -eq $service) {
            throw 'Le rôle Services de déploiement Windows (service WDSServer) n''est pas installé sur ce serveur.'
        }

        if ($service.Status -ne 'Running') {
            Write-Warning ('Le service WDSServer n''est pas démarré (état : ' + $service.Status + ').')
        }

        Import-Module -Name 'WDS' -ErrorAction Stop
        $os = Get-CimInstance -ClassName 'Win32_OperatingSystem'
        if ([int]$os.BuildNumber -gt 26100) {
            Write-Warning ('Build ' + $os.BuildNumber + ' : WDS est obsolète à partir de Windows Server 2028 (KB5129631). Préférez le démarrage PXE ou iPXE du kit de déploiement réseau NTLike.')
        }
    }

    function Get-NtlikeRemoteInstallRoot {
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP'
        $item = Get-ItemProperty -LiteralPath $key -Name 'RootFolder' -ErrorAction SilentlyContinue
        if ($null -eq $item -or [string]::IsNullOrWhiteSpace([string]$item.RootFolder)) {
            throw 'Dossier RemoteInstall introuvable (WDSTFTP\RootFolder) : le serveur WDS est-il initialisé (wdsutil /Initialize-Server) ?'
        }

        return [string]$item.RootFolder
    }

    function Get-NtlikeHandsFreeState {
        # Lecture seule : 0 = désactivé (sûr), 1 = activé (non sûr), absent = bloqué sur un serveur à jour.
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend'
        if (-not (Test-Path -LiteralPath $key)) {
            return $null
        }

        $item = Get-ItemProperty -LiteralPath $key -Name 'AllowHandsFreeFunctionality' -ErrorAction SilentlyContinue
        if ($null -eq $item) {
            return $null
        }

        return [int]$item.AllowHandsFreeFunctionality
    }

    function Show-NtlikeHandsFreeState {
        $state = Get-NtlikeHandsFreeState
        Write-NtlikeStep 'Mode mains libres WDS (AllowHandsFreeFunctionality, CVE-2026-0386) :'
        if ($null -eq $state) {
            Write-NtlikeStep '  valeur absente : bloqué sur un serveur à jour (mises à jour du 14 avril 2026 et suivantes), autorisé seulement sur un serveur non mis à jour.'
        }
        elseif ($state -eq 0) {
            Write-NtlikeStep '  0 : désactivé (configuration sûre).'
        }
        elseif ($state -eq 1) {
            Write-Warning '  1 : ACTIVÉ. Les fichiers de réponses du client WDS sont remis sans authentification à tout poste du réseau ; remettez la valeur à 0 dès que possible.'
        }
        else {
            Write-Warning ('  valeur inattendue : ' + $state)
        }

        Write-NtlikeStep '  CVE-2026-0386 : un attaquant du réseau local peut récupérer sans authentification les fichiers de réponses servis aux clients WDS, identifiants compris. Microsoft bloque ce mode par défaut (KB5074952).'
        return $state
    }

    function Get-NtlikeWimImageName {
        # Lit le NAME (et non le DISPLAYNAME) de l'index dans les métadonnées XML du WIM : -ImageName d'Import-WdsInstallImage l'exige.
        param([string]$Path, [int]$Index)
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            $header = New-Object byte[] 208
            if ($stream.Read($header, 0, 208) -ne 208 -or [System.Text.Encoding]::ASCII.GetString($header, 0, 5) -ne 'MSWIM') {
                throw ('Fichier WIM invalide : ' + $Path)
            }

            $size = [BitConverter]::ToInt64($header, 72) -band 0x00FFFFFFFFFFFFFF
            $offset = [BitConverter]::ToInt64($header, 80)
            if ($size -lt 2 -or $size -gt 67108864) {
                throw ('Métadonnées XML du WIM illisibles : ' + $Path)
            }

            $buffer = New-Object byte[] ([int]$size)
            $null = $stream.Seek($offset, [System.IO.SeekOrigin]::Begin)
            $read = 0
            while ($read -lt $size) {
                $count = $stream.Read($buffer, $read, [int]$size - $read)
                if ($count -le 0) {
                    throw ('Métadonnées XML du WIM tronquées : ' + $Path)
                }

                $read += $count
            }
        }
        finally {
            $stream.Dispose()
        }

        $xml = [xml]([System.Text.Encoding]::Unicode.GetString($buffer).TrimStart([char]0xFEFF))
        $image = @($xml.WIM.IMAGE | Where-Object { [int]$_.INDEX -eq $Index })
        if ($image.Count -eq 0) {
            throw ('Index ' + $Index + ' absent de ' + $Path)
        }

        $name = [string]$image[0].NAME
        if ([string]::IsNullOrWhiteSpace($name)) {
            throw ('L''index ' + $Index + ' de ' + $Path + ' n''a pas de nom (NAME).')
        }

        return $name
    }

    function Get-NtlikeWdsImageName {
        # Les objets WDS exposent le nom tantôt dans ImageName, tantôt dans Name.
        param($Image)
        if ($null -ne $Image.PSObject.Properties['ImageName'] -and -not [string]::IsNullOrWhiteSpace([string]$Image.ImageName)) {
            return [string]$Image.ImageName
        }

        return [string]$Image.Name
    }

    function Invoke-NtlikeWdsUtil {
        param([string[]]$Arguments)
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $output = @(& wdsutil.exe @Arguments 2>&1 | ForEach-Object { [string]$_ })
            $code = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $previous
        }

        if ($code -ne 0) {
            throw ('wdsutil ' + ($Arguments -join ' ') + ' a échoué (code ' + $code + ') : ' + ($output -join ' '))
        }
    }
