# Dépôts de paquets : ajout avec contrôle de la clé, retrait, désactivation, miroirs, suites et sections, dépôts de construction.

# État gardé pendant la construction.
# Hors de /var/lib/ntlike, que les étapes du premier démarrage vident avant la dernière étape.
NTL_REPOSITORIES=/var/lib/ntlike-build/repositories

ntl_repositories_folder() {
    case $NTL_FAMILY in
        debian) echo /etc/apt/sources.list.d ;;
        redhat) echo /etc/yum.repos.d ;;
        suse) echo /etc/zypp/repos.d ;;
        arch) echo /etc/pacman.d ;;
        *) ntl_fail "Gestionnaire de paquets inconnu." ;;
    esac
}

# ntl_replace FICHIER : FICHIER.new prend sa place ; droits et propriétaire restent.
ntl_replace() {
    if [ "$(<"$1")" != "$(<"$1.new")" ]; then cat "$1.new" >"$1"; fi
    rm -f -- "${1:?}.new"
}

# ntl_repository_get ADRESSE FICHIER : par le premier outil présent.
ntl_repository_get() {
    if ntl_has curl; then curl -fsSL --retry 3 --connect-timeout 30 -o "$2" -- "$1"
    elif ntl_has wget; then wget -q -T 30 -t 3 -O "$2" -- "$1"
    elif [ -x /usr/lib/apt/apt-helper ]; then /usr/lib/apt/apt-helper -qq -o APT::Sandbox::User=root download-file "$1" "$2"
    elif ntl_has python3; then python3 -I -c 'import shutil, sys, urllib.request
with urllib.request.urlopen(sys.argv[1], timeout=60) as source, open(sys.argv[2], "wb") as target: shutil.copyfileobj(source, target)' "$1" "$2"
    else ntl_fail "Ni curl ni wget dans l'image pour lire $1"; fi || ntl_fail "Adresse illisible : $1"
}

# Valeurs de {id}, {version} et {codename} : celles de la distribution d'origine pour un dérivé.
ntl_repository_expand() {
    local text=$1 id=$NTL_ID version=$NTL_VERSION codename=$NTL_CODENAME
    case $NTL_FAMILY in
        debian)
            if [ "$id" != debian ] && [ "$id" != ubuntu ]; then
                codename=$(sed -nE 's/^UBUNTU_CODENAME=//p; s/^DEBIAN_CODENAME=//p' /etc/os-release | tr -d '"' | sed -n 1p)
                if grep -q '^UBUNTU_CODENAME=' /etc/os-release; then id=ubuntu; else id=debian; fi
                [ -n "$codename" ] || codename=$NTL_CODENAME
                case $codename in
                    jammy) version=22.04 ;; noble) version=24.04 ;; questing) version=25.10 ;; resolute) version=26.04 ;;
                    bullseye) version=11 ;; bookworm) version=12 ;; trixie) version=13 ;; forky) version=14 ;;
                    *) version=$(sed -nE 's/^DISTRIB_RELEASE=//p' /etc/upstream-release/lsb-release 2>/dev/null | tr -d '"') || version=$NTL_VERSION ;;
                esac
            fi ;;
        redhat) version=${version%%.*}; [ "$id" = fedora ] || id=rhel ;;
        suse) case $id in opensuse*) id=opensuse ;; sle*) id=sles ;; esac ;;
        *) ;;
    esac
    text=${text//'{id}'/"$id"}
    text=${text//'{version}'/"$version"}
    printf '%s' "${text//'{codename}'/"$codename"}"
}

# ---- Clés

# Clés principales d'un fichier OpenPGP binaire, sans gpg, qui manque dans certaines images : « début corps longueur version ».
ntl_key_packets() {
    od -An -v -tu1 -w1 "$1" | ntl_awk '
function byte() { return b[p++] }
{ b[NR - 1] = $1 }
END {
    while (p < NR) {
        start = p; h = byte()
        if (h < 128) exit
        if (h >= 192) {
            tag = h - 192; l = byte()
            if (l >= 192 && l < 224) l = (l - 192) * 256 + byte() + 192
            else if (l == 255) { l = byte(); l = l * 256 + byte(); l = l * 256 + byte(); l = l * 256 + byte() }
            else if (l >= 224) exit
        } else {
            tag = int((h - 128) / 4); t = h % 4
            if (t == 3) exit
            l = byte(); if (t > 0) l = l * 256 + byte(); if (t > 1) { l = l * 256 + byte(); l = l * 256 + byte() }
        }
        if (tag == 6) print start + 0, p, l, b[p]
        p += l
    }
}'
}

# Empreintes des clés principales d'un fichier.
ntl_key_fingerprints() {
    local work offset length version
    work=$(mktemp -d)
    ntl_key_binary "$1" >"$work/key"
    ntl_key_packets "$work/key" >"$work/list"
    while read -r _ offset length version; do
        case $version in
            4) { ntl_bytes 153 $((length / 256)) $((length % 256)); ntl_slice "$work/key" "$offset" "$length"; } | sha1sum ;;
            6) { ntl_bytes 155 0 0 $((length / 256)) $((length % 256)); ntl_slice "$work/key" "$offset" "$length"; } | sha256sum ;;
        esac | cut -d ' ' -f 1 | tr '[:lower:]' '[:upper:]'
    done <"$work/list"
    rm -rf -- "${work:?}"
}

# ntl_slice FICHIER DÉBUT LONGUEUR : « tail » finit d'écrire, sinon le tube fermé trop tôt arrêterait l'étape.
ntl_slice() { tail -c +$(($2 + 1)) "$1" | { head -c "$3"; cat >/dev/null; }; }

ntl_bytes() { local value; for value in "$@"; do printf '%b' "\\0$(printf '%o' "$value")"; done; }

ntl_key_armored() { grep -aq -- '-----BEGIN PGP PUBLIC KEY BLOCK-----' "$1"; }

ntl_key_binary() {
    local block count
    if ! ntl_key_armored "$1"; then cat "$1"; return 0; fi
    count=$(grep -ac -- '-----BEGIN PGP PUBLIC KEY BLOCK-----' "$1")
    # Plusieurs clés peuvent se suivre, chacune avec son en-tête.
    for ((block = 1; block <= count; block++)); do
        tr -d '\r' <"$1" | ntl_awk -v wanted="$block" '
/^-----BEGIN PGP PUBLIC KEY BLOCK/ { inside = ++n == wanted; head = 1; next }
/^-----END PGP/ { inside = 0; next }
!inside { next }
head { if ($0 ~ /^[ \t]*$/) head = 0; else if ($0 !~ /^[A-Za-z]+: /) { head = 0; print }; next }
/^=/ { next }
{ print }' | base64 -d
    done
}

