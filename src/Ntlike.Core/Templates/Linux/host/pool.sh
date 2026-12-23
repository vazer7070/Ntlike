# Dépôt du support (pool/ et dists/) : paquets ajoutés ou retirés, index refaits.
#
# $NTL_SESSION/pool/added   paquets à ajouter ; ceux que les étapes laissent dans $NTL_OUT/pool les rejoignent.
# $NTL_SESSION/pool/key.asc clé publique de ce support : la clé privée ne sert qu'une fois et ne quitte pas la mémoire.
# $NTL_SESSION/pool/home    dossier de la clé privée ; la fin de la session retire ce qu'il en reste.

# ntl_pool_key : à appeler avant d'ouvrir un système, qui reçoit alors la clé en se fermant (ntl_pool_trust).
ntl_pool_key() {
    local pool=$NTL_SESSION/pool home
    mkdir -p -- "$pool/added"
    # Chemin court : gpg-agent y place une prise, dont le nom ne dépasse pas 107 octets.
    home=$(mktemp -d /tmp/ntl.XXXXXX)
    printf '%s' "$home" >"$pool/home"
    mount -t tmpfs -o mode=0700 ntlike "$home"
    gpg --homedir "$home" --batch --quiet --passphrase '' --quick-generate-key 'Support NTLike' ed25519 sign never 2>"$pool/journal" || { cat -- "$pool/journal" >&2; return 1; }
    gpg --homedir "$home" --batch --armor --export >"$pool/key.asc"
    gpgconf --homedir "$home" --kill all
}

# ntl_pool_forget : la clé privée disparaît.
ntl_pool_forget() {
    local file=$NTL_SESSION/pool/home home
    if [ ! -f "$file" ]; then return 0; fi
    home=$(<"$file")
    gpgconf --homedir "$home" --kill all
    umount -l -- "$home"
    rmdir -- "$home"
    rm -f -- "$file"
}

# ntl_upper_folder SYSTÈME DOSSIER : crée un dossier dans la couche des modifications, avec les droits qu'il a plus bas.
ntl_upper_folder() {
    local base=$NTL_SESSION/$1 path='' part layer layers
    IFS=: read -ra layers <"$base/lowers" || true
    IFS=/ read -ra parts <<<"$2"
    for part in "${parts[@]}"; do
        path=$path/$part
        if [ -d "$base/upper$path" ]; then continue; fi
        mkdir -- "$base/upper$path"
        for layer in "${layers[@]}"; do
            if [ -d "$layer$path" ]; then
                chmod --reference="$layer$path" -- "$base/upper$path"
                chown --reference="$layer$path" -- "$base/upper$path"
                touch --reference="$layer$path" -- "$base/upper$path"
                break
            fi
        done
    done
}

# ntl_pool_trust SYSTÈME : le système fermé, pas encore paqueté, accepte la signature du nouveau dépôt.
ntl_pool_trust() {
    local system=$1 base=$NTL_SESSION/$1 list=etc/apt/sources.list.d/cdrom.sources layer layers old=''
    if [ ! -f "$NTL_SESSION/pool/key.asc" ]; then return 0; fi
    IFS=: read -ra layers <"$base/lowers" || true
    for layer in "$base/upper" "${layers[@]}"; do
        if [ -f "$layer/$list" ]; then old=$layer/$list; break; fi
        if [ -c "$layer/$list" ]; then break; fi
    done
    if [ -n "$old" ]; then
        # 26.04 et suivants : la liste porte la clé, et l'installeur la retire du système installé.
        ntl_upper_folder "$system" etc/apt/sources.list.d
        { awk '/^[^ \t]/ { skip = /^Signed-By:/ } !skip && NF' "$old"
            printf 'Signed-By:\n'
            sed 's/^$/./; s/^/ /' "$NTL_SESSION/pool/key.asc"; } >"$NTL_SESSION/pool/sources"
        install -m 0644 -- "$NTL_SESSION/pool/sources" "$base/upper/$list"
    elif [ -d "$base/upper/etc/apt" ] || ls -d "${layers[@]/%//etc/apt}" >/dev/null 2>&1; then
        ntl_upper_folder "$system" etc/apt/trusted.gpg.d
        install -m 0644 -- "$NTL_SESSION/pool/key.asc" "$base/upper/etc/apt/trusted.gpg.d/ntlike-support.asc"
    fi
}

