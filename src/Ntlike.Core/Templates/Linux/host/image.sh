# Image d'un disque, ouverte dans une copie brute : ni partitions vues par le noyau, ni nbd. LVM est lu par décalage ; LUKS demande dm-crypt au
# système qui construit.
#
# $NTL_SESSION/disks/image/devices : « PÉRIPHÉRIQUE|TYPE|UUID|ÉTIQUETTE|PARTUUID|NOM|PARENT » de chaque partition et volume, le parent d'abord.
# $NTL_SESSION/disks/image/mounts  : ceux qui sont montés, la racine d'abord (ntl_disk_nodes).

# ntl_image_copy IMAGE : son contenu, brut, dans $NTL_SESSION/disks/image/disk.raw. Rien n'y est ouvert : un disque chiffré s'y copie aussi.
ntl_image_copy() {
    local percent
    mkdir -p -- "$NTL_SESSION/disks/image"
    qemu-img convert -p -O raw -- "$1" "$NTL_SESSION/disks/image/disk.raw" | tr '\r' '\n' | sed -unE 's/^ *\(([0-9]+)\.[0-9]+\/100%\).*/\1/p' | uniq | while IFS= read -r percent; do ntl_progress "$percent"; done
}

# ntl_image_open IMAGE [TAILLE] [PHRASE] : copie, trouve la racine et l'ouvre dans $NTL_ROOT, avec ses autres partitions. TAILLE en Mio : le disque et
# sa dernière partition s'agrandissent, jamais moins que l'original.
ntl_image_open() {
    local disk=$NTL_SESSION/disks/image file=$NTL_SESSION/disks/image/disk.raw size=${2:-} secret=${3:-} before number start sectors id device type uuid root='' sub='' name='' found NTL_GROWN=''
    mkdir -p -- "$disk"
    : >"$disk/devices"
    : >"$disk/mounts"
    ntl_image_copy "$1"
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

    # La racine est le premier système de fichiers qui a un os-release, dans un sous-volume pour btrfs. Celui d'un /usr à part n'est qu'un lien ici.
    while IFS='|' read -r device type uuid _ _ name _; do
        case $type in ext[234] | xfs | btrfs) ;; *) continue ;; esac
        mount -t "$type" -o ro -- "$device" "$NTL_ROOT" || continue
        found=''
        for sub in '' @ root; do
            if [ -d "$NTL_ROOT/$sub/etc" ] && { [ -e "$NTL_ROOT/$sub/usr/lib/os-release" ] || [ -f "$NTL_ROOT/$sub/etc/os-release" ] || [ -L "$NTL_ROOT/$sub/etc/os-release" ]; }; then found=1; break; fi
        done
        umount -- "$NTL_ROOT"
        if [ -z "$found" ]; then continue; fi
        if [ -n "$root" ]; then ntl_warn "Un autre système reste tel quel : $name"; else root="$device|$type|$uuid|$sub|$name"; fi
    done <"$disk/devices"
    IFS='|' read -r root type uuid sub name <<<"$root"
    if [ -z "$root" ]; then
        if ! grep -q '|crypto_LUKS|' "$disk/devices"; then ntl_fail 'Aucun système Linux trouvé dans ce disque.'; fi
        if [ -z "$secret" ]; then ntl_fail 'Disque chiffré : donnez sa phrase de passe.'; fi
        ntl_fail 'Partition chiffrée non ouverte : phrase refusée, ou dm-crypt absent du système qui construit.'
    fi
    if [ -n "$size" ]; then
        if [ -s "$disk/table" ] && [ "$(ntl_image_partition "$root")" != "$NTL_GROWN" ]; then ntl_warn 'La partition du système garde sa taille : une autre la suit.'; fi
        ntl_image_extend "$root" "$type"
        root=$(awk -F '|' -v name="$name" '$6 == name { print $1; exit }' "$disk/devices")
    fi
    mount -t "$type" -o "noatime${sub:+,subvol=$sub}" -- "$root" "$NTL_ROOT"
    printf '%s|/|%s|%s|\n' "$root" "$uuid" "$type" >>"$disk/mounts"
    if [ -n "$size" ]; then case $type in xfs) xfs_growfs "$NTL_ROOT" >/dev/null ;; btrfs) btrfs -q filesystem resize max "$NTL_ROOT" ;; esac; fi
    ntl_image_mounts
    # shellcheck disable=SC1091
    printf 'Système : %s, %s, %s\n' "$(. "$NTL_ROOT/etc/os-release" 2>/dev/null; printf '%s' "${PRETTY_NAME:-inconnu}")" "$name" "$type"
    ntl_enter_root
    ntl_disk_nodes "$disk/mounts" "$NTL_ROOT"
    # Une connexion liée à la carte réseau d'une machine n'en sert aucune autre ; celles du preset viennent ensuite.
    if [ -d "$NTL_ROOT/etc/NetworkManager/system-connections" ]; then
        find "$NTL_ROOT/etc/NetworkManager/system-connections" -type f -exec sed -i -E '/^(mac-address|interface-name)=/d' {} +
    fi
}

