# Couches squashfs d'une image live.

# Une couche s'écrit DÉCALAGE:TAILLE:FORMAT:CHEMIN. FORMAT : squashfs (défaut), erofs, filesystem ou directory ; CHEMIN sert quand la source
# est le dossier où l'image a été extraite. « @CHEMIN » : une couche déjà refaite, prise dans $NTL_SESSION/media.

# ntl_mount_layer SOURCE COUCHE DOSSIER : monte une couche en lecture seule, sans l'extraire.
ntl_mount_layer() {
    local source=$1 offset size format path device
    IFS=: read -r offset size format path <<<"$2"
    mkdir -p -- "$3"
    if [ "${2:0:1}" = @ ]; then mount -t squashfs -o loop,ro -- "$NTL_SESSION/media/${2:1}" "$3"; return; fi
    if [ "$format" = directory ]; then
        mount --bind -- "$source" "$3"
        mount -o remount,bind,ro -- "$3"
        return
    fi
    if [ "$format" = filesystem ]; then format=auto; fi
    if [ -d "$source" ]; then mount -t "${format:-squashfs}" -o loop,ro -- "$source/$path" "$3"; return; fi
    # Sans « sizelimit », la deuxième couche serait refusée.
    if mount -t "${format:-squashfs}" -o "loop,ro,offset=$offset,sizelimit=$size" -- "$source" "$3" 2>/dev/null; then return 0; fi
    # Refusé quand l'image est déjà montée ailleurs : périphérique fait à la main, rendu de lui-même au démontage.
    device=$(losetup --find --show --read-only --offset "$offset" --sizelimit "$size" -- "$source")
    if mount -t "${format:-squashfs}" -o ro -- "$device" "$3"; then losetup -d "$device"; return 0; fi
    losetup -d "$device"
    ntl_fail "Couche illisible : ${path:-$2}"
}

# ntl_mount_inner DOSSIER NOTE : le système d'une image live de Fedora ou de Red Hat est souvent un disque ext4 rangé dans le squashfs ; il prend
# sa place. NOTE reçoit « fichier octets nom », pour le refaire de même.
ntl_mount_inner() {
    local file
    for file in "$1"/LiveOS/rootfs.img "$1"/LiveOS/ext3fs.img; do
        [ -f "$file" ] || continue
        printf '%s %s %s\n' "${file##*/}" "$(stat -c %s -- "$file")" "$(blkid -p -o value -s LABEL -- "$file" || true)" >"$2"
        # Un journal non rejoué empêcherait la lecture seule.
        mount -o loop,ro -- "$file" "$1" 2>/dev/null || mount -t ext4 -o loop,ro,noload -- "$file" "$1"
        return
    done
}

# ntl_overlay HAUT TRAVAIL BAS DESTINATION : sans ces options, la couche pourrait contenir des dossiers renommés par référence ou des
# fichiers sans contenu.
ntl_overlay() { mount -t overlay overlay -o "lowerdir=$3,upperdir=$1,workdir=$2,redirect_dir=off,metacopy=off,index=off" -- "$4"; }

