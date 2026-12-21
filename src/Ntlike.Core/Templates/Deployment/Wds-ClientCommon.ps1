# --- Fonctions exécutées sur le poste qui lance le script ---

function Write-NtlikeStep {
    param([string]$Message)
    Write-Host ('[NTLike] ' + $Message)
}

function Test-NtlikeAnswerFileSecrets {
    # Un fichier publié sous REMINST est lisible par tout utilisateur du domaine : aucun mot de passe ni identifiant.
    param([string]$Content)
    return $Content -match '<\s*([A-Za-z0-9_]+:)?(Password|AdministratorPassword|AccountData|Credentials)\b'
}

function Invoke-NtlikeOnWdsServer {
    # Exécute $Work sur le serveur WDS : localement, ou par PowerShell à distance (Invoke-Command).
    # Les fichiers désignés par $FileKeys sont d'abord copiés dans $StagingPath sur le serveur (les chemins des cmdlets
    # WDS sont résolus sur le serveur, et un partage n'y est pas accessible à cause du « double saut » d'authentification).
    param(
        [Parameter(Mandatory = $true)][scriptblock]$Work,
        [Parameter(Mandatory = $true)][hashtable]$Settings,
        [string[]]$FileKeys = @(),
        [string]$Server,
        [bool]$UseRemoting,
        [System.Management.Automation.PSCredential]$Credential,
        [string]$StagingPath,
        [switch]$KeepStaging
    )

    $remote = $UseRemoting -and -not [string]::IsNullOrWhiteSpace($Server)
    $session = $null
    $staged = @()
    try {
        if ($remote) {
            $sessionArguments = @{ ComputerName = $Server; ErrorAction = 'Stop' }
            if ($null -ne $Credential) {
                $sessionArguments.Credential = $Credential
            }

            Write-NtlikeStep ('Connexion à ' + $Server + ' (PowerShell à distance)')
            $session = New-PSSession @sessionArguments
        }

        foreach ($key in $FileKeys) {
            $source = [string]$Settings[$key]
            if ([string]::IsNullOrWhiteSpace($source)) {
                continue
            }

            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                throw ('Fichier introuvable : ' + $source)
            }

            # Chemin complet : les méthodes .NET ne connaissent pas le dossier courant de PowerShell.
            $source = (Resolve-Path -LiteralPath $source).ProviderPath
            $Settings[$key] = $source
            if (-not $remote -and -not $source.StartsWith('\\')) {
                continue
            }

            $destination = Join-Path $StagingPath ([System.IO.Path]::GetFileName($source))
            if ($remote) {
                Write-NtlikeStep ('Copie de ' + $source + ' vers ' + $destination + ' sur ' + $Server)
                Invoke-Command -Session $session -ScriptBlock { param($Path) New-Item -ItemType Directory -Path $Path -Force | Out-Null } -ArgumentList $StagingPath
                Copy-Item -LiteralPath $source -Destination $destination -ToSession $session -Force
            }
            else {
                Write-NtlikeStep ('Copie de ' + $source + ' vers ' + $destination)
                New-Item -ItemType Directory -Path $StagingPath -Force | Out-Null
                Copy-Item -LiteralPath $source -Destination $destination -Force
            }

            $Settings[$key] = $destination
            $staged += $destination
        }

        if ($remote) {
            Invoke-Command -Session $session -ScriptBlock $Work -ArgumentList $Settings
        }
        else {
            & $Work $Settings
        }
    }
    finally {
        if (-not $KeepStaging -and $staged.Count -gt 0) {
            Write-NtlikeStep 'Suppression des copies temporaires'
            if ($remote) {
                if ($null -ne $session) {
                    Invoke-Command -Session $session -ScriptBlock { param($Paths) foreach ($path in $Paths) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue } } -ArgumentList (, $staged)
                }
            }
            else {
                foreach ($path in $staged) {
                    Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
                }
            }
        }

        if ($null -ne $session) {
            Remove-PSSession -Session $session
        }
    }
}
