# Images ISO : lues et refaites par xorriso, jamais montées ni extraites.

# ntl_iso_files ISO : chemins des fichiers de l'image, un par ligne.
ntl_iso_files() {
    xorriso -indev "$1" -find / -type f -exec report_lba -- 2>/dev/null | sed -nE "s/^File data lba: .* , '(.*)'\$/\1/p" | sort -u
}

# ntl_build_iso ISO SORTIE [VOLUME] : refait l'image avec ce que les étapes ont laissé dans $NTL_SESSION/media et $NTL_OUT/media, dossiers
# qui reproduisent la racine du support.
ntl_build_iso() {
    mkdir -p -- "$NTL_SESSION/media"
    if [ -d "$NTL_OUT/media" ]; then cp -alf -- "$NTL_OUT/media/." "$NTL_SESSION/media/"; fi
    ntl_rebuild_iso "$1" "$NTL_SESSION/media" "$2" "${3:-}"
}

# ntl_rebuild_iso ISO DOSSIER SORTIE [VOLUME] : nouvelle image à partir de l'originale. DOSSIER reproduit la racine du support, avec
# les seuls fichiers ajoutés ou changés ; DOSSIER/.remove (facultatif) : un chemin ou un motif à retirer par ligne. Le démarrage (BIOS,
# UEFI, Secure Boot, clé USB) est repris à l'identique ; md5sum.txt suit les changements.
ntl_rebuild_iso() {
    local iso=$1 folder=$2 output=$3 volume=${4:-} work=$NTL_SESSION/iso name pattern options
    rm -rf --one-file-system -- "$work"
    mkdir -p -- "$work" "$(dirname -- "$output")"
    ntl_iso_files "$iso" >"$work/files"
    (cd -- "$folder" && find . -type f ! -path ./.remove ! -path ./md5sum.txt | sed 's|^\.||' | sort) >"$work/added"
    : >"$work/removed"
    if [ -f "$folder/.remove" ]; then
        while IFS= read -r pattern || [ -n "$pattern" ]; do
            [ -n "$pattern" ] || continue
            # shellcheck disable=SC2254
            while IFS= read -r name; do case $name in $pattern | $pattern/*) printf '%s\n' "$name" ;; esac; done <"$work/files"
        done <"$folder/.remove" | sort -u | comm -23 - "$work/added" >"$work/removed"
    fi
    options=(-indev "$iso" -outdev "$output" -joliet on -compliance joliet_long_names)
    if [ -n "$volume" ]; then options+=(-volid "$volume"); fi
    while IFS= read -r name; do options+=(-rm "$name" --); done <"$work/removed"
    if grep -qx /md5sum.txt "$work/files"; then
        xorriso -osirrox on:auto_chmod_on -indev "$iso" -extract /md5sum.txt "$work/before" 2>/dev/null
        {
            awk 'NR == FNR { changed["." $0] = 1; next } { name = $0; sub(/^[0-9a-f]+  /, "", name); if (!(name in changed)) print }' \
                <(cat -- "$work/added" "$work/removed") "$work/before"
            while IFS= read -r name; do printf '%s  .%s\n' "$(md5sum <"$folder$name" | cut -d' ' -f1)" "$name"; done <"$work/added"
        } | sort -k2 >"$work/md5sum.txt"
        options+=(-map "$work/md5sum.txt" /md5sum.txt -chown 0 /md5sum.txt -- -chgrp 0 /md5sum.txt -- -chmod 0444 /md5sum.txt --)
    fi
    while IFS= read -r name; do
        options+=(-map "$folder$name" "$name" -chown 0 "$name" -- -chgrp 0 "$name" -- -chmod 0444 "$name" --)
    done <"$work/added"
    rm -f -- "$output"
    # « xorriso : UPDATE : … 45.2% done » devient la progression de l'étape.
    xorriso -abort_on FAILURE -return_with SORRY 32 "${options[@]}" -boot_image any replay -commit 2>&1 |
        tee -- "$work/journal" | sed -unE 's/^xorriso : UPDATE :.* ([0-9]+)(\.[0-9]+)?% done.*/\1/p' | while IFS= read -r percent; do ntl_progress "$percent"; done || {
        tail -n 20 -- "$work/journal" >&2
        rm -f -- "$output"
        return 1
    }
}
