# Paquets : retrait, ajout, mise à jour, retenue. Chaque fonction accepte les quatre familles.

# Programmes dont les étapes ont besoin : leur retrait attend la fin.
NTL_BASE_PACKAGES='bash bash-sh dash coreutils coreutils-from-uutils rust-coreutils coreutils-single coreutils-systemd grep sed gawk mawk findutils util-linux tar gzip xz
    dpkg apt debconf perl-base dnf dnf5 yum rpm zypper libzypp pacman systemd passwd login shadow shadow-utils sudo ca-certificates locales glibc libc6 libc-bin filesystem base-files'

# Vrai si tous les programmes existent.
ntl_has() { while [ $# -gt 0 ]; do command -v "$1" >/dev/null || return 1; shift; done; }

ntl_lines() { [ $# -eq 0 ] || printf '%s\n' "$@"; }

# Suite « genre valeur genre valeur… » en lignes « genre<TAB>valeur ».
ntl_pairs() { while [ $# -gt 1 ]; do printf '%s\t%s\n' "$1" "$2"; shift 2; done; }

# Valeurs d'un genre, une par ligne, dans un fichier « genre<TAB>valeur… ».
ntl_values() { ntl_awk -F '\t' -v kind="$1" '$1 == kind { print $2 }' "$2"; }

# Compte les lignes de l'entrée qui répondent au motif : progression sur un total. Le reste passe au journal, sauf les attentes de services
# qui ne tournent pas ici.
ntl_count_progress() {
    ntl_awk -v total="$1" -v pattern="$2" '/^(Running in chroot, ignoring|Waiting until unit)/ { next } { print } $0 ~ pattern && total > 0 { if (++n > total) n = total; percent = int(n * 100 / total); if (percent != last) print "##ntlike progress " percent; last = percent }'
}

# Activations de services dont l'unité est partie.
ntl_links_clean() { find /etc/systemd/system -xtype l -path '*.wants/*' -delete 2>/dev/null || true; }

# ---- Retrait

# ntl_packages_remove GENRE VALEUR… : « remove MOTIF », « group MOTIF », « alone MOTIF », « keep MOTIF », « language CODE », « unused no »,
# « configuration keep », « last yes » (les paquets de base attendent ntl_packages_remove_last). Rien d'autre que l'effet calculé ne part.
ntl_packages_remove() {
    local work name
    work=$(mktemp -d)
    ntl_pairs "$@" >"$work/request"
    ntl_packages_table >"$work/table"
    ntl_packages_effect "$work/table" <"$work/request" >"$work/effect"
    ntl_values absent "$work/effect" >"$work/absent"
    while IFS= read -r name; do ntl_warn "Paquet absent : $name"; ntl_report components notFound "$name"; done <"$work/absent"
    # shellcheck disable=SC2086
    ntl_lines $NTL_BASE_PACKAGES >"$work/base"
    if ntl_reaches_base "$work/effect" "$work/base"; then
        if grep -q '^last	yes$' "$work/request"; then ntl_postpone_base "$work"; else ntl_warn "Des paquets de base partent avec cette demande."; fi
    fi
    ntl_apply_effect "$work"
    rm -rf -- "${work:?}"
}

# Retraits que ntl_packages_remove a remis à la fin, notés hors de /var/lib/ntlike : les étapes du premier démarrage le vident entre-temps.
ntl_packages_remove_last() {
    local work request=/var/lib/ntlike-build/packages-last
    [ -s "$request" ] || return 0
    work=$(mktemp -d)
    mv -- "$request" "$work/request"
    rmdir /var/lib/ntlike-build 2>/dev/null || true
    ntl_packages_table >"$work/table"
    ntl_packages_effect "$work/table" <"$work/request" >"$work/effect"
    ntl_apply_effect "$work"
    rm -rf -- "${work:?}" 2>/dev/null || true
}

# ntl_packages_remember : note les paquets de l'image finie ; ntl_packages_remove_again y reconnaît ceux que l'installeur a ajoutés.
NTL_PACKAGES=/var/lib/ntlike-packages
ntl_packages_remember() { ntl_packages_table | cut -f 1 | LC_ALL=C sort >"$NTL_PACKAGES"; }

# ntl_packages_remove_again GENRE VALEUR… : mots de ntl_packages_remove. L'installeur d'Ubuntu pose le noyau avec ses en-têtes, ses
# microprogrammes et ses outils : ceux que le preset retire repartent. Reste ce dont le démarrage a besoin, et ce que l'installeur a demandé par
# son nom (chiffrement, SSH, langue) avec ce qui le sert : apt ne le marque pas « automatique ».
ntl_packages_remove_again() {
    local work
    if [ ! -e "$NTL_PACKAGES" ]; then return 0; fi
    work=$(mktemp -d)
    mv -- "$NTL_PACKAGES" "$work/image"
    ntl_pairs "$@" >"$work/all"
    ntl_packages_table >"$work/table"
    ntl_packages_effect "$work/table" <"$work/all" >"$work/effect"
    ntl_awk -F '\t' '
        FILENAME == ARGV[1] { image[$1] = 1; next }
        FILENAME == ARGV[2] {
            if ($1 in image) next
            added[$1] = $5
            if ($1 ~ /^(linux-(image|modules)-[0-9]|grub|shim)/ || ($1 !~ /^linux-/ && $2 !~ /a/)) line[++tail] = $1
            next
        }
        $1 == "asked" || $1 == "alone" { row[++rows] = $2; verb[$2] = $1 == "asked" ? "remove" : "alone" }
        END {
            for (head = 1; head <= tail; head++) if (!(line[head] in needed)) {
                needed[line[head]] = 1
                n = split(added[line[head]], items, /[,|]/)
                for (i = 1; i <= n; i++) if (items[i] in added) line[++tail] = items[i]
            }
            for (i = 1; i <= rows; i++) if (row[i] in added && !(row[i] in needed)) print verb[row[i]] "\t" row[i]
        }' "$work/image" "$work/table" "$work/effect" >"$work/again"
    if [ -s "$work/again" ]; then
        { grep -E '^(keep|unused|configuration)	' "$work/all" || true; cat -- "$work/again"; } >"$work/request"
        ntl_packages_effect "$work/table" <"$work/request" >"$work/effect"
        ntl_apply_effect "$work"
    fi
    rm -rf -- "${work:?}"
}

ntl_reaches_base() { ntl_awk -F '\t' 'NR == FNR { base[$1] = 1; next } $1 != "idle" && $1 != "absent" && $2 in base { found = 1 } END { exit !found }' "$2" "$1"; }

# Sépare la demande : ce qui n'emporte aucun paquet de base part maintenant, le reste est noté pour la fin.
ntl_postpone_base() {
    local work=$1 kind name
    grep -E '^(keep|language|unused|configuration)	' "$work/request" >"$work/options" || true
    cp -- "$work/options" "$work/now"
    cp -- "$work/options" "$work/later"
    ntl_awk -F '\t' '$1 == "asked" { print "remove\t" $2 } $1 == "alone" { print "alone\t" $2 }' "$work/effect" >"$work/asked"
    while IFS=$'\t' read -r kind name; do
        { cat -- "$work/options"; printf '%s\t%s\n' "$kind" "$name"; } | ntl_packages_effect "$work/table" >"$work/one"
        if ntl_reaches_base "$work/one" "$work/base"; then printf '%s\t%s\n' "$kind" "$name" >>"$work/later"; else printf '%s\t%s\n' "$kind" "$name" >>"$work/now"; fi
    done <"$work/asked"
    ntl_packages_effect "$work/table" <"$work/now" >"$work/effect"
    if ntl_reaches_base "$work/effect" "$work/base"; then
        cat -- "$work/options" "$work/asked" >"$work/later"
        cp -- "$work/options" "$work/now"
        ntl_packages_effect "$work/table" <"$work/now" >"$work/effect"
    fi
    mkdir -p /var/lib/ntlike-build
    cp -- "$work/later" /var/lib/ntlike-build/packages-last
    ntl_warn "Retrait remis à la fin, des paquets de base en dépendent : $(sed -nE 's/^(remove|alone)\t//p' "$work/later" | tr '\n' ' ')"
    cp -- "$work/now" "$work/request"
}

# ntl_removal_report EFFET [TABLE] : une ligne du rapport par paquet ; ceux que TABLE contient encore ont été refusés par le gestionnaire.
ntl_removal_report() {
    ntl_awk -F '\t' '
        BEGIN { detail["asked"] = detail["alone"] = ""; detail["dependent"] = "dépendant d\47un paquet retiré"; detail["unused"] = "devenu inutile" }
        FILENAME == ARGV[2] { here[$1] = 1; next }
        $1 in detail { effect[++n] = $2; kind[n] = $1 }
        END {
            for (i = 1; i <= n; i++) {
                status = kind[i] != "alone" && effect[i] in here ? "refused" : "removed"
                printf "##ntlike report {\"section\":\"components\",\"status\":\"%s\",\"name\":\"%s\"%s}\n", status, effect[i], detail[kind[i]] == "" ? "" : ",\"detail\":\"" detail[kind[i]] "\""
            }
        }' "$@"
}

# Retire la liste de DOSSIER/effect, sans solveur : le gestionnaire pourrait refuser ou installer un remplaçant.
ntl_apply_effect() {
    local work=$1 kind label text report list=() alone=() idle=()
    for kind in 'asked Demandés' 'dependent Dépendants' 'unused Inutiles' 'alone Seuls'; do
        label=${kind#* } kind=${kind%% *}
        text=$(ntl_values "$kind" "$work/effect" | tr '\n' ' ')
        [ -z "$text" ] || printf '%s : %s\n' "$label" "$text"
    done
    report=$(ntl_removal_report "$work/effect")
    mapfile -t list < <(ntl_awk -F '\t' '$1 == "asked" || $1 == "dependent" || $1 == "unused" { print $2 }' "$work/effect")
    mapfile -t alone < <(ntl_values alone "$work/effect")
    [ $((${#list[@]} + ${#alone[@]})) -gt 0 ] || return 0
    ntl_values idle "$work/effect" | LC_ALL=C sort >"$work/before"
    NTL_KEEP_CONFIGURATION=$(ntl_values configuration "$work/request")
    if [ "${#list[@]}" -gt 0 ]; then "ntl_remove_$(ntl_backend)" "${list[@]}"; fi
    if [ "${#alone[@]}" -gt 0 ]; then "ntl_empty_$(ntl_backend)" "${alone[@]}"; fi
    # Un retrait des outils eux-mêmes ne laisse plus de quoi vérifier la suite.
    if ! ntl_has awk grep sort comm cat || ! ntl_packages_table >"$work/table" 2>/dev/null; then printf '%s\n' "$report"; return 0; fi
    ntl_links_clean
    ntl_removal_report "$work/effect" "$work/table"
    # Sans la liste des paquets de base, que le gestionnaire ne connaît pas : sudo, venu avec un métapaquet, partirait au prochain nettoyage.
    NTL_BASE_PACKAGES='' ntl_packages_effect "$work/table" </dev/null >"$work/after"
    # Le métapaquet du noyau aussi : apt l'emporterait au prochain nettoyage, et le noyau n'aurait plus de mises à jour.
    mapfile -t idle < <(
        ntl_values idle "$work/after" | LC_ALL=C sort | LC_ALL=C comm -13 "$work/before" -
        ntl_awk -F '\t' '$2 ~ /a/ && $1 ~ /^linux-image-[a-z][a-z0-9.-]*$/ { print $1 }' "$work/table"
    )
    if [ "${#idle[@]}" -gt 0 ]; then ntl_packages_wanted "${idle[@]}"; fi
    # Ce que le gestionnaire a refusé de retirer ne compte pas.
    ntl_awk -F '\t' 'NR == FNR { here[$1] = 1; next } $1 == "alone" || ($1 != "idle" && $1 != "absent" && !($2 in here)) { n++; size += $3 }
        END { printf "%d paquets retirés, %.1f Mo\n", n, size / 1e6 }' "$work/table" "$work/effect"
}

ntl_backend() { case $NTL_FAMILY in redhat | suse) printf rpm ;; *) printf '%s' "$NTL_FAMILY" ;; esac; }

# Marque des paquets comme demandés : le prochain nettoyage du poste ne les emportera pas.
ntl_packages_wanted() {
    case $NTL_FAMILY in
        debian) if ntl_has apt-mark; then apt-mark manual "$@" >/dev/null || true; fi ;;
        redhat)
            if [ -x /usr/bin/dnf5 ]; then dnf5 -y mark user --skip-unavailable "$@" >/dev/null 2>&1 || true
            elif ntl_has dnf; then dnf -y -q mark install "$@" >/dev/null 2>&1 || true; fi ;;
        suse)
            if [ -e /var/lib/zypp/AutoInstalled ]; then
                ntl_lines "$@" | ntl_awk 'NR == FNR { wanted[$0] = 1; next } !($0 in wanted)' - /var/lib/zypp/AutoInstalled >/var/lib/zypp/AutoInstalled.new
                cat /var/lib/zypp/AutoInstalled.new >/var/lib/zypp/AutoInstalled
                rm -f /var/lib/zypp/AutoInstalled.new
            fi ;;
        arch) pacman -D --asexplicit "$@" >/dev/null || true ;;
    esac
}

# ntl_dpkg OPTIONS… : l'effet est déjà calculé, dépendances comprises : un paquet retiré seul ne retient pas ceux dont il dépend. sudo refuse de
# partir sans mot de passe root, sauf demande expresse.
ntl_dpkg() {
    local protected=()
    # Option inconnue avant dpkg 1.20.1 (Ubuntu 20.04) ; dpkg s'arrête sur une option qu'il ne connaît pas.
    case $(dpkg --force-help 2>/dev/null) in *remove-protected*) protected=(--force-remove-protected) ;; esac
    SUDO_FORCE_REMOVE=yes dpkg --force-depends --force-bad-path --force-remove-essential "${protected[@]}" --force-remove-reinstreq --force-hold "$@"
}

# Ceux de la liste qui sont encore là, entiers ou à moitié.
ntl_dpkg_left() { dpkg-query -W -f '${db:Status-Status}|${binary:Package}\n' "$@" 2>/dev/null | sed -nE '/^(not-installed|config-files)\|/!s/^[^|]*\|//p' || true; }

ntl_remove_debian() {
    local names=() first=() left=() name script action=--purge
    [ "${NTL_KEEP_CONFIGURATION:-}" != keep ] || action=--remove
    # Un nom présent dans deux architectures doit être précisé.
    if [ -n "$(dpkg --print-foreign-architectures)" ]; then
        for name in "$@"; do
            case $name in *:*) names+=("$name") ;; *) if [ "$(dpkg-query -W -f '.' "$name" 2>/dev/null)" = . ]; then names+=("$name"); else names+=("$name:$(dpkg --print-architecture)"); fi ;; esac
        done
    else
        names=("$@")
    fi
    # Les scripts des autres paquets se servent des paquets de base, qui partent donc après eux.
    # shellcheck disable=SC2086
    mapfile -t first < <(for name in "${names[@]}"; do ntl_named "${name%%:*}" $NTL_BASE_PACKAGES || printf '%s\n' "$name"; done)
    if [ "${#first[@]}" -gt 0 ]; then ntl_dpkg "$action" "${first[@]}" 2>&1 | ntl_count_progress "$#" '^Removing ' || true; fi
    if [ "${#first[@]}" -lt "${#names[@]}" ]; then
        mapfile -t left < <(ntl_dpkg_left "${names[@]}")
        ntl_dpkg "$action" "${left[@]}" 2>&1 || true
    fi
    ntl_has sed dpkg-query || return 0
    mapfile -t left < <(ntl_dpkg_left "${names[@]}")
    if [ "${#left[@]}" -gt 0 ]; then
        # Un script du paquet refuse ou échoue : second passage sans les scripts de ce qui reste.
        ntl_warn "Scripts de retrait ignorés : ${left[*]}"
        for name in "${left[@]}"; do for script in prerm postrm; do rm -f -- "/var/lib/dpkg/info/$name.$script"; done; done
        ntl_dpkg "$action" "${left[@]}" 2>&1 || true
        mapfile -t left < <(ntl_dpkg_left "${names[@]}")
        if [ "${#left[@]}" -gt 0 ]; then ntl_warn "Paquets non retirés : ${left[*]}"; fi
    fi
}

ntl_remove_rpm() {
    local left=()
    rpm -e -v --nodeps --allmatches "$@" 2>&1 | ntl_count_progress "$#" '^[^ ]+-[^ ]+$' || true
    ntl_has rpm grep sort || return 0
    mapfile -t left < <(rpm -q --qf '%{NAME}\n' "$@" 2>/dev/null | grep -Fx "$(ntl_lines "$@")" | sort -u || true)
    if [ "${#left[@]}" -gt 0 ]; then
        ntl_warn "Scripts de retrait ignorés : ${left[*]}"
        rpm -e --nodeps --allmatches --noscripts --notriggers "${left[@]}" || ntl_warn "Paquets non retirés : ${left[*]}"
    fi
}

# Configuration de pacman pour la construction : aucun paquet refusé, pas de calcul de place dans une racine sans montage.
ntl_pacman() {
    local config=/run/ntlike-pacman.conf
    sed -E 's/^[ \t]*(HoldPkg|CheckSpace|DownloadUser)/#\1/' /etc/pacman.conf >"$config"
    pacman --config "$config" --noconfirm "$@"
}

ntl_remove_arch() {
    local options=(-Rdd)
    [ "${NTL_KEEP_CONFIGURATION:-}" = keep ] || options+=(-n)
    ntl_pacman "${options[@]}" "$@" 2>&1 | ntl_count_progress "$#" 'removing ' || {
        ntl_warn "Scripts de retrait ignorés."
        ntl_pacman "${options[@]}" --noscriptlet "$@"
    }
}

# Remplace des paquets par un paquet vide de même nom et de même version, gelé : ce qui dépend d'eux reste, et apt continue de marcher.
ntl_empty_debian() {
    local work name folder
    work=$(mktemp -d)
    for name in "$@"; do
        folder=$work/${name//:/_}
        mkdir -p "$folder/DEBIAN"
        dpkg-query -s "$name" | ntl_awk '/^[A-Z]/ { keep = /^(Package|Version|Architecture|Multi-Arch|Provides|Priority|Section):/ } keep' >"$folder/DEBIAN/control"
        printf 'Maintainer: NTLike <ntlike@localhost>\nDescription: paquet vide, contenu retiré de cette image\n' >>"$folder/DEBIAN/control"
        dpkg-deb --root-owner-group -b "$folder" "$folder.deb" >/dev/null
    done
    ntl_dpkg --purge "$@" || ntl_warn "Retrait incomplet : $*"
    if dpkg --install "$work"/*.deb >/dev/null; then apt-mark hold "$@" >/dev/null; else ntl_warn "Dépendances non remplacées : $*"; fi
    rm -rf -- "${work:?}"
}

# rpm et pacman : les fichiers partent, l'entrée de la base reste ; le paquet est gardé à sa version pour ne pas revenir.
ntl_empty_rpm() {
    ntl_hold_early "$@"
    rpm -q --qf '[%{=NAME}\t%{FILENAMES}\n]' "$@" | ntl_empty_files rpm
}

ntl_empty_arch() {
    ntl_hold_early "$@"
    pacman -Ql "$@" | sed -E 's/^([^ ]+) /\1\t/; s|/$||' | ntl_empty_files pacman
}

# Lignes « paquet<TAB>chemin » : efface les fichiers, sauf ceux qu'un autre paquet fournit aussi, puis les dossiers devenus vides.
ntl_empty_files() {
    local work path owners
    work=$(mktemp)
    LC_ALL=C sort -t "$(printf '\t')" -k 2 -r >"$work"
    while IFS=$'\t' read -r _ path; do
        if [ -d "$path" ] && [ ! -L "$path" ]; then rmdir -- "$path" 2>/dev/null || true; continue; fi
        [ -e "$path" ] || [ -L "$path" ] || continue
        if [ "$1" = rpm ]; then owners=$(rpm -qf "$path" 2>/dev/null | wc -l); else owners=1; fi
        [ "$owners" -gt 1 ] || rm -f -- "${path:?}"
    done <"$work"
    rm -f -- "${work:?}"
}

# ntl_paths_remove MOTIF… : fichiers et dossiers effacés après le retrait d'un groupe ; « * » accepté.
ntl_paths_remove() {
    local pattern path mounted
    for pattern in "$@"; do
        while IFS= read -r path; do
            [ -e "$path" ] || [ -L "$path" ] || continue
            mounted=$(ntl_awk -v path="$path/" 'index($5 "/", path) == 1 { print $5 }' /proc/self/mountinfo)
            if [ -n "$mounted" ]; then ntl_warn "Dossier occupé : $path"; continue; fi
            rm -rf --one-file-system -- "${path:?}"
        done < <(compgen -G "$pattern" || true)
    done
}
