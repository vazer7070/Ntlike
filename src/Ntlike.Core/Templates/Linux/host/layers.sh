# Couches squashfs d'une image live.

# ntl_open_layers SYSTÈME IMAGE DÉCALAGE:TAILLE… : empile les couches lues dans l'image, la dernière au-dessus, et ouvre la racine.
# Les modifications vont dans $NTL_SESSION/SYSTÈME/upper.
ntl_open_layers() {
    local image=$2 part index=0 lower='' base=$NTL_SESSION/$1
    shift 2
    for part in "$@"; do
        index=$((index + 1))
        mkdir -p -- "$base/lower/$index"
        # Sans « sizelimit », la deuxième couche serait refusée.
        mount -t squashfs -o "loop,ro,offset=${part%%:*},sizelimit=${part##*:}" -- "$image" "$base/lower/$index"
        lower=$base/lower/$index${lower:+:$lower}
    done
    mkdir -p -- "$base/upper" "$base/work"
    # Les droits de la racine viennent de la couche du dessus.
    chmod --reference="$base/lower/$index" -- "$base/upper"
    chown --reference="$base/lower/$index" -- "$base/upper"
    # Sans ces options, la couche pourrait contenir des dossiers renommés par référence ou des fichiers sans contenu.
    mount -t overlay overlay -o "lowerdir=$lower,upperdir=$base/upper,workdir=$base/work,redirect_dir=off,metacopy=off,index=off" "$NTL_ROOT"
    ntl_enter_root
}

# ntl_close_layers SYSTÈME : ferme la racine et démonte ses couches ; « upper », débarrassé des traces du travail, reste.
ntl_close_layers() {
    local layer
    ntl_leave_root
    umount -- "$NTL_ROOT"
    ntl_forget_lent "$1"
    for layer in "$NTL_SESSION/$1/lower"/*; do umount -- "$layer"; done
    ntl_forget "$NTL_SESSION/$1/upper"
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

# ntl_pack_layer SYSTÈME COMPRESSION : paquette les modifications dans $NTL_SESSION/layers/SYSTÈME.squashfs.
ntl_pack_layer() {
    mkdir -p -- "$NTL_SESSION/layers"
    rm -f -- "$NTL_SESSION/layers/$1.squashfs"
    mksquashfs "$NTL_SESSION/$1/upper" "$NTL_SESSION/layers/$1.squashfs" -comp "$2" -b 131072 -noappend -percentage -xattrs \
        -xattrs-exclude '^trusted\.overlay\.(impure|origin|uuid|nlink|upper)$' | while IFS= read -r percent; do ntl_progress "$percent"; done
}
