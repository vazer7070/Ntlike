# Liste des paquets disponibles, pour la recherche de NTLike.

# ntl_index SORTIE : écrit la liste laissée par ntl_packages_index dans le système ouvert, compressée.
ntl_index() {
    local list=$NTL_SESSION/tmp/index
    if [ -e "$NTL_OUT/index" ]; then mv -- "$NTL_OUT/index" "$list"; else ntl_index_rpm "$NTL_ROOT/var/tmp/ntlike/zypp/raw" >"$list"; fi
    ntl_index_write "$list" "$1"
}

# ntl_index_media SOURCE SORTIE [GENRE VALEUR…] : paquets d'une image qui n'a pas de système à ouvrir : ceux de son support, et ceux des dépôts du
# poste, lus d'ici. Genres : arch ; release, version pour les dépôts rpm ; deb « ADRESSE SUITE SECTION… » ; repo « NOM GENRE ADRESSE » ; unread, dépôt
# qui ne se lit pas ainsi. Sans dépôt, ou s'il en manque un, la liste est dite partielle.
ntl_index_media() {
    local source=$1 output=$2 folder=$NTL_SESSION/tmp/index-media list=$NTL_SESSION/tmp/index arch=amd64 release='' machine file partial=partial debs=() repos=() unread=()
    shift 2
    while [ $# -gt 1 ]; do
        case $1 in arch) arch=$2 ;; release) release=$2 ;; deb) debs+=("$2") ;; repo) repos+=("$2") ;; unread) unread+=("$2") ;; esac
        shift 2
    done
    case $arch in x86_64 | amd64) arch=amd64 machine=x86_64 ;; aarch64 | arm64) arch=arm64 machine=aarch64 ;; *) machine=$arch ;; esac
    rm -rf -- "${folder:?}"
    mkdir -p -- "$folder"
    ntl_iso_files "$source" | grep -E "^/dists/.*/binary-$arch/Packages(\.gz|\.xz)?\$|/repodata/[^/]*primary\.xml[^/]*\$" | grep -v /debian-installer/ >"$list.files" || true
    while IFS= read -r file; do
        mkdir -p -- "$folder${file%/*}"
        ntl_iso_extract "$source" "$file" "$folder$file"
    done <"$list.files"
    if [ "$((${#debs[@]} + ${#repos[@]}))" -gt 0 ]; then partial=''; fi
    # Un même index y est parfois en clair et compressé.
    ntl_awk '/^\/dists\// { name = $0; sub(/Packages\..*/, "Packages", name); if (!(name in seen)) print; seen[name] }' "$list.files" >"$list.debian"
    for file in "${debs[@]}"; do ntl_index_deb "$folder" "$arch" "$file" "$list.debian" || unread+=("$file"); done
    if [ "${#repos[@]}" -gt 0 ]; then
        ntl_index_repos "$folder/depots" "$release" "$machine" "${repos[@]}" >"$list.unread"
        while IFS= read -r file; do unread+=("$file"); done <"$list.unread"
    fi
    for file in "${unread[@]}"; do ntl_warn "Dépôt non lu : $file"; partial=partial; done
    {
        ntl_index_rpm "$folder" "$machine"
        while IFS= read -r file; do
            file=$folder$file
            case $file in *.gz) gzip -dc -- "$file" ;; *.xz) xz -dc -- "$file" ;; *) cat -- "$file" ;; esac | ntl_list_debian "$arch"
        done <"$list.debian"
    } >"$list"
    rm -rf -- "${folder:?}" "$list.files" "$list.debian" "$list.unread"
    ntl_index_write "$list" "$output" "$partial"
}