# ntl_key_armor FICHIER : clé binaire en texte, seule forme que rpm sait importer.
ntl_key_armor() {
    printf -- '-----BEGIN PGP PUBLIC KEY BLOCK-----\n\n'
    base64 -w 64 "$1"
    printf '='
    # Somme CRC-24 de la RFC 9580 ; awk n'a pas de « ou exclusif ».
    # shellcheck disable=SC2046
    ntl_bytes $(od -An -v -tu1 -w1 "$1" | ntl_awk '
function differ(a, b,    r, bit) { for (bit = 1; a > 0 || b > 0; bit *= 2) { if (a % 2 != b % 2) r += bit; a = int(a / 2); b = int(b / 2) } return r + 0 }
BEGIN { crc = 11994318; for (i = 0; i < 256; i++) { c = i * 65536; for (k = 0; k < 8; k++) { c *= 2; if (c >= 16777216) c = differ(c, 25578747) } table[i] = c } }
{ crc = differ((crc % 65536) * 256, table[differ(int(crc / 65536), $1 + 0)]) }
END { print int(crc / 65536), int(crc / 256) % 256, crc % 256 }') | base64
    printf -- '-----END PGP PUBLIC KEY BLOCK-----\n'
}

# ntl_key_only FICHIER EMPREINTE… : retire du fichier les autres clés que celles-ci.
ntl_key_only() {
    local file=$1 work start index=0 begins=() prints=()
    shift
    work=$(mktemp -d)
    ntl_key_binary "$file" >"$work/key"
    mapfile -t begins < <(ntl_key_packets "$work/key" | cut -d ' ' -f 1)
    mapfile -t prints < <(ntl_key_fingerprints "$work/key")
    begins+=("$(wc -c <"$work/key")")
    : >"$work/kept"
    for start in "${begins[@]:0:${#prints[@]}}"; do
        if ntl_named "${prints[index]}" "$@"; then ntl_slice "$work/key" "$start" $((begins[index + 1] - start)) >>"$work/kept"; fi
        index=$((index + 1))
    done
    if ntl_key_armored "$file"; then ntl_key_armor "$work/kept" >"$file"; else cat "$work/kept" >"$file"; fi
    rm -rf -- "${work:?}"
}

# ntl_key_check NOM FICHIER EMPREINTE[,EMPREINTE…] : refuse une autre clé que celle attendue et retire celles qui l'accompagnent ; sans
# empreinte, montre celle qui est acceptée.
ntl_key_check() {
    local found expected=() known=() print
    mapfile -t expected < <(printf '%s' "$3" | tr -d ' :' | tr '[:lower:],;' '[:upper:]\n\n' | grep .)
    found=$(ntl_key_fingerprints "$2")
    [ -n "$found" ] || ntl_fail "$1 : ce fichier n'est pas une clé publique."
    if [ "${#expected[@]}" -eq 0 ]; then
        ntl_warn "$1 : clé acceptée sans empreinte attendue : $(printf '%s' "$found" | tr '\n' ' ')"
        return 0
    fi
    while IFS= read -r print; do if ntl_named "$print" "${expected[@]}"; then known+=("$print"); fi; done <<<"$found"
    [ "${#known[@]}" -gt 0 ] || ntl_fail "$1 : la clé reçue n'est pas celle attendue ($(printf '%s' "$found" | tr '\n' ' '))."
    [ "$(sort -u <<<"$found" | wc -l)" -eq "$(ntl_lines "${known[@]}" | sort -u | wc -l)" ] || ntl_key_only "$2" "${known[@]}"
}

# ---- Ajout

# ntl_repository_add GENRE VALEUR… : name, url, suite, component…, architecture…, key ADRESSE, keyfile ENTRÉE, fingerprint, signature
# automatic|required|packages|none, priority, enabled no, build yes, emptyfile CHEMIN, debconf RÉPONSE.
ntl_repository_add() {
    local work name url key keyfile fingerprint signature priority enabled build suite path answer owner
    work=$(mktemp -d)
    ntl_pairs "$@" >"$work/request"
    name=$(ntl_values name "$work/request") url=$(ntl_repository_expand "$(ntl_values url "$work/request")")
    [ -n "$name" ] || ntl_fail "Dépôt sans nom : $url"
    suite=$(ntl_repository_expand "$(ntl_values suite "$work/request")")
    key=$(ntl_repository_expand "$(ntl_values key "$work/request")") keyfile=$(ntl_values keyfile "$work/request")
    fingerprint=$(ntl_values fingerprint "$work/request") signature=$(ntl_values signature "$work/request")
    priority=$(ntl_values priority "$work/request") enabled=$(ntl_values enabled "$work/request")
    # Chemin réel : sur le poste, « inputs » est un lien que chaque étape refait.
    case $url in input:*) url=$(readlink -f -- "$NTL_DIR/inputs/${url#input:}") ;; esac

    path=$(ntl_values emptyfile "$work/request")
    if [ -n "$path" ]; then mkdir -p "$(dirname "$path")"; : >"$path"; fi
    answer=$(ntl_values debconf "$work/request")
    if [ -n "$answer" ] && ntl_has debconf-set-selections; then printf '%s\n' "$answer" | debconf-set-selections; fi

    owner=''
    case $url in
        ppa:*)
            owner=${url#ppa:}
            case $owner in */*) ;; *) owner=$owner/ppa ;; esac
            url=https://ppa.launchpadcontent.net/$owner/ubuntu
            if [ -z "$key$keyfile" ]; then ntl_ppa_key "$owner" "$fingerprint" "$work"; fi ;;
    esac
    if [ -n "$keyfile" ]; then cp -- "$NTL_DIR/inputs/$keyfile" "$work/key"
    elif [ -n "$key" ]; then ntl_repository_get "$key" "$work/key"; fi
    if [ -s "$work/key" ] && [ ! -e "$work/trusted" ]; then ntl_key_check "$name" "$work/key" "$fingerprint"; fi

    build=$(ntl_values build "$work/request")
    if [ "$build" = yes ]; then
        mkdir -p "$NTL_REPOSITORIES"
        printf '%s\n' "$name" >>"$NTL_REPOSITORIES/build"
        if [ ! -e "$NTL_REPOSITORIES/keys" ]; then ntl_keyring >"$NTL_REPOSITORIES/keys"; fi
    fi
    case $NTL_FAMILY in
        debian) ntl_repository_debian ;;
        redhat | suse) ntl_repository_rpm ;;
        arch) ntl_repository_arch ;;
        *) ntl_fail "Gestionnaire de paquets inconnu." ;;
    esac
    rm -rf -- "${work:?}"
}

# Launchpad donne l'empreinte et la clé d'un PPA ; le serveur de clés d'Ubuntu, celle d'une empreinte connue.
ntl_ppa_key() {
    local owner=$1 fingerprint=$2 work=$3 base
    base="https://api.launchpad.net/1.0/~${owner%%/*}/+archive/ubuntu/${owner#*/}"
    if [ -z "$fingerprint" ]; then
        (ntl_repository_get "$base" "$work/ppa") 2>/dev/null || ntl_fail "ppa:$owner : Launchpad ne répond pas ; indiquer la clé ou son empreinte."
        fingerprint=$(sed -nE 's/.*"signing_key_fingerprint": *"([0-9A-Fa-f]+)".*/\1/p' "$work/ppa")
        [ -n "$fingerprint" ] || ntl_fail "ppa:$owner : Launchpad n'a pas de clé pour ce PPA."
    fi
    fingerprint=$(printf '%s' "${fingerprint%%[,;]*}" | tr -d ' :')
    if ! (ntl_repository_get "https://keyserver.ubuntu.com/pks/lookup?op=get&options=mr&search=0x$fingerprint" "$work/key") 2>/dev/null; then
        ntl_repository_get "$base?ws.op=getSigningKeyData" "$work/data"
        printf '%b' "$(sed -E 's/^"//; s/"$//' "$work/data")" >"$work/key"
    fi
    ntl_key_check "ppa:$owner" "$work/key" "$fingerprint"
    : >"$work/trusted"
}

