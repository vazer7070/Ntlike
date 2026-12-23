# Disque prêt à démarrer, en BIOS et en UEFI (Secure Boot compris), fait à partir de la racine ouverte. Boucles à décalage et mtools : ni partitions
# vues par le noyau, ni pilote vfat ou nbd.
#
# $NTL_SESSION/disks/NOM/root : racine du disque, le temps de sa préparation.
# $NTL_SESSION/disks/NOM/state : ce que les étapes suivantes doivent savoir.

ntl_disk_state() {
    # shellcheck disable=SC1090,SC1091
    . "$NTL_SESSION/disks/$1/state"
    disk=$NTL_SESSION/disks/$1
}

# ntl_loop FICHIER DÉBUT TAILLE [OPTION…] : boucle sur une partie d'un fichier, en octets ; son nom dans NTL_LOOP.
ntl_loop() {
    local file=$1 start=$2 size=$3
    shift 3
    NTL_LOOP=$(losetup --find --show --offset "$start" --sizelimit "$size" "$@" -- "$file")
}

# ntl_disk_open NOM FICHIER TAILLE SYSTÈME_DE_FICHIERS ÉCHANGE : partitions (amorçage BIOS, UEFI, échange, et la racine en dernier, qui pourra
# s'agrandir) et copie du système ouvert. TAILLE et ÉCHANGE en Mio ; TAILLE vide : le contenu et sa marge. FICHIER vide : dans la session.
ntl_disk_open() {
    local name=$1 file=${2:-$NTL_SESSION/disks/$1/disk.raw} size=$3 type=$4 swap=${5:-0} esp=512 disk=$NTL_SESSION/disks/$1
    local content start sectors lines=() starts=() lengths=() root_uuid swap_uuid='' esp_id device options kept=''
    mkdir -p -- "$disk/root" "$(dirname -- "$file")"
    content=$(du -sm --exclude="$NTL_ROOT/proc" --exclude="$NTL_ROOT/sys" --exclude="$NTL_ROOT/dev" --exclude="$NTL_ROOT/run" --exclude="$NTL_ROOT/tmp" \
        --exclude="$NTL_ROOT/var/cache/apt" --exclude="$NTL_ROOT/var/lib/apt/lists" -- "$NTL_ROOT" 2>/dev/null | cut -f1)
    if [ -z "$size" ]; then size=$((content * 14 / 10 + 4096 + esp + swap)); fi
    if [ "$size" -lt $((content + esp + swap + 512)) ]; then
        printf 'Disque trop petit : %s Mio pour %s Mio de système.\n' "$size" "$content" >&2
        return 1
    fi

    lines=('label: gpt' 'size=1MiB, type=21686148-6449-6E6F-744E-656564454649, name=bios' "size=${esp}MiB, type=U, name=esp")
    if [ "$swap" -gt 0 ]; then lines+=("size=${swap}MiB, type=S, name=swap"); fi
    case $(uname -m) in aarch64) options=B921B045-1DF0-41C3-AF44-4C6F280D3FAE ;; *) options=4F68BCE3-E8CD-4DB1-96E7-FBCAF984B709 ;; esac
    lines+=("type=$options, name=root")
    rm -f -- "$file"
    truncate -s "${size}M" -- "$file"
    printf '%s\n' "${lines[@]}" | sfdisk --quiet --no-reread --no-tell-kernel -- "$file"
    while read -r start sectors; do starts+=("$start") lengths+=("$sectors"); done < <(sfdisk --json -- "$file" | jq -r '.partitiontable.partitions[] | "\(.start) \(.size)"')

    root_uuid=$(</proc/sys/kernel/random/uuid)
    esp_id=$(od -An -N4 -tx4 /dev/urandom | tr -d ' ' | tr a-f A-F)
    # Avec --offset, mkfs.fat choisirait la grappe d'après le fichier entier ; trop peu de grappes, et l'UEFI lirait du FAT16.
    mkfs.fat -F 32 -s 8 -n ESP -i "$esp_id" -h "${starts[1]}" --offset "${starts[1]}" -- "$file" $((esp * 1024)) >/dev/null
    if [ "$swap" -gt 0 ]; then
        swap_uuid=$(</proc/sys/kernel/random/uuid)
        ntl_loop "$file" $((starts[2] * 512)) $((lengths[2] * 512))
        mkswap -q -U "$swap_uuid" -L swap -- "$NTL_LOOP"
        losetup -d "$NTL_LOOP"
    fi
    start=${starts[-1]} sectors=${lengths[-1]}
    ntl_loop "$file" $((start * 512)) $((sectors * 512))
    device=$NTL_LOOP
    printf '%s=%q\n' file "$file" device "$device" root_uuid "$root_uuid" type "$type" esp_start "${starts[1]}" bios_start "${starts[0]}" bios_sectors "${lengths[0]}" >"$disk/state"
    case $type in
        # Options que ne lisent ni les GRUB, ni les noyaux plus anciens.
        ext4) mke2fs -q -F -t ext4 -U "$root_uuid" -L root -O '^orphan_file,^metadata_csum_seed' -E lazy_itable_init=1,lazy_journal_init=1 "$device" ;;
        xfs)
            options=/usr/share/xfsprogs/mkfs/lts_5.15.conf
            lines=()
            if [ -f "$options" ]; then lines=(-c "options=$options"); fi
            mkfs.xfs -q -f "${lines[@]}" -m "uuid=$root_uuid" -L root "$device"
            ;;
        btrfs) mkfs.btrfs -q -f -U "$root_uuid" -L root "$device" ;;
        *) printf 'Système de fichiers inconnu : %s\n' "$type" >&2; return 1 ;;
    esac
    mount -o noatime -- "$device" "$disk/root"

    printf 'Copie de %s Mio\n' "$content"
    cp -ax -- "$NTL_ROOT/." "$disk/root/"
    ntl_forget "$disk/root"
    mkdir -p -- "$disk/root"/{dev,proc,sys,run,boot/efi}
    mkdir -p -- "$disk/root"/{tmp,var/tmp}
    chmod 1777 -- "$disk/root"/{tmp,var/tmp}
    if [ -d "$disk/root/etc/apt" ]; then mkdir -p -- "$disk/root/var/lib/apt/lists/partial" "$disk/root/var/cache/apt/archives/partial"; fi

    if [ -f "$disk/root/etc/fstab" ]; then
        kept=$(awk '!/^[ \t]*(#|$)/ && $2 != "/" && $2 != "/boot" && $2 != "/boot/efi" && $3 != "swap"' "$disk/root/etc/fstab")
    fi
    {
        # La racine prend toute sa partition au démarrage, quel que soit ce qui l'a agrandie.
        printf 'UUID=%s / %s defaults,x-systemd.growfs 0 %s\n' "$root_uuid" "$type" "$([ "$type" = ext4 ] && echo 1 || echo 0)"
        # Une partition UEFI lente ou absente n'arrête pas le système.
        printf 'UUID=%s-%s /boot/efi vfat umask=0077,nofail 0 1\n' "${esp_id:0:4}" "${esp_id:4:4}"
        if [ -n "$swap_uuid" ]; then printf 'UUID=%s none swap sw 0 0\n' "$swap_uuid"; fi
        if [ -n "$kept" ]; then printf '%s\n' "$kept"; fi
    } >"$disk/root/etc/fstab"
    ntl_disk_enter "$name"
}

