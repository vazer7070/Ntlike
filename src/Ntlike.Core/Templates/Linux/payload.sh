#!/bin/bash
# Exécute, dans l'ordre et en root, les étapes jointes à ce dossier : fin d'une installation, premier démarrage, snapin FOG.
# Usage : run.sh [DOSSIER_DES_JOURNAUX]. Une étape manquée n'arrête pas les suivantes ; code 1 s'il y en a une.
set -uo pipefail
umask 022
NTL_DIR=$(cd -- "$(dirname -- "$0")" && pwd) NTL_TARGET='' NTL_MOMENT=${NTL_MOMENT:-install}
export NTL_DIR NTL_TARGET NTL_MOMENT PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin HOME=/root LANG=C.UTF-8 \
    DEBIAN_FRONTEND=noninteractive DEBCONF_NONINTERACTIVE_SEEN=true DPKG_FORCE=confdef,confold NEEDRESTART_SUSPEND=1
logs=${1:-/var/log/ntlike} failed=0
mkdir -p -- "$logs"
for step in "$NTL_DIR"/[0-9]*.sh; do
    name=$(basename -- "$step" .sh) started=$SECONDS code=0 secrets=/dev/null
    [ ! -f "$NTL_DIR/secrets/$name" ] || secrets=$NTL_DIR/secrets/$name
    bash "$step" >"$logs/$name.log" 2>&1 <"$secrets" || code=$?
    [ "$secrets" = /dev/null ] || rm -f -- "$secrets" 2>/dev/null || true
    printf '%s\t%s\t%s\n' "$name" "$code" "$((SECONDS - started))" | tee -a -- "$logs/etapes.tsv"
    [ "$code" = 0 ] || failed=1
done
exit "$failed"
