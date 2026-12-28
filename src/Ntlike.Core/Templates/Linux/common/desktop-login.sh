# Bureau : programmes de l'ouverture de session, et image des comptes.

# ntl_desktop_autostart_stop NOM[.desktop]… : programmes que le système, le modèle des comptes ou un compte lance à chaque session et qui n'y
# sont plus lancés. Le fichier reste, caché : une mise à jour de son paquet ne le ramène pas.
ntl_desktop_autostart_stop() {
    local name file text found program unit
    for name in "$@"; do
        name=${name%.desktop}.desktop found='' program='' unit=''
        for file in /etc/xdg/autostart /usr/etc/xdg/autostart /etc/xdg/*/autostart /usr/share/{gnome,mate}/autostart /etc/skel/.config/autostart /home/*/.config/autostart; do
            file=$file/$name
            [ -f "$file" ] || continue
            found=1
            if [ -z "$program" ]; then program=$(sed -nE 's/^Exec[[:space:]]*=[[:space:]]*"?([^" ]+).*/\1/p' "$file" | sed -n 1p); fi
            if grep -qE '^(X-GNOME-HiddenUnderSystemd|X-systemd-skip)[[:space:]]*=[[:space:]]*true' "$file"; then unit=1; fi
            if [ -L "$file" ]; then
                # Un lien mène à l'application du menu, qui garde la sienne.
                text=$(cat -- "$file")
                unlink "$file"
                printf '%s\n' "$text" >"$file"
                chown --reference="${file%/*}" "$file"
            fi
            case $file in
                /usr/etc/*) file=${file#/usr} ;;
                /usr/share/*)
                    # gnome-session, cinnamon-session et mate-session lisent /usr/local/share d'abord.
                    text=${file/share/local/share}
                    mkdir -p "${text%/*}"
                    cat "$file" >"$text"
                    file=$text
                    ;;
            esac
            ntl_desktop_ini "$file" 'Desktop Entry' Hidden true
        done
        if [ -n "$unit" ]; then ntl_desktop_autostart_unit "${name%.desktop}" "${program##*/}"; fi
        [ -n "$found" ] || ntl_warn "Rien de ce nom à l'ouverture de session : ${name%.desktop}"
    done
}

# ntl_desktop_autostart_unit NOM PROGRAMME : GNOME et KDE lancent eux-mêmes certains de ces programmes, par un service de l'utilisateur.
ntl_desktop_autostart_unit() {
    local file list=()
    if [ -f "/usr/lib/systemd/user/$1.service" ]; then
        list=("$1.service")
    elif [ -n "$2" ]; then
        for file in /usr/lib/systemd/user/*.service; do
            if [ -f "$file" ] && [ "$(sed -nE 's/^ExecStart=[-:@+!]*"?([^" ]+).*/\1/p' "$file" | sed -n '1s/.*\///p')" = "$2" ]; then list+=("${file##*/}"); fi
        done
    fi
    [ ${#list[@]} -gt 0 ] || return 0
    mkdir -p /etc/systemd/user
    for file in "${list[@]}"; do ln -sfn /dev/null "/etc/systemd/user/$file"; done
}

# ntl_desktop_autostart FICHIER CONTENU TERMINAL : entrée lancée à chaque session. systemd, qui la lance pour GNOME et KDE, ignore Terminal=.
# shellcheck disable=SC2016
ntl_desktop_autostart() {
    local content=$2 open=/usr/local/lib/ntlike/terminal
    if [ "$3" = true ]; then
        ntl_write "$open" 0755 '#!/bin/bash
# NTLike : exécute la commande dans le terminal du bureau.
for name in xdg-terminal-exec x-terminal-emulator gnome-terminal ptyxis kgx konsole xfce4-terminal mate-terminal qterminal alacritty kitty foot xterm; do
    command -v "$name" >/dev/null || continue
    case $name in
        xdg-terminal-exec | kitty | foot) exec "$name" "$@" ;;
        gnome-terminal | ptyxis | kgx) exec "$name" -- "$@" ;;
        xfce4-terminal | mate-terminal) exec "$name" -x "$@" ;;
        *) exec "$name" -e "$@" ;;
    esac
