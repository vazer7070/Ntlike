# Paquets que les dépôts de l'image proposent : liste pour la recherche, contrôle des noms demandés.

# ntl_packages_index : lit les dépôts et laisse leur liste à ntl_index. zypper n'en donne pas la taille : ses fichiers sont lus par la machine qui
# construit.
ntl_packages_index() {
    ntl_packages_refresh
    [ "$NTL_FAMILY" = suse ] || ntl_packages_list >"$NTL_DIR/outputs/index"
}

# ntl_packages_list : une ligne « nom<TAB>version<TAB>section ou dépôt<TAB>octets installés<TAB>résumé » par paquet, puis « =nom » pour ce qu'un
# paquet fournit sous un autre nom et « =nom:architecture » pour ceux d'une autre architecture que l'image accepte. Les dépôts doivent avoir été lus. SUSE : voir ntl_index_rpm, sur la machine qui construit.
ntl_packages_list() {
    case $NTL_FAMILY in
        debian) apt-cache dumpavail | ntl_list_debian "$(dpkg --print-architecture)" ;;
        redhat)
            local arch tab=$'\t'
            arch=$(rpm -E '%{_arch}')
            ntl_dnf -q repoquery --latest-limit=1 --arch "$arch,noarch" --qf "%{name}$tab%{evr}$tab%{repoid}$tab%{installsize}$tab%{summary}\\n" | grep "$tab"
            ntl_dnf -q repoquery --latest-limit=1 --arch "$arch,noarch" --qf '%{provides}\n' | ntl_list_provides ;;
        arch) LC_ALL=C pacman -Si | ntl_list_arch ;;
        *) ntl_fail "Gestionnaire de paquets inconnu." ;;
    esac
}

ntl_list_debian() {
    ntl_awk -v native="$1" '
        function flush(   i, count, names, virtual) {
            if (name != "" && (arch == native || arch == "all" || arch == "")) {
                printf "%s\t%s\t%s\t%.0f\t%s\n", name, version, section, size * 1024, summary
                count = split(provides, names, /, */)
                for (i = 1; i <= count; i++) { virtual = names[i]; sub(/[ (:].*/, "", virtual); if (virtual != "") print "=" virtual }
            } else if (name != "") print "=" name ":" arch
            name = version = section = summary = provides = arch = ""; size = 0
        }
        /^$/ { flush(); next }
        /^Package: / { name = $2; next }
        /^Version: / { version = $2; next }
        /^Section: / { section = $2; next }
        /^Architecture: / { arch = $2; next }
        /^Installed-Size: / { size = $2; next }
        /^Provides: / { provides = substr($0, 11); next }
        /^Description(-en)?: / { summary = substr($0, index($0, ": ") + 2); gsub(/\t/, " ", summary) }
        END { flush() }'
}

# Noms simples, sans fichier, bibliothèque ni capacité entre parenthèses.
ntl_list_provides() { ntl_awk '$1 ~ /^[A-Za-z0-9][A-Za-z0-9+._-]*$/ { print "=" $1 }'; }

ntl_list_arch() {
    ntl_awk '
        function flush(   i) {
            if (name != "") printf "%s\t%s\t%s\t%.0f\t%s\n", name, version, repository, size, summary
            name = version = repository = summary = ""; size = 0
        }
        function value() { return substr($0, index($0, " : ") + 3) }
        function names(   i, count, list) {
            count = split(value(), list, / +/)
            for (i = 1; i <= count; i++) { sub(/[<>=].*/, "", list[i]); if (list[i] != "" && list[i] != "None" && list[i] !~ /\.so/) print "=" list[i] }
        }
        /^Repository  *:/ { flush(); repository = value(); next }
        /^Name  *:/ { name = value(); next }
        /^Version  *:/ { version = value(); next }
        /^Description  *:/ { summary = value(); gsub(/\t/, " ", summary); next }
        /^(Provides|Groups)  *:/ { names(); next }
        /^Installed Size  *:/ { split(value(), part, " "); size = part[1] * (part[2] == "KiB" ? 1024 : part[2] == "MiB" ? 1048576 : part[2] == "GiB" ? 1073741824 : 1) }
        END { flush() }'
}

# ---- Contrôle des noms, avant les longues étapes

# ntl_packages_verify GENRE NOM… : « package NOM » arrête la construction s'il est inconnu, « optional NOM » avertit. Tous sont dits à la fois.
ntl_packages_verify() {
    local work name kind names=() missing=() doubtful=()
    work=$(mktemp -d)
    ntl_pairs "$@" >"$work/request"
    ntl_values package "$work/request" >"$work/names"
    ntl_values optional "$work/request" >>"$work/names"
    mapfile -t names <"$work/names"
    ntl_packages_architectures "${names[@]}"
    ntl_packages_refresh
    ntl_verify_names <"$work/names" | LC_ALL=C sort -u >"$work/plain"
    ntl_awk -F '\t' '{ print $2 }' "$work/plain" | LC_ALL=C sort -u >"$work/wanted"
    "ntl_verify_$NTL_FAMILY" "$work" <"$work/wanted" | LC_ALL=C sort -u >"$work/unknown"
    while IFS=$'\t' read -r kind name; do
        if ! ntl_awk -F '\t' -v name="$name" 'NR == FNR { unknown[$0]; next } $1 == name { found = $2 in unknown } END { exit !found }' "$work/unknown" "$work/plain"; then continue; fi
        if [ "$kind" = package ]; then missing+=("$name"); else doubtful+=("$name"); fi
    done <"$work/request"
    [ "$NTL_FAMILY" != debian ] || ntl_verify_virtual "$work"
    rm -rf -- "${work:?}"
    [ "${#doubtful[@]}" -eq 0 ] || ntl_warn "Introuvables dans les dépôts : ${doubtful[*]}"
    [ "${#missing[@]}" -eq 0 ] || ntl_fail "Introuvables dans les dépôts : ${missing[*]}"
}

# apt refuse un nom que plusieurs paquets fournissent (mail-transport-agent) : les paquets à choisir sont dits ici, pas après les longues étapes.
ntl_verify_virtual() {
    local name choices
    ntl_values package "$1/request" | ntl_verify_names | ntl_awk -F '\t' '$2 !~ /:/ { print $2 }' | LC_ALL=C sort -u >"$1/wanted"
    LC_ALL=C comm -23 "$1/wanted" <({ cat "$1/unknown"; apt-cache pkgnames; } | LC_ALL=C sort -u) >"$1/virtual"
    while IFS= read -r name; do
        choices=$(apt-cache showpkg "$name" | sed '1,/^Reverse Provides:/d; s/[ :].*//; /^$/d' | sort -u | paste -sd ' ') || choices=''
        [[ $choices != *' '* ]] || missing+=("$name (à choisir : $choices)")
    done <"$1/virtual"
}

# « demande<TAB>nom » pour ce qui désigne un seul paquet : ni groupe, ni tâche, ni motif, ni fichier.
ntl_verify_names() {
    local name plain native=''
    if [ "$NTL_FAMILY" = debian ]; then native=$(dpkg --print-architecture); fi
    while IFS= read -r name; do
        case $name in @* | /* | *^ | *[*?[]*) continue ;; esac
        plain=${name%%[=<>]*}
        case $NTL_FAMILY in
            debian)
                plain=${plain%%/*}
                case ${plain#*:} in "$plain" | any | all | native | "$native") plain=${plain%%:*} ;; esac ;;
            redhat) plain=${plain%%/*} ;;
            suse) case $plain in pattern:* | patch:* | product:*) continue ;; esac; plain=${plain##*:} ;;
            arch) plain=${plain##*/} ;;
        esac
        printf '%s\t%s\n' "$name" "$plain"
    done
}

