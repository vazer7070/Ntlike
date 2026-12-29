#!/usr/bin/env bash
# Réseau d'essai isolé : un serveur FOG complet (web, SSH, TFTP, NFS), des serveurs DHCP et des postes QEMU qui démarrent par
# le réseau. Voir README.md.
#
#   pxe.sh <dossier de travail> start <dépôt fogproject>     monte le réseau et le serveur FOG
#   pxe.sh <dossier de travail> dhcp isc|kea|dnsmasq         sert la configuration écrite par NTLike dans <travail>/pxe
#   pxe.sh <dossier de travail> boot <nom> bios|uefi|uefi-sb|uefi-http <attendu> <secondes> [options QEMU…]
#                                                            démarre un poste, jusqu'au texte attendu (console ou journal web), ou « arret »
#   pxe.sh <dossier de travail> ntlike <étape> [poste]        lance une étape de PxeFieldTests (projet de tests déjà compilé)
#   pxe.sh <dossier de travail> task <étape> <arguments de boot…>
#                                                            lance une étape qui attend un poste, et démarre ce poste
#   pxe.sh <dossier de travail> ad-password                  relit le mot de passe envoyé par l'étape AdPassword_IsSent
#   pxe.sh <dossier de travail> media|disk                   crée le WinPE factice, ou les disques de capture et de déploiement
#   pxe.sh <dossier de travail> deployed <pilote>            vérifie le disque déployé
#   pxe.sh <dossier de travail> in|probe <commande…>         lance une commande sur le serveur, ou depuis un autre poste
#   pxe.sh <dossier de travail> stop                         arrête, démonte et efface tout, sauf les fichiers téléchargés
#
# Tout vit dans des espaces de noms (réseau, montages, processus) : arrêter le premier processus efface le réseau d'essai.
set -euo pipefail

work=$(mkdir -p "$1" && cd "$1" && pwd)
verb=$2
shift 2
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
server=10.77.0.1
run="$work/run"
folders() { mkdir -p "$run" "$work"/{dl,images,base,tftp,pxe,screens,disks}; }
folders

inside() { env -u http_proxy -u https_proxy -u HTTP_PROXY -u HTTPS_PROXY -u ALL_PROXY -u all_proxy nsenter -t "$(cat "$run/pid")" -m -n -p -- "$@"; }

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
            ip -n \$name route add default via $server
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

administrator() { # compte SSH de l'administrateur du serveur FOG, avec sudo
    local password
    password=$(openssl rand -hex 16)
    printf '%s\n' "ntlike-admin:$password" | inside bash -c 'useradd --create-home --home-dir /opt/ntlike-admin --shell /bin/bash ntlike-admin 2> /dev/null
        chpasswd; echo "ntlike-admin ALL=(ALL) ALL" > /etc/sudoers.d/ntlike-admin; chmod 440 /etc/sudoers.d/ntlike-admin'
    printf 'NTLIKE_FOG_SSH_USER=ntlike-admin\nNTLIKE_FOG_SSH_PASSWORD=%s\n' "$password" >> "$work/fog/fog.env"
}

start() {
    local source
    source=$(cd "$1" && pwd)
    stop
    folders
    boot_files "$source"
    network
    inside env FOG_ADDRESS=$server FOG_INTERFACE=br0 FOG_CIDR=10.77.0.0/24 FOG_HTTP_PORT=80 FOG_HTTPS_PORT=443 FOG_SSH_PORT=22 \
        FOG_SSH_ADMIN=ntlike-admin FOG_IMAGES=/images FOG_BASE=/opt/fog FOG_TFTP=/tftpboot bash "$here/../start-fog.sh" "$source" "$work/fog"
    cp "$work"/dl/{bzImage,init.xz} "$work/fog/www/fog/service/ipxe/"
    ln -sfn /tftpboot "$work/fog/www/boot"
    administrator
    nfs
    inside bash -c "dnsmasq --port=0 --user=root --pid-file=/run/tftp.pid --conf-file=/dev/null --enable-tftp --tftp-root=/tftpboot --log-facility=$run/tftp.log"
}

