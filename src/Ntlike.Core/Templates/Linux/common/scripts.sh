# Scripts de l'utilisateur.

# ntl_script_prepare SOURCE NOM : copie exécutable du script, fins de ligne et marque d'ordre des octets corrigées, dans NTL_SCRIPT ; le
# programme de sa première ligne, bash par défaut, dans NTL_PROGRAM (vide pour un exécutable).
ntl_script_prepare() {
    local first='' program argument
    NTL_SCRIPT=$2 NTL_PROGRAM=()
    { IFS= read -r first <"$1"; } 2>/dev/null || true
    case $first in
        $'\177ELF'*)
            cat -- "$1" >"$2"
            chmod 0755 "$2"
            return
            ;;
    esac
    if [ "${first%$'\r'}" != "$first" ]; then sed $'1s/^\xef\xbb\xbf//;s/\r$//' -- "$1" >"$2"; else sed $'1s/^\xef\xbb\xbf//' -- "$1" >"$2"; fi
    chmod 0755 "$2"
    first=''
    { IFS= read -r first <"$2"; } 2>/dev/null || true
    case $first in
        '#!'*)
            read -r program argument <<<"${first#??}"
            NTL_PROGRAM=("$program")
            if [ -n "$argument" ]; then NTL_PROGRAM+=("$argument"); fi
            ;;
        *) NTL_PROGRAM=(/bin/bash) ;;
    esac
}

# ntl_script_text NOM TEXTE : script écrit dans le preset, à la place d'un fichier de l'ordinateur.
ntl_script_text() {
    NTL_SCRIPTS=${NTL_SCRIPTS:-$(mktemp -d)}
    printf '%s' "$2" >"$NTL_SCRIPTS/texte-$1"
    NTL_SOURCE=$NTL_SCRIPTS/texte-$1
}

