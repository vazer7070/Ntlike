# Menu de démarrage (mot de passe, fond, thème) et écran de démarrage de Plymouth.

# Menu ----------------------------------------------------------------------------------------------------------------------
#
# Tout passe par des fichiers à part, que les mises à jour de GRUB ne remplacent pas ; le menu fait plus tard, par l'installeur ou avec le
# disque, les lit aussi.

NTL_BOOT_NAME=root

ntl_boot_folder() { case $NTL_FAMILY in redhat | suse) printf /boot/grub2 ;; *) printf /boot/grub ;; esac; }

# Empreinte de BOOT_PASSWORD pour GRUB, sur la sortie standard ; le mot de passe ne passe que par des tuyaux.
ntl_boot_hash() {
    local tool hash=''
    for tool in grub-mkpasswd-pbkdf2 grub2-mkpasswd-pbkdf2; do
        if command -v "$tool" >/dev/null; then
            hash=$(printf '%s\n%s\n' "$BOOT_PASSWORD" "$BOOT_PASSWORD" | LC_ALL=C "$tool" 2>/dev/null | grep -aoE 'grub\.pbkdf2\.sha512\.[0-9]+\.[0-9A-Fa-f]+\.[0-9A-Fa-f]+' || true)
            break
        fi
    done
    if [ -z "$hash" ] && command -v python3 >/dev/null; then
        hash=$(printf '%s' "$BOOT_PASSWORD" | python3 -c 'import hashlib, os, sys
salt = os.urandom(64)
print("grub.pbkdf2.sha512.10000.%s.%s" % (salt.hex().upper(), hashlib.pbkdf2_hmac("sha512", sys.stdin.buffer.read(), salt, 10000).hex().upper()))')
    fi
    printf '%s' "$hash"
}

# ntl_boot_password : BOOT_PASSWORD est demandé pour modifier une entrée ou ouvrir la console ; les entrées démarrent sans lui.
ntl_boot_password() {
    local hash file folder text
    ntl_boot_editor
    if [ -z "$(ntl_boot_grub)" ] && [ -n "$(ntl_boot_loader)" ]; then return 0; fi
    # GRUB lit le clavier en QWERTY, sans accents ni touches mortes.
    if [ -n "$(printf '%s' "$BOOT_PASSWORD" | LC_ALL=C tr -d ' -~')" ]; then ntl_warn 'Mot de passe du menu avec un caractère que GRUB ne permet pas de taper.'; fi
    hash=$(ntl_boot_hash)
    if [ -z "$hash" ]; then
        ntl_provide "$(case $NTL_FAMILY in redhat | suse) echo grub2-mkpasswd-pbkdf2 ;; *) echo grub-mkpasswd-pbkdf2 ;; esac)" grub-common grub2-tools-minimal grub2 grub || true
        hash=$(ntl_boot_hash)
    fi
    [ -n "$hash" ] || ntl_fail 'Mot de passe du menu non posé : grub-mkpasswd-pbkdf2 et python3 absents.'
    folder=$(ntl_boot_folder)
    case $NTL_FAMILY in
        redhat)
            # Le menu de la distribution lit ce fichier, et ses entrées démarrent déjà sans mot de passe.
            ntl_boot_secret "$folder/user.cfg" "GRUB2_PASSWORD=$hash"$'\n'
            for file in "$NTL_TARGET"/boot/efi/EFI/*/grub.cfg; do if grep -qs 'user\.cfg' "$file"; then file=${file#"$NTL_TARGET"}; ntl_boot_secret "${file%/*}/user.cfg" "GRUB2_PASSWORD=$hash"$'\n'; fi; done
            if [ ! -s "$NTL_TARGET$folder/grub.cfg" ] || grep -q 'user\.cfg' "$NTL_TARGET$folder/grub.cfg"; then return 0; fi ;;
        suse)
            # Le fichier de YaST, qui sait ainsi le relire.
            ntl_boot_secret /etc/grub.d/42_password "#! /bin/sh
exec tail -n +3 \$0
# File created by YaST and next YaST run probably overwrite it
set superusers=\"$NTL_BOOT_NAME\"
password_pbkdf2 $NTL_BOOT_NAME $hash
export superusers
set unrestricted_menu=\"y\"
export unrestricted_menu
" 0700
            ntl_setting_grub GRUB_DISABLE_RECOVERY true ;;
        *)
            # Les entrées que les scripts écriront ensuite reçoivent toutes cette option : elles démarrent sans mot de passe.
            ntl_boot_secret /etc/grub.d/01_ntlike "#!/bin/sh
exec tail -n +3 \"\$0\"
# Mot de passe du menu, écrit par NTLike.
set superusers=\"$NTL_BOOT_NAME\"
export superusers
password_pbkdf2 $NTL_BOOT_NAME $hash
menuentry_id_option=\"--unrestricted --id\"
export menuentry_id_option
" 0700
            ntl_boot_recovery ;;
    esac
    # shellcheck disable=SC2034
    NTL_SETTING_BOOT=1
    ntl_setting_finish
    # Un menu refait garde les droits de l'ancien, que tout le monde pouvait lire.
    for file in "$NTL_TARGET"/boot/grub/grub.cfg "$NTL_TARGET"/boot/grub2/grub.cfg; do if [ -f "$file" ]; then chmod 0600 "$file"; fi; done
    text=$(cat "$NTL_TARGET"/boot/grub/grub.cfg "$NTL_TARGET"/boot/grub2/grub.cfg 2>/dev/null || true)
    if [ -n "$text" ] && ! grep -q '^ *password_pbkdf2 ' <<<"$text"; then ntl_warn 'Le menu de démarrage ne demande pas le mot de passe.'; fi
}

# ntl_boot_secret CHEMIN CONTENU [DROITS] : lisible par root seul, dès sa création.
ntl_boot_secret() {
    mkdir -p -- "$(dirname -- "$NTL_TARGET$1")"
    ( umask 077; ntl_write "$1" "${3:-0600}" "$2" )
}

# Les entrées de secours ouvrent une session root sans mot de passe : elles passent dans un sous-menu qui le demande.
ntl_boot_recovery() {
    if [ "$(ntl_setting_grub_file)" = /etc/default/grub ]; then ntl_setting_grub GRUB_DISABLE_RECOVERY true; return; fi
    # shellcheck disable=SC2016
    ntl_write /etc/default/grub.d/zzz-ntlike-password.cfg 0644 '# Écrit par NTLike : les entrées de secours viennent de /etc/grub.d/11_ntlike.
NTLIKE_RECOVERY=${GRUB_DISABLE_RECOVERY:-false}
export NTLIKE_RECOVERY
GRUB_DISABLE_RECOVERY=true
'
    # shellcheck disable=SC2016
    ntl_write /etc/grub.d/11_ntlike 0755 '#!/bin/sh
# Écrit par NTLike : entrées de secours, avec le mot de passe du menu.
set -e
[ "${NTLIKE_RECOVERY:-true}" != true ] || exit 0
entries=$(
    for script in "${0%/*}/10_linux" "${0%/*}/20_linux_xen"; do
        if [ -x "$script" ]; then GRUB_DISABLE_RECOVERY=false "$script" 2>/dev/null || true; fi
    done | awk '\''
        /^[ \t]*menuentry .*-recovery-/ { inside = 1; sub(/[$]menuentry_id_option/, "--id") }
        inside { print }
        /^[ \t]*}[ \t]*$/ { inside = 0 }'\''
)
[ -n "$entries" ] || exit 0
case ${LANG:-} in fr*) title=Secours ;; *) title=Recovery ;; esac
printf "submenu %s --id ntlike-recovery {\n%s\n}\n" "$title" "$entries"
'
}

# Chargeur d'un poste sans GRUB : systemd-boot n'a pas de mot de passe, seule la modification des entrées s'interdit.
ntl_boot_loader() { local file; for file in "$NTL_TARGET"/boot/loader/loader.conf "$NTL_TARGET"/efi/loader/loader.conf "$NTL_TARGET"/boot/efi/loader/loader.conf; do if [ -f "$file" ]; then printf '%s' "$file"; return; fi; done; }
ntl_boot_grub() { command -v grub-mkconfig || command -v grub2-mkconfig || true; }
ntl_boot_editor() {
    local file
    file=$(ntl_boot_loader)
    if [ -z "$file" ]; then return 0; fi
    sed -i '/^[[:space:]]*editor[[:space:]]/d' "$file"
    if [ -s "$file" ] && [ -n "$(tail -c 1 "$file")" ]; then echo >>"$file"; fi
    echo 'editor no' >>"$file"
    if [ -z "$(ntl_boot_grub)" ]; then ntl_warn 'systemd-boot : pas de mot de passe, la modification des entrées est interdite.'; fi
}

# ntl_picture FICHIER DESTINATION [png] : image que GRUB et Plymouth savent lire, DESTINATION.png ou DESTINATION.jpg, dans NTL_PICTURE. La
# construction l'a déjà convertie s'il le fallait ; sinon, un programme du système s'en charge.
ntl_picture() {
    local head file=$1 to=$2 program
    rm -f -- "${to:?}.png" "${to:?}.jpg"
    mkdir -p -- "$(dirname -- "$to")"
    head=$(od -An -v -tx1 -N 29 -- "$file" | tr -d ' \n')
    NTL_PICTURE=''
    case $head in
        # PNG de 8 bits au plus, non entrelacé.
        89504e470d0a1a0a????????????????????????????????0[1248]??000000) NTL_PICTURE=$to.png ;;
        # JPEG simple, en couleurs ou en gris : ni progressif, ni CMJN.
        ffd8*) if [ "${3:-}" != png ] && ! LC_ALL=C grep -aqP '\xff(?:[\xc1-\xc3\xc5-\xc7\xc9-\xcb\xcd-\xcf]\x00[\x0b\x11\x14]|\xc0\x00\x14)' "$file"; then NTL_PICTURE=$to.jpg; fi ;;
    esac
    if [ -n "$NTL_PICTURE" ]; then install -m 0644 -- "$file" "$NTL_PICTURE"; return; fi
    NTL_PICTURE=$to.png
    for program in magick convert ffmpeg python3; do
        command -v "$program" >/dev/null || continue
        case $program in
            ffmpeg) ffmpeg -nostdin -loglevel error -y -i "$file" -frames:v 1 -pix_fmt rgba "$to.png" </dev/null ;;
            python3) python3 -c 'import sys
from PIL import Image
Image.open(sys.argv[1]).convert("RGBA").save(sys.argv[2])' "$file" "$to.png" 2>/dev/null ;;
            *) "$program" "$file" -auto-orient -interlace none -depth 8 "PNG32:$to.png" ;;
        esac || rm -f -- "${to:?}.png"
        if [ -s "$to.png" ]; then chmod 0644 "$to.png"; return; fi
    done
    NTL_PICTURE=''
    return 1
}

# ntl_boot_unpack ENTRÉE DOSSIER : dossier ou archive de l'ordinateur, copié dans DOSSIER.
ntl_boot_unpack() {
    local path=$1
    mkdir -p -- "$2"
    if [ -d "$path" ]; then cp -RL -- "$path/." "$2/"
    elif [ "$(head -c 2 -- "$path" | tr -d '\0')" = PK ]; then
        if command -v unzip >/dev/null; then unzip -q "$path" -d "$2"; else python3 -m zipfile -e "$path" "$2"; fi
    else tar -xf "$path" --no-same-owner -C "$2"; fi
    chmod -R u+rwX,go+rX -- "$2"
}

# Premier fichier de ce nom, le moins profond d'abord : ntl_boot_find DOSSIER MOTIF
ntl_boot_find() { find "$1" -name "$2" -type f -printf '%d %p\n' | sort -k1,1n -k2 | sed -n '1s/^[0-9]* //p'; }

# ntl_boot_menu fond|theme FICHIER : FICHIER est une entrée de l'ordinateur, ou un chemin absolu de l'image.
ntl_boot_menu() {
    local store=$NTL_TARGET/usr/share/ntlike/boot path=$2 work file
    case $path in /*) path=$NTL_TARGET$path; [ -e "$path" ] || ntl_fail "Absent de l'image : $2" ;; *) path=$NTL_DIR/inputs/$path ;; esac
    if [ -z "$(ntl_boot_grub)" ] && [ -n "$(ntl_boot_loader)" ]; then ntl_warn "Images du menu non posées : systemd-boot n'en montre pas."; return 0; fi
    rm -rf -- "${store:?}"
    mkdir -p -- "$store"
    if [ "$1" = theme ]; then
        work=$(mktemp -d)
        ntl_boot_unpack "$path" "$work"
        file=$(ntl_boot_find "$work" theme.txt)
        [ -n "$file" ] || ntl_fail 'Thème de GRUB sans theme.txt.'
        cp -RL -- "${file%/*}" "$store/theme"
        rm -rf --one-file-system -- "${work:?}"
    else
        ntl_picture "$path" "$store/background" || ntl_fail 'Image illisible par GRUB, et aucun programme pour la convertir.'
        ntl_boot_background "${NTL_PICTURE##*/}"
    fi
    for file in /usr/share/grub/unicode.pf2 /usr/share/grub2/unicode.pf2 /boot/grub2/fonts/unicode.pf2 /boot/grub/fonts/unicode.pf2; do
        if [ -f "$NTL_TARGET$file" ]; then cp -- "$NTL_TARGET$file" "$store/"; break; fi
    done
    ntl_boot_pictures
    ntl_vendor /etc/default/grub
    # shellcheck disable=SC2034
    NTL_SETTING_BOOT=1
    ntl_setting_finish
}

