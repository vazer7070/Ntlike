# RAID : le poste démarre avec n'importe lequel de ses disques.

# ntl_raid_disks : disques des RAID qui supportent une perte.
ntl_raid_disks() {
    local array
    for array in $(lsblk -nrpo NAME,TYPE | awk '$2 ~ /^raid(1|4|5|6|10)$/ && !seen[$1]++ { print $1 }'); do
        lsblk -nrpso NAME,TYPE "$array"
    done | awk '$2 == "disk" && !seen[$1]++ { print $1 }'
}

# ntl_raid_parts TYPE DISQUE… : partitions de ce type GPT.
ntl_raid_parts() {
    local type=$1
    shift
    lsblk -nrpo NAME,PARTTYPE "$@" | awk -v type="$type" 'tolower($2) == type { print $1 }'
}

# ntl_raid_same DE VERS : VERS devient la copie de DE, sans réécrire ce qui n'a pas changé. Un dossier que DE n'a pas du tout est à un autre système.
ntl_raid_same() {
    local name top
    (cd "$2" && find . -mindepth 1 -depth) | while IFS= read -r name; do
        case $name in ./EFI/*/*) top=${name#./EFI/} top=./EFI/${top%%/*} ;; ./EFI/*) continue ;; ./*/*) top=${name#./} top=./${top%%/*} ;; *) continue ;; esac
        if [ -e "$1/$name" ] || [ ! -e "$1/$top" ]; then continue; fi
        if [ -d "$2/$name" ]; then rmdir -- "$2/$name"; else rm -f -- "$2/$name"; fi
    done
    (cd "$1" && find . -mindepth 1) | while IFS= read -r name; do
        if [ -d "$1/$name" ]; then mkdir -p -- "$2/$name"; continue; fi
        if [ "$(stat -c '%s %Y' -- "$1/$name")" = "$(stat -c '%s %Y' -- "$2/$name" 2>/dev/null)" ]; then continue; fi
        # Remplacé d'un coup : une coupure de courant laisse l'ancien fichier.
        cp --preserve=timestamps -- "$1/$name" "$2/$name.ntl" && mv -f -- "$2/$name.ntl" "$2/$name" || return 1
    done
}

# ntl_raid_fill SOURCE DOSSIER PARTITION : copie la partition EFI montée. Une partition vide reçoit aussi l'identifiant de SOURCE : fstab trouve
# alors celle qui reste.
ntl_raid_fill() {
    local work id type code=0
    work=$(mktemp -d)
    id=$(blkid -s UUID -o value "$1") || :
    type=$(blkid -p -s TYPE -o value "$3") || code=$?
    if [ "$type" = vfat ] && [ "$(blkid -s UUID -o value "$3")" != "$id" ] && mount -t vfat -o ro "$3" "$work"; then
        if [ -z "$(ls -A "$work")" ]; then code=2; fi
        umount "$work" || code=1
    fi
    # 2 : rien sur la partition, comme celle d'un disque remplacé.
    if [ "$code" = 2 ] && mkfs.fat -F 32 -i "${id/-/}" "$3" >/dev/null; then type=vfat; fi
    code=1
    if [ "$type" = vfat ] && mount -t vfat "$3" "$work"; then
        if ntl_raid_same "$2" "$work"; then code=0; fi
        umount "$work" || code=1
    fi
    rmdir "$work" || :
    [ "$code" = 0 ] || ntl_warn "Partition EFI incomplète : $3"
}

# ntl_raid_efi DOSSIER : la partition EFI montée là, copiée sur les autres disques du RAID. Celle d'un disque sorti du RAID ne remplace rien.
ntl_raid_efi() {
    local source disks part
    source=$(findmnt -nro SOURCE -t vfat "$1" | tail -n 1) || :
    [ -n "$source" ] || return 0
    disks=$(ntl_raid_disks)
    if ! grep -qxF -- "$(lsblk -dnrpo PKNAME "$source")" <<<"$disks"; then return 0; fi
    # shellcheck disable=SC2086
    for part in $(ntl_raid_parts "$NTL_EFI_TYPE" $disks); do
        if [ "$part" != "$source" ]; then ntl_raid_fill "$source" "$1" "$part"; fi
    done
}
NTL_EFI_TYPE=c12a7328-f81f-11d2-ba4b-00a0c93ec93b