done
exec "$@"
'
        content=$(sed -E "s|^Exec=|&$open |; s|^Terminal=.*|Terminal=false|" <<<"$content")
    fi
    mkdir -p /etc/xdg/autostart
    printf '%s\nX-GNOME-Autostart-enabled=true\n' "$content" >"/etc/xdg/autostart/$1.desktop"
    chmod 0644 "/etc/xdg/autostart/$1.desktop"
}

# Image commune à tous les comptes.
NTL_FACE=/usr/local/share/ntlike/face.png

# ntl_desktop_face ENTRÉE|CHEMIN FICHIER : image d'un compte, en PNG de 512 points au plus : AccountsService refuse plus de 1 Mo. Échoue, avec
# un avertissement, si l'image n'est pas utilisable.
ntl_desktop_face() {
    local from=$1 to=$2 name size
    case $from in /*) ;; *) from=$NTL_DIR/inputs/$from ;; esac
    if [ ! -f "$from" ]; then ntl_warn "Image absente : $1"; return 1; fi
    mkdir -p -- "${to%/*}"
    rm -f -- "$to"
    for name in gdk-pixbuf-thumbnailer magick convert gm python3 rsvg-convert ffmpeg; do
        command -v "$name" >/dev/null || continue
        case $name in
            gdk-pixbuf-thumbnailer) gdk-pixbuf-thumbnailer -s 512 "$from" "$to" ;;
            magick | convert) "$name" "${from}[0]" -auto-orient -resize '512x512>' "png:$to" ;;
            gm) gm convert "${from}[0]" -auto-orient -resize '512x512>' "png:$to" ;;
            python3) python3 -c 'import sys
from PIL import Image, ImageOps
image = ImageOps.exif_transpose(Image.open(sys.argv[1])).convert("RGBA")
image.thumbnail((512, 512))
image.save(sys.argv[2], "PNG")' "$from" "$to" ;;
            rsvg-convert) rsvg-convert --keep-aspect-ratio -w 512 -h 512 -o "$to" "$from" ;;
            ffmpeg) ffmpeg -nostdin -y -i "$from" -frames:v 1 -vf "scale='min(512,iw)':'min(512,ih)':force_original_aspect_ratio=decrease" -f image2 -c:v png "$to" ;;
        esac >/dev/null 2>&1 || true
        if [ -s "$to" ]; then break; fi
        rm -f -- "$to"
    done
    if [ ! -s "$to" ]; then
        size=$(stat -L -c %s -- "$from")
        if [ "$size" -gt 1048576 ]; then ntl_warn "Image des comptes de plus de 1 Mo, et aucun outil pour la réduire : ${1##*/}"; return 1; fi
        # Les écrans de connexion reconnaissent le format au contenu.
        cat -- "$from" >"$to"
    fi
    chmod 0644 "$to"
}

# ntl_desktop_face_link FICHIER DOSSIER [PROPRIÉTAIRE] : ~/.face pour GNOME, Cinnamon, MATE et LightDM ; ~/.face.icon pour KDE et SDDM.
ntl_desktop_face_link() {
    rm -f -- "$2/.face" "$2/.face.icon"
    cat -- "$1" >"$2/.face"
    chmod 0644 "$2/.face"
    ln -s .face "$2/.face.icon"
    if [ -n "${3:-}" ]; then chown -h "$3" "$2/.face" "$2/.face.icon"; fi
    if command -v restorecon >/dev/null; then restorecon "$2/.face" "$2/.face.icon" 2>/dev/null || true; fi
}

