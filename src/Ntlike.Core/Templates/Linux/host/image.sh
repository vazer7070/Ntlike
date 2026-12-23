# Image d'un disque, ouverte dans une copie brute : ni partitions vues par le noyau, ni nbd. LVM est lu par décalage ; LUKS demande dm-crypt au
# système qui construit.
#
# $NTL_SESSION/disks/image/devices : « PÉRIPHÉRIQUE|TYPE|UUID|ÉTIQUETTE|PARTUUID|NOM|PARENT » de chaque partition et volume, le parent d'abord.
# $NTL_SESSION/disks/image/mounts  : ceux qui sont montés, la racine d'abord (ntl_disk_nodes).

# ntl_image_open IMAGE [TAILLE] [PHRASE] : copie, trouve la racine et l'ouvre dans $NTL_ROOT, avec ses autres partitions. TAILLE en Mio : le disque et
# sa dernière partition s'agrandissent, jamais moins que l'original.
ntl_image_open() {
    local disk=$NTL_SESSION/disks/image file=$NTL_SESSION/disks/image/disk.raw size=${2:-} secret=${3:-} percent before number start sectors id device type uuid root='' sub='' name=''
    mkdir -p -- "$disk"
    : >"$disk/devices"
    : >"$disk/mounts"
    qemu-img convert -p -O raw -- "$1" "$file" | tr '\r' '\n' | sed -unE 's/^ *\(([0-9]+)\.[0-9]+\/100%\).*/\1/p' | uniq | while IFS= read -r percent; do ntl_progress "$percent"; done
    before=$(($(stat -c %s -- "$file") / 1048576))
    if [ -n "$size" ] && [ "$size" -lt "$before" ]; then ntl_warn "Le disque garde sa taille : $before Mio."; fi
    if [ -n "$size" ] && [ "$size" -gt "$before" ]; then ntl_image_enlarge "$file" "$size"; else size=''; fi

    if sfdisk --json -- "$file" >"$disk/table" 2>/dev/null; then
        while read -r number start sectors id; do
            ntl_loop "$file" $((start * 512)) $((sectors * 512))
            ntl_image_device "$NTL_LOOP" "partition $number" "$id" "$secret"
        done < <(jq -r '.partitiontable.partitions[] | "\(.node | capture("(?<n>[0-9]+)$").n) \(.start) \(.size) \(.uuid // "")"' "$disk/table")
    else
        ntl_loop "$file" 0 "$(stat -c %s -- "$file")"
        ntl_image_device "$NTL_LOOP" disque '' "$secret"
    fi

    # La racine est le premier système de fichiers qui a un os-release, dans un sous-volume pour btrfs.
    while IFS='|' read -r device type uuid _ _ name _; do
        case $type in ext[234] | xfs | btrfs) ;; *) continue ;; esac
        mount -t "$type" -- "$device" "$NTL_ROOT" || continue
        for sub in '' @ root; do
            if [ -d "$NTL_ROOT/$sub/etc" ] && { [ -e "$NTL_ROOT/$sub/usr/lib/os-release" ] || [ -f "$NTL_ROOT/$sub/etc/os-release" ]; }; then root=$device; break; fi
        done
        umount -- "$NTL_ROOT"
        if [ -n "$root" ]; then break; fi
    done <"$disk/devices"
    if [ -z "$root" ]; then
        if ! grep -q '|crypto_LUKS|' "$disk/devices"; then ntl_fail 'Aucun système Linux trouvé dans ce disque.'; fi
        if [ -z "$secret" ]; then ntl_fail 'Disque chiffré : donnez sa phrase de passe.'; fi
        ntl_fail 'Partition chiffrée non ouverte : phrase refusée, ou dm-crypt absent du système qui construit.'
    fi
    if [ -n "$size" ]; then
        ntl_image_extend "$root" "$type"
        root=$(awk -F '|' -v name="$name" '$6 == name { print $1; exit }' "$disk/devices")
    fi
    mount -t "$type" -o "noatime${sub:+,subvol=$sub}" -- "$root" "$NTL_ROOT"
    printf '%s|/|%s|%s|\n' "$root" "$uuid" "$type" >>"$disk/mounts"
    if [ -n "$size" ]; then case $type in xfs) xfs_growfs "$NTL_ROOT" >/dev/null ;; btrfs) btrfs -q filesystem resize max "$NTL_ROOT" ;; esac; fi
    # shellcheck disable=SC1091
    printf 'Système : %s, %s, %s\n' "$(. "$NTL_ROOT/etc/os-release" 2>/dev/null; printf '%s' "${PRETTY_NAME:-inconnu}")" "$name" "$type"
    ntl_image_mounts
    ntl_enter_root
    ntl_disk_nodes "$disk/mounts" "$NTL_ROOT"
    # Une connexion liée à la carte réseau d'une machine n'en sert aucune autre ; celles du preset viennent ensuite.
    if [ -d "$NTL_ROOT/etc/NetworkManager/system-connections" ]; then
        find "$NTL_ROOT/etc/NetworkManager/system-connections" -type f -exec sed -i -E '/^(mac-address|interface-name)=/d' {} +
    fi
}

