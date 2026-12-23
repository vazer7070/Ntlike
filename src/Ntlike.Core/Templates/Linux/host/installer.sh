# Support de l'installeur Debian : crochet de fin d'installation, paquets du support.

# ntl_media_extract ISO CHEMIN SORTIE : un fichier ou un dossier de l'image.
ntl_media_extract() {
    mkdir -p -- "$(dirname -- "$3")"
    xorriso -osirrox on:auto_chmod_on -indev "$1" -extract "$2" "$3" 2>/dev/null
    # Un dossier de l'image est en lecture seule.
    chmod -R u+w -- "$3"
}

# ntl_installer_hook ISO CROCHET INITRD… : ajoute à chaque initrd de l'image le programme que l'installeur lance à la fin.
ntl_installer_hook() {
    local iso=$1 hook=$2 path work
    shift 2
    work=$(mktemp -d -p "$NTL_SESSION/tmp")
    # Après la création du compte (06user-setup), avant les commandes de l'utilisateur (07preseed) et l'éjection du support (15cdrom-detect).
    mkdir -p -- "$work/root/usr/lib/finish-install.d"
    printf '%s' "$hook" >"$work/root/usr/lib/finish-install.d/06zntlike"
    chmod 0755 -- "$work/root/usr/lib/finish-install.d/06zntlike"
    for path in "$@"; do
        if [ -f "$NTL_SESSION/media$path" ]; then mv -- "$NTL_SESSION/media$path" "$work/initrd"
        else ntl_media_extract "$iso" "$path" "$work/initrd" || ntl_fail "Fichier absent de l'image : $path"; fi
        ntl_initrd_append "$work/initrd" "$NTL_SESSION/media$path" "$work/root"
        rm -f -- "$work/initrd"
    done
    rm -rf -- "${work:?}"
}

# ntl_installer_pool ISO ARCHITECTURE [source LIGNE]… [package NOM]… [remove MOTIF]…
# Dépôt du support : paquets ajoutés avec leurs dépendances, paquets retirés, index et Release refaits, sans signature (l'installeur ne la
# contrôle pas sur un support). « source » : « http://… suite composants ».
ntl_installer_pool() {
    local iso=$1 arch=$2 work kind value sources=() packages=() patterns=() list
    shift 2
    while [ $# -gt 1 ]; do
        kind=$1 value=$2
        shift 2
        case $kind in source) sources+=("$value") ;; package) packages+=("$value") ;; remove) patterns+=("$value") ;; esac
    done
    work=$(mktemp -d -p "$NTL_SESSION/tmp")
    chmod 0755 -- "$work"
    ntl_iso_files "$iso" >"$work/files"
    if ! grep -q '^/dists/[^/]*/Release$' "$work/files"; then
        ntl_warn "Support sans dépôt : les paquets viendront du réseau pendant l'installation."
        rm -rf -- "${work:?}"
        return 0
    fi
    ntl_media_extract "$iso" /dists "$work/media/dists"
    mkdir -p -- "$work/new" "$work/lists"
    if [ "${#packages[@]}" -gt 0 ]; then
        ntl_installer_download "$iso" "$arch" "$work" "${#sources[@]}" "${sources[@]}" "${packages[@]}" ||
            ntl_warn "Paquets non joints au support : ils seront téléchargés pendant l'installation."
    fi
    list=$NTL_SESSION/media/.remove
    touch -- "$list"
    if [ -z "$(find "$work/new" -name '*.deb' -print -quit)" ] && [ "${#patterns[@]}" -eq 0 ] && ! grep -q '^/pool' "$list"; then
        rm -rf -- "${work:?}"
        return 0
    fi
    ntl_installer_index "$work" "$NTL_SESSION/media" "$arch" "${patterns[@]}"
    rm -rf -- "${work:?}"
}

