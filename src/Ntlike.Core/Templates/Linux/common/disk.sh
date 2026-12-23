# Système d'un disque prêt à démarrer, fait sans installeur : ce que celui-ci aurait posé (noyau, chargeurs, réseau, clés, menu).
# Exécuté dans la racine du disque ; la partie qui écrit le disque est dans host/disk.sh.

# ntl_disk_packages [OUTIL…] : noyau et chargeurs absents, pris dans les dépôts de l'image, et ce que demandent les partitions du disque :
# xfs, btrfs, lvm2, cryptsetup, grow. Une image FOG n'en dit rien : sa racine, déjà là, est regardée.
ntl_disk_packages() {
    local names=() extra=() machine kernel bios='' tool direct=1 initramfs='' name code
    machine=$(uname -m)
    for tool in $(printf '%s\n' "$@" "$(stat -f -c %T /)" | sort -u); do
        case $tool in
            xfs) command -v mkfs.xfs >/dev/null || extra+=(xfsprogs) ;;
            btrfs) command -v btrfs >/dev/null || case $NTL_FAMILY in suse) extra+=(btrfsprogs) ;; *) extra+=(btrfs-progs) ;; esac ;;
            lvm2)
                direct=''
                command -v lvm >/dev/null || names+=(lvm2)
                ;;
            cryptsetup)
                direct=''
                if [ "$NTL_FAMILY" = debian ]; then
                    # Seul ce paquet met cryptsetup dans l'initramfs d'initramfs-tools ; dracut s'en passe.
                    if [ -d /etc/initramfs-tools ] || ! command -v dracut >/dev/null; then [ -e /usr/share/initramfs-tools/hooks/cryptroot ] || names+=(cryptsetup-initramfs); fi
                fi
                command -v cryptsetup >/dev/null || names+=(cryptsetup)
                ;;
            # sfdisk est dans un paquet à part.
            grow) command -v sfdisk >/dev/null || case $NTL_FAMILY in debian) extra+=(fdisk) ;; *) extra+=(util-linux) ;; esac ;;
        esac
    done
    if [ "$machine" = x86_64 ]; then bios=1; fi
    ntl_kernel_versions
    if [ "${#NTL_KERNELS[@]}" -eq 0 ]; then kernel=$(ntl_disk_kernel); names+=("$kernel"); fi
    case $NTL_FAMILY in
        debian)
            [ "$machine" != aarch64 ] || machine=arm64
            [ "$machine" != x86_64 ] || machine=amd64
            command -v grub-mkconfig >/dev/null || names+=(grub2-common)
            # Les images « minimal » d'Ubuntu n'en ont pas : leur noyau n'ouvre seul que la partition ext4 d'origine.
            if ! ntl_disk_initramfs_tool && ! ntl_disk_alone "$direct"; then initramfs=1 extra+=(initramfs-tools); fi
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
    if [ "${#names[@]}" -gt 0 ] || [ "${#extra[@]}" -gt 0 ]; then printf 'Paquets ajoutés : %s\n' "${names[*]} ${extra[*]}"; fi
    # shellcheck disable=SC2046
    if [ "${#names[@]}" -gt 0 ]; then INITRD=No ntl_packages_install $(printf 'package %s ' "${names[@]}"); fi
    # Sans eux, le disque se fait quand même.
    for name in "${extra[@]}"; do
        set +e
        (set -e; INITRD=No ntl_packages_install package "$name")
        code=$?
        set -e
        if [ "$code" != 0 ]; then ntl_warn "Paquet non installé : $name"; fi
    done
    if [ -n "$initramfs" ] && ! ntl_disk_initramfs_tool; then ntl_warn 'Ce disque ne démarrera pas : aucun initramfs, et le noyau seul ne lit pas sa racine.'; fi
}

ntl_disk_initramfs_tool() { command -v update-initramfs >/dev/null || command -v dracut >/dev/null; }

