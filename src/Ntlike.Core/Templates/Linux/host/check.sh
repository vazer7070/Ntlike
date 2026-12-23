# Contrôle d'une image refaite, sans la démarrer.

# ntl_deliver_iso IMAGE SORTIE [--unchecked] : contrôle SORTIE.partial, refaite à partir d'IMAGE, puis lui donne son nom.
ntl_deliver_iso() {
    ntl_keep_source "$1" "$2"
    ntl_partial "$2.partial"
    if [ "${3:-}" != --unchecked ]; then ntl_check_iso "$2.partial" "$1"; fi
    mv -f -- "$2.partial" "$2"
    ntl_partial ''
    ntl_give "$2"
}

# ntl_check_iso IMAGE ORIGINALE : échoue en nommant ce qui empêcherait l'image de démarrer ou d'installer :
#   - démarrage BIOS, UEFI ou clé USB perdu, .disk/info absent ;
#   - somme de md5sum.txt fausse, paquet ou index du dépôt absent ou changé ;
#   - couche d'un système absente ou illisible, taille annoncée trop petite ;
#   - entrée de menu sans son noyau, un initrd, une couche de la session live ou les modules de son noyau, initrd d'un autre support.
# Un défaut que l'originale a déjà n'est pas retenu.
ntl_check_iso() {
    local work=$NTL_SESSION/check count
    mkdir -p -- "$work"
    ntl_iso_table "$1" >"$work/table"
    if [ -f "$2" ]; then
        if ! diff <(ntl_iso_equipment "$2") <(ntl_iso_equipment "$1") >"$work/boot"; then
            cat -- "$work/boot" >&2
            ntl_fail "Le démarrage de l'image (BIOS, UEFI ou clé USB) n'est plus celui de l'originale."
        fi
    fi
    ntl_check_content "$1" "$work/table" >"$work/faults"
    if [ -s "$work/faults" ]; then
        ntl_iso_table "$2" >"$work/table.before"
        ntl_check_content "$2" "$work/table.before" >"$work/before"
        LC_ALL=C comm -23 <(LC_ALL=C sort -u "$work/faults") <(LC_ALL=C sort -u "$work/before") >"$work/new"
        if [ -s "$work/new" ]; then
            head -n 20 -- "$work/new"
            count=$(wc -l <"$work/new")
            ntl_fail "Image refusée : $(head -n 1 -- "$work/new")$([ "$count" -eq 1 ] || printf ' (%s défauts)' "$count")."
        fi
    fi
}

# Équipement de démarrage, sans les valeurs qui changent d'une image à l'autre ; « Gap1 » n'est qu'un bourrage de fin.
ntl_iso_equipment() {
    xorriso -indev "$1" -report_el_torito plain -report_system_area plain 2>/dev/null |
        { grep -E '^(El Torito (boot img|img path|img opts)|System area (options|summary)|GPT (partname|type)|Partition offset)' || true; } |
        awk '/Gap[0-9]/ { skip = 1; next } skip && /GPT type/ { skip = 0; next } { print }' | sed -E 's/ +[0-9]+$//'
}

# ntl_iso_modules IMAGE DÉCALAGE VERSION : vrai si cette couche contient les modules de ce noyau.
ntl_iso_modules() {
    local folder
    for folder in usr/lib lib; do
        if [ -n "$(unsquashfs -q -n -o "$2" -cat "$1" "$folder/modules/$3/modules.dep" 2>/dev/null | head -c 1 || true)" ]; then return 0; fi
    done
    return 1
}

