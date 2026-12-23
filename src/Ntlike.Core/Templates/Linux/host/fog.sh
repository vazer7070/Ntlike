# Image FOG faite sans FOS à partir d'un disque brut : les fichiers que FOS écrit pour une image « disque unique, redimensionnable ».
#
# d1.partitions, d1.minimum.partitions   table d'origine, puis table réduite que FOS étire sur le disque du poste
# d1.shrunken.partitions                 table réduite, partitions encore à leur place
# d1.mbr, d1.grub.mbr                    sauvegarde de la table GPT par sgdisk ; premiers secteurs, avec GRUB
# d1.fixed_size_partitions               numéros des partitions qui gardent leur taille
# d1.original.fstypes, .swapuuids        systèmes de fichiers étirés ; identifiants des partitions d'échange, refaites par FOS
# d1pN.img                               partclone, compressé par zstd
# ntlike.size                            octets occupés par chaque partition, pour la définition de l'image ; reste sur l'ordinateur

# ntl_fog_image DISQUE DOSSIER NIVEAU : le disque, qui n'est qu'une copie, est modifié (ses systèmes de fichiers sont réduits).
ntl_fog_image() {
    local disk=$1 folder=$2 level=$3 work=$NTL_SESSION/tmp/fog-image code=0
    rm -rf -- "$work" "$folder"/d1*
    mkdir -p -- "$work" "$folder"
    : >"$folder/ntlike.size"
    ntl_fog_table "$disk" "$folder" "$work" && ntl_fog_partitions "$disk" "$folder" "$work" "$level" || code=$?
    rm -rf -- "$work"
    if [ "$code" != 0 ]; then return "$code"; fi
    chmod -R u=rwX,go=rX -- "$folder"
    ntl_give "$folder"
}

# Lignes « numéro début secteurs type système_de_fichiers fixe » dans TRAVAIL/parts, dans l'ordre du disque ; table d'origine.
ntl_fog_table() {
    local disk=$1 folder=$2 work=$3 number start sectors type flags fs fixed list='' count
    sfdisk -d -- "$disk" | ntl_fog_names "$disk" >"$folder/d1.partitions"
    if ! grep -q '^label: gpt' "$folder/d1.partitions"; then printf 'Table de partitions GPT exigée.\n' >&2; return 1; fi
    if [ "$(sed -nE 's/^sector-size: *//p' "$folder/d1.partitions")" != 512 ]; then printf 'Secteurs de 512 octets exigés.\n' >&2; return 1; fi
    : >"$folder/d1.original.fstypes"
    : >"$folder/d1.original.swapuuids"
    : >"$work/parts"
    count=$(grep -c '^/dev/sda' "$folder/d1.partitions")
    while read -r number start sectors type flags; do
        fs=$(blkid -p -s TYPE -o value -O $((start * 512)) -S $((sectors * 512)) -- "$disk" || true)
        case $fs in
            ext[234]) fs=extfs fixed=0 ;;
            xfs | btrfs | f2fs) fixed=0 ;;
            # Ce que parted appelle « boot », « msftres » et « hidden » : partition EFI, réservée à Microsoft, sans lettre (récupération).
            ntfs) fixed=0; if [ "$count" -gt 1 ]; then case $type:$flags in C12A7328-* | E3C9E316-* | DE94BBA4-* | *GUID:62* | *,62* | *:62*) fixed=1 ;; esac; fi ;;
            vfat) fs=fat fixed=1 ;;
            swap) fixed=1; printf '%s %s\n' "$number" "$(blkid -p -s UUID -o value -O $((start * 512)) -S $((sectors * 512)) -- "$disk")" >>"$folder/d1.original.swapuuids" ;;
            BitLocker) printf 'Partition %s chiffrée par BitLocker.\n' "$number" >&2; return 1 ;;
            *) fs=imager fixed=1 ;;
        esac
        if [ "$fixed" = 1 ]; then list=${list:+$list:}$number; else printf '/dev/sda%s %s\n' "$number" "$fs" >>"$folder/d1.original.fstypes"; fi
        printf '%s %s %s %s %s\n' "$number" "$start" "$sectors" "$fs" "$fixed" >>"$work/parts"
    done < <(sfdisk --json -- "$disk" | jq -r '.partitiontable.partitions | sort_by(.start)[] | "\(.node | capture("(?<n>[0-9]+)$").n) \(.start) \(.size) \(.type) \(.attrs // "-" | gsub(" "; ","))"')
    if ! grep -q ' 0$' "$work/parts"; then printf 'Aucune partition à étirer.\n' >&2; return 1; fi
    sort -t : -n <<<"${list//:/$'\n'}" | paste -sd : >"$folder/d1.fixed_size_partitions"
    # Réécrit en entier : FOS compte les blocs occupés de ce fichier, qui ne doit pas être creux.
    start=$(awk 'NR == 1 { print $2 }' "$work/parts")
    if [ "$start" -gt 2048 ]; then start=2048; fi
    dd if="$disk" of="$work/first" bs=512 count="$start" status=none
    if [ "$(head -c 512 -- "$work/first" | grep -aci grub)" -gt 0 ]; then dd if="$work/first" of="$folder/d1.grub.mbr" bs=1M status=none conv=fsync; else head -c 512 -- "$work/first" >"$folder/d1.grub.mbr"; fi
}

