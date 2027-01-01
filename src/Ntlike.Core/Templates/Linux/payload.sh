#!/bin/bash
# Exécute, dans l'ordre et en root, les étapes jointes à ce dossier : fin d'une installation, premier démarrage, snapin FOG.
# Usage : run.sh [DOSSIER_DES_JOURNAUX]
# NTL_MOMENT : install (par défaut), firstboot ou snapin. Au premier démarrage, la suite reprend après un redémarrage ou une coupure ;
# à la fin, le dossier et l'unité systemd sont retirés.
# Une étape lit ses fichiers dans files/NOM.
# Journaux : ntlike.log (déroulement), NNN-nom.log (sortie de chaque étape), results.json.
# Code 0 : tout a réussi ; 1 : au moins un échec.
# shellcheck disable=SC2317
set -uo pipefail
umask 022
NTL_DIR=$(cd -- "$(dirname -- "$0")" && pwd) NTL_TARGET='' NTL_MOMENT=${NTL_MOMENT:-install}
export NTL_DIR NTL_TARGET NTL_MOMENT PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin HOME=/root LANG=C.UTF-8 LC_ALL=C.UTF-8 LANGUAGE= \
    DEBIAN_FRONTEND=noninteractive DEBCONF_NONINTERACTIVE_SEEN=true DPKG_FORCE=confdef,confold NEEDRESTART_SUSPEND=1

maximum_restarts=@@RESTARTS@@ restart_when_done=@@RESTART@@
export NTL_NETWORK_TIMEOUT=@@NETWORK@@

# Une étape « installed » est passée quand install.sh a laissé ici le fichier du même nom : l'installation l'a faite.
# Une ligne par étape : NOM TITRE [installed] [stop] [network] [restart=always|requested] [timeout=MINUTES] [attempts=ESSAIS] [CONDITION=MOTIF…]
ntl_steps() {
    :
@@STEPS@@
}

# shellcheck source=/dev/null
. "$NTL_DIR/common.sh"
if [ "$NTL_MOMENT" = firstboot ] && ntl_live_session; then exit 0; fi   # les étapes attendent le poste installé
logs=${1:-/var/log/ntlike} counting=1 total=0 number=0 failed=0 restart_now='' network_absent=''
mkdir -p -- "$logs"
if [ "$NTL_MOMENT" = firstboot ]; then
    state=$NTL_DIR/state
    mkdir -p -- "$state"
else
    state=$(mktemp -d)
fi
[ -e "$state/done" ] || : >"$state/done"
[ -e "$state/started" ] || date '+%Y-%m-%dT%H:%M:%S%z' >"$state/started"
export NTL_ASKED=$state/asked NTL_NAMED=$state/host
# Nom propre à ce poste, qu'une étape apprend du réseau (NTL_NAMED), ou à l'installation choisie dans le menu : il passe avant celui du preset.
# Le premier démarrage garde celui de l'installation.
if [ "$NTL_MOMENT" = firstboot ]; then NTL_HOST=$(cat -- "$NTL_NAMED" 2>/dev/null || cat -- "$NTL_DIR/host" 2>/dev/null); fi
NTL_HOST=$(ntl_identity_name "${NTL_HOST:-}")
export NTL_HOST
# Dossier vu par une étape : common.sh et ses propres fichiers sous inputs. Celui de la charge peut être en lecture seule.
view=$state/view
mkdir -p -- "$view"
ln -sfn -- "$NTL_DIR/common.sh" "$view/common.sh"

say() { printf '%s\n' "$*" | tee -a -- "$logs/ntlike.log"; }

# Ligne montrée sur l'écran d'attente et sur la console.
show() {
    [ "$NTL_MOMENT" = firstboot ] || return 0
    if command -v plymouth >/dev/null && plymouth --ping 2>/dev/null; then
        plymouth display-message --text="$1" 2>/dev/null
        return 0
    fi
    if [ "${NTL_HOLD:-1}" = 1 ] && [ -n "$1" ]; then { printf '%s\r\n' "$1" >/dev/console; } 2>/dev/null; fi
    return 0
}

