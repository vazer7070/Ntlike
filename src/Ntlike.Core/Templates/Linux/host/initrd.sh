# initrd des installeurs : le noyau lit plusieurs archives cpio à la suite, la dernière l'emporte.

# ntl_initrd_pack DOSSIER SORTIE : archive du dossier, qui reproduit la racine de l'initrd ; tout y appartient à root.
ntl_initrd_pack() {
    # Un dossier de l'archive remplace les droits du dossier déjà là.
    find "$1" -type d -exec chmod 0755 {} +
    mkdir -p -- "$(dirname -- "$2")"
    (cd -- "$1" && find . -mindepth 1 -printf '%P\n' | LC_ALL=C sort | cpio -o -H newc -R 0:0 --quiet) | gzip -9n >"$2"
}

# ntl_initrd_append ORIGINAL SORTIE DOSSIER : l'original, inchangé, suivi de l'archive du dossier.
ntl_initrd_append() {
    local extra
    extra=$(mktemp -p "$NTL_SESSION/tmp")
    ntl_initrd_pack "$3" "$extra"
    mkdir -p -- "$(dirname -- "$2")"
    # La suite commence sur un multiple de quatre octets.
    { cat -- "$1"; head -c $(((4 - $(stat -c %s -- "$1") % 4) % 4)) /dev/zero; cat -- "$extra"; } >"$2"
    rm -f -- "$extra"
}

# ntl_initrd_answers : chaque ntlike/NOM.cfg du support devient ntlike/NOM.gz, un initrd qui porte /preseed.cfg et, s'il existe, NOM.host.
ntl_initrd_answers() {
    local file work
    for file in "$NTL_SESSION"/media/ntlike/*.cfg; do
        [ -f "$file" ] || continue
        work=$(mktemp -d -p "$NTL_SESSION/tmp")
        mv -- "$file" "$work/preseed.cfg"
        chmod 0600 -- "$work/preseed.cfg"
        if [ -f "${file%.cfg}.host" ]; then mv -- "${file%.cfg}.host" "$work/ntlike-host"; fi
        ntl_initrd_pack "$work" "${file%.cfg}.gz"
        rm -rf -- "${work:?}"
    done
}
