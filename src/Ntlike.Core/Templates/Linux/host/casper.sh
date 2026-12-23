# Systèmes d'un support live : couches et fichiers voisins, catalogue, noyau et initrd du support.

# ntl_iso_has IMAGE CHEMIN : vrai si l'image contient ce fichier (chemin sans « / » au début).
ntl_iso_has() {
    if [ ! -f "$NTL_SESSION/iso.files" ]; then ntl_iso_files "$1" >"$NTL_SESSION/iso.files"; fi
    grep -qxF -- "/$2" "$NTL_SESSION/iso.files"
}

# ntl_casper_place SYSTÈME IMAGE ANCIEN NOUVEAU [--full] : met la couche paquetée sur le support, au chemin NOUVEAU.squashfs, avec les
# fichiers que l'image range à côté d'ANCIEN : taille et liste des paquets, la différence avec les couches du dessous ou tout avec --full.
ntl_casper_place() {
    local system=$1 source=$2 old=$3 new=$NTL_SESSION/media/$4 base=$NTL_SESSION/$1
    mkdir -p -- "$(dirname -- "$new")"
    mv -f -- "$NTL_SESSION/layers/$system.squashfs" "$new.squashfs"
    if ntl_iso_has "$source" "$old.size"; then cp -- "$base/size" "$new.size"; fi
    if ntl_iso_has "$source" "$old.packages"; then cp -- "$base/packages" "$new.packages"; fi
    if ntl_iso_has "$source" "$old.manifest.full"; then cp -- "$base/packages" "$new.manifest.full"; fi
    if ntl_iso_has "$source" "$old.manifest"; then
        if [ "${5:-}" = --full ]; then cp -- "$base/packages" "$new.manifest"; else ntl_layer_manifest "$system" >"$new.manifest"; fi
    fi
}

