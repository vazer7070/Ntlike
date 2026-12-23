# Dépôt rpm joint au support (ntlike/repo) : paquets ajoutés, avec ce qui leur manque.

# ntl_rpm_pool IMAGE GENRE VALEUR… : télécharge les paquets et leurs dépendances que l'image n'a pas, contrôle leur somme et les place dans
# $NTL_SESSION/media/ntlike/repo. Genres : arch, release et platform du système installé ; repo « NOM GENRE ADRESSE » ; base, ce que
# l'installation pose de toute façon ; package ; file, une entrée (paquet .rpm ou dossier) ; local, une entrée dont seules les dépendances viennent.
ntl_rpm_pool() {
    local iso=$1 work path python target=$NTL_SESSION/media/ntlike/repo number=0
    shift
    work=$(mktemp -d -p "$NTL_SESSION/tmp")
    # Les index des dépôts de l'image suffisent : ses paquets restent où ils sont.
    while IFS= read -r path; do
        number=$((number + 1))
        mkdir -p -- "$work/media/$number"
        ntl_iso_extract "$iso" "${path%/repomd.xml}" "$work/media/$number/repodata"
    done < <(ntl_iso_files "$iso" | grep -E '(^|/)repodata/repomd\.xml$' || true)
    mkdir -p -- "$target" "$NTL_CACHE/rpm" "$work/log"
    # Le module de dnf n'est que dans le Python de la distribution, qu'un autre peut cacher.
    for python in /usr/bin/python3 /usr/bin/python3.[0-9] /usr/bin/python3.[0-9][0-9]; do if "$python" -I -c 'import dnf' 2>/dev/null; then break; fi; done
    "$python" -I - "$work" "$NTL_CACHE/rpm" "$target" "$NTL_SHARE/inputs" "$@" <<'PY' || { rm -rf -- "${work:?}"; ntl_fail "Paquets impossibles à joindre au support."; }
import configparser, os, re, shutil, subprocess, sys, urllib.request
import dnf, dnf.callback, dnf.exceptions
work, cache, target, inputs = sys.argv[1:5]
pairs = list(zip(sys.argv[5::2], sys.argv[6::2]))
def values(kind): return [v for k, v in pairs if k == kind]
def one(kind): return next(iter(values(kind)), None)
def warn(text): print('##ntlike warning ' + text, flush=True)

base = dnf.Base()
conf = base.conf
conf.installroot, conf.cachedir, conf.persistdir, conf.logdir = work + '/root', cache, work + '/persist', work + '/log'
conf.reposdir, conf.pluginpath, conf.varsdir, conf.errorlevel, conf.debuglevel = [], [], [], 0, 0
conf.substitutions['arch'] = conf.substitutions['basearch'] = one('arch')
conf.substitutions['releasever'] = conf.substitutions['stream'] = one('release')
if one('platform'): conf.module_platform_id = one('platform')
# Le poste emploiera ces paquets sans réseau : les dépendances conseillées viennent aussi.
conf.install_weak_deps = one('weak') != 'no'
def add(name, **settings):
    settings.setdefault('sslverify', True)
    name = re.sub(r'[^\w.:-]', '-', name)
    # Un dépôt du preset peut porter le nom de l'un de ceux de la distribution.
    while name in base.repos: name += '-2'
    repo = base.repos.add_new_repo(name, conf, **settings)
    repo.skip_if_unavailable = True
    return repo
media = set()
for number in sorted(os.listdir(work + '/media'), key=int) if os.path.isdir(work + '/media') else []:
    # Une version de l'image l'emporte sur une plus récente : l'installeur pose la sienne.
    media.add(add('image-' + number, baseurl=[f'file://{work}/media/{number}'], priority=1).id)

def read(url):
    if '://' not in url: return open(os.path.join(inputs, url), 'rb').read()
    with urllib.request.urlopen(url, timeout=60) as source: return source.read()
def sections(name, text):
    """Dépôts d'un fichier .repo."""
    parser = configparser.ConfigParser(interpolation=None, strict=False)
    parser.read_string(text.replace('\r', ''))
    for section in parser.sections():
        item = parser[section]
        if item.get('enabled', '1').strip().lower() in ('0', 'false', 'no'): continue
        settings = {k: v.split() if k == 'baseurl' else v.strip() for k, v in item.items() if k in ('baseurl', 'metalink', 'mirrorlist') and v.strip()}
        if settings: add(f'{name}-{section}', **settings)
for text in values('repo'):
    name, kind, url = text.split(' ', 2)
    try:
        if kind == 'file':
            data = read(url)
            if url.endswith('.rpm'):
                # Le paquet « release » d'un éditeur porte ses fichiers .repo.
                place = f'{work}/{len(base.repos)}'
                os.makedirs(place)
                archive = subprocess.run(['rpm2cpio'], input=data, stdout=subprocess.PIPE, check=True).stdout
                subprocess.run(['cpio', '-idm', '--quiet', '--no-absolute-filenames', './etc/yum.repos.d/*'], input=archive, cwd=place, check=True, stderr=subprocess.DEVNULL)
                folder = place + '/etc/yum.repos.d'
                for file in sorted(os.listdir(folder)) if os.path.isdir(folder) else []: sections(name, open(f'{folder}/{file}', encoding='utf-8').read())
            else: sections(name, data.decode('utf-8', 'replace'))
        else: add(name, **{kind: [url if '://' in url else 'file://' + os.path.join(inputs, url)] if kind == 'baseurl' else url})
    except Exception as error: warn(f'Dépôt {name} illisible : {error}')
base.fill_sack(load_system_repo=False)
for repo in base.repos.iter_enabled():
    if repo.metadata is None: warn(f'Dépôt {repo.id} illisible.')
base.read_comps(arch_filter=False)

def rpms(kind):
    for name in values(kind):
        path = os.path.join(inputs, name)
        yield from sorted(os.path.join(r, n) for r, _, ns in os.walk(path) for n in ns if n.endswith('.rpm')) if os.path.isdir(path) else [path]
files, local = list(rpms('file')), list(rpms('local'))
def solve(names, files=()):
    """Paquets que demande une installation neuve ; None si elle est impossible."""
    base.reset(goal=True)
    missing, given = [], base.add_remote_rpms(list(files), strict=False) if files else []
    for package in given: base.package_install(package, strict=False)
    for name in names:
        try:
            if name.startswith('@'): base.install_specs([name], strict=False)
            else: base.install(name if '() = ' in name else re.sub('^([^=]+)=', r'\1-', name), strict=False)
        except dnf.exceptions.Error: missing.append(name)
    try: base.resolve()
    except dnf.exceptions.DepsolveError as error: return None, missing, str(error).splitlines()
    done = {(p.name, p.arch) for p in base.transaction.install_set}
    chosen = {n for n, _ in done}
    left = [p.name for p in given if (p.name, p.arch) not in done] + [n for n in names if n not in basis and n not in chosen and base.sack.query().filter(name=n)]
    return list(base.transaction.install_set), missing, left
basis = values('base')
common, _, _ = solve(basis)
basis = basis if common else []
packages, missing, why = solve(basis + values('package'), files + local)
if packages is None:
    # Une mise à jour plus récente que l'image peut manquer d'une dépendance que l'image retient.
    for repo in base.repos.iter_enabled(): repo.priority = 99
    base.fill_sack(load_system_repo=False)
    packages, missing, why = solve(basis + values('package'), files + local)
if packages is None: sys.exit('\n'.join(why[:12]))
if why: warn('Dépendances introuvables : ' + ', '.join(why[:12]))
missing = [m for m in missing if m not in basis]
if missing: warn('Absents des dépôts, non joints : ' + ', '.join(missing[:12]) + ('…' if len(missing) > 12 else ''))
known = {(p.name, p.arch) for p in common or []}
wanted = [p for p in packages if p.reponame not in media and p.reponame != '@commandline' and (p.name, p.arch) not in known]
class Progress(dnf.callback.DownloadProgress):
    total = done = 0
    def start(self, total_files, total_size, total_drpms=0): self.total, self.sizes = total_size, {}
    def progress(self, payload, done):
        self.sizes[str(payload)] = done
        percent = sum(self.sizes.values()) * 100 // (self.total or 1)
        if percent != self.done: self.done = percent; print('##ntlike progress %d' % percent, flush=True)
    def end(self, payload, status, message): pass
if wanted: base.download_packages(wanted, Progress())
for path in [p.localPkg() for p in wanted] + files: shutil.copyfile(path, os.path.join(target, os.path.basename(path)))
print(f'{len(wanted) + len(files)} paquets joints, {sum(p.reponame in media for p in packages)} déjà dans l\'image')
PY
    if [ -n "$(find "$target" -name '*.rpm' -print -quit)" ]; then
        chmod 0644 -- "$target"/*.rpm
        # dnf 4 des anciennes versions ne lit pas zstd.
        createrepo_c --quiet --no-database --general-compress-type=gz "$target"
    else rm -rf -- "${target:?}"; rmdir --ignore-fail-on-non-empty -- "${target%/*}"; fi
    rm -rf -- "${work:?}"
}
