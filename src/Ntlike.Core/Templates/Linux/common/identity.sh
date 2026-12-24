# Nom, langue, clavier, heure et comptes.

# ntl_identity_host NOM : nom court ou complet (poste.exemple.fr).
ntl_identity_host() {
    local short=${1%%.*} names=$1
    [ "$short" = "$1" ] || names="$1 $short"
    ntl_setting_save /etc/hostname "$1"$'\n'
    if [ ! -s "$NTL_TARGET/etc/hosts" ]; then
        ntl_setting_save /etc/hosts $'127.0.0.1\tlocalhost\n::1\tlocalhost ip6-localhost ip6-loopback\n'
    fi
    ntl_value /etc/hosts '' 127.0.1.1 "127.0.1.1"$'\t'"$names"
    # Sans cela, cloud-init remet son nom au premier démarrage.
    if [ -d "$NTL_TARGET/etc/cloud/cloud.cfg.d" ]; then
        ntl_value /etc/cloud/cloud.cfg.d/99-ntlike.cfg '' preserve_hostname 'preserve_hostname: true'
    fi
    if [ "$NTL_MOMENT" = firstboot ] || [ "$NTL_MOMENT" = snapin ]; then
        # Tôt au démarrage, le bus peut manquer.
        hostnamectl set-hostname "$1" 2>/dev/null || printf '%s' "$1" >/proc/sys/kernel/hostname
    fi
}

# Valeur d'un champ du BIOS, vide si le fabricant ne l'a pas rempli. NTL_DMI et NTL_NET servent aux essais.
ntl_identity_dmi() {
    local value=''
    if [ -r "${NTL_DMI:-/sys/class/dmi/id}/$1" ]; then value=$(tr -cd '[:print:]' <"${NTL_DMI:-/sys/class/dmi/id}/$1"); fi
    case ${value,,} in
        *'to be filled'* | *'default string'* | *'not specified'* | *'not applicable'* | *'system serial'* | *'chassis serial'* | *'asset'* | none | unknown | n/a | 0123456789) return 0 ;;
    esac
    value=${value//[^A-Za-z0-9]/}
    [ -z "${value//0/}" ] || printf '%s' "$value"
}