# ntl_installer_keyring ISO TRAVAIL DOSSIER : clés de la distribution, prises sur le support, sinon sur ce système.
ntl_installer_keyring() {
    local path work=$2/keyring
    mkdir -p -- "$3" "$work"
    path=$(grep -E '^/pool/.*/(ubuntu-keyring|debian-archive-keyring)_[^/]*\.deb$' "$2/files" | head -n 1) || path=''
    if [ -n "$path" ] && ntl_media_extract "$1" "$path" "$work/keyring.deb" && dpkg-deb -x "$work/keyring.deb" "$work/root"; then
        find "$work/root/usr/share/keyrings" "$work/root/etc/apt/trusted.gpg.d" -name '*-keyring*.gpg' ! -name '*removed*' -exec cp -Lf -t "$3" -- {} + 2>/dev/null || true
    fi
    if [ -z "$(ls -A -- "$3")" ]; then cp -L -t "$3" -- /usr/share/keyrings/{ubuntu,debian}-archive-keyring.gpg 2>/dev/null || true; fi
    rm -rf -- "${work:?}"
}

# ntl_installer_base ISO TRAVAIL : système de base livré en squashfs, dont les paquets ne sont pas dans le dépôt du support ; pour apt, ils sont
# déjà installés.
ntl_installer_base() {
    if ! grep -qx /install/filesystem.manifest "$2/files"; then return 0; fi
    ntl_media_extract "$1" /install/filesystem.manifest "$2/manifest" || return 0
    python3 -I - "$2/manifest" "$2/apt/var/lib/apt/lists" "$2/apt/var/lib/dpkg/status" <<'PY'
import os, sys

installed = {}
with open(sys.argv[1], encoding="utf-8") as file:
    for line in file:
        if len(words := line.split()) >= 2:
            installed[words[0].split(":")[0], words[1]] = None
for name in sorted(os.listdir(sys.argv[2])):
    if name.endswith("_Packages"):
        with open(os.path.join(sys.argv[2], name), encoding="utf-8") as file:
            for block in file.read().split("\n\n"):
                fields = dict(line.split(": ", 1) for line in block.split("\n") if ": " in line and line[0] != " ")
                key = fields.get("Package"), fields.get("Version")
                if key in installed and not installed[key]:
                    installed[key] = fields
with open(sys.argv[3], "w", encoding="utf-8") as file:
    for (package, version), fields in installed.items():
        kept = {k: v for k, v in (fields or {}).items() if k in ("Architecture", "Multi-Arch", "Provides", "Essential", "Section", "Priority")}
        kept.setdefault("Architecture", "all")
        file.write("".join(f"{k}: {v}\n" for k, v in {"Package": package, "Status": "install ok installed", "Version": version, "Maintainer": "x", "Description": "x", **kept}.items()) + "\n")
PY
}

# ntl_installer_download ISO ARCHITECTURE DOSSIER NOMBRE SOURCE… PAQUET… : dans DOSSIER/new, les paquets et ce qui manque au support pour les
# installer. Tout se passe dans un apt isolé : celui de ce système n'est pas touché.
ntl_installer_download() {
    local iso=$1 arch=$2 work=$3 count=$4 apt=$3/apt name known=() unknown=() suite uri hash
    shift 4
    local sources=("${@:1:count}") packages=("${@:count+1}")
    mkdir -p -- "$apt"/etc/apt/{apt.conf.d,preferences.d,sources.list.d} "$apt"/var/lib/apt/lists/partial "$apt"/var/cache/apt/archives/partial "$apt/var/lib/dpkg"
    : >"$apt/var/lib/dpkg/status"
    ntl_installer_keyring "$iso" "$work" "$apt/etc/apt/trusted.gpg.d"
    for suite in "$work"/media/dists/*/Release; do
        suite=${suite%/Release}
        if [ -L "$suite" ]; then continue; fi
        printf 'deb [trusted=yes] file:%s %s %s\n' "$work/media" "${suite##*/}" "$(ntl_installer_components "$suite" "$arch")"
        break
    done >"$apt/etc/apt/sources.list"
    printf 'deb %s\n' "${sources[@]}" >>"$apt/etc/apt/sources.list"
    # Une dépendance déjà sur le support n'est pas reprise dans une version plus récente.
    printf 'Package: *\nPin: origin ""\nPin-Priority: 1001\n' >"$apt/etc/apt/preferences"
    cat >"$apt/apt.conf" <<CONF
