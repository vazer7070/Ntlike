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

# ntl_loop FICHIER DÉBUT TAILLE [OPTION…] : boucle sur une partie d'un fichier, en octets ; son nom dans NTL_LOOP. Jamais /dev/loop0 à loop9 : le
# 10_linux de GRUB ne met aucun noyau au menu d'une racine qui porte un de ces noms.
ntl_loop() {
    local file=$1 start=$2 size=$3 short=() code=0
    shift 3
    while true; do
        NTL_LOOP=$(losetup --find --show --offset "$start" --sizelimit "$size" "$@" -- "$file") || { code=$?; break; }
        case $NTL_LOOP in /dev/loop[0-9]) short+=("$NTL_LOOP") ;; *) break ;; esac
    done
    if [ "${#short[@]}" -gt 0 ]; then losetup -d "${short[@]}"; fi
    return "$code"
}

# ntl_disk_open NOM FICHIER TAILLE SYSTÈME_DE_FICHIERS ÉCHANGE : partitions (amorçage BIOS, UEFI, échange, et la racine en dernier, qui pourra
# s'agrandir) et copie du système ouvert. TAILLE et ÉCHANGE en Mio ; TAILLE vide : le contenu et sa marge. FICHIER vide : dans la session.
ntl_disk_open() {
    {
        printf 'bios|1||||\nesp|512|vfat|/boot/efi||ESP\n'
        if [ "${5:-0}" -gt 0 ]; then printf 'part|%s|swap|swap||swap\n' "$5"; fi
        printf 'part||%s|/||root\n' "$4"
    } | ntl_disk_make "$1" "$2" "$3"
}

