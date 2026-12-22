#!/bin/bash
# @@TITLE@@
# @@HEADER@@
# Usage : sudo bash @@FILE@@ [--list] [--secrets DOSSIER]
#   --list      affiche les étapes sans rien exécuter
#   --secrets   dossier qui contient un fichier par secret demandé, nommé comme lui
set -uo pipefail
umask 022

@@HOST@@
ntl_list() {
@@LIST@@
}

# Secret demandé au lancement, ou lu dans le dossier de --secrets ; transmis aux étapes par leur entrée standard.
ntl_ask() {
    local value
    if [ -n "$NTL_SECRETS" ]; then value=$(cat -- "$NTL_SECRETS/$1") || return 1; else read -rs -p "$1 : " value </dev/tty; echo >/dev/tty; fi
    printf -v "secret_$1" '%s' "$(printf '%s' "$value" | base64 -w0)"
}

ntl_send() {
    local name
    for name in "$@"; do local -n value=secret_$name; printf '%s=%s\n' "$name" "$value"; done
}

# ntl_step NUMÉRO TITRE continuer|arreter
ntl_step() {
    printf '[%s] %s\n' "$1" "$2"
    if ! "step_$1"; then
        printf '[%s] ÉCHEC\n' "$1" >&2
        if [ "$3" = continuer ]; then NTL_FAILED=1; else exit 1; fi
    fi
}

ntl_main() {
    NTL_FAILED=0
    trap 'exit 130' INT TERM HUP
    ntl_dirs "$1" "$1/share"
    ntl_open || exit 1
    ntl_files
@@RUN@@
    exit $((NTL_FAILED * 2))
}

NTL_SECRETS=''
inner=''
while [ $# -gt 0 ]; do
    case $1 in
        --list) ntl_list; exit 0 ;;
        --secrets) NTL_SECRETS=$2; shift ;;
        --inner) inner=$2; shift ;;
        *) printf 'Option inconnue : %s\n' "$1" >&2; exit 64 ;;
    esac
    shift
done

@@STEPS@@
if [ -n "$inner" ]; then ntl_main "$inner"; fi
[ "$(id -u)" = 0 ] || { echo 'Droits administrateur (root) nécessaires.' >&2; exit 77; }
directory=${NTLIKE_WORK:-/var/tmp/ntlike}/export.$$
mkdir -p -- "$directory" && chmod 0700 "$directory" || exit 1
# Hors de l'espace privé : le dossier est effacé quand tous les montages ont disparu.
trap 'rm -rf --one-file-system -- "$directory"' EXIT
trap : INT TERM HUP
unshare --mount --pid --fork --kill-child --mount-proc --propagation private -- bash "$0" --inner "$directory" ${NTL_SECRETS:+--secrets "$NTL_SECRETS"}
code=$?
[ "$code" -ne 0 ] || echo 'Terminé.'
exit "$code"