# Les variables des trois fonctions suivantes sont celles de ntl_repository_add.
# shellcheck disable=SC2154
ntl_repository_debian() {
    local signed='' extension=gpg components architectures origin
    if [ -s "$work/key" ]; then
        if ntl_key_armored "$work/key"; then extension=asc; fi
        signed=/etc/apt/keyrings/$name.$extension
        rm -f -- "/etc/apt/keyrings/${name:?}.asc" "/etc/apt/keyrings/${name:?}.gpg"
        ntl_store "$signed" <"$work/key"
    fi
    case $url in
        *.deb)
            case $url in http*) ntl_repository_get "$url" "$work/depot.deb"; url=$work/depot.deb ;; esac
            chmod 0755 "$work"
            ntl_repository_package "$url"
            return 0 ;;
    esac
    components=$(ntl_values component "$work/request" | tr '\n' ' ')
    architectures=$(ntl_values architecture "$work/request" | tr '\n' ' ')
    [ -n "$suite" ] || suite=$(ntl_repository_expand '{codename}')
    # Une suite qui finit par « / » est un chemin et n'a pas de section.
    case $suite in */) components='' ;; *) [ -n "$components" ] || components=main ;; esac
    rm -f -- "/etc/apt/sources.list.d/${name:?}.list"
    {
        [ "$enabled" != no ] || echo 'Enabled: no'
        printf 'Types: deb\nURIs: %s\nSuites: %s\n' "$(ntl_repository_address "$url")" "$suite"
        [ -z "$components" ] || printf 'Components: %s\n' "${components% }"
        [ -z "$architectures" ] || printf 'Architectures: %s\n' "${architectures% }"
        if [ "$signature" = none ] || { [ -z "$signed" ] && [ "$signature" = automatic ]; }; then echo 'Trusted: yes'
        elif [ -n "$signed" ]; then printf 'Signed-By: %s\n' "$signed"; fi
    } | ntl_store "/etc/apt/sources.list.d/$name.sources"
    if [ -n "$priority" ]; then
        origin=${url#*://}
        case $url in file:* | /*) origin='origin ""' ;; *) origin="origin \"${origin%%[/:]*}\"" ;; esac
        [ -z "$owner" ] || origin="release o=LP-PPA-${owner%%/*}-${owner#*/}"
        [ "${owner#*/}" != ppa ] || origin="release o=LP-PPA-${owner%%/*}"
        printf 'Package: *\nPin: %s\nPin-Priority: %s\n' "$origin" "$priority" | ntl_store "/etc/apt/preferences.d/$name"
    fi
}

# Un dossier de l'ordinateur devient une adresse « file: ».
ntl_repository_address() { case $1 in /*) printf 'file:%s' "$1" ;; *) printf '%s' "$1" ;; esac; }

# Clé reçue rangée dans l'image et donnée à rpm, qui refuse parfois les plus anciennes.
# shellcheck disable=SC2154
ntl_rpm_key() {
    gpgkey=/etc/pki/rpm-gpg/RPM-GPG-KEY-$name
    ntl_store "$gpgkey" <"$work/key"
    [ "$signature" = none ] || rpm --import "$gpgkey" || ntl_fail "$name : ce système refuse la clé de ce dépôt."
    gpgkey=file://$gpgkey
}

# shellcheck disable=SC2154
ntl_repository_rpm() {
    local file check=1 metadata=0 gpgkey='' kind=baseurl
    file=$(ntl_repositories_folder)/$name.repo
    if [ -s "$work/key" ]; then ntl_rpm_key; fi
    case $signature in
        required) metadata=1 ;;
        none) check=0 ;;
        automatic) [ -n "$gpgkey" ] || check=0 ;;
    esac
    case $url in
        *.rpm)
            case $url in http*) ntl_repository_get "$url" "$work/depot.rpm"; url=$work/depot.rpm ;; esac
            ntl_repository_package "$url"
            return 0 ;;
        *.repo)
            case $url in http*) ntl_repository_get "$url" "$work/depot.repo"; url=$work/depot.repo ;; esac
            if [ -z "$gpgkey" ] && [ -n "$fingerprint" ]; then
                key=$(sed -nE '/^gpgkey *=/ { s/^gpgkey *= *([^ ,]+).*/\1/p; q }' "$url" | tr -d '\r')
                case $key in http*) ;; *) ntl_fail "$name : clé absente du fichier .repo, empreinte non contrôlée." ;; esac
                ntl_repository_get "$key" "$work/key"
                ntl_key_check "$name" "$work/key" "$fingerprint"
                ntl_rpm_key
            fi
            # Seul ce qui est demandé change dans le fichier de l'éditeur.
            tr -d '\r' <"$url" | ntl_awk -v enabled="$enabled" -v signature="$signature" -v key="$gpgkey" -v priority="$priority" '
function add() {
    if (enabled == "no") print "enabled=0"
    if (signature == "none") print "gpgcheck=0\nrepo_gpgcheck=0"
    if (signature == "packages") print "gpgcheck=1\nrepo_gpgcheck=0"
    if (signature == "required") print "gpgcheck=1\nrepo_gpgcheck=1"
    if (key != "") print "gpgkey=" key
    if (priority != "") print "priority=" priority
}
/^\[/ { print; add(); next }
enabled == "no" && /^enabled *=/ { next }
signature != "automatic" && /^(repo_)?gpgcheck *=/ { next }
key != "" && /^gpgkey *=/ { skip = 1; next }
skip && /^[ \t]/ { next }
{ skip = 0 }
priority != "" && /^priority *=/ { next }
{ print }' | ntl_store "$file" ;;
        *)
            case $url in *metalink*) kind=metalink ;; *mirrorlist*) kind=mirrorlist ;; esac
            {
                printf '[%s]\nname=%s\n%s=%s\nenabled=%s\ngpgcheck=%s\nrepo_gpgcheck=%s\n' "$name" "$name" "$kind" "$(ntl_repository_address "$url")" \
                    "$([ "$enabled" = no ] && echo 0 || echo 1)" "$check" "$metadata"
                [ -z "$gpgkey" ] || printf 'gpgkey=%s\n' "$gpgkey"
                [ -z "$priority" ] || printf 'priority=%s\n' "$priority"
                [ "$NTL_FAMILY" != suse ] || printf 'autorefresh=1\ntype=rpm-md\n'
            } | ntl_store "$file" ;;
    esac
    [ "$build" != yes ] || ntl_repository_keys "$file"
}

