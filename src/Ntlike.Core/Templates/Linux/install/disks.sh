# Choix des disques sur le poste, par les règles de linux.install.disk. Lu par le bash des installeurs de Fedora, de Red Hat, d'openSUSE et d'Arch.

# ntl_disks : « taille plateaux chemin » de chaque disque, du plus petit au plus grand. Le support d'installation, monté, n'en est pas.
ntl_disks() {
    local name size rota ro type
    lsblk -dnbpr -o NAME,SIZE,ROTA,RO,TYPE 2>/dev/null | while read -r name size rota ro type; do
        if [ "$type" != disk ] || [ "$ro" != 0 ] || [ "${size:-0}" = 0 ]; then continue; fi
        case $name in /dev/zram* | /dev/ram* | /dev/fd* | /dev/nbd*) continue ;; esac
        case $(lsblk -nr -o MOUNTPOINT "$name" 2>/dev/null) in */*) continue ;; esac
        printf '%s %s %s\n' "$size" "$rota" "$name"
    done | sort -n
}

# ntl_disk_names CHEMIN : liens du disque, un par ligne ; ntl_disk_labels CHEMIN : modèle et numéro de série.
ntl_disk_names() { printf '%s\n' "$1"; udevadm info -q symlink --root -n "$1" 2>/dev/null | tr ' ' '\n'; }
ntl_disk_labels() { udevadm info -q property -n "$1" 2>/dev/null | sed -nE 's/^ID_(SERIAL|SERIAL_SHORT|MODEL)=//p'; lsblk -dn -o MODEL "$1" 2>/dev/null; lsblk -dn -o SERIAL "$1" 2>/dev/null; }

# ntl_disk_is MOTIF : vrai si une ligne lue convient.
ntl_disk_is() {
    local text found=1
    while read -r text; do
        # shellcheck disable=SC2254
        case $text in $1) found=0 ;; esac
    done
    return $found
}

# ntl_disk_choose largest|smallest|ssd|hdd|first|path|name [MOTIF] : ajoute un disque à $NTL_DISKS ; rien si aucun ne convient.
NTL_DISKS=''
ntl_disk_choose() {
    local size rota name found='' list
    if [ "$1" = path ] && [ -b "$2" ]; then
        found=$(readlink -f "$2")
    else
        list=$(ntl_disks)
        case $1 in first | path | name) list=$(printf '%s\n' "$list" | sort -k 3,3V) ;; esac
        while read -r size rota name; do
            if [ -z "$name" ]; then continue; fi
            case " $NTL_DISKS " in *" $name "*) continue ;; esac
            case $1 in
                ssd) [ "$rota" = 0 ] || continue ;;
                hdd) [ "$rota" = 1 ] || continue ;;
                path) ntl_disk_names "$name" | ntl_disk_is "$2" || continue ;;
                name) ntl_disk_labels "$name" | ntl_disk_is "$2" || continue ;;
            esac
            found=$name
            case $1 in smallest | first | path | name) break ;; esac
        done <<<"$list"
    fi
    if [ -n "$found" ]; then NTL_DISKS="${NTL_DISKS:+$NTL_DISKS }$found"; else echo "Aucun disque pour la règle « $* »."; fi
}

# ntl_disk_part DISQUE NUMÉRO : chemin d'une partition.
ntl_disk_part() { case $1 in *[0-9]) echo "$1p$2" ;; *) echo "$1$2" ;; esac; }

# ntl_disk_type DISQUE TYPE… : première partition GPT de l'un de ces types.
ntl_disk_type() { lsblk -nrp -o NAME,PARTTYPE "$1" 2>/dev/null | awk -v types=" ${*:2} " 'index(types, " " tolower($2) " ") && $2 != "" && !found++ { print $1 }'; }

# ntl_disk_fill DISQUE… : remplit chaque disque de données aléatoires.
ntl_disk_fill() {
    local disk
    for disk in "$@"; do
        cryptsetup open --batch-mode --type plain --cipher aes-xts-plain64 --key-size 256 --key-file /dev/urandom "$disk" ntlike-fill || continue
        # S'arrête à la fin du disque, avec une erreur qui n'en est pas une.
        dd if=/dev/zero of=/dev/mapper/ntlike-fill bs=4M oflag=direct 2>/dev/null
        cryptsetup close ntlike-fill
    done
}
