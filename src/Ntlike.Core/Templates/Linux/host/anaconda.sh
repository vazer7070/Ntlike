# Supports d'Anaconda : Fedora, Red Hat Enterprise Linux et dérivées.

# ntl_anaconda_hook IMAGE SECTION : images/product.img, que l'installeur ouvre par-dessus lui-même, porte cette section de kickstart ; Anaconda
# la lit à la fin de toute installation, automatique ou non.
ntl_anaconda_hook() {
    local iso=$1 name=product work media=$NTL_SESSION/media
    work=$(mktemp -d -p "$NTL_SESSION/tmp")
    # updates.img est ouvert avant product.img : celui des deux que l'image n'a pas reste entier.
    ntl_iso_files "$iso" | grep -E '^/images/(product|updates)\.img$' >"$work/found" || true
    if grep -q product "$work/found"; then
        name=updates
        if grep -q updates "$work/found"; then
            ntl_iso_extract "$iso" "/images/$name.img" "$work/image"
            ntl_unpack_any "$work/image" "$work/root"
        fi
    fi
    mkdir -p -- "$work/root/usr/share/anaconda/post-scripts"
    printf '%s' "$2" >"$work/root/usr/share/anaconda/post-scripts/50-ntlike.ks"
    ntl_initrd_pack "$work/root" "$media/images/$name.img"
    chmod 0644 -- "$media/images/$name.img"
    rm -rf -- "${work:?}"
}

# ntl_unpack_any FICHIER DOSSIER : archive cpio ou tar, compressée ou non, ou système de fichiers.
ntl_unpack_any() {
    local kind
    mkdir -p -- "$2"
    kind=$(file -bL -- "$1")
    case $kind in
        *Squashfs*) unsquashfs -q -n -f -d "$2" "$1" >/dev/null ;;
        *filesystem* | *ext[234]*) mkdir -p -- "$2.mount"; mount -o loop,ro -- "$1" "$2.mount"; cp -a -- "$2.mount/." "$2/"; umount -- "$2.mount" ;;
        *) bsdtar -xpf "$1" -C "$2" ;;
    esac
}

# ntl_media_list IMAGE : pour un poste démarré par le réseau, fichiers de ntlike/ (.list) ; pour les étapes, dossiers des dépôts rpm (.repos).
ntl_media_list() {
    local folder=$NTL_SESSION/media/ntlike
    [ -d "$folder" ] || return 0
    {
        if [ -d "$folder/repo/repodata" ]; then echo /ntlike/repo; fi
        ntl_iso_files "$1" | sed -nE 's,/repodata/repomd\.xml$,,p'
    } >"$folder/.repos"
    (cd -- "$folder" && find . -type f ! -path './repo/*' ! -name .list -printf '%P\n' | LC_ALL=C sort) >"$NTL_SESSION/tmp/list"
    mv -f -- "$NTL_SESSION/tmp/list" "$folder/.list"
}

# ntl_treeinfo IMAGE : sommes de .treeinfo, pour les fichiers changés qu'il nomme.
ntl_treeinfo() {
    local name
    for name in .treeinfo treeinfo; do
        if [ ! -f "$NTL_SESSION/media/$name" ]; then ntl_iso_extract "$1" "/$name" "$NTL_SESSION/media/$name"; fi
        [ -f "$NTL_SESSION/media/$name" ] || continue
        python3 -I - "$NTL_SESSION/media" "$name" <<'PY'
import hashlib, os, re, sys
media, name = sys.argv[1:]
place = os.path.join(media, name)
before = open(place, encoding='utf-8', newline='').read()
def fresh(m):
    path = os.path.join(media, m[1].strip())
    if not os.path.isfile(path): return m[0]
    return m[1] + m[2] + m[3] + ':' + hashlib.new(m[3], open(path, 'rb').read()).hexdigest()
after = re.sub(r'(?m)^([^\s=#\[][^=\n]*?)(\s*=\s*)(md5|sha1|sha256|sha512):[0-9a-f]+', fresh, before)
if after != before: open(place, 'w', encoding='utf-8', newline='').write(after)
else: os.unlink(place)
PY
    done
}

# ntl_media_sum IMAGE SORTIE : somme inscrite dans l'ISO, que contrôle l'entrée « Test this media », si l'image en avait une.
ntl_media_sum() {
    local mark options=()
    if [ -d "$1" ]; then mark=$(grep -rlsm 1 'rd\.live\.check' "$1"/{EFI,boot,isolinux} >/dev/null && echo 'ISO MD5SUM = ') || return 0
    else mark=$(dd if="$1" bs=1 skip=$((16 * 2048 + 883)) count=512 status=none | tr -d '\0'); fi
    case $mark in *'ISO MD5SUM = '*) ;; *) return 0 ;; esac
    case $mark in *'RHLISOSTATUS=1'*) options=(--supported-iso) ;; esac
    ntl_partial "$2"
    implantisomd5 --force "${options[@]}" "$2" >/dev/null
    ntl_partial ''
}