# ntl_repository_package FICHIER : installe un paquet qui déclare des dépôts, et leur donne l'état et la priorité demandés. Pour un dépôt de
# construction, le paquet et ces dépôts sont notés : ntl_repositories_finish les retire.
# shellcheck disable=SC2154
ntl_repository_package() {
    local package file here='' files=()
    if [ "$NTL_FAMILY" = debian ]; then package=$(dpkg-deb -f "$1" Package); else package=$(rpm -qp --nosignature --qf '%{NAME}\n' "$1"); fi
    if ntl_installed "$package"; then here=1; fi
    ntl_repository_files >"$work/before"
    case $NTL_FAMILY in
        debian) apt-get -y -q install "$1" ;;
        suse) ntl_zypper install --allow-unsigned-rpm "$1" ;;
        *) if [ -n "$gpgkey" ]; then ntl_dnf install "$1"; else ntl_dnf install --nogpgcheck "$1"; fi ;;
    esac
    if [ "$NTL_FAMILY" = debian ]; then dpkg -L "$package"; else rpm -ql "$package"; fi >"$work/owned"
    while IFS= read -r file; do
        if [ -e "$file" ] && { ! grep -qxF -- "$file" "$work/before" || grep -qxF -- "$file" "$work/owned"; }; then files+=("$file"); fi
    done < <(ntl_repository_files)
    [ "${#files[@]}" -gt 0 ] || return 0
    if [ "$build" = yes ]; then
        [ "$NTL_FAMILY" = debian ] || ntl_repository_keys "${files[@]}"
        if [ -z "$here" ]; then
            printf '%s\n' "$package" >>"$NTL_REPOSITORIES/packages"
            ntl_lines "${files[@]}" >>"$NTL_REPOSITORIES/created"
        fi
    fi
    if [ -n "$priority" ] && [ "$NTL_FAMILY" = debian ]; then ntl_sources_hosts "${files[@]}" | ntl_sources_priority; fi
    for file in "${files[@]}"; do
        case $NTL_FAMILY:$enabled in debian:no) ntl_sources_edit "$file" disable 1 ;; *:no) ntl_repo_option "$file" enabled 0 ;; esac
        case $NTL_FAMILY:$file in debian:* | *.service) ;; *) [ -z "$priority" ] || ntl_repo_option "$file" priority "$priority" ;; esac
    done
}

# ntl_repo_option FICHIER CLÉ VALEUR : même valeur pour tous les dépôts d'un fichier .repo ; ceux de /usr sont réglés à part.
ntl_repo_option() {
    local id
    case $1 in
        /usr/*) while IFS= read -r id; do ntl_dnf_override "$id" "$2" "$3"; done < <(sed -nE 's/^\[([^]]+)\].*/\1/p' "$1") ;;
        *)
            ntl_awk -v key="$2" -v value="$3" '$0 ~ "^" key "[ \t]*=" { next } { print } /^\[/ { print key "=" value }' "$1" >"$1.new"
            ntl_replace "$1" ;;
    esac
}

# Serveurs des dépôts de ces fichiers, une ligne pour chacun, vide pour un dossier.
ntl_sources_hosts() {
    ntl_awk '/^[ \t]*#/ { next } { for (i = 1; i <= NF; i++) if ($i ~ /^[a-z+]+:\//) { host = $i; if (!sub(/^[a-z+]+:\/\//, "", host)) host = ""; sub(/[\/:].*/, "", host); if (!(host in seen)) print host; seen[host] = 1 } }' "$@"
}

# Priorité des dépôts des serveurs lus sur l'entrée.
# shellcheck disable=SC2154
ntl_sources_priority() {
    local host
    while IFS= read -r host; do printf 'Package: *\nPin: origin "%s"\nPin-Priority: %s\n\n' "$host" "$priority"; done | ntl_store "/etc/apt/preferences.d/$name"
}

# ---- Clés des dépôts de construction : celles qu'ils ont ajoutées à rpm ou à pacman partent avec eux.

# Clés que rpm ou pacman connaît déjà.
ntl_keyring() {
    case $NTL_FAMILY in
        redhat | suse) rpm -qa --qf '%{NAME}-%{VERSION}-%{RELEASE}\n' 'gpg-pubkey*' ;;
        arch) if ntl_has gpg && [ -e /etc/pacman.d/gnupg ]; then gpg --homedir /etc/pacman.d/gnupg --no-permission-warning --batch --with-colons --list-keys 2>/dev/null | ntl_awk -F : '$1 == "pub" { main = 1 } $1 == "fpr" && main { print $10; main = 0 }' || true; fi ;;
    esac
}

# Adresses des clés que désignent des fichiers .repo, une par ligne.
ntl_repo_keys() {
    local base version=$NTL_VERSION
    base=$(uname -m)
    # dnf ne connaît que la version majeure ; zypper garde la mineure.
    [ "$NTL_FAMILY" != redhat ] || version=${version%%.*}
    ntl_awk -v version="$version" -v base="$base" '
/^[^ \t#]/ { inside = /^gpgkey[ \t]*=/; sub(/^gpgkey[ \t]*=/, "") }
inside && !/^[ \t]*#/ {
    n = split($0, words, /[ \t\r,]+/); major = version; sub(/[.].*/, "", major)
    for (i = 1; i <= n; i++) if (words[i] ~ /:\//) { gsub(/[$][{]?releasever_major[}]?/, major, words[i]); gsub(/[$][{]?releasever[}]?/, version, words[i]); gsub(/[$][{]?basearch[}]?/, base, words[i]); if (!seen[words[i]]++) print words[i] }
}' "$@"
}

# ntl_repository_keys FICHIER… : note l'empreinte des clés de ces dépôts ; le gestionnaire ne les prend qu'au premier paquet.
# shellcheck disable=SC2154
ntl_repository_keys() {
    local address file
    while IFS= read -r address; do
        file=${address#file://}
        case $address in http*) file=$work/used; (ntl_repository_get "$address" "$file") >/dev/null 2>&1 || continue ;; esac
        if [ -e "$file" ]; then ntl_key_fingerprints "$file"; fi
    done < <(ntl_repo_keys "$@") >>"$NTL_REPOSITORIES/prints"
}

# Retire les clés notées, sauf celles d'avant la construction et celles des dépôts qui restent.
ntl_repository_keys_forget() {
    local print known address files=() file
    [ -s "$NTL_REPOSITORIES/prints" ] || return 0
    if [ "$NTL_FAMILY" != arch ]; then
        while IFS= read -r file; do [ ! -e "$file" ] || files+=("$file"); done < <(ntl_repository_files)
        if [ "${#files[@]}" -gt 0 ]; then
            while IFS= read -r address; do file=${address#file://}; if [ -e "$file" ]; then ntl_key_fingerprints "$file"; fi; done < <(ntl_repo_keys "${files[@]}") >"$NTL_REPOSITORIES/used"
        fi
    fi
    : >>"$NTL_REPOSITORIES/used"
    while IFS= read -r print; do
        if grep -qxF -- "$print" "$NTL_REPOSITORIES/used"; then continue; fi
        while IFS= read -r known; do
            case $NTL_FAMILY:${known^^} in
                arch:"$print") pacman-key --delete "$print" >/dev/null 2>&1 || ntl_warn "Clé non retirée : $print" ;;
                # rpm 6 écrit l'empreinte entière, les précédents ses huit derniers chiffres.
                *:GPG-PUBKEY-"$print"-* | *:GPG-PUBKEY-"${print: -8}"-*) rpm -e "$known" || ntl_warn "Clé non retirée : $print" ;;
            esac
        done < <(ntl_keyring | grep -vxF -f "$NTL_REPOSITORIES/keys" || true)
    done < <(sort -u "$NTL_REPOSITORIES/prints")
    if [ "$NTL_FAMILY" = arch ]; then gpgconf --homedir /etc/pacman.d/gnupg --kill all 2>/dev/null || true; fi
}

