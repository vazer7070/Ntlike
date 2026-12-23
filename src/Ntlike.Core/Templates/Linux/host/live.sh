# Images live dont le système est dans un seul fichier : Fedora, Red Hat et openSUSE (LiveOS), Arch (airootfs).

# ntl_live_pack SYSTÈME IMAGE CHEMIN COMPRESSION : refait ce fichier dans la forme de l'original (squashfs ou erofs, avec ou sans disque ext4 à
# l'intérieur) et le place sur le support.
ntl_live_pack() {
    local system=$1 source=$2 path=${3#/} compression=$4 base=$NTL_SESSION/$1 output=$NTL_SESSION/media/${3#/} kind offset size inner label content file algorithm
    content=$base/merged
    mkdir -p -- "$(dirname -- "$output")"
    rm -f -- "$output"
    if [ -d "$source" ]; then file=$source/$path offset=0; else
        file=$source
        read -r offset size < <(ntl_iso_table "$source" | awk -F '\t' -v path="/$path" '$1 == "f" && $4 == path { print $2, $3 }')
    fi
    kind=$(ntl_live_kind "$file" "$offset")
    if [ -f "$base/inner" ]; then
        read -r inner size label <"$base/inner" || true
        content=$base/nested
        ntl_live_disk "$base/merged" "$content/LiveOS/$inner" "$size" "$label"
    fi
    if [ "${kind%% *}" = erofs ]; then
        algorithm=${kind#* }
        case $compression in xz) algorithm=lzma ;; zstd) algorithm=zstd ;; gzip) algorithm=deflate ;; esac
        if ! mkfs.erofs --help 2>&1 | grep -q "Available compressors are:.*\b$algorithm\b"; then algorithm=lz4hc; fi
        case $algorithm in lzma) algorithm=lzma,6 ;; lz4 | lz4hc) algorithm=lz4hc,12 ;; none) algorithm='' ;; esac
        mkfs.erofs --quiet ${algorithm:+"-z$algorithm"} -C 65536 -Eall-fragments,fragdedupe=inode "$output" "$content" 2>/dev/null ||
            mkfs.erofs --quiet ${algorithm:+"-z$algorithm"} "$output" "$content"
    else ntl_pack "$system" "$content" "$output" "$compression"; fi
    chmod 0644 -- "$output"
    rm -rf --one-file-system -- "$base/nested"
}

# ntl_live_kind FICHIER DÉCALAGE : « squashfs », ou « erofs ALGORITHME ».
ntl_live_kind() {
    local at=$(($2 + 1024)) flags
    if [ "$(od -An -tx4 -j "$at" -N 4 -- "$1" | tr -d ' ')" != e0f5e1e2 ]; then echo squashfs; return; fi
    flags=$(od -An -tu2 -j $((at + 84)) -N 2 -- "$1" | tr -d ' ')
    if [ "$flags" = 0 ]; then echo 'erofs none'
    elif [ $((flags & 8)) != 0 ]; then echo 'erofs zstd'
    elif [ $((flags & 2)) != 0 ]; then echo 'erofs lzma'
    elif [ $((flags & 4)) != 0 ]; then echo 'erofs deflate'
    else echo 'erofs lz4hc'; fi
}

# ntl_live_disk DOSSIER FICHIER OCTETS NOM : disque ext4 qui contient ce dossier, de la taille de l'original ou plus grand s'il le faut.
ntl_live_disk() {
    local needed inodes size=$3
    mkdir -p -- "$(dirname -- "$2")"
    needed=$(ntl_root_size "$1")
    inodes=$(find "$1" -printf . | wc -c)
    # Inodes de 256 octets, journal et tables compris.
    needed=$((needed + needed / 12 + inodes * 512 + 134217728))
    if [ "$size" -lt "$needed" ]; then size=$needed; fi
    truncate -s "$((size / 1048576 * 1048576 + 1048576))" -- "$2"
    mkfs.ext4 -q -F -m 1 -N "$((inodes * 5 / 4 + 4096))" -L "${4:0:16}" -d "$1" "$2"
}