# ntl_pool_build IMAGE [--unsigned] : refait dists/ dans $NTL_SESSION/media, sans les paquets que désigne media/.remove, avec ceux de pool/added et
# ceux déjà placés dans media/pool. --unsigned : sans signature, que l'installeur de Debian ne demande pas à un support local.
ntl_pool_build() {
    local source=$1 pool=$NTL_SESSION/pool media=$NTL_SESSION/media file lists home
    mkdir -p -- "$pool/added" "$media"
    if [ -d "$NTL_OUT/pool" ]; then find "$NTL_OUT/pool" -maxdepth 1 -name '*.*deb' -exec mv -f -t "$pool/added" -- {} +; fi
    rm -rf -- "$pool/dists"
    ntl_iso_extract "$source" /dists "$pool/dists"
    if [ ! -d "$pool/dists" ]; then
        ntl_pool_forget
        if [ -n "$(ls -A "$pool/added")" ]; then ntl_warn "Paquets non joints : ce support n'a pas de dépôt."; fi
        return 0
    fi
    # Fiches de l'archive, qui donnent la priorité et la section décidées par la distribution.
    lists=$(find "$NTL_CACHE/apt" -name '*_Packages' 2>/dev/null || true)
    mapfile -t lists <<<"$lists"
    python3 -I - "$pool" "$media" "${lists[@]}" <<'PY'
import gzip, hashlib, lzma, os, re, shutil, subprocess, sys
pool, media, lists = sys.argv[1], sys.argv[2], [l for l in sys.argv[3:] if l]
def blocks(data):
    if data[:2] == b'\x1f\x8b': data = gzip.decompress(data)
    elif data[:6] == b'\xfd7zXZ\0': data = lzma.decompress(data)
    return [b.strip('\n') for b in re.split(r'\n[ \t]*\n', data.decode('utf-8', 'surrogateescape')) if b.strip()]
def field(block, name):
    m = re.search(rf'^{name}: *(.*)', block, re.M | re.I)
    return m[1].strip() if m else ''
def encode(text): return text.encode('utf-8', 'surrogateescape')
remove = media + '/.remove'
patterns = [l for l in open(remove, encoding='utf-8', errors='surrogateescape').read().split('\n') if l] if os.path.exists(remove) else []
def compiled(p): return re.compile(''.join('.*' if c == '*' else '.' if c == '?' else re.escape(c) for c in p.rstrip('/')) + '(/.*)?', re.S)
kept = [compiled('/' + p[1:].lstrip('/')) for p in patterns if p.startswith('!')]
gone = [compiled('/' + p.lstrip('/')) for p in patterns if not p.startswith('!')]
def is_gone(path): return any(p.fullmatch(path) for p in gone) and not any(p.fullmatch(path) for p in kept)

dists = pool + '/dists'
suites = [s for s in sorted(os.listdir(dists)) if not os.path.islink(f'{dists}/{s}') and os.path.isfile(f'{dists}/{s}/Release') and not is_gone(f'/dists/{s}/Release')]
if not suites: sys.exit()
# Paquets à ajouter : ceux des étapes, et ceux que l'utilisateur a copiés lui-même dans pool/.
added = [(os.path.join(pool, 'added', n), None) for n in sorted(os.listdir(pool + '/added')) if n.endswith(('.deb', '.udeb'))]
for folder, _, names in os.walk(media + '/pool'):
    added += [(os.path.join(folder, n), os.path.relpath(os.path.join(folder, n), media)) for n in sorted(names) if n.endswith(('.deb', '.udeb'))]
known = {}
if added:
    for path in lists:
        for block in blocks(open(path, 'rb').read()):
            for name in ('SHA256', 'SHA512'):
                if value := field(block, name): known[value] = block
fresh = []
for path, place in added:
    control = subprocess.run(['dpkg-deb', '-f', path], check=True, capture_output=True, text=True).stdout.strip('\n')
    source = (field(control, 'Source') or field(control, 'Package')).split()[0]
    place = place or f'pool/main/{source[:4] if source.startswith("lib") else source[0]}/{source}/{os.path.basename(path)}'
    target = os.path.join(media, place)
    if not os.path.exists(target):
        os.makedirs(os.path.dirname(target), exist_ok=True)
        shutil.copyfile(path, target)
    data = open(path, 'rb').read()
    sums = {n: hashlib.new(n.lower(), data).hexdigest() for n in ('SHA256', 'SHA512')}
    if block := known.get(sums['SHA256']) or known.get(sums['SHA512']): block = re.sub(r'(?m)^Filename:.*$', lambda _: 'Filename: ' + place, block)
    else: block = f'{control}\nFilename: {place}\nSize: {len(data)}\nMD5sum: {hashlib.md5(data).hexdigest()}\nSHA1: {hashlib.sha1(data).hexdigest()}\nSHA256: {sums["SHA256"]}'
    fresh.append((block, path.endswith('.udeb')))

total, stale, written = 0, [], set()
before, after = open(pool + '/before', 'w', encoding='utf-8', errors='surrogateescape'), open(pool + '/after', 'w', encoding='utf-8', errors='surrogateescape')
def write(path, data):
    target = media + path
    os.makedirs(os.path.dirname(target), exist_ok=True)
    open(target, 'wb').write(data)
    written.add(path)
for number, suite in enumerate(suites):
    root = f'{dists}/{suite}'
    release = open(root + '/Release', encoding='utf-8').read()
    architectures = field(release, 'Architectures').split()
    folders = sorted(f for f, _, names in os.walk(root) if any(n.split('.')[0] == 'Packages' for n in names))
    for folder in folders:
        here = os.path.relpath(folder, root)
        architecture = here.rsplit('binary-', 1)[-1]
        names = os.listdir(folder)
        name = next(n for n in ('Packages', 'Packages.gz', 'Packages.xz') if n in names)
        old = blocks(open(f'{folder}/{name}', 'rb').read())
        udeb = 'debian-installer' in here
        before.writelines(b + '\n\n' for b in old)
        new = [b for b in old if not is_gone('/' + field(b, 'Filename').removeprefix('./'))]
        if number == 0 and here.split('/')[0] == 'main':
            ours = [b for b, u in fresh if u == udeb and field(b, 'Architecture') in (architecture, 'all')]
            replaced = {(field(b, 'Package'), field(b, 'Architecture')) for b in ours}
            new = [b for b in new if (field(b, 'Package'), field(b, 'Architecture')) not in replaced] + ours
        after.writelines(b + '\n\n' for b in new)
        total += len(new)
        # Un paquet remplacé quitte aussi pool/.
        places = {field(b, 'Filename') for b in new}
        stale += ['/' + field(b, 'Filename').removeprefix('./') for b in old if field(b, 'Filename') not in places]
        text = encode(''.join(b + '\n\n' for b in new))
        for n in names:
            if n == 'Packages': write(f'/dists/{suite}/{here}/{n}', text)
            elif n == 'Packages.gz': write(f'/dists/{suite}/{here}/{n}', gzip.compress(text, 9, mtime=0))
            elif n == 'Packages.xz': write(f'/dists/{suite}/{here}/{n}', lzma.compress(text))
    # Mêmes champs que l'original ; toutes les sommes refaites, celles des fichiers inchangés comprises.
    head = [l for l in re.sub(r'(?m)^(MD5Sum|SHA\d+):.*\n(?: .*\n?)*', '', release if release.endswith('\n') else release + '\n').split('\n') if l and not l.startswith('Acquire-By-Hash')]
    listed = set(re.findall(r'(?m)^ [0-9a-f]{64} +\d+ (\S+)$|^ [0-9a-f]{32} +\d+ (\S+)$', release))
    listed = {a or b for a, b in listed} | {w[len(f'/dists/{suite}/'):] for w in written if w.startswith(f'/dists/{suite}/')}
    kinds = [k for k in ('MD5Sum', 'SHA1', 'SHA256', 'SHA512') if re.search(rf'(?m)^{k}:', release)] or ['SHA256']
    if 'SHA256' not in kinds and 'SHA512' not in kinds: kinds.append('SHA256')
    sums = {k: [] for k in kinds}
    for path in sorted(listed):
        full = f'/dists/{suite}/{path}'
        if '/by-hash/' in full or is_gone(full): continue
        file = media + full if full in written else f'{root}/{path}'
        if not os.path.isfile(file):
            # Un index que l'image n'a pas en clair est tout de même annoncé.
            packed = media + full + '.gz'
            if not (os.path.basename(path) == 'Packages' and os.path.isfile(packed)): continue
            data = gzip.decompress(open(packed, 'rb').read())
        else: data = open(file, 'rb').read()
        for k in kinds: sums[k].append(f' {hashlib.new({"MD5Sum": "md5"}.get(k, k.lower()), data).hexdigest()} {len(data):16} {path}')
    write(f'/dists/{suite}/Release', encode('\n'.join(head + [l for k in kinds for l in [k + ':', *sums[k]]]) + '\n'))
for folder, _, names in os.walk(dists):
    for n in names:
        path = '/dists/' + os.path.relpath(os.path.join(folder, n), dists)
        if path not in written and (n in ('InRelease', 'Release.gpg') or '/by-hash/' in path or re.match(r'Packages\.', n)): stale.append(path)
with open(remove, 'a', encoding='utf-8', errors='surrogateescape') as f: f.writelines(p + '\n' for p in dict.fromkeys(stale) if not os.path.exists(media + p))
open(pool + '/suites', 'w').writelines(s + '\n' for s in suites)
print(f'Dépôt du support : {total} paquets, {len(fresh)} ajoutés')
PY
    if [ "${2:-}" = --unsigned ] || [ ! -f "$pool/suites" ]; then ntl_pool_forget; return 0; fi
    home=$(<"$pool/home")
    while IFS= read -r file; do
        file=$media/dists/$file/Release
        gpg --homedir "$home" --batch --yes --armor --digest-algo SHA512 --detach-sign -o "$file.gpg" "$file"
        if [ -f "$pool/dists/${file#"$media/dists/"}" ] && [ -f "$pool/dists/$(basename -- "$(dirname -- "$file")")/InRelease" ]; then
            gpg --homedir "$home" --batch --yes --digest-algo SHA512 --clearsign -o "$(dirname -- "$file")/InRelease" "$file"
        fi
    done <"$pool/suites"
    ntl_pool_forget
    # Les signatures refaites restent sur le support.
    grep -vxF -f <(cd "$media" && find dists -type f -printf '/%p\n') -- "$media/.remove" >"$pool/remove" || true
    mv -f -- "$pool/remove" "$media/.remove"
}