# Le nom du dépôt est celui de sa base ; avec une priorité, il passe avant ceux de la distribution.
# shellcheck disable=SC2154
ntl_repository_arch() {
    local level='' text print code
    if [ -s "$work/key" ]; then
        # La clé propre au poste, qui signe les autres, manque dans certaines images.
        code=0
        if [ -e /etc/pacman.d/gnupg/pubring.gpg ] || [ -e /etc/pacman.d/gnupg/pubring.kbx ]; then pacman-key --init || code=$?
        else pacman-key --init && pacman-key --populate || code=$?; fi
        [ "$build" != yes ] || ntl_key_fingerprints "$work/key" >>"$NTL_REPOSITORIES/prints"
        [ "$code" != 0 ] || pacman-key --add "$work/key" || code=$?
        while [ "$code" = 0 ] && IFS= read -r print; do pacman-key --lsign-key "$print" || code=$?; done < <(ntl_key_fingerprints "$work/key")
        gpgconf --homedir /etc/pacman.d/gnupg --kill all || true
        [ "$code" = 0 ] || ntl_fail "$name : pacman-key a refusé la clé."
    fi
    case $signature in
        required) level=Required ;;
        packages) level='PackageRequired DatabaseOptional' ;;
        none) level=Never ;;
        automatic) [ -s "$work/key" ] || level='Optional TrustAll' ;;
    esac
    ntl_sections_change /etc/pacman.conf remove section "$name"
    text=$(printf '[%s]\n' "$name"; [ -z "$level" ] || printf 'SigLevel = %s\n' "$level"; printf 'Server = %s\n' "$(case $url in /*) printf 'file://%s' "$url" ;; *) printf '%s' "$url" ;; esac)")
    [ "$enabled" != no ] || text=$(printf '%s\n' "$text" | sed 's/^/#/')
    if [ -n "$priority" ]; then
        NTL_TEXT=$text ntl_awk '/^#?\[/ && $0 !~ /^#?\[options\]/ && !done++ { print ENVIRON["NTL_TEXT"] "\n" } { print } END { if (!done) print "\n" ENVIRON["NTL_TEXT"] }' /etc/pacman.conf >/etc/pacman.conf.new
    else
        { cat /etc/pacman.conf; printf '\n%s\n' "$text"; } >/etc/pacman.conf.new
    fi
    ntl_replace /etc/pacman.conf
}

# ---- Retrait et désactivation

# Reconnaît un dépôt par son nom entier ou par une partie de son adresse ; fonctions awk communes.
# Un mot seul (« fedora ») est un nom, pas une partie d'adresse : il désignerait tous les miroirs de la distribution.
# shellcheck disable=SC2016
NTL_REPOSITORY_AWK='
function expression(glob, whole,    r, i, c) {
    for (i = 1; i <= length(glob); i++) {
        c = substr(glob, i, 1)
        r = r (c == "*" ? ".*" : c == "?" ? "." : c ~ /[A-Za-z0-9_ \/:~-]/ ? c : c == "^" ? "\\^" : c == "\\" ? "\\\\" : "[" c "]")
    }
    return whole ? "^" r "$" : r
}
# « openSUSE:repo-oss » répond aussi à « repo-oss ».
function named(text,    i, short) {
    short = text; sub(/^.*:/, "", short)
    for (i = 1; i <= count; i++) if (text ~ expression(patterns[i], 1) || short ~ expression(patterns[i], 1)) return 1
    return 0
}
function addressed(text,    i) { for (i = 1; i <= count; i++) if (length(patterns[i]) > 3 && patterns[i] ~ /[.\/:*]/ && text ~ expression(patterns[i], 0)) return 1; return 0 }
BEGIN { count = split(ENVIRON["NTL_PATTERNS"], patterns, "\n") }'

