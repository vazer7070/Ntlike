# Distribution WSL : ce que Windows lit en l'installant, et ce qui gêne WSL dans un système fait pour une machine.

# ntl_wsl_system NOM COMPTE DEMANDE SYSTEMD ICÔNE : NOM sous lequel elle s'enregistre, COMPTE ouvert par défaut, DEMANDE=1 : le premier lancement crée
# un compte s'il n'y en a pas, SYSTEMD=true|false, ICÔNE=1 : entrée wsl-icon. Vide : ce que dit déjà le système, sinon le choix habituel.
ntl_wsl_system() {
    local file=/etc/wsl-distribution.conf name=$1 user=$2 ask=$3 systemd=$4 icon=$5 version path uid='' existing=''
    if [ -e "$file" ]; then existing=1; fi
    if [ -z "$name" ] && ! grep -qsi '^[[:space:]]*defaultName[[:space:]]*=' "$file"; then
        name=${NTL_ID^}${NTL_VERSION:+-$NTL_VERSION}
    fi
    if [ -n "$name" ]; then ntl_desktop_ini "$file" oobe defaultName "$name"; fi

    if [ -n "$user" ]; then
        uid=$(id -u -- "$user" 2>/dev/null) || ntl_warn "Compte absent de ce système : $user"
        ntl_desktop_ini /etc/wsl.conf user default "$user"
    else
        uid=$(awk -F: '$3 >= 1000 && $3 < 60000 { print $3; exit }' /etc/passwd)
    fi
    if [ -n "$uid" ]; then
        ntl_desktop_ini "$file" oobe defaultUid "$uid"
        # Le compte est là : rien à demander.
        if [ -z "$existing" ] || [ -n "$user" ]; then sed -i '/^[[:space:]]*command[[:space:]]*=/Id' "$file"; fi
    elif [ "$ask" = 1 ] && ! grep -qsi '^[[:space:]]*command[[:space:]]*=' "$file"; then
        ntl_wsl_account
        ntl_desktop_ini "$file" oobe command /usr/local/lib/ntlike/wsl-account.sh
        ntl_desktop_ini "$file" oobe defaultUid 1000
    elif [ "$ask" = 0 ]; then
        sed -i '/^[[:space:]]*command[[:space:]]*=/Id' "$file"
    fi

    if [ -n "$icon" ]; then
        ntl_copy wsl-icon /usr/share/wsl/ntlike.ico
        chmod 0644 /usr/share/wsl/ntlike.ico
        ntl_desktop_ini "$file" shortcut icon /usr/share/wsl/ntlike.ico
    fi
    if ! grep -qsi '^\[shortcut\]' "$file"; then ntl_desktop_ini "$file" shortcut enabled true; fi
    if ! grep -qsi '^\[windowsterminal\]' "$file"; then ntl_desktop_ini "$file" windowsterminal enabled true; fi
    if [ -z "$systemd" ] && ! grep -qsi '^[[:space:]]*systemd[[:space:]]*=' /etc/wsl.conf && [ -x /usr/lib/systemd/systemd ]; then systemd=true; fi
    if [ -n "$systemd" ]; then ntl_desktop_ini /etc/wsl.conf boot systemd "$systemd"; fi
    for path in "$file" /etc/wsl.conf; do
        if [ -e "$path" ]; then chown 0:0 -- "$path"; chmod 0644 -- "$path"; fi
    done

    # WSL apporte son noyau.
    ntl_kernel_versions
    for version in "${NTL_KERNELS[@]}"; do ntl_kernel_remove_one "$version" || ntl_warn "Noyau laissé dans la distribution : $version"; done
    find /boot -maxdepth 1 \( -name 'vmlinu*' -o -name 'initrd*' -o -name 'initramfs*' \) ! -type d -delete
    if [ -n "$existing" ]; then return 0; fi
    ntl_wsl_units
    # WSL les écrit lui-même ; les partitions de fstab n'existent pas chez lui.
    rm -f -- /etc/resolv.conf
    if [ -f /etc/fstab ]; then sed -i -E 's/^([^#[:space:]]+[[:space:]]+(\/|\/boot|\/boot\/efi|\/efi|none|swap)[[:space:]].*)$/# \1/; s/^[[:space:]]*(((PART)?(UUID|LABEL)|ID)=|\/dev\/).*$/# &/' /etc/fstab; fi
}

# Services que Microsoft demande d'écarter : le réseau, la console et /tmp viennent de WSL.
ntl_wsl_units() {
    local unit scope
    [ -x /usr/bin/systemctl ] || return 0
    for unit in console-getty.service systemd-resolved.service systemd-networkd.service systemd-networkd.socket systemd-networkd-wait-online.service NetworkManager.service \
        NetworkManager-wait-online.service systemd-tmpfiles-setup.service systemd-tmpfiles-clean.service systemd-tmpfiles-clean.timer systemd-tmpfiles-setup-dev-early.service \
        systemd-tmpfiles-setup-dev.service tmp.mount; do
        for scope in system user; do
            if [ -e "/usr/lib/systemd/$scope/$unit" ]; then
                mkdir -p -- "/etc/systemd/$scope"
                ln -sfn /dev/null "/etc/systemd/$scope/$unit"
            fi
        done
    done
}

# Compte demandé à la première ouverture ; WSL n'ouvre rien tant que ce programme échoue.
ntl_wsl_account() {
    # shellcheck disable=SC2016
    ntl_write /usr/local/lib/ntlike/wsl-account.sh 0755 '#!/bin/bash
set -u
if getent passwd 1000 >/dev/null; then exit 0; fi
groups=
for name in adm cdrom sudo wheel dip plugdev; do if getent group "$name" >/dev/null; then groups=${groups:+$groups,}$name; fi; done
while true; do
    read -r -p "Nom du compte à créer : " name || exit 1
    if useradd --uid 1000 --create-home --shell /bin/bash ${groups:+--groups "$groups"} -- "$name"; then break; fi
done
until passwd -- "$name"; do :; done
'
}
