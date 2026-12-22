#!/usr/bin/env bash
# Réseau d'essai isolé : un serveur FOG complet (web, SSH, TFTP, NFS), des serveurs DHCP et des postes QEMU qui démarrent par
# le réseau. Voir README.md.
#
#   pxe.sh <dossier de travail> start <dépôt fogproject>     monte le réseau et le serveur FOG
#   pxe.sh <dossier de travail> dhcp isc|kea|dnsmasq         sert la configuration écrite par NTLike dans <travail>/pxe
#   pxe.sh <dossier de travail> boot <nom> bios|uefi|uefi-sb|uefi-http [options QEMU…]
#   pxe.sh <dossier de travail> in|probe <commande…>         lance une commande sur le serveur, ou depuis un autre poste
#   pxe.sh <dossier de travail> stop                         arrête et démonte tout
#
# Tout vit dans des espaces de noms (réseau, montages, processus) : arrêter le premier processus efface le réseau d'essai.
set -euo pipefail

work=$(mkdir -p "$1" && cd "$1" && pwd)
verb=$2
shift 2
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
server=10.77.0.1
run="$work/run"
mkdir -p "$run" "$work"/{dl,images,base,tftp,pxe,screens}

inside() { nsenter -t "$(cat "$run/pid")" -m -n -p -- "$@"; }

download() { # <adresse> <fichier> : fichier publié avec son empreinte .sha256
    [ -f "$work/dl/$2" ] && return
    curl -sSfL --retry 3 -o "$work/dl/$2.part" "$1/$2"
    curl -sSfL --retry 3 -o "$work/dl/$2.sha256" "$1/$2.sha256"
    [ "$(sha256sum "$work/dl/$2.part" | cut -d' ' -f1)" = "$(cut -d' ' -f1 "$work/dl/$2.sha256")" ] || { echo "Empreinte incorrecte : $2" >&2; exit 1; }
    mv "$work/dl/$2.part" "$work/dl/$2"
}

network() {
    setsid unshare -m -n -p --fork --kill-child --mount-proc --propagation private \
        bash -c 'trap : CHLD; while :; do sleep 3600 & wait; done' < /dev/null > /dev/null 2>&1 &
    local parent=$!
    for _ in $(seq 1 50); do pgrep -P "$parent" > "$run/pid" && break; sleep 0.1; done
    # Copies privées de /etc, /opt et /run : comptes, dossier de FOG et fichiers des services restent dans l'essai.
    mkdir -p "$work"/layers/{etc,etc-work,opt,opt-work} /images /tftpboot
    inside bash -euc "
        mount -t overlay overlay -o lowerdir=/etc,upperdir=$work/layers/etc,workdir=$work/layers/etc-work /etc
        mount -t overlay overlay -o lowerdir=/opt,upperdir=$work/layers/opt,workdir=$work/layers/opt-work /opt
        mount -t tmpfs tmpfs /run
        mkdir -p /run/lock /run/sshd /opt/fog
        mount --bind $work/base /opt/fog
        mount --bind $work/images /images
        mount --bind $work/tftp /tftpboot
        ip link set lo up
        ip link add br0 type bridge
        ip address add $server/24 dev br0
        ip link set br0 up
        ip tuntap add tap0 mode tap
        ip link set tap0 master br0 up
        for peer in dhcp:2 probe:50; do
            name=\${peer%:*}
            ip netns add \$name
            ip link add srv-\$name type veth peer name eth0 netns \$name
            ip link set srv-\$name master br0 up
            ip -n \$name address add 10.77.0.\${peer#*:}/24 dev eth0
            ip -n \$name link set lo up
            ip -n \$name link set eth0 up
        done"
}

boot_files() { # fichiers de démarrage publiés par FOG pour cette version, et default.ipxe tel que son installeur l'écrit
    local source=$1 version ipxe
    version=$(sed -n "s/.*define('FOG_VERSION', '\([^']*\)').*/\1/p" "$source/packages/web/src/Base/System.php")
    ipxe=$(sed -n "s/.*define('FOG_IPXE_VERSION', '\([^']*\)').*/\1/p" "$source/packages/web/src/Base/System.php")
    download "https://github.com/FOGProject/fog-ipxe/releases/download/$ipxe" "fog-ipxe-$ipxe.tar.gz"
    download "https://github.com/FOGProject/fog-ipxe/releases/download/$ipxe" "fog-ipxe-secureboot-$ipxe.tar.gz"
    download "https://github.com/FOGProject/fos/releases/download/$version" bzImage
    download "https://github.com/FOGProject/fos/releases/download/$version" init.xz
    tar -xzf "$work/dl/fog-ipxe-$ipxe.tar.gz" -C "$work/tftp"
    tar -xzf "$work/dl/fog-ipxe-secureboot-$ipxe.tar.gz" -C "$work/tftp"
    (
        eval "$(sed -n '/^configureDefaultiPXEfile() {/,/^}/p' "$source/lib/common/functions.sh")"
        dots() { :; }; errorStat() { :; }; _resolveNetbootProto() { :; }; _bootServerIp6() { :; }; _urlHost() { echo "$1"; }
        WEB_root=/fog/ NET_fog_server_ip=$server BOOT_url_proto=http tftpdirdst=$work/tftp
        configureDefaultiPXEfile
    )
    chmod -R a+rX "$work/tftp"
}

start() {
    local source
    source=$(cd "$1" && pwd)
    boot_files "$source"
    network
    inside env FOG_ADDRESS=$server FOG_INTERFACE=br0 FOG_CIDR=10.77.0.0/24 FOG_HTTP_PORT=80 FOG_HTTPS_PORT=443 FOG_SSH_PORT=22 \
        FOG_IMAGES=/images FOG_BASE=/opt/fog FOG_TFTP=/tftpboot bash "$here/../start-fog.sh" "$source" "$work/fog"
    cp "$work"/dl/{bzImage,init.xz} "$work/fog/www/fog/service/ipxe/"
    inside bash -c "dnsmasq --port=0 --user=root --pid-file=/run/tftp.pid --conf-file=/dev/null --enable-tftp --tftp-root=/tftpboot --log-facility=$run/tftp.log"
}

stop() {
    if [ -f "$run/pid" ]; then
        kill -9 "$(cat "$run/pid")" 2> /dev/null || true
        rm -f "$run/pid"
    fi
    rmdir /images /tftpboot 2> /dev/null || true
}

case $verb in
    start) start "$@" ;;
    stop) stop ;;
    in) inside "$@" ;;
    probe) inside ip netns exec probe "$@" ;;
    *) sed -n '2,12p' "$0" >&2; exit 2 ;;
esac
