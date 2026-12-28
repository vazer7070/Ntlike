# Archives, squashfs, dossiers et distributions WSL faits à partir du système ouvert, sans le copier : une couche posée sur lui reçoit ce qui ne
# vaut que pour eux. Elle s'ouvre et s'emploie comme la racine d'un disque (ntl_disk_do, ntl_disk_install).

# ntl_archive_open NOM : la racine de l'archive est $NTL_SESSION/disks/NOM/root.
ntl_archive_open() {
    local mount disk=$NTL_SESSION/disks/$1
    mkdir -p -- "$disk"/{upper,work,root}
    chmod --reference="$NTL_ROOT" -- "$disk/upper"
    chown --reference="$NTL_ROOT" -- "$disk/upper"
    touch --reference="$NTL_ROOT" -- "$disk/upper"
    ntl_overlay "$disk/upper" "$disk/work" "$NTL_ROOT" "$disk/root"
    # Une couche ne montre pas ce qui est monté sur celle du dessous : autres partitions d'un disque ouvert.
    while IFS= read -r mount; do cp -ax -- "$NTL_ROOT$mount/." "$disk/root$mount/"; done < <(ntl_root_mounts)
    # Leur contenu est maintenant dans la racine.
    if [ -s "$NTL_SESSION/root-mounts" ] && [ -f "$disk/root/etc/fstab" ]; then
        awk 'NR == FNR { moved[$0] = 1; next } /^[ \t]*#/ || !($2 in moved)' "$NTL_SESSION/root-mounts" "$disk/root/etc/fstab" >"$disk/fstab"
        cat -- "$disk/fstab" >"$disk/root/etc/fstab"
    fi
    ntl_disk_clean "$disk/root"
    ntl_disk_enter "$1"
}

# ntl_root_mounts : partitions montées dans le système ouvert, quand il vient d'un disque, le parent d'abord.
ntl_root_mounts() { if [ -f "$NTL_SESSION/root-mounts" ]; then cat -- "$NTL_SESSION/root-mounts"; fi; }

# ntl_archive_close NOM [keep] : « keep » : le système garde son identité, ses clés et ses journaux.
ntl_archive_close() {
    local last=ntl_disk_identity
    if [ "${2:-}" = keep ]; then last=ntl_ssh_keys; fi
    if [ "$1" != wsl ]; then last+=$'\n'ntl_labels; fi   # WSL n'a pas SELinux
    ntl_disk_do "$1" <<<"$last"
    ntl_disk_leave "$1"
}

ntl_archive_drop() {
    umount -- "$NTL_SESSION/disks/$1/root"
    rm -rf --one-file-system -- "$NTL_SESSION/disks/$1"
}

# ntl_archive_save NOM FORMAT SORTIE [IMAGE [COMPRESSION BLOC]] : tar, targz, tarxz, tarzst, wsl, squashfs ou folder.
ntl_archive_save() {
    local root=$NTL_SESSION/disks/$1/root format=$2 output=$3 size percent
    if [ -n "${4:-}" ]; then ntl_keep_source "$4" "$output"; fi
    mkdir -p -- "$(dirname -- "$output")"
    case $format in
        folder) ntl_archive_folder "$root" "$output"; ntl_give "$output"; return 0 ;;
        squashfs)
            ntl_partial "$output.partial"
            ntl_squash "$root" "$output.partial" "${5:-zstd}" "${6:-1048576}"
            ;;
        *)
            ntl_partial "$output.partial"
            size=$(du -sB1 --apparent-size -- "$root" | cut -f1)
            { ntl_archive_tar "$root" | pv -n -s "$size" 2>&4 | ntl_archive_compress "$format" >"$output.partial"; } 4>&1 |
                while IFS= read -r percent; do ntl_progress "$((percent > 100 ? 100 : percent))"; done
            ;;
    esac
    mv -f -- "$output.partial" "$output"
    ntl_partial ''
    ntl_give "$output"
}

# ntl_archive_read ARCHIVE SQUASHFS : une archive de système, telle quelle, dans un squashfs qui s'ouvre comme une couche.
ntl_archive_read() {
    local tool=cat folder=$2.root
    mkdir -p -- "$(dirname -- "$2")"
    case $(od -An -tx1 -N 6 -- "$1" | tr -d ' ') in
        1f8b*) if command -v pigz >/dev/null; then tool='pigz -dc'; else tool='gzip -dc'; fi ;;
        fd377a585a00) tool='xz -T0 -dc' ;;
        28b52ffd*) tool='zstd -dc' ;;
        425a68*) tool='bzip2 -dc' ;;
        04224d18*) tool='lz4 -dc' ;;
    esac
    if ntl_archive_feed "$1" "$tool" sqfstar -comp zstd -Xcompression-level 3 -b 1M -no-progress -quiet "$2"; then return 0; fi
    # sqfstar refuse les archives creuses (tar -S), que tar lit : elles passent par un dossier.
    printf 'Lecture par un dossier provisoire.\n'
    rm -rf --one-file-system -- "$2" "$folder"
    mkdir -- "$folder"
    ntl_archive_feed "$1" "$tool" tar -C "$folder" --numeric-owner --same-owner --acls --xattrs --xattrs-include='*' -xpf -
    mksquashfs "$folder" "$2" -comp zstd -Xcompression-level 3 -b 1M -noappend -no-progress -quiet -xattrs >&2
    rm -rf --one-file-system -- "$folder"
}