# ntl_open_layers [--into] SYSTÈME IMAGE COUCHE… : empile les couches de l'image, la dernière au-dessus, et ouvre la racine. Les modifications
# vont dans $NTL_SESSION/SYSTÈME/upper ; avec --into, il contient d'abord la dernière couche, que le résultat remplace.
ntl_open_layers() {
    local source part index=0 lower='' base into=''
    if [ "$1" = --into ]; then into=1; shift; fi
    base=$NTL_SESSION/$1 source=$2
    shift 2
    mkdir -p -- "$base/upper" "$base/work" "$base/merged"
    for part in "$@"; do
        index=$((index + 1))
        if [ -n "$into" ] && [ "$index" -eq $# ]; then
            ntl_mount_layer "$source" "$part" "$base/into"
            cp -a --preserve=all -- "$base/into/." "$base/upper/"
        else
            ntl_mount_layer "$source" "$part" "$base/lower/$index"
            ntl_mount_inner "$base/lower/$index" "$base/inner"
            lower=$base/lower/$index${lower:+:$lower}
        fi
    done
    ntl_layer_format "$source" "${@: -1}" >"$base/format"
    printf '%s' "$lower" >"$base/lowers"
    if [ -z "$into" ]; then
        # Les droits de la racine viennent de la couche du dessus.
        chmod --reference="${lower%%:*}" -- "$base/upper"
        chown --reference="${lower%%:*}" -- "$base/upper"
        touch --reference="${lower%%:*}" -- "$base/upper"
    fi
    ntl_overlay "$base/upper" "$base/work" "$lower" "$NTL_ROOT"
    ntl_enter_root
}

# ntl_layer_format IMAGE COUCHE : compression et taille de bloc d'un squashfs, lues dans son en-tête.
ntl_layer_format() {
    local offset path file=$1 name
    IFS=: read -r offset _ _ path <<<"$2"
    if [ "${2:0:1}" = @ ]; then file=$NTL_SESSION/media/${2:1} offset=0; elif [ -d "$file" ]; then file=$file/$path offset=0; fi
    if [ ! -f "$file" ] || [ "$(dd if="$file" bs=1 skip="$offset" count=4 status=none | tr -d '\0')" != hsqs ]; then echo xz 131072; return; fi
    case $(od -An -tu2 -j $((offset + 20)) -N 2 -- "$file" | tr -d ' ') in 1) name=gzip ;; 3) name=lzo ;; 5) name=lz4 ;; 6) name=zstd ;; *) name=xz ;; esac
    printf '%s %s\n' "$name" "$(od -An -tu4 -j $((offset + 12)) -N 4 -- "$file" | tr -d ' ')"
}

# ntl_close_layers SYSTÈME [--keep-initrd] : ferme la racine et débarrasse « upper » des traces du travail. La pile finie reste montée dans
# $NTL_SESSION/SYSTÈME/merged jusqu'à ntl_drop_layers ; à côté : « size », sa taille une fois installée, et « packages », ses paquets.
ntl_close_layers() {
    local base=$NTL_SESSION/$1 lower file kept=''
    lower=$(<"$base/lowers")
    # Clés faites en posant openssh-server : chaque poste doit créer les siennes. Celles que l'utilisateur a copiées portent un autre nom.
    if grep -qs " root@$(hostname)\$" "$base/upper/etc/ssh"/ssh_host_*_key.pub; then
        ntl_in_root /bin/bash -c '. /run/ntlike/common.sh; ntl_ssh_keys' || ntl_warn "Clés SSH de l'ordinateur laissées dans l'image."
    fi
    if [ -d "$NTL_ROOT/usr/lib/user-setup" ] || [ -d "$NTL_ROOT/usr/lib/ubiquity/user-setup" ]; then
        ntl_in_root /bin/bash -c '. /run/ntlike/common.sh; ntl_identity_live' || ntl_warn 'Utilisateur de la session live : il peut manquer.'
    fi
    ntl_leave_root
    umount -- "$NTL_ROOT"
    ntl_forget_lent "$1"
    ntl_forget "$base/upper"
    # Un initramfs fait pendant le travail alors que l'image n'en a pas serait refait à l'installation.
    for file in "$base"/lower/*/boot/initrd.img-* "$base"/into/boot/initrd.img-*; do if [ -s "$file" ]; then kept=1; fi; done
    if [ -z "$kept" ] && [ "${2:-}" != --keep-initrd ]; then
        for file in "$base/upper/boot"/initrd.img-*; do if [ -f "$file" ]; then rm -f -- "$file"; fi; done
    fi
    ntl_pool_trust "$1"
    ntl_slim_layer "$base/upper" "$lower"
    mount -t overlay overlay -o "ro,lowerdir=$base/upper:$lower" -- "$base/merged"
    ntl_root_size "$base/merged" >"$base/size"
    ntl_root_packages "$base/merged" >"$base/packages"
    if [ -f "$base/merged/var/lib/dpkg/status" ]; then cp -- "$base/merged/var/lib/dpkg/status" "$base/status"; fi
}

# ntl_drop_layers SYSTÈME : démonte ce que ntl_close_layers a laissé monté.
ntl_drop_layers() {
    local layer
    for layer in "$NTL_SESSION/$1/merged" "$NTL_SESSION/$1/into" "$NTL_SESSION/$1/lower"/*; do
        while mountpoint -q -- "$layer"; do umount -- "$layer"; done
    done
}

# ntl_root_size RACINE : octets occupés une fois copiée sur un disque (fichiers arrondis à 4 Kio, liens durs comptés une fois). « du » ne
# compterait que la couche du dessus.
ntl_root_size() {
    find "$1" -printf '%D:%i %s %y\n' |
        awk '$3 == "d" { total += 4096; next } $3 == "f" && !seen[$1]++ { total += int(($2 + 4095) / 4096) * 4096 } END { printf "%.0f\n", total }'
}

# ntl_root_packages RACINE : « paquet<TAB>version » et « snap:nom<TAB>canal<TAB>révision », comme les manifestes d'Ubuntu.
ntl_root_packages() {
    if [ -f "$1/var/lib/dpkg/status" ]; then
        awk '/^Package: / { name = $2; arch = "" } /^Architecture: / { arch = $2 } /^Multi-Arch: same/ { name = name ":" arch } /^Status: / { ok = $4 == "installed" }
            /^Version: / { version = $2 } /^$/ { if (ok) print name "\t" version; ok = 0 } END { if (ok) print name "\t" version }' "$1/var/lib/dpkg/status" | LC_ALL=C sort -t : -k 1,1 -s
    fi
    if [ -f "$1/var/lib/snapd/seed/seed.yaml" ]; then
        awk '{ sub(/^ *-? */, "") } /^name:/ { name = $2 } /^channel:/ { channel = $2 } /^file:/ { rev = $2; sub(/\.snap$/, "", rev); sub(/.*_/, "", rev); print "snap:" name "\t" channel "\t" rev }' \
            "$1/var/lib/snapd/seed/seed.yaml" | LC_ALL=C sort
    fi
}