# Noms de partitions indépendants du fichier.
ntl_fog_names() { awk -v disk="$1" '{ if (index($0, disk) == 1) $0 = "/dev/sda" substr($0, length(disk) + 1); else if ($1 == "device:") $0 = "device: /dev/sda"; print }'; }

# ntl_fog_partitions : réduit, enregistre chaque partition, puis écrit les tables réduites.
ntl_fog_partitions() {
    local disk=$1 folder=$2 work=$3 level=$4 number start sectors fs fixed small next=0 total done=0
    total=$(wc -l <"$work/parts")
    : >"$work/small"
    while read -r number start sectors fs fixed; do
        printf 'Partition %s : %s\n' "$number" "$fs"
        ntl_loop "$disk" $((start * 512)) $((sectors * 512))
        small=$sectors
        if [ "$fixed" = 0 ]; then
            ntl_fog_shrink "$NTL_LOOP" "$fs" "$sectors" || { losetup -d "$NTL_LOOP"; return 1; }
            small=$NTL_SMALL
            # Place que les fichiers déplacés viennent de quitter.
            if [ "$small" -lt "$sectors" ]; then fallocate --punch-hole --offset $(((start + small) * 512)) --length $(((sectors - small) * 512)) -- "$disk" 2>/dev/null || true; fi
        fi
        ntl_fog_save "$NTL_LOOP" "$fs" "$folder/d1p$number.img" "$level" || { losetup -d "$NTL_LOOP"; return 1; }
        losetup -d "$NTL_LOOP"
        if [ "$fs" != swap ]; then ntl_fog_used >>"$folder/ntlike.size"; fi
        # Partitions rapprochées, chacune à un multiple de 1 Mio.
        if [ "$next" -eq 0 ]; then next=$start; fi
        printf '%s %s %s\n' "$number" "$next" "$small" >>"$work/small"
        next=$(((next + small + 2047) / 2048 * 2048))
        done=$((done + 1))
        ntl_progress $((done * 100 / total))
    done <"$work/parts"
    awk 'NR == FNR { size[$1] = $3; next } /^\/dev\/sda/ { number = $1; sub(/^\/dev\/sda/, "", number); sub(/size= *[0-9]+/, "size=" sprintf("%12d", size[number])) } { print }' \
        "$work/small" "$folder/d1.partitions" >"$folder/d1.shrunken.partitions"
    awk 'NR == FNR { start[$1] = $2; next } /^\/dev\/sda/ { number = $1; sub(/^\/dev\/sda/, "", number); sub(/start= *[0-9]+/, "start=" sprintf("%12d", start[number])) } { print }' \
        "$work/small" "$folder/d1.shrunken.partitions" >"$folder/d1.minimum.partitions"
    # La sauvegarde de sgdisk se fait sur un disque creux qui porte cette table et le secteur d'amorçage.
    truncate -s "$(stat -c %s -- "$disk")" -- "$work/table"
    head -c 440 -- "$disk" | dd of="$work/table" conv=notrunc status=none
    sfdisk --quiet --no-reread --no-tell-kernel -- "$work/table" <"$folder/d1.minimum.partitions"
    sgdisk -b "$folder/d1.mbr" -- "$work/table" >/dev/null
}

