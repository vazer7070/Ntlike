# Lance les étapes de NTLike jointes au support, dans le système installé dont NTL_ROOT est la racine. Bash de l'installeur ou de la session live.
export NTL_HOST='' NTL_MEDIA=''
if [ -f /tmp/ntlike-host ]; then NTL_HOST=$(cat /tmp/ntlike-host); fi
for folder in /run/install/repo /run/install/source /run/install/sources/* /run/initramfs/live /run/install/isodir /run/archiso/bootmnt $(findmnt -rn -t iso9660,udf,vfat -o TARGET); do
    if [ -f "$folder/ntlike/install.sh" ]; then exec sh "$folder/ntlike/install.sh"; fi
done
# Démarrage par le réseau : le support est servi à l'adresse du dépôt ou de l'installeur.
tr ' ' '\n' </proc/cmdline | sed -nE 's/^(inst\.repo|inst\.stage2|inst\.ks|inst\.auto|inst\.script|inst\.install_url|install|autoyast|script|archiso_http_srv|root)=(live:)?((https?|ftp):.*)/\3/p' | sed -E 's,/((images|(boot/[^/]+/)?LiveOS|ntlike)/[^/]+|install)?/*$,,' | sort -u >/tmp/ntlike-urls
while IFS= read -r url <&3; do
    url=${url%/}
    folder=/tmp/ntlike-media/ntlike
    mkdir -p "$folder"
    curl -fsSL --retry 3 -o "$folder/.list" "$url/ntlike/.list" || continue
    while IFS= read -r name; do
        case $name in repo/*) continue ;; esac
        curl -fsSL --retry 3 --create-dirs -o "$folder/$name" "$url/ntlike/$name" || exit 1
    done <"$folder/.list"
    NTL_MEDIA=$url sh "$folder/install.sh"
    rm -rf /tmp/ntlike-media
    exit 0
done 3</tmp/ntlike-urls
# Aucune adresse : disque ou clé qui porte le support, même démonté.
for device in $(lsblk -nrpo NAME,FSTYPE | awk '$2 == "iso9660" { print $1 }'); do
    mkdir -p /tmp/ntlike-iso
    mount -o ro "$device" /tmp/ntlike-iso || continue
    if [ -f /tmp/ntlike-iso/ntlike/install.sh ]; then sh /tmp/ntlike-iso/ntlike/install.sh; umount /tmp/ntlike-iso; exit 0; fi
    umount /tmp/ntlike-iso
done
echo "NTLike : étapes introuvables."