# note NOM RÉSULTAT CODE SECONDES TITRE MESSAGE
note() {
    local line=$1$'\t'$2$'\t'$3$'\t'$4$'\t'${5//[$'\t\r\n']/ }$'\t'${6//[$'\t\r\n']/ }
    printf '%s\n' "$line" >>"$state/done"
    sync -- "$state/done" 2>/dev/null || sync
}

json() {
    local text=$1
    text=${text//\\/\\\\}
    text=${text//\"/\\\"}
    text=${text//[$'\001'-$'\037']/ }
    printf '"%s"' "$text"
}

results() {
    local name result code seconds title message separator='' success=true restart=false
    if [ "$failed" = 1 ]; then success=false; fi
    if [ -e "$state/pending" ]; then restart=true; fi
    {
        printf '{\n  "moment": %s,\n  "computer": %s,\n  "started": %s,\n  "finished": %s,\n  "success": %s,\n  "restarts": %s,\n  "restartNeeded": %s,\n  "steps": [' \
            "$(json "$NTL_MOMENT")" "$(json "$(uname -n)")" "$(json "$(cat -- "$state/started")")" "$(json "$(date '+%Y-%m-%dT%H:%M:%S%z')")" \
            "$success" "$(restarts)" "$restart"
        while IFS= read -r message; do
            name=${message%%$'\t'*} message=${message#*$'\t'}
            result=${message%%$'\t'*} message=${message#*$'\t'}
            code=${message%%$'\t'*} message=${message#*$'\t'}
            seconds=${message%%$'\t'*} message=${message#*$'\t'}
            title=${message%%$'\t'*} message=${message#*$'\t'}
            printf '%s\n    { "name": %s, "title": %s, "result": "%s", "code": %s, "seconds": %s, "message": %s }' \
                "$separator" "$(json "$name")" "$(json "$title")" "$result" "$code" "$seconds" "$(json "$message")"
            separator=,
        done <"$state/done"
        printf '\n  ]\n}\n'
    } >"$logs/results.json.new"
    mv -f -- "$logs/results.json.new" "$logs/results.json"
}

restarts() { cat -- "$state/restarts" 2>/dev/null || printf 0; }

# Masque dans un journal les secrets de l'étape.
mask() {
    local line value text
    text=$(cat -- "$1"; printf x)
    # Le fichier déposé dans l'image a perdu sa dernière fin de ligne.
    while IFS= read -r line || [ -n "$line" ]; do
        while IFS= read -r value; do
            if [ "${#value}" -ge 4 ]; then text=${text//"$value"/••••}; fi
        done < <(printf '%s' "${line#*=}" | base64 -d 2>/dev/null; echo)
    done <"$2"
    printf '%s' "${text%x}" >"$1"
}

step() { if [ -n "$counting" ]; then total=$((total + 1)); else run_step "$@"; fi; }

run_step() {
    local name=$1 title=$2 log=$logs/$1.log installed='' stop='' network='' restart='' timeout=0 attempts=1 secrets=/dev/null conditions=()
    local option reason message='' try=0 code=0 started=$SECONDS
    shift 2
    number=$((number + 1))
    if grep -q "^$name"$'\t' "$state/done"; then return 0; fi
    for option in "$@"; do
        case $option in
            installed | stop | network) printf -v "$option" 1 ;;
            restart=* | timeout=* | attempts=*) printf -v "${option%%=*}" '%s' "${option#*=}" ;;
            *) conditions+=("$option") ;;
        esac
    done
    if [ -n "$installed" ] && [ -e "$NTL_DIR/installed" ]; then
        reason="déjà fait à l'installation"
    elif [ -n "$stop" ] && [ -e "$state/stopped" ]; then
        reason='échec précédent'
    elif [ "${#conditions[@]}" -gt 0 ]; then
        reason=$(ntl_unmet "${conditions[@]}")
    else
        reason=''
    fi
    if [ -n "$reason" ]; then
        rm -f -- "$NTL_DIR/secrets/$name" 2>/dev/null
        say "[$number/$total] $title : ignorée ($reason)"
        note "$name" skipped 0 0 "$title" "$reason"
        return 0
    fi

    if [ -n "$restart_now" ]; then restart_computer; fi
    # Étape interrompue par une coupure ou un redémarrage : reprise, trois fois au plus.
    if [ "$(cut -f1 "$state/current" 2>/dev/null)" = "$name" ]; then try=$(cut -f2 "$state/current"); fi
    printf '%s\t%s\n' "$name" "$((try + 1))" >"$state/current"
    sync -- "$state/current" 2>/dev/null || sync
    say "[$number/$total] $title"
    show "[$number/$total] $title"
    rm -f -- "$NTL_ASKED"
    local needed=''
    if [ -e /run/reboot-required ]; then needed=1; fi
    if [ "$try" -ge 3 ]; then
        code=1 message='interrompue trois fois'
    else
        [ ! -f "$NTL_DIR/secrets/$name" ] || secrets=$NTL_DIR/secrets/$name
        if [ -n "$network" ] && [ -z "$network_absent" ] && ! ntl_network_wait; then
            network_absent=1
            export NTL_NETWORK_TIMEOUT=0   # déjà attendu : les étapes n'attendent pas à leur tour, l'écran de connexion non plus
            say '    réseau absent'
        fi
        : >"$log"
        chmod 0600 -- "$log"
        ln -sfn -- "$NTL_DIR/files/$name" "$view/inputs"
        for ((try = 1; ; try++)); do
            code=0
            ntl_timeout "$timeout" env NTL_DIR="$view" bash "$NTL_DIR/$name.sh" >>"$log" 2>&1 <"$secrets" || code=$?
            if [ "$code" = 0 ] || [ "$try" -ge "$attempts" ]; then break; fi
            sleep $((try * 10))
        done
        if [ "$secrets" != /dev/null ]; then mask "$log" "$secrets"; fi
        if [ -s "$NTL_NAMED" ]; then NTL_HOST=$(cat -- "$NTL_NAMED"); fi
        message=$(sed -n 's/^##ntlike warning //p' "$log" | sed -n 1,5p | paste -sd ' ')
    fi
    if [ "$code" != 0 ]; then
        failed=1
        [ "$code" != 124 ] || message="délai de $timeout min dépassé"
        message=${message:-$(grep -v '^##ntlike ' "$log" | grep -v '^[[:space:]]*$' | tail -n 1)}
        [ -z "$stop" ] || : >"$state/stopped"
        note "$name" failed "$code" "$((SECONDS - started))" "$title" "$message"
        say "    échec (code $code) : $message"
        # Les étapes comptées avant un redémarrage gardent leur échec.
        : >"$state/failed"
    else
        note "$name" ok 0 "$((SECONDS - started))" "$title" "$message"
        say "    réussie, $((SECONDS - started)) s${message:+ : $message}"
        local asked=''
        if [ -e "$NTL_ASKED" ] || { [ -z "$needed" ] && [ -e /run/reboot-required ]; }; then asked=1; fi
        case $restart:$asked in
            always:* | requested:1) restart_now=1; : >"$state/pending" ;;
            *:1) : >"$state/pending" ;;
        esac
    fi
    rm -f -- "$state/current" "$NTL_DIR/secrets/$name" 2>/dev/null
    results
}

# Redémarre avant l'étape suivante, si le poste démarre et si la limite n'est pas atteinte.
restart_computer() {
    restart_now=''
    [ "$NTL_MOMENT" = firstboot ] || return 0
    if [ "$(restarts)" -ge "$maximum_restarts" ]; then
        say '    redémarrage ignoré : limite atteinte'
        return 0
    fi
    printf '%s' "$(($(restarts) + 1))" >"$state/restarts"
    rm -f -- "$state/pending"
    say 'Redémarrage'
    show 'Redémarrage'
    sync
    systemctl --no-block reboot
    # L'écran de connexion attend toujours : systemd arrête ce programme.
    sleep 600
    exit 1
}

# « systemctl start » attendrait sans fin une unité placée après l'ouverture des sessions, que ce programme retient.
guard_systemctl() {
    [ "$NTL_MOMENT" = firstboot ] && [ "${NTL_HOLD:-1}" = 1 ] || return 0
    local real
    real=$(command -v systemctl) || return 0
    mkdir -p -- "$state/bin"
    cat >"$state/bin/systemctl" <<SHIM
#!/bin/bash
real=$real
SHIM
    cat >>"$state/bin/systemctl" <<'SHIM'
verb='' units=()
for argument in "$@"; do
    case $argument in
        -*) ;;
        *) if [ -z "$verb" ]; then verb=$argument; else units+=("$argument"); fi ;;
    esac
done
case $verb in
    start | restart | try-restart | reload-or-restart | try-reload-or-restart) ;;
    *) exec "$real" "$@" ;;
esac
for unit in "${units[@]}"; do
    case " $("$real" show -p After --value -- "$unit" 2>/dev/null) " in
        *' systemd-user-sessions.service '* | *' multi-user.target '* | *' graphical.target '* | *' ntlike-first-boot.service '*) exec "$real" --no-block "$@" ;;
    esac
done
code=0
timeout 180 "$real" "$@" || code=$?
[ "$code" != 124 ] || { echo "systemctl $* : la suite se fera après le premier démarrage"; code=0; }
exit "$code"
SHIM
    chmod 0755 "$state/bin/systemctl"
    PATH=$state/bin:$PATH
}