# ntl_disk_make NOM FICHIER TAILLE [vg=GROUPE] [crypt=1] [grow=1] : même chose avec les partitions de l'entrée standard, une par ligne :
# « GENRE|MIO|SYSTÈME_DE_FICHIERS|MONTAGE|OPTIONS|ÉTIQUETTE|VOLUME ». GENRE : bios, esp, part ou lv ; MIO vide : ce qui reste. Avec des
# volumes (lv), ils forment le groupe GROUPE dans la dernière partition ; crypt=1 : celle-ci sera chiffrée par ntl_disk_encrypt.
# shellcheck disable=SC2034
ntl_disk_make() {
    local name=$1 file=${2:-$NTL_SESSION/disks/$1/disk.raw} size=$3 disk=$NTL_SESSION/disks/$1 option vg='' crypt='' grow=''
    local line kind mib type mount options label volume content fixed=0 inner=0 rest=0 open=0 free index=0 start sectors parts=() volumes=()
    local lines=('label: gpt') root_uuid='' root='' root_type='' boot_uuid='' boot_type='' crypt_uuid='' args='' esp_start='' bios_start='' bios_sectors='' sub='' boot_sub='' tools=() uuid partuuid=''
    shift 3
    for option in "$@"; do case $option in vg=*) vg=${option#*=} ;; crypt=1) crypt=1 ;; grow=1) grow=1 ;; esac; done
    while IFS= read -r line; do case $line in '') ;; lv\|*) volumes+=("$line") ;; *) parts+=("$line") ;; esac; done
    if [ "${#volumes[@]}" -gt 0 ]; then parts+=("lvm|||||${vg:=system}"); fi
    if [ -n "$crypt" ]; then crypt_uuid=$(</proc/sys/kernel/random/uuid); fi
    mkdir -p -- "$disk/root" "$(dirname -- "$file")"
    : >"$disk/mounts"
    : >"$disk/fstab"

    content=$(du -sm --exclude="$NTL_ROOT/proc" --exclude="$NTL_ROOT/sys" --exclude="$NTL_ROOT/dev" --exclude="$NTL_ROOT/run" --exclude="$NTL_ROOT/tmp" \
        --exclude="$NTL_ROOT/var/cache/apt" --exclude="$NTL_ROOT/var/lib/apt/lists" -- "$NTL_ROOT" 2>/dev/null | cut -f1)
    for line in "${parts[@]}"; do
        IFS='|' read -r kind mib _ <<<"$line"
        if [ -n "$mib" ]; then fixed=$((fixed + mib)); else rest=$((rest + 1)); fi
        if [ -z "$mib" ] && [ "$kind" != lvm ]; then open=1; fi
    done
    for line in "${volumes[@]}"; do
        IFS='|' read -r _ mib _ <<<"$line"
        # Un volume occupe des blocs entiers de 4 Mio.
        if [ -n "$mib" ]; then inner=$((inner + (mib + 3) / 4 * 4)); else open=1; fi
    done
    # Une table au début, l'autre à la fin ; en-têtes de LVM et de LUKS.
    fixed=$((fixed + inner + 2 + (${#volumes[@]} > 0 ? 8 : 0) + (${#crypt} > 0 ? 32 : 0)))
    if [ -z "$size" ]; then
        size=$fixed
        if [ "$open" = 1 ]; then size=$((content * 14 / 10 + 4096 + fixed)); fi
    fi
    free=$((size - fixed + inner + (${#volumes[@]} > 0 ? 8 : 0) + (${#crypt} > 0 ? 32 : 0)))
    if [ "$size" -lt "$fixed" ] || { [ "$size" -lt $((content + 512)) ]; }; then
        printf 'Disque trop petit : %s Mio pour %s Mio de système et %s Mio de partitions fixes.\n' "$size" "$content" "$fixed" >&2
        return 1
    fi

    for line in "${parts[@]}"; do
        IFS='|' read -r kind mib type mount _ label _ <<<"$line"
        # Toujours en Mio entiers : un volume LUKS à secteurs de 4 Kio ne s'ouvre plus dans une partition qui n'en est pas un multiple.
        if [ -z "$mib" ]; then
            mib=$((free / rest))
            free=$((free - mib)) rest=$((rest - 1))
        fi
        if [ "$kind" = lvm ] || [ "$mount" = / ]; then option=1; else option=''; fi
        case $kind:$type in
            bios:*) kind=21686148-6449-6E6F-744E-656564454649 label=bios ;;
            esp:*) kind=U ;;
            lvm:*) kind=E6D6D379-F507-44C2-A23C-238F2A3DF928 ;;
            *:swap) kind=S ;;
            *) case $(uname -m):$mount in
                aarch64:/) kind=B921B045-1DF0-41C3-AF44-4C6F280D3FAE ;;
                *:/) kind=4F68BCE3-E8CD-4DB1-96E7-FBCAF984B709 ;;
                *:/boot) kind=BC13C2FF-59E6-4262-A352-B275FD6F7172 ;;
                *:/home) kind=H ;;
                *) kind=L ;;
            esac ;;
        esac
        if [ -n "$crypt" ] && [ -n "$option" ]; then kind=CA7D7CCB-63ED-4C53-861C-1742536059CC; fi
        lines+=("size=${mib}MiB, type=$kind, name=\"${label:-linux}\"")
    done
    rm -f -- "$file"
    truncate -s "${size}M" -- "$file"
    printf '%s\n' "${lines[@]}" | sfdisk --quiet --no-reread --no-tell-kernel -- "$file"

    while read -r start sectors uuid; do
        IFS='|' read -r kind mib type mount options label _ <<<"${parts[index]}"
        index=$((index + 1))
        start=$((start * 512)) sectors=$((sectors * 512))
        case $kind in
            bios) bios_start=$((start / 512)) bios_sectors=$((sectors / 512)) ;;
            esp) esp_start=$((start / 512)); ntl_disk_esp "$file" "$start" "$sectors" "$mount" "$options" "$label" ;;
            *)
                if [ -n "$crypt" ] && { [ "$kind" = lvm ] || [ "$mount" = / ]; }; then
                    printf '%s %s\n' "$start" "$sectors" >"$disk/crypt"
                    sectors=$((sectors - 32 * 1048576))   # place de l'en-tête LUKS, ajouté à la fin
                fi
                if [ "$kind" = lvm ]; then ntl_disk_volumes "$file" "$start" "$sectors" "$vg" "${volumes[@]}"; continue; fi
                if [ "$mount" = / ] && [ -z "$crypt" ]; then partuuid=$uuid; fi
                ntl_disk_format "$file" "$start" "$sectors" "$type" "$mount" "$options" "$label"
                ;;
        esac
    done < <(sfdisk --json -- "$file" | jq -r '.partitiontable.partitions[] | "\(.start) \(.size) \(.uuid)"')
    if [ -z "$root_uuid" ]; then printf 'Aucune partition « / » pour ce disque.\n' >&2; return 1; fi
    if [ -n "$crypt" ]; then
        # L'initramfs de dracut ne lit pas crypttab ; sans la seconde option, il abandonne si le disque tarde à paraître.
        args="rd.luks.name=$crypt_uuid=crypt rd.luks.options=$crypt_uuid=discard,x-systemd.device-timeout=0"
        tools+=(cryptsetup)
    fi
    if [ "${#volumes[@]}" -gt 0 ]; then args+="${args:+ }rd.lvm.vg=$vg" tools+=(lvm2); fi
    if [ -n "$sub" ]; then args+="${args:+ }rootflags=subvol=$sub"; fi
    if [ -n "$grow" ]; then tools+=(grow); fi
    while IFS='|' read -r _ _ _ type _; do case $type in xfs | btrfs) tools+=("$type") ;; esac; done <"$disk/mounts"
    printf '%s=%q\n' file "$file" root_uuid "$root_uuid" root "${root:-UUID=$root_uuid}" root_type "$root_type" boot_uuid "$boot_uuid" boot_type "$boot_type" sub "$sub" boot_sub "$boot_sub" partuuid "$partuuid" \
        esp_start "$esp_start" bios_start "$bios_start" bios_sectors "$bios_sectors" crypt_uuid "$crypt_uuid" args "$args" tools "${tools[*]}" vg "$vg" grow "$grow" >"$disk/state"

    LC_ALL=C sort -t '|' -k 2,2 -o "$disk/mounts" "$disk/mounts"
    while IFS='|' read -r line mount _ type options; do
        mkdir -p -- "$disk/root$mount"
        mount -t "$type" -o "noatime${options:+,$options}" -- "$line" "$disk/root$mount"
    done <"$disk/mounts"
    ntl_disk_copy "$name" "$content"
    ntl_disk_enter "$name"
}