# ntl_layer_manifest SYSTÈME : différence de paquets avec les couches du dessous, au format des manifestes de l'image.
ntl_layer_manifest() {
    local base=$NTL_SESSION/$1 layer layers
    IFS=: read -ra layers <"$base/lowers" || true
    mkdir -p -- "$base/below/var/lib/dpkg" "$base/below/var/lib/snapd/seed"
    for layer in "${layers[@]}"; do if [ -f "$layer/var/lib/dpkg/status" ]; then cp -- "$layer/var/lib/dpkg/status" "$base/below/var/lib/dpkg/"; break; fi; done
    for layer in "${layers[@]}"; do if [ -f "$layer/var/lib/snapd/seed/seed.yaml" ]; then cp -- "$layer/var/lib/snapd/seed/seed.yaml" "$base/below/var/lib/snapd/seed/"; break; fi; done
    ntl_root_packages "$base/below" >"$base/packages.below"
    diff -U0 --label below --label "$1" "$base/packages.below" "$base/packages" || [ $? -eq 1 ]
}

# ntl_slim_layer HAUT BAS[:BAS…] : retire d'une couche les fichiers réécrits à l'identique. Les dossiers restent ; un « .py » dont la date
# change aussi, car le « .pyc » voisin la contient.
ntl_slim_layer() {
    python3 -I - "$1" "$2" <<'PY'
import filecmp, os, stat, sys
upper, lowers = sys.argv[1], sys.argv[2].split(':')

def attributes(path):
    try: names = os.listxattr(path, follow_symlinks=False)
    except OSError: return {}
    return {n: os.getxattr(path, n, follow_symlinks=False) for n in names if not n.startswith('trusted.overlay.')}

def is_opaque(path):
    try: return os.getxattr(path, 'trusted.overlay.opaque', follow_symlinks=False) == b'y'
    except OSError: return False

def below(relative):
    parts = relative.split('/')
    for lower in lowers:
        path = lower
        for i, part in enumerate(parts):
            path = os.path.join(path, part)
            try: info = os.lstat(path)
            except OSError: break
            if stat.S_ISCHR(info.st_mode) and info.st_rdev == 0: return None
            if i < len(parts) - 1:
                if not stat.S_ISDIR(info.st_mode): return None
        else: return path, info
        # Un dossier opaque de cette couche masque les suivantes.
        path = lower
        for part in parts[:-1]:
            path = os.path.join(path, part)
            if os.path.isdir(path) and is_opaque(path): return None
    return None

for folder, folders, files in os.walk(upper):
    if folder != upper and is_opaque(folder):
        folders[:] = []
        continue
    for name in files:
        path = os.path.join(folder, name)
        info = os.lstat(path)
        if stat.S_ISCHR(info.st_mode): continue
        found = below(os.path.relpath(path, upper))
        if not found: continue
        other, old = found
        if (info.st_mode, info.st_uid, info.st_gid) != (old.st_mode, old.st_uid, old.st_gid) or attributes(path) != attributes(other): continue
        if name.endswith('.py') and int(info.st_mtime) != int(old.st_mtime): continue
        if stat.S_ISLNK(info.st_mode): same = os.readlink(path) == os.readlink(other)
        elif stat.S_ISREG(info.st_mode): same = info.st_size == old.st_size and filecmp.cmp(path, other, shallow=False)
        else: continue
        if same: os.unlink(path)
PY
}

