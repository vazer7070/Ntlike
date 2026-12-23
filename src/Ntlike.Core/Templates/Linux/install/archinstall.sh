# Fin d'une installation d'Arch préparée par NTLike : démarrage du système que vient de poser archinstall, étapes, puis arrêt ou redémarrage.

# ntl_arch_boot RACINE EMPLACEMENT : initramfs, table des disques et GRUB d'après les disques préparés. EMPLACEMENT : disque, « none » ou vide.
ntl_arch_boot() {
    local root=$1 hooks='base systemd autodetect microcode modconf kms keyboard sd-vconsole block' disk
    if [ -n "$(ls /dev/md 2>/dev/null)" ]; then
        hooks+=' mdadm_udev'
        # Un RAID 5 encore en construction compte un disque de réserve, qui n'existera plus.
        mdadm --detail --scan | sed 's/ spares=[0-9]*//' >>"$root/etc/mdadm.conf"
    fi
    if [ -n "$NTL_LUKS" ]; then hooks+=' sd-encrypt'; fi
    if [ -n "$NTL_PVS" ]; then hooks+=' lvm2'; fi
    mkdir -p "$root/etc/mkinitcpio.conf.d"
    printf 'HOOKS=(%s filesystems fsck)\n' "$hooks" >"$root/etc/mkinitcpio.conf.d/ntlike.conf"
    arch-chroot "$root" mkinitcpio -P || echo 'mkinitcpio a signalé des manques.'
    if [ "$2" = none ]; then return 0; fi
    if [ -n "$NTL_LUKS" ]; then sed -i "s|^GRUB_CMDLINE_LINUX=\"|&${NTL_LUKS# } |" "$root/etc/default/grub"; fi
    if [ -n "$NTL_KEEPS" ]; then sed -i 's/^#*GRUB_DISABLE_OS_PROBER=.*/GRUB_DISABLE_OS_PROBER=false/' "$root/etc/default/grub"; fi
    if [ -n "$NTL_EFI" ]; then
        arch-chroot "$root" grub-install --target=x86_64-efi --efi-directory="$(findmnt -rn -t vfat -o TARGET | sed -n "s|^$root/|/|p" | head -n 1)" --bootloader-id=arch
    else
        for disk in ${2:-$(if [ -n "$NTL_RAID" ]; then echo "$NTL_DISKS"; else echo "${NTL_DISKS%% *}"; fi)}; do arch-chroot "$root" grub-install --target=i386-pc "$disk"; done
    fi || echo 'NTLike : GRUB refusé.'
    arch-chroot "$root" grub-mkconfig -o /boot/grub/grub.cfg
}