Dir "$apt";
Dir::State::status "$apt/var/lib/dpkg/status";
Dir::Etc::trusted "$apt/etc/apt/trusted.gpg";
Dir::Etc::trustedparts "$apt/etc/apt/trusted.gpg.d";
Dir::Bin::Methods "/usr/lib/apt/methods";
Dir::Bin::Solvers "/usr/lib/apt/solvers";
Dir::Bin::Planners "/usr/lib/apt/planners";
APT::Architecture "$arch";
APT::Architectures { "$arch"; };
APT::Sandbox::User "root";
Acquire::Languages "none";
Acquire::GzipIndexes "false";
Acquire::Retries "3";
CONF
    APT_CONFIG=$apt/apt.conf apt-get -q update || return 1
    ntl_installer_base "$iso" "$work"
    APT_CONFIG=$apt/apt.conf apt-cache pkgnames >"$work/known"
    APT_CONFIG=$apt/apt.conf apt-cache dumpavail | sed -nE 's/^Provides: *//p' | tr ',' '\n' | sed -E 's/^ *//; s/[ (].*//' | sort -u >>"$work/known"
    for name in "${packages[@]}"; do
        case $name in
            *[*?^]*) known+=("$name") ;;
            *) if grep -qFx -- "${name%%[=/:]*}" "$work/known"; then known+=("$name"); else unknown+=("$name"); fi ;;
        esac
    done
    [ "${#unknown[@]}" -eq 0 ] || ntl_warn "Absents des dépôts de la distribution, pris pendant l'installation : ${unknown[*]}"
    [ "${#known[@]}" -gt 0 ] || return 0
    if ! ntl_installer_resolve "$work" "${known[@]}"; then
        # Un paquet des mises à jour peut exiger la version exacte d'une bibliothèque plus ancienne sur le support : la récente la suit.
        : >"$apt/etc/apt/preferences"
        ntl_installer_resolve "$work" "${known[@]}" || { tail -n 20 -- "$work/SHA512" >&2; return 1; }
    fi
    touch -- "$work/SHA256.sums" "$work/SHA512.sums"
    while read -r uri name _ hash; do
        uri=${uri#\'} uri=${uri%\'}
        case $uri in file:*) continue ;; esac
        # Nom des dépôts officiels : sans époque.
        name=$(sed -E 's/_[0-9]+(%3a|:)/_/' <<<"$name")
        printf 'url = "%s"\noutput = "%s"\n' "$uri" "$NTL_CACHE/packages/${hash#*:}" >>"$work/urls"
        printf '%s  %s\n' "${hash#*:}" "$NTL_CACHE/packages/${hash#*:}" >>"$work/${hash%%:*}.sums"
        printf '%s %s\n' "${hash#*:}" "$name" >>"$work/names"
    done < <(cat -- "$work/SHA512" "$work/SHA256" | awk '/^\047/ && $4 != "" && !($1 in seen) { seen[$1]; print }')
    if [ ! -s "$work/names" ]; then return 0; fi
    mkdir -p -- "$NTL_CACHE/packages"
    if ! ntl_installer_verify "$work"; then
        curl -fsSL --retry 3 --parallel --parallel-max 8 --config "$work/urls" || return 1
        ntl_installer_verify "$work" || { ntl_warn "Empreinte de paquet incorrecte."; return 1; }
    fi
    while read -r hash name; do ln -f -- "$NTL_CACHE/packages/$hash" "$work/new/$name" 2>/dev/null || cp -- "$NTL_CACHE/packages/$hash" "$work/new/$name"; done <"$work/names"
    # Fiches des dépôts : la priorité, la section et les tâches n'y sont pas celles des paquets.
    find "$apt/var/lib/apt/lists" -maxdepth 1 -name '*_Packages' ! -name '*_media_dists_*' -exec cp -t "$work/lists" -- {} +
    printf 'Ajoutés au support : %s paquets.\n' "$(wc -l <"$work/names")"
}

# ntl_installer_resolve DOSSIER PAQUET… : adresses et empreintes. L'archive d'Ubuntu 27.04 ne donne que SHA-512, les anciennes que SHA-256.
ntl_installer_resolve() {
    local work=$1 hash
    shift
    for hash in SHA512 SHA256; do
        APT_CONFIG=$work/apt/apt.conf apt-get -y --print-uris -o "Acquire::ForceHash=$hash" --allow-downgrades install "$@" >"$work/$hash" 2>&1 || return 1
        # Sans l'empreinte demandée, apt en donne une autre.
        sed -i -E "/^'.* $hash:/!d" "$work/$hash"
    done
}

