# --- Dossier de montage de boot.wim : rien ne doit déjà y être monté ---
# Variables : $NtlBootMount (dossier de montage).
# L'étape suivante démonte ce dossier sans enregistrer : une autre image qui y serait restée montée perdrait ses
# modifications, et ses fichiers de démarrage seraient copiés dans le support à la place de ceux de boot.wim.

if (Test-Path -LiteralPath $NtlBootMount -PathType Container) {
    if (@(Get-ChildItem -LiteralPath $NtlBootMount -Force).Count -gt 0) {
        throw ('Le dossier de montage n''est pas vide : {0}. Si une image y est encore montée, démontez-la (dism /Unmount-Image /MountDir:"{0}" avec /Commit pour enregistrer ses modifications ou /Discard pour les abandonner, puis dism /Cleanup-Mountpoints) ; sinon, videz ce dossier. Reprenez ensuite le plan à cette étape.' -f $NtlBootMount)
    }
}