# Les fonctions suivantes complètent ntl_disk_make et écrivent dans ses variables.

# Partition UEFI. Avec --offset, mkfs.fat choisirait la grappe d'après le fichier entier ; trop peu de grappes, et l'UEFI lirait du FAT16.
ntl_disk_esp() {
    local id cluster=8
    id=$(od -An -N4 -tx4 /dev/urandom | tr -d ' ' | tr a-f A-F)
    if [ "$3" -lt $((260 * 1048576)) ]; then cluster=1; fi
    mkfs.fat -F 32 -s "$cluster" -n "${6:-ESP}" -i "$id" -h $(($2 / 512)) --offset $(($2 / 512)) -- "$1" $(($3 / 1024)) >/dev/null
    # Une partition UEFI lente ou absente n'arrête pas le système.
    printf 'UUID=%s-%s %s vfat %s 0 1\n' "${id:0:4}" "${id:4:4}" "${4:-/boot/efi}" "${5:-umask=0077,nofail}" >>"$disk/fstab"
}

# ntl_disk_format FICHIER DÉBUT TAILLE TYPE MONTAGE OPTIONS ÉTIQUETTE [CHEMIN_DU_VOLUME]
ntl_disk_format() {
    local type=$4 mount=$5 options=$6 label=$7 uuid conf=/usr/share/xfsprogs/mkfs/lts_5.15.conf pass=0 more=()
    uuid=$(</proc/sys/kernel/random/uuid)
    ntl_loop "$1" "$2" "$3"
    case $type in
        swap)
            mkswap -q -U "$uuid" -L "${label:-swap}" -- "$NTL_LOOP"
            losetup -d "$NTL_LOOP"
            printf 'UUID=%s none swap %s 0 0\n' "$uuid" "${options:-sw}" >>"$disk/fstab"
            return 0
            ;;
        # Options que ne lisent ni les GRUB, ni les noyaux plus anciens.
        ext4) mke2fs -q -F -t ext4 -U "$uuid" -L "${label:0:16}" -O '^orphan_file,^metadata_csum_seed' -E lazy_itable_init=1,lazy_journal_init=1 "$NTL_LOOP" ;;
        xfs)
            if [ -f "$conf" ]; then more=(-c "options=$conf"); fi
            mkfs.xfs -q -f "${more[@]}" -m "uuid=$uuid" -L "${label:0:12}" "$NTL_LOOP"
            ;;
        btrfs)
            mkfs.btrfs -q -f -U "$uuid" -L "$label" "$NTL_LOOP"
            case ,$options in
                *,subvol=*)
                    more=("${options#*subvol=}")
                    more=("${more[0]%%,*}")
                    mount -t btrfs -- "$NTL_LOOP" "$disk/root"
                    btrfs -q subvolume create "$disk/root/${more[0]#/}"
                    umount -- "$disk/root"
                    case $mount in /) sub=/${more[0]#/} ;; /boot) boot_sub=/${more[0]#/} ;; esac
                    ;;
            esac
            ;;
        *) printf 'Système de fichiers inconnu : %s\n' "$type" >&2; return 1 ;;
    esac
    case $mount in
        /) root_uuid=$uuid root_type=$type root=${8:-} ;;
        /boot) boot_uuid=$uuid boot_type=$type ;;
    esac
    if [ "$type" = ext4 ]; then if [ "$mount" = / ]; then pass=1; else pass=2; fi; fi
    # Le système de fichiers prend toute sa partition au démarrage, quel que soit ce qui l'a agrandie.
    printf 'UUID=%s %s %s %s,x-systemd.growfs 0 %s\n' "$uuid" "$mount" "$type" "${options:-defaults}" "$pass" >>"$disk/fstab"
    printf '%s|%s|%s|%s|%s\n' "$NTL_LOOP" "$mount" "$uuid" "$type" "$options" >>"$disk/mounts"
}

