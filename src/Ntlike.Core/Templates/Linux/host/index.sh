# Liste des paquets disponibles, pour la recherche de NTLike.

# ntl_index SORTIE : écrit la liste laissée par ntl_packages_index dans le système ouvert, compressée.
ntl_index() {
    local list=$NTL_SESSION/tmp/index
    if [ -e "$NTL_OUT/index" ]; then mv -- "$NTL_OUT/index" "$list"; else ntl_index_rpm "$NTL_ROOT/var/tmp/ntlike/zypp/raw" >"$list"; fi
    ntl_index_write "$list" "$1"
}

# ntl_index_media SOURCE SORTIE [ARCHITECTURE] : paquets que porte un support d'installation, qui n'a pas de système à ouvrir.
ntl_index_media() {
    local folder=$NTL_SESSION/tmp/index-media list=$NTL_SESSION/tmp/index arch=${3:-amd64} machine file
    case $arch in x86_64 | amd64) arch=amd64 machine=x86_64 ;; aarch64 | arm64) arch=arm64 machine=aarch64 ;; *) machine=$arch ;; esac
    ntl_iso_files "$1" | grep -E "^/dists/.*/binary-$arch/Packages(\.gz|\.xz)?\$|/repodata/[^/]*primary\.xml[^/]*\$" | grep -v /debian-installer/ >"$list.files" || true
    while IFS= read -r file; do
        mkdir -p -- "$folder${file%/*}"
        ntl_iso_extract "$1" "$file" "$folder$file"
    done <"$list.files"
    {
        if [ -d "$folder" ]; then ntl_index_rpm "$folder" "$machine"; fi
        # Un même index y est parfois en clair et compressé.
        while IFS= read -r file; do
            file=$folder$file
            case $file in *.gz) gzip -dc -- "$file" ;; *.xz) xz -dc -- "$file" ;; *) cat -- "$file" ;; esac | ntl_list_debian "$arch"
        done < <(ntl_awk '/^\/dists\// { name = $0; sub(/Packages\..*/, "Packages", name); if (!(name in seen)) print; seen[name] }' "$list.files")
    } >"$list"
    rm -rf -- "${folder:?}" "$list.files"
    ntl_index_write "$list" "$2"
}

ntl_index_write() {
    [ -s "$1" ] || ntl_fail 'Aucun paquet.'
    { printf '#ntlike 1 %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"; LC_ALL=C sort -u -- "$1"; } | gzip -6 >"$2"
    rm -f -- "$1"
    ntl_give "$2"
}

# ntl_index_rpm DOSSIER [ARCHITECTURE] : paquets des dépôts rpm (« repodata ») qu'il contient, à deux niveaux au plus ; le dépôt est nommé par son dossier.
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


for depth in ('', '*/', '*/*/'):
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
