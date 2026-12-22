#!/usr/bin/env bash
# Essai complet du démarrage réseau : publication du WinPE, trois serveurs DHCP, menu de FOG, capture et déploiement par FOS.
# Usage : sudo essai.sh <dossier de travail> <dépôt fogproject>. Voir README.md.
set -euo pipefail

work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
failures=0
pxe() { bash "$here/pxe.sh" "$work" "$@"; }
step() { echo "== $*"; }
check() { if "$@"; then return; fi; echo "ÉCHEC : $*" >&2; failures=$((failures + 1)); }
ntlike() { # le détail n'est montré qu'en cas d'échec
    local log="$work/run/$1.log"
    if pxe ntlike "$@" > "$log" 2>&1; then grep -E '^ *(Passed|Ok|Warning) ' "$log" || true; return; fi
    cat "$log"; return 1
}

step "Serveur FOG"
pxe start "$2"
trap 'pxe stop' EXIT
pxe media

step "Publication du WinPE et fichiers DHCP"
check ntlike WinPE_IsStoredOnce
check ntlike Dhcp_FilesAreWritten

for server in isc kea dnsmasq; do
    step "DHCP $server"
    pxe dhcp "$server"
    check ntlike Probe_AgreesWithTheMachines poste
    for firmware in bios uefi uefi-http; do
        check pxe boot "$server-$firmware" "$firmware" 'boot\.php HTTP.* 200 ' 120
    done
done

step "Entrée WinPE du menu, dernier fichier chargé"
check pxe boot winpe-bios bios 'boot\.wim HTTP.* 200 ' 240
check pxe boot winpe-uefi uefi 'Loaded bootmgfw\.efi' 240
check pxe boot winpe-uefi-sb uefi-sb 'Verification failed|Loaded bootmgfw\.efi' 240 # le chargeur factice n'est pas signé

step "Pilotes par modèle, capture et déploiement"
model=(-smbios 'type=1,manufacturer=Dell Inc.,product=Latitude Essai 5450')
export MEMORY=2048
check ntlike Drivers_ArePublished
check ntlike Windows_HivesAreWritten
pxe disk
check pxe task Capture_IsCancelled annulation uefi 'Pre_Stage1' 400 -drive "file=$work/disks/source.raw,format=raw,if=virtio"
pxe disk
check pxe task Capture_IsFollowedToTheEnd capture bios arret 900 "${model[@]}" -drive "file=$work/disks/source.raw,format=raw,if=ide"
check env MAC=52:54:00:77:00:02 bash "$here/pxe.sh" "$work" task Deployment_IsFollowedToTheEnd deploiement bios arret 900 "${model[@]}" \
    -drive "file=$work/disks/cible.raw,format=raw,if=ide"
check pxe deployed Latitude-Essai/net/reseau.inf

step "Mot de passe de jonction au domaine"
check ntlike AdPassword_IsSent
check pxe ad-password

echo "== $([ $failures = 0 ] && echo 'Essai réussi' || echo "$failures échec(s)") en $((SECONDS / 60)) min"
[ $failures = 0 ]