# ntl_pool_check PAQUET… -- SYSTÈME… : avertit si un paquet que l'installeur pose hors ligne ne peut plus l'être dans un des systèmes. Ce que
# l'image d'origine ne permettait pas non plus n'est signalé que pour les paquets demandés, préfixés par « + ».
ntl_pool_check() {
    local missing
    if [ ! -f "$NTL_SESSION/pool/after" ]; then return 0; fi
    missing=$(python3 -I - "$NTL_SESSION" "$@" <<'PY'
import os, re, sys
session, words = sys.argv[1], sys.argv[2:]
names, systems = words[:words.index('--')], words[words.index('--') + 1:]
def read(path):
    items = {}
    for block in open(path, encoding='utf-8', errors='surrogateescape').read().split('\n\n'):
        fields = dict(re.findall(r'(?m)^(Package|Depends|Pre-Depends|Provides|Status): *(.*)$', block))
        if 'Package' in fields and fields.get('Status', 'ok installed').endswith('ok installed'): items.setdefault(fields['Package'], fields)
    return items
def provided(items): return {re.split(r'[\s(]', p.strip())[0] for f in items.values() for p in f.get('Provides', '').split(',') if p.strip()}
def closure(name, installed, virtual, pool, offers):
    """Ce qui manque pour poser un paquet, sans tenir compte des versions."""
    missing, seen, queue = [], set(), [name]
    while queue:
        item = queue.pop()
        if item in seen or item in installed or item in virtual: continue
        seen.add(item)
        if item not in pool:
            if item not in offers: missing.append(item)
            continue
        for group in f"{pool[item].get('Pre-Depends', '')},{pool[item].get('Depends', '')}".split(','):
            options = [re.split(r'[\s(:]', o.strip())[0] for o in group.split('|') if o.strip()]
            if options and not any(o in installed or o in virtual or o in seen for o in options):
                queue.append(next((o for o in options if o in pool), next((o for o in options if o in offers), options[0])))
    return missing
before, after = read(session + '/pool/before'), read(session + '/pool/after')
found = []
for system in systems:
    status = f'{session}/{system}/status'
    if not os.path.isfile(status): continue
    installed = read(status)
    virtual = provided(installed)
    for name in names:
        asked = name.startswith('+')
        name = re.split('[=/:]', name.lstrip('+'))[0]
        lost = closure(name, installed, virtual, after, provided(after))
        if lost and (asked or not closure(name, installed, virtual, before, provided(before))): found += [p for p in lost if p not in found]
print(', '.join(found[:12]) + ('…' if len(found) > 12 else ''))
PY
    )
    if [ -n "$missing" ]; then ntl_warn "Installation hors ligne : absents du support : $missing"; fi
}