nfs() { # partage /images comme le fait l'installeur de FOG, par un serveur NFS sans module du noyau
    cat > "$run/ganesha.conf" <<CONF
NFS_CORE_PARAM { Protocols = 3; NFS_Port = 2049; MNT_Port = 20048; Enable_NLM = false; Enable_RQUOTA = false; }
EXPORT_DEFAULTS { Squash = All_Squash; Anonymous_Uid = $(inside id -u fogproject); Anonymous_Gid = $(inside id -g fogproject); SecType = sys; Transports = TCP, UDP; }
EXPORT { Export_Id = 1; Path = /images; Pseudo = /images; Access_Type = RO; Tag = images; FSAL { Name = VFS; } }
EXPORT { Export_Id = 2; Path = /images/dev; Pseudo = /images/dev; Access_Type = RW; Tag = dev; FSAL { Name = VFS; } }
CONF
    inside bash -c "touch /images/.mntcheck /images/dev/.mntcheck; mkdir -p /run/ganesha /var/run/ganesha /run/rpcbind
        rpcbind -w; ganesha.nfsd -f $run/ganesha.conf -L $run/ganesha.log -p /run/ganesha.pid"
}

disk() { # disque MBR d'une partition NTFS : un dossier Windows, ses ruches, et assez de données pour que la progression se voie
    local part="$work/disks/partition.img" mount="$work/disks/mount" start=2048 sectors=$((1200 * 2048))
    mkdir -p "$mount"
    truncate -s $((sectors * 512)) "$part"
    mkntfs -Q -F -L Windows -p $start -S 63 -H 255 -s 512 "$part" > "$run/mkntfs.log" 2>&1
    inside bash -ec "ntfs-3g $part $mount
        cp -r $work/windows $mount/Windows
        mkdir -p $mount/Windows/{Setup/Scripts,explorer} $mount/Users
        printf '@echo off\r\necho existant\r\n' > $mount/Windows/Setup/Scripts/SetupComplete.cmd
        head -c 250M /dev/urandom > $mount/Windows/explorer/donnees.bin
        umount $mount"
    rm -f "$work/disks/source.raw" "$work/disks/cible.raw"
    truncate -s $(((start + sectors + 2048) * 512)) "$work/disks/source.raw"
    dd if="$part" of="$work/disks/source.raw" bs=1M seek=1 conv=notrunc,sparse status=none
    # Entrée de partition : active, type 7 (NTFS).
    { head -c 440 /dev/zero; printf 'NTLK\0\0\x80\xfe\xff\xff\x07\xfe\xff\xff'; le32 $start; le32 $sectors; head -c 48 /dev/zero; printf '\x55\xaa'; } \
        | dd of="$work/disks/source.raw" conv=notrunc status=none
    truncate -s 4G "$work/disks/cible.raw"
    rm -f "$part"
}