# ntl_desktop_face_user FICHIER COMPTE… : image de ces comptes.
ntl_desktop_face_user() {
    local from=$1 name home number group type session file folder=/var/lib/AccountsService
    shift
    for name in "$@"; do
        IFS=: read -r _ _ number group _ home _ <<<"$(getent passwd -- "$name" || true)"
        if [ -z "$number" ]; then ntl_warn "Compte absent : $name"; continue; fi
        if [ -d "$home" ] && [ "$home" != / ]; then ntl_desktop_face_link "$from" "$home" "$number:$group"; fi
        if [ -d "$folder" ] || [ -d /usr/share/accountsservice ]; then
            mkdir -p "$folder/icons" "$folder/users"
            cat -- "$from" >"$folder/icons/$name"
            chmod 0644 "$folder/icons/$name"
            file=$folder/users/$name
            if [ ! -f "$file" ]; then
                # Avec ce fichier, AccountsService ne lit plus le modèle : la session choisie par le preset y passe.
                type=standard
                case " $(id -nG "$name") " in *' sudo '* | *' wheel '* | *' admin '*) type=administrator ;; esac
                session=''
                if [ -f "/etc/accountsservice/user-templates/$type" ]; then session=$(sed -n 's/^Session=//p' "/etc/accountsservice/user-templates/$type"); fi
                if [ -n "$session" ]; then ntl_desktop_ini "$file" User Session "$session"; fi
            fi
            ntl_desktop_ini "$file" User Icon "$folder/icons/$name"
            chmod 0600 "$file"
            if command -v restorecon >/dev/null; then restorecon -R "$folder" 2>/dev/null || true; fi
        fi
        # Un SDDM qui ne lit pas AccountsService n'entre pas dans un dossier personnel fermé.
        for file in /usr/bin/sddm-greeter*; do
            if [ -f "$file" ] && ! LC_ALL=C grep -qaP 'A\x00c\x00c\x00o\x00u\x00n\x00t\x00s\x00S\x00e\x00r\x00v' "$file"; then
                mkdir -p /usr/share/sddm/faces
                cat -- "$from" >"/usr/share/sddm/faces/$name.face.icon"
                break
            fi
        done
    done
}

# ntl_desktop_face_all ENTRÉE|CHEMIN : image des comptes présents et à venir, ceux de l'installeur et d'un domaine compris.
ntl_desktop_face_all() {
    local name type file users=()
    ntl_desktop_face "$1" "$NTL_FACE" || return 0
    ntl_desktop_face_link "$NTL_FACE" /etc/skel
    for type in standard administrator; do
        if [ -f "/usr/share/accountsservice/user-templates/$type" ] || [ -f "/etc/accountsservice/user-templates/$type" ]; then
            if [ ! -f "/etc/accountsservice/user-templates/$type" ]; then
                mkdir -p /etc/accountsservice/user-templates
                cat "/usr/share/accountsservice/user-templates/$type" >"/etc/accountsservice/user-templates/$type"
            fi
            ntl_desktop_ini "/etc/accountsservice/user-templates/$type" User Icon "$NTL_FACE"
        fi
    done
    # Avant ces modèles (AlmaLinux 9, Ubuntu 20.04), chaque compte donne l'image à sa première session.
    if [ ! -d /etc/accountsservice/user-templates ] && [ -d /usr/share/accountsservice ]; then ntl_desktop_session_line face "$NTL_FACE"; fi
    for file in /usr/share/sddm/faces/.face.icon /usr/share/sddm/themes/*/faces/.face.icon; do
        if [ -e "$file" ] || [ -L "$file" ]; then
            rm -f -- "$file"
            cat "$NTL_FACE" >"$file"
            chmod 0644 "$file"
        fi
    done
    while IFS=: read -r name _ type _; do
        if [ "$type" -ge 1000 ] && [ "$type" -lt 60000 ]; then users+=("$name"); fi
    done </etc/passwd
    if [ ${#users[@]} -gt 0 ]; then ntl_desktop_face_user "$NTL_FACE" "${users[@]}"; fi
}
