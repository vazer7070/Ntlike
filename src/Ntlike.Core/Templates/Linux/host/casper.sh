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

# ntl_casper_sizes DOSSIER : écrit dans le catalogue ce que les systèmes modifiés sont devenus : leur taille mesurée (« ntl-size:SYSTÈME,SYSTÈME »,
# la plus grande) et leur noyau.
ntl_casper_sizes() {
    local file=$NTL_SESSION/media/$1/install-sources.yaml token name size most systems=()
    if [ ! -f "$file" ]; then return 0; fi
    while IFS= read -r token; do
        most=0
        for name in ${token//,/ }; do
            size=$(<"$NTL_SESSION/$name/size")
            if [ "$size" -gt "$most" ]; then most=$size; fi
            systems+=("$name")
        done
        sed -i "s/ntl-size:$token\$/$most/" "$file"
    done < <(sed -n 's/.*ntl-size:\([A-Za-z0-9._,-]*\)$/\1/p' "$file")
    ntl_casper_default_kernel "$file" "${systems[@]}"
}

# ntl_casper_default_kernel CATALOGUE SYSTÈME… : retirer des en-têtes ou des microprogrammes emporte « linux-generic », le paquet que l'installeur pose
# (« kernel: default: »). Il irait le reprendre sur le réseau, ou s'arrêterait sans lui : le catalogue nomme alors le noyau resté dans les systèmes.
ntl_casper_default_kernel() {
    local file=$1 usual kernel='' system names found
    shift
    usual=$(sed -n '/^kernel:/,/^[^ ]/s/^ *default: *//p' "$file")
    if [ -z "$usual" ]; then return 0; fi
    for system in "$@"; do
        names=$(cut -f 1 "$NTL_SESSION/$system/packages" | cut -d : -f 1)
        if grep -qxF -- "$usual" <<<"$names"; then continue; fi
        # « linux-image-generic » apporte les mises à jour ; s'il est parti aussi, le noyau lui-même, que tous les systèmes ont.
        if grep -qxF -- "linux-image-${usual#linux-}" <<<"$names"; then
            kernel=${kernel:-linux-image-${usual#linux-}}
            continue
        fi
        found=$(sed -n '/^linux-image-[0-9]/p' <<<"$names" | sort -V | tail -n 1)
        kernel=${found:-$kernel}
    done
    if [ -z "$kernel" ]; then return 0; fi
    sed -i "/^kernel:/,/^[^ ]/s/^\( *default: *\).*/\1$kernel/" "$file"
    printf 'Noyau de l'\''installeur : %s\n' "$kernel"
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

# ntl_layer_changes SYSTÈME CHEMIN… : fichiers ajoutés, retirés ou changés sous ces chemins ; un fichier réécrit à l'identique n'en est pas un.
ntl_layer_changes() {
    local base=$NTL_SESSION/$1 file layer layers
    IFS=: read -ra layers <"$base/lowers" || true
    shift
    while IFS= read -r file; do
        for layer in "${layers[@]}"; do
            if [ -e "$layer/$file" ] || [ -L "$layer/$file" ]; then
                if [ -L "$layer/$file" ] && [ "$(readlink -- "$layer/$file")" = "$(readlink -- "$base/upper/$file")" ]; then continue 2; fi
                if [ -f "$base/upper/$file" ] && cmp -s -- "$layer/$file" "$base/upper/$file"; then continue 2; fi
                break
            fi
        done
        printf '%s\n' "$file"
    done < <(cd "$base/upper" && find "$@" ! -type d -print 2>/dev/null)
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
    local system=$1 source=$2 kernel=${3#/} initrd=${4#/} upper=$NTL_SESSION/$1/upper media=$NTL_SESSION/media version current file changed
    ntl_iso_extract "$source" "/$kernel" "$NTL_SESSION/tmp/vmlinuz"
    current=$(ntl_kernel_version "$NTL_SESSION/tmp/vmlinuz")
    # Un noyau que les étapes viennent de poser l'emporte, même plus ancien que celui du support.
    if [ -d "$upper/boot" ]; then version=$(find "$upper/boot" -maxdepth 1 -type f -name 'vmlinuz-*' -printf '%f\n' | sed 's/^vmlinuz-//' | sort -V | tail -n 1); else version=''; fi
    if [ -z "$version" ]; then version=$(find "$NTL_ROOT/boot" -maxdepth 1 -name 'vmlinuz-*' -printf '%f\n' | sed 's/^vmlinuz-//' | sort -V | tail -n 1); fi
    if [ -z "$version" ]; then version=$current; fi
    if [ ! -d "$NTL_ROOT/usr/lib/modules/$version" ]; then
        ntl_warn "Noyau du support inchangé : modules ${version:-inconnus} absents du système."
        return 0
    fi
    changed=$(ntl_layer_changes "$system" usr/lib/modules usr/lib/firmware usr/share/initramfs-tools etc/initramfs-tools etc/modprobe.d etc/modules etc/modules-load.d | grep -v '/modules\.[a-z.]*$' | head -n 1 || true)
    if [ "$version" = "$current" ] && [ -z "$changed" ]; then return 0; fi
    if [ ! -x "$NTL_ROOT/usr/sbin/mkinitramfs" ]; then ntl_warn "Noyau du support inchangé : initramfs-tools absent du système."; return 0; fi
    # Sans « INITRD=No », que certains programmes d'Ubuntu lisent. L'identifiant du support est refait avec l'initrd.
    chroot "$NTL_ROOT" /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LANG=C.UTF-8 mkinitramfs -o /run/ntlike/outputs/initrd "$version"
    mkdir -p -- "$media/$(dirname -- "$kernel")" "$media/$(dirname -- "$initrd")" "$media/.disk"
    if [ -f "$NTL_ROOT/boot/vmlinuz-$version" ]; then file=$NTL_ROOT/boot/vmlinuz-$version; else file=$NTL_SESSION/tmp/vmlinuz; fi
    if [ "$version" != "$current" ]; then install -m 0644 -- "$file" "$media/$kernel"; fi
    mv -f -- "$NTL_OUT/initrd" "$media/$initrd"
    chmod 0644 -- "$media/$initrd"
    # casper et live-boot refusent un support dont l'identifiant n'est pas celui de l'initrd.
    if chroot "$NTL_ROOT" /bin/sh -c 'command -v unmkinitramfs' >/dev/null; then
        mkdir -p -- "$NTL_OUT/initrd.d"
        cp -- "$media/$initrd" "$NTL_ROOT/run/ntlike.initrd"
        chroot "$NTL_ROOT" /usr/bin/unmkinitramfs /run/ntlike.initrd /run/ntlike/outputs/initrd.d
        rm -f -- "$NTL_ROOT/run/ntlike.initrd"
        file=$(find "$NTL_OUT/initrd.d" -path '*/conf/uuid.conf' -print -quit)
        if [ -n "$file" ]; then install -m 0644 -- "$file" "$media/.disk/$(basename -- "$(dirname -- "$kernel")")-uuid-ntlike"; fi
        rm -rf -- "$NTL_OUT/initrd.d"
    fi
    printf 'Noyau du support : %s\n' "$version"
}

# ntl_initrd_files IMAGE INITRD [ENTRÉE NOM CHEMIN]… : archive de plus, chargée après l'initrd du support, qui reste tel quel. NOM : celui du fichier
# sur l'ordinateur, gardé quand CHEMIN est un dossier de l'initramfs.
ntl_initrd_files() {
    local source=$1 initrd=${2#/} work=$NTL_SESSION/initrd
    shift 2
    mkdir -p -- "$work/files" "$NTL_SESSION/media/ntlike"
    if [ -f "$NTL_SESSION/media/$initrd" ]; then ln -s -- "$NTL_SESSION/media/$initrd" "$work/original"
    elif [ -n "$initrd" ]; then ntl_iso_extract "$source" "/$initrd" "$work/original"; fi
    ntl_initrd_place "$work/original" "$work/files" "$@"
    (cd "$work/files" && find . -mindepth 1 -print0 | LC_ALL=C sort -z | cpio --quiet -0 -o -H newc -R 0:0) >"$NTL_SESSION/media/ntlike/initrd.img"
    rm -rf -- "$work"
}

# ntl_initrd_place ORIGINAL DOSSIER [ENTRÉE NOM CHEMIN]… : range les entrées dans DOSSIER, à leur place dans l'initramfs ORIGINAL.
#   - Un dossier de l'archive remplacerait le lien du même nom (/lib vers /usr/lib) : les fichiers vont là où mène le lien.
#   - initramfs-tools n'exécute d'un dossier de scripts/ que ce que nomme son fichier ORDER : les scripts ajoutés y sont inscrits à la fin.
ntl_initrd_place() {
    python3 -I - "$NTL_SHARE/inputs" "$@" <<'PY'
import os, posixpath, re, shlex, shutil, subprocess, sys
inputs, original, files, *words = sys.argv[1:]
tools = ((b'\x28\xb5\x2f\xfd', 'zstd'), (b'\x02\x21\x4c\x18', 'lz4'), (b'\x04\x22\x4d\x18', 'lz4'), (b'\x1f\x8b', 'gzip'), (b'\xfd7zXZ', 'xz'), (b'BZh', 'bzip2'), (b'\x5d\x00\x00', 'lzma'))
links, folders, orders, tooled = {}, {'/'}, {}, False

def read(stream, seekable):
    """Éléments d'un initrd : plusieurs archives cpio à la suite, la dernière compressée."""
    at = 0
    while head := stream.read(4):
        at += 4
        if head == b'\0' * 4: continue
        if head != b'0707':
            tool = next((t for magic, t in tools if magic.startswith(head[:len(magic)])), None)
            if tool is None or not seekable: raise ValueError
            os.lseek(stream.fileno(), at - 4, os.SEEK_SET)
            with subprocess.Popen([tool, '-dc'], stdin=stream, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as inner: yield from read(inner.stdout, False)
            return
        head += stream.read(106)
        fields = [int(head[6 + 8 * i:14 + 8 * i], 16) for i in range(13)]
        mode, size, length = fields[1], fields[6], fields[11]
        name = stream.read(length)[:-1].decode('utf-8', 'surrogateescape')
        stream.read(-(110 + length) % 4)
        data = stream.read(size)
        stream.read(-size % 4)
        at += 106 + length + -(110 + length) % 4 + size + -size % 4
        if name != 'TRAILER!!!': yield posixpath.normpath('/' + name), mode & 0o170000, data

try:
    with open(original, 'rb') as stream:
        for name, kind, data in read(stream, True):
            links.pop(name, None)
            if kind == 0o120000: links[name] = data.decode('utf-8', 'surrogateescape')
            elif kind == 0o040000: folders.add(name)
            elif name == '/scripts/functions': tooled = True
            elif m := re.fullmatch(r'/scripts/([^/]+)/ORDER', name): orders[m[1]] = data.decode('utf-8', 'surrogateescape')
except (OSError, ValueError): print("##ntlike warning Initramfs du support illisible : fichiers ajoutés tels quels.")

def follow(path, depth=0):
    """Chemin réel dans l'initramfs, une fois suivis les liens de l'original."""
    here = '/'
    for part in [p for p in path.split('/') if p]:
        here = posixpath.normpath(posixpath.join(here, part))
        if here in links and depth < 40: here = follow(posixpath.join(posixpath.dirname(here), links[here]), depth + 1)
    return here
def place(source, path):
    if os.path.isdir(source) and not os.path.islink(source):
        path = follow(path)
        os.makedirs(files + path, exist_ok=True)
        for name in sorted(os.listdir(source)): place(source + '/' + name, posixpath.join(path, name))
        return
    folder = follow(posixpath.dirname(path))
    target = files + posixpath.join(folder, posixpath.basename(path))
    os.makedirs(files + folder, exist_ok=True)
    if os.path.lexists(target): os.unlink(target)
    links.pop(target[len(files):], None)
    if os.path.islink(source): links[target[len(files):]] = os.readlink(source)
    shutil.copy(source, target, follow_symlinks=False)
for name, title, path in zip(*[iter(words)] * 3):
    path, source = posixpath.normpath('/' + path.lstrip('/')), inputs + '/' + name
    # Comme cp : un fichier copié au nom d'un dossier va dans ce dossier.
    if not os.path.isdir(source) and (follow(path) in folders or os.path.isdir(files + follow(path))): path = posixpath.join(follow(path), title)
    place(source, path)

scripts = files + '/scripts'
for step in sorted(os.listdir(scripts)) if tooled and os.path.isdir(scripts) else []:
    folder = f'{scripts}/{step}'
    if os.path.islink(folder) or not os.path.isdir(folder) or os.path.lexists(folder + '/ORDER'): continue
    names = sorted(n for n in os.listdir(folder) if os.path.isfile(f'{folder}/{n}'))
    for name in names: os.chmod(f'{folder}/{name}', 0o755)
    order = orders.get(step, '')
    known = {w for l in order.split('\n') for w in l.split()}
    paths = [p for p in (shlex.quote(f'/scripts/{step}/{n}') for n in names) if p not in known]
    # Un dossier sans ORDER arrête le démarrage.
    if paths or step not in orders:
        with open(folder + '/ORDER', 'w', encoding='utf-8', errors='surrogateescape', newline='\n') as f:
            f.write(order + ''.join(f'{p} "$@"\n[ -e /conf/param.conf ] && . /conf/param.conf\n' for p in paths))
        os.chmod(folder + '/ORDER', 0o644)
PY
}

# ntl_casper_compact IMAGE COMPRESSION CHEMIN COUCHE LIVE… [-- COUCHE…]… : refait la couche partagée COUCHE sans ce que tous les systèmes gardés ont
# retiré, vers CHEMIN.squashfs. LIVE : pile de la session live, du bas vers le haut. Chaque groupe « -- » : les couches qu'un système
# pose au-dessus de COUCHE. La session live garde ce dont elle a besoin : apt y simule chaque retrait.
ntl_casper_compact() {
    local source=$1 wanted=$2 path=$3 part=$4 base=$NTL_SESSION/compact index=0 lower='' item name block above groups=() bases=() top names=() before after
    local protected='casper|snapd|ubiquity|ubiquity-.*|calamares|cloud-init|gdm3|sddm|lightdm|gnome-shell|ubuntu-session|plasma-desktop|lxqt-session|network-manager|netplan\.io|systemd|udev|apt|dpkg|python3|linux-(image|modules|firmware).*|(grub|shim)-.*|openssh-server|xserver-xorg|xwayland'
    shift 4
    rm -rf --one-file-system -- "$base"
    mkdir -p -- "$base/upper" "$base/work"
    ntl_mount_layer "$source" "$part" "$base/layer"
    while [ $# -gt 0 ] && [ "$1" != -- ]; do
        index=$((index + 1))
        ntl_mount_layer "$source" "$1" "$base/$index"
        lower=$base/$index${lower:+:$lower}
        shift
    done
    while [ $# -gt 0 ]; do
        shift
        above='' top=''
        while [ $# -gt 0 ] && [ "$1" != -- ]; do
            index=$((index + 1))
            ntl_mount_layer "$source" "$1" "$base/$index"
            above=${above:+$above:}$base/$index
            if [ -f "$base/$index/var/lib/dpkg/status" ]; then top=$base/$index; fi
            shift
        done
        groups+=("$above")
        bases+=("${top:-$base/layer}")
    done
    ntl_status_names "$base/layer" >"$base/gone"
    for item in "${bases[@]}"; do
        ntl_status_names "$item" >"$base/left"
        LC_ALL=C comm -23 "$base/gone" "$base/left" >"$base/next"
        mv -f -- "$base/next" "$base/gone"
    done
    mapfile -t names <"$base/gone"
    : >"$base/packages"
    if [ "${#names[@]}" -gt 0 ]; then
        ntl_overlay "$base/upper" "$base/work" "$lower" "$NTL_ROOT"
        ntl_enter_root
        if ! grep -Exq "$protected" <<<"$(ntl_purge_with "${names[@]}")"; then cp -- "$base/gone" "$base/packages"
        else for name in "${names[@]}"; do if ! grep -Exq "$protected" <<<"$(ntl_purge_with "$name")"; then printf '%s\n' "$name" >>"$base/packages"; fi; done; fi
        ntl_leave_root
        umount -- "$NTL_ROOT"
    fi
    for ((item = index; item > 0; item--)); do if [ -f "$base/$item/var/lib/snapd/seed/seed.yaml" ] && [[ ":$lower:" == *":$base/$item:"* ]]; then cat -- "$base/$item/var/lib/snapd/seed/seed.yaml"; break; fi; done |
        sed -n 's/^ *-\{0,1\} *name: *//p' >"$base/snaps"
    ntl_hidden_files "$base/layer" "$base/packages" "$base/snaps" "${groups[@]}" >"$base/exclude"
    if [ -s "$base/exclude" ]; then
        read -r name block < <(ntl_layer_format "$source" "$part")
        if [ "$wanted" != same ]; then name=$wanted; fi
        ntl_squash "$base/layer" "$NTL_SESSION/media/$path.squashfs" "$name" "$block" -ef "$base/exclude"
        if [ "${part:0:1}" != @ ]; then
            IFS=: read -r _ before _ _ <<<"$part"
            after=$(stat -c %s "$NTL_SESSION/media/$path.squashfs")
            printf '%s : %s fichiers retirés, %s Mo de moins\n' "$path" "$(wc -l <"$base/exclude")" $(((before - after) / 1000000))
        fi
    fi
    while IFS= read -r item; do umount -- "$item"; done < <(find "$base" -mindepth 1 -maxdepth 1 -type d -exec mountpoint -q {} \; -print)
}

ntl_status_names() { awk '/^Package: / { name = $2 } /^Status: install ok installed/ { print name }' "$1/var/lib/dpkg/status" | LC_ALL=C sort -u; }

# ntl_purge_with PAQUET… : ce qui partirait avec eux de la racine ouverte.
ntl_purge_with() { chroot "$NTL_ROOT" /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LANG=C.UTF-8 apt-get -s -o Debug::NoLocking=1 --allow-remove-essential purge "$@" 2>/dev/null | sed -n 's/^Purg \([^ ]*\).*/\1/p'; }

# ntl_hidden_files COUCHE PAQUETS SNAPS_GARDÉS SYSTÈME… : fichiers de COUCHE, de ces paquets ou de la liste des snaps, qu'aucun système ne voit plus.
# SYSTÈME : dossiers des couches posées au-dessus, séparés par « : ».
ntl_hidden_files() {
    python3 -I - "$@" <<'PY'
import glob, os, stat, sys
layer, packages, snaps, *systems = sys.argv[1:]
snaps = set(open(snaps, encoding='utf-8').read().split())
def masks(folders):
    found = set()
    for base in folders:
        for folder, _, names in os.walk(base):
            here = '' if folder == base else os.path.relpath(folder, base) + '/'
            if here:
                try:
                    if os.getxattr(folder, 'trusted.overlay.opaque') == b'y': found.add(here)
                except OSError: pass
            for name in names:
                info = os.lstat(os.path.join(folder, name))
                if stat.S_ISCHR(info.st_mode) and info.st_rdev == 0: found.add(here + name)
    return found
def is_hidden(path, found):
    if path in found: return True
    at = path.find('/')
    while at > 0:
        if path[:at] in found or path[:at + 1] in found: return True
        at = path.find('/', at + 1)
    return False
every, root = [masks(s.split(':')) for s in systems], glob.escape(layer)
def candidates():
    for name in open(packages, encoding='utf-8').read().split():
        for lists in glob.glob(f'{root}/var/lib/dpkg/info/{name}.list') + glob.glob(f'{root}/var/lib/dpkg/info/{name}:*.list'):
            yield from open(lists, encoding='utf-8', errors='surrogateescape').read().splitlines()
    for path in glob.glob(f'{root}/var/lib/snapd/seed/snaps/*.snap') + glob.glob(f'{root}/var/lib/snapd/snaps/*.snap'):
        if os.path.basename(path).rsplit('_', 1)[0] not in snaps: yield path[len(layer):]
sys.stdout.reconfigure(encoding='utf-8', errors='surrogateescape')
for path in sorted({c.lstrip('/') for c in candidates()} - {''}):
    try: mode = os.lstat(os.path.join(layer, path)).st_mode
    except OSError: continue
    if (stat.S_ISREG(mode) or stat.S_ISLNK(mode)) and every and all(is_hidden(path, m) for m in every): print(path)
PY
}