deployed() { # le disque déployé contient les seuls pilotes attendus, install.cmd et l'appel de SetupComplete.cmd
    inside bash -ec "mkdir -p /run/cible
        dd if=$work/disks/cible.raw of=$work/disks/partition.img bs=1M skip=1 conv=sparse status=none
        trap 'cd /; umount -q /run/cible || true; rm -f $work/disks/partition.img' EXIT
        ntfs-3g -o ro $work/disks/partition.img /run/cible
        cd /run/cible/Windows/Setup
        [ \"\$(cd NTLikeDrivers && find . -type f | sort | tr '\n' ' ')\" = './$1 ./install.cmd ./install.ps1 ' ]
        [ \"\$(grep -c 'NTLikeDrivers.install.cmd' Scripts/SetupComplete.cmd)\" = 1 ]
        grep -q existant Scripts/SetupComplete.cmd"
    echo "Pilotes déposés : $1"
}

le32() { printf "$(printf '\\x%02x\\x%02x\\x%02x\\x%02x' $(($1 & 255)) $(($1 >> 8 & 255)) $(($1 >> 16 & 255)) $(($1 >> 24 & 255)))"; }

media() { # WinPE factice : les signatures attendues par FOG et wimboot, un exécutable UEFI à la place du chargeur, 96 Mo de données
    local tree="$work/media-tree/Windows"
    mkdir -p "$work"/media/{Boot,sources} "$tree/Boot/EFI" "$tree/System32"
    cp "$work/tftp/ipxe.efi" "$tree/Boot/EFI/bootmgfw.efi"
    head -c 96M /dev/urandom > "$tree/System32/donnees.bin"
    wimlib-imagex capture "$work/media-tree" "$work/media/sources/boot.wim" WinPE --boot --compress=none > /dev/null
    { printf 'regf'; head -c 16380 /dev/zero; } > "$work/media/Boot/BCD"
    { printf '$SDI0001'; head -c 3170296 /dev/zero; } > "$work/media/Boot/boot.sdi"
    rm -rf "$work/media-tree"
}

dhcp() { # sert la configuration générée ; la précédente est arrêtée
    local config="$work/pxe" log="$run/dhcp-$1.log"
    inside bash -c 'for f in /run/dhcp-*.pid; do [ -f "$f" ] && kill "$(cat "$f")" && rm -f "$f"; done; sleep 1' || true
    : > "$log"
    case $1 in
        isc)
            inside bash -c ": > /run/leases; dhcpd -4 -t -cf $config/dhcpd.conf 2> $log && { nohup dhcpd -4 -f -d -cf $config/dhcpd.conf -lf /run/leases -pf /run/dhcpd.pid br0 >> $log 2>&1 & echo \$! > /run/dhcp-isc.pid; }" ;;
        kea)
            inside bash -c "mkdir -p /run/kea /var/lib/kea; export KEA_PIDFILE_DIR=/run/kea KEA_LOCKFILE_DIR=/run/kea
                kea-dhcp4 -t $config/kea-dhcp4.conf >> $log 2>&1 && { nohup kea-dhcp4 -c $config/kea-dhcp4.conf >> $log 2>&1 & echo \$! > /run/dhcp-kea.pid; }" ;;
        dnsmasq)
            inside bash -c "nohup ip netns exec dhcp dnsmasq -k --port=0 --user=root --conf-file=/dev/null --interface=eth0 --dhcp-range=10.77.0.100,10.77.0.200 --dhcp-leasefile=/run/leases-other --log-dhcp --log-facility=- > $run/dhcp-other.log 2>&1 & echo \$! > /run/dhcp-other.pid
                nohup dnsmasq -k --user=root --interface=br0 --conf-file=$config/dnsmasq-proxy.conf --log-facility=- > $log 2>&1 & echo \$! > /run/dhcp-proxy.pid" ;;
    esac
    sleep 2
}

boot() {
    local name=$1 firmware=$2 expected=$3 limit=$4 serial="$work/screens/$1.serial" web="$work/fog/run/nginx-access.log" start code=1
    shift 4
    local machine=(-machine q35) nic=(-device virtio-net-pci,netdev=lan,mac="${MAC:-52:54:00:77:00:01}",bootindex=1,romfile=) files=/usr/share/OVMF vars="$work/screens/$name.vars"
    case $firmware in
        # La console SeaBIOS est recopiée sur le port série ; la carte porte l'iPXE de QEMU.
        bios) machine=(-machine pc,graphics=off); nic=(-device e1000,netdev=lan,mac="${MAC:-52:54:00:77:00:01}",bootindex=1) ;;
        uefi | uefi-http) cp $files/OVMF_VARS_4M.fd "$vars"
            machine+=(-drive if=pflash,format=raw,readonly=on,file=$files/OVMF_CODE_4M.fd -drive if=pflash,format=raw,file="$vars")
            [ "$firmware" = uefi ] || for option in IPv4PXESupport IPv6PXESupport IPv6Support; do
                machine+=(-fw_cfg "name=opt/org.tianocore/$option,string=n")
            done ;;
        uefi-sb) cp $files/OVMF_VARS_4M.ms.fd "$vars"
            machine=(-machine q35,smm=on -global driver=cfi.pflash01,property=secure,value=on
                -drive if=pflash,format=raw,readonly=on,file=$files/OVMF_CODE_4M.ms.fd -drive if=pflash,format=raw,file="$vars") ;;
    esac
    : > "$serial"
    start=$(wc -l < "$web")
    inside nice -n 10 qemu-system-x86_64 "${machine[@]}" -accel tcg,tb-size=256 -name "$name" -cpu "${CPU:-Nehalem}" -smp 1 -m "${MEMORY:-1536}" -display none -vga std \
        -netdev tap,id=lan,ifname=tap0,script=no,downscript=no "${nic[@]}" -device virtio-rng-pci \
        -serial "file:$serial" -monitor "unix:$run/monitor,server,nowait" -no-reboot "$@" &
    local client=$! clock=$SECONDS
    while [ $((SECONDS - clock)) -lt "$limit" ] && kill -0 "$client" 2> /dev/null; do
        if { cat "$serial"; tail -n "+$((start + 1))" "$web"; } | grep -aqE "$expected"; then code=0; break; fi
        sleep 1
    done
    [ "$expected" != arret ] || kill -0 "$client" 2> /dev/null || code=0
    [ -n "${LINGER:-}" ] && [ $code = 0 ] && sleep "$LINGER"
    echo "screendump $work/screens/$name.png -f png