# ntl_casper_sizes DOSSIER : écrit dans le catalogue la taille mesurée des systèmes modifiés (« ntl-size:SYSTÈME,SYSTÈME », la plus grande).
ntl_casper_sizes() {
    local file=$NTL_SESSION/media/$1/install-sources.yaml token name size most
    if [ ! -f "$file" ]; then return 0; fi
    while IFS= read -r token; do
        most=0
        for name in ${token//,/ }; do
            size=$(<"$NTL_SESSION/$name/size")
            if [ "$size" -gt "$most" ]; then most=$size; fi
        done
        sed -i "s/ntl-size:$token\$/$most/" "$file"
    done < <(sed -n 's/.*ntl-size:\([A-Za-z0-9._,-]*\)$/\1/p' "$file")
}

# ntl_casper_split SYSTÈME IMAGE COMPRESSION CHEMIN… : refait chaque couche d'un installeur qui les copie l'une après l'autre. Un fichier
# retiré quitte la couche qui le contient, avec sa fiche de paquet : un « effacement » d'overlay serait copié comme un fichier.
ntl_casper_split() {
    local system=$1 source=$2 wanted=$3 base=$NTL_SESSION/$1 index=0 path below
    shift 3
    mkdir -p -- "$base/split"
    python3 -I - "$base" "$(($# - 1))" <<'PY'
import os, re, stat, sys
base, count = sys.argv[1], int(sys.argv[2])
upper, top = base + '/upper', base + '/into'
def is_whiteout(path):
    try: info = os.lstat(path)
    except OSError: return False
    return stat.S_ISCHR(info.st_mode) and info.st_rdev == 0
def is_opaque(path):
    try: return os.getxattr(path, 'trusted.overlay.opaque', follow_symlinks=False) == b'y'
    except OSError: return False
gone = []
for folder, folders, files in os.walk(upper):
    here = os.path.relpath(folder, upper)
    if here != '.' and is_opaque(folder) and not is_opaque(os.path.join(top, here)):
        os.removexattr(folder, 'trusted.overlay.opaque')
        for layer in range(1, count + 1):
            lower = f'{base}/lower/{layer}/{here}'
            if os.path.isdir(lower): gone += [os.path.join(here, n) for n in os.listdir(lower) if not os.path.lexists(os.path.join(folder, n))]
    for name in files:
        path = os.path.normpath(os.path.join(here, name))
        if is_whiteout(os.path.join(folder, name)) and not is_whiteout(os.path.join(top, path)):
            os.unlink(os.path.join(folder, name))
            gone.append(path)
installed = {l.split('\t')[0].split(':')[0] for l in open(base + '/packages', encoding='utf-8')}
status = 'var/lib/dpkg/status'
for layer in range(1, count + 1):
    lower, work = f'{base}/lower/{layer}', f'{base}/split/{layer}'
    here = sorted({p for p in gone if os.path.lexists(os.path.join(lower, p))})
    os.makedirs(work + '/upper'); os.makedirs(work + '/work'); os.makedirs(work + '/merged')
    if not here: continue
    open(work + '/gone', 'w', encoding='utf-8', errors='surrogateescape').writelines(p + '\n' for p in here)
    if os.path.isfile(os.path.join(lower, status)):
        text = open(os.path.join(lower, status), encoding='utf-8', errors='surrogateescape').read()
        kept = [s for s in text.split('\n\n') if not (m := re.match(r'Package: (\S+)', s)) or m[1] in installed or 'ok installed' not in s]
        os.makedirs(work + '/upper/' + os.path.dirname(status))
        open(work + '/upper/' + status, 'w', encoding='utf-8', errors='surrogateescape').write('\n\n'.join(kept))
PY
    for path in "$@"; do
        index=$((index + 1))
        if [ "$index" -eq $# ]; then
            ntl_pack "$system" "$base/upper" "$NTL_SESSION/layers/$system.squashfs" "$wanted"
            ntl_casper_place "$system" "$source" "$path" "$path"
        elif [ -f "$base/split/$index/gone" ]; then
            below=$base/split/$index
            ntl_overlay "$below/upper" "$below/work" "$base/lower/$index" "$below/merged"
            chmod --reference="$base/lower/$index" -- "$below/merged"
            mkdir -p -- "$(dirname -- "$NTL_SESSION/media/$path")"
            ntl_pack "$system" "$below/merged" "$NTL_SESSION/media/$path.squashfs" "$wanted" -ef "$below/gone"
            if ntl_iso_has "$source" "$path.size"; then
                ntl_root_size "$below/merged" >"$NTL_SESSION/media/$path.size"
            fi
            umount -- "$below/merged"
        fi
    done
}

# ntl_kernel_version FICHIER : version que porte un noyau.
ntl_kernel_version() {
    python3 -I - "$1" <<'PY'
import sys
head = open(sys.argv[1], 'rb').read(65536)
if head[0x202:0x206] == b'HdrS':
    print(head[0x200 + int.from_bytes(head[0x20e:0x210], 'little'):].split(b' ')[0].split(b'\0')[0].decode('ascii', 'replace'))
PY
}

# ntl_casper_kernel SYSTÈME IMAGE NOYAU INITRD : le support démarre le noyau du système ouvert, avec un initrd à jour. Rien n'est refait si ni le
# noyau, ni les modules, ni les réglages de l'initramfs n'ont changé. NOYAU et INITRD : leurs chemins sur le support.
ntl_casper_kernel() {
    local system=$1 source=$2 kernel=${3#/} initrd=${4#/} upper=$NTL_SESSION/$1/upper media=$NTL_SESSION/media version current file changed=''
    ntl_iso_extract "$source" "/$kernel" "$NTL_SESSION/tmp/vmlinuz"
    current=$(ntl_kernel_version "$NTL_SESSION/tmp/vmlinuz")
    version=$(find "$NTL_ROOT/boot" -maxdepth 1 -name 'vmlinuz-*' -printf '%f\n' | sed 's/^vmlinuz-//' | sort -V | tail -n 1)
    if [ -z "$version" ]; then version=$current; fi
    if [ ! -d "$NTL_ROOT/usr/lib/modules/$version" ]; then
        ntl_warn "Noyau du support inchangé : modules ${version:-inconnus} absents du système."
        return 0
    fi
    for file in usr/lib/modules usr/lib/firmware usr/share/initramfs-tools etc/initramfs-tools etc/modprobe.d etc/modules etc/modules-load.d; do
        if [ -e "$upper/$file" ] && [ -n "$(find "$upper/$file" ! -type d -print -quit)" ]; then changed=1; fi
    done
    if [ "$version" = "$current" ] && [ -z "$changed" ]; then return 0; fi
    if [ ! -x "$NTL_ROOT/usr/sbin/mkinitramfs" ]; then ntl_warn "Noyau du support inchangé : initramfs-tools absent du système."; return 0; fi
    # Sans « INITRD=No », que certains programmes d'Ubuntu lisent. L'identifiant du support est refait avec l'initrd.
    chroot "$NTL_ROOT" /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LANG=C.UTF-8 mkinitramfs -o /run/ntlike/outputs/initrd "$version"
    mkdir -p -- "$media/$(dirname -- "$kernel")" "$media/$(dirname -- "$initrd")" "$media/.disk"
    if [ -f "$NTL_ROOT/boot/vmlinuz-$version" ]; then file=$NTL_ROOT/boot/vmlinuz-$version; else file=$NTL_SESSION/tmp/vmlinuz; fi
    if [ "$version" != "$current" ]; then install -m 0644 -- "$file" "$media/$kernel"; fi
    mv -f -- "$NTL_OUT/initrd" "$media/$initrd"
    chmod 0644 -- "$media/$initrd"
    # casper refuse un support dont l'identifiant n'est pas celui de l'initrd.
    if chroot "$NTL_ROOT" /bin/sh -c 'command -v unmkinitramfs' >/dev/null; then
        mkdir -p -- "$NTL_OUT/initrd.d"
        cp -- "$media/$initrd" "$NTL_ROOT/run/ntlike.initrd"
        chroot "$NTL_ROOT" /usr/bin/unmkinitramfs /run/ntlike.initrd /run/ntlike/outputs/initrd.d
        rm -f -- "$NTL_ROOT/run/ntlike.initrd"
        file=$(find "$NTL_OUT/initrd.d" -path '*/conf/uuid.conf' -print -quit)
        if [ -n "$file" ]; then install -m 0644 -- "$file" "$media/.disk/casper-uuid-ntlike"; fi
        rm -rf -- "$NTL_OUT/initrd.d"
    fi
    printf 'Noyau du support : %s\n' "$version"
}
