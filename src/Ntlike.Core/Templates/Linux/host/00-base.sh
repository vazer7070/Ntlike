# Fonctions de la machine qui construit : la session de NTLike et le script exporté emploient les mêmes.
# À employer dans un espace de montage et de processus privé : tout disparaît avec lui.
#
# NTL_SESSION : dossier de la session, sur le disque, effacé à la fin.
# NTL_SHARE   : étapes et entrées, vues dans l'image sous /run/ntlike.
# NTL_ROOT    : racine de l'image ouverte.
# NTL_OUT     : résultats des étapes, vus dans l'image sous /run/ntlike/outputs. Ce qu'une étape écrit sous $NTL_OUT/media rejoint
#               l'ISO au même chemin.
# NTL_CACHE   : téléchargements gardés d'une session à l'autre.

# ntl_dirs SESSION PARTAGE
ntl_dirs() { export NTL_SESSION=$1 NTL_SHARE=$2 NTL_ROOT=$1/root NTL_OUT=$1/outputs NTL_CACHE=${NTLIKE_CACHE:-$(dirname -- "$1")/cache}; }

ntl_open() {
    mkdir -p -- "$NTL_SESSION/sources" "$NTL_SESSION/tmp" "$NTL_ROOT" "$NTL_OUT" "$NTL_CACHE" "$NTL_SHARE/inputs" "$NTL_SHARE/outputs"
    # Partagé avec sa copie dans l'image : une entrée ajoutée plus tard y apparaît aussi.
    mount --bind -- "$NTL_SHARE" "$NTL_SHARE"
    mount --make-shared -- "$NTL_SHARE"
    mount --bind -- "$NTL_OUT" "$NTL_SHARE/outputs"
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

# ntl_run host|root ÉTAPE : exécute ÉTAPE.sh du partage ; l'entrée standard porte ses secrets.
ntl_run() {
    if [ "$1" = root ]; then
        env -i PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin HOME=/root LANG=C.UTF-8 TERM=dumb \
            NTL_MOMENT=image NTL_DIR=/run/ntlike NTL_OUT=/run/ntlike/outputs NTL_TARGET= \
            DEBIAN_FRONTEND=noninteractive DEBCONF_NONINTERACTIVE_SEEN=true DPKG_FORCE=unsafe-io,confdef,confold \
            INITRD=No NEEDRESTART_SUSPEND=1 SYSTEMD_OFFLINE=1 PYTHONDONTWRITEBYTECODE=1 \
            ${http_proxy:+http_proxy="$http_proxy"} ${https_proxy:+https_proxy="$https_proxy"} ${no_proxy:+no_proxy="$no_proxy"} \
            chroot "$NTL_ROOT" /bin/bash "/run/ntlike/$2.sh"
    else
        NTL_MOMENT=image NTL_DIR=$NTL_SHARE NTL_TARGET=$NTL_ROOT bash "$NTL_SHARE/$2.sh"
    fi
}
