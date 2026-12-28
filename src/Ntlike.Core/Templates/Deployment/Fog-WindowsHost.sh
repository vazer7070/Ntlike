#!/bin/bash
# @@HEADER@@
# Inclus par fog.postdownload : ne jamais appeler exit ni changer une variable de FOS.
# Nom et adresse principale de l'hote FOG, deposes dans Windows : NTLike y prend l'adresse qui nomme le poste.
ntlikeWindowsHost() {
    local name="$hostname" address="${mac%%|*}" disk="" part="" parts="" fstype="" windows="" setup="" root="/tmp/ntlike-host" found=0

    [[ $name =~ ^[A-Za-z0-9-]{1,63}$ ]] || name=""
    [[ $address =~ ^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$ ]] || address=""
    [[ -z $name && -z $address ]] && return 0
    mkdir -p "$root" >/dev/null 2>&1
    for disk in ${disks:-$hd}; do
        getPartitions "$disk"
        for part in $parts; do
            fsTypeSetting "$part"
            [[ $fstype == ntfs ]] || continue
            ntfs-3g -o remove_hiberfile,rw "$part" "$root" >/dev/null 2>&1 || continue
            windows=$(find "$root" -maxdepth 1 -type d -iname windows | head -n 1)
            if [[ -n $windows && -n $(find "$windows" -maxdepth 3 -type f -ipath '*/system32/config/system' | head -n 1) ]]; then
                setup=$(find "$windows" -maxdepth 1 -type d -iname setup | head -n 1)
                setup="${setup:-$windows/Setup}"
                mkdir -p "$setup"
                if printf 'name=%s\r\nmac=%s\r\n' "$name" "$address" > "$setup/@@FILE@@"; then
                    echo " * NTLike : ${name:-sans nom} ${address:-sans adresse} ($part)"
                    found=1
                fi
            fi
            sync
            umount "$root" >/dev/null 2>&1
        done
    done
    rmdir "$root" >/dev/null 2>&1
    [[ $found -eq 1 ]] || echo " * NTLike : aucune partition Windows"
    return 0
}
ntlikeWindowsHost
unset -f ntlikeWindowsHost