# ntl_index_deb DOSSIER ARCHITECTURE « ADRESSE SUITE SECTION… » LISTE : ajoute à LISTE les index reçus dans DOSSIER. Une suite qui finit par « / » n'a pas
# de section.
ntl_index_deb() {
    local folder=$1 arch=$2 list=$4 address suite sections=() section place extension code=0
    read -r address suite section <<<"$3"
    read -ra sections <<<"$section"
    case $address in input:*) address=file://$NTL_SHARE/inputs/${address#input:} ;; esac
    printf 'Lecture : %s %s\n' "$address" "$suite"
    case $suite in */) sections=(.) ;; esac
    for section in "${sections[@]}"; do
        place=$suite
        case $suite in */) ;; *) place=dists/$suite/$section/binary-$arch/ ;; esac
        for extension in .xz .gz ''; do
            if ntl_fetch "${address%/}/${place}Packages$extension" "$folder/deb/$(printf '%s' "$address" | tr -c '[:alnum:]\n' _)/${place}Packages$extension" '' 2>/dev/null; then
                printf '%s\n' "/deb/$(printf '%s' "$address" | tr -c '[:alnum:]\n' _)/${place}Packages$extension" >>"$list"
                continue 2
            fi
        done
        code=1
    done
    return "$code"
}

# ntl_index_repos DOSSIER VERSION ARCHITECTURE « NOM GENRE ADRESSE »… : index des dépôts rpm, chacun dans son dossier ; rend le nom de ceux qui ne se lisent pas.
ntl_index_repos() {
    python3 -I - "$NTL_SHARE/inputs" "$@" <<'PYTHON'
import configparser, os, re, subprocess, sys, tempfile, urllib.request
import xml.etree.ElementTree as xml

inputs, root, release, machine = sys.argv[1:5]
REPOSITORY, METALINK = '{http://linux.duke.edu/metadata/repo}', '{http://www.metalinker.org/}'


def read(url):
    if '://' not in url:
        url = 'file://' + os.path.join(inputs, url)
    with urllib.request.urlopen(url, timeout=60) as source:
        return source.read()


def expand(text):
    for name, value in (('releasever', release), ('basearch', machine), ('arch', machine), ('stream', release)):
        text = re.sub(r'\$(%s\b|\{%s\})' % (name, name), lambda _: value, text)
    return text


def bases(kind, url):
    if kind == 'baseurl':
        return [u if '://' in u else 'file://' + os.path.join(inputs, u) for u in url.split()]
    data = read(url)
    if kind == 'metalink' and data.lstrip().startswith(b'<'):
        found = [u.text.strip() for u in xml.fromstring(data).iter(METALINK + 'url') if (u.text or '').strip().startswith('http')]
        return [re.sub(r'repodata/repomd\.xml$', '', u) for u in found]
    return [line.strip() for line in data.decode('utf-8', 'replace').splitlines() if line.strip().startswith('http')]


def save(name, addresses):
    error = None
    for address in addresses[:5]:
        try:
            address = address.rstrip('/') + '/'
            index = xml.fromstring(read(address + 'repodata/repomd.xml'))
            href = next(d.find(REPOSITORY + 'location').get('href') for d in index.iter(REPOSITORY + 'data') if d.get('type') == 'primary')
            data = read(address + href)
        except Exception as problem:
            error = problem
            continue
        folder = os.path.join(root, re.sub(r'[^\w.:-]', '-', name))
        while os.path.exists(folder):
            folder += '-2'
        os.makedirs(folder + '/repodata')
        with open(os.path.join(folder, 'repodata', os.path.basename(href)), 'wb') as target:
            target.write(data)
        return
    raise error or ValueError('aucune adresse')


def sections(text):
    parser = configparser.ConfigParser(interpolation=None, strict=False)
    parser.read_string(text.replace('\r', ''))
    for section in parser.sections():
        item = parser[section]
        if item.get('enabled', '1').strip().lower() not in ('0', 'false', 'no'):
            kind = next((k for k in ('baseurl', 'metalink', 'mirrorlist') if item.get(k, '').strip()), None)
            if kind:
                yield section, kind, item[kind].strip()


def files(url):
    data = read(url)
    if not url.endswith('.rpm'):
        return [data.decode('utf-8', 'replace')]
    # Le paquet « release » d'un éditeur porte ses fichiers .repo.
    with tempfile.TemporaryDirectory() as place:
        archive = subprocess.run(['rpm2cpio'], input=data, stdout=subprocess.PIPE, check=True).stdout
        subprocess.run(['cpio', '-idm', '--quiet', '--no-absolute-filenames', './etc/yum.repos.d/*'], input=archive, cwd=place, check=True, stderr=subprocess.DEVNULL)
        folder = place + '/etc/yum.repos.d'
        return [open(os.path.join(folder, f), encoding='utf-8').read() for f in sorted(os.listdir(folder))] if os.path.isdir(folder) else []


for text in sys.argv[5:]:
    name, kind, url = expand(text).split(' ', 2)
    print('Lecture : ' + name, file=sys.stderr, flush=True)
    try:
        found = [(name, kind, url)] if kind != 'file' else [s for t in files(url) for s in sections(expand(t))]
        for section, form, address in found:
            save(section, bases(form, address))
    except Exception as problem:
        print('%s (%s)' % (name, str(problem).splitlines()[0] if str(problem) else type(problem).__name__), flush=True)
PYTHON
}

