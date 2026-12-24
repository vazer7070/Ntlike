#!/bin/bash
# @@TITLE@@
# @@HEADER@@
# Usage : sudo bash @@FILE@@ [options]
#   --list                      affiche les étapes sans rien exécuter
#   --secrets DOSSIER           un fichier par secret demandé, nommé comme lui ; sans cette option, ils sont demandés
#   --map 'ANCIEN=NOUVEAU'      remplace un dossier de l'ordinateur d'origine (ex. 'D:\ISO=/srv/iso') ; répétable
#   --workspace DOSSIER         espace de travail et résultats ; par défaut @@WORKSPACE_HELP@@
#   --work DOSSIER              dossier temporaire et cache ; par défaut /var/tmp/ntlike ; un dossier « ntlike » y est créé s'il a un autre nom
#   --preset FICHIER            preset donné aux commandes de ntlike
#   --ntlike PROGRAMME          programme ntlike, s'il n'est pas dans le PATH
# shellcheck disable=SC2317 # fonctions qu'une construction n'emploie pas
set -uo pipefail
umask 022

@@HOST@@
ntl_list() {
@@LIST@@
}

# ntl_ask NOM [fichier] : secret demandé au lancement, ou lu dans le dossier de --secrets ; transmis aux étapes par leur entrée standard.
# « fichier » : il a plusieurs lignes, le chemin d'un fichier qui le contient est demandé.
ntl_ask() {
    local value path=$NTL_SECRETS/$1
    if [ -z "$NTL_SECRETS" ] && [ -n "${2:-}" ]; then IFS= read -r -p "Fichier de $1 : " path </dev/tty || return 1; fi
    if [ -n "$NTL_SECRETS${2:-}" ]; then value=$(cat -- "$path") || return 1; else IFS= read -rs -p "$1 : " value </dev/tty || return 1; echo >/dev/tty; fi
    printf -v "secret_$1" '%s' "$(printf '%s' "$value" | base64 -w0)"
}

