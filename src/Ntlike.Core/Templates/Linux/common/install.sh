# Fin d'une installation : disque chiffré, chargeur de démarrage, dépôts.

# Partitions LUKS du poste.
ntl_disk_encrypted() { blkid -t TYPE=crypto_LUKS -o device | sort; }

# ntl_disk_recovery : ajoute la phrase de passe RECOVERY aux disques que PASSPHRASE ouvre.
ntl_disk_recovery() {
    local device done=''
    for device in $(ntl_disk_encrypted); do
        if printf '%s' "$RECOVERY" | cryptsetup open --test-passphrase --key-file - "$device" 2>/dev/null; then done=1; continue; fi
        # Phrase existante sur l'entrée standard, nouvelle par un tube : jamais dans un fichier.
        if cryptsetup luksAddKey --key-file <(printf '%s' "$PASSPHRASE") "$device" <(printf '%s' "$RECOVERY"); then done=1; fi
    done
    [ -n "$done" ] || ntl_fail "Aucun disque chiffré ouvert par la phrase de passe."
}

# ntl_disk_tpm : le TPM du poste ouvre les disques que PASSPHRASE ouvre ; la phrase reste valable.
ntl_disk_tpm() {
    local device options name line changed=''
    if [ ! -e /dev/tpmrm0 ]; then ntl_warn "Aucun TPM 2.0 : la phrase de passe reste demandée."; return 0; fi
    # initramfs-tools ne sait pas employer systemd-cryptenroll : clevis fait le même travail.
    if command -v update-initramfs >/dev/null && ! command -v dracut >/dev/null; then
        if ! command -v clevis-luks-bind >/dev/null; then ntl_install clevis-luks clevis-tpm2 clevis-initramfs; fi
        for device in $(ntl_disk_encrypted); do
            if grep -q tpm2 <<<"$(clevis luks list -d "$device" 2>/dev/null)"; then continue; fi
            printf '%s' "$PASSPHRASE" | clevis luks bind -k - -d "$device" tpm2 '{"pcr_ids":"7"}' && changed=1
        done
    else
        for device in $(ntl_disk_encrypted); do
            if grep -q systemd-tpm2 <<<"$(cryptsetup luksDump "$device")"; then continue; fi
            PASSWORD=$PASSPHRASE systemd-cryptenroll --tpm2-device=auto --tpm2-pcrs=7 "$device" && changed=1
        done
        # Quatrième colonne de crypttab : options, « - » ou absente si aucune.
        while IFS= read -r line; do
            case $line in '' | '#'* | *tpm2-device=*) printf '%s\n' "$line"; continue ;; esac
            read -r name device key options <<<"$line"
            case ${options:-} in '' | - | none) options=tpm2-device=auto ;; *) options=$options,tpm2-device=auto ;; esac
            printf '%s %s %s %s\n' "$name" "$device" "${key:-none}" "$options"
        done </etc/crypttab >/etc/crypttab.ntlike
        cat /etc/crypttab.ntlike >/etc/crypttab
        rm -f /etc/crypttab.ntlike
    fi
    [ -n "$changed" ] || { ntl_warn "Le TPM n'ouvre aucun disque."; return 0; }
    ntl_initramfs_all
}

# initramfs de tous les noyaux, avec l'outil présent.
ntl_initramfs_all() {
    if command -v update-initramfs >/dev/null; then update-initramfs -u -k all
    # openSUSE peut mettre noyaux et initramfs sur la partition EFI : dracut seul écrirait les siens dans /boot, où rien ne les lit.
    elif command -v sdbootutil >/dev/null && [ -d /boot/efi/loader/entries ]; then sdbootutil mkinitrd
    elif command -v dracut >/dev/null; then dracut --regenerate-all --force
    elif command -v mkinitcpio >/dev/null; then mkinitcpio -P; fi
}