# ntl_fog_shrink PÉRIPHÉRIQUE SYSTÈME_DE_FICHIERS SECTEURS : NTL_SMALL reçoit les secteurs nécessaires.
ntl_fog_shrink() {
    local device=$1 sectors=$3 bytes slack log=$NTL_SESSION/tmp/fog-shrink
    NTL_SMALL=$sectors
    case $2 in
        extfs)
            e2fsck -fp "$device" >"$log" 2>&1 || [ $? -lt 4 ] || { cat -- "$log" >&2; return 1; }
            resize2fs -M "$device" >"$log" 2>&1 || { cat -- "$log" >&2; return 1; }
            bytes=$(dumpe2fs -h "$device" 2>/dev/null | awk -F: '/^Block count/ { count = $2 } /^Block size/ { size = $2 } END { printf "%.0f", count * size }')
            # Place de travail pour e2fsck et resize2fs, comme FOS.
            NTL_SMALL=$(((bytes + bytes / 20) / 512))
            ;;
        ntfs)
            ntfsresize -fiP "$device" >"$log" 2>&1 || { ntl_warn "Volume NTFS gardé à sa taille : $(tail -n 1 "$log")"; return 0; }
            bytes=$(sed -nE 's/.*[Yy]ou might resize at +([0-9]+) .*/\1/p' "$log")
            slack=$((bytes / 20))
            if [ "$slack" -lt $((500 * 1048576)) ]; then slack=$((500 * 1048576)); fi
            # Une réduction trop forte peut échouer faute de place pour déplacer les fichiers : la marge est doublée.
            while [ $((bytes + slack)) -lt $((sectors * 512)) ]; do
                # -f deux fois : aucune question.
                if ntfsresize -f -f -s $(((bytes + slack) / 1024))k "$device" >"$log" 2>&1; then
                    NTL_SMALL=$((((bytes + slack) / 1024 * 1024 + 1048575) / 512))
                    break
                fi
                slack=$((slack * 2))
            done
            if [ "$NTL_SMALL" = "$sectors" ]; then ntl_warn "Volume NTFS gardé à sa taille : $(tail -n 1 "$log")"; fi
            ntfsfix -b -d "$device" >/dev/null 2>&1 || true
            ;;
        *) ;;   # FOS les étire, mais ils ne se réduisent pas hors ligne
    esac
    NTL_SMALL=$(((NTL_SMALL + 2047) / 2048 * 2048))
    if [ "$NTL_SMALL" -gt "$sectors" ]; then NTL_SMALL=$sectors; fi
    rm -f -- "$log"
}

# Octets copiés par le dernier partclone, d'après son journal : « Space in use:   7.9 GB = 1927168 Blocks », « Block size:   4096 Byte ».
ntl_fog_used() {
    awk '/^Space in use:/ { for (i = 2; i <= NF; i++) if ($i ~ /^Blocks?$/) blocks = $(i - 1) } /^Block size:/ { size = $3 } END { printf "%.0f:", blocks * size }' "$NTL_SESSION/tmp/partclone.log"
}

# ntl_fog_save PÉRIPHÉRIQUE SYSTÈME_DE_FICHIERS FICHIER NIVEAU
ntl_fog_save() {
    local options=(-c -s "$1" -O - -q -L "$NTL_SESSION/tmp/partclone.log")
    if [ "$2" = swap ]; then return 0; fi
    # Sans somme de contrôle, comme FOS, qui ne la relit pas ; l'outil brut n'a pas ce réglage.
    if [ "$2" != imager ]; then options+=(-a0); fi
    if ! "partclone.$2" "${options[@]}" 2>"$NTL_SESSION/tmp/partclone.err" | zstd -q -T0 --ultra "-$4" -c >"$3"; then
        tail -n 5 -- "$NTL_SESSION/tmp/partclone.log" "$NTL_SESSION/tmp/partclone.err" >&2
        return 1
    fi
}
