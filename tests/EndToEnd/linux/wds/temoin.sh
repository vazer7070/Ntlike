#!/usr/bin/env bash
# Fait les deux programmes « Windows » de l'essai : iPXE, dont le script affiche les réponses DHCP reçues de celui qui l'a lancé.
# Usage : temoin.sh <sources d'iPXE> <dossier à remplir>
set -euo pipefail

sources=$(realpath "$1")
output=$(mkdir -p "$2" && cd "$2" && pwd)
cat > "$output/temoin.ipxe" <<'SCRIPT'
#!ipxe
echo TEMOIN dhcp ${net0.dhcp/next-server} ${net0.dhcp/filename} ${net0.dhcp/252:string}
set scope proxydhcp
isset ${pxebs/next-server} && set scope pxebs ||
echo TEMOIN reponse ${${scope}/next-server} ${${scope}/filename} ${${scope}/252:string}
sleep 30
SCRIPT
make -C "$sources/src" -j"$(nproc)" NO_WERROR=1 "EMBED=$output/temoin.ipxe" bin/undionly.kkpxe bin-x86_64-efi/snponly.efi
cp "$sources/src/bin/undionly.kkpxe" "$output/pxeboot.n12"
cp "$sources/src/bin-x86_64-efi/snponly.efi" "$output/bootmgfw.efi"