# ntl_image_enlarge FICHIER MIO : agrandit le fichier et sa dernière partition.
ntl_image_enlarge() {
    local number
    truncate -s "$2M" -- "$1"
    number=$(sfdisk --json -- "$1" 2>/dev/null | jq -r '.partitiontable.partitions | max_by(.start).node | capture("(?<n>[0-9]+)$").n' || true)
    if [ -z "$number" ]; then return 0; fi
    # La seconde table GPT va à la fin du disque agrandi.
    sfdisk --quiet --no-reread --no-tell-kernel --relocate gpt-bak-std -- "$1" 2>/dev/null || true
    printf ', +\n' | sfdisk --quiet --no-reread --no-tell-kernel -N "$number" -- "$1"
}

# ntl_image_extend PÉRIPHÉRIQUE TYPE : la racine prend la place ajoutée, à travers LVM ; xfs et btrfs s'étirent une fois montés.
ntl_image_extend() {
    local device=$1 log=$NTL_SESSION/tmp/resize disk=$NTL_SESSION/disks/image name parent vg lv kind start size
    IFS='|' read -r _ _ _ _ _ name parent < <(grep "^$device|" "$disk/devices")
    if [[ $name == /dev/mapper/* ]]; then
        while IFS='|' read -r vg lv kind start size; do if [ "/dev/mapper/${vg//-/--}-${lv//-/--}" = "$name" ]; then break; fi; done < <(ntl_disk_linear "$parent")
        losetup -d "$device"
        ntl_disk_lvm "$parent" pvresize -q "$parent" >/dev/null
        ntl_disk_lvm "$parent" lvextend -q -l +100%FREE "$vg/$lv" >/dev/null || true
        IFS='|' read -r _ _ kind start size < <(ntl_disk_linear "$parent" | grep "^$vg|$lv|")
        if [ "$kind" != linear ]; then
            # Un autre volume le suit : la place ne serait pas d'un seul tenant.
            ntl_warn "Le volume $vg/$lv garde sa taille : un autre volume le suit."
            ntl_disk_lvm "$parent" vgck --updatemetadata "$vg" >/dev/null || true
        fi
        ntl_loop "$parent" "$start" "$size"
        sed -i "s#^$device|#$NTL_LOOP|#" "$disk/devices"
        device=$NTL_LOOP
    fi
    case $2 in ext[234]) ;; *) return 0 ;; esac
    e2fsck -fp "$device" >"$log" 2>&1 || [ $? -lt 4 ] || { cat -- "$log" >&2; return 1; }
    resize2fs "$device" >"$log" 2>&1 || { cat -- "$log" >&2; return 1; }
}

# ntl_image_device PÉRIPHÉRIQUE NOM PARTUUID PHRASE [PARENT] : note ce qu'il contient ; ouvre LUKS et LVM.
ntl_image_device() {
    local device=$1 name=$2 secret=$4 type uuid label vg lv kind start size disk=$NTL_SESSION/disks/image
    type=$(blkid -p -o value -s TYPE -- "$device" 2>/dev/null || true)
    uuid=$(blkid -p -o value -s UUID -- "$device" 2>/dev/null || true)
    label=$(blkid -p -o value -s LABEL -- "$device" 2>/dev/null || true)
    printf '%s|%s|%s|%s|%s|%s|%s\n' "$device" "$type" "$uuid" "${label//|/ }" "$3" "$name" "${5:-}" >>"$disk/devices"
    case $type in
        crypto_LUKS)
            if [ -z "$secret" ]; then return 0; fi
            lv=ntlike-$$-${device##*/}
            if printf '%s' "$secret" | cryptsetup open --allow-discards --key-file - "$device" "$lv"; then ntl_image_device "/dev/mapper/$lv" "$name, LUKS" '' '' "$device"; fi
            ;;
        LVM2_member)
            while IFS='|' read -r vg lv kind start size; do
                if [ "$kind" != linear ]; then ntl_warn "Volume LVM non lu : $vg/$lv, $kind"; continue; fi
                ntl_loop "$device" "$start" "$size"
                ntl_image_device "$NTL_LOOP" "/dev/mapper/${vg//-/--}-${lv//-/--}" '' '' "$device"
            done < <(ntl_disk_linear "$device")
            ;;
    esac
}