# Thème qui ne montre que le fond, pour un GRUB sans « background_image » : ntl_boot_background IMAGE
ntl_boot_background() {
    base64 -d <<<'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGO4cOECAATkAnECaf5bAAAAAElFTkSuQmCC' >"$store/select_c.png"
    printf 'title-text: ""
desktop-image: "%s"
desktop-image-scale-method: "stretch"
desktop-color: "#000000"
+ boot_menu {
  left = 10%%
  top = 25%%
  width = 80%%
  height = 50%%
  item_color = "#ffffff"
  selected_item_color = "#000000"
  selected_item_pixmap_style = "select_*.png"
  item_height = 24
  item_padding = 8
  item_spacing = 4
}
+ label {
  id = "__timeout__"
  left = 0
  top = 85%%
  width = 100%%
  align = "center"
  color = "#ffffff"
  text = "%%d"
}
' "$1" >"$store/background.txt"
}

# Le chargeur UEFI signé de Fedora et de Red Hat n'a pas la commande « background_image » : une fonction de ce nom, que GRUB n'appelle qu'à
# défaut de la commande, montre l'image par un thème. « if » n'y verrait rien : une commande inconnue y passe pour réussie.
#
# Script du menu : les images sont recopiées à côté de grub.cfg, que GRUB sait lire même si la racine est chiffrée ou dans LVM.
ntl_boot_pictures() {
    # shellcheck disable=SC2016
    ntl_write /etc/grub.d/06_ntlike 0755 '#!/bin/sh
# Écrit par NTLike : fond ou thème du menu.
set -e
store=/usr/share/ntlike/boot
folder='"$(ntl_boot_folder)"'
[ -d "$store" ] || exit 0
copy() {
    rm -rf -- "${1:?}/ntlike"
    mkdir -p -- "$1/ntlike"
    cp -R -- "$store/." "$1/ntlike/"
}
copy "$folder"
# Anciens RHEL en UEFI : grub.cfg est sur la partition EFI, avec ses fichiers.
for file in /boot/efi/EFI/*/grub.cfg; do
    if grep -qs "BEGIN /etc/grub.d/00_header" "$file"; then copy "${file%/*}" || true; fi
done
serial=
case " ${GRUB_TERMINAL_OUTPUT:-} ${GRUB_TERMINAL:-} " in *" serial "*) serial=" serial" ;; esac
if [ -f "$store/background.txt" ]; then cat <<EOF
# Appelée si GRUB ne connaît pas cette commande.
function background_image {
  insmod gfxmenu
  set theme=\$prefix/ntlike/background.txt
  export theme
}
EOF
fi
cat <<EOF
# Signé dans les chargeurs UEFI, la police est à côté des images ailleurs.
if loadfont unicode ; then
  set ntlike=y
elif loadfont \$prefix/ntlike/unicode.pf2 ; then
  set ntlike=y
fi
if [ x\$ntlike = xy ] ; then
  set gfxmode=${GRUB_GFXMODE:-auto}
  if [ x\$feature_all_video_module = xy ] ; then
    insmod all_video
  else
    load_video
  fi
  insmod gfxterm
  # Avant le fond, que GRUB refuse tant que le menu est en texte.
  terminal_output gfxterm$serial
EOF
for module in png jpeg tga; do
    if [ -n "$(find "$store" -name "*.$(echo "$module" | sed "s/jpeg/jp*g/")" -print)" ]; then echo "  insmod $module"; fi
done
if [ -f "$store/theme/theme.txt" ]; then
    echo "  insmod gfxmenu"
    (cd "$store" && find theme -name "*.pf2" -print) | sort | while IFS= read -r font; do printf "  loadfont \"\$prefix/ntlike/%s\"\n" "$font"; done
    printf "  set theme=\$prefix/ntlike/theme/theme.txt\n  export theme\n"
else
    for picture in "$store"/background.png "$store"/background.jpg; do
        [ -f "$picture" ] || continue
        cat <<EOF
  unset theme
  insmod gfxterm_background
  set menu_color_normal=white/black
  set menu_color_highlight=black/light-gray
  set color_normal=white/black
  set color_highlight=black/light-gray
  export color_normal
  export color_highlight
  background_image -m stretch \$prefix/ntlike/${picture##*/}
