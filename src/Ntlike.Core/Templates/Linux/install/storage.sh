# Disques préparés par NTLike pour un installeur qui les attend montés (Arch). Les disques sont $NTL_DISKS, dans l'ordre du preset.

NTL_EFI=''
if [ -d /sys/firmware/efi ]; then NTL_EFI=1; fi
NTL_MOUNTS='' NTL_LUKS='' NTL_SWAPS='' NTL_PVS='' NTL_NUMBER=0

ntl_storage_fail() { echo "NTLike : $*" >&2; exit 1; }
# shellcheck disable=SC2086
ntl_storage_disk() { set -- "$1" $NTL_DISKS; shift "$1"; echo "${1:-}"; }

# ntl_storage_clear : disques vides, table GPT.
ntl_storage_clear() {
    local disk prefix part
    # Un ancien groupe LVM ou un RAID garderait le disque occupé. Vidé d'abord : un RAID refait à la même place montrerait encore son groupe LVM.
    vgchange -an >/dev/null 2>&1
    # shellcheck disable=SC2086
    lsblk -nrp -o NAME,TYPE $NTL_DISKS | awk '$2 ~ /^raid/ { print $1 }' | sort -u | while read -r disk; do wipefs -af "$disk" >/dev/null 2>&1; done
    mdadm --stop --scan >/dev/null 2>&1
    for disk in $NTL_DISKS; do
        # sda1 appartient à sda, mais sdaa est un autre disque. Même distinction pour nvme0n1p1 et nvme0n10.
        case $disk in *[0-9]) prefix=${disk}p ;; *) prefix=$disk ;; esac
        for part in "$prefix"[0-9]*; do
            case ${part#"$prefix"} in *[!0-9]*) continue ;; esac
            wipefs -af "$part" >/dev/null 2>&1
        done
        wipefs -af "$disk" >/dev/null || ntl_storage_fail "Disque $disk occupé."
        sgdisk --zap-all "$disk" >/dev/null 2>&1
        sgdisk -o "$disk" >/dev/null || ntl_storage_fail "Table de partitions refusée par $disk."
    done
    udevadm settle
}

