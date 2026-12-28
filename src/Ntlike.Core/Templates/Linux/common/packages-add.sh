# Paquets ajoutés, mis à jour, retenus, bloqués ; fichiers refusés ; langues ; mises à jour automatiques.

# ---- Gestionnaires, sans question et avec leurs téléchargements hors de l'image

# Dossier effacé à la fermeture de l'image.
NTL_PACKAGE_CACHE=/var/tmp/ntlike

ntl_dnf() {
    local options=(-y)
    # Avec les paquets du support, un dépôt injoignable n'arrête pas l'installation.
    [ ! -e /etc/yum.repos.d/ntlike-media.repo ] || options+=('--setopt=*.skip_if_unavailable=1')
    if [ -x /usr/bin/dnf5 ]; then
        [ "$NTL_MOMENT" != image ] || options+=("--setopt=system_cachedir=$NTL_PACKAGE_CACHE/dnf" "--setopt=cachedir=$NTL_PACKAGE_CACHE/dnf")
        dnf5 "${options[@]}" "$@"
    else
        [ "$NTL_MOMENT" != image ] || options+=("--setopt=cachedir=$NTL_PACKAGE_CACHE/dnf")
        dnf "${options[@]}" "$@"
    fi
}

# Codes 100 à 103 : tout est fait, avec une information ; 107 : un script de paquet a échoué.
ntl_zypper() {
    local code=0 options=(--non-interactive --gpg-auto-import-keys)
    [ "$NTL_MOMENT" != image ] || options+=(--cache-dir "$NTL_PACKAGE_CACHE/zypp")
    zypper "${options[@]}" "$@" || code=$?
    [ "$code" != 104 ] || ntl_fail "Paquets introuvables dans les dépôts."
    ntl_zypper_code "$code"
}

# ntl_zypper_code CODE : rend ce code, ou 0 si zypper a fait ce qui est demandé.
ntl_zypper_code() {
    case $1 in
        0 | 100 | 101 | 102 | 103) ;;
        106) ntl_warn "Un dépôt n'a pas pu être lu." ;;
        107) ntl_warn "Un script de paquet a échoué." ;;
        *) return "$1" ;;
    esac
}

# Fichiers rpm dont rien ne manque : ils s'installent sans dépôt.
ntl_rpm_complete() { rpm -U --test --replacepkgs --oldpackage --nosignature "$@" >/dev/null 2>&1; }
ntl_rpm_files() { rpm -Uvh --replacepkgs --oldpackage --nosignature "$@"; }

ntl_pacman_add() {
    if [ "$NTL_MOMENT" = image ]; then
        mkdir -p "$NTL_PACKAGE_CACHE/pacman"
        set -- "$1" --cachedir "$NTL_PACKAGE_CACHE/pacman" "${@:2}"
    fi
    ntl_pacman "$@"
}

# Listes d'apt, relues si une source a changé depuis la dernière fois.
ntl_apt_update() {
    local stamp=/run/ntlike-apt-updated log lines line code=0
    if [ -e "$stamp" ] && [ -z "$(find /etc/apt -newer "$stamp" \( -name '*.sources' -o -name '*.list' -o -name '*.pref' \) -print -quit)" ]; then return 0; fi
    log=$(mktemp)
    # Réglage de « --error-on=any », option que les anciens apt refusent ; ils ne signalent une source illisible que dans leur texte.
    apt-get -q -o Acquire::Languages=none -o APT::Update::Error-Mode=any update 2>&1 | tee "$log" || code=$?
    ! grep -q '^W: Some index files' "$log" || code=100
    # Le support d'installation n'est relu que par apt-cdrom : apt le dit illisible, mais s'en sert.
    lines=$(grep -E '^([EW]: |Err:.*Release( |$))' "$log" | grep -vE 'cdrom:|Some index files|: Symlinking file' | sort -u | sed -n 1,5p) || lines=''
    if [ "$code" = 0 ] || [ -z "$lines" ]; then : >"$stamp"; else while IFS= read -r line; do ntl_warn "$line"; done <<<"$lines"; fi
    rm -f -- "${log:?}"
}

# ntl_packages_architectures NOM… : un paquet d'une autre architecture (« wine32:i386 ») n'est lisible qu'une fois celle-ci acceptée.
ntl_packages_architectures() {
    local name arch
    [ "$NTL_FAMILY" = debian ] || return 0
    for name in "$@"; do
        arch=${name%%[=/]*} arch=${arch#*:}
        case $arch in amd64 | arm64 | armhf | i386 | ppc64el | riscv64 | s390x) ;; *) continue ;; esac
        if { dpkg --print-architecture; dpkg --print-foreign-architectures; } | grep -xF -- "$arch" >/dev/null; then continue; fi
        dpkg --add-architecture "$arch"
        rm -f /run/ntlike-apt-updated
        printf 'Architecture ajoutée : %s\n' "$arch"
    done
}

# Un dépôt illisible n'arrête rien : l'ajout échoue de lui-même si un paquet manque.
ntl_packages_refresh() {
    case $NTL_FAMILY in
        debian) ntl_apt_update ;;
        redhat) ;;
        suse) ntl_zypper refresh || ntl_warn "Un dépôt n'a pas pu être lu." ;;
        arch) ntl_pacman -Sy || ntl_warn "Un dépôt n'a pas pu être lu." ;;
        *) ntl_fail "Gestionnaire de paquets inconnu." ;;
    esac
}