EOF
    done
fi
echo fi
'
}

# Écran de démarrage ---------------------------------------------------------------------------------------------------------
#
# Le thème « ntlike » part de celui du système ou de l'utilisateur, dans son propre dossier : une mise à jour ne le remplace pas.

NTL_SPLASH=/usr/share/plymouth/themes

# ntl_splash_key FICHIER CLÉ : première valeur de la clé dans un fichier .plymouth.
ntl_splash_key() { sed -n "s/^[[:space:]]*$2[[:space:]]*=[[:space:]]*//p" "$1" | tr -d '\r' | sed -n 1p; }

# Fichier .plymouth du thème en service, hors celui de NTLike.
ntl_splash_current() {
    local file name=''
    if [ -f "$NTL_SPLASH/ntlike/base" ]; then name=$(cat "$NTL_SPLASH/ntlike/base"); fi
    for file in /etc/plymouth/plymouthd.conf /usr/share/plymouth/plymouthd.defaults; do
        if [ -z "$name" ] && [ -f "$file" ]; then name=$(ntl_splash_key "$file" Theme); fi
        if [ "$name" = ntlike ]; then name=''; fi
    done
    if [ -z "$name" ]; then
        name=$(readlink -f "$NTL_SPLASH/default.plymouth" 2>/dev/null || true)
        name=$(basename "${name:-none}" .plymouth)
    fi
    if [ "$name" != ntlike ] && [ -f "$NTL_SPLASH/$name/$name.plymouth" ]; then printf '%s' "$NTL_SPLASH/$name/$name.plymouth"; fi
}

