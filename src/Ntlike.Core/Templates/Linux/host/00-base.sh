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
ntl_dirs() {
    export NTL_SESSION=$1 NTL_SHARE=$2 NTL_ROOT=$1/root NTL_OUT=$1/outputs NTL_CACHE=${NTLIKE_CACHE:-$(dirname -- "$1")/cache}
    ntl_proxy
}

# Mandataire déclaré par ce système, si NTLike n'en donne pas : l'étape démarre sans aucune variable.
ntl_proxy() {
    local name value
    if [ -n "${http_proxy:-}${https_proxy:-}" ] || [ ! -r /etc/environment ]; then return 0; fi
    while IFS='=' read -r name value; do
        name=${name#export } name=${name,,} value=${value%$'\r'}
        value=${value#[\"\']} value=${value%[\"\']}
        case $name in http_proxy | https_proxy | no_proxy) if [ -n "$value" ]; then export "$name=$value"; fi ;; esac
    done </etc/environment
}

ntl_open() {
    mkdir -p -- "$NTL_SESSION/sources" "$NTL_SESSION/stays" "$NTL_SESSION/tmp" "$NTL_ROOT" "$NTL_OUT" "$NTL_CACHE" "$NTL_SHARE/inputs" "$NTL_SHARE/outputs"
    # Partagé avec sa copie dans l'image : une entrée ajoutée plus tard y apparaît aussi.
    mount --bind -- "$NTL_SHARE" "$NTL_SHARE"
    mount --make-shared -- "$NTL_SHARE"
    mount --bind -- "$NTL_OUT" "$NTL_SHARE/outputs"
}

# ntl_trim_cache OCTETS : retire du cache les fichiers les moins récemment employés, jusqu'à cette taille ; vide : aucune limite.
ntl_trim_cache() {
    local limit=$1 total size path
    if [ -z "$limit" ]; then return 0; fi
    total=$(du -s -B1 -- "$NTL_CACHE" | cut -f1)
    if [ "$total" -le "$limit" ]; then return 0; fi
    while IFS=' ' read -r -d '' _ size path; do
        if [ "$total" -le "$limit" ]; then break; fi
        rm -f -- "$path"
        total=$((total - size * 512))
    done < <(find "$NTL_CACHE" -xdev -type f -printf '%A@ %C@ %b %p\0' |
        awk 'BEGIN { RS = ORS = "\0" } { used = $1 > $2 ? $1 : $2; sub(/^[^ ]+ [^ ]+ /, ""); print used " " $0 }' | sort -z -n)
    find "$NTL_CACHE" -mindepth 1 -xdev -type d -empty -delete
}

# ntl_give CHEMIN : résultat remis au compte qui a lancé NTLike par sudo.
ntl_give() { if [ -n "${NTLIKE_OWNER:-}" ] && [ -e "$1" ]; then chown -R -h -- "$NTLIKE_OWNER" "$1"; fi; }

# ntl_drive SOURCE DOSSIER : disque ou partage de Windows que WSL n'a pas monté de lui-même (clé USB, disque réseau, partage UNC).
ntl_drive() {
    if mountpoint -q -- "$2"; then return 0; fi
    mkdir -p -- "$2" && mount -t drvfs -- "$1" "$2"
}

# Chemin Linux d'un chemin de l'ordinateur : fichier envoyé (« paths »), dossier remplacé (« maps »), disque ou partage Windows (WSL),
# sinon chemin local.
ntl_path() {
    local path=$1 name sent share wsl=''
    if [ -f "$NTL_SHARE/paths" ]; then
        while IFS=$'\t' read -r name sent; do
            if [ "$name" = "$path" ]; then printf '%s' "$sent"; return; fi
        done <"$NTL_SHARE/paths"
    fi
    path=${path//\\//}
    if [ -f "$NTL_SHARE/maps" ]; then
        while IFS=$'\t' read -r name sent; do
            name=${name//\\//} name=${name%/} share=${path,,}
            if [ "$share" = "${name,,}" ] || [[ $share == "${name,,}"/* ]]; then printf '%s%s' "${sent%/}" "${path:${#name}}"; return; fi
        done <"$NTL_SHARE/maps"
    fi
    if [[ $(</proc/sys/kernel/osrelease) == *[Mm]icrosoft* ]]; then wsl=1; fi
    case $path in
        [A-Za-z]:*)
            name=${path:0:1}
            sent=/mnt/${name,,}
            if [ -n "$wsl" ] && ! mountpoint -q -- "$sent"; then
                sent=$NTL_SESSION/drives/${name,,}
                ntl_drive "${name^^}:" "$sent" >&2 || return
            fi
            printf '%s%s' "$sent" "${path:2}"
            ;;
        //[!/]*/?*)
            if [ -z "$wsl" ]; then printf '%s' "$path"; return; fi
            name=${path#//} share=${name#*/}
            share=${name%%/*}/${share%%/*}
            sent=$NTL_SESSION/drives/$(printf '%s' "${share,,}" | tr -c '[:alnum:].-' _)
            ntl_drive "\\\\${share//\//\\}" "$sent" >&2 || return
            printf '%s%s' "$sent" "${path:$((${#share} + 2))}"
            ;;
        *) printf '%s' "$path" ;;
    esac
}

# ntl_input [--stay] NOM CHEMIN : montre un fichier ou un dossier à l'étape, en lecture seule, sans le copier ; « --stay » : aux suivantes aussi.
ntl_input() {
    local stay='' name path real target
    if [ "$1" = --stay ]; then stay=1; shift; fi
    name=$1
    path=$(ntl_path "$2")
    real=$NTL_SESSION/sources/$name target=$NTL_SHARE/inputs/$name
    [ -e "$path" ] || { printf 'Introuvable : %s\n' "$2" >&2; return 1; }
    ntl_drop_input "$name"
    if [ -d "$path" ]; then mkdir -p -- "$real" "$target"; else : >"$real"; : >"$target"; fi
    mount --bind -- "$path" "$real"
    mount -o remount,bind,ro -- "$real"
    mount --bind -- "$real" "$target"
    if [ -n "$stay" ]; then : >"$NTL_SESSION/stays/$name"; fi
}

# ntl_drop_input NOM : le nom peut resservir, pour un fichier comme pour un dossier.
ntl_drop_input() {
    local path
    for path in "$NTL_SHARE/inputs/$1" "$NTL_SESSION/sources/$1"; do
        while mountpoint -q -- "$path"; do umount -l -- "$path"; done
        if [ -d "$path" ]; then rmdir -- "$path"; else rm -f -- "$path"; fi
    done
    rm -f -- "$NTL_SESSION/stays/$1"
}

ntl_drop_inputs() {
    local name
    while IFS= read -r -d '' name; do
        if [ ! -e "$NTL_SESSION/stays/$name" ]; then ntl_drop_input "$name"; fi
    done < <(find "$NTL_SHARE/inputs" -mindepth 1 -maxdepth 1 -printf '%f\0')
}

# ntl_run host|root|own ÉTAPE : exécute ÉTAPE.sh du partage ; l'entrée standard porte ses secrets. « own » : dans l'image, sans les fichiers
# de la construction (ntl_lend_files), pour une étape qui change ceux de l'image.
ntl_run() {
    local code=0
    ntl_take_back   # étape précédente tuée
    if [ "$1" = root ]; then ntl_lend_files; fi
    ntl_run_step "$@" || code=$?
    if [ "$1" != host ]; then ntl_take_back; fi
    ntl_drop_inputs
    return "$code"
}

ntl_run_step() {
    if [ "$1" != host ]; then
        ntl_in_root /bin/bash "/run/ntlike/$2.sh"
    else
        NTL_MOMENT=image NTL_DIR=$NTL_SHARE NTL_TARGET=$NTL_ROOT bash "$NTL_SHARE/$2.sh"
    fi
}

# ntl_in_root COMMANDE… : dans l'image, avec les seules variables d'une étape. Celles d'une étape de cette machine (NTL_TARGET, NTL_DIR) y
# désigneraient d'autres dossiers.
ntl_in_root() {
    env -i PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/run/ntlike/bin HOME=/root LANG=C.UTF-8 TERM=dumb \
        NTL_MOMENT=image NTL_DIR=/run/ntlike NTL_OUT=/run/ntlike/outputs NTL_TARGET= \
        DEBIAN_FRONTEND=noninteractive DEBCONF_NONINTERACTIVE_SEEN=true DPKG_FORCE=unsafe-io,confdef,confold \
        INITRD=No NEEDRESTART_SUSPEND=1 SYSTEMD_OFFLINE=1 PYTHONDONTWRITEBYTECODE=1 \
        ${http_proxy:+http_proxy="$http_proxy"} ${https_proxy:+https_proxy="$https_proxy"} ${no_proxy:+no_proxy="$no_proxy"} \
        chroot "$NTL_ROOT" "$@"
}
