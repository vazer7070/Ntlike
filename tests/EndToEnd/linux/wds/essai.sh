#!/usr/bin/env bash
# Essai complet d'iPXE servi par WDS : script du serveur sur un Windows simulé, postes BIOS et UEFI qui démarrent jusqu'au noyau,
# retour à WDS, puis retrait. Voir README.md.
# Usage : sudo essai.sh <dossier de travail> <ISO Linux> <dossier des programmes iPXE> [programme UEFI : snponly.efi] [dossier de temoin.sh]
set -euo pipefail

work=$(mkdir -p "$1" && cd "$1" && pwd)
iso=$(realpath "$2")
programs=$(realpath "$3")
uefi=${4:-snponly.efi}
witness=${5:+$(realpath "$5")}
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../../../.." && pwd)
failures=0
step() { echo "== $*"; }
check() { if "$@"; then return; fi; echo "ÉCHEC : $*" >&2; failures=$((failures + 1)); }
ntlike() { dotnet run --no-build --project "$root/src/Ntlike.Cli" -- "$@"; }
network() { bash "$here/wds.sh" "$work" "$@"; }
server() { # <comportement de wdsutil> [options du script] : lance le script généré sur le serveur simulé
    local slash=$1
    shift
    pwsh -NoProfile -Command "\$ErrorActionPreference = 'Stop'; . '$here/Serveur-Simule.ps1' -State '$work/etat.json' -Root '$work/serveur' -Slash $slash; & '$work/PXE/Set-NtlikeWdsBoot.ps1' $*"
}

step "Fichiers de NTLike"
cat > "$work/essai.ntlike.json" <<JSON
{ "schemaVersion": 1, "name": "Essai WDS", "system": "linux",
  "deployment": { "pxe": { "enabled": true, "dhcpServers": "wds", "serverAddress": "10.78.0.1", "uefiX64BootFile": "$uefi", "uefiArm64BootFile": "",
    "wds": { "menuSeconds": 5 }, "linux": { "enabled": true, "kernelParameters": [ "console=ttyS0" ] } } } }
JSON
ntlike pxe linux "$work/essai.ntlike.json" --iso "$iso" -o "$work/web/ntlike/Essai-WDS" --yes
ntlike pxe config "$work/essai.ntlike.json" -o "$work/PXE"
ntlike pxe files "$work/essai.ntlike.json" -o "$work/PXE/ipxe" --from "$programs" --yes

trap 'network stop' EXIT
for slash in Garder Refuser; do
    step "Serveur WDS, wdsutil qui $([ $slash = Garder ] && echo 'garde « / »' || echo 'exige « \ »')"
    server $slash
    if [ -n "$witness" ]; then cp "$witness"/{pxeboot.n12,bootmgfw.efi} "$work/serveur/RemoteInstall/Boot/x64/"; fi
    network start
    for firmware in bios uefi; do
        check network boot "$slash-$firmware" $firmware 'Linux version|Select a language' 240
        # Le témoin affiche ce qu'un programme de Windows lit dans les réponses DHCP qu'iPXE lui rend.
        expected='TFTP [Bb]oot.x64.(pxeboot\.n12|bootmgfw\.efi) ->'
        if [ -n "$witness" ]; then expected='TEMOIN (dhcp|reponse) 10\.78\.0\.1 [Bb]oot.x64.(pxeboot\.n12|bootmgfw\.efi) .Tmp.x64\{0123\}\.bcd'; fi
        check network boot "$slash-$firmware-windows" $firmware "$expected" 120 "down ret"
    done
    network stop
    server $slash -Remove
done

echo "== $([ $failures = 0 ] && echo 'Essai réussi' || echo "$failures échec(s)") en $((SECONDS / 60)) min"
[ $failures = 0 ]
