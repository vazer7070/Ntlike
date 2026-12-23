# Supports d'Arch Linux et de ses dérivées.

# ntl_archiso_sums IMAGE CHEMIN : sommes du système refait. La signature de l'original ne vaut plus et ne peut être refaite : elle est retirée, et les
# entrées de menu qui la contrôlaient (« verify », « cms_verify ») contrôlent la somme.
ntl_archiso_sums() {
    local iso=$1 path=${2#/} media=$NTL_SESSION/media folder name file
    folder=$(dirname -- "$path")
    name=$(basename -- "$path")
    [ -f "$media/$path" ] || ntl_fail "Système refait introuvable : $path"
    (cd -- "$media/$folder" && sha512sum -- "$name") >"$media/$folder/${name%.*}.sha512"
    ntl_iso_files "$iso" | { grep -xE "/$folder/$name(\.cms)?\.sig" || true; } >>"$media/.remove"
    while IFS= read -r file; do
        if [ ! -f "$media$file" ]; then ntl_iso_extract "$iso" "$file" "$media$file.new"; else cp -- "$media$file" "$media$file.new"; fi
        if grep -qE '(^|[[:space:]])(cms_)?verify=y' "$media$file.new"; then
            sed -E 's/(^|[[:space:]])(cms_)?verify=y/\1checksum=y/g' "$media$file.new" >"$media$file"
        fi
        rm -f -- "$media$file.new"
    done < <(ntl_iso_files "$iso" | grep -iE '^/(boot|efi|syslinux|loader)/.*\.(cfg|conf)$' || true)
    find "$media" -mindepth 1 -type d -empty -delete
}
