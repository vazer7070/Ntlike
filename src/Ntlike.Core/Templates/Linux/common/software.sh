# Logiciels hors dépôts, et ce qu'une étape doit installer pour elle-même.

# ntl_install PAQUET… : installe des paquets des dépôts ou des fichiers .deb, .rpm, .pkg.tar.zst, avec leurs dépendances.
ntl_install() {
    local code=0
    case $1 in /*) if ntl_install_files "$@"; then return 0; fi ;; esac
    ntl_network_wait || ntl_warn 'Réseau absent.'
    case $NTL_FAMILY in
        debian)
            if [ -n "$(find /var/lib/apt/lists -maxdepth 1 -name '*Packages*' -print -quit 2>/dev/null)" ]; then
                if ntl_install_apt install "$@"; then return 0; fi
            fi
            ntl_retry 3 ntl_install_apt update || true
            ntl_retry 3 ntl_install_apt -o Acquire::Retries=3 install "$@" ;;
        redhat) dnf -y install "$@" ;;
        suse)
            zypper --non-interactive --no-gpg-checks install --auto-agree-with-licenses --no-recommends "$@" || code=$?
            ntl_zypper_code "$code" ;;
        arch)
            case $1 in
                /*) pacman -U --noconfirm --needed "$@" ;;
                *) pacman -Sy --noconfirm --needed "$@" ;;
            esac ;;
        *) printf 'Gestionnaire de paquets inconnu.\n' >&2; return 1 ;;
    esac
}

ntl_install_apt() { env DEBIAN_FRONTEND=noninteractive apt-get -y -q -o DPkg::Lock::Timeout=600 -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 -o Dpkg::Options::=--force-confold "$@"; }

# Des fichiers sans dépendance absente s'installent sans dépôt ni réseau ; échoue s'il leur manque quelque chose.
ntl_install_files() {
    case $NTL_FAMILY in
        debian) ntl_install_apt --no-download install "$@" ;;
        redhat | suse) ntl_rpm_complete "$@" && ntl_rpm_files "$@" ;;
        *) return 1 ;;
    esac
}

# ntl_provide PROGRAMME DEBIAN REDHAT SUSE ARCH : installe le paquet d'un programme absent ; échoue, avec un avertissement, s'il reste absent.
ntl_provide() {
    local program=$1 package=''
    if command -v "$program" >/dev/null; then return 0; fi
    case $NTL_FAMILY in debian) package=$2 ;; redhat) package=$3 ;; suse) package=$4 ;; arch) package=$5 ;; esac
    if [ -n "$package" ]; then ntl_install "$package" || true; fi
    hash -r
    if ! command -v "$program" >/dev/null; then ntl_warn "Paquet non installé : ${package:-$program}"; return 1; fi
}

# ntl_download ADRESSE FICHIER [SHA256]
ntl_download() {
    local url=$1 file=$2 sum=${3:-} code=1
    mkdir -p -- "$(dirname -- "$file")"
    if command -v curl >/dev/null; then ntl_retry 3 curl -fsSL --connect-timeout 30 -o "$file" -- "$url" && code=0
    elif command -v wget >/dev/null; then ntl_retry 3 wget -q -T 30 -t 1 -O "$file" -- "$url" && code=0
    elif [ -x /usr/lib/apt/apt-helper ]; then ntl_retry 3 /usr/lib/apt/apt-helper download-file "$url" "$file" && code=0
    elif command -v python3 >/dev/null; then
        ntl_retry 3 python3 -c 'import shutil, sys, urllib.request
with urllib.request.urlopen(sys.argv[1], timeout=30) as source, open(sys.argv[2], "wb") as target: shutil.copyfileobj(source, target)' "$url" "$file" && code=0
    else ntl_fail 'Téléchargement impossible : curl, wget et python3 absents.'
    fi
    [ "$code" = 0 ] || ntl_fail "Téléchargement impossible : ${url%%\?*}"
    if [ -n "$sum" ] && ! printf '%s  %s\n' "${sum,,}" "$file" | sha256sum -c --status; then ntl_fail "Empreinte SHA-256 différente : ${file##*/}"; fi
}

