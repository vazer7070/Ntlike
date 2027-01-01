#!/usr/bin/env bash
# Réseau d'essai isolé : un serveur qui répond comme WDS (serveur-wds.py), un serveur DHCP ordinaire, un serveur web et des
# postes QEMU qui démarrent par le réseau.
#
#   wds.sh <dossier de travail> start                         monte le réseau et ses serveurs ; état dans <travail>/etat.json, web dans <travail>/web
#   wds.sh <dossier de travail> boot <nom> bios|uefi <attendu> <secondes> [touches]
#                                                             démarre un poste, jusqu'au texte attendu (console, TFTP ou web) ;
#                                                             touches : envoyées au menu dès qu'il paraît (noms de QEMU, ex. « down ret »)
#   wds.sh <dossier de travail> stop                          arrête et efface le réseau
#
# Tout vit dans des espaces de noms (réseau, montages, processus) : arrêter le premier processus efface le réseau d'essai.
set -euo pipefail

work=$(mkdir -p "$1" && cd "$1" && pwd)
verb=$2
shift 2
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
server=10.78.0.1
run="$work/run"
mkdir -p "$run" "$work"/{web,screens}

inside() { env -u http_proxy -u https_proxy -u HTTP_PROXY -u HTTPS_PROXY -u ALL_PROXY -u all_proxy nsenter -t "$(cat "$run/pid")" -m -n -p -- "$@"; }

start() {
    stop
    mkdir -p "$run"
    setsid unshare -m -n -p --fork --kill-child --mount-proc --propagation private \
        bash -c 'trap : CHLD; while :; do sleep 3600 & wait; done' < /dev/null > /dev/null 2>&1 &
    local parent=$!
    for _ in $(seq 1 50); do pgrep -P "$parent" > "$run/pid" && break; sleep 0.1; done
    inside bash -euc "
        mount -t tmpfs tmpfs /run
        ip link set lo up
        ip link add br0 type bridge
        ip address add $server/24 dev br0
        ip link set br0 up
        ip tuntap add tap0 mode tap
        ip link set tap0 master br0 up
        ip netns add dhcp
        ip link add srv-dhcp type veth peer name eth0 netns dhcp
        ip link set srv-dhcp master br0 up
        ip -n dhcp address add 10.78.0.2/24 dev eth0
        ip -n dhcp link set eth0 up
        nohup ip netns exec dhcp dnsmasq -k --port=0 --user=root --conf-file=/dev/null --interface=eth0 --dhcp-range=10.78.0.100,10.78.0.200 \
            --dhcp-leasefile=/run/leases --log-dhcp --log-facility=- > $run/dhcp.log 2>&1 &
        nohup python3 -I -u $here/serveur-wds.py br0 $server $work/etat.json > $run/wds.log 2>&1 &
        nohup python3 -I -u -m http.server 80 --directory $work/web > $run/web.log 2>&1 &"
    sleep 1
}

boot() {
    local name=$1 firmware=$2 expected=$3 limit=$4 keys=${5:-} serial="$work/screens/$1.serial" vars="$work/screens/$1.vars" code=1 wds web
    # La console de SeaBIOS est recopiée sur le port série ; la carte du poste BIOS porte l'iPXE de QEMU, comme une vraie carte son programme PXE.
    local machine=(-machine "pc,graphics=off" -device "e1000,netdev=lan,mac=52:54:00:78:00:01,bootindex=1")
    if [ "$firmware" = uefi ]; then
        cp /usr/share/OVMF/OVMF_VARS_4M.fd "$vars"
        machine=(-machine q35 -device "virtio-net-pci,netdev=lan,mac=52:54:00:78:00:02,bootindex=1,romfile="
            -drive "if=pflash,format=raw,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.fd" -drive "if=pflash,format=raw,file=$vars")
    fi
    : > "$serial"
    wds=$(wc -l < "$run/wds.log")
    web=$(wc -l < "$run/web.log")
    seen() { cat "$serial"; tail -n "+$((wds + 1))" "$run/wds.log"; tail -n "+$((web + 1))" "$run/web.log"; }
    # « grep -q » s'arrêterait au premier texte trouvé, et le tuyau coupé passerait pour un échec.
    shows() { [ "$(seen | grep -acE "$1" || true)" != 0 ]; }
    monitor() { printf '%s\n' "$@" | timeout 20 socat - "unix-connect:$run/monitor" > /dev/null 2>&1 || true; }
    inside nice -n 10 qemu-system-x86_64 "${machine[@]}" -accel tcg,tb-size=256 -name "$name" -cpu Nehalem -smp 1 -m "${MEMORY:-1024}" -display none -vga std \
        -netdev tap,id=lan,ifname=tap0,script=no,downscript=no -device virtio-rng-pci \
        -serial "file:$serial" -monitor "unix:$run/monitor,server,nowait" -no-reboot &
    local client=$! clock=$SECONDS
    while [ $((SECONDS - clock)) -lt "$limit" ] && kill -0 "$client" 2> /dev/null; do
        if [ -n "$keys" ] && shows 'Windows \(WDS\)'; then
            sleep 1
            monitor "screendump $work/screens/$name-menu.png -f png"
            for key in $keys; do monitor "sendkey $key"; sleep 1; done
            keys=
        fi
        if shows "$expected"; then code=0; break; fi
        sleep 1
    done
    monitor "screendump $work/screens/$name.png -f png" quit
    wait "$client" || true
    seen | tr -d '\0' > "$work/screens/$name.log"
    rm -f "$vars"
    echo "$name ($firmware) : $([ $code = 0 ] && echo obtenu || echo "« $expected » absent") après $((SECONDS - clock)) s"
    return $code
}

stop() {
    if [ -f "$run/pid" ]; then
        kill -9 "$(cat "$run/pid")" 2> /dev/null || true
    fi
    rm -rf "$run"
}

case $verb in
    start) start ;;
    boot) boot "$@" ;;
    stop) stop ;;
    in) inside "$@" ;;
    *) sed -n '2,12p' "$0" >&2; exit 2 ;;
esac