# Après un ajout : ce qui reste à moitié configuré est montré.
ntl_packages_check() {
    local text=''
    case $NTL_FAMILY in
        debian) text=$(dpkg --audit | grep -E '^ [a-z0-9]' | awk '{ printf "%s ", $1 }') || text='' ;;
        redhat) text=$(rpm -Va --nofiles --nodigest --nosignature 2>/dev/null | sed -n '1,5s/^Unsatisfied dependencies for //p' | tr '\n' ' ') || text='' ;;
    esac
    [ -z "$text" ] || ntl_warn "Paquets à vérifier : $text"
}

# ---- Ajout

# ntl_packages_install GENRE VALEUR… : « package NOM » (exigé), « group NOM » (facultatif), « recommended yes|no ».
ntl_packages_install() {
    local work names=() optional=() recommended
    work=$(mktemp -d)
    ntl_pairs "$@" >"$work/request"
    mapfile -t names < <(ntl_values package "$work/request")
    mapfile -t optional < <(ntl_values group "$work/request")
    recommended=$(ntl_values recommended "$work/request")
    ntl_packages_architectures "${names[@]}"
    ntl_packages_refresh
    "ntl_install_$NTL_FAMILY" "$work" "$recommended"
    rm -rf -- "${work:?}"
    ntl_packages_check
}

# « nom=version », « nom/suite », « tache^ » et les motifs sont ceux d'apt.
ntl_install_debian() {
    local name options=() known=() missing=()
    [ -z "$2" ] || options+=(-o "APT::Install-Recommends=$([ "$2" = yes ] && echo true || echo false)")
    apt-cache pkgnames >"$1/known"
    apt-cache dumpavail | sed -nE 's/^Provides: *//p' | tr ',' '\n' | sed -E 's/^ *//; s/[ (].*//' | sort -u >>"$1/known"
    for name in "${names[@]}"; do
        case $name in
            *[*?^]*) known+=("$name") ;;
            *) if grep -qFx -- "$(printf '%s' "${name%%[=/:]*}")" "$1/known"; then known+=("$name"); else missing+=("$name"); fi ;;
        esac
    done
    [ "${#missing[@]}" -eq 0 ] || ntl_fail "Paquets introuvables dans les dépôts : ${missing[*]}"
    for name in "${optional[@]}"; do
        if grep -qFx -- "$name" "$1/known"; then known+=("$name"); else ntl_warn "Paquet introuvable dans les dépôts : $name"; fi
    done
    [ "${#known[@]}" -eq 0 ] || apt-get -y -q --allow-downgrades --allow-change-held-packages "${options[@]}" install "${known[@]}"
}

# « nom=version » devient « nom-version » ; « nom/depot » active ce dépôt pour ce paquet.
ntl_install_redhat() {
    local name options=() plain=() lenient=(--setopt=strict=0)
    [ ! -x /usr/bin/dnf5 ] || lenient=(--skip-unavailable --skip-broken)
    [ -z "$2" ] || options+=("--setopt=install_weak_deps=$([ "$2" = yes ] && echo True || echo False)")
    for name in "${names[@]}"; do
        case $name in
            @* | /*) plain+=("$name") ;;
            */*) ntl_dnf "${options[@]}" "--enablerepo=${name#*/}" install "$(ntl_dnf_name "${name%%/*}")" ;;
            *) plain+=("$(ntl_dnf_name "$name")") ;;
        esac
    done
    [ "${#optional[@]}" -eq 0 ] || ntl_dnf "${options[@]}" install "${lenient[@]}" "${optional[@]}"
    [ "${#plain[@]}" -eq 0 ] || ntl_dnf "${options[@]}" install "${plain[@]}"
}

ntl_dnf_name() { printf '%s' "${1/=/-}"; }

ntl_install_suse() {
    local name options=(--auto-agree-with-licenses) known=()
    case $2 in yes) options+=(--recommends) ;; no) options+=(--no-recommends) ;; esac
    for name in "${optional[@]}"; do
        if zypper -q --non-interactive --no-refresh search --match-exact --provides "${name##*:}" >/dev/null 2>&1; then known+=("$name"); else ntl_warn "Paquet introuvable dans les dépôts : $name"; fi
    done
    known+=("${names[@]}")
    [ "${#known[@]}" -eq 0 ] || ntl_zypper install "${options[@]}" "${known[@]}"
}

# « depot/nom » et les noms de groupes sont ceux de pacman ; il n'y a ni version ni paquet recommandé.
ntl_install_arch() {
    local name known=()
    for name in "${optional[@]}"; do
        if pacman -Si "$name" >/dev/null 2>&1 || pacman -Sg "$name" >/dev/null 2>&1; then known+=("$name"); else ntl_warn "Paquet introuvable dans les dépôts : $name"; fi
    done
    for name in "${names[@]}"; do known+=("${name#@}"); done
    [ "${#known[@]}" -eq 0 ] || ntl_pacman_add -S --needed "${known[@]}"
}

# ntl_packages_files ENTRÉE… : paquets de l'ordinateur, seuls ou dans des dossiers ; leurs dépendances viennent d'eux, puis des dépôts.
ntl_packages_files() {
    local entry file files=() pattern
    case $NTL_FAMILY in debian) pattern='*.deb' ;; redhat | suse) pattern='*.rpm' ;; arch) pattern='*.pkg.tar*' ;; *) ntl_fail "Gestionnaire de paquets inconnu." ;; esac
    for entry in "$@"; do
        entry=$NTL_DIR/inputs/$entry
        if [ -d "$entry" ]; then
            while IFS= read -r file; do files+=("$file"); done < <(shopt -s globstar nullglob
                # shellcheck disable=SC2231
                for file in "$entry"/**/$pattern; do case $file in *.sig | *.src.rpm) ;; *) printf '%s\n' "$file" ;; esac; done)
        else
            files+=("$entry")
        fi
    done
    [ "${#files[@]}" -gt 0 ] || { ntl_warn "Aucun paquet dans les dossiers donnés."; return 0; }
    case $NTL_FAMILY in
        debian)
            # Les listes ne servent que si une dépendance manque ici.
            if ! apt-get -s install "${files[@]}" >/dev/null 2>&1; then ntl_apt_update; fi
            apt-get -y -q --allow-downgrades install "${files[@]}" ;;
        redhat)
            if ntl_rpm_complete "${files[@]}"; then ntl_rpm_files "${files[@]}"
            else ntl_dnf install --nogpgcheck "${files[@]}"; fi ;;
        suse)
            if ntl_rpm_complete "${files[@]}"; then ntl_rpm_files "${files[@]}"
            else ntl_zypper install --auto-agree-with-licenses --allow-unsigned-rpm "${files[@]}"; fi ;;
        arch) ntl_pacman_add -U "${files[@]}" ;;
    esac
    ntl_packages_check
}

