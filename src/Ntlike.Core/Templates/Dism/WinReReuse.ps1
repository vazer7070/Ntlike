# Recopie dans l'édition montée le Winre.wim déjà traité avec une autre édition, à condition que leurs originaux soient
# identiques (empreinte SHA-256) ; sinon l'édition garde son propre fichier.
# Variables : $NtlShared (Winre.wim traité), $NtlWinRe (Winre.wim de l'édition montée), $NtlServicedEdition (édition
# avec laquelle il a été traité), $NtlLastUse ($true : plus aucune édition n'en a besoin ensuite).
$fingerprint = $NtlShared + '.sha256'
if (-not (Test-Path -LiteralPath $NtlWinRe -PathType Leaf)) {
    Write-Warning ('Winre.wim absent de cette édition (' + $NtlWinRe + ') : rien à remplacer.')
}
elseif (-not (Test-Path -LiteralPath $NtlShared -PathType Leaf) -or -not (Test-Path -LiteralPath $fingerprint -PathType Leaf)) {
    Write-Warning ('Winre.wim de l''édition ' + $NtlServicedEdition + ' non traité ou introuvable (' + $NtlShared + ') : celui de cette édition est conservé tel quel, sans les pilotes ni les mises à jour demandés pour WinRE.')
}
elseif ((Get-NtlikeFileHash -Path $NtlWinRe) -ne [System.IO.File]::ReadAllText($fingerprint).Trim()) {
    Write-Warning ('Winre.wim de cette édition est différent de celui de l''édition ' + $NtlServicedEdition + ' : il est conservé tel quel, sans les pilotes ni les mises à jour demandés pour WinRE. Pour le traiter aussi, construisez cette édition séparément ou demandez le traitement de WinRE pour chaque édition.')
}
else {
    $before = Format-NtlikeSize -Path $NtlWinRe
    Copy-NtlikeKeepingAttributes -Source $NtlShared -Destination $NtlWinRe
    Write-Host ('Winre.wim traité avec l''édition ' + $NtlServicedEdition + ' recopié : ' + $before + ' -> ' + (Format-NtlikeSize -Path $NtlWinRe))
}

if ($NtlLastUse) {
    $directory = [System.IO.Path]::GetDirectoryName($NtlShared)
    try {
        Remove-NtlikeFile -Path $directory
    }
    catch {
        Write-Warning ('Impossible de supprimer le dossier de travail ' + $directory + ' : ' + $_.Exception.Message)
    }
}