# ntl_raid_keep DOSSIER : service qui refait la copie à chaque démarrage et à chaque arrêt, donc après chaque mise à jour du chargeur.
ntl_raid_keep() {
    local unit=${1#/}
    unit=${unit//\//-}.mount
    ntl_write /usr/local/lib/ntlike/efi-mirror 0755 "#!/bin/bash
# Écrit par NTLike : la même partition EFI sur chaque disque du RAID.
NTL_EFI_TYPE=$NTL_EFI_TYPE; ntl_warn() { echo \"\$*\" >&2; }
$(declare -f ntl_raid_disks ntl_raid_parts ntl_raid_same ntl_raid_fill ntl_raid_efi)
ntl_raid_efi $1
"
    # Lié au montage seul : sans la partition, rien ne l'attend.
    ntl_write /etc/systemd/system/ntlike-efi.service 0644 "[Unit]
Description=Partition EFI de chaque disque du RAID
After=$unit

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=/usr/local/lib/ntlike/efi-mirror
ExecStop=/usr/local/lib/ntlike/efi-mirror

[Install]
WantedBy=$unit
"
    mkdir -p "$NTL_TARGET/etc/systemd/system/$unit.wants"
    ln -sf ../ntlike-efi.service "$NTL_TARGET/etc/systemd/system/$unit.wants/ntlike-efi.service"
}

# ntl_raid_entries PARTITION… : une entrée du micrologiciel par partition EFI, la première d'abord, les autres après toutes celles qui existent.
# Leur nom n'est pas celui de la distribution : grub-install efface toutes les entrées qui le portent.
ntl_raid_entries() {
    local variables=/sys/firmware/efi/efivars mounted='' part id known order now number=0
    command -v efibootmgr >/dev/null && [ -d "$variables" ] || return 0
    if [ -z "$(ls -A "$variables")" ]; then mount -t efivarfs efivarfs "$variables" 2>/dev/null || return 0; mounted=1; fi
    for part in "$@"; do
        number=$((number + 1))
        id=$(lsblk -dnro PARTUUID "$part")
        known=$(efibootmgr -v 2>/dev/null) || :
        if [ -z "$id" ] || grep -qi -- "$id" <<<"$known"; then continue; fi
        order=$(sed -n 's/^BootOrder: *//p' <<<"$known")
        if ! efibootmgr -q -c -d "$(lsblk -dnrpo PKNAME "$part")" -p "${part##*[!0-9]}" -L "Linux (disque $number)" -l "${NTL_LOADER//\//\\}"; then
            ntl_warn "Entrée de démarrage refusée par le micrologiciel : $part"
            continue
        fi
        now=$(efibootmgr | sed -n 's/^BootOrder: *//p') || :
        if [ "$number" -gt 1 ] && [ -n "$order" ]; then efibootmgr -q -o "$order,${now%%,*}" || :; fi
    done
    if [ -n "$mounted" ]; then umount "$variables" || :; fi
}

# ntl_raid_dracut : l'initramfs démarre avec ce qui reste. dracut attend sinon, sans fin, chaque volume monté quand il l'a créé.
ntl_raid_dracut() {
    local file=/etc/dracut.conf.d/60-ntlike-raid.conf name last
    command -v dracut >/dev/null && [ ! -e "$NTL_TARGET$file" ] || return 0
    # Comme dracut : dracut.conf, puis les autres dans l'ordre de leurs noms.
    last=$({
        cat "$NTL_TARGET/etc/dracut.conf"
        find "$NTL_TARGET/usr/lib/dracut/dracut.conf.d" "$NTL_TARGET/etc/dracut.conf.d" -maxdepth 1 -name '*.conf' -printf '%f %p\n' | sort -s -k 1,1 | while read -r _ name; do cat "$name"; echo; done
    } 2>/dev/null | sed -n 's/^[[:space:]]*hostonly_cmdline=["'\'']*\([a-z]*\).*/\1/p' | tail -n 1) || :
    if [ "$last" = no ]; then return 0; fi
    ntl_write "$file" 0644 $'hostonly_cmdline="no"\nkernel_cmdline+=" rd.auto=1 "\n'
    ntl_initramfs_all || ntl_warn "Initramfs refusé."
}

# ntl_raid_bios DISQUE… : le GRUB de SUSE sur chaque disque, et à chacune de ses mises à jour. Les autres installeurs le font eux-mêmes.
ntl_raid_bios() {
    local list=/etc/default/grub_installdevice disk known
    [ "$NTL_FAMILY" = suse ] && command -v grub2-install >/dev/null || return 0
    known=$(grep -vx 'activate\|generic_mbr\|' "$NTL_TARGET$list" 2>/dev/null | while read -r disk; do readlink -f "$disk"; done) || :
    for disk in "$@"; do
        if grep -qxF -- "$disk" <<<"$known"; then continue; fi
        if grub2-install --target=i386-pc --force --skip-fs-probe "$disk"; then ntl_raid_name "$disk" >>"$NTL_TARGET$list"
        else ntl_warn "Chargeur de démarrage refusé par $disk"; fi
    done
}

# ntl_raid_name DISQUE : nom qui ne dépend pas de l'ordre des disques.
ntl_raid_name() {
    local link
    for link in /dev/disk/by-id/*; do
        case $link in */wwn-* | */nvme-eui.*) continue ;; esac
        if [ "$(readlink -f "$link")" = "$1" ]; then echo "$link"; return 0; fi
    done
    echo "$1"
}

# ntl_raid_boot [nofail] : à la fin de l'installation. Sans RAID, ou sans partition EFI sur ses disques, il n'y a rien à faire.
# nofail : le preset ne donne pas d'options à la partition EFI, le poste peut démarrer sans elle.
ntl_raid_boot() {
    local disks parts source type
    disks=$(ntl_raid_disks)
    if [ -z "$disks" ]; then return 0; fi
    ntl_raid_dracut
    if [ ! -d /sys/firmware/efi ]; then
        # shellcheck disable=SC2086
        ntl_raid_bios $disks
        return 0
    fi
    if ! ntl_boot_efi; then ntl_warn "Chargeur de démarrage introuvable sur la partition EFI."; return 0; fi
    ntl_boot_removable
    source=$(findmnt -nro SOURCE -t vfat "$NTL_TARGET$NTL_ESP" | tail -n 1) || :
    [ -n "$source" ] || return 0
    type=$(lsblk -dnro TYPE "$source")
    if [[ $type == raid* ]]; then
        # Le RAID fait la copie. Certains micrologiciels ne lisent que le type « EFI ».
        parts=$(lsblk -nrpso NAME,TYPE "$source" | awk '$2 == "part" { print $1 }' | sort -u)
        for source in $parts; do
            if [ "$(lsblk -dnro PARTTYPE "$source")" = "$NTL_EFI_TYPE" ]; then continue; fi
            sfdisk -q --no-reread --force --part-type "$(lsblk -dnrpo PKNAME "$source")" "${source##*[!0-9]}" "${NTL_EFI_TYPE^^}" || ntl_warn "Type de partition refusé : $source"
        done
    else
        if ! grep -qxF -- "$(lsblk -dnrpo PKNAME "$source")" <<<"$disks"; then return 0; fi
        # shellcheck disable=SC2086
        parts="$source $(ntl_raid_parts "$NTL_EFI_TYPE" $disks | grep -vxF -- "$source" || :)"
        ntl_raid_efi "$NTL_TARGET$NTL_ESP"
        ntl_raid_keep "$NTL_ESP"
        if [ "${1:-}" = nofail ]; then
            sed -i -E "\\|^[^#[:space:]]+[[:space:]]+${NTL_ESP}[[:space:]]|{/nofail/!s|^([^[:space:]]+[[:space:]]+[^[:space:]]+[[:space:]]+[^[:space:]]+[[:space:]]+)([^[:space:]]+)|\\1\\2,nofail|}" "$NTL_TARGET/etc/fstab"
        fi
    fi
    # shellcheck disable=SC2086
    ntl_raid_entries $parts
}