# ntl_software CLÉ=VALEUR…
#   kind=package|installer|archive|appImage|snap|flatpak  name=NOM  input=ENTRÉE | url=ADRESSE sha256=…  file=NOM_DU_FICHIER | package=IDENTIFIANT
#   arguments=… destination=… detection=… timeout=MINUTES code=CODE_DE_RÉUSSITE…
# Une entrée qui est un dossier contient le fichier « file » et ce qu'il lui faut.
# Les arguments secrets sont dans la variable SECRET.
# shellcheck disable=SC2034
ntl_software() {
    local option kind='' name='' input='' url='' sha256='' file='' package='' arguments='' destination='' detection='' id timeout=0 codes=() source='' work code=0
    for option in "$@"; do
        case $option in
            code=*) codes+=("${option#*=}") ;;
            *) printf -v "${option%%=*}" '%s' "${option#*=}" ;;
        esac
    done
    [ "${#codes[@]}" -gt 0 ] || codes=(0)
    # Les gestionnaires de paquets reconnaissent un fichier à son extension.
    if [ "$kind" = package ] && [ -n "$file" ] && [[ $file != *.@(deb|rpm|pkg.tar.*) ]] && [ ! -d "$NTL_DIR/inputs/${input:-/}" ]; then
        case $NTL_FAMILY in debian) file+=.deb ;; redhat | suse) file+=.rpm ;; esac
    fi
    id=$(printf '%s' "${name,,}" | tr -cs 'a-z0-9.+-' '-' | sed 's/^[-.]*//; s/-*$//')
    [ -n "$id" ] || id=logiciel
    if [ -n "$detection" ] && bash -c "$detection" >/dev/null 2>&1; then printf 'Déjà présent : %s\n' "$name"; return 0; fi
    if [ -n "${SECRET:-}" ] && [[ $arguments != *'{secret}'* ]]; then arguments+="${arguments:+ }$SECRET"; fi
    work=$(mktemp -d /var/tmp/ntlike.XXXXXX)
    # shellcheck disable=SC2064
    trap "rm -rf -- '$work'" EXIT
    if [ -n "$input" ]; then
        # Une copie : l'entrée est en lecture seule, et un installateur écrit parfois à côté de lui.
        if [ -d "$NTL_DIR/inputs/$input" ]; then
            cp -R -- "$NTL_DIR/inputs/$input" "$work/dossier"
            source=$work/dossier/$file
        else
            source=$work/$file
            cp -- "$NTL_DIR/inputs/$input" "$source"
        fi
    elif [ -n "$url" ]; then
        ntl_network_wait || ntl_fail 'Réseau absent.'
        source=$work/$file
        ntl_download "$url" "$source" "$sha256"
    fi
    "ntl_software_$kind" || code=$?
    rm -rf -- "$work"
    trap - EXIT
    if [[ " ${codes[*]} " != *" $code "* ]]; then
        if [ "$code" = 124 ] && [ "$timeout" -gt 0 ]; then ntl_fail "$name : délai de $timeout min dépassé"; fi
        ntl_fail "$name : code $code"
    fi
    if [ -n "$detection" ] && ! bash -c "$detection" >/dev/null 2>&1; then ntl_fail "$name : absent après l'installation"; fi
}

# ntl_secret_text TEXTE : commande où « {secret} » devient la variable ntl_secret, une seule valeur quels que soient ses caractères et les guillemets
# autour.
# shellcheck disable=SC1003,SC2016
ntl_secret_text() {
    local rest=$1 text='' quote='' letter
    while [ -n "$rest" ]; do
        if [[ $rest == '{secret}'* ]]; then
            case $quote in "'") text+="'"'"$ntl_secret"'"'" ;; '"') text+='${ntl_secret}' ;; *) text+='"$ntl_secret"' ;; esac
            rest=${rest#'{secret}'}
            continue
        fi
        letter=${rest:0:1} rest=${rest:1}
        text+=$letter
        case $quote$letter in
            "'" | '"') quote=$letter ;;
            "''" | '""') quote='' ;;
            \\ | '"\') text+=${rest:0:1} rest=${rest:1} ;;
        esac
    done
    printf '%s' "$text"
}

# ntl_software_shell COMMANDE ARGUMENT… : COMMANDE lue comme dans un terminal, dans le délai donné. Le secret passe par l'environnement, pas par
# la ligne de commande, et le programme n'en hérite pas.
ntl_software_shell() {
    local text
    # shellcheck disable=SC2016
    text='ntl_secret=$NTL_SECRET; unset NTL_SECRET; '$(ntl_secret_text "$1")
    shift
    NTL_SECRET=${SECRET:-} ntl_timeout "$timeout" bash -c "$text" ntlike "$@" </dev/null
}