# ntl_storage_new DISQUE MO TYPE NOM : nouvelle partition ; MO vide : tout le reste, « /N » : sa N-ième partie. Son chemin est dans $NTL_PART.
ntl_storage_new() {
    local number size=0 free
    number=$(sgdisk -p "$1" | awk '$1 ~ /^[0-9]+$/ { n = $1 } END { print n + 1 }')
    case $2 in
        '') ;;
        /*) free=$(($(sgdisk -E "$1") - $(sgdisk -F "$1"))); size=+$((free * $(blockdev --getss "$1") / 1048576 / ${2#/}))M ;;
        *) size=+$2M ;;
    esac
    sgdisk -n "$number:0:$size" -t "$number:$3" -c "$number:$4" "$1" >/dev/null || ntl_storage_fail "Partition « $4 » refusée par $1 : place insuffisante."
    partprobe "$1" 2>/dev/null || partx -u "$1" 2>/dev/null
    udevadm settle
    NTL_PART=$(ntl_disk_part "$1" "$number")
    wipefs -af "$NTL_PART" >/dev/null
}

# ntl_storage_find DISQUE DÉSIGNATION : partition existante, par son numéro, son chemin, son UUID ou son étiquette.
ntl_storage_find() {
    case $2 in
        /dev/*) NTL_PART=$2 ;;
        *[!0-9]*) NTL_PART=$(blkid -U "$2" || blkid -L "$2" || blkid -t "PARTLABEL=$2" -o device | sed -n 1p) ;;
        *) NTL_PART=$(ntl_disk_part "$1" "$2") ;;
    esac
    [ -b "$NTL_PART" ] || ntl_storage_fail "Partition « $2 » introuvable."
}

# ntl_storage_lock NOM : chiffre $NTL_PART avec la phrase de passe de $NTL_PASSPHRASE.
ntl_storage_lock() {
    printf '%s' "$NTL_PASSPHRASE" | cryptsetup luksFormat --batch-mode --type luks2 --key-file - "$NTL_PART" || ntl_storage_fail "Chiffrement refusé par $NTL_PART."
    printf '%s' "$NTL_PASSPHRASE" | cryptsetup open --key-file - "$NTL_PART" "luks-$1" || ntl_storage_fail "Ouverture refusée par $NTL_PART."
    NTL_LUKS="$NTL_LUKS rd.luks.name=$(cryptsetup luksUUID "$NTL_PART")=luks-$1"
    NTL_PART=/dev/mapper/luks-$1
}

# ntl_storage_format SYSTÈME ÉTIQUETTE : formate $NTL_PART.
ntl_storage_format() {
    local label=$2
    case $1 in
        vfat) mkfs.fat -F 32 ${label:+-n "${label:0:11}"} "$NTL_PART" ;;
        ext2 | ext3 | ext4) "mkfs.$1" -q -F ${label:+-L "$label"} "$NTL_PART" ;;
        f2fs) mkfs.f2fs -f ${label:+-l "$label"} "$NTL_PART" ;;
        xfs) mkfs.xfs -f ${label:+-L "${label:0:12}"} "$NTL_PART" ;;
        jfs) mkfs.jfs -q ${label:+-L "$label"} "$NTL_PART" ;;
        swap) mkswap ${label:+-L "$label"} "$NTL_PART" ;;
        *) "mkfs.$1" -f ${label:+-L "$label"} "$NTL_PART" ;;
    esac >/dev/null || ntl_storage_fail "Formatage de $NTL_PART en $1 impossible."
    udevadm settle
}

# ntl_storage_use MONTAGE SYSTÈME OPTIONS : retient où monter $NTL_PART.
ntl_storage_use() {
    if [ "$2" = swap ]; then NTL_SWAPS="$NTL_SWAPS $NTL_PART"; else NTL_MOUNTS+="$1 $NTL_PART $2 ${3:-defaults}"$'\n'; fi
}

# ntl_storage_volume GENRE MONTAGE MO SYSTÈME RAID CHIFFRÉ NUMÉRO DÉSIGNATION GARDÉE ÉTIQUETTE OPTIONS NOM [TYPE] : une partition ; NUMÉRO : celui du disque.
# GENRE : bios, efi, boot, swap, data ou pv. RAID : niveau, ou vide.
ntl_storage_volume() {
    local kind=$1 mount=$2 size=$3 system=$4 raid=$5 locked=$6 disk device=$8 kept=$9 label=${10} options=${11} name=${12} type members='' level format=1.2
    disk=$(ntl_storage_disk "$7")
    NTL_PART=''
    case $kind in efi) [ -n "$NTL_EFI" ] || return 0 ;; bios) [ -z "$NTL_EFI" ] || return 0 ;; esac
    if [ -n "$NTL_KEEPS" ]; then
        # La partition EFI et celle de GRUB qu'a déjà le disque servent encore.
        if [ "$kind" = efi ] && [ -z "$device" ]; then device=$(ntl_disk_type "$disk" c12a7328-f81f-11d2-ba4b-00a0c93ec93b) kept=${device:+1}; fi
        if [ "$kind" = bios ] && { [ -n "$(ntl_disk_type "$disk" 21686148-6449-6e6f-744e-656564454649)" ] || [ "$(lsblk -dn -o PTTYPE "$disk")" = dos ]; }; then return 0; fi
    fi
    case $kind in bios) type=ef02 ;; efi) type=ef00 ;; swap) type=8200 ;; pv) type=8e00 ;; *) type=8300 ;; esac
    if [ -n "$device" ]; then ntl_storage_find "$disk" "$device"
    elif [ "$kind" = bios ] && [ -n "$raid" ]; then for disk in $NTL_DISKS; do ntl_storage_new "$disk" 1 ef02 bios; done; return 0
    elif [ -n "$raid" ]; then
        # Certains micrologiciels ne lisent une partition EFI que si elle en a le type.
        if [ "$kind" != efi ]; then type=fd00; fi
        for disk in $NTL_DISKS; do ntl_storage_new "$disk" "$size" "$type" "$name"; members="$members $NTL_PART"; done
        level=$raid
        # Le micrologiciel et GRUB lisent un miroir comme une partition ordinaire : ses données sont à la fin.
        case $kind in efi | boot) level=1 format=1.0 ;; esac
        read -ra members <<<"$members"
        mdadm --create "/dev/md/$name" --run --homehost=any --level="$level" --metadata="$format" --raid-devices="${#members[@]}" "${members[@]}" 2>/dev/null ||
            ntl_storage_fail "RAID « $name » refusé."
        udevadm settle
        NTL_PART=$(readlink -f "/dev/md/$name")
    else ntl_storage_new "$disk" "$size" "$type" "$name"; fi
    if [ "$kind" = bios ]; then return 0; fi
    if [ -n "$locked" ] && [ -z "$kept" ]; then
        NTL_NUMBER=$((NTL_NUMBER + 1))
        ntl_storage_lock "$name-$NTL_NUMBER"
    fi
    if [ "$kind" = pv ]; then pvcreate -ff -y "$NTL_PART" >/dev/null || ntl_storage_fail "LVM refusé par $NTL_PART."; NTL_PVS="$NTL_PVS $NTL_PART"; return 0; fi
    if [ -z "$kept" ]; then ntl_storage_format "$system" "$label"; elif [ "$system" != swap ]; then system=auto; fi
    ntl_storage_use "$mount" "$system" "$options"
}

# ntl_storage_group NOM : groupe LVM sur les partitions « pv » ; un autre disque peut déjà porter ce nom.
ntl_storage_group() {
    local number=1
    NTL_GROUP=$1
    while vgs "$NTL_GROUP" >/dev/null 2>&1; do number=$((number + 1)); NTL_GROUP=$1-$number; done
    # shellcheck disable=SC2086
    vgcreate "$NTL_GROUP" $NTL_PVS >/dev/null || ntl_storage_fail "Groupe LVM « $1 » refusé."
}

# ntl_storage_logical MONTAGE MO SYSTÈME ÉTIQUETTE OPTIONS NOM : volume du groupe ; MO vide : tout le reste, « /N » : sa N-ième partie.
ntl_storage_logical() {
    local size=(-l '100%FREE')
    case $2 in '') ;; /*) size=(-l "$((100 / ${2#/}))%FREE") ;; *) size=(-L "$2M") ;; esac
    lvcreate -y -W y -n "$6" "${size[@]}" "$NTL_GROUP" >/dev/null || ntl_storage_fail "Volume « $6 » refusé : place insuffisante."
    udevadm settle
    NTL_PART=/dev/$NTL_GROUP/$6
    ntl_storage_format "$3" "$4"
    ntl_storage_use "$1" "$3" "$5"
}

# ntl_storage_mount RACINE : monte tout, la racine d'abord. La racine en btrfs va dans un sous-volume, comme celle d'archinstall.
ntl_storage_mount() {
    local mount device system options
    while read -r mount device system options; do
        [ -n "$mount" ] || continue
        mkdir -p "$1${mount%/}"
        if [ "$system" = btrfs ] && [ "$mount" = / ]; then
            if ! mount "$device" "$1" || ! btrfs subvolume create "$1/@" >/dev/null || ! umount "$1"; then ntl_storage_fail "Sous-volume de $device refusé."; fi
            options=${options/defaults/}
            options=subvol=@${options:+,$options}
        fi
        mount -o "$options" "$device" "$1${mount%/}" || ntl_storage_fail "Montage de $device refusé."
    done < <(printf '%s' "$NTL_MOUNTS" | awk '{ print gsub("/", "/", $1) + ($1 != "/"), $0 }' | sort -n -s -k 1,1 | cut -d ' ' -f 2-)
    for device in $NTL_SWAPS; do swapon "$device"; done
}