# ntl_sections_change FICHIER remove|disable|enable all|section|address MOTIF… : sections d'un fichier .repo ou de pacman.conf.
ntl_sections_change() {
    local file=$1 mode=$2 scope=$3
    shift 3
    [ -e "$file" ] || return 0
    NTL_PATTERNS=$(ntl_lines "$@") ntl_awk -v mode="$mode" -v scope="$scope" -v pacman="$([ "$file" = /etc/pacman.conf ] && echo 1 || echo 0)" "$NTL_REPOSITORY_AWK"'
function flush(    hit, i, name, line) {
    if (n == 0) return
    name = lines[1]; gsub(/^#?\[|\].*$/, "", name)
    hit = lines[1] ~ /^#?\[/ && name != "options" && name != "main" && (scope == "all" || named(name) || (scope == "address" && addressed(urls)))
    if (hit && mode == "remove") { n = 0; urls = ""; return }
    for (i = 1; i <= n; i++) {
        line = lines[i]
        if (hit && pacman + 0 && mode == "disable" && line !~ /^(#|$)/) line = "#" line
        if (hit && pacman + 0 && mode == "enable" && line ~ /^#(\[|Include|Server|SigLevel|Usage)/) line = substr(line, 2)
        if (hit && !(pacman + 0) && line ~ /^enabled[ \t]*=/) continue
        print line
        if (hit && !(pacman + 0) && i == 1) print "enabled=" (mode == "enable" ? 1 : 0)
    }
    n = 0; urls = ""
}
/^\[/ || (pacman + 0 && /^#\[/) { flush() }
{ lines[++n] = $0 }
/^#?(baseurl|mirrorlist|metalink|Server|Include)[ \t]*=/ { urls = urls "\n" $0 }
END { flush() }' "$file" >"$file.new"
    ntl_replace "$file"
}

# ntl_repositories_change remove|disable|enable MOTIF…
ntl_repositories_change() {
    local mode=$1 pattern absent=()
    shift
    # Lu avant tout changement : un motif peut désigner des dépôts qu'un autre motif a déjà retirés.
    for pattern in "$@"; do ntl_repository_known "$pattern" || absent+=("$pattern"); done
    case $NTL_FAMILY in
        debian) ntl_sources_change "$mode" "$@" ;;
        redhat | suse) ntl_repos_change "$mode" "$@" ;;
        arch) ntl_sections_change /etc/pacman.conf "$mode" address "$@" ;;
    esac
    for pattern in "${absent[@]}"; do ntl_warn "Dépôt absent : $pattern"; done
}

# ntl_repository_known MOTIF : vrai s'il désigne un dépôt de l'image, actif ou non, par les mêmes règles que les fonctions qui les changent.
ntl_repository_known() {
    local file files=() name address=$1
    case $address in ppa:*) address=/${address#ppa:}/ ;; esac
    mapfile -t files < <(ntl_repository_files)
    for file in "${files[@]}"; do
        [ -e "$file" ] || continue
        name=${file##*/}
        case $NTL_FAMILY in
            debian) if ntl_named "${name%.*}" "$1" || ntl_named "$name" "$1"; then return 0; fi ;;
            redhat | suse) if ntl_named "${name%.*}" "$1"; then return 0; fi ;;
        esac
        if NTL_PATTERNS=$address ntl_awk "$NTL_REPOSITORY_AWK"'
/^#?\[/ { name = $0; gsub(/^#?\[|\].*$/, "", name); if (name != "options" && name != "main" && named(name)) found = 1 }
(/^#?(baseurl|mirrorlist|metalink|Server|Include)[ \t]*=/ && addressed($0)) || ((/^[ \t]*#*[ \t]*deb/ || tolower($0) ~ /^uris:/) && addressed($0 "/")) { found = 1 }
END { exit !found }' "$file"; then return 0; fi
    done
    return 1
}

# Fichiers de dépôts de l'image.
ntl_repository_files() {
    case $NTL_FAMILY in
        debian) ntl_lines /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources ;;
        redhat) ntl_lines /etc/yum.repos.d/*.repo /usr/share/dnf5/repos.d/*.repo ;;
        suse) ntl_lines /etc/zypp/repos.d/*.repo /etc/zypp/services.d/*.service ;;
        arch) ntl_lines /etc/pacman.conf ;;
    esac
}

# Noms et contenu de tous les fichiers de dépôts, pour voir si quelque chose a changé.
ntl_repositories_print() {
    local file files=()
    case $NTL_FAMILY in
        debian) files=(/etc/apt/sources.list /etc/apt/sources.list.d/*) ;;
        redhat) files=(/etc/yum.repos.d/* /etc/dnf/repos.override.d/*) ;;
        suse) files=(/etc/zypp/repos.d/* /etc/zypp/services.d/*) ;;
        arch) files=(/etc/pacman.conf) ;;
    esac
    for file in "${files[@]}"; do if [ -f "$file" ] || [ -c "$file" ]; then printf '%s\n' "$file"; cat -- "$file"; fi; done
}

ntl_named() {
    local text=$1 pattern
    shift
    # shellcheck disable=SC2053
    for pattern in "$@"; do if [[ $text == $pattern ]]; then return 0; fi; done
    return 1
}

# ntl_sources_edit FICHIER remove|disable|enable 0|1 MOTIF… : dépôts d'un fichier, tous avec 1, sinon ceux dont l'adresse répond.
ntl_sources_edit() {
    local file=$1 mode=$2 whole=$3
    shift 3
    case $file in
        *.sources) NTL_PATTERNS=$(ntl_lines "$@") ntl_awk -v mode="$mode" -v whole="$whole" 'BEGIN { RS = ""; ORS = "\n\n" }'"$NTL_REPOSITORY_AWK"'
{
    uris = ""; n = split($0, lines, "\n"); text = ""
    for (i = 1; i <= n; i++) {
        if (tolower(lines[i]) ~ /^uris:/) uris = lines[i] "/"
        if (tolower(lines[i]) !~ /^enabled:/) text = text (text == "" ? "" : "\n") lines[i]
    }
    if (uris == "" || !(whole + 0 || addressed(uris))) { print; next }
    if (mode == "disable") print "Enabled: no\n" text
    if (mode == "enable") print text
}' "$file" >"$file.new" ;;
        *) NTL_PATTERNS=$(ntl_lines "$@") ntl_awk -v mode="$mode" -v whole="$whole" "$NTL_REPOSITORY_AWK"'
mode == "enable" { if (/^[ \t]*#+[ \t]*deb[ \t]/ && !/cdrom:/ && (whole + 0 || addressed($0 "/"))) sub(/^[ \t]*#+[ \t]*/, ""); print; next }
/^[ \t]*deb/ && (whole + 0 || addressed($0 "/")) { if (mode == "disable") print "# " $0; next }
{ print }' "$file" >"$file.new" ;;
    esac
    ntl_replace "$file"
}

