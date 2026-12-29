# Installation d'Arch préparée par NTLike : ce qu'archinstall ne fait pas, avant et après lui.

# ntl_arch_time [SERVEUR…] : met le poste à l'heure, une minute au plus. archinstall attendrait sans fin : NTL_SKIP lui dit de passer.
ntl_arch_time() {
    local left
    NTL_SKIP=''
    if [ $# -gt 0 ]; then
        mkdir -p /etc/systemd/timesyncd.conf.d
        printf '[Time]\nNTP=%s\n' "$*" >/etc/systemd/timesyncd.conf.d/ntlike.conf
        systemctl restart systemd-timesyncd
    fi
    for ((left = 60; left > 0; left--)); do
        if [ "$(timedatectl show --property=NTPSynchronized --value)" = yes ]; then return 0; fi
        sleep 1
    done
    echo 'NTLike : aucun serveur de temps ne répond, le poste garde son heure.'
    case $(archinstall --help 2>&1) in *--skip-ntp*) NTL_SKIP=--skip-ntp ;; esac
}

# ntl_arch_keyboard DISPOSITION VARIANTE : archinstall veut un clavier de la console ; NTL_KEYMAP le garde pour la phrase de passe du disque.
ntl_arch_keyboard() {
    local NTL_TARGET='' copy
    NTL_KEYMAP=$(ntl_identity_keymap "${1%%,*}" "${2%%,*}")
    copy=$(mktemp /tmp/ntlike-XXXXXX.json)
    sed "s/\"kb_layout\": \"$1\"/\"kb_layout\": \"$NTL_KEYMAP\"/" "$config" >"$copy" && config=$copy
}

# ntl_arch_boot RACINE EMPLACEMENT : initramfs, table des disques et GRUB d'après les disques préparés. EMPLACEMENT : disque, « none » ou vide.
ntl_arch_boot() {
    local root=$1 efi='' hooks='base systemd autodetect microcode modconf kms keyboard sd-vconsole block' disk
    if [ -n "$(ls /dev/md 2>/dev/null)" ]; then
        hooks+=' mdadm_udev ntlike-raid'
        # mdadm_udev laisse de côté ce qui démarre un RAID quand un disque manque.
        mkdir -p "$root/etc/initcpio/install"
        cat >"$root/etc/initcpio/install/ntlike-raid" <<'NTLIKE'
#!/bin/bash
build() {
    local unit
    for unit in mdadm-last-resort@.timer mdadm-last-resort@.service; do add_file "/usr/lib/systemd/system/$unit"; done
}
NTLIKE
        # Un RAID 5 encore en construction compte un disque de réserve, qui n'existera plus.
        mdadm --detail --scan | sed 's/ spares=[0-9]*//' >>"$root/etc/mdadm.conf"
    fi
    if [ -n "$NTL_LUKS" ]; then hooks+=' sd-encrypt'; fi
    if [ -n "$NTL_PVS" ]; then hooks+=' lvm2'; fi
    if [ -n "${NTL_KEYMAP:-}" ]; then
        # sd-vconsole copie ce clavier dans l'initramfs.
        { grep -v '^KEYMAP=' "$root/etc/vconsole.conf" 2>/dev/null; echo "KEYMAP=$NTL_KEYMAP"; } >"$root/etc/vconsole.new"
        mv -f "$root/etc/vconsole.new" "$root/etc/vconsole.conf"
    fi
    mkdir -p "$root/etc/mkinitcpio.conf.d"
    printf 'HOOKS=(%s filesystems fsck)\n' "$hooks" >"$root/etc/mkinitcpio.conf.d/ntlike.conf"
    arch-chroot "$root" mkinitcpio -P || echo 'mkinitcpio a signalé des manques.'
    if [ "$2" = none ]; then return 0; fi
    if [ -n "$NTL_LUKS" ]; then sed -i "s|^GRUB_CMDLINE_LINUX=\"|&${NTL_LUKS# } |" "$root/etc/default/grub"; fi
    if [ -n "$NTL_KEEPS" ]; then sed -i 's/^#*GRUB_DISABLE_OS_PROBER=.*/GRUB_DISABLE_OS_PROBER=false/' "$root/etc/default/grub"; fi
    if [ -n "$NTL_EFI" ]; then
        efi=$(findmnt -rn -t vfat -o TARGET | sed -n "s|^$root/|/|p" | sed -n 1p)
        # GRUB ne sait pas nommer au micrologiciel une partition EFI en RAID : la fin de l'installation crée les entrées.
        arch-chroot "$root" grub-install --target=x86_64-efi --efi-directory="$efi" --bootloader-id=arch ${NTL_RAID:+--no-nvram}
    else
        for disk in ${2:-$(if [ -n "$NTL_RAID" ]; then echo "$NTL_DISKS"; else echo "${NTL_DISKS%% *}"; fi)}; do arch-chroot "$root" grub-install --target=i386-pc "$disk"; done
    fi || echo 'NTLike : GRUB refusé.'
    arch-chroot "$root" grub-mkconfig -o /boot/grub/grub.cfg
}