# ntl_disk_alone PARTITION : vrai si les noyaux ouvrent la racine sans initramfs. PARTITION : vide quand elle est dans LVM ou LUKS.
ntl_disk_alone() {
    local version type
    [ -n "$1" ] || return 1
    type=$(stat -f -c %T /)
    ntl_kernel_versions
    if [ "${#NTL_KERNELS[@]}" -eq 0 ]; then return 1; fi
    for version in "${NTL_KERNELS[@]}"; do grep -qs "/${type/ext2*/ext4}\.ko" "/usr/lib/modules/$version/modules.builtin" || return 1; done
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

# ntl_disk_identity : ce qui doit être propre à chaque poste est retiré, et refait au démarrage ; ce que cette machine a laissé (journaux, baux,
# historiques) est effacé.
ntl_disk_identity() {
    local path
    # Vide, et non absent : sans ce fichier, systemd croirait à un premier démarrage et changerait des services.
    : >/etc/machine-id
    rm -f -- /var/lib/dbus/machine-id /var/lib/systemd/random-seed /var/lib/systemd/credential.secret /etc/ssh/ssh_host_*_key /etc/ssh/ssh_host_*_key.pub \
        /var/lib/dhcp/*.lease* /var/lib/dhclient/*.lease* /var/lib/dhcpcd/*.lease* /var/lib/NetworkManager/*.lease /var/lib/NetworkManager/{secret_key,seen-bssids,timestamps} \
        /etc/udev/rules.d/70-persistent-*.rules /etc/lvm/devices/system.devices /etc/lvm/archive/* /etc/lvm/backup/*
    # cloud-init recommence ; les réponses déposées dans l'image (seed) restent. Ce réseau, il l'a écrit pour la carte d'une autre machine.
    if [ -d /var/lib/cloud/instances ] || [ -e /var/lib/cloud/instance ]; then
        if grep -qsi '^[[:space:]]*macaddress:' /etc/netplan/50-cloud-init.yaml; then rm -f -- /etc/netplan/50-cloud-init.yaml; fi
        rm -rf -- /var/lib/cloud/{instances,instance,data,sem}
    fi
    for path in /var/log/journal /var/crash /var/lib/systemd/coredump; do if [ -d "$path" ]; then find "$path" -mindepth 1 -delete; fi; done
    # Les journaux partent, leurs dossiers restent : des services ne démarrent pas sans le leur. Celui des étapes de NTLike aussi.
    if [ -d /var/log ]; then find /var/log -type f ! -path '/var/log/ntlike/*' -delete; fi
    for path in /root /home/*; do
        if [ -d "$path" ]; then rm -f -- "$path"/.{bash,zsh,python,mysql,psql,node_repl}_history "$path"/.{lesshst,viminfo,wget-hsts}; fi
    done
    ntl_ssh_keys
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

# ntl_disk_forget RACINE [PARAMÈTRES] : retire des réglages de l'image ce qui nomme les partitions de son ancien disque.
ntl_disk_forget() {
    local file line swap filter
    filter="s/([\"'[:space:]])(root|rootfstype|resume|resume_offset|cryptdevice|cryptopts|rd\\.(luks|lvm)|rd\\.luks\\.(uuid|name|options|key)|rd\\.lvm\\.(lv|vg)|rd\\.md\\.uuid)=[^\"'[:space:]]*/\\1/g; s/([\"'[:space:]])rootflags=[^\"'[:space:]]*subvol[^\"'[:space:]]*/\\1/g"
    for file in /etc/default/grub /etc/default/grub.d/*.cfg /etc/dracut.conf /etc/dracut.conf.d/*.conf; do
        case $file in */90-ntlike.*) continue ;; esac   # paramètres demandés par le preset
        if [ ! -f "$file" ]; then continue; fi
        # Les trois premiers réglages feraient nommer au menu le périphérique de cette machine.
        sed -i --follow-symlinks -E "/^[[:space:]]*(GRUB_DEVICE|GRUB_DISABLE(_LINUX)?_UUID|GRUB_ENABLE_LINUX_LABEL|add_device\+?)=/d; /^[[:space:]]*(GRUB_CMDLINE_LINUX|kernel_cmdline)/ { $filter }" "$file"
    done
    if [ -f /etc/kernel/cmdline ]; then
        line=$(printf ' %s' "$(tr '\n' ' ' </etc/kernel/cmdline)" | sed -E "$filter" | tr -s ' ')
        line="root=$1${2:+ $2}$line"
        printf '%s\n' "${line% }" >/etc/kernel/cmdline
    fi
    if [ -d /etc/initramfs-tools ]; then
        # Sans ce choix, l'initramfs chercherait l'échange de cette machine.
        swap=$(awk '$3 == "swap" && $1 ~ /^UUID=/ { print $1; exit }' /etc/fstab)
        ntl_write /etc/initramfs-tools/conf.d/resume 0644 "RESUME=${swap:-none}"$'\n'
        # Les seuls pilotes de l'ancien ordinateur.
        if grep -qs '^[[:space:]]*MODULES=dep' /etc/initramfs-tools/initramfs.conf /etc/initramfs-tools/conf.d/*; then ntl_write /etc/initramfs-tools/conf.d/zz-ntlike 0644 $'MODULES=most\n'; fi
    fi
}

# ntl_disk_archiso : le système d'un support d'Arch a un /boot vide, et ne sait faire que l'initramfs de la session live.
ntl_disk_archiso() {
    local version name preset
    rm -f /etc/mkinitcpio.conf.d/archiso.conf
    ntl_kernel_versions
    for version in "${NTL_KERNELS[@]}"; do
        if [ ! -f "/usr/lib/modules/$version/pkgbase" ] || [ ! -f "/usr/lib/modules/$version/vmlinuz" ]; then continue; fi
        name=$(<"/usr/lib/modules/$version/pkgbase")
        preset=/etc/mkinitcpio.d/$name.preset
        if [ ! -f "/boot/vmlinuz-$name" ]; then cp -- "/usr/lib/modules/$version/vmlinuz" "/boot/vmlinuz-$name"; fi
        if [ ! -f "$preset" ] || grep -q archiso "$preset"; then
            ntl_write "$preset" 0644 "ALL_kver=\"/boot/vmlinuz-$name\"
PRESETS=('default')
default_image=\"/boot/initramfs-$name.img\"
"
        fi
    done
}

# ntl_disk_grub [RACINE] [PARAMÈTRES] [PARTUUID] : réglages du menu, avant de l'écrire. RACINE : périphérique d'un volume LVM, que GRUB ne peut
# pas trouver ici ; PARTUUID : partition de la racine, vide dans LVM ou LUKS.
ntl_disk_grub() {
    local file=/etc/default/grub text forced
    if [ "$NTL_FAMILY" = debian ]; then
        # Ubuntu laisse 30 s de menu après un arrêt brutal, et à chaque démarrage si GRUB ne peut pas écrire dans /boot.
        text=$'GRUB_DISABLE_OS_PROBER=true\nGRUB_RECORDFAIL_TIMEOUT=5\n'
        if [ -n "${2:-}" ]; then text+="GRUB_CMDLINE_LINUX=\"\$GRUB_CMDLINE_LINUX $2\""$'\n'; fi
        # Les images d'Ubuntu démarrent d'abord sans initramfs, et leur racine y est nommée. Sans initramfs du tout, c'est la seule façon.
        # shellcheck disable=SC1090
        forced=$(set +eu; for file in /etc/default/grub /etc/default/grub.d/*.cfg; do if [ -f "$file" ]; then . "$file" >/dev/null 2>&1; fi; done; printf '%s' "${GRUB_FORCE_PARTUUID:-}")
        if [ -n "${3:-}" ] && { ! ntl_disk_initramfs_tool || { [ -n "$forced" ] && ntl_disk_alone "$3"; }; }; then text+="GRUB_FORCE_PARTUUID=${3,,}"$'\n'
        elif [ -n "$forced" ]; then text+=$'GRUB_FORCE_PARTUUID=\n'; fi
        ntl_write /etc/default/grub.d/60-ntlike-disk.cfg 0644 "$text"
        file=/etc/default/grub.d/60-ntlike-disk.cfg
    else
        if [ ! -f "$file" ]; then
            ntl_write "$file" 0644 $'GRUB_TIMEOUT=5\nGRUB_DEFAULT=saved\nGRUB_CMDLINE_LINUX=""\n'
            if [ "$NTL_FAMILY" = redhat ]; then printf 'GRUB_ENABLE_BLSCFG=true\n' >>"$file"; fi
        fi
        grep -q '^GRUB_DISABLE_OS_PROBER=' "$file" || printf 'GRUB_DISABLE_OS_PROBER=true\n' >>"$file"
        if [ -n "${2:-}" ]; then
            grep -q '^GRUB_CMDLINE_LINUX="' "$file" || printf 'GRUB_CMDLINE_LINUX=""\n' >>"$file"
            sed -i -E "/^GRUB_CMDLINE_LINUX=\"/ { s|\"[[:space:]]*\$| $2\"|; s|=\" |=\"| }" "$file"
        fi
    fi
    if [[ ${1:-} == /dev/* ]]; then printf 'GRUB_DEVICE=%s\nGRUB_DISABLE_LINUX_UUID=true\n' "$1" >>"$file"; fi
}

# ntl_disk_entries RACINE : entrées de démarrage (BLS) de Fedora et de RHEL. Sans /etc/kernel/cmdline, elles recevraient la ligne du noyau
# de cette machine ; au nom de machine-id, elles donneraient le même identifiant à tous les clones.
ntl_disk_entries() {
    local version line=''
    if [ "$NTL_FAMILY" != redhat ] || ! grep -qs '^GRUB_ENABLE_BLSCFG=.*true' /etc/default/grub || ! command -v kernel-install >/dev/null; then return 0; fi
    # shellcheck disable=SC1091
    line=$(set +eu; . /etc/default/grub >/dev/null 2>&1; printf '%s' "${GRUB_CMDLINE_LINUX:-}${GRUB_CMDLINE_LINUX_DEFAULT:+ $GRUB_CMDLINE_LINUX_DEFAULT}")
    mkdir -p /etc/kernel /boot/loader/entries
    printf 'root=%s ro%s\n' "$1" "${line:+ $line}" >/etc/kernel/cmdline
    printf 'ntlike\n' >/etc/kernel/entry-token
    find /boot/loader/entries -name '*.conf' -delete
    printf 'uninitialized\n' >/etc/machine-id
    ntl_kernel_versions
    for version in "${NTL_KERNELS[@]}"; do
        kernel-install add "$version" "/usr/lib/modules/$version/vmlinuz" || ntl_warn "Entrée de démarrage non écrite pour le noyau $version."
    done
    : >/etc/machine-id
}

# ntl_disk_loaders UUID MODULE PRÉFIXE : chargeurs du disque dans /tmp/ntlike-disk : boot.img et core.img (BIOS), efi (partition UEFI). UUID est
# celui du système de fichiers qui contient /boot, MODULE le module de GRUB qui le lit, PRÉFIXE le chemin de /boot dans celui-ci.
ntl_disk_loaders() {
    local out=/tmp/ntlike-disk grub=grub folder=/boot/grub prefix source path name short brand machine kept
    rm -rf -- "$out"
    mkdir -p -- "$out/efi/EFI/BOOT"
    if command -v grub2-mkconfig >/dev/null; then grub=grub2 folder=/boot/grub2; fi
    mkdir -p -- "$folder"
    prefix=$3/${folder##*/}
    # shellcheck disable=SC2016
    {
        printf 'search.fs_uuid %s root\nset prefix=($root)%s\n' "$1" "$prefix" >"$out/bios.cfg"
        printf 'search.fs_uuid %s root\nset prefix=($root)%s\nconfigfile $prefix/grub.cfg\n' "$1" "$prefix" >"$out/efi.cfg"
    }
    "$grub-mkconfig" -o "$folder/grub.cfg"
    if ! grep -qE '^[[:space:]]*(linux|linuxefi|linux16|blscfg)([[:space:]]|$)' "$folder/grub.cfg"; then ntl_warn 'Le menu de GRUB ne démarre aucun noyau.'; fi

    for source in "/usr/lib/$grub" "/usr/share/$grub" /usr/lib/grub; do
        if [ ! -f "$source/i386-pc/boot.img" ]; then continue; fi
        mkdir -p -- "$folder/i386-pc"
        cp -- "$source"/i386-pc/*.{mod,lst} "$folder/i386-pc/"
        "$grub-mkimage" -d "$source/i386-pc" -O i386-pc -c "$out/bios.cfg" -p "$prefix" -o "$out/core.img" biosdisk part_gpt part_msdos search_fs_uuid normal configfile "$2"
        cp -- "$source/i386-pc/boot.img" "$out/"
        cp -- "$out/core.img" "$folder/i386-pc/"
        break
    done

    machine=$(uname -m) short=x64
    if [ "$machine" = aarch64 ]; then short=aa64; fi
    if [ "$NTL_FAMILY" = redhat ] && ls /boot/efi/EFI/*/"grub$short.efi" >/dev/null 2>&1; then
        # Famille Red Hat : les paquets posent les chargeurs signés dans /boot/efi, qui sera la partition du disque.
        cp -R -- /boot/efi/EFI/. "$out/efi/EFI/"
        for path in "$out"/efi/EFI/*/"grub$short.efi"; do
            case $path in */[Bb][Oo][Oo][Tt]/*) continue ;; esac
            cp -- "$path" "$out/efi/EFI/BOOT/"
            for name in "shim$short.efi" "mm$short.efi"; do if [ -f "${path%/*}/$name" ]; then cp -- "${path%/*}/$name" "$out/efi/EFI/BOOT/"; fi; done
            if [ -f "$out/efi/EFI/BOOT/shim$short.efi" ]; then mv -f -- "$out/efi/EFI/BOOT/shim$short.efi" "$out/efi/EFI/BOOT/BOOT${short^^}.EFI"; fi
        done
    elif ls /usr/lib/grub/*-efi-signed/"grub$short.efi.signed" >/dev/null 2>&1; then
        source=$(ls /usr/lib/grub/*-efi-signed/"grub$short.efi.signed")
        brand=$NTL_ID
        kept=$(LC_ALL=C grep -aoE '/EFI/(ubuntu|debian)' "$source" | sed -n 1p)
        if [ -n "$kept" ]; then brand=${kept##*/}; fi
        mkdir -p -- "$out/efi/EFI/$brand"
        for name in BOOT "$brand"; do
            cp -L -- "$source" "$out/efi/EFI/$name/grub$short.efi"
            if [ -f "/usr/lib/shim/mm$short.efi" ]; then cp -L -- "/usr/lib/shim/mm$short.efi" "$out/efi/EFI/$name/"; fi
        done
        cp -L -- "/usr/lib/shim/shim$short.efi.signed" "$out/efi/EFI/BOOT/BOOT${short^^}.EFI"
        cp -L -- "/usr/lib/shim/shim$short.efi.signed" "$out/efi/EFI/$brand/shim$short.efi"
        # Sans ce fichier ni ces réponses, une mise à jour de GRUB ou de shim n'atteindrait jamais le disque.
        path=$folder/${machine/aarch64/arm64}-efi
        mkdir -p -- "$path"
        : >"$path/core.efi"
        # Le menu charge quelques modules, comme après grub-install.
        find "/usr/lib/grub/${path##*/}" -maxdepth 1 \( -name '*.mod' -o -name '*.lst' \) -exec cp -t "$path" -- {} + 2>/dev/null || true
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
    # Caché ensuite par la partition UEFI.
    if [ -d /boot/efi ]; then find /boot/efi -mindepth 1 -delete; fi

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

# ntl_disk_system [OUTIL…] : tout ce qui précède la copie des chargeurs ; OUTIL : voir ntl_disk_packages.
ntl_disk_system() {
    ntl_disk_packages "$@"
    ntl_disk_network
}

# ntl_disk_boot UUID TYPE [prefix=CHEMIN] [root=RACINE] [partuuid=PARTITION] [crypt=UUID] [args=PARAMÈTRES] [grow=1] [keep] : menu et chargeurs.
# UUID et TYPE : système de fichiers de /boot ; PARTITION : celle de la racine ; « keep » : l'identité et les journaux restent.
ntl_disk_boot() {
    local option prefix=/boot root=UUID=$1 partuuid='' crypt='' args='' keep='' type=${2/ext4/ext2}
    for option in "${@:3}"; do
        case $option in
            prefix=*) prefix=${option#*=} ;;
            root=*) root=${option#*=} ;;
            partuuid=*) partuuid=${option#*=} ;;
            crypt=?*) crypt=${option#*=} ;;
            args=*) args=${option#*=} ;;
            grow=1) ntl_disk_grow ;;
            keep) keep=1 ;;
        esac
    done
    ntl_disk_forget "$root" "$args"
    ntl_disk_grub "$root" "$args" "$partuuid"
    if [ -n "$crypt" ]; then
        if [ -f /etc/crypttab ]; then sed -i '/^crypt[[:space:]]/d' /etc/crypttab; fi
        printf 'crypt UUID=%s none luks,discard%s\n' "$crypt" "$([ "$NTL_FAMILY" != debian ] || printf ',initramfs')" >>/etc/crypttab
    fi
    # L'initramfs doit servir sur un autre ordinateur que celui-ci.
    if command -v dracut >/dev/null; then ntl_write /etc/dracut.conf.d/60-ntlike.conf 0644 $'hostonly="no"\n'; fi
    if command -v mkinitcpio >/dev/null; then
        ntl_disk_archiso
        ntl_write /etc/mkinitcpio.conf.d/60-ntlike.conf 0644 "HOOKS=(base systemd modconf kms keyboard sd-vconsole block${crypt:+ sd-encrypt} $([ ! -x /usr/bin/lvm ] || printf 'lvm2 ')filesystems fsck)"$'\n'
    fi
    NTL_MOMENT=install ntl_kernel_finish
    ntl_disk_entries "$root${args:+ $args}"
    ntl_disk_loaders "$1" "$type" "$prefix"
    if [ -n "$keep" ]; then ntl_ssh_keys; else ntl_disk_identity; fi
    # Fichiers créés hors du système : sans étiquette, SELinux refuserait des connexions.
    if [ -f /etc/selinux/config ] && grep -qs '^SELINUX=\(enforcing\|permissive\)' /etc/selinux/config; then : >/.autorelabel; fi
}