# ntl_units_enable UNITÉ… : services des groupes ajoutés ; « graphical » démarre le poste sur l'écran de connexion.
ntl_units_enable() {
    local unit
    for unit in "$@"; do
        if [ "$unit" = graphical ]; then systemctl set-default graphical.target; continue; fi
        systemctl enable "$unit" || ntl_warn "Service absent : $unit"
    done
}

# ---- Mise à jour

# ntl_packages_upgrade all|security
ntl_packages_upgrade() {
    local pins
    ntl_packages_refresh
    case $NTL_FAMILY:$1 in
        debian:all) apt-get -y -q --with-new-pkgs upgrade ;;
        debian:security)
            # Les autres suites passent sous la version installée ; les blocages du poste restent.
            pins=$(mktemp -d)
            mkdir "$pins/none"
            printf 'Package: *\nPin: release a=*-security\nPin-Priority: 500\n\nPackage: *\nPin: release *\nPin-Priority: 50\n' >"$pins/security"
            if [ -e /etc/apt/preferences.d/ntlike-packages ]; then { echo; cat /etc/apt/preferences.d/ntlike-packages; } >>"$pins/security"; fi
            apt-get -y -q -o Dir::Etc::Preferences="$pins/security" -o Dir::Etc::PreferencesParts="$pins/none" --with-new-pkgs upgrade
            rm -rf -- "${pins:?}" ;;
        redhat:all) ntl_dnf upgrade ;;
        redhat:security) ntl_dnf upgrade --security ;;
        suse:all) if [ "$NTL_ID" = opensuse-tumbleweed ]; then ntl_zypper dist-upgrade --auto-agree-with-licenses; else ntl_zypper update --auto-agree-with-licenses; fi ;;
        suse:security)
            if [ "$NTL_ID" = opensuse-tumbleweed ]; then ntl_warn "Tumbleweed ne distingue pas les correctifs de sécurité."
            else ntl_zypper patch --auto-agree-with-licenses --category security; fi ;;
        arch:all) ntl_pacman_add -Su ;;
        arch:security) ntl_warn "Arch ne distingue pas les correctifs de sécurité." ;;
    esac
    ntl_packages_check
}

# ---- Retenue et blocage

# ntl_section_add FICHIER SECTION CLÉ LIGNE… : lignes de NTLike au début d'une section, à la place de celles d'avant.
ntl_section_add() {
    local file=$1 section=$2 key=$3 text
    shift 3
    text=$(ntl_lines "$@")
    [ -e "$file" ] || { mkdir -p "$(dirname "$file")"; printf '[%s]\n' "$section" >"$file"; }
    NTL_TEXT=$text ntl_awk -v section="[$section]" -v key="$key" '
$0 == "# ntlike " key { skip = 1; next }
skip && $0 == "# fin " key { skip = 0; next }
skip { next }
{ print }
$0 == section && ENVIRON["NTL_TEXT"] != "" && !done++ { print "# ntlike " key "\n" ENVIRON["NTL_TEXT"] "\n# fin " key }' "$file" >"$file.new"
    ntl_replace "$file"
}

ntl_joined() { local separator=$1; shift; ntl_lines "$@" | ntl_awk -v separator="$separator" '{ printf "%s%s", (NR > 1 ? separator : ""), $0 }'; }

