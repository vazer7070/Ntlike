#!/usr/bin/env bash
# Essai complet d'iPXE servi par WDS : script du serveur sur un Windows simulé, postes BIOS et UEFI qui démarrent jusqu'au noyau de Linux, puis
# Windows par le menu, et retrait. Voir README.md.
# Usage : sudo essai.sh <dossier de travail> <ISO Linux> <dossier des programmes> [programme UEFI : snponly.efi] [dossier de temoin.sh]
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

image() { # WinPE factice : ce que wimboot lit dans une image, avec le témoin ou iPXE à la place du programme de Windows
    local tree="$work/image/Windows"
    mkdir -p "$tree"/Boot/{EFI,DVD/EFI}
    if [ -n "$witness" ]; then cp "$witness/bootmgfw.efi" "$tree/Boot/EFI/"; else cp "$programs/$uefi" "$tree/Boot/EFI/bootmgfw.efi"; fi
    { printf 'regf'; head -c 16380 /dev/zero; } > "$tree/Boot/DVD/EFI/BCD"
    { printf '$SDI0001'; head -c 3170296 /dev/zero; } > "$tree/Boot/DVD/EFI/boot.sdi"
    wimlib-imagex capture "$work/image" "$work/boot.wim" WinPE --boot --compress=none > /dev/null
    rm -rf "$work/image"
}

server() { # <options du script> : lance le script généré sur le serveur simulé, qui a cette image de démarrage
    pwsh -NoProfile -Command "\$ErrorActionPreference = 'Stop'; . '$here/Serveur-Simule.ps1' -State '$work/etat.json' -Root '$work/serveur'
        if (\$global:Fake.Images.Count -eq 0) { Add-FakeImage -File boot.wim -Name Essai; Copy-Item '$work/boot.wim' '$work/serveur/RemoteInstall/Boot/x64/Images/boot.wim' }
        function dism.exe { wimlib-imagex dir ((@(\$args -like '/ImageFile:*')[0]) -replace '^[^:]*:') 1 | ForEach-Object { \$_.Replace('/', '\\') } }
        & '$work/PXE/Set-NtlikeWdsBoot.ps1' $*"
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
image
ln -sfn "$work/serveur/RemoteInstall/Boot" "$work/web/ntlike-wds"

trap 'network stop' EXIT
for way in tftp web; do
    step "Serveur WDS, images par $way"
    boot="$work/serveur/RemoteInstall/Boot"
    kept="$work/serveur/Windows/System32/RemInst/Boot/x86/wdsnbp.com"
    bios='TFTP [Bb]oot.NTLike.wds.x86.wdsnbp\.com ->'
    image='TFTP [Bb]oot.x64.Images.boot\.wim ->'
    options='-Iis:$false'
    if [ $way = web ]; then
        image='GET /ntlike-wds/x64/Images/boot\.wim HTTP.* 200 '
        options="-Iis -WebFolder '$work/web/ntlike/Essai-WDS'"
    fi

    server -Remove
    if [ -n "$witness" ]; then
        # Le témoin affiche ce qu'un programme de Windows lit dans les réponses DHCP qu'iPXE lui rend ; lancé par wimboot, il n'en reçoit aucune.
        cp "$witness/wdsnbp.com" "$kept"
        cp "$witness/wdsnbp.com" "$boot/x86/"
        bios='TEMOIN (dhcp|reponse) 10\.78\.0\.1 boot.x86.wdsnbp\.com .Tmp.x64\{0123\}\.bcd'
        image='TEMOIN dhcp'
    fi

    server "$options"
    network start
    for firmware in bios uefi; do
        check network boot "$way-$firmware" $firmware 'Linux version|Select a language' 240
        check network boot "$way-$firmware-windows" $firmware "$([ $firmware = bios ] && echo "$bios" || echo "$image")" 180 "down ret"
    done
    network stop
    server -Remove
    check cmp "$kept" "$boot/x86/wdsnbp.com"
    check test ! -e "$boot/NTLike" -a ! -e "$boot/../autoexec.ipxe"
done

echo "== $([ $failures = 0 ] && echo 'Essai réussi' || echo "$failures échec(s)") en $((SECONDS / 60)) min"
[ $failures = 0 ]