finish() {
    local unit=ntlike-first-boot.service
    if [ -e "$state/failed" ]; then failed=1; fi
    if [ "$restart_when_done" = 1 ]; then : >"$state/pending"; fi
    results
    rm -rf -- "$NTL_DIR/secrets" 2>/dev/null
    if [ "$failed" = 1 ]; then say 'Terminé avec des échecs.'; else say 'Terminé.'; fi
    local pending=''
    if [ -e "$state/pending" ]; then pending=1; fi
    if [ "$NTL_MOMENT" = firstboot ]; then
        show ''
        PATH=${PATH#"$state/bin:"}
        cd /
        # systemd ne relit pas ses unités : sans le fichier, l'unité retrouverait un délai de 90 s et serait arrêtée ici.
        rm -f -- "/etc/systemd/system/$unit" "/etc/systemd/system/multi-user.target.wants/$unit"
        rm -rf --one-file-system -- "$NTL_DIR"
        sync
        if [ -n "$pending" ]; then
            say 'Redémarrage'
            systemctl --no-block reboot
            sleep 600
        fi
    else
        if [ "$NTL_MOMENT" = install ] && [ -n "$NTL_HOST" ] && [ -d /var/lib/ntlike ]; then cp -- /etc/hostname /var/lib/ntlike/host; fi
        rm -rf -- "$state"
        [ -z "$pending" ] || say 'Redémarrage nécessaire.'
    fi
    exit "$failed"
}

# Une seule fonction, lue en entier avant d'être exécutée : le dossier disparaît à la fin.
main() {
    ntl_steps
    counting=''
    if [ ! -s "$state/done" ] && [ ! -e "$state/current" ]; then say "$(date '+%Y-%m-%d %H:%M:%S') $(uname -n)"; else say "$(date '+%Y-%m-%d %H:%M:%S') Reprise"; fi
    guard_systemctl
    ntl_steps
    finish
}
main