# Adresse MAC de la première carte réelle, filaire d'abord.
ntl_identity_mac() {
    local path kind
    for kind in wired any; do
        for path in "${NTL_CARDS:-/sys/class/net}"/*; do
            if [ ! -e "$path/device" ] || [ ! -r "$path/address" ]; then continue; fi
            if [ "$kind" = wired ] && { [ -d "$path/wireless" ] || [ -d "$path/phy80211" ]; }; then continue; fi
            tr -d ':\n' <"$path/address"
            return 0
        done
    done
}

# ntl_identity_name MODÈLE : {SERIAL:n}, {MAC:n}, {ASSET:n} (les n derniers caractères) et {RAND:n}. En minuscules si le modèle l'est.
ntl_identity_name() {
    local rest=$1 name='' kind count value text=$1 letters=ABCDEFGHJKLMNPQRSTUVWXYZ23456789 lower=''
    while [[ $text =~ \{[A-Za-z]+(:[0-9]+)?\} ]]; do text=${text/"${BASH_REMATCH[0]}"/}; done
    if [[ $text == *[a-z]* && $text != *[A-Z]* ]]; then lower=1; fi
    while [[ $rest =~ \{([A-Za-z]+)(:([0-9]+))?\} ]]; do
        name+=${rest%%"${BASH_REMATCH[0]}"*}
        rest=${rest#*"${BASH_REMATCH[0]}"} kind=${BASH_REMATCH[1]^^} count=${BASH_REMATCH[3]} value=''
        case $kind in
            SERIAL) value=$(ntl_identity_dmi product_serial); [ -n "$value" ] || value=$(ntl_identity_dmi board_serial) ;;
            ASSET) value=$(ntl_identity_dmi chassis_asset_tag); [ -n "$value" ] || value=$(ntl_identity_dmi board_asset_tag) ;;
            RAND | RANDOM) for ((count = ${count:-6}; count > 0; count--)); do value+=${letters:RANDOM % 32:1}; done ;;
        esac
        # Un champ vide donnerait le même nom à tous les postes : l'adresse MAC le remplace.
        [ -n "$value" ] || value=$(ntl_identity_mac)
        if [ -n "$count" ] && [ "$count" -gt 0 ] && [ ${#value} -gt "$count" ]; then value=${value: -count}; fi
        if [ -n "$lower" ]; then name+=${value,,}; else name+=${value^^}; fi
    done
    name=${name}${rest}
    name=${name//[^A-Za-z0-9.-]/}
    while [[ $name == [.-]* ]]; do name=${name:1}; done
    while [[ $name == *[.-] ]]; do name=${name%?}; done
    [ "${#name}" -le 63 ] || [[ $name == *.* ]] || name=${name:0:63}
    printf '%s' "$name"
}

# ntl_identity_host_token MODÈLE : nom propre à ce poste ou à l'installation choisie (NTL_HOST, donné par run.sh), sinon celui-ci ; rien s'il est vide.
ntl_identity_host_token() {
    local name=${NTL_HOST:-}
    if [ -z "$name$1" ]; then return 0; fi
    [ -n "$name" ] || name=$(ntl_identity_name "$1")
    if [ -z "$name" ]; then ntl_warn "Nom de l'ordinateur inchangé : rien à lire pour $1"; return 0; fi
    ntl_identity_host "$name"
}

# Au premier démarrage, cloud-init applique les choix faits dans l'installeur : ceux du preset passent après lui.
ntl_identity_after_cloud_init() {
    if [ -e /usr/lib/systemd/system/cloud-config.service ] && [ -d /run/systemd/system ]; then timeout 300 systemctl start cloud-config.service || true; fi
}

# Langues.

ntl_identity_locale_known() {
    local wanted=${1,,}
    wanted=${wanted//utf-8/utf8}
    case $wanted in c | posix | c.utf8) return 0 ;; esac
    grep -qxF -- "$wanted" <<<"$(locale -a 2>/dev/null | tr '[:upper:]' '[:lower:]')"
}

# ntl_identity_language LANGUE [AUTRES…] : la première est celle du système ; vide, elle ne change pas.
ntl_identity_language() {
    local name file=/etc/locale.conf charset line missing=() needed=''
    for name in "$@"; do
        [ -n "$name" ] || continue
        charset=${name#*.}; charset=${charset%%@*}
        if [ "$charset" = "${name%%@*}" ]; then charset=ISO-8859-1; fi
        if [ -f "$NTL_TARGET/etc/locale.gen" ] && command -v locale-gen >/dev/null; then
            case $name in C | C.* | POSIX) continue ;; esac
            line=$(sed -n "s/^# *\(${name//./\\.} .*[^ ]\) *\$/\1/p" "$NTL_TARGET/etc/locale.gen" | sed -n 1p)
            ntl_value /etc/locale.gen '' "$name" "${line:-$name $charset}"
            ntl_identity_locale_known "$name" || needed=1
        elif ! ntl_identity_locale_known "$name" && [ -e "$NTL_TARGET/usr/share/i18n/locales/${name%%.*}" ]; then
            # « localedef » rend 1 pour un simple avertissement : seul le résultat compte.
            localedef -i "${name%%.*}" -f "$charset" "$name" || true
        fi
    done
    # Elle refait toutes les langues déclarées : seulement s'il en manque une.
    if [ -n "$needed" ]; then locale-gen; fi
    for name in "$@"; do [ -z "$name" ] || ntl_identity_locale_known "$name" || missing+=("$name"); done
    [ ${#missing[@]} -eq 0 ] || ntl_warn "Langues absentes du système, faute de leurs paquets : ${missing[*]}"
    if [ "$NTL_FAMILY" = debian ]; then file=/etc/default/locale; fi
    [ -n "$1" ] || return 0
    for name in LANGUAGE LC_ALL; do ntl_value "$file" '' "$name"; done
    ntl_value "$file" '' LANG "LANG=$1"
}

# ntl_identity_language_packs LANGUE… : traductions des dépôts, pour ce qui est installé.
ntl_identity_language_packs() {
    local name code country pair package wanted=()
    for name in "$@"; do
        code=${name%%[_.@]*}
        case ${code,,} in c | posix | '') continue ;; esac
        pair=${name%%[.@]*} country=${pair,,}; country=${country//_/-}
        case $NTL_FAMILY in
            debian) wanted+=("locales ") ;;
            redhat) wanted+=("glibc-langpack-$code " "langpacks-$pair langpacks-$code " "langpacks-core-$code ") ;;
            suse) wanted+=("glibc-locale ") ;;
        esac
        case $NTL_FAMILY in
            debian)
                if [ "$NTL_ID" != debian ]; then
                    wanted+=("language-pack-$code ")
                    if [ -e /usr/bin/gnome-shell ]; then wanted+=("language-pack-gnome-$code "); fi
                    if [ -e /usr/bin/plasmashell ]; then wanted+=("language-pack-kde-$code "); fi
                fi
                for package in firefox-esr:firefox-esr-l10n thunderbird:thunderbird-l10n thunderbird:thunderbird-locale libreoffice-common:libreoffice-l10n \
                    libreoffice-common:libreoffice-help hunspell-en-us:hunspell manpages:manpages; do
                    if [ -e "/var/lib/dpkg/info/${package%%:*}.list" ]; then wanted+=("${package#*:}-$country ${package#*:}-$code "); fi
                done ;;
            suse) zypper --non-interactive addlocale "$pair" || ntl_warn "Traductions non ajoutées : $pair" ;;
            arch)
                for package in firefox:firefox-i18n thunderbird:thunderbird-i18n libreoffice-fresh:libreoffice-fresh libreoffice-still:libreoffice-still hunspell:hunspell; do
                    if pacman -Qq "${package%%:*}" >/dev/null 2>&1; then wanted+=("${package#*:}-$country ${package#*:}-$code "); fi
                done ;;
        esac
    done
    # Chaque entrée : des noms possibles, du plus précis au plus général ; le premier que les dépôts connaissent est pris.
    if [ "$NTL_FAMILY" = debian ]; then apt-get -q update || true; elif [ "$NTL_FAMILY" = arch ]; then pacman -Sy >/dev/null || true; fi
    local choice found=()
    for choice in "${wanted[@]}"; do
        for package in $choice; do
            case $NTL_FAMILY in
                debian) apt-cache show --no-all-versions "$package" >/dev/null 2>&1 || continue ;;
                arch) pacman -Si "$package" >/dev/null 2>&1 || continue ;;
                redhat) [ -n "$(dnf -q repoquery "$package" 2>/dev/null)" ] || rpm -q --quiet "$package" || continue ;;
            esac
            case " ${found[*]} " in *" $package "*) ;; *) found+=("$package") ;; esac
            break
        done
    done
    [ ${#found[@]} -eq 0 ] || ntl_setting_packages "${found[@]}"
}

# Clavier de la console d'après celui de X11.
ntl_identity_keymap() {
    local folder map layout variant loose=''
    if [ -n "$2" ]; then
        for folder in /usr/share/kbd/keymaps/xkb /usr/lib/kbd/keymaps/xkb; do
            if [ -e "$NTL_TARGET$folder/$1-$2.map.gz" ]; then printf '%s' "$1-$2"; return 0; fi
        done
    fi
    if [ -r "$NTL_TARGET/usr/share/systemd/kbd-model-map" ]; then
        while read -r map layout _ variant _; do
            case $map in '' | \#*) continue ;; esac
            [ "$variant" != - ] || variant=''
            [ "$layout" = "$1" ] || continue
            if [ "$variant" = "$2" ]; then printf '%s' "$map"; return 0; fi
            [ -n "$loose" ] || [ -n "$variant" ] || loose=$map
        done <"$NTL_TARGET/usr/share/systemd/kbd-model-map"
    fi
    case $1 in gb) map=uk ;; be) map=be-latin1 ;; ch) map=sg ;; *) map=$1 ;; esac
    printf '%s' "${loose:-$map}"
}

# ntl_identity_keyboard DISPOSITION VARIANTE OPTIONS : une option vide garde celle du système.
ntl_identity_keyboard() {
    local layout=$1 variant=$2 options=$3 file=/etc/default/keyboard text
    if [ "$NTL_FAMILY" != debian ]; then file=/etc/vconsole.conf; fi
    if [ -n "$layout" ]; then
        ntl_value "$file" '' XKBLAYOUT "XKBLAYOUT=\"$layout\""
        ntl_value "$file" '' XKBVARIANT "XKBVARIANT=\"$variant\""
    fi
    if [ -n "$options" ]; then ntl_value "$file" '' XKBOPTIONS "XKBOPTIONS=\"$options\""; fi
    if [ "$NTL_FAMILY" = debian ]; then
        grep -q '^XKBMODEL=' "$NTL_TARGET$file" || ntl_value "$file" '' XKBMODEL 'XKBMODEL="pc105"'
        rm -f -- "$NTL_TARGET"/etc/console-setup/cached_setup_keyboard.sh "$NTL_TARGET"/etc/console-setup/cached_*.kmap.gz
        if command -v setupcon >/dev/null; then setupcon -k --save-only 2>/dev/null || true; fi
    elif [ -n "$layout" ]; then
        # Console : une seule disposition, la première.
        ntl_value "$file" '' KEYMAP "KEYMAP=$(ntl_identity_keymap "${layout%%,*}" "${variant%%,*}")"
    fi
    if [ "$NTL_FAMILY" != debian ] || [ -e "$NTL_TARGET/etc/X11/xorg.conf.d/00-keyboard.conf" ]; then
        text=$'Section "InputClass"\n        Identifier "system-keyboard"\n        MatchIsKeyboard "on"\n'
        [ -z "$layout" ] || text+="        Option \"XkbLayout\" \"$layout\""$'\n'
        [ -z "$variant" ] || text+="        Option \"XkbVariant\" \"$variant\""$'\n'
        [ -z "$options" ] || text+="        Option \"XkbOptions\" \"$options\""$'\n'
        ntl_write /etc/X11/xorg.conf.d/00-keyboard.conf 0644 "$text"$'EndSection\n'
    fi
}

# Heure.

ntl_identity_time_zone() {
    [ -e "$NTL_TARGET/usr/share/zoneinfo/$1" ] || ntl_warn "Fuseau horaire absent du système : $1"
    ln -sfn -- "/usr/share/zoneinfo/$1" "$NTL_TARGET/etc/localtime"
    if [ "$NTL_FAMILY" = debian ] || [ -e "$NTL_TARGET/etc/timezone" ]; then ntl_setting_save /etc/timezone "$1"$'\n'; fi
}

# ntl_identity_time_servers SERVEUR… : à la place de ceux de la distribution.
ntl_identity_time_servers() {
    local file main='' text='' name
    for file in /etc/chrony/chrony.conf /etc/chrony.conf; do if [ -f "$NTL_TARGET$file" ]; then main=$file; fi; done
    if [ -n "$main" ]; then
        for name in "$@"; do text+="server $name iburst"$'\n'; done
        for file in "$main" /etc/chrony/sources.d /etc/chrony/conf.d /etc/chrony.d; do
            [ -e "$NTL_TARGET$file" ] || continue
            grep -rlE '^[[:space:]]*(server|pool|peer)[[:space:]]' "$NTL_TARGET$file" --include='*.conf' --include='*.sources' | while read -r name; do
                sed -E -i --follow-symlinks 's/^[[:space:]]*(server|pool|peer)[[:space:]]/#&/' "$name"
            done || true
        done
        if [ -d "$NTL_TARGET/etc/chrony/sources.d" ]; then ntl_write /etc/chrony/sources.d/ntlike.sources 0644 "$text"
        else
            file=$(sed -n '/^# Serveurs de temps de NTLike$/,$!p' "$NTL_TARGET$main")
            ntl_setting_save "$main" "$file"$'\n# Serveurs de temps de NTLike\n'"$text"
        fi
    elif [ -e "$NTL_TARGET/usr/lib/systemd/systemd-timesyncd" ]; then
        ntl_write /etc/systemd/timesyncd.conf.d/90-ntlike.conf 0644 "[Time]"$'\n'"NTP=$*"$'\n'"FallbackNTP="$'\n'
        [ -z "$(ntl_service_find systemd-timesyncd.service)" ] || ntl_service enable systemd-timesyncd.service
    else ntl_warn "Serveurs de temps sans effet : ni chrony ni systemd-timesyncd dans ce système"; fi
}

# Comptes.

ntl_identity_group_known() { grep -q "^$1:" "$NTL_TARGET/etc/group"; }
ntl_identity_user() { grep "^$1:" "$NTL_TARGET/etc/passwd" || true; }

# ntl_identity_group NOM NUMÉRO [système]
ntl_identity_group() {
    local options=()
    [ -z "$2" ] || options+=(-g "$2")
    if ntl_identity_group_known "$1"; then
        [ -z "$2" ] || groupmod "${options[@]}" -- "$1"
    else
        [ -z "${3:-}" ] || options+=(-r)
        groupadd "${options[@]}" -- "$1"
    fi
}

# ntl_identity_member UTILISATEUR GROUPE… : un groupe absent est créé.
ntl_identity_member() {
    local user=$1 group
    shift
    for group in "$@"; do
        if ! ntl_identity_group_known "$group"; then
            ntl_warn "Groupe absent, créé : $group"
            groupadd -r -- "$group"
        fi
        usermod -aG "$group" -- "$user"
    done
}

# ntl_identity_members GROUPE UTILISATEUR…
ntl_identity_members() {
    local group=$1 user
    shift
    for user in "$@"; do
        if [ -n "$(ntl_identity_user "$user")" ]; then usermod -aG "$group" -- "$user"; else ntl_warn "Compte absent, hors du groupe $group : $user"; fi
    done
}

# Premier numéro libre, hors de ceux que le preset donne à d'autres comptes (NTL_IDENTITY_NUMBERS).
ntl_identity_free() {
    local number taken
    taken=$(cut -d: -f3 "$NTL_TARGET/etc/passwd" "$NTL_TARGET/etc/group"; printf '%s\n' $NTL_IDENTITY_NUMBERS)
    for ((number = 1000; number < 60000; number++)); do
        if ! grep -qx "$number" <<<"$taken"; then printf '%s' "$number"; return 0; fi
    done
}

# ntl_identity_account NOM NUMÉRO DOSSIER INTERPRÉTEUR NOM_COMPLET [système] : crée le compte, ou complète celui qui existe.
ntl_identity_account() {
    local name=$1 id=$2 home=$3 shell=$4 full=$5 system=${6:-} options=() line
    [ -z "$id" ] || options+=(-u "$id")
    [ -z "$full" ] || options+=(-c "$full")
    line=$(ntl_identity_user "$name")
    if [ -n "$shell" ] && [ ! -e "$NTL_TARGET$shell" ]; then ntl_warn "Interpréteur absent du système : $shell"; fi
    if [ -n "$line" ]; then
        # L'installeur a pu lui donner le numéro d'un autre.
        if [ -z "$id" ] && [[ " ${NTL_IDENTITY_NUMBERS:-} " == *" $(cut -d: -f3 <<<"$line") "* ]]; then options+=(-u "$(ntl_identity_free)"); fi
        [ -z "$shell" ] || options+=(-s "$shell")
        if [ -n "$home" ] && [ "$home" != "$(cut -d: -f6 <<<"$line")" ]; then options+=(-d "$home" -m); fi
        [ ${#options[@]} -eq 0 ] || usermod "${options[@]}" -- "$name"
        return 0
    fi
    [ -z "$home" ] || options+=(-d "$home")
    if [ -z "$id$system" ] && [ -n "${NTL_IDENTITY_NUMBERS:-}" ]; then options+=(-u "$(ntl_identity_free)"); fi
    if [ -n "$system" ]; then
        options+=(-r -s "${shell:-$(ntl_identity_no_login)}")
        if [ -n "$home" ]; then options+=(-m); else options+=(-M); fi
    else
        options+=(-m -s "${shell:-/bin/bash}")
    fi
    if ntl_identity_group_known "$name"; then options+=(-g "$name"); fi
    if [[ ! $name =~ ^[a-z_][a-z0-9_-]*$ ]] && [[ $(useradd --help 2>&1) == *--badname* ]]; then options+=(--badname); fi
    useradd "${options[@]}" -- "$name"
    # « ! » verrouille aussi les clés SSH quand sshd se passe de PAM ; « * » ne refuse que le mot de passe.
    usermod -p '*' -- "$name"
}

ntl_identity_no_login() { if [ -e "$NTL_TARGET/usr/sbin/nologin" ]; then printf /usr/sbin/nologin; else printf /bin/false; fi; }

# ntl_identity_password NOM EMPREINTE : par l'entrée standard, jamais sur une ligne de commande.
ntl_identity_password() { printf '%s:%s\n' "$1" "$2" | chpasswd -e; }

# Installe sudo où il manque. NTL_IDENTITY_SUDO : déjà essayé, ou retiré par le preset.
ntl_identity_need_sudo() {
    if command -v visudo >/dev/null || [ -n "${NTL_IDENTITY_SUDO:-}" ]; then return 0; fi
    NTL_IDENTITY_SUDO=1
    ntl_provide visudo sudo sudo sudo sudo || true
}

# ntl_identity_admin NOM : mêmes groupes que l'installeur de la distribution.
ntl_identity_admin() {
    local group main=wheel
    ntl_identity_need_sudo
    if [ "$NTL_FAMILY" = debian ]; then
        main=sudo
        for group in adm cdrom dip plugdev lpadmin; do
            if ntl_identity_group_known "$group"; then usermod -aG "$group" -- "$1"; fi
        done
    fi
    ntl_identity_group_known "$main" || groupadd -r "$main"
    usermod -aG "$main" -- "$1"
    # openSUSE et Arch : wheel n'administre rien d'origine, et openSUSE demande le mot de passe de root.
    case $NTL_FAMILY in
        suse) ntl_identity_sudo ntlike-0-wheel $'Defaults:%wheel !targetpw\n%wheel ALL=(ALL:ALL) ALL\n' ;;
        arch) ntl_identity_sudo ntlike-0-wheel $'%wheel ALL=(ALL:ALL) ALL\n' ;;
    esac
}

# ntl_identity_plain NOM [GROUPE…] : ôte les droits que les installeurs donnent au premier compte ; les groupes nommés restent.
ntl_identity_plain() {
    local name=$1 group
    shift
    for group in sudo admin wheel adm lpadmin lxd libvirt libvirtd; do
        case " $* " in *" $group "*) continue ;; esac
        case ,$(sed -n "s/^$group:[^:]*:[^:]*://p" "$NTL_TARGET/etc/group"), in *",$name,"*) gpasswd -d "$name" "$group" >/dev/null ;; esac
    done
}

# ntl_identity_passwordless NOM
ntl_identity_passwordless() { ntl_identity_sudo "ntlike-1-${1//[^A-Za-z0-9_-]/_}" "$1 ALL=(ALL:ALL) NOPASSWD: ALL"$'\n'; }

# ntl_identity_sudo FICHIER RÈGLES : fichier de /etc/sudoers.d, contrôlé par visudo avant d'être posé. La dernière règle lue gagne.
ntl_identity_sudo() {
    local path=$NTL_TARGET/etc/sudoers.d/$1
    ntl_identity_need_sudo
    if [ ! -d "$NTL_TARGET/etc/sudoers.d" ]; then mkdir -p "$NTL_TARGET/etc/sudoers.d"; chmod 0750 "$NTL_TARGET/etc/sudoers.d"; fi
    # sudo ignore un nom avec un point : le brouillon ne compte jamais.
    ntl_write "/etc/sudoers.d/$1.essai" 0440 "$2"
    if command -v visudo >/dev/null && ! visudo -cf "$path.essai"; then
        rm -f -- "$path.essai"
        if [ "$NTL_MOMENT" = image ]; then ntl_fail "Règle sudo refusée par visudo : ${2%$'\n'}"; fi
        ntl_warn "Règle sudo refusée par visudo : ${2%$'\n'}"
        return 0
    fi
    mv -f -T -- "$path.essai" "$path"
}

# ntl_identity_keys NOM CLÉ… : clés SSH ajoutées à celles du compte.
ntl_identity_keys() {
    local line home file key id group
    line=$(ntl_identity_user "$1")
    home=$(cut -d: -f6 <<<"$line") id=$(cut -d: -f3 <<<"$line") group=$(cut -d: -f4 <<<"$line")
    file=$NTL_TARGET$home/.ssh/authorized_keys
    shift
    if [ ! -d "${file%/*}" ]; then mkdir -p -- "${file%/*}"; fi
    chmod 0700 "${file%/*}"
    if [ -s "$file" ] && [ -n "$(tail -c 1 "$file")" ]; then echo >>"$file"; fi
    touch "$file"
    for key in "$@"; do grep -qxF -- "$key" "$file" || printf '%s\n' "$key" >>"$file"; done
    chmod 0600 "$file"
    chown "$id:$group" "${file%/*}" "$file"
    ! command -v restorecon >/dev/null || restorecon -R "${file%/*}" || true
}

# Fichiers ajoutés à /etc/skel après la création des comptes.
ntl_identity_skeleton() {
    local line home id group path name
    for name in "$@"; do
        line=$(ntl_identity_user "$name")
        [ -n "$line" ] || continue
        home=$(cut -d: -f6 <<<"$line") id=$(cut -d: -f3 <<<"$line") group=$(cut -d: -f4 <<<"$line")
        if [ ! -d "$NTL_TARGET$home" ] || [ ! -d "$NTL_TARGET/etc/skel" ]; then continue; fi
        shopt -s globstar dotglob nullglob
        for path in "$NTL_TARGET"/etc/skel/**; do
            path=${path#"$NTL_TARGET/etc/skel/"}
            if [ -z "$path" ] || [ -e "$NTL_TARGET$home/$path" ] || [ -L "$NTL_TARGET$home/$path" ]; then continue; fi
            cp -d --preserve=mode,timestamps,links -- "$NTL_TARGET/etc/skel/$path" "$NTL_TARGET$home/$path" 2>/dev/null || {
                mkdir -- "$NTL_TARGET$home/$path"
                chmod --reference="$NTL_TARGET/etc/skel/$path" "$NTL_TARGET$home/$path"
            }
            chown -h "$id:$group" "$NTL_TARGET$home/$path"
        done
        shopt -u globstar dotglob nullglob
    done
}

# ntl_identity_remove NOM… : comptes et leur dossier.
ntl_identity_remove() {
    local name code
    for name in "$@"; do
        if [ -z "$(ntl_identity_user "$name")" ]; then ntl_warn "Compte absent : $name"; continue; fi
        code=0
        userdel -r -f -- "$name" || code=$?
        # 12 : dossier ou courrier déjà absent.
        [ "$code" -eq 0 ] || [ "$code" -eq 12 ] || ntl_fail "Compte non retiré : $name"
        rm -f -- "$NTL_TARGET/etc/sudoers.d/ntlike-1-${name//[^A-Za-z0-9_-]/_}"
    done
}

ntl_identity_remove_groups() {
    local name
    for name in "$@"; do
        if ntl_identity_group_known "$name"; then groupdel -f -- "$name"; else ntl_warn "Groupe absent : $name"; fi
    done
}

# casper, live-config et ubiquity ne créent pas leur utilisateur si l'image a déjà un compte, et échouent si son numéro est pris.
ntl_identity_live() {
    local file
    for file in /usr/lib/user-setup/functions.sh /usr/lib/ubiquity/user-setup/functions.sh; do
        file=$NTL_TARGET$file
        if [ ! -f "$file" ] || grep -q NTLike "$file"; then continue; fi
        sed -i '/^is_system_user *() *{/a\
    # NTLike : les comptes de l'\''image ne comptent pas, et leur numéro reste à eux.\
    if db_get passwd/user-uid && [ "$RET" ] && grep -qs "^[^:]*:[^:]*:$RET:" "$ROOT/etc/passwd" "$ROOT/etc/group"; then db_set passwd/user-uid ""; fi\
    return 1' "$file"
    done
}

# ntl_identity_root lock|unlock
ntl_identity_root() {
    local hash
    hash=$(grep '^root:' "$NTL_TARGET/etc/shadow" | cut -d: -f2)
    if [ "$1" = lock ]; then usermod -L root
    elif [[ $hash =~ ^!*[*]?$ ]]; then ntl_warn 'root reste sans mot de passe : seules ses clés SSH ouvrent une session'
    else usermod -U root; fi
}