# ntl_disk_lvm PÉRIPHÉRIQUE COMMANDE… : LVM sans device-mapper, qui ne voit que ce périphérique.
ntl_disk_lvm() {
    local log=$NTL_SESSION/tmp/lvm.log device=$1
    shift
    "$@" --config "devices { filter=[\"a|^$device\$|\",\"r|.*|\"] global_filter=[\"a|^$device\$|\",\"r|.*|\"] use_devicesfile=0 } activation { udev_sync=0 udev_rules=0 } backup { backup=0 archive=0 }" \
        --driverloaded n 2>"$log" || { cat -- "$log" >&2; return 1; }
}

# ntl_disk_linear PÉRIPHÉRIQUE : « GROUPE|VOLUME|GENRE|DÉBUT|TAILLE » de chaque volume, en octets depuis le début du périphérique.
ntl_disk_linear() {
    local start vg lv type device extent size segments
    start=$(ntl_disk_lvm "$1" pvs --noheadings --units b --nosuffix -o pe_start "$1" | tr -d ' ')
    while IFS='|' read -r vg lv type device extent size segments; do
        vg=${vg// /}
        if [ "$segments" != 1 ]; then type='split'; fi
        device=${device##*'('} device=${device%')'*}
        printf '%s|%s|%s|%s|%s\n' "$vg" "$lv" "$type" $((start + device * extent)) "$size"
    done < <(ntl_disk_lvm "$1" lvs --segments --noheadings --separator '|' --units b --nosuffix -o vg_name,lv_name,segtype,devices,vg_extent_size,lv_size,seg_count)
}

# ntl_disk_volumes FICHIER DÉBUT TAILLE GROUPE LIGNE… : métadonnées de LVM, puis chaque volume, linéaire, atteint par son décalage.
ntl_disk_volumes() {
    local file=$1 start=$2 size=$3 vg=$4 pv line kind mib type mount options label volume left=0 offset name
    shift 4
    ntl_loop "$file" "$start" "$size"
    pv=$NTL_LOOP
    ntl_disk_lvm "$pv" pvcreate -q -y "$pv" >/dev/null
    ntl_disk_lvm "$pv" vgcreate -q -y "$vg" "$pv" >/dev/null
    for line in "$@"; do IFS='|' read -r _ mib _ <<<"$line"; if [ -z "$mib" ]; then left=$((left + 1)); fi; done
    # Ceux qui prennent ce qui reste en dernier, la racine après eux : c'est elle qui s'agrandira.
    for kind in sized rest root; do
        for line in "$@"; do
            IFS='|' read -r _ mib _ mount _ _ volume <<<"$line"
            case $kind:${mib:+sized}:$mount in
                sized:sized:*) ntl_disk_lvm "$pv" lvcreate -q -y -an -Zn -Wn -L "${mib}M" -n "$volume" "$vg" >/dev/null ;;
                rest:sized:* | root:sized:* | sized:* | rest::/) ;;
                rest::* | root::/) ntl_disk_lvm "$pv" lvcreate -q -y -an -Zn -Wn -l "$((100 / left))%FREE" -n "$volume" "$vg" >/dev/null; left=$((left - 1)) ;;
            esac
        done
    done
    while IFS='|' read -r _ name _ offset size; do
        for line in "$@"; do
            IFS='|' read -r _ _ type mount options label volume <<<"$line"
            if [ "$volume" = "$name" ]; then ntl_disk_format "$file" $((start + offset)) "$size" "$type" "$mount" "$options" "$label" "/dev/mapper/${vg//-/--}-${name//-/--}"; fi
        done
    done < <(ntl_disk_linear "$pv")
    losetup -d "$pv"
}