ntl_splash_plugins() { local folder; folder=$(plymouth --get-splash-plugin-path 2>/dev/null || true); printf '%s' "${folder%/}"; }

# ntl_splash_plugin MODULE : module de Plymouth, installé s'il manque.
ntl_splash_plugin() {
    local packages package
    if [ -e "$(ntl_splash_plugins)/$1.so" ]; then return 0; fi
    case $NTL_FAMILY:$1 in
        debian:two-step) packages=(plymouth-theme-spinner plymouth-themes) ;;
        debian:*) packages=(plymouth-themes) ;;
        *) packages=("plymouth-plugin-$1") ;;
    esac
    for package in "${packages[@]}"; do
        ntl_install "$package" || true
        if [ -e "$(ntl_splash_plugins)/$1.so" ]; then return 0; fi
    done
    return 1
}

# ntl_boot_splash [theme=FICHIER] [logo=FICHIER] [caché] : entrée de l'ordinateur, ou chemin absolu de l'image. Le logo remplace celui du
# thème ; « caché » : un réglage retire cet écran, les paramètres du noyau ne changent pas.
ntl_boot_splash() {
    local option theme='' logo='' hidden='' base='' images='' module='' work new file
    for option in "$@"; do
        if [ "$option" = caché ]; then hidden=1; continue; fi
        file=${option#*=}
        case $file in /*) [ -e "$file" ] || ntl_fail "Absent de l'image : $file" ;; *) file=$NTL_DIR/inputs/$file ;; esac
        printf -v "${option%%=*}" '%s' "$file"
    done
    if ! ntl_provide plymouthd plymouth plymouth plymouth plymouth; then ntl_warn 'Écran de démarrage non changé : Plymouth absent.'; return 0; fi
    if ! ntl_splash_text; then return 0; fi
    work=$(mktemp -d) new=$work/new
    mkdir -p -- "$new"
    if [ -n "$theme" ]; then
        ntl_boot_unpack "$theme" "$work/theme"
        base=$(ntl_boot_find "$work/theme" '*.plymouth')
        [ -n "$base" ] || ntl_fail 'Thème de Plymouth sans fichier .plymouth.'
        module=$(ntl_splash_key "$base" ModuleName)
        ntl_splash_plugin "$module" || ntl_fail "Module de Plymouth absent : $module"
        # Les chemins du thème sont ceux qu'il aurait une fois installé.
        images=$(ntl_splash_key "$base" ImageDir) images=${images%/}
        images=$(dirname "${base%/*}")/${images##*/}
        [ -d "$images" ] || images=${base%/*}
    else
        base=$(ntl_splash_current)
        if [ -n "$base" ]; then
            module=$(ntl_splash_key "$base" ModuleName) images=$(ntl_splash_key "$base" ImageDir)
            [ -d "$images" ] || images=${base%/*}
        fi
    fi
    if [ -n "$base" ]; then
        cp -RL -- "$images/." "$new/" 2>/dev/null || true
        if [ "$(readlink -f "$images")" != "$(readlink -f "${base%/*}")" ]; then cp -RL -- "${base%/*}/." "$new/" 2>/dev/null || true; fi
        find "$new" -maxdepth 1 \( -name '*.plymouth' -o -name base \) -type f -delete
        file=$(ntl_splash_key "$base" ScriptFile)
        tr -d '\r' <"$base" | sed -E "s|^[[:space:]]*ImageDir[[:space:]]*=.*|ImageDir=$NTL_SPLASH/ntlike|; s|^[[:space:]]*ScriptFile[[:space:]]*=.*|ScriptFile=$NTL_SPLASH/ntlike/${file##*/}|" >"$new/ntlike.plymouth"
    fi
    if [ -n "$logo" ]; then
        ntl_picture "$logo" "$work/logo" png || ntl_fail 'Logo illisible par Plymouth, et aucun programme pour le convertir.'
        ntl_splash_logo "$module" "$new" "$work/logo.png"
    fi
    if [ -z "$theme" ] && [ -n "$base" ]; then basename "$base" .plymouth >"$new/base"; fi
    find "$new" -type d -exec chmod 0755 {} + -o -type f -exec chmod 0644 {} +
    rm -rf -- "${NTL_SPLASH:?}/ntlike"
    mkdir -p -- "$NTL_SPLASH"
    cp -R -- "$new" "$NTL_SPLASH/ntlike"
    rm -rf --one-file-system -- "${work:?}"
    ntl_splash_default "$hidden"
}