# ntl_disk_enter NOM : ouvre la racine du disque comme celle d'une image, avec son seul périphérique.
ntl_disk_enter() {
    local disk file device root_uuid node NTL_ROOT=$NTL_SESSION/disks/$1/root man=''
    ntl_disk_state "$1"
    if [ -e "$NTL_SESSION/man-db" ]; then man=1; fi
    ntl_enter_root
    # ntl_leave_root remet l'index des pages de manuel, que la racine ouverte n'a plus.
    if [ -n "$man" ]; then : >"$NTL_SESSION/man-db"; : >"$disk/man-db"; fi
    node=${device##*/}
    mknod -m 600 "$NTL_ROOT/dev/$node" b "$((0x$(stat -c %t -- "$device")))" "$((0x$(stat -c %T -- "$device")))"
    mkdir -p -- "$NTL_ROOT/dev/disk/by-uuid"
    ln -s "../../$node" "$NTL_ROOT/dev/disk/by-uuid/$root_uuid"
}

ntl_disk_leave() {
    local NTL_ROOT=$NTL_SESSION/disks/$1/root
    ntl_leave_root
    if [ -e "$NTL_SESSION/disks/$1/man-db" ]; then : >"$NTL_SESSION/man-db"; fi
}

# ntl_disk_do NOM : exécute dans la racine du disque les instructions de l'entrée standard, avec les fonctions communes.
ntl_disk_do() {
    local code=0 NTL_ROOT=$NTL_SESSION/disks/$1/root
    # shellcheck disable=SC2016
    { printf '#!/bin/bash\nset -euo pipefail\n. "$NTL_DIR/common.sh"\n'; cat; } >"$NTL_SHARE/disk.sh"
    ntl_lend_files
    ntl_run_step root disk </dev/null || code=$?
    ntl_take_back
    rm -f -- "$NTL_SHARE/disk.sh"
    return "$code"
}

# ntl_disk_install NOM : exécute les étapes de fin d'installation déposées dans /run/ntlike-install du disque. Comme avec un installeur, un échec
# n'arrête rien.
ntl_disk_install() {
    local root=$NTL_SESSION/disks/$1/root
    ntl_disk_do "$1" <<'STEPS' || ntl_warn "Étapes de fin d'installation en échec : $(sed -nE 's/^ {4}échec \(code [0-9]+\) : //p' "$root/var/log/ntlike/ntlike.log" 2>/dev/null | sed -n 1,3p | paste -sd ' ')"
NTL_MOMENT=install bash /run/ntlike-install/run.sh
STEPS
    rm -rf -- "$root/run/ntlike-install"
}

# ntl_disk_close NOM : menu, chargeurs, puis fermeture. Le fichier du disque reste.
ntl_disk_close() {
    local disk file device root_uuid type bios_start bios_sectors esp_start module made=$NTL_SESSION/tmp/ntlike-disk
    ntl_disk_state "$1"
    module=${type/ext4/ext2}
    ntl_disk_do "$1" <<<"ntl_disk_boot $root_uuid $module"
    if [ -f "$made/core.img" ]; then ntl_disk_bios "$file" "$made/boot.img" "$made/core.img" "$bios_start" "$bios_sectors"; fi
    if [ -n "$(find "$made/efi" -type f -print -quit)" ]; then mcopy -s -m -i "$file@"'@'"$((esp_start * 512))" "$made/efi"/* ::/; fi
    rm -rf -- "$made"
    ntl_disk_leave "$1"
    # Le journal que ntl_enter_root et les paquets ont touché, sans celui des étapes de NTLike.
    rm -rf -- "$disk/root/var/lib/apt/lists"/* "$disk/root/var/cache/apt/archives"/*.deb
    umount -- "$disk/root"
    losetup -d "$device"
}

# ntl_disk_bios DISQUE BOOT.IMG CORE.IMG SECTEUR PLACE : écrit GRUB pour le BIOS : secteur d'amorçage (sans toucher à la table), et core.img d'un seul
# tenant à partir de SECTEUR. Adresses : 0x5C du premier, 0x1F4 du second.
ntl_disk_bios() {
    local disk=$1 start=$4 room=$5 sectors work=$NTL_SESSION/tmp/ntlike-bios
    sectors=$((($(stat -c %s -- "$3") + 511) / 512))
    if [ "$sectors" -gt "$room" ]; then printf 'GRUB est trop grand : %s secteurs pour %s.\n' "$sectors" "$room" >&2; return 1; fi
    mkdir -p -- "$work"
    head -c 512 -- "$2" >"$work/boot"
    cp -- "$3" "$work/core"
    dd if="$disk" of="$work/boot" bs=1 skip=440 seek=440 count=70 conv=notrunc status=none
    ntl_disk_number "$start" 8 | dd of="$work/boot" bs=1 seek=$((0x5C)) conv=notrunc status=none
    printf '\x90\x90' | dd of="$work/boot" bs=1 seek=$((0x66)) conv=notrunc status=none
    ntl_disk_number $((start + 1)) 8 | dd of="$work/core" bs=1 seek=$((0x1F4)) conv=notrunc status=none
    ntl_disk_number $((sectors - 1)) 2 | dd of="$work/core" bs=1 seek=$((0x1FC)) conv=notrunc status=none
    dd if="$work/core" of="$disk" bs=512 seek="$start" conv=notrunc status=none
    dd if="$work/boot" of="$disk" bs=512 count=1 conv=notrunc status=none
    rm -rf -- "$work"
}

# ntl_disk_number VALEUR OCTETS : nombre binaire, petit boutiste.
ntl_disk_number() {
    local value=$1 index
    # shellcheck disable=SC2059
    for ((index = 0; index < $2; index++)); do printf "\\x$(printf %02x $((value >> (8 * index) & 255)))"; done
}