# ntl_disk_copy NOM MIO : copie du système ouvert dans les partitions montées, et ses montages.
ntl_disk_copy() {
    local root=$NTL_SESSION/disks/$1/root kept='' mount
    ntl_disk_moved >"$NTL_SESSION/disks/$1/moved"
    printf 'Copie de %s Mio\n' "$2"
    cp -ax -- "$NTL_ROOT/." "$root/"
    while IFS= read -r mount; do cp -ax -- "$NTL_ROOT$mount/." "$root$mount/"; done < <(ntl_root_mounts)
    ntl_disk_clean "$root"
    mkdir -p -- "$root/boot/efi"
    ntl_disk_copy_esp "$root"
    if [ -f "$root/etc/fstab" ]; then kept=$(ntl_disk_fstab "$root" "$NTL_SESSION/disks/$1"); fi
    if [ -f "$root/etc/crypttab" ]; then ntl_disk_crypttab "$root/etc/crypttab"; fi
    {
        LC_ALL=C sort -k 2,2 -- "$NTL_SESSION/disks/$1/fstab" | awk '$3 != "swap"'
        awk '$3 == "swap"' "$NTL_SESSION/disks/$1/fstab"
        if [ -n "$kept" ]; then printf '%s\n' "$kept"; fi
    } >"$root/etc/fstab"
}

# ntl_disk_moved : montages du disque ouvert dont le contenu rejoint la racine d'une copie.
ntl_disk_moved() {
    ntl_root_mounts
    if [ -f "$NTL_SESSION/disks/image/esp" ]; then cut -d '|' -f 2 -- "$NTL_SESSION/disks/image/esp"; fi
}

# ntl_disk_copy_esp RACINE : chargeurs signés de la partition UEFI ouverte, que la famille Red Hat n'a que là ; ntl_disk_loaders les prend, puis vide
# /boot/efi. Montée sur /boot, cette partition a aussi les noyaux.
ntl_disk_copy_esp() {
    local mount from
    if [ ! -f "$NTL_SESSION/disks/image/esp" ]; then return 0; fi
    mount=$(cut -d '|' -f 2 -- "$NTL_SESSION/disks/image/esp")
    from=$NTL_ROOT$mount
    if [ "$mount" = /boot ]; then find "$from" -mindepth 1 -maxdepth 1 ! -iname efi -exec cp -R -t "$1/boot" -- {} +; fi
    find "$from" -mindepth 1 -maxdepth 1 -iname efi -exec cp -R -T -- {} "$1/boot/efi/EFI" \;
}

