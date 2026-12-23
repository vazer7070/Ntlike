# Systèmes à la fois live et installés : Fedora, Red Hat, Arch et dérivées.

# ntl_live_start COMMANDES : la session live les exécute à chaque démarrage ; le système installé d'après elle, jamais.
ntl_live_start() {
    ntl_write /usr/lib/ntlike/live-start.sh 0755 "$1"
    ntl_write /etc/systemd/system/ntlike-live.service 0644 '[Unit]
Description=Commandes du support
ConditionKernelCommandLine=|rd.live.image
ConditionKernelCommandLine=|archisobasedir
After=basic.target

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=/bin/bash /usr/lib/ntlike/live-start.sh

[Install]
WantedBy=multi-user.target
'
    mkdir -p /etc/systemd/system/multi-user.target.wants
    ln -sf ../ntlike-live.service /etc/systemd/system/multi-user.target.wants/ntlike-live.service
}

# ntl_live_install SCRIPT : l'installeur de la session live lance ces instructions, celles de media.sh, dans le système qu'il vient d'installer.
ntl_live_install() {
    local folder settings='' last found=''
    ntl_write /usr/lib/ntlike/live-install.sh 0755 "$1"
    if [ -d /usr/share/anaconda ]; then
        found=1
        ntl_write /usr/share/anaconda/post-scripts/50-ntlike.ks 0644 '%post --nochroot --interpreter=/bin/bash --log=/mnt/sysimage/var/log/ntlike-install.log
NTL_ROOT=/mnt/sysimage bash /usr/lib/ntlike/live-install.sh
rm -rf /mnt/sysimage/usr/lib/ntlike /mnt/sysimage/usr/share/anaconda/post-scripts/50-ntlike.ks
%end
'
    fi
    for folder in /usr/share/calamares /etc/calamares; do if [ -f "$folder/settings.conf" ]; then settings=$folder/settings.conf; fi; done
    if [ -n "$settings" ]; then
        found=1
        # Avant le dernier « umount », seul moment où tout est installé et encore monté.
        last=$(grep -nE '^[[:space:]]*-[[:space:]]*umount[[:space:]]*$' "$settings" | tail -n 1 | cut -d: -f1)
        if [ -z "$last" ]; then ntl_warn "Calamares : étape « umount » absente, étapes de fin d'installation non lancées."; return 0; fi
        if ! grep -q 'shellprocess@ntlike' "$settings"; then
            sed -i -E "${last}s/^([[:space:]]*-[[:space:]]*)umount.*/\\1shellprocess@ntlike\\n&/" "$settings"
            if grep -qE '^instances:[[:space:]]*(\[[[:space:]]*\])?[[:space:]]*$' "$settings"; then
                sed -i -E '0,/^instances:/s/^instances:.*/instances:\n- id: ntlike\n  module: shellprocess\n  config: shellprocess-ntlike.conf/' "$settings"
            else sed -i '0,/^sequence:/s/^sequence:/instances:\n- id: ntlike\n  module: shellprocess\n  config: shellprocess-ntlike.conf\n\n&/' "$settings"; fi
        fi
        ntl_write "${settings%/*}/modules/shellprocess-ntlike.conf" 0644 '---
dontChroot: true
timeout: 14400
script:
    - "-/usr/bin/bash /usr/lib/ntlike/live-calamares.sh"
'
        # shellcheck disable=SC2016
        ntl_write /usr/lib/ntlike/live-calamares.sh 0755 '#!/bin/bash
NTL_ROOT=$(findmnt -rn -o TARGET | grep -xE "/tmp/calamares-root-[^/]*" | tail -n 1)
export NTL_ROOT
[ -n "$NTL_ROOT" ] || exit 0
bash /usr/lib/ntlike/live-install.sh
rm -rf "$NTL_ROOT/usr/lib/ntlike"
'
    fi
    if [ -z "$found" ]; then ntl_warn "Session live sans installeur connu : étapes de fin d'installation non lancées."; fi
}