# ntl_image_find NOM : périphérique que désigne la première colonne de fstab.
ntl_image_find() {
    local wanted=${1//\"/} short
    short=${wanted#/dev/}
    awk -F '|' -v wanted="$wanted" -v mapper="/dev/mapper/$(sed 's/-/--/g; s/\//-/' <<<"$short")" '
        BEGIN { split(wanted, part, "="); kind = part[1]; value = tolower(part[2]) }
        (kind == "UUID" && tolower($3) == value) || (kind == "PARTUUID" && tolower($5) == value) || (kind == "LABEL" && tolower($4) == value) || $6 == wanted || $6 == mapper { print $1; exit }' \
        "$NTL_SESSION/disks/image/devices"
}

# Autres partitions de fstab. La partition UEFI, que beaucoup de noyaux de construction ne montent pas, est copiée en mémoire.
ntl_image_mounts() {
    local spec mount type options device disk=$NTL_SESSION/disks/image real uuid
    [ -f "$NTL_ROOT/etc/fstab" ] || return 0
    while read -r spec mount type options _; do
        case $mount:$type in /:* | [!/]*:* | *:swap | *:tmpfs | *:nfs* | *:cifs) continue ;; esac
        device=$(ntl_image_find "$spec")
        if [ -z "$device" ]; then ntl_warn "Partition de $mount introuvable : $spec"; continue; fi
        if [ -L "$NTL_ROOT$mount" ] || [ ! -d "$NTL_ROOT$mount" ]; then ntl_warn "Partition de $mount non montée"; continue; fi
        IFS='|' read -r _ real uuid _ < <(grep "^$device|" "$disk/devices")
        if [ "$real" = vfat ]; then
            mount -t tmpfs -o mode=0755 tmpfs "$NTL_ROOT$mount"
            MTOOLS_SKIP_CHECK=1 mcopy -s -m -n -i "$device" '::*' "$NTL_ROOT$mount/" 2>/dev/null || true
            printf '%s|%s\n' "$device" "$mount" >"$disk/esp"
            ntl_image_sums "$NTL_ROOT$mount" >"$disk/esp.before"
            continue
        fi
        # Du reste, seules ces options changent ce qui est vu.
        options=$(tr , '\n' <<<"$options" | grep -E '^(subvol|subvolid)=' | paste -sd , || true)
        mount -t "$real" -o "noatime${options:+,$options}" -- "$device" "$NTL_ROOT$mount" || { ntl_warn "Partition de $mount illisible"; continue; }
        printf '%s|%s|%s|%s|\n' "$device" "$mount" "$uuid" "$real" >>"$disk/mounts"
        printf '%s\n' "$mount" >>"$NTL_SESSION/root-mounts"
    done < <(grep -vE '^[[:space:]]*(#|$)' "$NTL_ROOT/etc/fstab" | LC_ALL=C sort -k 2,2)
}

# mtools annonce qu'un périphérique de boucle n'a pas de géométrie : rien à en faire.
ntl_image_esp() { MTOOLS_SKIP_CHECK=1 "$@" 2> >(sed '/^Could not get geometry of device/d' >&2); }

ntl_image_sums() { (cd -- "$1" && find . -type f -exec sha256sum {} + | LC_ALL=C sort -k 2); }

# ntl_image_close [keep] : rend le système propre à être copié, puis referme tout. Reste $NTL_SESSION/disks/image/disk.raw.
ntl_image_close() {
    local disk=$NTL_SESSION/disks/image device mount type uuid name file esp
    if [ "${1:-}" = keep ]; then ntl_disk_do image <<<ntl_ssh_keys; else ntl_disk_do image <<<ntl_disk_identity; fi
    # GRUB, qui n'a pas vu LVM ici, aurait nommé la racine par son UUID.
    IFS='|' read -r device _ uuid _ <"$disk/mounts"
    name=$(awk -F '|' -v device="$device" '$1 == device { print $6 }' "$disk/devices")
    if [[ $name == /dev/mapper/* ]]; then
        for file in "$NTL_ROOT"/boot/grub/grub.cfg "$NTL_ROOT"/boot/grub2/grub.cfg; do if [ -f "$file" ]; then sed -i "s#root=UUID=$uuid#root=$name#g" "$file"; fi; done
    fi
    if [ -f "$disk/esp" ]; then
        IFS='|' read -r device mount <"$disk/esp"
        esp=$NTL_ROOT$mount
        ntl_image_sums "$esp" >"$disk/esp.after"
        if ! cmp -s -- "$disk/esp.before" "$disk/esp.after"; then
            while IFS= read -r file; do ntl_image_esp mdel -i "$device" "::$file" || true; done < <(comm -23 <(cut -c 68- "$disk/esp.before") <(cut -c 68- "$disk/esp.after"))
            ntl_image_esp mcopy -s -m -o -i "$device" "$esp"/* ::/
        fi
    fi
    while IFS='|' read -r _ mount _; do fstrim -- "$NTL_ROOT$mount" 2>/dev/null || true; done <"$disk/mounts"
    ntl_leave_root
    umount -- "$NTL_ROOT"
    while IFS='|' read -r device type _; do
        case $type in ext[234]) e2fsck -p "$device" >/dev/null 2>&1 || [ $? -lt 4 ] || ntl_fail "Système de fichiers abîmé : $device" ;; esac
        case $device in /dev/mapper/*) cryptsetup close "$device" ;; *) losetup -d "$device" ;; esac
    done < <(tac "$disk/devices")
    rm -f -- "$NTL_SESSION/root-mounts"
}