# Texte de l'écran graphique (phrase d'un disque chiffré). L'initramfs de Debian et d'Ubuntu exige aussi les polices et fc-cache.
ntl_splash_text() {
    local folder
    folder=$(ntl_splash_plugins)
    if [ "$NTL_FAMILY" = debian ]; then
        if command -v fc-cache >/dev/null && compgen -G "$folder/label*.so" >/dev/null; then return 0; fi
        ntl_install plymouth-label fontconfig || true
        if ! command -v fc-cache >/dev/null && [ -d /etc/initramfs-tools ]; then ntl_warn 'Écran de démarrage non changé : paquets plymouth-label et fontconfig absents.'; return 1; fi
    elif [ "$NTL_FAMILY" != arch ] && ! compgen -G "$folder/label*.so" >/dev/null; then ntl_install plymouth-plugin-label || true; fi
}

# ntl_splash_logo MODULE DOSSIER LOGO : à la place du logo du thème, ou dans un thème simple si le sien ne se remplace pas.
ntl_splash_logo() {
    local module=$1 folder=$2 file found='' width=0
    case $module in
        two-step)
            if [ -f "$folder/throbber-0001.png" ]; then width=$((16#$(od -An -v -tx1 -j 16 -N 4 -- "$folder/throbber-0001.png" | tr -d ' \n'))); fi
            # Kubuntu : le logo est l'animation même.
            if [ "$width" -le 100 ]; then
                cp -- "$3" "$folder/watermark.png"
                sed -i -E 's/^(UseFirmwareBackground)=.*/\1=false/; s/^(WatermarkVerticalAlignment)=.*/\1=.382/; s/^(DialogVerticalAlignment)=\.382.*/\1=.7/; s/^(TitleVerticalAlignment)=\.382.*/\1=.6/' "$folder/ntlike.plymouth"
                grep -q '^WatermarkVerticalAlignment=' "$folder/ntlike.plymouth" || sed -i 's/^ImageDir=.*/&\nWatermarkHorizontalAlignment=.5\nWatermarkVerticalAlignment=.382/' "$folder/ntlike.plymouth"
                return
            fi ;;
        script)
            # Xubuntu dessine son animation à un endroit fixe, sur un logo d'une autre taille.
            if [ ! -f "$folder/xubuntu-logo.script" ]; then
                while IFS= read -r file; do cp -- "$3" "$file"; found=1; done < <(find "$folder" -type f -iname '*logo*.png')
            fi
            if [ -n "$found" ]; then
                # Debian écrit son nom sous le logo : une image vide le remplace.
                if [ -f "$folder/debian.png" ]; then base64 -d <<<'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNgYAAAAAMAASsJTYQAAAAASUVORK5CYII=' >"$folder/debian.png"; fi
                return
            fi ;;
    esac
    ntl_splash_plugin script || ntl_fail 'Module « script » de Plymouth absent.'
    find "${folder:?}" -mindepth 1 -delete
    cp -- "$3" "$folder/logo.png"
    base64 -d <<<'iVBORw0KGgoAAAANSUhEUgAAAAwAAAAMCAQAAAD8fJRsAAAAQUlEQVR42mP4zwCFPv+rgNAHxocJ3vwPAzchkhBhdOADkbiJIXETJIGpHqyHAWghNlCFRwKnUTgtx+NcnB7EGiQA29XueaAJnM4AAAAASUVORK5CYII=' >"$folder/dot.png"
    printf '[Plymouth Theme]\nName=NTLike\nDescription=Logo\nModuleName=script\n\n[script]\nImageDir=%s\nScriptFile=%s\n' "$NTL_SPLASH/ntlike" "$NTL_SPLASH/ntlike/ntlike.script" >"$folder/ntlike.plymouth"
    cat >"$folder/ntlike.script" <<'SCRIPT'
Window.SetBackgroundTopColor(0, 0, 0);
Window.SetBackgroundBottomColor(0, 0, 0);

width = Window.GetWidth();
height = Window.GetHeight();
centre = Window.GetX() + width / 2;
middle = Window.GetY() + height * 0.4;
line = Window.GetY() + height * 0.75;

logo.image = Image("logo.png");
scale = 1;
if (logo.image.GetWidth() > width * 0.6) scale = width * 0.6 / logo.image.GetWidth();
if (logo.image.GetHeight() * scale > height * 0.4) scale = height * 0.4 / logo.image.GetHeight();
if (scale < 1) logo.image = logo.image.Scale(logo.image.GetWidth() * scale, logo.image.GetHeight() * scale);
logo.sprite = Sprite(logo.image);
logo.sprite.SetPosition(centre - logo.image.GetWidth() / 2, middle - logo.image.GetHeight() / 2, 1);

dot.image = Image("dot.png");
dot.step = dot.image.GetWidth() * 2;
for (i = 0; i < 3; i++) {
    dots[i] = Sprite(dot.image);
    dots[i].SetPosition(centre - dot.image.GetWidth() / 2 + (i - 1) * dot.step, line, 1);
    dots[i].SetOpacity(0);
}

time = 0;
asking = 0;
fun refresh() {
    global.time++;
    for (i = 0; i < 3; i++) {
        if (asking) dots[i].SetOpacity(0);
        else dots[i].SetOpacity(0.55 + 0.45 * Math.Sin(time / 8 - i));
    }
}
Plymouth.SetRefreshFunction(refresh);

fun clear() {
    global.asking = 0;
    global.prompt.sprite = NULL;
    for (i = 0; bullets[i]; i++) bullets[i] = NULL;
}

fun password(text, count) {
    clear();
    global.asking = 1;
    global.prompt.image = Image.Text(text, 1, 1, 1);
    global.prompt.sprite = Sprite(prompt.image);
    prompt.sprite.SetPosition(centre - prompt.image.GetWidth() / 2, line - prompt.image.GetHeight() * 2, 2);
    for (i = 0; i < count; i++) {
        global.bullets[i] = Sprite(dot.image);
        bullets[i].SetPosition(centre + (i - count / 2) * dot.step, line, 2);
    }
}
Plymouth.SetDisplayPasswordFunction(password);
Plymouth.SetDisplayNormalFunction(clear);

message.sprite = Sprite();
fun show(text) {
    global.message.image = Image.Text(text, 1, 1, 1);
    message.sprite.SetImage(message.image);
    message.sprite.SetPosition(centre - message.image.GetWidth() / 2, Window.GetY() + height * 0.9, 2);
}
Plymouth.SetMessageFunction(show);
SCRIPT
}

