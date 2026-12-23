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
    ntl_disk_clean "$disk/root"
    ntl_disk_enter "$1"
}

# ntl_root_mounts : partitions montées dans le système ouvert, quand il vient d'un disque, le parent d'abord.
ntl_root_mounts() { if [ -f "$NTL_SESSION/root-mounts" ]; then cat -- "$NTL_SESSION/root-mounts"; fi; }

# ntl_archive_close NOM [keep] : « keep » : le système garde son identité, ses clés et ses journaux.
ntl_archive_close() {
    if [ "${2:-}" = keep ]; then ntl_disk_do "$1" <<<ntl_ssh_keys; else ntl_disk_do "$1" <<<ntl_disk_identity; fi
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
                while IFS= read -r percent; do ntl_progress "$percent"; done
            ;;
    esac
    mv -f -- "$output.partial" "$output"
    ntl_partial ''
    ntl_give "$output"
}

# ntl_archive_read ARCHIVE SQUASHFS : une archive de système, telle quelle, dans un squashfs qui s'ouvre comme une couche.
ntl_archive_read() {
    local size percent tool=cat
    mkdir -p -- "$(dirname -- "$2")"
    size=$(stat -c %s -- "$1")
    case $(od -An -tx1 -N 6 -- "$1" | tr -d ' ') in
        1f8b*) if command -v pigz >/dev/null; then tool='pigz -dc'; else tool='gzip -dc'; fi ;;
        fd377a585a00) tool='xz -T0 -dc' ;;
        28b52ffd*) tool='zstd -dc' ;;
        425a68*) tool='bzip2 -dc' ;;
        04224d18*) tool='lz4 -dc' ;;
    esac
    # shellcheck disable=SC2086
    { pv -n -s "$size" -- "$1" 2>&4 | $tool | sqfstar -comp zstd -Xcompression-level 3 -b 1M -no-progress -quiet -- "$2" >&2; } 4>&1 | while IFS= read -r percent; do ntl_progress "$percent"; done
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
ntl_archive_tar() {
    find "$1" -mindepth 1 -maxdepth 1 -printf '%P\0' | LC_ALL=C sort -z |
        tar -C "$1" --null -T - --numeric-owner --acls --xattrs --xattrs-include='*' --xattrs-exclude='trusted.*' --sort=name --warning=no-file-ignored -cf -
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