# Lisent les noms et rendent les inconnus.
ntl_verify_debian() {
    { apt-cache pkgnames; apt-cache dumpavail | ntl_list_debian "$(dpkg --print-architecture)" | sed -n 's/^=//p'; } >"$1/known"
    ntl_awk 'NR == FNR { known[$0]; next } !($0 in known)' "$1/known" -
}

ntl_verify_redhat() {
    local name names=()
    mapfile -t names
    [ "${#names[@]}" -gt 0 ] || return 0
    { ntl_dnf -q repoquery --qf '%{name}\n' "${names[@]}" || true; rpm -qa --qf '%{NAME}\n'; } >"$1/known"
    for name in "${names[@]}"; do
        if grep -qxF -- "$name" "$1/known"; then continue; fi
        # « nom-version », « nom.architecture », nom fourni par un autre paquet.
        [ -n "$(ntl_dnf -q repoquery --qf '%{name}\n' "$name" 2>/dev/null || true; ntl_dnf -q repoquery --qf '%{name}\n' --whatprovides "$name" 2>/dev/null || true)" ] || printf '%s\n' "$name"
    done
}

ntl_verify_suse() {
    local name names=() options=(--non-interactive --no-refresh -q)
    [ "$NTL_MOMENT" != image ] || options+=(--cache-dir "$NTL_PACKAGE_CACHE/zypp")
    mapfile -t names
    [ "${#names[@]}" -gt 0 ] || return 0
    # Tous les noms de paquets d'un coup ; un à un pour ceux qui restent, fournis par un autre paquet.
    { LC_ALL=C zypper "${options[@]}" search --match-exact "${names[@]}" 2>/dev/null </dev/null || true; } | ntl_awk -F ' *[|] *' '{ print $2 }' >"$1/known"
    for name in "${names[@]}"; do
        if grep -xF -- "$name" "$1/known" >/dev/null; then continue; fi
        # Un autre dépôt illisible donne un code d'erreur même quand le paquet est trouvé.
        grep -q ' | ' <<<"$(zypper "${options[@]}" search --match-exact --provides "$name" 2>/dev/null </dev/null)" || printf '%s\n' "$name"
    done
}

ntl_verify_arch() {
    local name
    while IFS= read -r name; do
        if ! pacman -Sg "$name" >/dev/null 2>&1 && ! pacman -Sddp --print-format '%n' "$name" >/dev/null 2>&1; then printf '%s\n' "$name"; fi
    done
}