# ntl_splash_default [1] : thème en service et paramètres du noyau, sauf si l'écran est caché. L'étape « kernel-initramfs » refait l'initramfs.
ntl_splash_default() {
    local text
    if command -v plymouth-set-default-theme >/dev/null; then plymouth-set-default-theme ntlike
    else ntl_value /etc/plymouth/plymouthd.conf Daemon Theme Theme=ntlike; fi
    if [ "$NTL_FAMILY" = debian ] && command -v update-alternatives >/dev/null; then
        update-alternatives --install "$NTL_SPLASH/default.plymouth" default.plymouth "$NTL_SPLASH/ntlike/ntlike.plymouth" 500
        update-alternatives --set default.plymouth "$NTL_SPLASH/ntlike/ntlike.plymouth"
    fi
    if [ -f /etc/mkinitcpio.conf ]; then
        # Lu après 60-ntlike.conf, qui fixe les étapes d'un disque produit.
        # shellcheck disable=SC2016
        ntl_write /etc/mkinitcpio.conf.d/90-ntlike-plymouth.conf 0644 'ntlike_hooks=()
for ntlike_hook in "${HOOKS[@]}"; do
    [ "$ntlike_hook" != plymouth ] || continue
    ntlike_hooks+=("$ntlike_hook")
    case $ntlike_hook in udev | systemd) ntlike_hooks+=(plymouth) ;; esac
done
HOOKS=("${ntlike_hooks[@]}")
unset ntlike_hook ntlike_hooks
'
    fi
    [ -z "${1:-}" ] || return 0
    ntl_setting_kernel add splash
    if [ "$NTL_FAMILY" = redhat ]; then ntl_setting_kernel add rhgb; fi
    text=$(cat /etc/default/grub /etc/default/grub.d/*.cfg /etc/kernel/cmdline 2>/dev/null | grep -v '^[[:space:]]*#' || true)
    # Une console série ferait passer Plymouth en mode texte.
    if grep -qE 'console=tty(S|AMA)' <<<"$text"; then ntl_setting_kernel add plymouth.ignore-serial-consoles; fi
    ntl_setting_finish
}
