# Unités systemd. « user/NOM » désigne une unité des sessions. Certaines racines n'ont pas systemctl : les liens sont alors faits à la main.

ntl_service_folders() {
    local folder folders=()
    for folder in /etc/systemd /usr/local/lib/systemd /usr/lib/systemd /lib/systemd; do
        if [ -d "$NTL_TARGET$folder/$1" ]; then folders+=("$folder/$1"); fi
    done
    # D'un seul coup : qui les lit peut s'arrêter au premier.
    if [ ${#folders[@]} -gt 0 ]; then printf '%s\n' "${folders[@]}"; fi
}

# ntl_service_find NOM : unités connues qui répondent au nom ou au motif, une par ligne, avec leur portée.
ntl_service_find() {
    local scope=system prefix='' name=$1 folder path
    if [[ $name == user/* ]]; then scope=user prefix=user/ name=${name#user/}; fi
    case $name in
        *.service | *.socket | *.timer | *.target | *.path | *.mount | *.automount | *.swap | *.slice | *.scope | *.device) ;;
        # Un motif sans genre désigne tous les genres.
        *[*?]*) ;;
        *) name+=.service ;;
    esac
    if [[ $name != *[*?]* ]]; then
        while read -r folder; do
            if [ -e "$NTL_TARGET$folder/$name" ] || [ -L "$NTL_TARGET$folder/$name" ]; then printf '%s\n' "$prefix$name"; return 0; fi
            if [[ $name == *@?*.* ]] && [ -e "$NTL_TARGET$folder/${name%%@*}@.${name##*.}" ]; then printf '%s\n' "$prefix$name"; return 0; fi
        done < <(ntl_service_folders "$scope")
        if [ "$scope" = system ] && [ "${name%.service}" != "$name" ] && [ -x "$NTL_TARGET/etc/init.d/${name%.service}" ]; then printf '%s\n' "$name"; fi
        return 0
    fi
    while read -r folder; do
        for path in "$NTL_TARGET$folder"/*; do
            path=${path##*/}
            # shellcheck disable=SC2053
            if [[ $path == $name && $path == *.* ]] && [[ $path != *.wants && $path != *.requires && $path != *.d ]]; then printf '%s\n' "$prefix$path"; fi
        done
    done < <(ntl_service_folders "$scope") | sort -u
}

# ntl_service_apply enable|disable|mask|unmask NOM… : noms ou motifs.
ntl_service_apply() {
    local verb=$1 pattern names name quiet absent=() stopped=()
    shift
    for pattern in "$@"; do
        names=$(ntl_service_find "$pattern")
        if [ -z "$names" ] && [[ $verb == *mask && $pattern != *[*?]* ]]; then names=$pattern; fi
        if [ -z "$names" ]; then absent+=("$pattern"); continue; fi
        # Un motif atteint aussi des unités que d'autres démarrent : seules celles nommées une à une le signalent.
        if [[ $pattern == *[*?]* ]]; then quiet=discret; else quiet=''; fi
        while read -r name; do
            ntl_service "$verb" "$name" "$quiet"
            [ "$verb" != disable ] || stopped+=("$name")
        done <<<"$names"
    done
    for name in "${stopped[@]}"; do ntl_service_triggers "$name"; done
    [ ${#absent[@]} -eq 0 ] || ntl_warn "Unités absentes : ${absent[*]}"
}

# ntl_service enable|disable|mask|unmask NOM [discret] : une unité, par son nom complet.
ntl_service() {
    local verb=$1 scope=system name=$2 path text code=0
    if [[ $name == user/* ]]; then scope=user name=${name#user/}; fi
    [[ $name == *.* ]] || name+=.service
    path=$NTL_TARGET/etc/systemd/$scope/$name
    case $verb in
        mask)
            if [ "$(readlink "$path" 2>/dev/null || true)" = /dev/null ]; then return 0; fi
            [ -z "$(ntl_service_find "$2")" ] || ntl_service disable "$2" discret
            # Un alias ou une unité locale à cette place : gardée à côté.
            if [ -f "$path" ] && [ ! -L "$path" ]; then mv -T -- "$path" "$path.ntlike-avant"; fi
            mkdir -p "${path%/*}"
            ln -sfn /dev/null "$path"
            return 0 ;;
        unmask)
            if [ "$(readlink "$path" 2>/dev/null || true)" = /dev/null ]; then
                rm -f -- "$path"
                if [ -f "$path.ntlike-avant" ]; then mv -T -- "$path.ntlike-avant" "$path"; fi
            fi
            return 0 ;;
        enable)
            if [ "$(readlink "$path" 2>/dev/null || true)" = /dev/null ]; then ntl_warn "Unité bloquée, donc jamais démarrée : $2"; return 0; fi ;;
    esac
    if command -v systemctl >/dev/null; then
        local option=--root=/
        [ "$scope" = system ] || option=--global
        # Ubuntu 24.04 : « enable » refuse de refaire un lien qui passe par /lib.
        if [ "$verb" = enable ] && [ "$(systemctl "$option" is-enabled "$name" 2>/dev/null || true)" = enabled ]; then return 0; fi
        text=$(systemctl "$option" "$verb" "$name" 2>&1) || code=$?
        case $text in
            *'no installation config'*) [ -n "${3:-}" ] || ntl_service_static "$verb" "$name" ;;
            *) [ "$code" -eq 0 ] || ntl_warn "$name non $([ "$verb" = enable ] && printf activé || printf désactivé) : ${text##*$'\n'}" ;;
        esac
    else
        [ -n "$(ntl_service_links "$verb" "$scope" "$name")" ] || [ -n "${3:-}" ] || ntl_service_static "$verb" "$name"
    fi
}

# Unité sans section [Install] : d'autres unités la démarrent.
ntl_service_static() {
    if [ "$1" = enable ]; then ntl_warn "$2 ne s'active pas : d'autres unités la démarrent"
    else ntl_warn "$2 reste démarré par d'autres unités : la bloquer pour l'empêcher"; fi
}

# Fichier d'une unité, celui de son modèle pour une instance.
ntl_service_file() {
    local folder
    while read -r folder; do
        if [ -f "$NTL_TARGET$folder/$2" ]; then printf '%s\n' "$folder/$2"; return 0; fi
        if [[ $2 == *@?*.* ]] && [ -f "$NTL_TARGET$folder/${2%%@*}@.${2##*.}" ]; then printf '%s\n' "$folder/${2%%@*}@.${2##*.}"; return 0; fi
    done < <(ntl_service_folders "$1")
}

# ntl_service_value FICHIER SECTION CLÉ : valeurs, une par ligne.
ntl_service_value() {
    local line here=''
    while IFS= read -r line || [ -n "$line" ]; do
        case $line in
            "[$2]"*) here=1 ;;
            '['*) here='' ;;
            "$3"=*) if [ -n "$here" ]; then printf '%s\n' "${line#*=}"; fi ;;
        esac
    done <"$NTL_TARGET$1"
}

# Liens de « enable » et « disable », d'après la section [Install] ; écrit « ok » si elle en a une.
ntl_service_links() {
    local file key word etc=$NTL_TARGET/etc/systemd/$2 instance='' name=$3 depth=${4:-0} link
    if [ "$1" = disable ]; then
        for link in "$etc"/*.wants/"$name" "$etc"/*.requires/"$name" "$etc"/*.upholds/"$name" "$etc"/*; do
            if [ ! -L "$link" ]; then continue; fi
            case $(readlink "$link") in */"$name") rm -f -- "$link" ;; esac
            if [ "${link##*/}" = "$name" ] && [ "${link%/*}" != "$etc" ]; then rm -f -- "$link"; fi
        done
    fi
    file=$(ntl_service_file "$2" "$name")
    [ -n "$file" ] || return 0
    for key in WantedBy RequiredBy UpheldBy Alias Also; do
        if [ -n "$(ntl_service_value "$file" Install $key)" ]; then echo ok; break; fi
    done
    if [[ $name == *@?*.* ]]; then instance=${name#*@}; instance=${instance%.*}; fi
    if [ "$1" = enable ]; then
        if [[ $name == *@.* ]]; then
            instance=$(ntl_service_value "$file" Install DefaultInstance)
            if [ -z "$instance" ]; then ntl_warn "Modèle sans instance : $name" >&2; return 0; fi
            name=${name%%@*}@$instance.${name##*.}
        fi
        for key in WantedBy:wants RequiredBy:requires UpheldBy:upholds; do
            for word in $(ntl_service_value "$file" Install "${key%:*}"); do
                word=${word//%i/$instance}
                mkdir -p "$etc/$word.${key#*:}"
                ln -sfn -- "$file" "$etc/$word.${key#*:}/$name"
            done
        done
        for word in $(ntl_service_value "$file" Install Alias); do
            word=${word//%i/$instance}
            [ "$word" = "$name" ] || ln -sfn -- "$file" "$etc/$word"
        done
    fi
    if [ "$depth" -lt 3 ]; then
        for word in $(ntl_service_value "$file" Install Also); do ntl_service_links "$1" "$2" "$word" $((depth + 1)); done
    fi
}

# Unité désactivée qu'une prise, une minuterie ou un chemin encore actif démarrera quand même.
ntl_service_triggers() {
    local link name file target kind scope=system unit=$1
    if [[ $unit == user/* ]]; then scope=user unit=${unit#user/}; fi
    [[ $unit == *.service ]] || return 0
    for link in "$NTL_TARGET/etc/systemd/$scope"/*.wants/*.{socket,timer,path}; do
        [ -L "$link" ] || continue
        name=${link##*/}
        file=$(ntl_service_file "$scope" "$name")
        [ -n "$file" ] || continue
        case $name in *.socket) kind=Socket target=Service ;; *.timer) kind=Timer target=Unit ;; *) kind=Path target=Unit ;; esac
        target=$(ntl_service_value "$file" "$kind" "$target")
        if [ "${target:-${name%.*}.service}" = "$unit" ]; then ntl_warn "$unit est encore démarré par $name"; fi
    done
}

# ntl_service_default CIBLE : ce que le système démarre.
ntl_service_default() {
    local file
    file=$(ntl_service_file system "$1")
    if [ -z "$file" ]; then ntl_warn "Unité absente : $1"; return 0; fi
    mkdir -p "$NTL_TARGET/etc/systemd/system"
    ln -sfn -- "$file" "$NTL_TARGET/etc/systemd/system/default.target"
}

# ntl_service_path NOM : fichier de l'unité dans /etc.
ntl_service_path() { if [[ $1 == user/* ]]; then printf '/etc/systemd/user/%s' "${1#user/}"; else printf '/etc/systemd/system/%s' "$1"; fi; }

# ntl_service_write NOM CONTENU : unité ajoutée, ou à la place de celle du système.
ntl_service_write() {
    local path
    path=$(ntl_service_path "$1")
    # Un lien (alias, unité bloquée) serait suivi : /dev/null recevrait le contenu.
    if [ -L "$NTL_TARGET$path" ]; then rm -f -- "$NTL_TARGET$path"; fi
    ntl_write "$path" 0644 "$2"
    ntl_service_verify "$path"
}

# ntl_service_override NOM CONTENU : complément, comme « systemctl edit ».
ntl_service_override() {
    local path
    path=$(ntl_service_path "$1")
    [ -n "$(ntl_service_find "$1")" ] || [[ $1 == *@.* ]] || ntl_warn "Unité absente, complément écrit : $1"
    ntl_write "$path.d/override.conf" 0644 "$2"
}

# Fautes que systemd signalerait au démarrage.
ntl_service_verify() {
    local line
    command -v systemd-analyze >/dev/null || return 0
    { SYSTEMD_LOG_COLOR=0 systemd-analyze verify --man=no "$NTL_TARGET$1" 2>&1 || true; } | while IFS= read -r line; do
        case $line in *"$1:"[0-9]* | *"${1##*/}:"[0-9]*) ntl_warn "${line#"$NTL_TARGET"}" ;; esac
    done
}

# ntl_service_task NOM COMPTE RATTRAPAGE MOMENTS COMMANDE : minuterie, service et programme.
ntl_service_task() {
    local program=/usr/local/lib/ntlike/$1 line
    ntl_write "$program" 0755 "$5"
    ntl_write "/etc/systemd/system/$1.service" 0644 "[Unit]
Description=$1

[Service]
Type=oneshot
User=$2
ExecStart=$program
"
    ntl_write "/etc/systemd/system/$1.timer" 0644 "[Unit]
Description=$1

[Timer]
${4}Persistent=$3

[Install]
WantedBy=timers.target
"
    command -v systemd-analyze >/dev/null || return 0
    while IFS= read -r line; do
        case $line in OnCalendar=*) systemd-analyze calendar "${line#*=}" >/dev/null 2>&1 || ntl_warn "Tâche $1 : systemd refuse le moment « ${line#*=} »" ;; esac
    done <<<"$4"
}
