# Partages réseau (linux.shares) : lignes de fstab, comptes dans un fichier lisible par root seul, signets du gestionnaire de fichiers.

# ntl_shares_packages [smb] [nfs] [kerberos] [files-smb] [files-nfs] [files] : ce qui manque, rien si tout est là. « files… » : ouverture de
# ces adresses dans le gestionnaire de fichiers, pour les bureaux présents.
ntl_shares_packages() {
    local item needed=() useful=() request=()
    for item in "$@"; do
        case $NTL_FAMILY:$item in
            *:smb) needed+=(cifs-utils); useful+=(keyutils) ;;
            debian:nfs) needed+=(nfs-common) ;;
            suse:nfs) needed+=(nfs-client) ;;
            *:nfs) needed+=(nfs-utils) ;;
            debian:kerberos) useful+=(krb5-user) ;;
            redhat:kerberos) useful+=(krb5-workstation) ;;
            suse:kerberos) useful+=(krb5-client) ;;
            *:files*)
                if command -v nautilus nemo caja thunar pcmanfm >/dev/null; then
                    case $NTL_FAMILY:$item in
                        debian:*) useful+=(gvfs-backends) ;;
                        suse:files-smb) useful+=(gvfs-backends gvfs-backend-samba) ;;
                        suse:*) useful+=(gvfs-backends) ;;
                        *:files-smb) useful+=(gvfs-smb) ;;
                        *:files-nfs) useful+=(gvfs-nfs) ;;
                        *) useful+=(gvfs) ;;
                    esac
                fi
                if command -v dolphin >/dev/null; then useful+=(kio-extras); fi ;;
        esac
    done
    for item in "${needed[@]}"; do ntl_installed "$item" || request+=(package "$item"); done
    for item in "${useful[@]}"; do ntl_installed "$item" || request+=(group "$item"); done
    [ "${#request[@]}" -eq 0 ] || ntl_packages_install "${request[@]}"
}

# Champ de fstab : l'espace, la tabulation, le croisillon et la barre oblique inverse y sont écrits en octal.
ntl_fstab_field() {
    local text=$1
    text=${text//\\/\\134}; text=${text// /\\040}; text=${text//$'\t'/\\011}; text=${text//#/\\043}
    printf '%s' "$text"
}

# ntl_share TYPE SOURCE DOSSIER OPTIONS : monte le partage à chaque démarrage. La ligne du même dossier est remplacée, avec son compte.
ntl_share() {
    local type=$1 source=$2 folder=$3 options=$4 field text='' login=''
    # Sur un poste en marche, lire le dossier attendrait le serveur : un montage à la demande y est déjà prêt.
    if [ "$NTL_MOMENT" = image ] && [ -d "$folder" ] && ! mountpoint -q "$folder" && [ -n "$(ls -A -- "$folder")" ]; then ntl_warn "$folder contient déjà des fichiers : le partage les cachera."; fi
    [ -d "$folder" ] || mkdir -p -- "$folder"
    field=$(ntl_fstab_field "$folder")
    if [ -e /etc/fstab ]; then
        login=$(NTL_FIELD=$field awk '!/^[[:space:]]*#/ && $2 == ENVIRON["NTL_FIELD"] && match($4, /credentials=[^,]+/) { file = substr($4, RSTART + 12, RLENGTH - 12) } END { print file }' /etc/fstab)
        text=$(NTL_FIELD=$field awk '/^[[:space:]]*#/ || $2 != ENVIRON["NTL_FIELD"]' /etc/fstab; printf x); text=${text%x}
    fi
    [ -z "$text" ] || [ "${text: -1}" = $'\n' ] || text+=$'\n'
    printf '%s%s %s %s %s 0 0\n' "$text" "$(ntl_fstab_field "$source")" "$field" "$type" "$(ntl_fstab_field "$options")" >/etc/fstab
    chmod 0644 /etc/fstab
    case $login in *..*) ;; /etc/ntlike-shares/*) NTL_FIELD=$login awk '!/^[[:space:]]*#/ && index("," $4 ",", ",credentials=" ENVIRON["NTL_FIELD"] ",") { used = 1 } END { exit !used }' /etc/fstab || rm -f -- "$login" ;; esac
    NTL_SHARES+=("$folder")
}

# ntl_share_account FICHIER COMPTE DOMAINE VARIABLE : compte qui ouvre un partage SMB. mount.cifs lit chaque valeur jusqu'à la fin de la ligne.
ntl_share_account() {
    local text="username=$2"$'\n'"password=${!4}"$'\n'
    [ -z "$3" ] || text+="domain=$3"$'\n'
    install -d -m 0755 -- "$(dirname -- "$1")"
    (umask 077; : >"$1")
    ntl_write "$1" 0600 "$text"
}

# ntl_share_computer FICHIER : compte de l'ordinateur, qui ouvre un partage avant que chacun y entre avec son ticket. Son nom vient des clés de la jonction ; sans elles,
# du nom de l'ordinateur.
ntl_share_computer() {
    local name=''
    if [ -e /etc/krb5.keytab ] && command -v klist >/dev/null; then name=$(klist -k /etc/krb5.keytab 2>/dev/null | awk '$2 ~ /^[^\/@]+\$@/ && name == "" { sub(/@.*/, "", $2); name = $2 } END { print name }') || name=''; fi
    if [ -z "$name" ]; then name=$(cat /proc/sys/kernel/hostname); name=${name%%.*}; name=${name:0:15}; name=${name^^}\$; fi
    install -d -m 0755 -- "$(dirname -- "$1")"
    ntl_write "$1" 0600 "username=$name"$'\n'
    # Celui de NFS n'a pas démarré tant que les clés manquaient.
    if ntl_live && [ -e /etc/krb5.keytab ] && systemctl cat rpc-gssd.service >/dev/null 2>&1; then systemctl start --no-block rpc-gssd.service || true; fi
}