# ntl_disk_grow : au démarrage, la dernière partition, si le système y est, prend la place ajoutée au disque ; LUKS et LVM suivent, puis le système de
# fichiers (x-systemd.growfs ne s'occupe que de lui). Rien ne change quand il n'y a rien à prendre.
ntl_disk_grow() {
    # shellcheck disable=SC2016
    ntl_write /usr/local/lib/ntlike/grow.sh 0755 '#!/bin/sh
set -eu
root=$(findmnt -nro SOURCE / | sed "s/\[.*//")
type=$(findmnt -nro FSTYPE /)
stack=$(lsblk -srnpo NAME,TYPE "$root")
size() { cat "/sys/class/block/$(basename "$(readlink -f "$1")")/size"; }
part=$(echo "$stack" | awk "\$2 == \"part\" { print \$1 }" | sed -n 1p)
[ -n "$part" ] || exit 0
number=$(cat "/sys/class/block/$(basename "$part")/partition")
disk=$(lsblk -nrpo PKNAME "$part" | sed -n 1p)
start=$(cat "/sys/class/block/$(basename "$part")/start")
# Une autre partition la suit : rien à prendre.
for other in "/sys/class/block/$(basename "$disk")"/*/start; do [ "$(cat "$other")" -le "$start" ] || exit 0; done
end=$(size "$disk")
# Table MBR : 2 Tio au plus.
[ "$(blkid -p -s PTTYPE -o value "$disk")" != dos ] || [ "$end" -le 4294967295 ] || end=4294967295
# En Mio entiers : un volume LUKS a besoin d un multiple de 4 Kio.
mib=$(((end - start) / 2048 - 1))
if [ $((mib * 2048)) -gt "$(size "$part")" ]; then
    echo ", ${mib}MiB" | sfdisk --no-reread --no-tell-kernel --quiet -N "$number" "$disk" || true
    partx --update --nr "$number" "$disk" || true
fi
for name in $(echo "$stack" | awk "\$2 == \"crypt\" { print \$1 }"); do
    # Sans la phrase, LUKS2 ne prend sa nouvelle taille qu a la prochaine ouverture.
    cryptsetup resize "$(basename "$name")" </dev/null 2>/dev/null || true
done
name=$(echo "$stack" | awk "\$2 == \"lvm\" { print \$1 }" | sed -n 1p)
if [ -n "$name" ]; then
    group=$(lvs --noheadings -o vg_name "$name" | tr -d " ")
    pvs --noheadings -o pv_name -S "vg_name=$group" | while read -r volume; do pvresize "$volume"; done
    if [ "$(vgs --noheadings -o vg_free_count "$group" | tr -d " ")" != 0 ]; then lvextend -l +100%FREE "$name"; fi
fi
case $type in
    ext?) resize2fs "$root" ;;
    xfs) xfs_growfs / ;;
    btrfs) btrfs filesystem resize max / ;;
esac
'
    ntl_write /etc/systemd/system/ntlike-grow.service 0644 '[Unit]
Description=Place ajoutée au disque
DefaultDependencies=no
After=local-fs.target
Before=sysinit.target shutdown.target
Conflicts=shutdown.target

[Service]
Type=oneshot
ExecStart=/usr/local/lib/ntlike/grow.sh

[Install]
WantedBy=sysinit.target
'
    systemctl enable ntlike-grow.service
}