# ntl_disk_fstab RACINE DOSSIER : lignes de fstab qui valent encore sur le nouveau disque. DOSSIER/fstab : ses partitions ; DOSSIER/moved : ce qui a
# rejoint la racine. Une partition qu'il n'a pas ne retient plus le démarrage.
ntl_disk_fstab() {
    local spec mount type options rest
    while read -r spec mount type options rest || [ -n "$spec" ]; do
        case $spec in '' | '#'*) continue ;; esac
        case $mount in / | /boot | /boot/efi) continue ;; esac
        if [ "$type" = swap ]; then
            case $spec in
                /dev/*) ;;
                /*) if ntl_disk_swap_file "$1$spec"; then printf '%s\n' "$spec $mount $type ${options:-sw}${rest:+ $rest}"; fi ;;
            esac
            continue
        fi
        if awk -v mount="$mount" '$2 == mount { found = 1 } END { exit !found }' "$2/fstab" || grep -qxF -- "$mount" "$2/moved"; then continue; fi
        case $spec,$options, in
            *,nofail,* | *,noauto,* | *,bind,* | *,rbind,*) ;;
            /dev/* | UUID=* | LABEL=* | PARTUUID=* | PARTLABEL=* | ID=*)
                options=${options:-defaults},nofail
                ntl_warn "Partition absente de ce disque, rendue facultative : $mount" >&2
                ;;
        esac
        printf '%s\n' "$spec $mount $type ${options:-defaults}${rest:+ $rest}"
    done <"$1/etc/fstab"
}

# ntl_disk_swap_file FICHIER : fichier d'échange refait, faux s'il manque ; le noyau refuse les trous qu'une copie peut y laisser.
ntl_disk_swap_file() {
    local size uuid
    if [ ! -f "$1" ]; then return 1; fi
    size=$(stat -c %s -- "$1")
    uuid=$(blkid -p -s UUID -o value -- "$1" 2>/dev/null || true)
    rm -f -- "$1"
    : >"$1"
    chmod 0600 -- "$1"
    chattr +C -- "$1" 2>/dev/null || true   # btrfs
    if ! fallocate -l "$size" -- "$1" || ! mkswap -q ${uuid:+-U "$uuid"} -- "$1" >&2; then
        rm -f -- "$1"
        ntl_warn "Fichier d'échange non refait : ${1#"$NTL_SESSION"/disks/*/root}" >&2
        return 1
    fi
}

# ntl_disk_crypttab FICHIER : le contenu des volumes ouverts est dans la copie ; les autres ne retiennent plus le démarrage. Un échange à clé
# jetable effacerait la partition qui a pris ce nom.
ntl_disk_crypttab() {
    local name device key options text=''
    while read -r name device key options || [ -n "$name" ]; do
        case $name in
            '') ;;
            '#'*) text+="$name $device $key $options"$'\n' ;;
            *)
                if [ -n "$(ntl_image_find "$device")" ]; then continue; fi
                case $device:$key in /dev/*:/dev/*random) ntl_warn "Volume chiffré à clé jetable retiré : $name"; continue ;; esac
                case ,$options, in *,nofail,*) ;; *) options=${options:+$options,}nofail ;; esac
                text+="$name $device ${key:-none} $options"$'\n'
                ;;
        esac
    done <"$1"
    printf '%s' "$text" >"$1"
}

# ntl_disk_clean RACINE : copie d'un système ouvert, sans les traces du travail, avec les dossiers qu'il lui faut.
ntl_disk_clean() {
    ntl_forget "$1"
    rm -f -- "$1$NTL_PACKAGES"   # aucun installeur n'y remettra de paquets
    mkdir -p -- "$1"/{dev,proc,sys,run,tmp,var/tmp}
    chmod 1777 -- "$1"/{tmp,var/tmp}
    if [ -d "$1/etc/apt" ]; then mkdir -p -- "$1/var/lib/apt/lists/partial" "$1/var/cache/apt/archives/partial"; fi
}

# ntl_disk_enter NOM : ouvre la racine du disque (ou de l'archive) comme celle d'une image, avec ses seuls périphériques.
ntl_disk_enter() {
    local disk=$NTL_SESSION/disks/$1 NTL_ROOT=$NTL_SESSION/disks/$1/root man=''
    if [ -e "$NTL_SESSION/man-db" ]; then man=1; fi
    ntl_enter_root
    # ntl_leave_root remet l'index des pages de manuel, que la racine ouverte n'a plus.
    if [ -n "$man" ]; then : >"$NTL_SESSION/man-db"; : >"$disk/man-db"; fi
    if [ -f "$disk/mounts" ]; then ntl_disk_nodes "$disk/mounts" "$NTL_ROOT"; fi
}

# ntl_disk_nodes MONTAGES RACINE : montre au système les périphériques de ses partitions, et eux seuls.
ntl_disk_nodes() {
    local device uuid node
    mkdir -p -- "$2/dev/disk/by-uuid"
    while IFS='|' read -r device _ uuid _; do
        node=$(readlink -f -- "$device")
        node=${node##*/}
        mknod -m 600 "$2/dev/$node" b "$((0x$(stat -L -c %t -- "$device")))" "$((0x$(stat -L -c %T -- "$device")))"
        ln -sf "../../$node" "$2/dev/disk/by-uuid/$uuid"
    done <"$1"
}