# ntl_packages_rules GENRE VALEUR… : « hold NOM », « hold NOM=VERSION », « block MOTIF ». Avant les mises à jour et les ajouts.
ntl_packages_rules() {
    local work held=() versions=() blocked=() entry
    work=$(mktemp)
    ntl_pairs "$@" >"$work"
    mapfile -t held < <(ntl_values hold "$work" | grep -v = || true)
    mapfile -t versions < <(ntl_values hold "$work" | grep '=' || true)
    mapfile -t blocked < <(ntl_values block "$work")
    rm -f "${work:?}"
    case $NTL_FAMILY in
        debian)
            {
                [ "${#blocked[@]}" -eq 0 ] || printf 'Package: %s\nPin: release *\nPin-Priority: -10\n\n' "${blocked[*]}"
                for entry in "${versions[@]}"; do printf 'Package: %s\nPin: version %s\nPin-Priority: 1001\n\n' "${entry%%=*}" "${entry#*=}"; done
            } >/etc/apt/preferences.d/ntlike-packages
            [ -s /etc/apt/preferences.d/ntlike-packages ] || rm -f /etc/apt/preferences.d/ntlike-packages
            ;;
        redhat)
            [ "${#blocked[@]}" -eq 0 ] || ntl_dnf_exclude "${blocked[@]}"
            for entry in "${versions[@]}"; do ntl_versionlock "${entry%%=*}" "${entry#*=}"; done ;;
        suse)
            for entry in "${blocked[@]}"; do ntl_zypper_lock "$entry" '' ; done
            for entry in "${versions[@]}"; do ntl_zypper_lock "${entry%%=*}" "${entry#*=}"; done ;;
        arch)
            if [ "${#blocked[@]}" -gt 0 ]; then
                {
                    printf '[Trigger]\nOperation = Install\nType = Package\n'
                    printf 'Target = %s\n' "${blocked[@]}"
                    printf '\n[Action]\nDescription = Paquet bloqué par NTLike\nWhen = PreTransaction\nExec = /usr/bin/false\nAbortOnFail\n'
                } | ntl_store /etc/pacman.d/hooks/ntlike-block.hook
            fi
            [ "${#versions[@]}" -eq 0 ] || ntl_warn "Arch ne garde pas une version précise : ${versions[*]}" ;;
    esac
    [ "${#held[@]}" -eq 0 ] || ntl_hold_early "${held[@]}"
}

# ntl_store CHEMIN : écrit l'entrée standard dans un fichier du système, droits 0644.
ntl_store() { mkdir -p -- "$(dirname -- "$1")"; cat >"$1"; chmod 0644 -- "$1"; }

# Garde à leur version les paquets déjà présents ; ntl_packages_hold signale les absents, après les ajouts.
ntl_hold_early() {
    local name known=()
    for name in "$@"; do if ntl_installed "$name"; then known+=("$name"); fi; done
    [ "${#known[@]}" -eq 0 ] || ntl_packages_hold "${known[@]}"
}

ntl_installed() {
    case $NTL_FAMILY in
        debian) grep -qx installed <<<"$(dpkg-query -W -f '${db:Status-Status}\n' "$1" 2>/dev/null)" ;;
        redhat | suse) rpm -q "$1" >/dev/null 2>&1 ;;
        arch) pacman -Qq "$1" >/dev/null 2>&1 ;;
    esac
}

ntl_packages_hold() {
    local name known=()
    for name in "$@"; do
        case $name in *=*) continue ;; esac
        if ntl_installed "$name"; then known+=("$name"); else ntl_warn "Paquet à retenir absent : $name"; fi
    done
    [ "${#known[@]}" -gt 0 ] || return 0
    case $NTL_FAMILY in
        debian) apt-mark hold "${known[@]}" >/dev/null ;;
        redhat)
            # dnf 4 n'a pas d'autre moyen sans greffon : un paquet exclu reste tel qu'il est.
            if [ ! -x /usr/bin/dnf5 ]; then ntl_dnf_exclude "${known[@]}"; return 0; fi
            for name in "${known[@]}"; do ntl_versionlock "$name" "$(rpm -q --qf '%{EPOCHNUM}:%{VERSION}-%{RELEASE}\n' "$name" | sed -n 1p)"; done ;;
        suse) for name in "${known[@]}"; do ntl_zypper_lock "$name" ''; done ;;
        arch) ntl_section_add /etc/pacman.conf options retenus "IgnorePkg = ${known[*]}" ;;
    esac
}

# Ajoute des noms à ceux que dnf ignore, sur la ligne déjà là s'il y en a une.
ntl_dnf_exclude() {
    local file=/etc/dnf/dnf.conf names
    names=$({ [ ! -e "$file" ] || sed -nE 's/^(excludepkgs|exclude) *= *//p' "$file" | tr -s ', ' '\n'; ntl_lines "$@"; } | grep . | sort -u | tr '\n' ',')
    [ ! -e "$file" ] || sed -i -E '/^(excludepkgs|exclude) *=/d' "$file"
    ntl_section_add "$file" main paquets "excludepkgs=${names%,}"
}