# ntl_live_kernel SYSTÈME IMAGE NOYAU… -- INITRD… : le support démarre le noyau du système ouvert, avec un initrd refait par le système lui-même :
# dracut et ses modules de session live, ou mkinitcpio et le réglage d'archiso. Sans changement, rien n'est refait.
ntl_live_kernel() {
    local system=$1 source=$2 media=$NTL_SESSION/media upper=$NTL_SESSION/$1/upper version current changed module modules=() kernels=() file options=()
    shift 2
    while [ "$1" != -- ]; do kernels+=("${1#/}"); shift; done
    shift
    ntl_iso_extract "$source" "/${kernels[0]}" "$NTL_SESSION/tmp/vmlinuz"
    current=$(ntl_kernel_version "$NTL_SESSION/tmp/vmlinuz")
    version=$(find "$upper/usr/lib/modules" "$upper/lib/modules" -mindepth 2 -maxdepth 2 -name 'vmlinuz*' -printf '%h\n' 2>/dev/null | sed 's|.*/||' | sort -V | tail -n 1 || true)
    if [ -z "$version" ]; then version=$(find "$NTL_ROOT/usr/lib/modules" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' 2>/dev/null | sort -V | tail -n 1 || true); fi
    if [ -z "$version" ]; then ntl_warn "Noyau du support inchangé : aucun module dans le système."; return 0; fi
    changed=$(ntl_layer_changes "$system" usr/lib/modules usr/lib/firmware usr/lib/dracut etc/dracut.conf.d etc/mkinitcpio.conf etc/mkinitcpio.conf.d etc/modprobe.d etc/modules-load.d | grep -v '/modules\.[a-z.]*$' | head -n 1 || true)
    if [ "$version" = "$current" ] && [ -z "$changed" ]; then return 0; fi
    file=$NTL_ROOT/usr/lib/modules/$version/vmlinuz
    if [ ! -f "$file" ]; then file=$NTL_ROOT/boot/vmlinuz-$version; fi
    # Arch : « /boot/vmlinuz-linux », sans version.
    if [ ! -f "$file" ]; then file=$(find "$NTL_ROOT/boot" -maxdepth 1 -name "vmlinuz-*" -print 2>/dev/null | sort -V | tail -n 1 || true); fi
    if [ ! -f "$file" ]; then ntl_warn "Noyau du support inchangé : noyau $version introuvable."; return 0; fi
    if chroot "$NTL_ROOT" /bin/sh -c 'command -v dracut' >/dev/null 2>&1; then
        for module in "$NTL_ROOT"/usr/lib/dracut/modules.d/*; do
            case $module in *dmsquash-live | *kiwi-live | *livenet | *dmsquash-live-ntfs | *pollcdrom) modules+=("${module##*/[0-9][0-9]}") ;; esac
        done
        case " ${modules[*]} " in *live*) ;; *) ntl_warn "Noyau du support inchangé : dracut-live absent du système."; return 0 ;; esac
        # Un module demandé dont il manque un programme (ntfs-3g, curl) arrête dracut : il est laissé de côté, comme dans l'image d'origine.
        until chroot "$NTL_ROOT" /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LANG=C.UTF-8 dracut --force --quiet --no-hostonly --no-hostonly-cmdline \
            --add "${modules[*]}" --kver "$version" /run/ntlike/outputs/initrd >"$NTL_SESSION/tmp/dracut" 2>&1; do
            module=$(sed -nE "s/.*[Mm]odule '([^']+)' cannot be .*/\1/p" "$NTL_SESSION/tmp/dracut" | sed -n 1p)
            case " ${modules[*]} " in *" ${module:-?} "*) ;; *) module='' ;; esac
            case $module in '' | dmsquash-live | kiwi-live) cat -- "$NTL_SESSION/tmp/dracut" >&2; ntl_fail "Initrd du support refusé par dracut." ;; esac
            for changed in "${!modules[@]}"; do if [ "${modules[changed]}" = "$module" ]; then unset "modules[changed]"; fi; done
        done
        cat -- "$NTL_SESSION/tmp/dracut"
    elif [ -f "$NTL_ROOT/etc/mkinitcpio.conf" ]; then
        if [ -f "$NTL_ROOT/etc/mkinitcpio.conf.d/archiso.conf" ]; then options=(-c /etc/mkinitcpio.conf.d/archiso.conf); fi
        chroot "$NTL_ROOT" /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LANG=C.UTF-8 mkinitcpio "${options[@]}" -k "$version" -g /run/ntlike/outputs/initrd ||
            ntl_warn "mkinitcpio a signalé des manques."
    else ntl_warn "Noyau du support inchangé : ni dracut ni mkinitcpio dans le système."; return 0; fi
    if [ "$version" != "$current" ]; then for module in "${kernels[@]}"; do install -D -m 0644 -- "$file" "$media/$module"; done; fi
    for file in "$@"; do install -D -m 0644 -- "$NTL_OUT/initrd" "$media/${file#/}"; done
    rm -f -- "$NTL_OUT/initrd"
    printf 'Noyau du support : %s\n' "$version"
}