ntl_sources_change() {
    local mode=$1 file name whole patterns=()
    shift
    for name in "$@"; do case $name in ppa:*) name=/${name#ppa:}/ ;; esac; patterns+=("$name"); done
    for file in /etc/apt/sources.list /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources; do
        [ -e "$file" ] || continue
        name=${file##*/}
        whole=0
        if ntl_named "${name%.*}" "$@" || ntl_named "$name" "$@"; then whole=1; fi
        if [ "$whole" = 1 ] && [ "$mode" = remove ]; then
            # Le dépôt du support d'installation est masqué pendant la construction.
            umount "$file" 2>/dev/null || true
            rm -f -- "${file:?}" "/etc/apt/preferences.d/${name%.*}"
            continue
        fi
        ntl_sources_edit "$file" "$mode" "$whole" "${patterns[@]}"
        if [ "$mode" = remove ] && [ "$file" != /etc/apt/sources.list ] && ! grep -q '[^[:space:]]' "$file"; then rm -f -- "${file:?}"; fi
    done
}

# Un fichier fourni par un paquet reviendrait à sa mise à jour : ses dépôts sont désactivés au lieu d'être effacés.
ntl_repos_change() {
    local mode=$1 file name scope action id value=0
    shift
    [ "$mode" != enable ] || value=1
    for file in "$(ntl_repositories_folder)"/*.repo /etc/zypp/services.d/*.service; do
        [ -e "$file" ] || continue
        name=${file##*/} scope=address action=$mode
        if ntl_named "${name%.*}" "$@"; then scope=all; fi
        if [ "$mode" = remove ] && rpm -qf "$file" >/dev/null 2>&1; then action=disable; fi
        if [ "$scope$action" = allremove ]; then rm -f -- "${file:?}"; continue; fi
        ntl_sections_change "$file" "$action" "$scope" "$@"
        if [ "$action" = remove ] && ! grep -q '^\[' "$file"; then rm -f -- "${file:?}"; fi
    done
    [ "$NTL_FAMILY" = redhat ] || return 0
    # Dépôts de dnf 5 livrés dans /usr : réglés par un fichier à part.
    for file in /usr/share/dnf5/repos.d/*.repo; do
        [ -e "$file" ] || continue
        name=${file##*/} scope=0
        if ntl_named "${name%.*}" "$@"; then scope=1; fi
        while IFS= read -r id; do ntl_dnf_override "$id" enabled "$value"; done < <(NTL_PATTERNS=$(ntl_lines "$@") ntl_awk -v all="$scope" "$NTL_REPOSITORY_AWK"'
function flush() { if (id != "" && (all + 0 || named(id) || addressed(urls))) print id; urls = "" }
/^\[/ { flush(); id = $0; gsub(/^\[|\].*$/, "", id) }
/^#?(baseurl|mirrorlist|metalink)[ \t]*=/ { urls = urls "\n" $0 }
END { flush() }' "$file")
    done
}

# ntl_dnf_override DÉPÔT CLÉ VALEUR : dernier mot de dnf 5 sur un dépôt.
ntl_dnf_override() {
    local file=/etc/dnf/repos.override.d/99-ntlike.repo
    [ -e "$file" ] || : | ntl_store "$file"
    ntl_awk -v id="[$1]" -v key="$2" -v value="$3" '
/^\[/ { if (inside) { print key "=" value; inside = 0 } if ($0 == id) { inside = 1; found = 1 } }
inside && index($0, key "=") == 1 { next }
{ print }
END { if (!found) print id; if (inside || !found) print key "=" value }' "$file" >"$file.new"
    ntl_replace "$file"
}

# ---- Suites et sections

# Adresses des dépôts de Debian et d'Ubuntu, miroirs compris.
NTL_ARCHIVE='(archive|security|ports)[.]ubuntu[.]com|(^|[^a-z])(deb|ftp[.a-z0-9-]*|security|httpredir)[.]debian[.]org/'

# ntl_repositories_suites NOM… : suites ajoutées à celle de la distribution ; pour rpm et pacman, dépôts mis en marche.
ntl_repositories_suites() {
    local codename suite suites=() file
    if [ "$NTL_FAMILY" != debian ]; then ntl_repositories_enable "$@"; return 0; fi
    codename=$(ntl_repository_expand '{codename}')
    for suite in "$@"; do
        case $suite in "$codename"* | sid | unstable | testing | stable* | experimental | */) suites+=("$suite") ;; *) suites+=("$codename-$suite") ;; esac
    done
    for file in /etc/apt/sources.list.d/*.sources; do
        [ -e "$file" ] || continue
        ntl_awk -v suites="${suites[*]}" -v codename="$codename" -v archive="$NTL_ARCHIVE" '
function flush(    i, k, n, list, main, line) {
    for (i = 1; i <= count; i++) if (tolower(lines[i]) ~ /^uris:/ && lines[i] "/" ~ archive) main = 1
    for (i = 1; i <= count; i++) {
        line = lines[i]
        if (main && !done && tolower(line) ~ /^suites:/ && line " " ~ "[ \t]" codename "[ \t]") {
            done = 1; n = split(suites, list, " ")
            for (k = 1; k <= n; k++) if (index(line " ", " " list[k] " ") == 0) line = line " " list[k]
        }
        print line
    }
    count = 0
}
/^[ \t]*$/ { flush(); print; next }
{ lines[++count] = $0 }
END { flush() }' "$file" >"$file.new"
        ntl_replace "$file"
    done
    for file in /etc/apt/sources.list /etc/apt/sources.list.d/*.list; do
        [ -e "$file" ] || continue
        ntl_awk -v suites="${suites[*]}" -v codename="$codename" -v archive="$NTL_ARCHIVE" '
{ print; seen[$0] = 1 }
!done && /^deb[ \t]/ && $0 ~ archive && $0 ~ "[ \t]" codename "[ \t]" { done = 1; model = $0 }
END { n = split(suites, list, " "); for (k = 1; k <= n && done; k++) { line = model; sub("[ \t]" codename "[ \t]", " " list[k] " ", line); if (!(line in seen)) print line } }' "$file" >"$file.new"
        ntl_replace "$file"
    done
    for suite in "${suites[@]}"; do
        grep -rqF -- "$suite" /etc/apt/sources.list /etc/apt/sources.list.d 2>/dev/null || ntl_warn "Suite non ajoutée, dépôt de la distribution absent : $suite"
    done
}

ntl_repositories_enable() {
    local name file
    for name in "$@"; do
        case $NTL_FAMILY in
            arch)
                ntl_sections_change /etc/pacman.conf enable section "$name"
                grep -qxF "[$name]" /etc/pacman.conf || printf '\n[%s]\nInclude = /etc/pacman.d/mirrorlist\n' "$name" >>/etc/pacman.conf ;;
            *) for file in "$(ntl_repositories_folder)"/*.repo; do if [ -e "$file" ]; then ntl_sections_change "$file" enable section "$name"; fi; done ;;
        esac
        if [ "$NTL_FAMILY" = redhat ] && grep -qsF "[$name]" /usr/share/dnf5/repos.d/*.repo; then ntl_dnf_override "$name" enabled 1; fi
        grep -qF "[$name]" <<<"$(ntl_repositories_print)" || ntl_warn "Dépôt absent : $name"
    done
}

# ntl_repositories_components NOM… : sections des dépôts de Debian et d'Ubuntu.
ntl_repositories_components() {
    local file
    for file in /etc/apt/sources.list /etc/apt/sources.list.d/*; do
        case $file in *.list | *.sources) ;; *) continue ;; esac
        [ -e "$file" ] || continue
        ntl_awk -v names="$*" -v archive="$NTL_ARCHIVE" '
function extend(line,    n, k, list) { n = split(names, list, " "); for (k = 1; k <= n; k++) if (index(line " ", " " list[k] " ") == 0) line = line " " list[k]; return line }
/^[ \t]*$/ { main = 0 }
/^deb[ \t]/ && $0 ~ archive { print extend($0); next }
tolower($0) ~ /^uris:/ && $0 "/" ~ archive { main = 1 }
main && tolower($0) ~ /^components:/ { print extend($0); next }
{ print }' "$file" >"$file.new"
        ntl_replace "$file"
    done
}

# ---- Miroirs

# ntl_repositories_mirror ADRESSE SÉCURITÉ GARDER : remplace les serveurs de la distribution ; GARDER = no les rétablit à la fin.
ntl_repositories_mirror() {
    local mirror=${1%/} security=${2%/} keep=$3 file before
    before=$(ntl_repositories_print)
    case $NTL_FAMILY in
        debian)
            [ -n "$security" ] || [ "$(ntl_repository_expand '{id}')" != ubuntu ] || security=$mirror
            for file in /etc/apt/sources.list /etc/apt/sources.list.d/*; do
                case $file in *.list | *.sources) ;; *) continue ;; esac
                grep -Eqs "$NTL_ARCHIVE" "$file" || continue
                # shellcheck disable=SC2016
                ntl_mirror_edit "$file" "$keep" -v mirror="$mirror" -v security="$security" -v archive="$NTL_ARCHIVE" '
/^[ \t]*#/ || !($0 "/" ~ archive) { print; next }
{
    n = split($0, words, /[ \t]+/); line = ""
    for (i = 1; i <= n; i++) {
        if (words[i] ~ /^[a-z+]+:\/\// && words[i] "/" ~ archive) {
            isSecurity = words[i] ~ /security/
            if (isSecurity && security != "") words[i] = security
            if (!isSecurity && mirror != "") words[i] = mirror
        }
        line = line (i > 1 ? " " : "") words[i]
    }
    print line
}'
            done ;;
        redhat) [ -z "$mirror" ] || ntl_mirror_redhat "$mirror" "$keep" ;;
        suse)
            for file in /etc/zypp/repos.d/*.repo; do
                if [ -z "$mirror" ] || ! grep -Eqs '^baseurl *= *https?://(download|cdn)[.]opensuse[.]org' "$file"; then continue; fi
                # Une copie propre au poste : le service de la distribution remettrait ses adresses.
                ntl_mirror_edit "$file" "$keep" -v mirror="$mirror" '/^service[ \t]*=/ { next } /^baseurl/ { sub(/https?:\/\/(download|cdn)[.]opensuse[.]org/, mirror) } { print }'
            done
            for file in /etc/zypp/services.d/*.service; do
                if [ -n "$mirror" ] && [ -e "$file" ]; then ntl_mirror_edit "$file" "$keep" '/^enabled[ \t]*=/ { next } { print } /^\[/ { print "enabled=0" }'; fi
            done ;;
        arch)
            [ -n "$mirror" ] || return 0
            # shellcheck disable=SC2016
            case $mirror in *'$repo'*) ;; *) mirror=$mirror'/$repo/os/$arch' ;; esac
            [ "$keep" = yes ] || ntl_repositories_save /etc/pacman.d/mirrorlist
            printf 'Server = %s\n' "$mirror" | ntl_store /etc/pacman.d/mirrorlist
            return 0 ;;
    esac
    [ "$before" != "$(ntl_repositories_print)" ] || ntl_warn "Miroir sans effet : aucun dépôt de la distribution."
}

# ntl_mirror_edit FICHIER GARDER ARGUMENTS_D'AWK…
ntl_mirror_edit() {
    local file=$1 keep=$2
    shift 2
    [ "$keep" = yes ] || ntl_repositories_save "$file"
    ntl_awk "$@" "$file" >"$file.new"
    ntl_replace "$file"
}

# L'adresse directe est écrite en commentaire dans les fichiers de Fedora, d'AlmaLinux et de Rocky ; CentOS Stream n'en a pas.
ntl_mirror_redhat() {
    local mirror=$1 keep=$2 file id url
    for file in /etc/yum.repos.d/*.repo; do
        [ -e "$file" ] || continue
        grep -Eq '(download[.]example|repo[.]almalinux[.]org|dl[.]rockylinux[.]org|mirrors[.](fedoraproject|centos)[.]org/metalink[?]repo=(fedora|updates|centos))' "$file" || continue
        # shellcheck disable=SC2016
        ntl_mirror_edit "$file" "$keep" -v mirror="$mirror" '
function flush(    i, line, direct, name) {
    for (i = 1; i <= n; i++) if (lines[i] ~ /^# ?baseurl *=/) direct = lines[i]
    name = lines[1]; gsub(/^\[|\].*$/, "", name)
    if (direct == "" && urls ~ /repo=centos-/) direct = "baseurl=centos/$stream/" (name ~ /^appstream/ ? "AppStream" : name ~ /^crb/ ? "CRB" : name ~ /^baseos/ ? "BaseOS" : name) "/$basearch/os/"
    sub(/^# ?/, "", direct)
    if (direct != "") {
        if (!sub(/https?:\/\/download[.]example\/pub\/fedora\/linux/, mirror, direct) && !sub(/https?:\/\/repo[.]almalinux[.]org\/almalinux/, mirror, direct) &&
            !sub(/https?:\/\/dl[.]rockylinux[.]org\/[$]contentdir/, mirror, direct) && !sub(/=centos/, "=" mirror, direct)) direct = ""
    }
    for (i = 1; i <= n; i++) {
        line = lines[i]
        if (direct != "" && line ~ /^(mirrorlist|metalink|baseurl) *=/) continue
        if (direct != "" && line ~ /^# ?baseurl *=/) continue
        print line
        if (i == 1 && direct != "") print direct
    }
    n = 0; urls = ""
}
/^\[/ { flush() }
{ lines[++n] = $0 }
/^(mirrorlist|metalink)/ { urls = urls $0 }
END { flush() }'
    done
    # dnf 5 de Fedora : adresses livrées dans /usr, remplacées par un réglage du poste.
    for file in /usr/share/dnf5/repos.d/fedora*.repo; do
        [ -e "$file" ] || continue
        [ "$keep" = yes ] || ntl_repositories_save /etc/dnf/repos.override.d/99-ntlike.repo
        while read -r id url; do
            ntl_dnf_override "$id" baseurl "$url"
            ntl_dnf_override "$id" metalink ''
            ntl_dnf_override "$id" mirrorlist ''
        done < <(ntl_awk -v mirror="$mirror" '/^\[/ { id = $0; gsub(/^\[|\].*$/, "", id) } /^# ?baseurl *=/ { url = $0; sub(/^# ?baseurl *= */, "", url); if (sub(/https?:\/\/download[.]example\/pub\/fedora\/linux/, mirror, url)) print id, url }' "$file")
    done
}