# ntl_versionlock NOM [ÉPOQUE:]VERSION[-RÉVISION] : dnf 5 le fait seul, dnf 4 par un greffon, installé s'il manque.
ntl_versionlock() {
    local name=$1 version=$2 file=/etc/dnf/versionlock.toml
    if [ -x /usr/bin/dnf5 ]; then
        [ -e "$file" ] || printf 'version = "1.0"\n' | ntl_store "$file"
        ntl_awk -v name="$name" 'BEGIN { RS = ""; ORS = "\n\n" } index($0, "name = \"" name "\"") == 0' "$file" >"$file.new"
        printf '[[packages]]\nname = "%s"\ncomment = "NTLike"\n' "$name" >>"$file.new"
        case $version in
            # « 1.2* » : de 1.2 à 1.3 non compris.
            *'*')
                version=${version%%'*'*} version=${version%.}
                ntl_lock_condition '>=' "$version" >>"$file.new"
                ntl_lock_condition '<' "$(printf '%s' "$version" | ntl_awk '{ match($0, /[0-9]+$/); print substr($0, 1, RSTART - 1) (substr($0, RSTART) + 1) }')" >>"$file.new" ;;
            *) ntl_lock_condition '=' "$version" >>"$file.new" ;;
        esac
        ntl_replace "$file"
        return 0
    fi
    file=/etc/dnf/plugins/versionlock.list
    if ! compgen -G '/usr/lib/python3*/site-packages/dnf-plugins/versionlock.py' >/dev/null; then
        ntl_dnf install python3-dnf-plugin-versionlock || { ntl_warn "Greffon versionlock absent : $name n'est pas retenu."; return 0; }
    fi
    [ -e "$file" ] || : | ntl_store "$file"
    case $version in *:*) ;; *) version="*:$version" ;; esac
    case $version in *:*-*) ;; *) version="$version-*" ;; esac
    ntl_awk -v name="$name-" 'index($0, name) != 1 || substr($0, length(name) + 1, 1) !~ /[0-9*]/' "$file" >"$file.new"
    printf '%s-%s.*\n' "$name" "$version" >>"$file.new"
    ntl_replace "$file"
}

ntl_lock_condition() { printf '[[packages.conditions]]\nkey = "evr"\ncomparator = "%s"\nvalue = "%s"\n' "$1" "$2"; }

ntl_zypper_lock() {
    local file=/etc/zypp/locks
    {
        if [ -s "$file" ]; then ntl_awk -v name="solvable_name: $1" 'BEGIN { RS = ""; ORS = "\n\n" } index($0 "\n", name "\n") == 0' "$file"; fi
        printf 'type: package\nmatch_type: glob\ncase_sensitive: on\nsolvable_name: %s\n' "$1"
        [ -z "$2" ] || printf 'version: != %s\n' "$2"
    } >"$file.new"
    ntl_store "$file" <"$file.new"
    rm -f "${file:?}.new"
}

# ---- Fichiers refusés

# ntl_files_exclude GENRE VALEUR… : « exclude MOTIF », « include MOTIF », « language CODE » (gardée par {l}). Efface ces fichiers et règle
# le gestionnaire pour qu'il ne les pose plus.
ntl_files_exclude() {
    local work code pattern path kept
    work=$(mktemp -d)
    ntl_pairs "$@" >"$work/request"
    {
        echo en
        ntl_values language "$work/request" | ntl_awk '{ split($0, words, /[-_@.]/); print tolower(words[1]) }'
    } | sort -u >"$work/languages"
    # Motifs complets : « * » accepte aussi « / », comme pour dpkg et pacman.
    while IFS= read -r pattern; do
        case $pattern in
            *'{l}'*) for code in '[a-z][a-z]' '[a-z][a-z][_@.-]*' '[a-z][a-z][a-z]' '[a-z][a-z][a-z][_@.-]*'; do printf '%s\n' "${pattern//'{l}'/"$code"}"; done ;;
            *) printf '%s\n' "$pattern" ;;
        esac
    done < <(ntl_values exclude "$work/request") | sort -u >"$work/exclude"
    while IFS= read -r pattern; do
        case $pattern in *'{l}'*) while IFS= read -r code; do printf '%s\n%s\n' "${pattern//'{l}'/"$code"}" "${pattern//'{l}'/"${code}[_@.-]*"}"; done <"$work/languages" ;; esac
    done < <(ntl_values exclude "$work/request") | sort -u >"$work/include"
    ntl_values include "$work/request" >>"$work/include"
    mapfile -t kept <"$work/include"
    "ntl_exclude_$(ntl_backend)" "$work"
    while IFS= read -r pattern; do
        while IFS= read -r path; do ntl_exclude_delete "$path" "${kept[@]}"; done < <(compgen -G "$pattern" || true)
    done <"$work/exclude"
    rm -rf -- "${work:?}"
}