# ntl_software_run PROGRAMME ARGUMENT… : ajoute les arguments demandés, découpés comme dans un terminal (guillemets, variables, motifs).
ntl_software_run() { ntl_software_shell "\"\$@\"${arguments:+ $arguments}" "$@"; }

ntl_software_package() {
    local wanted='' source=${source:-$package}
    case $NTL_FAMILY in debian) wanted=.deb ;; redhat | suse) wanted=.rpm ;; esac
    if [ -z "$package" ] && [ -n "$wanted" ] && [[ ${source,,} != *"$wanted" ]]; then ntl_fail "${source##*/} : paquet $wanted attendu"; fi
    # shellcheck disable=SC2016
    NTL_DIR=$NTL_DIR NTL_MOMENT=$NTL_MOMENT ntl_software_run bash -c '. "$NTL_DIR/common.sh"; ntl_install "$@"' ntlike "$source"
}

ntl_software_installer() {
    local program=("$source")
    chmod +x "$source"
    # Sans « #! » ni en-tête ELF, le noyau refuse le fichier : bash le lit.
    case $(head -c 4 "$source" | od -An -tx1 | tr -d ' \n') in 2321* | 7f454c46) ;; *) program=(bash "$source") ;; esac
    (cd "$(dirname -- "$source")" && ntl_software_run "${program[@]}")
}

# ntl_unpack ARCHIVE DOSSIER
ntl_unpack() {
    mkdir -p -- "$2"
    case ${1,,} in
        *.zip)
            if command -v unzip >/dev/null; then unzip -q -o "$1" -d "$2"
            elif command -v bsdtar >/dev/null; then bsdtar -xf "$1" -C "$2"
            elif command -v python3 >/dev/null; then
                # Le module zipfile oublie les droits et les liens symboliques.
                python3 -c 'import os, stat, sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as z:
    for i in z.infolist():
        mode = i.external_attr >> 16
        if stat.S_ISLNK(mode):
            path = os.path.join(sys.argv[2], i.filename)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            os.symlink(z.read(i).decode(), path)
        else:
            path = z.extract(i, sys.argv[2])
            if mode: os.chmod(path, stat.S_IMODE(mode))' "$1" "$2"
            else ntl_provide unzip unzip unzip unzip unzip && unzip -q -o "$1" -d "$2"
            fi ;;
        *.7z)
            if command -v bsdtar >/dev/null; then bsdtar -xf "$1" -C "$2"
            else
                command -v 7z >/dev/null || command -v 7za >/dev/null || ntl_provide 7z 7zip 7zip 7zip 7zip || return 1
                "$(command -v 7z || command -v 7za)" x -y -o"$2" "$1" >/dev/null
            fi ;;
        *)
            case ${1,,} in
                *.zst | *.tzst) ntl_provide zstd zstd zstd zstd zstd ;;
                *.xz | *.txz) ntl_provide xz xz-utils xz xz xz ;;
                *.bz2 | *.tbz | *.tbz2) ntl_provide bzip2 bzip2 bzip2 bzip2 bzip2 ;;
            esac
            tar -xf "$1" -C "$2" --no-same-owner ;;
    esac
}

ntl_software_archive() {
    local folder=${destination:-/opt/$id} from=$work/archive inside=()
    ntl_unpack "$source" "$from" || return $?
    shopt -s nullglob dotglob
    inside=("$from"/*)
    shopt -u nullglob dotglob
    # Un dossier unique, au nom de l'archive, n'est pas gardé ; « bin » ou « usr », si.
    if [ "${#inside[@]}" -eq 1 ] && [ -d "${inside[0]}" ]; then
        case ${inside[0]##*/} in
            bin | sbin | lib | lib64 | share | etc | usr | opt | var | include | home | srv) ;;
            *) from=${inside[0]} ;;
        esac
    fi
    if [ ! -d "$folder" ]; then install -d -m 0755 -- "$folder"; fi
    chown -R root:root -- "$from"
    cp -a --remove-destination -- "$from/." "$folder/" || return $?
    [ -z "$arguments" ] || (cd "$folder" && ntl_software_shell "$arguments")
}