# ---- Ce qui ne sert qu'à la construction

ntl_repositories_save() {
    local copy=$NTL_REPOSITORIES/files$1
    if [ -e "$copy" ] || [ -e "$copy.absent" ]; then return 0; fi
    mkdir -p "$(dirname "$copy")"
    if [ -e "$1" ]; then cp -a -- "$1" "$copy"; else : >"$copy.absent"; fi
}

# Paquets qui déclaraient un dépôt de construction, avec ce qu'ils avaient amené. Un paquet dont un autre a besoin reste, sans ses dépôts.
ntl_repository_packages_forget() {
    local work name file
    [ -e "$NTL_REPOSITORIES/packages" ] || return 0
    work=$(mktemp -d)
    while IFS= read -r name; do
        ntl_installed "$name" || continue
        printf 'remove\t%s\n' "$name" >"$work/request"
        ntl_packages_table >"$work/table"
        ntl_packages_effect "$work/table" <"$work/request" >"$work/effect"
        if grep -q '^dependent	' "$work/effect"; then ntl_warn "Paquet gardé, d'autres en dépendent : $name"; else ntl_apply_effect "$work"; fi
    done <"$NTL_REPOSITORIES/packages"
    while IFS= read -r file; do rm -f -- "${file:?}" "$file.rpmsave"; done <"$NTL_REPOSITORIES/created"
    rm -rf -- "${work:?}"
}

# Dernière étape : retire les dépôts de construction et rend au poste les serveurs de sa distribution.
ntl_repositories_finish() {
    local name file copy
    [ -d "$NTL_REPOSITORIES" ] || return 0
    while IFS= read -r copy; do
        file=${copy#"$NTL_REPOSITORIES/files"}
        case $file in *.absent) file=${file%.absent}; rm -f -- "/etc/${file#/etc/}" ;; *) cp -a --remove-destination -- "$copy" "$file" ;; esac
    done < <(shopt -s globstar nullglob dotglob; for copy in "$NTL_REPOSITORIES"/files/**; do if [ -f "$copy" ]; then printf '%s\n' "$copy"; fi; done)
    ntl_repository_packages_forget
    if [ -e "$NTL_REPOSITORIES/build" ]; then
        while IFS= read -r name; do
            [ -n "$name" ] || continue
            rm -f -- "/etc/apt/sources.list.d/${name:?}.sources" "/etc/apt/preferences.d/${name:?}" "/etc/apt/keyrings/${name:?}.asc" "/etc/apt/keyrings/${name:?}.gpg" \
                "/etc/yum.repos.d/${name:?}.repo" "/etc/zypp/repos.d/${name:?}.repo" "/etc/pki/rpm-gpg/RPM-GPG-KEY-${name:?}"
            if [ "$NTL_FAMILY" = arch ]; then
                ntl_sections_change /etc/pacman.conf remove section "$name"
                rm -f -- "/var/lib/pacman/sync/$name.db" "/var/lib/pacman/sync/$name.db.sig" "/var/lib/pacman/sync/$name.files"
            fi
        done <"$NTL_REPOSITORIES/build"
        ntl_repository_keys_forget
    fi
    rm -rf -- "${NTL_REPOSITORIES:?}"
    rmdir "${NTL_REPOSITORIES%/*}" 2>/dev/null || true
}
