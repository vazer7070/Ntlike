# Premier démarrage, et ce dont les étapes ont besoin sur le poste.
#
# NTL_ASKED : fichier qui note un redémarrage demandé ; absent pendant la construction.

# Présents dans une session d'essai seulement : l'image y est la même que celle du poste installé, dont les étapes attendent. Casper est
# essayé sur Xubuntu 20.04 ; live-boot, dracut (dmsquash-live) et archiso viennent de leur documentation.
NTL_LIVE_PATHS=(/cdrom/casper /rofs /run/live /run/initramfs/live /run/archiso)

ntl_live_session() {
    local path
    for path in "${NTL_LIVE_PATHS[@]}"; do if [ -e "$path" ]; then return 0; fi; done
    return 1
}

# ntl_first_boot_enable ATTENDRE : active l'unité qui exécute une fois, au premier démarrage, les étapes déposées dans /var/lib/ntlike.
# ATTENDRE=1 : l'écran de connexion n'apparaît qu'à la fin. L'unité et le dossier sont retirés par run.sh.
ntl_first_boot_enable() {
    local hold='' type=exec path live=''
    if [ "${1:-1}" = 1 ]; then
        # systemd-user-sessions ouvre les sessions : consoles et écran de connexion viennent après lui.
        hold='Before=systemd-user-sessions.service display-manager.service
' type=oneshot
    fi
    for path in "${NTL_LIVE_PATHS[@]}"; do live+="ConditionPathExists=!$path"$'\n'; done
    ntl_write /etc/systemd/system/ntlike-first-boot.service 0644 "[Unit]
Description=NTLike, premier démarrage
After=network.target dbus.service dbus-broker.service systemd-tmpfiles-setup.service systemd-hostnamed.service cloud-config.service
${hold}ConditionPathExists=/var/lib/ntlike/run.sh
$live
[Service]
Type=$type
Environment=NTL_MOMENT=firstboot NTL_HOLD=${1:-1}
ExecStart=/bin/bash /var/lib/ntlike/run.sh
TimeoutStartSec=infinity
KillMode=mixed

[Install]
WantedBy=multi-user.target
"
    ntl_service enable ntlike-first-boot.service
}

# Demande le redémarrage du poste après l'étape, ou à la fin, selon son réglage. Sans effet pendant la construction.
ntl_restart() {
    if [ -n "${NTL_ASKED:-}" ]; then : >"$NTL_ASKED"; fi
}

# Une route par défaut existe, en IPv4 ou en IPv6.
ntl_network_ready() {
    awk '$2 == "00000000" && $8 == "00000000" && $1 != "lo" { found = 1 } END { exit !found }' /proc/net/route 2>/dev/null ||
        awk '$1 ~ /^0+$/ && $2 == "00" && $10 != "lo" { found = 1 } END { exit !found }' /proc/net/ipv6_route 2>/dev/null
}

# ntl_network_wait [SECONDES] : attend une route par défaut ; échoue au bout du délai. Immédiat pendant la construction ; court pendant
# l'installation, où l'installeur a déjà réglé le réseau.
ntl_network_wait() {
    local end=${1:-${NTL_NETWORK_TIMEOUT:-300}}
    case $NTL_MOMENT in image) return 0 ;; install) if [ "$end" -gt 5 ]; then end=5; fi ;; esac
    end=$((SECONDS + end))
    until ntl_network_ready; do
        if [ "$SECONDS" -ge "$end" ]; then return 1; fi
        sleep 2
    done
}

# ntl_retry ESSAIS COMMANDE… : recommence une commande qui échoue, en attendant 5, 10, 15 secondes…
ntl_retry() {
    local count=$1 try=1 code
    shift
    while :; do
        code=0
        "$@" || code=$?
        if [ "$code" = 0 ] || [ "$try" -ge "$count" ]; then return "$code"; fi
        printf 'Essai %s sur %s : code %s\n' "$try" "$count" "$code"
        sleep $((try * 5))
        try=$((try + 1))
    done
}

# ntl_timeout MINUTES COMMANDE… : arrête une commande trop longue (code 124) ; 0 = sans limite. COMMANDE est un programme, pas une fonction.
ntl_timeout() {
    local minutes=$1
    shift
    if [ "$minutes" -gt 0 ]; then timeout -k 30 "${minutes}m" "$@"; else "$@"; fi
}