# ntl_exclude_delete CHEMIN MOTIF… : efface un élément, sauf ce que désignent les motifs gardés.
ntl_exclude_delete() {
    local path=$1 file pattern below=
    shift
    for pattern in "$@"; do
        # shellcheck disable=SC2053
        if [[ $path == $pattern || $path == $pattern/* ]]; then return 0; fi
        # Un motif gardé peut désigner un élément de ce dossier.
        if [[ $pattern == "$path"/* ]]; then below=1; fi
    done
    if [ -z "$below" ] || [ ! -d "$path" ]; then rm -rf --one-file-system -- "${path:?}"; return 0; fi
    while IFS= read -r file; do
        # shellcheck disable=SC2053
        for pattern in "$@"; do if [[ $file == $pattern || $file == $pattern/* ]]; then continue 2; fi; done
        rm -f -- "${file:?}"
    done < <(find "$path" ! -type d)
    find "$path" -depth -type d -empty -delete
}

ntl_exclude_debian() {
    {
        while IFS= read -r path; do printf 'path-exclude=%s\npath-exclude=%s/*\n' "$path" "$path"; done <"$1/exclude"
        while IFS= read -r path; do printf 'path-include=%s\npath-include=%s/*\n' "$path" "$path"; done <"$1/include"
    } | ntl_store /etc/dpkg/dpkg.cfg.d/ntlike
}

# rpm refuse des chemins exacts seulement : ceux que les motifs désignent aujourd'hui.
ntl_exclude_rpm() {
    local paths=() path pattern languages
    while IFS= read -r pattern; do
        while IFS= read -r path; do
            # shellcheck disable=SC2053
            for pattern in "${kept[@]}"; do if [[ $path == $pattern || $pattern == "$path"/* ]]; then continue 2; fi; done
            paths+=("$path")
        done < <(case $pattern in *[*?[]*) compgen -G "$pattern" || true ;; *) printf '%s\n' "$pattern" ;; esac)
    done <"$1/exclude"
    {
        [ "${#paths[@]}" -eq 0 ] || printf '%%_netsharedpath %s\n' "$(ntl_joined : "${paths[@]}")"
        if grep -qx /usr/share/doc "$1/exclude"; then echo '%_excludedocs 1'; fi
        if grep -q '{l}' "$1/request"; then languages=$(tr '\n' ':' <"$1/languages"); printf '%%_install_langs %s\n' "${languages%:}"; fi
    } | ntl_store /etc/rpm/macros.ntlike
}

ntl_exclude_arch() {
    local lines=() path
    while IFS= read -r path; do lines+=("NoExtract = ${path#/} ${path#/}/*"); done <"$1/exclude"
    while IFS= read -r path; do lines+=("NoExtract = !${path#/} !${path#/}/*"); done <"$1/include"
    ntl_section_add /etc/pacman.conf options fichiers "${lines[@]}"
}

# ---- Langues

# ntl_languages_add GENRE LANGUE… : traductions de ce qui est installé ; « full » y ajoute dictionnaires et pages de manuel, « system » non.
ntl_languages_add() {
    local full code short country pair work kind names name found=() told
    ntl_packages_refresh
    work=$(mktemp -d)
    : >"$work/full"
    while [ $# -gt 1 ]; do
        full=''; [ "$1" != full ] || full=1
        code=${2%%[.@]*}; code=${code//-/_}
        shift 2
        short=${code%%_*}; short=${short,,}
        country=${code##*_}; country=${country,,}
        # Le chinois s'écrit de deux façons : sans pays, il est simplifié.
        case $short:$country in zh:zh | zh:hans) country=cn ;; zh:hant) country=tw ;; esac
        if [ "$country" = "$short" ] && [[ $code != *_* ]]; then country=''; fi
        pair=$short${country:+_${country^^}}
        [ -z "$full" ] || printf '%s\n' "$pair" >>"$work/full"
        "ntl_languages_$NTL_FAMILY" | sed "s/^/$pair /" >>"$work/wanted"
        [ "$NTL_FAMILY" != suse ] || ntl_zypper addlocale "$pair" || ntl_warn "Traductions non ajoutées : $pair"
    done
    [ "$NTL_FAMILY" != suse ] || ntl_zypper install-new-recommends --auto-agree-with-licenses || true
    ntl_packages_known < <(cut -d ' ' -f 3- "$work/wanted" | tr ' ' '\n' | grep . | LC_ALL=C sort -u) >"$work/known"
    # Chaque ligne : langue, genre, puis des noms du plus précis au plus général ; le premier que les dépôts connaissent est pris.
    while read -r pair kind names; do
        for name in $names; do
            if ! grep -qxF -- "$name" "$work/known"; then continue; fi
            found+=("$name")
            [ "$kind" != text ] || printf '%s\n' "$pair" >>"$work/translated"
            break
        done
    done <"$work/wanted"
    [ "${#found[@]}" -eq 0 ] || ntl_languages_install "${found[@]}"
    : >>"$work/translated"
    while read -r pair; do
        # L'anglais est la langue d'origine.
        case $pair in en | en_*) continue ;; esac
        told=''
        if [ "$NTL_FAMILY" = suse ]; then ! ntl_languages_known_suse "$pair" || told=1; fi
        [ -n "$told" ] || grep -qxF -- "$pair" "$work/translated" || ntl_warn "Aucune traduction trouvée : $pair"
    done < <(sort -u "$work/full")
    rm -rf -- "${work:?}"
}

# ntl_languages_names GENRE SÉPARATEUR PRÉFIXE… : une ligne pour chaque préfixe, « text » pour une traduction, « word » pour le reste.
ntl_languages_names() {
    local kind=$1 mark=$2 prefix end ends=()
    shift 2
    [ -z "$country" ] || ends+=("$short$mark$country")
    case $short:$country in
        zh:tw | zh:hk | zh:mo) ends+=("zh${mark}hant" "zh${mark}tw") ;;
        zh:*) ends+=("zh${mark}hans" "zh${mark}cn") ;;
    esac
    ends+=("$short")
    # Pays pris quand rien n'existe pour la langue seule ; les mots du Portugal ne sont pas ceux du Brésil.
    case $short:$country in
        en:*) ends+=("en${mark}us") ;;
        sv:*) ends+=("sv${mark}se") ;;
        zh:* | pt:?*) ;;
        *) ends+=("$short$mark$short") ;;
    esac
    for prefix in "$@"; do
        printf '%s' "$kind"
        for end in "${ends[@]}"; do printf ' %s-%s' "$prefix" "$end"; done
        echo
    done
}

# Un complément suit le logiciel installé ; « full » le prend dans tous les cas.
ntl_languages_wants() { [ -n "$full" ] || ntl_installed "$1"; }

ntl_languages_debian() {
    local name
    echo 'word locales'
    ntl_languages_names text - language-pack
    if [ -n "$full" ]; then printf 'text'; for name in $(ntl_language_name "$short" "$country"); do printf ' task-%s' "$name"; done; echo; fi
    if ntl_languages_wants manpages; then ntl_languages_names word - manpages; fi
    if ntl_languages_wants hunspell-en-us; then ntl_languages_names word - hunspell; fi
    if ntl_installed gnome-shell; then ntl_languages_names text - language-pack-gnome gnome-user-docs; fi
    if ntl_installed plasma-workspace; then ntl_languages_names text - language-pack-kde kde-l10n; fi
    if ntl_installed libreoffice-common; then ntl_languages_names text - libreoffice-l10n libreoffice-help; fi
    if ntl_installed firefox-esr; then ntl_languages_names text - firefox-esr-l10n; fi
    if ntl_installed thunderbird; then ntl_languages_names text - thunderbird-l10n thunderbird-locale; fi
    if ntl_has check-language-support; then
        for name in $(check-language-support -l "$pair" 2>/dev/null || true); do printf 'word %s\n' "$name"; done
    fi
}

ntl_languages_redhat() {
    printf 'text langpacks-%s langpacks-%s\n' "$pair" "$short"
    printf 'word glibc-langpack-%s\n' "$short"
}

ntl_languages_suse() {
    echo 'word glibc-locale'
    if ntl_languages_wants hunspell; then printf 'word myspell-%s myspell-%s hunspell-%s\n' "$pair" "$short" "$short"; fi
}

ntl_languages_arch() {
    local name
    if ntl_languages_wants man-pages; then ntl_languages_names text _ man-pages; fi
    if ntl_languages_wants hunspell; then ntl_languages_names word _ hunspell; fi
    for name in firefox thunderbird; do if ntl_installed "$name"; then ntl_languages_names text - "$name-i18n"; fi; done
    for name in libreoffice-fresh libreoffice-still; do if ntl_installed "$name"; then ntl_languages_names text - "$name"; fi; done
}

# Vrai si les dépôts ont des paquets pour cette langue.
ntl_languages_known_suse() {
    zypper -q --non-interactive --no-refresh locales --packages "$1" "${1%%_*}" 2>/dev/null | ntl_awk '/^-+[+]/ { rows = 1; next } /^[ \t]*$/ { rows = 0 } rows { found = 1 } END { exit !found }'
}

ntl_languages_install() {
    case $NTL_FAMILY in
        debian) apt-get -y -q install "$@" ;;
        redhat) ntl_dnf install "$@" ;;
        suse) ntl_zypper install --auto-agree-with-licenses "$@" ;;
        arch) ntl_pacman_add -S --needed "$@" ;;
    esac
}

# Noms anglais d'une langue, pour les tâches de Debian.
ntl_language_name() {
    case $1:$2 in pt:br) echo brazilian-portuguese; return 0 ;; zh:tw | zh:hk | zh:mo) echo chinese-t; return 0 ;; zh:*) echo chinese-s; return 0 ;; en:gb) echo british-english ;; esac
    case $1 in
        ar) echo arabic ;; bg) echo bulgarian ;; ca) echo catalan ;; cs) echo czech ;; da) echo danish ;; de) echo german ;; el) echo greek ;; en) echo english ;; es) echo spanish ;;
        eu) echo basque ;; fi) echo finnish ;; fr) echo french ;; he) echo hebrew ;; hu) echo hungarian ;; it) echo italian ;; ja) echo japanese ;; ko) echo korean ;;
        nl) echo dutch ;; nb | no) echo norwegian ;; pl) echo polish ;; pt) echo portuguese ;; ro) echo romanian ;; ru) echo russian ;; sk) echo slovak ;;
        sl) echo slovenian ;; sv) echo swedish ;; tr) echo turkish ;; uk) echo ukrainian ;; vi) echo vietnamese ;; *) echo "$1" ;;
    esac
}

# Lit des noms triés, un par ligne, et rend ceux que les dépôts ou le système connaissent.
ntl_packages_known() {
    local name names=()
    mapfile -t names
    [ "${#names[@]}" -gt 0 ] || return 0
    case $NTL_FAMILY in
        debian) apt-cache pkgnames | LC_ALL=C sort -u | grep -xF -f <(ntl_lines "${names[@]}") | while IFS= read -r name; do if apt-cache show --no-all-versions "$name" >/dev/null 2>&1; then printf '%s\n' "$name"; fi; done || true ;;
        redhat) { ntl_dnf -q repoquery --qf '%{name}\n' "${names[@]}" || true; for name in "${names[@]}"; do if rpm -q --quiet "$name"; then printf '%s\n' "$name"; fi; done; } | grep . | sort -u || true ;;
        suse) for name in "${names[@]}"; do if zypper -q --non-interactive --no-refresh search --match-exact "$name" >/dev/null 2>&1; then printf '%s\n' "$name"; fi; done ;;
        arch) for name in "${names[@]}"; do if pacman -Si "$name" >/dev/null 2>&1; then printf '%s\n' "$name"; fi; done ;;
    esac
}

# ---- Mises à jour faites seules par le poste

# ntl_updates_automatic none|security|all
ntl_updates_automatic() {
    case $NTL_FAMILY in
        debian) ntl_updates_debian "$1" ;;
        redhat) ntl_updates_redhat "$1" ;;
        suse)
            if [ "$NTL_ID" = opensuse-tumbleweed ]; then
                [ "$1" != security ] || ntl_warn "Tumbleweed ne distingue pas les correctifs de sécurité : tout sera mis à jour."
                ntl_updates_timer "$1" 'zypper --non-interactive dist-upgrade --auto-agree-with-licenses' 'zypper --non-interactive dist-upgrade --auto-agree-with-licenses'
            else
                ntl_updates_timer "$1" 'zypper --non-interactive patch --auto-agree-with-licenses --category security' 'zypper --non-interactive update --auto-agree-with-licenses'
            fi ;;
        arch)
            [ "$1" != security ] || ntl_warn "Arch ne distingue pas les correctifs de sécurité : tout sera mis à jour."
            ntl_updates_timer "$1" 'pacman -Syu --noconfirm' 'pacman -Syu --noconfirm' ;;
    esac
}

ntl_updates_debian() {
    local file=/etc/apt/apt.conf.d/60ntlike-updates
    if [ "$1" = none ]; then
        printf 'APT::Periodic::Update-Package-Lists "0";\nAPT::Periodic::Download-Upgradeable-Packages "0";\nAPT::Periodic::Unattended-Upgrade "0";\n' | ntl_store "$file"
        return 0
    fi
    if ! ntl_installed unattended-upgrades; then ntl_apt_update; apt-get -y -q install unattended-upgrades; fi
    {
        printf 'APT::Periodic::Update-Package-Lists "1";\nAPT::Periodic::Unattended-Upgrade "1";\n#clear Unattended-Upgrade::Allowed-Origins;\n#clear Unattended-Upgrade::Origins-Pattern;\n'
        # shellcheck disable=SC2016
        if [ "$1" = all ]; then printf 'Unattended-Upgrade::Origins-Pattern { "origin=*"; };\n'
        else printf 'Unattended-Upgrade::Origins-Pattern { "origin=*,archive=*-security"; "origin=*,codename=*-security"; "origin=Debian,label=Debian-Security"; "origin=UbuntuESM*"; };\n'; fi
    } | ntl_store "$file"
    systemctl enable apt-daily.timer apt-daily-upgrade.timer >/dev/null 2>&1 || true
}

ntl_updates_redhat() {
    local package=dnf-automatic timer=dnf-automatic.timer file=/etc/dnf/automatic.conf
    if [ -x /usr/bin/dnf5 ]; then package=dnf5-plugin-automatic timer=dnf5-automatic.timer; fi
    if [ "$1" = none ]; then
        for timer in dnf-automatic.timer dnf-automatic-install.timer dnf5-automatic.timer dnf-makecache.timer; do systemctl disable "$timer" >/dev/null 2>&1 || true; done
        return 0
    fi
    ntl_installed "$package" || ntl_dnf install "$package"
    printf '[commands]\nupgrade_type = %s\ndownload_updates = yes\napply_updates = yes\n\n[emitters]\nemit_via = stdio\n' "$([ "$1" = security ] && echo security || echo default)" | ntl_store "$file"
    systemctl enable "$timer"
}

# ntl_updates_timer CHOIX COMMANDE_SÉCURITÉ COMMANDE_TOUT : distributions sans service de mise à jour.
ntl_updates_timer() {
    local command=$3 unit=/etc/systemd/system/ntlike-updates
    if [ "$1" = none ]; then
        systemctl disable ntlike-updates.timer >/dev/null 2>&1 || true
        rm -f "${unit:?}.service" "$unit.timer"
        return 0
    fi
    [ "$1" != security ] || command=$2
    printf '[Unit]\nDescription=Mises à jour automatiques\nWants=network-online.target\nAfter=network-online.target\n\n[Service]\nType=oneshot\nExecStart=/usr/bin/%s\n' "$command" | ntl_store "$unit.service"
    printf '[Unit]\nDescription=Mises à jour automatiques\n\n[Timer]\nOnCalendar=daily\nRandomizedDelaySec=4h\nPersistent=true\n\n[Install]\nWantedBy=timers.target\n' | ntl_store "$unit.timer"
    systemctl enable ntlike-updates.timer
}