# ntl_archive_feed ARCHIVE LECTEUR COMMANDE… : donne à la commande l'archive décompressée par le lecteur.
ntl_archive_feed() {
    local archive=$1 tool=$2 size percent
    shift 2
    size=$(stat -c %s -- "$archive")
    # shellcheck disable=SC2086
    { pv -n -s "$size" -- "$archive" 2>&4 | $tool | "$@" >&2; } 4>&1 | while IFS= read -r percent; do ntl_progress "$((percent > 100 ? 100 : percent))"; done
}

# ntl_archive_compression NOM : « compression bloc » d'un squashfs ; same : ceux du squashfs ouvert, zstd pour un autre système.
ntl_archive_compression() {
    local file
    if [ "$1" != same ]; then printf '%s 1048576' "$1"; return 0; fi
    # Une archive ouverte est passée par un squashfs provisoire.
    if [ ! -f "$NTL_SESSION/media/source.squashfs" ]; then for file in "$NTL_SESSION"/sys-*/format; do if [ -f "$file" ]; then cat -- "$file"; return 0; fi; done; fi
    printf 'zstd 1048576'
}

# La racine de l'archive est celle du système ; propriétaires, capacités, ACL et liens durs sont gardés.
# Un système lu dans une image sans attributs étendus les fait annoncer à chaque fichier : ces lignes n'apprennent rien.
ntl_archive_tar() {
    find "$1" -mindepth 1 -maxdepth 1 -printf '%P\0' | LC_ALL=C sort -z |
        tar -C "$1" --null -T - --numeric-owner --acls --xattrs --xattrs-include='*' --xattrs-exclude='trusted.*' --sort=name --warning=no-file-ignored -cf - \
            2> >(grep -v ': Warning: Cannot [a-z]*listxattr[a-z]*: Operation not supported$' >&2 || true)
}

ntl_archive_compress() {
    case $1 in
        targz) if command -v pigz >/dev/null; then pigz -c; else gzip -c; fi ;;
        # Les anciennes versions de WSL ne lisent que gzip.
        wsl) if command -v pigz >/dev/null; then pigz -9 -c; else gzip -9 -c; fi ;;
        tarxz) xz -T0 -c ;;
        tarzst) zstd -q -T0 -12 -c ;;
        *) cat ;;
    esac
}

# ntl_archive_folder RACINE DOSSIER : remplace un système déjà déposé là, jamais un autre contenu.
ntl_archive_folder() {
    if [ -d "$2" ] && [ -n "$(ls -A -- "$2")" ] && [ ! -e "$2/etc/os-release" ] && [ ! -L "$2/etc/os-release" ]; then
        ntl_fail "Le dossier contient autre chose qu'un système : $2"
    fi
    mkdir -p -- "$2"
    rsync -aHAXS --numeric-ids --delete -- "$1/" "$2/"
}

# ntl_content_save ISO FORMAT SORTIE MIO [CHEMIN…] : contenu d'une ISO, folder, targz, tarzst ou zip. MIO : un fichier plus grand est découpé en
# .001, .002… ; 0 = jamais. CHEMIN : seulement ces dossiers et ces fichiers.
ntl_content_save() {
    local iso=$1 format=$2 output=$3 limit=$4 folder=$NTL_SESSION/content path name
    shift 4
    ntl_keep_source "$iso" "$output"
    rm -rf --one-file-system -- "$folder"
    mkdir -p -- "$folder" "$(dirname -- "$output")"
    if [ $# -eq 0 ]; then set -- /; fi
    for path in "$@"; do
        mkdir -p -- "$(dirname -- "$folder/$path")"
        ntl_iso_extract "$iso" "/${path#/}" "$folder/${path#/}"
    done
    if [ -z "$(ls -A -- "$folder")" ]; then ntl_fail 'Aucun fichier lu dans cette ISO.'; fi
    chmod -R u+rwX,go+rX -- "$folder"
    if [ "$limit" -gt 0 ]; then
        while IFS= read -r -d '' path; do
            name=${path#"$folder"}
            printf 'Découpé : %s\n' "$name"
            # Rien ne réunit les parties : le système ne trouverait plus ces fichiers.
            case ${name,,} in *.squashfs | *.sfs | *.erofs | *.img | *.deb | *.udeb | *.rpm | */vmlinuz* | */initrd* | */initramfs* | */linux | */bzimage) ntl_warn "Découpé, à réunir avant usage : $name" ;; esac
            split -b "${limit}M" -a 3 --numeric-suffixes=1 -- "$path" "$path."
            rm -f -- "$path"
        done < <(find "$folder" -type f -size +"$((limit * 1024))"k -print0)
    fi
    ntl_partial "$output.partial"
    case $format in
        folder)
            # Un dossier qui contient autre chose qu'une ancienne copie n'est pas vidé.
            for path in "$output"/* "$output"/.[!.]*; do
                name=${path##*/}
                if [ -e "$path" ] && [ ! -e "$folder/$name" ]; then ntl_fail "Le dossier contient déjà autre chose : $name"; fi
            done
            mkdir -p -- "$output"
            rsync -rlt --delete -- "$folder/" "$output/"
            ;;
        zip)
            # Vers un flux : zip ajouterait « .zip » au nom provisoire.
            (cd -- "$folder" && zip -q -r -y -1 - .) >"$output.partial"
            ;;
        *) tar -C "$folder" --owner=0 --group=0 --numeric-owner --sort=name -cf - . | ntl_archive_compress "$format" >"$output.partial" ;;
    esac
    if [ "$format" != folder ]; then mv -f -- "$output.partial" "$output"; fi
    ntl_partial ''
    rm -rf --one-file-system -- "$folder"
    ntl_give "$output"
}