ntl_installer_verify() {
    { [ ! -s "$1/SHA256.sums" ] || sha256sum -c --status "$1/SHA256.sums" 2>/dev/null; } && { [ ! -s "$1/SHA512.sums" ] || sha512sum -c --status "$1/SHA512.sums" 2>/dev/null; }
}

# Composants présents dans une suite du support.
ntl_installer_components() {
    local name names
    read -r -a names < <(sed -n 's/^Components: *//p' "$1/Release")
    for name in "${names[@]}"; do if [ -d "$1/$name/binary-$2" ]; then printf '%s ' "$name"; fi; done
}

# ntl_installer_index TRAVAIL MEDIA ARCHITECTURE [MOTIF]… : range les paquets de TRAVAIL/new dans MEDIA/pool, retire ceux des motifs et ceux que
# MEDIA/.remove enlève, puis refait les index. TRAVAIL/media/dists : index d'origine ; TRAVAIL/lists : fiches des dépôts.
ntl_installer_index() {
    python3 -I - "$@" <<'PY'
import fnmatch, gzip, hashlib, lzma, os, re, subprocess, sys

work, media, arch, patterns = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]


def paragraphs(text):
    for block in re.split(r"\n\s*\n", text):
        if block.strip():
            fields = {}
            for line in block.strip("\n").split("\n"):
                if line[0] not in " \t" and ":" in line:
                    key, value = line.split(":", 1)
                    fields[key.lower()] = value.strip()
            yield fields, block.strip("\n")


def read_index(path):
    with open(path, "rb") as file:
        data = file.read()
    data = gzip.decompress(data) if data[:2] == b"\x1f\x8b" else lzma.decompress(data) if data[:6] == b"\xfd7zXZ\0" else data
    return list(paragraphs(data.decode("utf-8")))


def names(text):
    return [[re.split(r"[\s(:\[]", x.strip(), maxsplit=1)[0] for x in group.split("|") if x.strip()] for group in text.split(",") if group.strip()]


dists = os.path.join(work, "media", "dists")
suite = next(d for d in sorted(os.listdir(dists)) if not os.path.islink(os.path.join(dists, d)) and os.path.isfile(os.path.join(dists, d, "Release")))
root = os.path.join(dists, suite)
index, removed = {}, []
for folder, _, files in os.walk(root):
    for name in ("Packages", "Packages.gz", "Packages.xz"):
        if name in files and os.path.basename(folder).startswith("binary-"):
            index[os.path.relpath(folder, root)] = read_index(os.path.join(folder, name))
            break


def is_main(key):
    """Paquets de cette architecture ; les index des autres citent les mêmes paquets « all »."""
    return "debian-installer" not in key and key.endswith(("binary-" + arch, "binary-all"))


def path_of(fields):
    return "/" + fields["filename"].removeprefix("./")


def drop(key, matches):
    removed.extend(path_of(f) for f, _ in index[key] if matches(f))
    index[key] = [(f, t) for f, t in index[key] if not matches(f)]


# Système que l'installeur copie : ses paquets n'ont pas à être sur le support.
base, status = set(), os.path.join(work, "apt/var/lib/dpkg/status")
if os.path.exists(status):
    for fields, _ in read_index(status):
        base.add(fields["package"])
        base.update(n for group in names(fields.get("provides", "")) for n in group)


def broken():
    """Paquets du support dont une dépendance n'est plus offerte."""
    present, needs = set(base), []
    for key, items in index.items():
        if is_main(key):
            for fields, _ in items:
                present.add(fields["package"])
                present.update(n for group in names(fields.get("provides", "")) for n in group)
                needs.append((fields["package"], names(fields.get("pre-depends", "")) + names(fields.get("depends", ""))))
    return {f"{package} : {' | '.join(group)}" for package, groups in needs for group in groups if not any(n in present for n in group)}


known = broken()
records = {}
for name in os.listdir(os.path.join(work, "lists")):
    for fields, text in read_index(os.path.join(work, "lists", name)):
        for key in ("sha256", "sha512"):
            if key in fields:
                records[fields[key]] = text