# ntl_send VARIABLE:SECRET…
ntl_send() {
    local pair
    for pair in "$@"; do local -n value=secret_${pair#*:}; printf '%s=%s\n' "${pair%%:*}" "$value"; done
}

# ntl_ask_file NOM DESTINATION : fichier dont le contenu est secret ; son chemin est demandé, ou il est pris dans le dossier de --secrets.
declare -A NTL_SECRET_FILES
ntl_ask_file() {
    local path
    if [ -n "$NTL_SECRETS" ]; then path=$NTL_SECRETS/$1; else IFS= read -r -p "Fichier à écrire dans $2 ($1) : " path </dev/tty; fi
    [ -r "$path" ] || { printf 'Fichier illisible : %s\n' "$path" >&2; return 1; }
    NTL_SECRET_FILES[$1]=$path
}

# ntl_write_step_secrets CHEMIN VARIABLE:SECRET… : fichier des secrets d'une étape jointe à un support.
ntl_write_step_secrets() {
    local path=$1
    shift
    mkdir -p -- "$(dirname -- "$path")"
    (umask 077; { echo '@@SECRETS_HEADER@@'; ntl_send "$@"; } >"$path")
    ntl_give "$path"
}

# ntl_write_secret NOM CHEMIN
ntl_write_secret() { mkdir -p -- "$(dirname -- "$2")" && install -m 600 -- "${NTL_SECRET_FILES[$1]}" "$2" && ntl_give "$2"; }

# Ce qui manque est annoncé en une fois, avant la première étape.
ntl_missing() { printf '%s\n' "$1" >&2; NTL_MISSING=1; }
ntl_need() { command -v "$1" >/dev/null || ntl_missing "Programme absent : $1"; }
ntl_need_path() {
    local path
    path=$(ntl_path "$1")
    [ -e "$path" ] || ntl_missing "Introuvable : $1 (option --map)"
}
# Résultat dont le dossier est celui d'un ordinateur Windows : hors de WSL, il faut dire où le mettre.
ntl_need_place() {
    local path=${1//\\//} old
    if [[ $(</proc/sys/kernel/osrelease) == *[Mm]icrosoft* ]]; then return; fi
    while IFS=$'\t' read -r old _; do
        old=${old//\\//} old=${old%/}
        if [ "${path,,}" = "${old,,}" ] || [[ ${path,,} == "${old,,}"/* ]]; then return; fi
    done <"$NTL_SHARE/maps"
    ntl_missing "Chemin de Windows : $1 (option --map)"
}
ntl_need_ntlike() {
    NTL_NTLIKE=${NTL_NTLIKE:-$(command -v ntlike || true)}
    [ -n "$NTL_NTLIKE" ] || ntl_missing "Programme absent : ntlike (option --ntlike)"
    if [ -z "$NTL_PRESET" ]; then NTL_PRESET=$(ntl_path @@PRESET@@); fi
    [ -f "$NTL_PRESET" ] || ntl_missing "Preset introuvable : $NTL_PRESET (option --preset)"
}

# ntl_ntlike COMMANDE… : opération que NTLike réalise lui-même (publication sur FOG…).
ntl_ntlike() {
    local preset=$NTL_PRESET workspace
    workspace=$(ntl_path @@WORKSPACE@@) || return
    # Dans WSL, le programme de Windows attend des chemins de Windows.
    case $NTL_NTLIKE in *.exe) preset=$(wslpath -w "$preset") && workspace=$(wslpath -w "$workspace") || return ;; esac
    "$NTL_NTLIKE" "$@" "$preset" --yes --workspace "$workspace" </dev/null
}

# ntl_translate FICHIER CHEMIN… : remplace dans un texte des chemins de l'ordinateur d'origine.
ntl_translate() {
    local file=$1 text path found
    text=$(cat -- "$file"; printf x) && text=${text%x}
    shift
    for path in "$@"; do
        found=$(ntl_path "$path") || return
        text=${text//"$path"/"$found"}
    done
    printf '%s' "$text" >"$file"
}

@@LOOPS@@

# Vrai s'il reste d'autres programmes dans l'espace privé.
ntl_others() {
    local p
    for p in /proc/[0-9]*; do p=${p#/proc/}; if [ "$p" -ne 1 ]; then return 0; fi; done
    return 1
}

# ntl_step NUMÉRO TITRE continuer|arreter
ntl_step() {
    local line code=1 end="##ntlike end $RANDOM$RANDOM$RANDOM" shown='' full='' i
    printf '[%s/@@COUNT@@] %s\n' "$1" "$2"
    # Lu jusqu'à la marque de fin, pas jusqu'à la fin du tube : un démon laissé par l'étape la tiendrait ouverte.
    # Une commande qui échoue arrête l'étape, comme dans une construction.
    exec 6< <( (set -e; "step_$1") </dev/null 2>&1; printf '\n%s %s\n' "$end" "$?")
    while IFS= read -r line <&6; do
        case $line in
            "$end "*) code=${line##* }; break ;;
            '##ntlike progress '*)
                line=${line##* }
                if [ -t 1 ] && [ "$line" != "$shown" ]; then printf '\r  %3s %%\r' "${line%%.*}"; shown=$line; fi
                continue ;;
            '##ntlike warning '*) printf 'AVERTISSEMENT : %s\n' "${line#\#\#ntlike warning }" >&2 ;;
            *)
                if [ -n "$line" ]; then printf '  %s\n' "$line"; fi
                [[ $line != *'No space left on device'* ]] || full=' : disque plein' ;;
        esac
    done
    exec 6<&-
    if [ $$ -eq 1 ]; then   # programmes laissés par l'étape : ils bloqueraient les démontages
        kill -TERM -1 2>/dev/null
        for ((i = 0; i < 20; i++)); do ntl_others || break; sleep 0.1; done
        kill -KILL -1 2>/dev/null
    fi
    if [ "$code" -ne 0 ]; then
        printf '[%s] ÉCHEC%s\n' "$1" "$full" >&2
        if [ "$3" = continuer ]; then NTL_FAILED=1; else exit 1; fi
    fi
}

ntl_main() {
    local pair
    NTL_FAILED=0 NTL_MISSING=''
    trap 'exit 130' INT TERM HUP
    set -e
    ntl_dirs "$1" "$1/share"
    mkdir -p -- "$NTL_SHARE"
    for pair in "${NTL_MAPS[@]}"; do printf '%s\t%s\n' "${pair%%=*}" "${pair#*=}"; done >"$NTL_SHARE/maps"
    ntl_open
    ntl_files
    set +e
@@CHECK@@
    [ -z "$NTL_MISSING" ] || exit 1
@@RUN@@
    exit $((NTL_FAILED * 2))
}

NTL_SECRETS='' NTL_PRESET='' NTL_NTLIKE='' NTL_WORK=${NTLIKE_WORK:-/var/tmp/ntlike} NTL_WORKSPACE='' NTL_MAPS=()
inner=''
options=()
while [ $# -gt 0 ]; do
    case $1 in
        --list) ntl_list; exit 0 ;;
        --secrets | --preset | --ntlike | --work | --workspace | --map | --inner)
            [ $# -gt 1 ] || { printf 'Valeur absente : %s\n' "$1" >&2; exit 64; }
            case $1 in
                --secrets) NTL_SECRETS=$2 ;;
                --preset) NTL_PRESET=$2 ;;
                --ntlike) NTL_NTLIKE=$2 ;;
                --work) NTL_WORK=$2 ;;
                --workspace) NTL_WORKSPACE=$2 ;;
                --map) [[ $2 == *?=/* ]] || { printf 'Forme attendue : --map ANCIEN=/NOUVEAU\n' >&2; exit 64; }; NTL_MAPS+=("$2") ;;
                --inner) inner=$2 ;;
            esac
            [ "$1" = --inner ] || options+=("$1" "$2")
            shift ;;
        *) printf 'Option inconnue : %s\n' "$1" >&2; exit 64 ;;
    esac
    shift
done
# Un dossier de Windows n'existe pas ici : l'espace de travail est alors à côté.
workspace=@@WORKSPACE@@
if [ -z "$NTL_WORKSPACE" ] && [[ $workspace == [A-Za-z]:* ]] && [[ $(</proc/sys/kernel/osrelease) != *[Mm]icrosoft* ]]; then NTL_WORKSPACE=$PWD/NTLike; fi
if [ -n "$NTL_WORKSPACE" ]; then NTL_MAPS+=("$workspace=$(realpath -m -- "$NTL_WORKSPACE")"); fi

@@STEPS@@
if [ -n "$inner" ]; then ntl_main "$inner"; fi
[ "$(id -u)" = 0 ] || { echo 'Droits administrateur (root) nécessaires.' >&2; exit 77; }
if [ -n "${SUDO_UID:-}" ]; then export NTLIKE_OWNER="$SUDO_UID:${SUDO_GID:-$SUDO_UID}"; fi
# Le dossier de NTLike se nomme toujours « ntlike » : ce qui y est vidé n'est qu'à lui.
NTL_WORK=$(realpath -m -- "$NTL_WORK") || exit 1
[ "${NTL_WORK##*/}" = ntlike ] || NTL_WORK=${NTL_WORK%/}/ntlike
directory=$NTL_WORK/export.$$
mkdir -p -- "$NTL_WORK" && exec 4<"$NTL_WORK" || exit 1
if ! flock -n 4; then
    printf 'Une autre construction se sert de %s : attente de sa fin.\n' "$NTL_WORK"
    flock 4 || exit 1
fi
detach_loops "$NTL_WORK"
find "$NTL_WORK" -regextype posix-extended -mindepth 1 -maxdepth 1 -type d -regex '.*/(session-n[0-9a-f]{12}|export\.[0-9]+)' -exec rm -rf --one-file-system -- {} +
mkdir -m 0700 -- "$directory" || exit 1
# Hors de l'espace privé : le dossier est effacé quand tous les montages ont disparu.
trap 'if [ -f "$directory/pool/home" ]; then rmdir -- "$(<"$directory/pool/home")"; fi; detach_loops "$directory"; rm -rf --one-file-system -- "$directory"' EXIT
trap : INT TERM HUP
unshare --mount --pid --fork --kill-child --mount-proc --propagation private -- bash "$0" --inner "$directory" "${options[@]}"
code=$?
[ "$code" -ne 0 ] || echo 'Terminé.'
exit "$code"