quit" | timeout 20 socat - "unix-connect:$run/monitor" > /dev/null 2>&1 || true
    wait "$client" || true
    tail -n "+$((start + 1))" "$web" > "$work/screens/$name.web"
    echo "$name ($firmware) : $([ $code = 0 ] && echo obtenu || echo "« $expected » absent") après $((SECONDS - clock)) s"
    return $code
}

ntlike() {
    local where=()
    [ "${2:-serveur}" = poste ] && where=(ip netns exec probe)
    inside "${where[@]}" bash -ec "set -a; . $work/fog/fog.env; NTLIKE_PXE_FIELD=$work; set +a; cd $here/../../../..
        dotnet test tests/Ntlike.Core.Tests/Ntlike.Core.Tests.csproj --no-build -nologo --logger 'console;verbosity=detailed' \
            --filter FullyQualifiedName~PxeFieldTests.$1"
}

task() { # <étape> <arguments de boot…> : le poste démarre quand NTLike le demande, puis l'étape va jusqu'à son verdict
    local step=$1 log="$run/$1.log" follower code=0
    shift
    rm -f "$run/machine"
    ntlike "$step" > "$log" 2>&1 &
    follower=$!
    for _ in $(seq 1 300); do [ -f "$run/machine" ] || ! kill -0 "$follower" 2> /dev/null || { sleep 1; continue; }; break; done
    [ ! -f "$run/machine" ] || boot "$@" || code=1
    wait "$follower" || code=1
    grep -E '^ *([0-9:]{8} |! |Passed|Failed|Assert)|Exception' "$log" || true
    return $code
}

stop() {
    if [ -f "$run/pid" ]; then
        kill -9 "$(cat "$run/pid")" 2> /dev/null || true
        rm -f "$run/pid"
    fi
    local snapins
    snapins=$(cat "$work/fog/run/snapins.path" 2> /dev/null || true)
    [[ $snapins != /tmp/ntlike-fog-snapins.* ]] || rm -rf "$snapins"
    rm -rf "$run" "$work"/{fog,images,base,tftp,layers,disks,windows,drivers,media}
    rmdir /images /tftpboot 2> /dev/null || true
}

case $verb in
    start) start "$@" ;;
    stop) stop ;;
    media) media ;;
    disk) disk ;;
    deployed) deployed "$@" ;;
    dhcp) dhcp "$@" ;;
    boot) boot "$@" ;;
    ntlike) ntlike "$@" ;;
    ad-password) inside php "$here/ad-password.php" "$work/fog/www/fog" "$run/ad-password" ;;
    task) task "$@" ;;
    in) inside "$@" ;;
    probe) inside ip netns exec probe "$@" ;;
    *) sed -n '2,19p' "$0" >&2; exit 2 ;;
esac