ntl_disk_leave() {
    local NTL_ROOT=$NTL_SESSION/disks/$1/root
    ntl_leave_root
    if [ -e "$NTL_SESSION/disks/$1/man-db" ]; then : >"$NTL_SESSION/man-db"; fi
    # Le journal que ntl_enter_root et les paquets ont touché, sans celui des étapes de NTLike.
    rm -rf -- "$NTL_ROOT/var/lib/apt/lists"/* "$NTL_ROOT/var/cache/apt/archives"/*.deb
}

# ntl_disk_live_kernel NOM IMAGE NOYAU : une image live d'Ubuntu ou de Mint garde son noyau sur le support, et n'en laisse que les modules dans son
# système. NOYAU : son chemin sur le support.
ntl_disk_live_kernel() {
    local root=$NTL_SESSION/disks/$1/root file=$NTL_SESSION/tmp/vmlinuz version
    ntl_iso_extract "$2" "/${3#/}" "$file"
    if [ ! -f "$file" ]; then return 0; fi
    version=$(ntl_kernel_version "$file")
    if [ -n "$version" ] && [ -e "$root/usr/lib/modules/$version/modules.builtin" ] && [ ! -e "$root/boot/vmlinuz-$version" ]; then
        mkdir -p -- "$root/boot"
        cat -- "$file" >"$root/boot/vmlinuz-$version"
        chmod 0600 "$root/boot/vmlinuz-$version"
    fi
    rm -f -- "$file"
}

# ntl_disk_prepare NOM : noyau, chargeurs et outils que demandent les partitions, réseau.
ntl_disk_prepare() {
    local tools
    tools=$(ntl_disk_state "$1"; printf '%s' "$tools")
    ntl_disk_do "$1" <<<"ntl_disk_system $tools"
}

# ntl_disk_do NOM : exécute dans la racine du disque (« image » : le système ouvert) les instructions de l'entrée standard, avec les fonctions communes.
ntl_disk_do() {
    local code=0 root=$NTL_SESSION/disks/$1/root
    if [ "$1" = image ]; then root=$NTL_ROOT; fi
    local NTL_ROOT=$root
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

# ntl_disk_close NOM [keep] : menu, chargeurs, puis fermeture. Le fichier du disque reste. « keep » : le système garde son identité, ses clés et ses
# journaux.
ntl_disk_close() {
    local disk file root_uuid root root_type boot_uuid boot_type bios_start bios_sectors esp_start crypt_uuid args sub boot_sub partuuid tools vg grow device mount prefix made=$NTL_SESSION/tmp/ntlike-disk
    ntl_disk_state "$1"
    # Chemin de /boot dans le système de fichiers qui le contient.
    if [ -z "$boot_uuid" ]; then prefix=$sub/boot; else prefix=$boot_sub; fi
    ntl_disk_do "$1" <<<"$(printf '%q ' ntl_disk_boot "${boot_uuid:-$root_uuid}" "${boot_type:-$root_type}" "prefix=$prefix" "root=$root" "partuuid=$partuuid" "crypt=$crypt_uuid" "args=$args" "grow=$grow" "${2:-}")"
    if [ -f "$made/core.img" ] && [ -n "$bios_start" ]; then ntl_disk_bios "$file" "$made/boot.img" "$made/core.img" "$bios_start" "$bios_sectors"; fi
    if [ -n "$esp_start" ] && [ -n "$(find "$made/efi" -type f -print -quit)" ]; then mcopy -s -m -i "$file@"'@'"$((esp_start * 512))" "$made/efi"/* ::/; fi
    rm -rf -- "$made"
    ntl_disk_leave "$1"
    while IFS='|' read -r device mount _; do
        # ntl_leave_root a déjà démonté ce qui est sous la racine.
        if mountpoint -q -- "$disk/root$mount"; then umount -- "$disk/root$mount"; fi
        losetup -d "$device" 2>/dev/null || true
    done < <(tac "$disk/mounts")
}

# ntl_disk_encrypt NOM PHRASE [AUTRE_PHRASE] : chiffre la dernière partition du disque fermé. Tout est réécrit, place libre comprise.
ntl_disk_encrypt() {
    local disk file crypt_uuid start size
    ntl_disk_state "$1"
    read -r start size <"$disk/crypt"
    ntl_loop "$file" "$start" "$size"
    printf '%s' "$2" | cryptsetup reencrypt --encrypt --type luks2 --uuid "$crypt_uuid" --reduce-device-size 32M --resilience none --sector-size 512 --pbkdf-memory 524288 --batch-mode --key-file - "$NTL_LOOP" 2>&1 | tail -n 1
    if [ -n "${3:-}" ]; then
        # La phrase existante arrive par un descripteur, la nouvelle par l'entrée standard.
        printf '%s' "$3" | cryptsetup luksAddKey --pbkdf-memory 524288 --batch-mode --key-file <(printf '%s' "$2") "$NTL_LOOP" -
    fi
    losetup -d "$NTL_LOOP"
}

# ntl_disk_save DISQUE FORMAT SORTIE [IMAGE] : copie du disque brut dans le format demandé, contrôlée, puis mise en place.
ntl_disk_save() {
    local options=() percent
    # shellcheck disable=SC2054
    case $2 in
        qcow2) options=(-O qcow2 -c -o compression_type=zstd) ;;
        vhdx) options=(-O vhdx -o subformat=dynamic,block_size=1M) ;;
        vhd) options=(-O vpc -o subformat=dynamic,force_size=on) ;;
        vhdfixed) options=(-O vpc -o subformat=fixed,force_size=on) ;;
        vdi) options=(-O vdi) ;;
        # Celui qu'importent ESXi, Workstation et VirtualBox.
        vmdk) options=(-O vmdk -o subformat=streamOptimized,adapter_type=lsilogic) ;;
        *) options=(-O raw) ;;
    esac
    if [ -n "${4:-}" ]; then ntl_keep_source "$4" "$3"; fi
    mkdir -p -- "$(dirname -- "$3")"
    ntl_partial "$3.partial"
    # Azure n'accepte qu'un nombre entier de Mio.
    if [ "$2" = vhdfixed ] && [ $(($(stat -c %s -- "$1") % 1048576)) != 0 ]; then
        truncate -s %1M -- "$1"
        sfdisk --quiet --no-reread --no-tell-kernel --relocate gpt-bak-std -- "$1" 2>/dev/null || true
    fi
    qemu-img convert -p -f raw "${options[@]}" -- "$1" "$3.partial" | tr '\r' '\n' | sed -unE 's/^ *\(([0-9]+)\.[0-9]+\/100%\).*/\1/p' | uniq | while IFS= read -r percent; do ntl_progress "$percent"; done
    case $2 in qcow2 | vhdx | vdi) qemu-img check -q -f "$2" -- "$3.partial" ;; esac
    mv -f -- "$3.partial" "$3"
    ntl_partial ''
    ntl_give "$3"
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