ntl_software_appImage() {
    local folder=${destination:-/opt/$id} program icon='' entry
    program=$folder/$id.AppImage arguments=${arguments//'{secret}'/"${SECRET:-}"}
    install -D -m 0755 -- "$source" "$program"
    (cd "$work" && "$program" --appimage-extract >/dev/null 2>&1) || ntl_warn "$name : contenu de l'AppImage illisible, entrée de menu simplifiée."
    entry=$(find "$work/squashfs-root" -maxdepth 1 -name '*.desktop' -print -quit 2>/dev/null)
    if [ -n "$entry" ]; then icon=$(sed -n 's/^Icon=//p' "$entry" | sed -n 1p); fi
    for option in "$work/squashfs-root/$icon".{svg,png} "$work/squashfs-root/.DirIcon"; do
        if [ -f "$option" ]; then
            case $(head -c 4 "$option" | od -An -tx1 | tr -d ' \n') in 89504e47) icon=$folder/$id.png ;; *) icon=$folder/$id.svg ;; esac
            install -m 0644 -- "$(readlink -f "$option")" "$icon"
            break
        fi
    done
    mkdir -p /usr/local/share/applications /usr/local/bin
    if [ -n "$entry" ]; then
        PROGRAM=$program ARGUMENTS=$arguments ICON=$icon awk '
            /^TryExec=/ { next }
            /^Icon=/ { if (ENVIRON["ICON"] != "") print "Icon=" ENVIRON["ICON"]; next }
            /^Exec=/ {
                sub(/^Exec=("[^"]*"|[^ ]*)/, "")
                print "Exec=" ENVIRON["PROGRAM"] (ENVIRON["ARGUMENTS"] == "" ? "" : " " ENVIRON["ARGUMENTS"]) $0
                next
            }
            { print }' "$entry" >"/usr/local/share/applications/$id.desktop"
    else
        printf '[Desktop Entry]\nType=Application\nName=%s\nExec=%s%s %%U\nTerminal=false\n' "$name" "$program" "${arguments:+ $arguments}" >"/usr/local/share/applications/$id.desktop"
    fi
    ln -sfn -- "$program" "/usr/local/bin/$id"
    # Les anciens AppImage chargent libfuse2, absente des systèmes récents.
    if grep -aq 'libfuse\.so\.2' <(head -c 2000000 "$program" 2>/dev/null) && ! grep -q 'libfuse\.so\.2' <<<"$(ldconfig -p)"; then
        case $NTL_FAMILY in
            debian) ntl_install libfuse2t64 || ntl_install libfuse2 ;;
            redhat) ntl_install fuse-libs ;;
            suse) ntl_install libfuse2 ;;
            arch) ntl_install fuse2 ;;
        esac || ntl_warn "$name : libfuse2 à installer pour le lancer."
    fi
    # AppArmor 4 refuse les espaces de noms aux programmes sans profil, dont le bac à sable des applications Electron.
    if [ -e /etc/apparmor.d/abi/4.0 ]; then
        ntl_write "/etc/apparmor.d/ntlike-$id" 0644 "abi <abi/4.0>,
include <tunables/global>

profile ntlike-$id \"$program\" flags=(unconfined) {
  userns,
}
"
        if ntl_live; then apparmor_parser -r "/etc/apparmor.d/ntlike-$id" || true; fi
    fi
}

ntl_software_snap() {
    ntl_provide snap snapd snapd snapd snapd || return 1
    if ntl_live; then systemctl start snapd.socket snapd.service || true; timeout 600 snap wait system seed.loaded || true; fi
    if [ -n "$source" ]; then ntl_software_run snap install --dangerous "$source"; else ntl_software_run snap install "$package"; fi
}

ntl_software_flatpak() {
    local remote=flathub
    ntl_provide flatpak flatpak flatpak flatpak flatpak || return 1
    if [ -n "$source" ]; then
        case ${source,,} in
            *.flatpakref) ntl_software_run flatpak install --system -y --noninteractive --from "$source" ;;
            *) ntl_software_run flatpak install --system -y --noninteractive "$source" ;;
        esac
        return
    fi
    case $package in *:*) remote=${package%%:*} package=${package#*:} ;; esac
    if [ "$remote" = flathub ]; then flatpak remote-add --system --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo || true; fi
    ntl_software_run flatpak install --system -y --noninteractive "$remote" "$package"
}
