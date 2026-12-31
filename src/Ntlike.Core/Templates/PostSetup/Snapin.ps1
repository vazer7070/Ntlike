# =============================================================================
# Bibliothèque NTLike de post-installation : paquet d'un snapin FOG (Windows PowerShell 4.0 et suivants).
#
# Le client FOG extrait le paquet, lance ntlike-install.cmd sous le compte SYSTEM, lit le code de sortie, puis supprime le
# dossier. Codes : 0 (installé, déjà présent ou non concerné), 3010 (redémarrage attendu), 1618 (à reprendre plus tard),
# sinon l'échec, avec le code de l'installateur s'il y en a un.
# =============================================================================

function Protect-NtlikeSecrets {
    # Arguments secrets extraits du paquet : réservés à SYSTEM et aux Administrateurs jusqu'à leur suppression.
    $folder = Join-Path $NtlikeRoot 'Scripts\Secrets'
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) { return }
    try {
        $icacls = Join-Path $env:SystemRoot 'System32\icacls.exe'
        $null = & $icacls $folder '/inheritance:r' '/grant:r' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F'
        if ($LASTEXITCODE -eq 0) { $null = & $icacls (Join-Path $folder '*') '/reset' '/T' }
        if ($LASTEXITCODE -ne 0) { throw ('icacls a renvoyé {0}' -f $LASTEXITCODE) }
    }
    catch {
        Write-NtlikeLog -Message ('Arguments secrets : accès non restreint ({0}).' -f $_.Exception.Message) -Level Warning
    }
}

function Write-NtlikeSoftwareReport {
    # Ce que le logiciel est devenu, sur une ligne que NTLike lit.
    param([Parameter(Mandatory = $true)][string]$Name)

    $step = @($script:NtlikeSteps.ToArray())[-1]
    if (-not $step) { return }
    $line = [ordered]@{ section = 'software'; status = 'failed'; name = $Name }
    switch ($step.Status) {
        'Succeeded' { $line.status = 'added' }
        'Skipped' { $line.status = 'info' }
        'Deferred' { $line.status = 'notRun' }
    }

    if ($step.Message) {
        $text = ([string]$step.Message -replace '\s+', ' ').Trim()
        $line.detail = $text.Substring(0, 1).ToUpper() + $text.Substring(1)
    }

    [Console]::Out.WriteLine('##ntlike report ' + (ConvertTo-Json -InputObject $line -Compress))
}

function Get-NtlikeSnapinExitCode {
    # Code donné au serveur FOG d'après celui de la session.
    param(
        [Parameter(Mandatory = $true)][int]$SessionCode,
        [switch]$RestartAlways
    )

    if ($SessionCode -eq 0) {
        $installed = @($script:NtlikeSteps.ToArray() | Where-Object { $_.Status -eq 'Succeeded' }).Count -gt 0
        if ($installed -and ($RestartAlways -or $script:NtlikeRebootRequested)) { return 3010 }
        return 0
    }

    if (@(0, 3010) -notcontains $script:NtlikeFailedExitCode) { return $script:NtlikeFailedExitCode }
    return $SessionCode
}