# ntl_index_write LISTE SORTIE [partial]
ntl_index_write() {
    [ -s "$1" ] || ntl_fail 'Aucun paquet.'
    { printf '#ntlike 1 %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)${3:+ $3}"; LC_ALL=C sort -u -- "$1"; } | gzip -6 >"$2"
    rm -f -- "$1"
    ntl_give "$2"
}

# ntl_index_rpm DOSSIER [ARCHITECTURE] : paquets des dépôts rpm (« repodata ») qu'il contient, à trois niveaux au plus ; le dépôt est nommé par son dossier.
ntl_index_rpm() {
    python3 -I - "$1" "${2:-$(uname -m)}" <<'PYTHON'
import bz2, glob, gzip, lzma, os, re, subprocess, sys
import xml.etree.ElementTree as xml

COMMON, RPM = '{http://linux.duke.edu/metadata/common}', '{http://linux.duke.edu/metadata/rpm}'
root = sys.argv[1]
plain = re.compile(r'[A-Za-z0-9][A-Za-z0-9+._-]*$')
native = sys.argv[2]


def reader(path):
    if path.endswith('.zst'):
        return subprocess.Popen(['zstd', '-dcq', '--', path], stdout=subprocess.PIPE).stdout
    return {'.gz': gzip.open, '.xz': lzma.open, '.bz2': bz2.open}.get(os.path.splitext(path)[1], open)(path, 'rb')


def text(node, name):
    return ' '.join((node.findtext(COMMON + name) or '').split())


for depth in ('', '*/', '*/*/', '*/*/*/'):
    for folder in sorted(glob.glob(os.path.join(glob.escape(root), depth + 'repodata'))):
        files = [f for f in sorted(glob.glob(os.path.join(glob.escape(folder), '*primary.xml*'))) if not f.endswith(('.zck', '.asc', '.key'))]
        if not files:
            continue
        repository = os.path.basename(os.path.dirname(folder))
        with reader(files[-1]) as stream:
            for _, node in xml.iterparse(stream):
                if node.tag != COMMON + 'package':
                    continue
                arch = text(node, 'arch')
                if arch in (native, 'noarch'):
                    version, size = node.find(COMMON + 'version'), node.find(COMMON + 'size')
                    epoch = version.get('epoch', '0')
                    print(text(node, 'name'), ('' if epoch in ('', '0') else epoch + ':') + version.get('ver', '') + '-' + version.get('rel', ''),
                          repository if repository != os.path.basename(root) else '', size.get('installed', '0') if size is not None else '0', text(node, 'summary'), sep='\t')
                    for entry in node.iterfind(COMMON + 'format/' + RPM + 'provides/' + RPM + 'entry'):
                        if plain.match(entry.get('name', '')) and entry.get('name') != text(node, 'name'):
                            print('=' + entry.get('name'))
                node.clear()
PYTHON
}
