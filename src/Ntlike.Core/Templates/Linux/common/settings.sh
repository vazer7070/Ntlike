# Réglages : valeurs de fichiers de configuration, réglages du catalogue.

# Contenu d'un fichier existant remplacé : droits, propriétaire et lien gardés.
ntl_setting_save() {
    ntl_vendor "$1"
    if [ -e "$NTL_TARGET$1" ]; then printf '%s' "$2" >"$NTL_TARGET$1"; else ntl_write "$1" 0644 "$2"; fi
}

# ntl_value FICHIER SECTION CLÉ [LIGNES] : les lignes de la clé deviennent LIGNES ; sans LIGNES, elles sont retirées. Les commentaires
# restent. Place : l'ancienne ligne, sinon après la ligne commentée, sinon la fin de la section. Pour ssh, « Match » et « Host » ouvrent
# une section et la casse des clés est indifférente. Bash seul : certaines racines n'ont pas awk.
ntl_value() {
    local path=$NTL_TARGET$1 section=$2 key=$3 new=${4:-} ssh='' line text name i here='' seen='' follow=''
    local last=-1 active=-1 comment=-1 lines=() drop=() out=()
    if [ ! -e "$path" ] && [[ $1 == /etc/* ]] && [ -f "$NTL_TARGET/usr$1" ]; then path=$NTL_TARGET/usr$1; fi
    if [ -e "$path" ]; then mapfile -t lines <"$path"; elif [ -z "$new" ]; then return 0; fi
    case $1 in */ssh_config | */sshd_config | */ssh_config.d/* | */sshd_config.d/*) ssh=1; shopt -s nocasematch ;; esac
    if [ -z "$section" ]; then here=1 seen=1; fi
    for i in "${!lines[@]}"; do
        line=${lines[i]} name=''
        if [ -n "$follow" ]; then
            drop[i]=1
            [[ $line == *\\ ]] || follow=''
            continue
        fi
        text=${line#"${line%%[![:space:]]*}"}
        if [ -n "$ssh" ]; then
            if [[ $text =~ ^(Match|Host)[[:space:]] ]]; then name=${text%"${text##*[![:space:]]}"}; fi
        elif [[ $text =~ ^\[(.*)\][[:space:]]*$ ]]; then name=${BASH_REMATCH[1]}
        fi
        if [ -n "$name" ]; then
            here=''
            if [ -n "$section" ] && [ "$name" = "$section" ]; then here=1 seen=1 last=$i; fi
            continue
        fi
        [ -n "$here" ] || continue
        if [ -n "$text" ]; then last=$i; fi
        if { [ -n "$new" ] && [ "$text" = "$new" ]; } || ntl_value_is "$text" "$key"; then
            if [ "$active" -lt 0 ]; then active=$i; else drop[i]=1; fi
            [[ $line != *\\ ]] || follow=1
        elif [ "$comment" -lt 0 ] && [[ $text == [\#\;]* ]]; then
            while [[ $text == [\#\;[:space:]]* ]]; do text=${text:1}; done
            if ntl_value_is "$text" "$key"; then comment=$i; fi
        fi
    done
    shopt -u nocasematch
    if [ -z "$new" ] && [ "$active" -lt 0 ]; then return 0; fi
    if [ -n "$new" ] && [ "$active" -lt 0 ] && [ "$comment" -lt 0 ] && [ -n "$seen" ] && [ "$last" -lt 0 ]; then out+=("$new"); fi
    for i in "${!lines[@]}"; do
        [ -z "${drop[i]:-}" ] || continue
        if [ "$i" -eq "$active" ]; then
            [ -z "$new" ] || out+=("$new")
            continue
        fi
        out+=("${lines[i]}")
        if [ -n "$new" ] && [ "$active" -lt 0 ]; then
            if [ "$i" -eq "$comment" ] || { [ "$comment" -lt 0 ] && [ "$i" -eq "$last" ]; }; then out+=("$new"); fi
        fi
    done
    if [ -z "$seen" ] && [ -n "$new" ]; then
        [ ${#lines[@]} -eq 0 ] || out+=('')
        if [ -n "$ssh" ]; then out+=("$section" "$new"); else out+=("[$section]" "$new"); fi
    fi
    if [ ${#out[@]} -eq 0 ]; then ntl_setting_save "$1" ''; else ntl_setting_save "$1" "$(printf '%s\n' "${out[@]}")"$'\n'; fi
}

# La ligne donne-t-elle une valeur à la clé ? Une clé d'apt qui finit par « :: » complète une liste : elle ne remplace rien.
ntl_value_is() {
    [[ $2 != *:: && $1 == "$2"* && ${1:${#2}} =~ ^([[:space:]=:]|$) ]]
}

# ntl_setting NOM : début d'un réglage du catalogue ; ntl_setting_end signale celui qui ne concerne rien dans ce système.
ntl_setting() {
    printf '%s\n' "$1"
    NTL_SETTING=$1 NTL_SETTING_DONE=''
}
ntl_setting_end() { [ -n "$NTL_SETTING_DONE" ] || ntl_warn "Sans objet dans ce système : $NTL_SETTING"; }

# Distributions reconnues par le catalogue : ubuntu debian fedora rhel suse arch.
ntl_setting_families() {
    local like=''
    # shellcheck disable=SC1091
    if [ -r "$NTL_TARGET/etc/os-release" ]; then like=$(. "$NTL_TARGET/etc/os-release"; printf '%s' "${ID_LIKE:-}"); fi
    case " $NTL_ID $like " in
        *' ubuntu '*) NTL_SETTING_FAMILIES='ubuntu debian' ;;
        *' debian '*) NTL_SETTING_FAMILIES=debian ;;
        *' rhel '* | *' centos '*) NTL_SETTING_FAMILIES=rhel ;;
        *) case $NTL_FAMILY in redhat) NTL_SETTING_FAMILIES=fedora ;; *) NTL_SETTING_FAMILIES=$NTL_FAMILY ;; esac ;;
    esac
}

ntl_setting_desktop() {
    local program
    case $1 in
        gnome) program=gnome-shell ;; kde) program=plasmashell ;; xfce) program=xfce4-session ;; mate) program=mate-session ;;
        lxqt) program=lxqt-session ;; budgie) program=budgie-panel ;; *) program=$1 ;;
    esac
    [ -e "$NTL_TARGET/usr/bin/$program" ]
}

ntl_setting_exists() {
    if [ -e "$NTL_TARGET$1" ] || [ -L "$NTL_TARGET$1" ]; then return 0; fi
    [[ $1 == /etc/* ]] && [ -e "$NTL_TARGET/usr$1" ]
}

# ntl_setting_if FAMILLES BUREAUX PRÉSENT ABSENT : l'opération concerne-t-elle ce système ? Vide = toujours.
ntl_setting_if() {
    local one found
    if [ -n "$1" ]; then
        [ -n "${NTL_SETTING_FAMILIES:-}" ] || ntl_setting_families
        found=''
        for one in $1; do case " $NTL_SETTING_FAMILIES " in *" $one "*) found=1 ;; esac; done
        [ -n "$found" ] || return 1
    fi
    if [ -n "$2" ]; then
        found=''
        for one in $2; do if ntl_setting_desktop "$one"; then found=1; fi; done
        [ -n "$found" ] || return 1
    fi
    if [ -n "$3" ] && ! ntl_setting_exists "$3"; then return 1; fi
    if [ -n "$4" ] && ntl_setting_exists "$4"; then return 1; fi
}

ntl_setting_sysctl() {
    NTL_SETTING_DONE=1
    ntl_value /etc/sysctl.d/zz-ntlike.conf '' "$1" "$1 = $2"
    ntl_sysctl_ufw "$1" "$2"
}

# ntl_sysctl_ufw CLÉ VALEUR : ufw applique ses propres valeurs après celles du système ; celle qu'il a déjà est remplacée.
ntl_sysctl_ufw() {
    local file=/etc/ufw/sysctl.conf key=${1//./\/}
    if [ -f "$NTL_TARGET$file" ] && grep -q "^$key *=" "$NTL_TARGET$file"; then ntl_value "$file" '' "$key" "$key=$2"; fi
}

# ntl_setting_file CHEMIN DROITS CONTENU
ntl_setting_file() {
    NTL_SETTING_DONE=1
    ntl_write "$@"
}

# Fichier où écrire une clé : dans le dossier de compléments d'openSUSE quand le programme en lit un, à la place du fichier complet.
ntl_setting_place() {
    local place=$1
    case $1 in
        /etc/login.defs) place=/etc/login.defs.d/zz-ntlike.defs ;;
        /etc/zypp/zypp.conf) place=/etc/zypp/zypp.conf.d/zz-ntlike.conf ;;
    esac
    if [ -e "$NTL_TARGET/usr$1" ] && [ -d "$NTL_TARGET${place%/*}" ]; then printf '%s' "$place"; else printf '%s' "$1"; fi
}

# ntl_setting_key FICHIER SECTION CLÉ LIGNE. sshd garde la première valeur lue : quand sshd_config ne lit pas sshd_config.d, la ligne va
# en tête de ce fichier. Ses lignes « Port » s'additionnent : les autres passent en commentaire.
ntl_setting_key() {
    local main=/etc/ssh/sshd_config file text
    NTL_SETTING_DONE=1
    case $1 in
        /etc/ssh/sshd_config.d/*)
            if [ "$3" = Port ]; then
                for file in "$NTL_TARGET$main" "$NTL_TARGET"/etc/ssh/sshd_config.d/*.conf; do
                    if [ -f "$file" ] && [ "$file" != "$NTL_TARGET$1" ]; then
                        sed -E -i --follow-symlinks 's/^[[:space:]]*[Pp][Oo][Rr][Tt][[:space:]]/#&/' "$file"
                    fi
                done
                ntl_ssh_selinux "${4##* }"
            fi
            if [ -f "$NTL_TARGET$main" ] && ! grep -qiE '^[[:space:]]*Include[[:space:]].*sshd_config\.d' "$NTL_TARGET$main"; then
                text=$(grep -vxF -- "$4" "$NTL_TARGET$main" || true)
                ntl_setting_save "$main" "$4"$'\n'"$text"$'\n'
                return 0
            fi ;;
    esac
    ntl_value "$(ntl_setting_place "$1")" "$2" "$3" "$4"
}

# ntl_setting_dconf local|greeter SCHÉMA CHEMIN CLÉ VALEUR [verrou] : valeur par défaut de tous les utilisateurs, ou de l'écran de connexion.
ntl_setting_dconf() {
    local file=/etc/dconf/db/local.d/90-ntlike profile=/etc/dconf/profile/user section=${3#/} text
    if ! grep -qsE "<schema [^>]*id=[\"']${2//./\\.}[\"']" "$NTL_TARGET"/usr/share/glib-2.0/schemas/*.xml; then return 0; fi
    NTL_SETTING_DONE=1
    if [ "$1" = greeter ]; then
        if [ -d "$NTL_TARGET/usr/share/gdm/dconf" ]; then file=/usr/share/gdm/dconf/95-ntlike
        else
            file=/etc/dconf/db/gdm.d/90-ntlike profile=/etc/dconf/profile/gdm
            [ -f "$NTL_TARGET$profile" ] || ntl_write "$profile" 0644 $'user-db:user\nsystem-db:gdm\nfile-db:/usr/share/gdm/greeter-dconf-defaults\n'
        fi
    elif [ ! -f "$NTL_TARGET$profile" ]; then ntl_write "$profile" 0644 $'user-db:user\nsystem-db:local\n'
    elif ! grep -qx 'system-db:local' "$NTL_TARGET$profile"; then
        text=$(grep '^user-db:' "$NTL_TARGET$profile" || true; echo system-db:local; grep -v '^user-db:' "$NTL_TARGET$profile" || true)
        ntl_setting_save "$profile" "$text"$'\n'
    fi
    ntl_value "$file" "${section%/}" "$4" "$4=$5"
    if [ -n "${6:-}" ] && ! grep -qsxF "$3$4" "$NTL_TARGET${file%/*}/locks/90-ntlike"; then
        mkdir -p "$NTL_TARGET${file%/*}/locks"
        printf '%s\n' "$3$4" >>"$NTL_TARGET${file%/*}/locks/90-ntlike"
    fi
    NTL_SETTING_DCONF=1
}

# ntl_setting_dconf_add BASE SCHÉMA CHEMIN CLÉ ÉLÉMENT : complète la liste déjà écrite par NTLike.
ntl_setting_dconf_add() {
    local file=/etc/dconf/db/local.d/90-ntlike line here='' list=''
    if [ -f "$NTL_TARGET$file" ]; then
        while IFS= read -r line; do
            case $line in
                '['*) if [ "$line" = "[$(printf '%s' "$3" | sed 's,^/,,; s,/$,,')]" ]; then here=1; else here=''; fi ;;
                "$4=["*) if [ -n "$here" ]; then list=${line#"$4=["}; list=${list%]}; fi ;;
            esac
        done <"$NTL_TARGET$file"
    fi
    case ", $list, " in *", $5, "*) NTL_SETTING_DONE=1; return 0 ;; esac
    ntl_setting_dconf "$1" "$2" "$3" "$4" "[${list:+$list, }$5]"
}

# ntl_setting_json FICHIER TEXTE : ajoute ces valeurs à un fichier JSON.
ntl_setting_json() {
    local path=$NTL_TARGET$1 text=$2
    NTL_SETTING_DONE=1
    ntl_vendor "$1"
    if [ -s "$path" ]; then
        if command -v python3 >/dev/null; then
            text=$(python3 -I - "$path" "$2" <<'PY'
import json, sys

def merge(old, new):
    if not (isinstance(old, dict) and isinstance(new, dict)):
        return new
    return {**old, **{k: merge(old.get(k), v) for k, v in new.items()}}

with open(sys.argv[1], encoding="utf-8-sig") as f:
    print(json.dumps(merge(json.load(f), json.loads(sys.argv[2])), ensure_ascii=False, indent=2))
PY
            )
        else
            cp -a -- "$path" "$path.ntlike-avant"
            ntl_warn "$1 remplacé : sans python3, l'ancien contenu est dans $1.ntlike-avant"
        fi
    fi
    ntl_setting_save "$1" "$text"$'\n'
}

# ntl_setting_xfconf CANAL PROPRIÉTÉ TYPE VALEUR : valeur par défaut de Xfce.
ntl_setting_xfconf() {
    local folder=/etc/xdg
    NTL_SETTING_DONE=1
    if ! command -v python3 >/dev/null; then ntl_warn "Réglage de Xfce impossible sans python3 : $2"; return 0; fi
    [ ! -d "$NTL_TARGET/etc/xdg/xdg-xubuntu" ] || folder=/etc/xdg/xdg-xubuntu
    folder=$NTL_TARGET$folder/xfce4/xfconf/xfce-perchannel-xml
    mkdir -p "$folder"
    python3 -I - "$folder/$1.xml" "$@" <<'PY'
import os, sys
import xml.etree.ElementTree as ET

path, channel, name, kind, value = sys.argv[1:]
root = ET.parse(path).getroot() if os.path.exists(path) else ET.Element("channel", name=channel, version="1.0")
node = root
for part in name.strip("/").split("/"):
    child = next((p for p in node.findall("property") if p.get("name") == part), None)
    if child is None:
        child = ET.SubElement(node, "property", name=part, type="empty")
    node = child
node.set("type", kind)
node.set("value", value)
with open(path, "w", encoding="utf-8") as f:
    f.write('<?xml version="1.0" encoding="UTF-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n")
PY
}

ntl_setting_mode() {
    [ -e "$NTL_TARGET$1" ] || return 0
    NTL_SETTING_DONE=1
    chmod -- "$2" "$NTL_TARGET$1"
}

# ntl_setting_link CHEMIN CIBLE. Pendant la construction, /etc/resolv.conf est une copie de celui de l'hôte : elle passe derrière le lien,
# pour la suite de l'étape.
ntl_setting_link() {
    NTL_SETTING_DONE=1
    mkdir -p -- "$(dirname -- "$NTL_TARGET$1")"
    if [ "$NTL_MOMENT" = image ] && [ "$1" = /etc/resolv.conf ] && [[ $2 == /run/* ]] && [ -f "$NTL_TARGET$1" ] && [ ! -e "$NTL_TARGET$2" ]; then
        ntl_write "$2" 0644 "$(cat "$NTL_TARGET$1")"$'\n'
    fi
    ln -sfn -- "$2" "$NTL_TARGET$1"
}

# ntl_setting_unit system|user NOM enabled|disabled|masked : une unité absente ne compte pas.
ntl_setting_unit() {
    local name=$2 verb
    [ "$1" = system ] || name=user/$2
    [ -n "$(ntl_service_find "$name")" ] || return 0
    NTL_SETTING_DONE=1
    case $3 in enabled) ntl_service unmask "$name"; verb=enable ;; disabled) verb=disable ;; *) verb=mask ;; esac
    ntl_service "$verb" "$name"
}

# ntl_setting_command COMMANDE : son échec est signalé, les autres réglages continuent.
ntl_setting_command() {
    local code=0
    NTL_SETTING_DONE=1
    set +e
    (set -euo pipefail; eval "$1")
    code=$?
    set -e
    [ "$code" -eq 0 ] || ntl_warn "Échec du réglage : $NTL_SETTING"
}

# Le nom existe-t-il dans les dépôts ? Dans le doute, oui : c'est alors l'installation qui échoue.
ntl_setting_in_repository() {
    local found
    case $NTL_FAMILY in
        debian) found=$(apt-cache policy "$1" 2>/dev/null) && [[ $found != '' && $found != *'Candidate: (none)'* ]] ;;
        redhat) ! found=$(dnf -q repoquery "$1" 2>/dev/null) || [ -n "$found" ] ;;
        arch) pacman -Si -- "$1" >/dev/null 2>&1 ;;
    esac
}

# Paquets dont un réglage a besoin, s'ils manquent. Un paquet absent des dépôts de cette version n'arrête pas les autres.
ntl_setting_packages() {
    local name missing=() found=()
    for name in "$@"; do
        case $NTL_FAMILY in
            debian) grep -qx installed <<<"$(dpkg-query -W -f '${db:Status-Status}\n' "$name" 2>/dev/null)" || missing+=("$name") ;;
            arch) pacman -Qq -- "$name" >/dev/null 2>&1 || missing+=("$name") ;;
            *) rpm -q --quiet -- "$name" || missing+=("$name") ;;
        esac
    done
    [ ${#missing[@]} -gt 0 ] || return 0
    case $NTL_FAMILY in debian) apt-get -q update ;; arch) pacman -Sy --noconfirm ;; esac
    for name in "${missing[@]}"; do
        if ntl_setting_in_repository "$name"; then found+=("$name"); else ntl_warn "Paquet absent des dépôts : $name"; fi
    done
    missing=("${found[@]}")
    [ ${#missing[@]} -gt 0 ] || return 0
    case $NTL_FAMILY in
        debian) apt-get -y -q install "${missing[@]}" ;;
        redhat) ntl_dnf_install "${missing[@]}" ;;
        suse) zypper --non-interactive install --no-recommends "${missing[@]}" ;;
        arch) pacman -S --noconfirm --needed "${missing[@]}" ;;
        *) ntl_warn "Paquets à ajouter : ${missing[*]}" ;;
    esac
}

# « Éteint » le temps d'écrire la règle, sinon ufw la charge dans le noyau en marche, celui de la machine qui construit.
ntl_setting_ufw() {
    local file=/etc/ufw/ufw.conf state code=0
    state=$(sed -n 's/^ENABLED=//p' "$NTL_TARGET$file" | tail -n 1)
    ntl_value "$file" '' ENABLED ENABLED=no
    ufw "$@" || code=$?
    ntl_value "$file" '' ENABLED "ENABLED=${state:-no}"
    return "$code"
}

# GRUB. Debian et Ubuntu lisent /etc/default/grub.d, même si GRUB n'est installé que plus tard ; ailleurs, /etc/default/grub seulement.
ntl_setting_grub_file() {
    if [ "$NTL_FAMILY" = debian ] || grep -qs 'default/grub\.d' "$NTL_TARGET"/usr/sbin/grub-mkconfig "$NTL_TARGET"/usr/bin/grub-mkconfig "$NTL_TARGET"/usr/sbin/grub2-mkconfig; then
        printf /etc/default/grub.d/zz-ntlike-settings.cfg
    else printf /etc/default/grub; fi
}

ntl_setting_grub() {
    local value=$2
    value=${value//\\/\\\\} value=${value//\"/\\\"} value=${value//\$/\\\$} value=${value//\`/\\\`}
    ntl_value "$(ntl_setting_grub_file)" '' "$1" "$1=\"$value\""
    NTL_SETTING_DONE=1 NTL_SETTING_BOOT=1
}

# ntl_setting_kernel add|remove ARGUMENT : ajouter remplace une valeur déjà donnée ; « ARG » retire aussi « ARG=… ».
# shellcheck disable=SC2016
ntl_setting_kernel() {
    local file name=${2%%=*} text='' line word kept
    file=$(ntl_setting_grub_file)
    if [ "$file" != /etc/default/grub ]; then
        if [ -f "$NTL_TARGET$file" ]; then text=$(cat "$NTL_TARGET$file")$'\n'; else text=$'# Écrit par NTLike.\n'; fi
        # Les lignes déjà écrites pour cet argument : la dernière demande compte.
        kept=''
        while IFS= read -r line; do
            case $line in
                "ntlike_sans '$2'" | "ntlike_sans '$name'") ;;
                *"_DEFAULT $2\"") ;;
                *"_DEFAULT $name="*) [ "$name" != console ] || kept+=$line$'\n' ;;
                *) kept+=$line$'\n' ;;
            esac
        done <<<"${text%$'\n'}"
        text=$kept
        case $text in
            *'ntlike_sans() '*) ;;
            *) text+='ntlike_sans() { for v in GRUB_CMDLINE_LINUX GRUB_CMDLINE_LINUX_DEFAULT; do r=; eval "s=\$$v"; for a in $s; do case $a in "$1" | "$1="*) ;; *) r="$r $a" ;; esac; done; eval "$v=\${r# }"; done; }'$'\n' ;;
        esac
        line="GRUB_CMDLINE_LINUX_DEFAULT=\"\$GRUB_CMDLINE_LINUX_DEFAULT $2\""
        if [ "$1" = remove ]; then text+="ntlike_sans '$2'"$'\n'
        else
            [ "$name" = console ] || text+="ntlike_sans '$name'"$'\n'
            text+=$line$'\n'
        fi
        ntl_setting_save "$file" "$text"
    else
        # Une entrée de démarrage par noyau (Fedora, RHEL) : grubby les corrige toutes, y compris celles à venir.
        for line in GRUB_CMDLINE_LINUX GRUB_CMDLINE_LINUX_DEFAULT; do
            text=$(sed -n "s/^$line=[\"']\{0,1\}\([^\"']*\)[\"']\{0,1\}\$/\1/p" "$NTL_TARGET$file" 2>/dev/null | tail -n 1 || true)
            kept=''
            for word in $text; do
                case $word in
                    "$2") ;;
                    "$name" | "$name="*) [ "$name" != console ] || kept+=" $word" ;;
                    *) kept+=" $word" ;;
                esac
            done
            if [ "$1" = add ] && [ "$line" = GRUB_CMDLINE_LINUX ]; then kept+=" $2"; fi
            if [ "$kept" != "${text:+ $text}" ]; then ntl_value "$file" '' "$line" "$line=\"${kept# }\""; fi
        done
        if [ -f "$NTL_TARGET/etc/kernel/cmdline" ]; then
            kept=''
            text=$(cat "$NTL_TARGET/etc/kernel/cmdline")
            for word in $text; do
                case $word in "$2") ;; "$name" | "$name="*) [ "$name" != console ] || kept+=" $word" ;; *) kept+=" $word" ;; esac
            done
            [ "$1" = remove ] || kept+=" $2"
            ntl_setting_save /etc/kernel/cmdline "${kept# }"$'\n'
        fi
        if command -v grubby >/dev/null && [ -d /boot/loader/entries ] && [ -n "$(ls -A /boot/loader/entries)" ]; then
            if [ "$1" = add ]; then grubby --update-kernel=ALL --args="$2"; else grubby --update-kernel=ALL --remove-args="$2"; fi
        fi
    fi
    NTL_SETTING_DONE=1 NTL_SETTING_BOOT=1
}

# Après le dernier réglage : base dconf, et menu de démarrage quand un chargeur est déjà installé.
ntl_setting_finish() {
    local file
    if [ -n "${NTL_SETTING_DCONF:-}" ]; then
        if command -v dconf >/dev/null; then dconf update; else ntl_warn 'Réglages du bureau sans effet : il manque le programme dconf'; fi
    fi
    [ -n "${NTL_SETTING_BOOT:-}" ] || return 0
    for file in /boot/grub/grub.cfg /boot/grub2/grub.cfg; do
        [ -s "$NTL_TARGET$file" ] || continue
        if command -v update-grub >/dev/null; then update-grub
        elif command -v grub2-mkconfig >/dev/null; then grub2-mkconfig -o "$file"
        elif command -v grub-mkconfig >/dev/null; then grub-mkconfig -o "$file"; fi
        return 0
    done
}

# ntl_setting_environment NOM VALEUR : pour tous les utilisateurs. /etc/environment ne remplace pas « $NOM » ; le profil et systemd, si.
ntl_setting_environment() {
    case $2 in
        *\$*)
            ntl_value /etc/profile.d/zz-ntlike.sh '' "export $1" "export $1=\"$2\""
            ntl_value /etc/environment.d/90-ntlike.conf '' "$1" "$1=\"$2\"" ;;
        *) ntl_value /etc/environment '' "$1" "$1=\"$2\"" ;;
    esac
}
