# Fonctions de la machine qui construit : la session de NTLike et le script exporté emploient les mêmes.
# À employer dans un espace de montage et de processus privé : tout disparaît avec lui.

# ntl_dirs SESSION PARTAGE : dossiers communs aux étapes. SESSION : disque, effacé à la fin. PARTAGE : étapes et entrées, vu
# dans l'image sous /run/ntlike.
ntl_dirs() { export NTL_SESSION=$1 NTL_SHARE=$2 NTL_ROOT=$1/root; }

ntl_open() {
    mkdir -p -- "$NTL_SESSION/sources" "$NTL_SESSION/tmp" "$NTL_ROOT" "$NTL_SHARE/inputs"
    # Partagé avec sa copie dans l'image : une entrée ajoutée plus tard y apparaît aussi.
    mount --bind -- "$NTL_SHARE" "$NTL_SHARE"
    mount --make-shared -- "$NTL_SHARE"
}

# Chemin Linux d'un chemin de l'ordinateur : fichier envoyé (« paths »), disque Windows (WSL), sinon chemin local.
ntl_path() {
    local path=$1 name sent
    if [ -f "$NTL_SHARE/paths" ]; then
        while IFS=$'\t' read -r name sent; do
            if [ "$name" = "$path" ]; then printf '%s' "$sent"; return; fi
        done <"$NTL_SHARE/paths"
    fi
    path=${path//\\//}
    case $path in
        [A-Za-z]:/*) name=${path%%:*}; printf '/mnt/%s%s' "${name,,}" "${path#?:}" ;;
        *) printf '%s' "$path" ;;
    esac
}

# ntl_input NOM CHEMIN : montre un fichier ou un dossier aux étapes, en lecture seule, sans le copier.
ntl_input() {
    local name=$1 path real target
    path=$(ntl_path "$2")
    real=$NTL_SESSION/sources/$name target=$NTL_SHARE/inputs/$name
    [ -e "$path" ] || { printf 'Introuvable : %s\n' "$2" >&2; return 1; }
    if [ -d "$path" ]; then mkdir -p -- "$real" "$target"; else : >"$real"; : >"$target"; fi
    mount --bind -- "$path" "$real"
    mount -o remount,bind,ro -- "$real"
    mount --bind -- "$real" "$target"
}

# Prépare $NTL_ROOT pour y lancer des programmes, sans rien écrire dans l'image.
ntl_enter_root() {
    local name
    for name in dev proc sys run tmp; do mkdir -p -- "$NTL_ROOT/$name"; done
    mount --rbind /dev "$NTL_ROOT/dev"
    mount -t proc proc "$NTL_ROOT/proc"
    mount -t sysfs -o ro sysfs "$NTL_ROOT/sys"
    mount -t tmpfs -o mode=0755 tmpfs "$NTL_ROOT/run"
    mount --bind -- "$NTL_SESSION/tmp" "$NTL_ROOT/tmp"
    chmod 1777 "$NTL_ROOT/tmp"
    mkdir -p -- "$NTL_ROOT/run/ntlike" "$NTL_ROOT/run/systemd/resolve" "$NTL_ROOT/run/lock"
    mount --rbind -- "$NTL_SHARE" "$NTL_ROOT/run/ntlike"
    # /etc/resolv.conf est un lien vers /run sur la plupart des systèmes : il suffit de remplir /run.
    cp -L /etc/resolv.conf "$NTL_ROOT/run/systemd/resolve/stub-resolv.conf" 2>/dev/null || true
    if [ -x "$NTL_ROOT/usr/bin/dpkg" ] && [ ! -e "$NTL_ROOT/usr/sbin/policy-rc.d" ]; then
        # Aucun service ne démarre pendant la construction.
        printf '#!/bin/sh\nexit 101\n' >"$NTL_ROOT/usr/sbin/policy-rc.d"
        chmod 0755 "$NTL_ROOT/usr/sbin/policy-rc.d"
        : >"$NTL_SESSION/policy"
    fi
}

ntl_leave_root() {
    if [ -e "$NTL_SESSION/policy" ]; then rm -f -- "$NTL_ROOT/usr/sbin/policy-rc.d" "$NTL_SESSION/policy"; fi
    local name
    for name in tmp run sys proc dev; do umount -R -l -- "$NTL_ROOT/$name"; done
}

# ntl_open_layers IMAGE DÉCALAGE:TAILLE… : empile les couches squashfs lues dans l'image, la dernière au-dessus.
ntl_open_layers() {
    local image=$1 part index=0 lower=''
    shift
    for part in "$@"; do
        index=$((index + 1))
        mkdir -p -- "$NTL_SESSION/layers/$index"
        mount -t squashfs -o "loop,ro,offset=${part%%:*},sizelimit=${part##*:}" -- "$image" "$NTL_SESSION/layers/$index"
        lower=$NTL_SESSION/layers/$index${lower:+:$lower}
    done
    mkdir -p -- "$NTL_SESSION/upper" "$NTL_SESSION/work"
    mount -t overlay overlay -o "lowerdir=$lower,upperdir=$NTL_SESSION/upper,workdir=$NTL_SESSION/work" "$NTL_ROOT"
    ntl_enter_root
}

# ntl_pack DOSSIER FICHIER COMPRESSION : squashfs avec progression.
ntl_pack() {
    mkdir -p -- "$(dirname -- "$2")"
    rm -f -- "$2"
    mksquashfs "$1" "$2" -comp "$3" -noappend -percentage | while IFS= read -r percent; do ntl_progress "$percent"; done
}

# ntl_run host|root ÉTAPE : exécute ÉTAPE.sh du partage ; l'entrée standard porte ses secrets.
ntl_run() {
    if [ "$1" = root ]; then
        env -i PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin HOME=/root LANG=C.UTF-8 TERM=dumb \
            DEBIAN_FRONTEND=noninteractive NTL_DIR=/run/ntlike NTL_TARGET= \
            chroot "$NTL_ROOT" /bin/bash "/run/ntlike/$2.sh"
    else
        NTL_DIR=$NTL_SHARE NTL_TARGET=$NTL_ROOT bash "$NTL_SHARE/$2.sh"
    fi
}
