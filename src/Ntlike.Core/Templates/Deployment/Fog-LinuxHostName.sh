#!/bin/bash
# @@HEADER@@
# Inclus par fog.postdownload : ne jamais appeler exit ni changer une variable de FOS.
# Nom du poste dans FOG, ecrit dans chaque systeme Linux du disque (FOS ne le fait que pour Windows).
ntlikeHostName() {
    local name="$hostname" disk="" part="" parts="" fstype="" root="/tmp/ntlike-root" etc="" system="" found=0

    # FOG transmet le nom ; hostearly vaut 0 si l'administrateur a coupe FOG_CHANGE_HOSTNAME_EARLY.
    [[ -z $name || ${hostearly:-0} == 0 ]] && return 0
    [[ $name =~ ^[A-Za-z0-9]([A-Za-z0-9.-]{0,62}[A-Za-z0-9])?$ ]] || return 0
    mkdir -p "$root" >/dev/null 2>&1
    for disk in ${disks:-$hd}; do
        getPartitions "$disk"
        for part in $parts; do
            fsTypeSetting "$part"
            case $fstype in
                extfs | btrfs | xfs | f2fs) ;;
                *) continue ;;
            esac
            mount "$part" "$root" >/dev/null 2>&1 || continue
            # Sous-volume @ d'un btrfs sans sous-volume par defaut.
            for system in "$root" "$root/@"; do
                etc="$system/etc"
                [[ -d $etc && ! -L $etc ]] || continue
                [[ -e $system/usr/lib/os-release || -f $etc/os-release ]] || continue
                [[ ! -L $etc/hostname && ! -L $etc/hosts ]] || continue
                echo "$name" > "$etc/hostname" || continue
                if grep -qs '^127\.0\.1\.1[[:space:]]' "$etc/hosts"; then
                    sed -i "s/^127\.0\.1\.1[[:space:]].*/127.0.1.1 $name/" "$etc/hosts"
                else
                    echo "127.0.1.1 $name" >> "$etc/hosts"
                fi
                # Sans cela, cloud-init remet le nom de ses donnees au premier demarrage.
                if [[ -d $etc/cloud/cloud.cfg.d && ! -L $etc/cloud && ! -L $etc/cloud/cloud.cfg.d ]]; then
                    echo "preserve_hostname: true" > "$etc/cloud/cloud.cfg.d/99-ntlike-hostname.cfg"
                fi
                echo " * NTLike : $name ($part)"
                found=1
                break
            done
            sync
            umount "$root" >/dev/null 2>&1
        done
    done
    rmdir "$root" >/dev/null 2>&1
    [[ $found -eq 1 ]] || echo " * NTLike : aucun systeme Linux a renommer"
    return 0
}
ntlikeHostName
unset -f ntlikeHostName