# ntl_image_enlarge FICHIER MIO : agrandit le fichier et sa dernière partition, dont NTL_GROWN reçoit le numéro. L'échange n'y gagnerait rien :
# il va à la fin du disque.
ntl_image_enlarge() {
    local label number start size outer previous
    truncate -s "$2M" -- "$1"
    # Dernière partition, et celle d'avant ; « outer » : partition étendue d'un disque MBR qui ne contient que la dernière.
    read -r label number start size outer previous < <(sfdisk --json -- "$1" 2>/dev/null | jq -r '.partitiontable | .label as $label
        | [.partitions[] | . + {number: (.node | capture("(?<n>[0-9]+)$").n | tonumber)}] | sort_by(.start) as $all
        | ($all | map(select($label == "dos" and (.type | IN("5", "f", "85"))))) as $outer
        | ($all | map(select($label == "dos" and .number > 4))) as $inner
        | ($all | map(select(.number != ($outer[0].number // 0)))) as $plain
        | $plain[-1] as $last
        | (if $label == "dos" and $last.number > 4 then $outer[0].number else 0 end) as $in
        | "\($label) \($last.number) \($last.start) \($last.size) \($in) \(if $in != 0 and ($inner | length) > 1 then 0 else $plain[-2].number // 0 end)"' 2>/dev/null) || true
    if [ -z "${number:-}" ]; then return 0; fi
    # La seconde table GPT va à la fin du disque agrandi.
    sfdisk --quiet --no-reread --no-tell-kernel --relocate gpt-bak-std -- "$1" 2>/dev/null || true
    if [ "$(blkid -p -s TYPE -o value -O $((start * 512)) -S $((size * 512)) -- "$1" 2>/dev/null)" = swap ]; then
        if [ "$previous" != 0 ]; then ntl_image_swap "$1" "$label" "$number" "$start" "$size" "$outer" "$previous"; fi
        return 0
    fi
    if [ "$outer" != 0 ]; then printf ', +\n' | sfdisk --quiet --no-reread --no-tell-kernel -N "$outer" -- "$1"; fi
    printf ', +\n' | sfdisk --quiet --no-reread --no-tell-kernel -N "$number" -- "$1"
    NTL_GROWN=$number
}

# ntl_image_swap FICHIER TABLE NUMÉRO DÉBUT SECTEURS ÉTENDUE PRÉCÉDENTE : refait la partition d'échange à la fin du disque, avec ses identifiants ; la
# précédente prend la place.
ntl_image_swap() {
    local file=$1 number=$3 start=$4 size=$5 outer=$6 previous=$7 end from uuid name
    uuid=$(blkid -p -s UUID -o value -O $((start * 512)) -S $((size * 512)) -- "$file")
    name=$(blkid -p -s LABEL -o value -O $((start * 512)) -S $((size * 512)) -- "$file" || true)
    end=$(($(stat -c %s -- "$file") / 512))
    # Une table MBR s'arrête à 2 Tio ; la seconde table GPT prend 33 secteurs.
    if [ "$2" != dos ]; then end=$((end - 33)); elif [ "$end" -gt 4294967295 ]; then end=4294967295; fi
    from=$(((end - size) / 2048 * 2048))
    sfdisk -d -- "$file" | awk -v file="$file" -v number="$number" -v outer="$outer" -v previous="$previous" -v from="$from" -v size="$size" '
        function set(key, value) { sub(key "= *[0-9]+", key "=" value) }
        function get(key) { match($0, key "= *[0-9]+"); return substr($0, RSTART + length(key) + 1, RLENGTH - length(key) - 1) + 0 }
        /^last-lba:/ { next }
        index($0, file) == 1 {
            part = substr($0, length(file) + 1) + 0
            if (part == number) set("start", sprintf("%.0f", from))
            else if (outer && part == outer) { set("start", sprintf("%.0f", from - 2048)); set("size", sprintf("%.0f", size + 2048)) }
            else if (part == previous) set("size", sprintf("%.0f", (outer ? from - 2048 : from) - get("start")))
        }
        { print }' >"$NTL_SESSION/tmp/table"
    sfdisk --quiet --no-reread --no-tell-kernel -- "$file" <"$NTL_SESSION/tmp/table"
    ntl_loop "$file" $((from * 512)) $((size * 512))
    mkswap -q ${uuid:+-U "$uuid"} ${name:+-L "$name"} -- "$NTL_LOOP"
    losetup -d "$NTL_LOOP"
    NTL_GROWN=$previous
}

# ntl_image_partition PÉRIPHÉRIQUE : numéro de la partition qui le contient, à travers LUKS et LVM.
ntl_image_partition() {
    local device=$1 name='' parent
    while [ -n "$device" ]; do
        IFS='|' read -r _ _ _ _ _ name parent < <(grep "^$device|" "$NTL_SESSION/disks/image/devices")
        device=$parent
    done
    printf '%s' "${name#partition }"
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

# ntl_image_find NOM : périphérique que désigne la première colonne de fstab ; vide si aucun disque n'est ouvert.
ntl_image_find() {
    local wanted=${1//\"/} short
    if [ ! -f "$NTL_SESSION/disks/image/devices" ]; then return 0; fi
    case $wanted in
        /dev/disk/by-uuid/*) wanted=UUID=${wanted##*/} ;;
        /dev/disk/by-label/*) wanted=LABEL=${wanted##*/} ;;
        /dev/disk/by-partuuid/*) wanted=PARTUUID=${wanted##*/} ;;
        # Le premier disque de l'ordinateur d'origine.
        /dev/[shv]da[0-9]* | /dev/xvda[0-9]* | /dev/nvme0n1p[0-9]* | /dev/mmcblk0p[0-9]*) wanted="partition ${wanted##*[!0-9]}" ;;
    esac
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
    # GRUB, qui n'a pas vu LVM ici, aurait nommé la racine par son UUID.
    IFS='|' read -r device _ uuid _ <"$disk/mounts"
    name=$(awk -F '|' -v device="$device" '$1 == device { print $6 }' "$disk/devices")
    if [[ $name == /dev/mapper/* ]]; then
        for file in "$NTL_ROOT"/boot/grub/grub.cfg "$NTL_ROOT"/boot/grub2/grub.cfg; do if [ -f "$file" ]; then sed -i "s#root=UUID=$uuid#root=$name#g" "$file"; fi; done
    fi
    if [ "${1:-}" = keep ]; then name=ntl_ssh_keys; else name=ntl_disk_identity; fi
    ntl_disk_do image <<<"$name"$'\n'ntl_labels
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