# ntl_forget DOSSIER : efface d'une couche les traces du travail (caches, journaux, identité de la machine). Dans la couche, et non dans
# la racine ouverte : la version de la couche du dessous redevient visible, au lieu d'être retirée.
ntl_forget() {
    local name file
    # Les journaux, mais pas leurs dossiers : certains services ne démarrent pas sans le leur (/var/log/nginx).
    if [ -d "$1/var/log" ]; then find "$1/var/log" -type f -delete; fi
    while IFS= read -r name; do
        for file in "$1"/$name; do
            if [ -e "$file" ] || [ -L "$file" ]; then rm -rf --one-file-system -- "$file"; fi
        done
    done <<'NAMES'
var/lib/apt/lists
var/lib/apt/periodic
var/cache/apt
var/cache/dnf
var/cache/libdnf5
var/cache/yum
var/cache/zypp
var/cache/pacman/pkg
var/cache/man
var/cache/debconf/*-old
var/lib/dpkg/*-old
var/lib/dpkg/lock*
var/lib/dpkg/triggers/Lock
var/lib/man-db/auto-update
var/lib/update-notifier/updates-available
var/lib/update-notifier/dpkg-run-stamp
usr/share/info/dir.old
var/lib/systemd/random-seed
var/lib/dbus/machine-id
var/tmp
tmp
run
dev
proc
sys
etc/passwd-
etc/shadow-
etc/group-
etc/gshadow-
etc/subuid-
etc/subgid-
etc/.pwd.lock
etc/machine-id
root/.bash_history
root/.cache
cdrom
NAMES
}

# ntl_squash DOSSIER SORTIE COMPRESSION BLOC [OPTION…] : capacités, propriétaires et dossiers opaques sont gardés.
ntl_squash() {
    local source=$1 output=$2 name=$3 block=$4 options=()
    shift 4
    if [ "$name" = zstd ]; then options=(-Xcompression-level 15); fi
    mkdir -p -- "$(dirname -- "$output")"
    rm -f -- "$output"
    mksquashfs "$source" "$output" -comp "$name" -b "$block" -noappend -percentage -xattrs \
        -xattrs-exclude '^trusted\.overlay\.(impure|origin|uuid|nlink|upper)$' "${options[@]}" "$@" | while IFS= read -r percent; do ntl_progress "$percent"; done
}

# ntl_pack SYSTÈME DOSSIER SORTIE COMPRESSION [OPTION…] ; COMPRESSION « same » : celle de l'image.
ntl_pack() {
    local name block source=$2 output=$3 wanted=$4
    read -r name block <"$NTL_SESSION/$1/format"
    if [ "$wanted" != same ]; then name=$wanted; fi
    shift 4
    ntl_squash "$source" "$output" "$name" "$block" "$@"
}

# ntl_pack_layer SYSTÈME COMPRESSION : paquette les modifications dans $NTL_SESSION/layers/SYSTÈME.squashfs.
ntl_pack_layer() { ntl_pack "$1" "$NTL_SESSION/$1/upper" "$NTL_SESSION/layers/$1.squashfs" "$2"; }

# ntl_pack_root SYSTÈME COMPRESSION : paquette tout le système, couches du dessous comprises, au même endroit.
ntl_pack_root() { ntl_pack "$1" "$NTL_SESSION/$1/merged" "$NTL_SESSION/layers/$1.squashfs" "$2"; }

# ntl_deliver_layers IMAGE DOSSIER : copie les couches paquetées dans le dossier de sortie.
ntl_deliver_layers() {
    local file
    mkdir -p -- "$2"
    for file in "$NTL_SESSION"/layers/*.squashfs; do ntl_keep_source "$1" "$2/${file##*/}"; done
    cp -- "$NTL_SESSION"/layers/*.squashfs "$2/"
}
