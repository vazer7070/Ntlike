#!/bin/bash
# Exécute, dans l'ordre et en root, les étapes jointes à ce dossier : fin d'une installation, premier démarrage, snapin FOG.
# Usage : executer.sh [DOSSIER_DES_JOURNAUX]. Une étape manquée n'arrête pas les suivantes ; code 1 s'il y en a une.
set -uo pipefail
NTL_DIR=$(cd -- "$(dirname -- "$0")" && pwd) NTL_TARGET='' DEBIAN_FRONTEND=noninteractive LANG=C.UTF-8
export NTL_DIR NTL_TARGET DEBIAN_FRONTEND LANG
logs=${1:-/var/log/ntlike} failed=0
mkdir -p -- "$logs"
for step in "$NTL_DIR"/[0-9]*.sh; do
    name=$(basename -- "$step" .sh) started=$SECONDS code=0
    bash "$step" >"$logs/$name.log" 2>&1 </dev/null || code=$?
    printf '%s\t%s\t%s\n' "$name" "$code" "$((SECONDS - started))" | tee -a -- "$logs/etapes.tsv"
    [ "$code" = 0 ] || failed=1
done
exit "$failed"