# Dossiers dont le montage est relancé sur un poste en marche.
NTL_SHARES=()
ntl_shares_end() {
    local folder unit
    if ! ntl_live; then
        if [ -e /usr/lib/systemd/system/nfs-client.target ] && grep -qE '^[^#]+[[:space:]]nfs4?[[:space:]]' /etc/fstab; then systemctl --root=/ enable nfs-client.target || true; fi
        return 0
    fi
    systemctl daemon-reload
    for folder in "${NTL_SHARES[@]}"; do
        for unit in "$(systemd-escape --path --suffix=automount -- "$folder")" "$(systemd-escape --path --suffix=mount -- "$folder")"; do
            if systemctl cat "$unit" >/dev/null 2>&1; then systemctl restart --no-block "$unit" || true; break; fi
        done
    done
}

# ntl_share_bookmark ADRESSE NOM : signet des nouveaux comptes et de ceux de l'image, pour GNOME, Cinnamon, MATE, Xfce, Budgie et Plasma.
ntl_share_bookmark() {
    local home owner
    while IFS=: read -r owner home; do
        [ -d "$home" ] || continue
        ntl_bookmark_gtk "$home" "$owner" "$1" "$2"
        if command -v dolphin plasmashell >/dev/null; then ntl_bookmark_plasma "$home" "$owner" "$1" "$2"; fi
    done < <(echo root:/etc/skel; awk -F: '$3 >= 1000 && $3 < 60000 && $6 ~ /^\/home\// { print $1 ":" $6 }' /etc/passwd)
}

# ntl_bookmark_file DOSSIER COMPTE CHEMIN : crée le fichier et ses dossiers au nom du compte.
ntl_bookmark_file() {
    local path=$1 part parts
    [ ! -e "$1/$3" ] || return 0
    IFS=/ read -ra parts <<<"${3%/*}"
    for part in "${parts[@]}"; do
        path+=/$part
        [ -d "$path" ] || install -d -m 0700 -o "$2" -g "$(id -gn "$2")" -- "$path"
    done
    install -m 0644 -o "$2" -g "$(id -gn "$2")" /dev/null "$1/$3"
}

ntl_bookmark_gtk() {
    local file=.config/gtk-3.0/bookmarks text
    ntl_bookmark_file "$1" "$2" "$file"
    text=$(NTL_URI=$3 awk '$1 != ENVIRON["NTL_URI"]' "$1/$file")
    printf '%s%s %s\n' "${text:+$text$'\n'}" "$3" "$4" >"$1/$file"
}

# Sans numéro de version, Plasma ajoute lui-même ses emplacements d'origine à ceux du fichier.
ntl_bookmark_plasma() {
    local file=.local/share/user-places.xbel uri name text
    uri=$(ntl_xml "$3") name=$(ntl_xml "$4")
    ntl_bookmark_file "$1" "$2" "$file"
    text=$(cat -- "$1/$file")
    case $text in *"href=\"$uri\""*) return 0 ;; esac
    [ -n "$text" ] || text='<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE xbel>
<xbel xmlns:bookmark="http://www.freedesktop.org/standards/desktop-bookmarks">
</xbel>'
    printf '%s <bookmark href="%s">\n  <title>%s</title>\n  <info>\n   <metadata owner="http://freedesktop.org">\n    <bookmark:icon name="folder-remote"/>\n   </metadata>\n  </info>\n </bookmark>\n</xbel>\n' \
        "${text%</xbel>*}" "$uri" "$name" >"$1/$file"
}

ntl_xml() {
    local text=$1
    text=${text//&/"&amp;"}; text=${text//</"&lt;"}; text=${text//>/"&gt;"}; text=${text//\"/"&quot;"}
    printf '%s' "$text"
}
