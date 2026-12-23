# Système d'un disque prêt à démarrer, fait sans installeur : ce que celui-ci aurait posé (noyau, chargeurs, réseau, clés, menu).
# Exécuté dans la racine du disque ; la partie qui écrit le disque est dans host/disk.sh.

# ntl_disk_packages : noyau et chargeurs absents, pris dans les dépôts de l'image.
ntl_disk_packages() {
    local names=() machine kernel bios=''
    machine=$(uname -m)
    if [ "$machine" = x86_64 ]; then bios=1; fi
    ntl_kernel_versions
    if [ "${#NTL_KERNELS[@]}" -eq 0 ]; then kernel=$(ntl_disk_kernel); names+=("$kernel"); fi
    case $NTL_FAMILY in
        debian)
            [ "$machine" != aarch64 ] || machine=arm64
            [ "$machine" != x86_64 ] || machine=amd64
            command -v grub-mkconfig >/dev/null || names+=(grub2-common)
            ls /usr/lib/shim/shim*.efi.signed >/dev/null 2>&1 || names+=(shim-signed)
            ls /usr/lib/grub/*-efi-signed/grub*.efi.signed >/dev/null 2>&1 || names+=("grub-efi-$machine-signed")
            [ -z "$bios" ] || [ -d /usr/lib/grub/i386-pc ] || names+=(grub-pc)
            # Sans ces réponses, grub-pc cherche le disque de cette machine.
            [ -z "$bios" ] || printf 'grub-pc grub-pc/install_devices_empty boolean true\n' | debconf-set-selections 2>/dev/null || true
            ;;
        redhat)
            command -v grub2-mkconfig >/dev/null || names+=(grub2-tools)
            command -v dracut >/dev/null || names+=(dracut)
            [ "$machine" = x86_64 ] && machine=x64 || machine=aa64
            ls /boot/efi/EFI/*/"shim$machine.efi" >/dev/null 2>&1 || names+=("shim-$machine")
            ls /boot/efi/EFI/*/"grub$machine.efi" >/dev/null 2>&1 || names+=("grub2-efi-$machine")
            [ -z "$bios" ] || [ -d /usr/lib/grub/i386-pc ] || names+=(grub2-pc-modules)
            ;;
        suse)
            command -v dracut >/dev/null || names+=(dracut)
            [ -d "/usr/share/grub2/$machine-efi" ] || [ -d "/usr/lib/grub2/$machine-efi" ] || names+=("grub2-$machine-efi")
            [ -e "/usr/share/efi/$machine/shim.efi" ] || names+=(shim)
            [ -z "$bios" ] || [ -d /usr/share/grub2/i386-pc ] || [ -d /usr/lib/grub2/i386-pc ] || names+=(grub2-i386-pc)
            ;;
        arch)
            command -v mkinitcpio >/dev/null || command -v dracut >/dev/null || names+=(mkinitcpio)
            [ -d /usr/lib/grub/i386-pc ] || names+=(grub)
            ;;
    esac
    if [ "${#names[@]}" -eq 0 ]; then return 0; fi
    printf 'Paquets ajoutés : %s\n' "${names[*]}"
    # shellcheck disable=SC2046
    INITRD=No ntl_packages_install $(printf 'package %s ' "${names[@]}")
}

# Noyau courant de la distribution.
ntl_disk_kernel() {
    local name machine
    machine=$(uname -m)
    case $NTL_FAMILY in
        debian)
            ntl_apt_update >&2
            for name in "linux-generic-hwe-$NTL_VERSION" linux-generic "linux-image-$(dpkg --print-architecture)"; do
                if apt-cache show "$name" >/dev/null 2>&1; then printf '%s' "$name"; return 0; fi
            done
            ntl_fail 'Aucun noyau dans les dépôts de cette image.'
            ;;
        suse) printf kernel-default ;;
        arch) if [ "$machine" = aarch64 ]; then printf linux-aarch64; else printf linux; fi ;;
        *) printf kernel ;;
    esac
}

# ntl_disk_identity : ce qui doit être propre à chaque poste est retiré, et refait au démarrage.
ntl_disk_identity() {
    : >/etc/machine-id
    rm -f -- /var/lib/dbus/machine-id /var/lib/systemd/random-seed /etc/ssh/ssh_host_*_key /etc/ssh/ssh_host_*_key.pub
    if command -v sshd >/dev/null && [ -x /usr/bin/ssh-keygen ] && ! ls /usr/lib/systemd/system/sshd-keygen* /usr/lib/systemd/system/sshdgenkeys* >/dev/null 2>&1 &&
        ! grep -qs sshd-gen-keys-start /usr/lib/systemd/system/sshd.service; then
        ntl_write /etc/systemd/system/ntlike-ssh-keys.service 0644 '[Unit]
Description=Clés SSH du poste
ConditionPathExists=!/etc/ssh/ssh_host_ed25519_key
Before=ssh.service sshd.service ssh.socket sshd.socket

[Service]
Type=oneshot
ExecStart=/usr/bin/ssh-keygen -A

[Install]
WantedBy=multi-user.target
'
        systemctl --root=/ enable ntlike-ssh-keys.service
    fi
}

# ntl_disk_network : sans aucun réglage du réseau, chaque carte filaire prend une adresse par DHCP.
ntl_disk_network() {
    local file
    if [ -x /usr/sbin/NetworkManager ] || [ -x /usr/bin/NetworkManager ]; then return 0; fi
    for file in /etc/netplan/*.y*ml /etc/systemd/network/*.network /etc/network/interfaces.d/* /etc/sysconfig/network-scripts/ifcfg-e* /etc/sysconfig/network/ifcfg-e*; do
        if [ -s "$file" ]; then return 0; fi
    done
    if grep -qsE '^[[:space:]]*iface[[:space:]]+e' /etc/network/interfaces; then return 0; fi
    if [ -x /usr/sbin/netplan ] || [ -x /usr/bin/netplan ]; then
        ntl_write /etc/netplan/50-ntlike.yaml 0600 'network:
  version: 2
  ethernets:
    ntlike:
      match: {name: "e*"}
      dhcp4: true
      optional: true
'
    elif [ -x /usr/lib/systemd/systemd-networkd ]; then
        ntl_write /etc/systemd/network/80-ntlike.network 0644 '[Match]
Name=e*

[Network]
DHCP=yes
'
        systemctl --root=/ enable systemd-networkd.service
    else
        ntl_warn "Aucun outil ne donnera d'adresse au réseau de ce système."
    fi
}

# ntl_disk_grub : réglages du menu, avant de l'écrire.
ntl_disk_grub() {
    if [ "$NTL_FAMILY" = debian ]; then
        # Ubuntu laisse 30 s de menu après un arrêt brutal, et à chaque démarrage si GRUB ne peut pas écrire dans /boot.
        ntl_write /etc/default/grub.d/60-ntlike-disk.cfg 0644 $'GRUB_DISABLE_OS_PROBER=true\nGRUB_RECORDFAIL_TIMEOUT=5\n'
        return 0
    fi
    if [ ! -f /etc/default/grub ]; then
        ntl_write /etc/default/grub 0644 $'GRUB_TIMEOUT=5\nGRUB_DEFAULT=saved\nGRUB_CMDLINE_LINUX=""\n'
        if [ "$NTL_FAMILY" = redhat ]; then printf 'GRUB_ENABLE_BLSCFG=true\n' >>/etc/default/grub; fi
    fi
    grep -q '^GRUB_DISABLE_OS_PROBER=' /etc/default/grub || printf 'GRUB_DISABLE_OS_PROBER=true\n' >>/etc/default/grub
}

# ntl_disk_entries UUID : entrées de démarrage (BLS) de Fedora et de RHEL. Sans /etc/kernel/cmdline, elles recevraient la ligne du noyau
# de cette machine ; au nom de machine-id, elles donneraient le même identifiant à tous les clones.
ntl_disk_entries() {
    local version line=''
    if [ "$NTL_FAMILY" != redhat ] || ! grep -qs '^GRUB_ENABLE_BLSCFG=.*true' /etc/default/grub || ! command -v kernel-install >/dev/null; then return 0; fi
    # shellcheck disable=SC1091
    line=$(set +eu; . /etc/default/grub >/dev/null 2>&1; printf '%s' "${GRUB_CMDLINE_LINUX:-}${GRUB_CMDLINE_LINUX_DEFAULT:+ $GRUB_CMDLINE_LINUX_DEFAULT}")
    mkdir -p /etc/kernel /boot/loader/entries
    printf 'root=UUID=%s ro%s\n' "$1" "${line:+ $line}" >/etc/kernel/cmdline
    printf 'ntlike\n' >/etc/kernel/entry-token
    find /boot/loader/entries -name '*.conf' -delete
    printf 'uninitialized\n' >/etc/machine-id
    ntl_kernel_versions
    for version in "${NTL_KERNELS[@]}"; do
        kernel-install add "$version" "/usr/lib/modules/$version/vmlinuz" || ntl_warn "Entrée de démarrage non écrite pour le noyau $version."
    done
    : >/etc/machine-id
}

# ntl_disk_loaders UUID MODULE : chargeurs du disque dans /tmp/ntlike-disk : boot.img et core.img (BIOS), efi (partition UEFI). UUID est celui de
# la racine, MODULE le module de GRUB qui la lit.
ntl_disk_loaders() {
    local out=/tmp/ntlike-disk grub=grub folder=/boot/grub source path name short brand machine kept
    rm -rf -- "$out"
    mkdir -p -- "$out/efi/EFI/BOOT"
    if command -v grub2-mkconfig >/dev/null; then grub=grub2 folder=/boot/grub2; fi
    mkdir -p -- "$folder"
    # shellcheck disable=SC2016
    {
        printf 'search.fs_uuid %s root\nset prefix=($root)%s\n' "$1" "$folder" >"$out/bios.cfg"
        printf 'search.fs_uuid %s root\nset prefix=($root)%s\nconfigfile $prefix/grub.cfg\n' "$1" "$folder" >"$out/efi.cfg"
    }
    "$grub-mkconfig" -o "$folder/grub.cfg"

    for source in "/usr/lib/$grub" "/usr/share/$grub" /usr/lib/grub; do
        if [ ! -f "$source/i386-pc/boot.img" ]; then continue; fi
        mkdir -p -- "$folder/i386-pc"
        cp -- "$source"/i386-pc/*.{mod,lst} "$folder/i386-pc/"
        "$grub-mkimage" -d "$source/i386-pc" -O i386-pc -c "$out/bios.cfg" -p "$folder" -o "$out/core.img" biosdisk part_gpt part_msdos search_fs_uuid normal configfile "$2"
        cp -- "$source/i386-pc/boot.img" "$out/"
        cp -- "$out/core.img" "$folder/i386-pc/"
        break
    done

    machine=$(uname -m) short=x64
    if [ "$machine" = aarch64 ]; then short=aa64; fi
    if ls /boot/efi/EFI/*/"grub$short.efi" >/dev/null 2>&1; then
        # Famille Red Hat : les paquets posent les chargeurs signés dans /boot/efi, qui sera la partition du disque.
        cp -R -- /boot/efi/EFI/. "$out/efi/EFI/"
        for path in "$out"/efi/EFI/*/"grub$short.efi"; do
            case $path in */[Bb][Oo][Oo][Tt]/*) continue ;; esac
            cp -- "$path" "$out/efi/EFI/BOOT/"
            for name in "shim$short.efi" "mm$short.efi"; do if [ -f "${path%/*}/$name" ]; then cp -- "${path%/*}/$name" "$out/efi/EFI/BOOT/"; fi; done
            if [ -f "$out/efi/EFI/BOOT/shim$short.efi" ]; then mv -f -- "$out/efi/EFI/BOOT/shim$short.efi" "$out/efi/EFI/BOOT/BOOT${short^^}.EFI"; fi
        done
        find /boot/efi -mindepth 1 -delete
    elif ls /usr/lib/grub/*-efi-signed/"grub$short.efi.signed" >/dev/null 2>&1; then
        source=$(ls /usr/lib/grub/*-efi-signed/"grub$short.efi.signed")
        brand=$NTL_ID
        kept=$(LC_ALL=C grep -aoE '/EFI/(ubuntu|debian)' "$source" | head -n 1)
        if [ -n "$kept" ]; then brand=${kept##*/}; fi
        mkdir -p -- "$out/efi/EFI/$brand"
        for name in BOOT "$brand"; do
            cp -L -- "$source" "$out/efi/EFI/$name/grub$short.efi"
            if [ -f "/usr/lib/shim/mm$short.efi" ]; then cp -L -- "/usr/lib/shim/mm$short.efi" "$out/efi/EFI/$name/"; fi
        done
        cp -L -- "/usr/lib/shim/shim$short.efi.signed" "$out/efi/EFI/BOOT/BOOT${short^^}.EFI"
        cp -L -- "/usr/lib/shim/shim$short.efi.signed" "$out/efi/EFI/$brand/shim$short.efi"
        # Sans ce fichier ni ces réponses, une mise à jour de GRUB ou de shim n'atteindrait jamais le disque.
        mkdir -p -- "$folder/$machine-efi"
        : >"$folder/$machine-efi/core.efi"
        printf 'grub-pc grub-%s/cloud_style_installation boolean true\n' pc efi | debconf-set-selections 2>/dev/null || true
    elif [ -f "/usr/share/efi/$machine/shim.efi" ] && [ -f "/usr/share/efi/$machine/grub.efi" ]; then
        brand=$NTL_ID
        case $brand in opensuse*) brand=opensuse ;; esac
        mkdir -p -- "$out/efi/EFI/$brand"
        cp -L -- "/usr/share/efi/$machine/shim.efi" "$out/efi/EFI/BOOT/BOOT${short^^}.EFI"
        for name in BOOT "$brand"; do
            cp -L -- "/usr/share/efi/$machine/grub.efi" "/usr/share/efi/$machine/MokManager.efi" "$out/efi/EFI/$name/"
            if [ "$name" != BOOT ]; then cp -L -- "/usr/share/efi/$machine/shim.efi" "$out/efi/EFI/$name/"; fi
        done
    else
        ntl_disk_loader "$grub" "$out" "$short" "$machine" "$2"
    fi

    # Un GRUB signé ne lit que le dossier inscrit dans son code.
    for path in "$out"/efi/EFI/*/; do cp -- "$out/efi.cfg" "$path/grub.cfg"; done
    while IFS= read -r path; do
        mkdir -p -- "$out/efi$path"
        cp -- "$out/efi.cfg" "$out/efi$path/grub.cfg"
    done < <(LC_ALL=C grep -aohE '/(EFI/[A-Za-z0-9_-]+|boot/grub2?)' -r "$out/efi/EFI" --include='grub*.efi' | grep -v '^/EFI/Microsoft$' | sort -u)
}

# Distribution sans chargeur signé : un GRUB fait ici, sans Secure Boot.
ntl_disk_loader() {
    local folder source=''
    for folder in "/usr/lib/$1" "/usr/share/$1"; do if [ -d "$folder/$4-efi" ]; then source=$folder/$4-efi; break; fi; done
    if [ "$4" = aarch64 ] && [ -z "$source" ] && [ -d "/usr/lib/$1/arm64-efi" ]; then source=/usr/lib/$1/arm64-efi; fi
    if [ -z "$source" ]; then ntl_warn "Aucun chargeur UEFI dans cette image : le disque ne démarre qu'en BIOS."; return 0; fi
    "$1-mkimage" -d "$source" -O "${source##*/}" -c "$2/efi.cfg" -p /EFI/BOOT -o "$2/efi/EFI/BOOT/BOOT${3^^}.EFI" part_gpt part_msdos fat search_fs_uuid normal configfile linux gzio all_video gfxterm font echo test sleep reboot halt ls loadenv "$5"
    ntl_warn 'Chargeur sans signature : Secure Boot est à désactiver.'
}

# ntl_disk_system : tout ce qui précède la copie des chargeurs. ntl_disk_boot UUID MODULE : menu et chargeurs.
ntl_disk_system() {
    ntl_disk_packages
    ntl_disk_network
}

ntl_disk_boot() {
    ntl_disk_grub
    # L'initramfs doit servir sur un autre ordinateur que celui-ci.
    if command -v dracut >/dev/null; then ntl_write /etc/dracut.conf.d/60-ntlike.conf 0644 $'hostonly="no"\n'; fi
    NTL_MOMENT=install ntl_kernel_finish
    ntl_disk_entries "$1"
    ntl_disk_loaders "$1" "$2"
    ntl_disk_identity
    # Fichiers créés hors du système : sans étiquette, SELinux refuserait des connexions.
    if [ -f /etc/selinux/config ] && grep -qs '^SELINUX=\(enforcing\|permissive\)' /etc/selinux/config; then : >/.autorelabel; fi
}