# ntl_boot_efi : NTL_ESP reçoit le dossier de la partition EFI, NTL_LOADER le premier chargeur à lancer (« /EFI/debian/shimx64.efi »), signé s'il y
# en a un ; NTL_ARCH : x64, aa64 ou ia32. 1 s'il manque quelque chose.
ntl_boot_efi() {
    local folder name
    NTL_LOADER='' NTL_ARCH=''
    for NTL_ESP in /boot/efi /efi /boot ''; do if [ -d "$NTL_TARGET$NTL_ESP/EFI" ]; then break; fi; done
    [ -n "$NTL_ESP" ] || return 1
    case $(uname -m) in x86_64) NTL_ARCH=x64 ;; aarch64) NTL_ARCH=aa64 ;; i?86) NTL_ARCH=ia32 ;; *) return 1 ;; esac
    for folder in "$NTL_TARGET$NTL_ESP/EFI/$NTL_ID" "$NTL_TARGET$NTL_ESP/EFI/debian" "$NTL_TARGET$NTL_ESP"/EFI/*; do
        case ${folder##*/} in [Bb][Oo][Oo][Tt] | Microsoft) continue ;; esac
        # SUSE nomme ses fichiers signés sans l'architecture ; son « grubx64.efi » n'a pas de signature.
        for name in "shim$NTL_ARCH" shim "grub$NTL_ARCH" grub; do
            if [ -f "$folder/$name.efi" ]; then NTL_LOADER=/EFI/${folder##*/}/$name.efi; return 0; fi
        done
    done
    return 1
}

# ntl_boot_removable : copie le chargeur au chemin de secours de l'UEFI ; un disque déplacé ou cloné démarre alors sans entrée dans le micrologiciel.
ntl_boot_removable() {
    local folder name place
    if ! ntl_boot_efi; then
        if [ -z "$NTL_ESP" ]; then ntl_warn "Aucune partition EFI : le poste démarre en BIOS."
        elif [ -z "$NTL_ARCH" ]; then ntl_warn "Architecture sans chemin de secours."
        else ntl_warn "Chargeur de démarrage introuvable sur la partition EFI."; fi
        return 0
    fi
    folder=$NTL_TARGET$NTL_ESP${NTL_LOADER%/*} place=$NTL_TARGET$NTL_ESP/EFI/BOOT
    mkdir -p "$place"
    # openSUSE y met déjà shim et de quoi relancer le chargeur de son dossier.
    if [ -f "$place/fallback.efi" ] && [ -f "$place/BOOT${NTL_ARCH^^}.EFI" ]; then return 0; fi
    cp -f -- "$NTL_TARGET$NTL_ESP$NTL_LOADER" "$place/BOOT${NTL_ARCH^^}.EFI"
    case $NTL_LOADER in
        */shim.efi) set -- grub.efi MokManager.efi grub.cfg ;;
        *) set -- "grub$NTL_ARCH.efi" "mm$NTL_ARCH.efi" ;;
    esac
    for name in "$@"; do if [ -f "$folder/$name" ]; then cp -f -- "$folder/$name" "$place/"; fi; done
    if [ "$NTL_FAMILY" = debian ]; then echo "grub-efi-${NTL_ARCH/x64/amd64} grub2/force_efi_extra_removable boolean true" | sed 's/aa64/arm64/' | debconf-set-selections; fi
}

# ntl_installed_repositories LIGNE… : dépôts « adresse suite composants » d'un poste que l'installeur Debian laisse avec son seul support.
ntl_installed_repositories() {
    local file=/etc/apt/sources.list
    if [ -e "$file" ] && grep -qE '^deb[[:space:]]+(\[[^]]*\][[:space:]]+)?(https?|ftp|file|mirror[a-z+]*):' "$file"; then return 0; fi
    if [ -e "$file" ]; then sed -i -E 's/^deb[[:space:]]+cdrom:/# &/' "$file"; fi
    printf 'deb %s\n' "$@" >>"$file"
}