# ntl_script_words TEXTE : arguments secrets découpés comme par un terminal, dans NTL_WORDS ; un seul s'il manque une apostrophe ou un guillemet.
ntl_script_words() {
    local text=$1 word='' open='' quote='' letter i
    NTL_WORDS=()
    for ((i = 0; i < ${#text}; i++)); do
        letter=${text:i:1}
        if [ -z "$quote" ] && [[ $letter == [$' \t\r\n'] ]]; then
            if [ -n "$open" ]; then NTL_WORDS+=("$word"); fi
            word='' open=''
            continue
        fi
        open=1
        if [ "$letter" = "$quote" ]; then
            quote=''
        elif [ -z "$quote" ] && [[ $letter == [\'\"] ]]; then
            quote=$letter
        elif [ "$letter" = \\ ] && [ "$quote" != "'" ] && [ $((i + 1)) -lt ${#text} ] && { [ -z "$quote" ] || [[ ${text:i+1:1} == [\"\\\$\`] ]]; }; then
            i=$((i + 1))
            word+=${text:i:1}
        else
            word+=$letter
        fi
    done
    if [ -n "$quote" ]; then NTL_WORDS=("$text"); elif [ -n "$open" ]; then NTL_WORDS+=("$word"); fi
}

# ntl_script_run NOM MINUTES CODES [ARGUMENT…] : exécute le script NTL_SOURCE. CODES : codes de sortie d'un succès, séparés par des espaces.
# Au premier démarrage, 3010 et 1641 (194 et 105 sur huit bits) demandent un redémarrage, comme /run/reboot-required.
ntl_script_run() {
    local name=$1 minutes=$2 codes=$3 code=0 limit=() before=''
    shift 3
    NTL_SCRIPTS=${NTL_SCRIPTS:-$(mktemp -d)}
    ntl_script_prepare "$NTL_SOURCE" "$NTL_SCRIPTS/$name"
    if [ ${#NTL_PROGRAM[@]} -gt 0 ] && [ ! -x "${NTL_PROGRAM[0]}" ]; then ntl_fail "Programme absent du système : ${NTL_PROGRAM[0]}"; fi
    if [ "$minutes" -gt 0 ]; then limit=(timeout --kill-after=30 "${minutes}m"); fi
    if [ -e /run/reboot-required ]; then before=1; fi
    (
        cd /
        export NTL_DIR NTL_MOMENT NTL_TARGET NTL_FAMILY NTL_ID NTL_VERSION NTL_CODENAME
        exec "${limit[@]}" "${NTL_PROGRAM[@]}" "$NTL_SCRIPT" "$@" </dev/null
    ) || code=$?
    if [ "$NTL_MOMENT" = firstboot ]; then
        case $code in
            194 | 105)
                ntl_script_restart
                code=${codes%% *}
                ;;
        esac
        if [ -z "$before" ] && [ -e /run/reboot-required ]; then ntl_script_restart; fi
    fi
    case " $codes " in *" $code "*) return 0 ;; esac
    if [ "$code" = 124 ] && [ "$minutes" -gt 0 ]; then ntl_fail "Script arrêté après $minutes min : $name"; fi
    ntl_fail "Script terminé par le code $code : $name"
}

ntl_script_restart() { if declare -F ntl_restart >/dev/null; then ntl_restart; fi; }

# ntl_script_login NOM MINUTES CODES TOLÉRÉ [ARGUMENT…] : garde le script NTL_SOURCE pour la première session de chaque utilisateur.
ntl_script_login() {
    local folder=$NTL_TARGET/usr/local/lib/ntlike/first-login name=$1
    mkdir -p -- "$folder"
    ntl_script_prepare "$NTL_SOURCE" "$folder/$name"
    printf 'minutes=%q codes=%q tolerate=%q\n' "$2" "$3" "$4" >"$folder/$name.conf"
    shift 4
    { printf 'set --'; if [ $# -gt 0 ]; then printf ' %q' "$@"; fi; printf '\n'; printf 'program=('; printf '%q ' "${NTL_PROGRAM[@]}"; printf ')\n'; } >>"$folder/$name.conf"
}

# Lance les scripts de première session : par le bureau, ou par le shell d'une session en mode texte.
# shellcheck disable=SC2016
ntl_script_login_enable() {
    ntl_write /usr/local/lib/ntlike/first-login/run 0755 '#!/bin/bash
# Scripts de la première session de chaque utilisateur ; un script manqué est repris à la session suivante.
set -uo pipefail
# En session live, les scripts attendent le poste installé.
for path in '"${NTL_LIVE_PATHS[*]}"'; do if [ -e "$path" ]; then exit 0; fi; done
user=$(id -u)
# Ni les comptes du système, ni ceux des écrans de connexion.
if [ "$user" -gt 0 ] && [ "$user" -lt 1000 ]; then exit 0; fi
if [ "$user" -gt 60000 ] && [ "$user" -lt 65536 ]; then exit 0; fi
[ -d "${HOME:-}" ] && [ -w "$HOME" ] || exit 0
folder=$(dirname -- "$0") state=${XDG_STATE_HOME:-$HOME/.local/state}/ntlike/first-login
mkdir -p -- "$state" || exit 0
if command -v flock >/dev/null; then exec 9>"$state/verrou"; flock -n 9 || exit 0; fi
for conf in "$folder"/*.conf; do
    [ -f "$conf" ] || continue
    name=$(basename -- "$conf" .conf)
    [ ! -e "$state/$name.fait" ] || continue
    code=0
    (
        . "$conf"
        limit=()
        if [ "$minutes" -gt 0 ]; then limit=(timeout --foreground --kill-after=30 "${minutes}m"); fi
        cd -- "$HOME" || exit
        "${limit[@]}" "${program[@]}" "$folder/$name" "$@" </dev/null 9>&- || code=$?
        case " $codes " in *" $code "*) exit 0 ;; esac
        printf "%s : code %s\n" "$name" "$code"
        [ -n "$tolerate" ]
    ) >>"$state/journal" 2>&1 || code=1
    [ "$code" = 0 ] || exit 1
    : >"$state/$name.fait"
done
'
    ntl_write /etc/xdg/autostart/ntlike-first-login.desktop 0644 '[Desktop Entry]
Type=Application
Name=NTLike
Exec=/usr/local/lib/ntlike/first-login/run
NoDisplay=true
X-GNOME-Autostart-enabled=true
'
    ntl_write /etc/profile.d/ntlike-first-login.sh 0644 '# Session en mode texte ; celles du bureau passent par /etc/xdg/autostart.
case $- in
    *i*) if [ -z "${DISPLAY:-}${WAYLAND_DISPLAY:-}${SUDO_USER:-}" ]; then /usr/local/lib/ntlike/first-login/run || :; fi ;;
esac
'
}