# ntl_check_content IMAGE TABLE : un défaut par ligne.
ntl_check_content() {
    local image=$1 kind label version places place layer found
    python3 -I - "$1" "$2" >"$2.found" <<'PY'
import gzip, hashlib, posixpath, re, shlex, subprocess, sys
iso, files, links = sys.argv[1], {}, set()
import os
folder = os.path.isdir(iso)
for line in open(sys.argv[2], encoding='utf-8', errors='surrogateescape'):
    kind, offset, size, name = line.rstrip('\n').split('\t', 3)
    if kind == 'f': files[name] = (int(offset), int(size))
    elif kind == 'l': links.add(name)
def fault(text): print('fault\t' + text)
def blocks(name, limit=None):
    offset, size = files[name]
    with open(iso + name if folder else iso, 'rb') as f:
        f.seek(offset)
        size = size if limit is None else min(size, limit)
        while size and (block := f.read(min(size, 1 << 20))): size -= len(block); yield block
def read(name, limit=None): return b''.join(blocks(name, limit))
def text(name): return read(name).decode('utf-8', 'replace')
def digest(name, kind):
    h = hashlib.new(kind)
    for block in blocks(name): h.update(block)
    return h.hexdigest()

if '/.disk/info' not in files and '/.disk/mini-info' not in files: fault('/.disk/info absent')
if '/md5sum.txt' in files:
    entries = [l.split(None, 1) for l in text('/md5sum.txt').splitlines() if l.strip()]
    total, done, shown = sum(files.get('/' + n.lstrip('*').removeprefix('./'), (0, 0))[1] for _, n in entries) or 1, 0, -1
    for value, name in entries:
        name = '/' + name.lstrip('*').removeprefix('./')
        # La liste de Debian nomme aussi ce qui se voit à travers les liens, et isolinux.bin que xorriso réécrit.
        if name.startswith('/isolinux/') or any(name == l or name.startswith(l + '/') for l in links): continue
        if name not in files: fault(name + ' absent, cité par md5sum.txt')
        elif digest(name, 'md5') != value: fault(name + ' : somme fausse dans md5sum.txt')
        done += files.get(name, (0, 0))[1]
        if not folder and done * 100 // total != shown: shown = done * 100 // total; print('##ntlike progress %d' % shown, file=sys.stderr, flush=True)

for name in [n for n in files if re.match(r'/dists/[^/]+/.+/Packages(\.gz)?$', n) and n[:-3] not in files]:
    content = gzip.decompress(read(name)).decode('utf-8', 'replace') if name.endswith('.gz') else text(name)
    for item in content.split('\n\n'):
        path, size = re.search(r'^Filename: (?:\./)?(\S+)', item, re.M), re.search(r'^Size: (\d+)', item, re.M)
        if path and files.get('/' + path[1], (0, -1))[1] != int(size[1]): fault('Dépôt : /' + path[1] + ' absent ou changé')
for name in [n for n in files if re.match(r'/dists/[^/]+/Release$', n)]:
    for value, _, path in re.findall(r'^ ([0-9a-f]{64}) +(\d+) (\S+)$', text(name), re.M):
        path = name[:-7] + path
        if path in files and digest(path, 'sha256') != value: fault(path + ' : empreinte fausse dans Release')

layers = next((posixpath.dirname(n) for n in files if re.match(r'/(casper[^/]*|live)/[^/]+\.(squashfs|erofs)$', n)), None)
def stack(path):
    base, _, extension = path.rpartition('.')
    parts = base.split('.')
    return ['.'.join(parts[:i + 1]) + '.' + extension for i in range(len(parts))]
def readable(path):
    if path not in files: return False
    head = read(path, 1028)
    return head[:4] == b'hsqs' or head[1024:] == b'\xe2\xe1\xf5\xe0'
def check(label, names, size=None):
    for name in names:
        if not readable(f'{layers}/{name}'): fault(f'{label} : couche {name} absente ou illisible')
    least = sum(files.get(f'{layers}/{n}', (0, 0))[1] for n in names)
    if size is not None and str(size).strip().isdigit() and int(size) < least: fault(f'{label} : taille annoncée trop petite')
if layers and layers + '/install-sources.yaml' in files:
    import yaml
    data = yaml.safe_load(read(layers + '/install-sources.yaml'))
    sources = data if isinstance(data, list) else (data or {}).get('sources') or []
    if not sources: fault('Aucun système dans install-sources.yaml')
    for source in sources:
        base, _, extension = source['path'].rpartition('.')
        paths = [source['path'] if l is None else f'{base}.{l or "no-languages"}.{extension}' for l in source.get('preinstalled_langs') or [None]]
        paths += [v['path'] for v in (source.get('variations') or {}).values() if 'path' in v]
        for path in paths: check(source['id'], stack(path) if source['type'] == 'fsimage-layered' else [path], source.get('size'))
elif layers and layers + '/filesystem.squashfs' in files:
    size = layers + '/filesystem.size'
    check('Système', ['filesystem.squashfs'], text(size) if size in files and layers != '/live' else None)

# ----- Menus : une entrée par noyau et initrd.
def archives(data):
    """Petits fichiers d'un initrd : plusieurs archives cpio à la suite, la dernière compressée."""
    found, at = {}, 0
    while at < len(data):
        if data[at] == 0: at += 1; continue
        if data[at:at + 6] in (b'070701', b'070702'):
            while data[at:at + 6] in (b'070701', b'070702'):
                f = [int(data[at + 6 + 8 * i:at + 14 + 8 * i], 16) for i in range(13)]
                name = data[at + 110:at + 109 + f[11]].decode('utf-8', 'replace').removeprefix('./')
                at = (at + 110 + f[11] + 3) & ~3
                if name.startswith('conf/') and f[6] < 4096: found[name] = data[at:at + f[6]].decode('utf-8', 'replace').strip()
                at = (at + f[6] + 3) & ~3
                if name == 'TRAILER!!!': break
            continue
        for magic, tool in ((b'\x28\xb5\x2f\xfd', 'zstd'), (b'\x02\x21\x4c\x18', 'lz4'), (b'\x04\x22\x4d\x18', 'lz4'), (b'\x1f\x8b', 'gzip'), (b'\xfd7zXZ', 'xz'), (b'BZh', 'bzip2'), (b'\x5d\x00\x00', 'lzma')):
            if data.startswith(magic, at):
                inner = subprocess.run([tool, '-dc'], input=data[at:], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL).stdout
                found |= archives(inner)
        break
    return found
def words(line):
    try: return shlex.split(line, comments=True)
    except ValueError: return line.split()
entries, seen = [], {}
for menu in sorted(files):
    if not re.match(r'/((boot/)?grub2?|isolinux|syslinux|boot/isolinux|boot/syslinux)/[^/]+\.cfg$', menu): continue
    here, kernel, title, options = posixpath.dirname(menu), None, '', []
    place = lambda p: posixpath.normpath(posixpath.join(here, re.sub(r'^\([^)]*\)', '', p)))
    def close(initrds):
        paths = [i for i in initrds if '$' not in i]
        if kernel and '$' not in kernel and paths: entries.append((title, place(kernel), [place(p) for p in paths], options))
    initrds = []
    for line in text(menu).split('\n'):
        w = words(line)
        if not w: continue
        word = w[0].lower()
        if word in ('menuentry', 'label'): close(initrds) if initrds else None; kernel, initrds, title, options = None, [], ' '.join(w[1:2]), []
        elif word == 'menu' and len(w) > 2 and w[1].lower() == 'label': title = ' '.join(w[2:]).replace('^', '')
        elif word in ('linux', 'linuxefi', 'linux16', 'kernel') and len(w) > 1:
            if initrds: close(initrds); initrds = []
            kernel, options = w[1], w[2:]
        elif word in ('initrd', 'initrdefi', 'initrd16'): initrds = [p for x in w[1:] for p in x.split(',')]
        elif word == 'append': options = w[1:]; initrds = [p for x in w[1:] if x.startswith('initrd=') for p in x[7:].split(',')] or initrds
    if initrds: close(initrds)
known = {l.strip() for n in files if re.match(r'/\.disk/[^/]*uuid[^/]*$', n) for l in text(n).splitlines()}
for title, kernel, initrds, options in entries:
    label = f'Menu « {title} »'
    missing = [p for p in [kernel, *initrds] if p not in files and p not in links]
    for path in missing: fault(f'{label} : {path} absent')
    if missing or posixpath.dirname(kernel) != layers or any(p in links for p in [kernel, *initrds]): continue
    conf = {}
    for path in initrds:
        if path not in seen: seen[path] = archives(read(path))
        conf |= seen[path]
    uuid = conf.get('conf/uuid.conf')
    if uuid and known and uuid not in known and 'ignore_uuid' not in options: fault(f"{label} : l'initrd est celui d'un autre support")
    live = next((o.split('=', 1)[1] for o in reversed(options) if o.startswith('layerfs-path=')), None)
    if live is None:
        live = next((v.split('LAYERFS_PATH=', 1)[1].split()[0].strip('"') for n, v in sorted(conf.items(), reverse=True) if n.startswith('conf/conf.d/') and 'LAYERFS_PATH=' in v), None)
    names = stack(live.rsplit('/', 1)[-1]) if live else sorted(posixpath.basename(n) for n in files if posixpath.dirname(n) == layers and n.endswith('.squashfs'))
    absent = [n for n in names if f'{layers}/{n}' not in files]
    for name in absent: fault(f'{label} : couche {name} absente')
    head = read(kernel, 65536)
    if not absent and head[0x202:0x206] == b'HdrS':
        version = head[0x200 + int.from_bytes(head[0x20e:0x210], 'little'):].split(b' ')[0].split(b'\0')[0].decode('ascii', 'replace')
        print('kernel', label, version, ' '.join((iso + f'{layers}/{n}' + '|0') if folder else f'|{files[f"{layers}/{n}"][0]}' for n in names), sep='\t')
if layers and not entries: fault('Aucune entrée de démarrage reconnue')
PY
    while IFS=$'\t' read -r kind label version places; do
        if [ "$kind" = fault ]; then printf '%s\n' "$label"; continue; fi
        # Une couche par mot : FICHIER|DÉCALAGE ; sans fichier, celui de l'image.
        found=''
        for place in $places; do
            layer=${place%|*}
            if ntl_iso_modules "${layer:-$image}" "${place##*|}" "$version"; then found=1; break; fi
        done
        if [ -z "$found" ]; then printf '%s : modules du noyau %s absents de la session live\n' "$label" "$version"; fi
    done <"$2.found" | LC_ALL=C sort -u
}