component = "main"
for name in sorted(os.listdir(os.path.join(work, "new"))):
    source_path = os.path.join(work, "new", name)
    control = subprocess.run(["dpkg-deb", "-f", source_path], check=True, stdout=subprocess.PIPE).stdout.decode().strip("\n")
    fields = next(paragraphs(control))[0]
    source = fields.get("source", fields["package"]).split()[0]
    path = f"pool/{component}/{source[:4] if source.startswith('lib') else source[0]}/{source}/{name}"
    target = os.path.join(media, path)
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(source_path, "rb") as file:
        content = file.read()
    with open(target, "wb") as file:
        file.write(content)
    text = records.get(hashlib.sha256(content).hexdigest()) or records.get(hashlib.sha512(content).hexdigest())
    if text:
        text = re.sub(r"(?m)^Filename:.*$", "Filename: " + path, text, count=1)
    else:
        text = f"{control}\nFilename: {path}\nSize: {len(content)}\nMD5sum: {hashlib.md5(content).hexdigest()}\nSHA1: {hashlib.sha1(content).hexdigest()}\nSHA256: {hashlib.sha256(content).hexdigest()}"
    for key in [k for k in index if "debian-installer" not in k]:
        drop(key, lambda f: f["package"] == fields["package"] and f["architecture"] in (fields["architecture"], arch, "all"))
    index.setdefault(f"{component}/binary-{arch}", []).append((next(paragraphs(text))[0], text))

with open(os.path.join(media, ".remove"), encoding="utf-8") as file:
    gone = [line for line in file.read().split("\n") if line]
for key in index:
    drop(key, lambda f: any(fnmatch.fnmatchcase(path_of(f), p) or fnmatch.fnmatchcase(path_of(f), p + "/*") for p in gone))
    if "debian-installer" not in key:
        drop(key, lambda f: any(fnmatch.fnmatchcase(f["package"], p) for p in patterns))
missing = sorted(broken() - known)
if missing:
    print("##ntlike warning Dépendances absentes du support : " + ", ".join(missing[:8]) + (" …" if len(missing) > 8 else ""))

made = {}
for key, items in index.items():
    data = "".join(t + "\n\n" for _, t in items).encode()
    folder = os.path.join(media, "dists", suite, key)
    os.makedirs(folder, exist_ok=True)
    made[key + "/Packages"], made[key + "/Packages.gz"] = data, gzip.compress(data, 9, mtime=0)
    for name in ("Packages", "Packages.gz"):
        if name == "Packages.gz" or os.path.exists(os.path.join(root, key, name)):
            with open(os.path.join(folder, name), "wb") as file:
                file.write(made[f"{key}/{name}"])
    if os.path.exists(os.path.join(root, key, "Packages.xz")):
        removed.append(f"/dists/{suite}/{key}/Packages.xz")

algorithms = {"MD5Sum:": "md5", "SHA1:": "sha1", "SHA256:": "sha256", "SHA512:": "sha512"}
result, algorithm = [], None


def add_missing():
    done = {line.split()[2] for line in section}
    result.extend(section + [f" {hashlib.new(algorithm, data).hexdigest()} {len(data):>16} {name}" for name, data in made.items() if name not in done])


section = []
with open(os.path.join(root, "Release"), encoding="utf-8") as file:
    for line in file.read().rstrip("\n").split("\n"):
        if line[:1] == " " and algorithm:
            name = line.split()[2]
            if name in made:
                section.append(f" {hashlib.new(algorithm, made[name]).hexdigest()} {len(made[name]):>16} {name}")
            elif os.path.exists(os.path.join(root, name)) and not name.endswith("Packages.xz"):
                section.append(line)
        else:
            if algorithm:
                add_missing()
            section, algorithm = [], algorithms.get(line.split()[0]) if line and line[0] != " " else None
            # Les index refaits ne sont pas rangés par empreinte.
            if not line.startswith("Acquire-By-Hash:"):
                result.append(line)
if algorithm:
    add_missing()
with open(os.path.join(media, "dists", suite, "Release"), "w", encoding="utf-8") as file:
    file.write("\n".join(result) + "\n")
# Une signature à côté d'un index changé ferait rejeter tout le dépôt.
removed += [f"/dists/{suite}/{n}" for n in ("Release.gpg", "InRelease") if os.path.exists(os.path.join(root, n))]
kept = {path_of(f) for items in index.values() for f, _ in items}
with open(os.path.join(media, ".remove"), "a", encoding="utf-8") as file:
    file.writelines(p + "\n" for p in sorted(set(removed) - kept))
print(f"{suite} : {sum(len(v) for k, v in index.items() if is_main(k))} paquets, {len(set(removed) - kept)} fichiers retirés.")
PY
}
