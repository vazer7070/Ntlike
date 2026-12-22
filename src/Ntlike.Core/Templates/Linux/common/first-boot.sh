
# Premier démarrage.

# Active l'unité qui exécute une fois, au premier démarrage, les étapes déposées dans /var/lib/ntlike.
ntl_first_boot_enable() {
    ntl_write /etc/systemd/system/ntlike-first-boot.service 0644 '[Unit]
Description=NTLike, premier démarrage
Wants=network-online.target
After=network-online.target
ConditionPathExists=/var/lib/ntlike/run.sh

[Service]
Type=oneshot
Environment=NTL_MOMENT=firstboot
ExecStart=/bin/bash /var/lib/ntlike/run.sh
ExecStartPost=/bin/rm -rf /var/lib/ntlike
TimeoutStartSec=infinity

[Install]
WantedBy=multi-user.target
'
    systemctl --root="${NTL_TARGET:-/}" enable ntlike-first-boot.service
}
