# Bureau : environnement, connexion, apparence, applications, dconf. Les réglages valent pour les nouveaux comptes et pour ceux qui n'ont
# pas encore ouvert de session.
#
# Ce que l'environnement lit dans /etc y est écrit. Le reste (Xfce, bureau des comptes) se fait à la première session de chaque compte, par
# /usr/local/lib/ntlike/desktop-session.

NTL_DESKTOP_SESSION=/usr/local/lib/ntlike/desktop-session

# ntl_desktop_ini FICHIER SECTION CLÉ VALEUR : clé écrite ou remplacée ; SECTION sans les crochets extérieurs (« A][B » pour KDE).
ntl_desktop_ini() {
    local file=$1 section=$2 key=$3 value=$4 line current='' done='' name text=()
    ntl_vendor "$file"
    mkdir -p -- "${file%/*}"
    if [ -f "$file" ]; then
        while IFS= read -r line || [ -n "$line" ]; do
            case $line in
                '['*']'*)
                    if [ -z "$done" ] && [ "$current" = "$section" ]; then text+=("$key=$value") done=1; fi
                    current=${line#[}
                    current=${current%]*}
                    ;;
                [\#\;]*) ;;
                *=*)
                    name=${line%%=*}
                    name=${name%"${name##*[![:space:]]}"}
                    if [ "$current" = "$section" ] && [ "${name#"${name%%[![:space:]]*}"}" = "$key" ]; then
                        if [ -z "$done" ]; then text+=("$key=$value") done=1; fi
                        continue
                    fi
                    ;;
            esac
            text+=("$line")
        done <"$file"
    fi
    if [ -z "$done" ]; then
        if [ "$current" != "$section" ] || [ ! -f "$file" ]; then text+=("[$section]"); fi
        text+=("$key=$value")
    fi
    printf '%s\n' "${text[@]}" >"$file"
}

# ntl_desktop_ini_drop FICHIER CLÉ… : clés mises en commentaire, partout dans le fichier.
ntl_desktop_ini_drop() {
    local file=$1 key
    [ -f "$file" ] || return 0
    shift
    for key in "$@"; do sed -i -E "s/^[[:space:]]*${key//./\\.}[[:space:]]*=/#&/" "$file"; done
}

# Environnements présents, dans NTL_DESKTOPS.
ntl_desktop_present() {
    NTL_DESKTOPS=()
    if [ -x /usr/bin/gnome-shell ]; then NTL_DESKTOPS+=(gnome); fi
    if [ -x /usr/bin/plasmashell ]; then NTL_DESKTOPS+=(kde); fi
    if [ -x /usr/bin/xfce4-session ]; then NTL_DESKTOPS+=(xfce); fi
    if [ -x /usr/bin/cinnamon-session ] || [ -x /usr/bin/cinnamon ]; then NTL_DESKTOPS+=(cinnamon); fi
    if [ -x /usr/bin/mate-session ]; then NTL_DESKTOPS+=(mate); fi
    if [ -x /usr/bin/lxqt-session ]; then NTL_DESKTOPS+=(lxqt); fi
    if [ -x /usr/bin/budgie-panel ] || [ -x /usr/bin/budgie-desktop ]; then NTL_DESKTOPS+=(budgie); fi
}

ntl_desktop_has() {
    local name
    ntl_desktop_present
    for name in "$@"; do case " ${NTL_DESKTOPS[*]} " in *" $name "*) return 0 ;; esac; done
    return 1
}

# Au moins un environnement, sinon l'avertit une fois par étape.
ntl_desktop_any() {
    ntl_desktop_present
    [ ${#NTL_DESKTOPS[@]} -eq 0 ] || return 0
    [ -n "${NTL_DESKTOP_NONE:-}" ] || ntl_warn 'Aucun environnement de bureau dans ce système'
    NTL_DESKTOP_NONE=1
    return 1
}

# Paquets d'un environnement et de son gestionnaire de connexion, dans NTL_FOUND ; un nom inconnu est un paquet ou un groupe des dépôts.
ntl_desktop_packages() {
    local text
    case $NTL_FAMILY/$1 in
        debian/gnome) if [ "$NTL_ID" = ubuntu ]; then text='ubuntu-desktop-minimal'; else text='gnome-core gdm3'; fi ;;
        debian/kde) text='kde-plasma-desktop sddm sddm-theme-breeze' ;;
        debian/xfce) text='xfce4 lightdm lightdm-gtk-greeter' ;;
        debian/cinnamon) text='cinnamon-core lightdm' ;;
        debian/mate) text='mate-desktop-environment lightdm' ;;
        debian/lxqt) text='lxqt-core sddm' ;;
        debian/budgie) text='budgie-desktop lightdm' ;;
        redhat/gnome) if [ "$NTL_ID" = fedora ]; then text='@gnome-desktop gdm'; else text='@graphical-server-environment'; fi ;;
        redhat/kde) text='@kde-desktop sddm' ;;
        redhat/*) case $1 in xfce | cinnamon | mate | budgie) text="@$1-desktop lightdm" ;; lxqt) text='@lxqt-desktop sddm' ;; *) text=$1 ;; esac ;;
        suse/gnome) text='patterns-gnome-gnome_basis gdm' ;;
        suse/kde) text='patterns-kde-kde_plasma sddm' ;;
        suse/xfce) text='patterns-xfce-xfce_basis lightdm' ;;
        suse/mate) text='patterns-mate-mate_basis lightdm' ;;
        suse/lxqt) text='patterns-lxqt-lxqt sddm' ;;
        suse/cinnamon) text='cinnamon lightdm' ;;
        suse/budgie) text='budgie-desktop lightdm' ;;
        arch/gnome) text='gnome gdm' ;;
        arch/kde) text='plasma-meta konsole dolphin sddm' ;;
        arch/xfce) text='xfce4 lightdm lightdm-gtk-greeter' ;;
        arch/cinnamon) text='cinnamon lightdm lightdm-gtk-greeter gnome-terminal' ;;
        arch/mate) text='mate lightdm lightdm-gtk-greeter' ;;
        arch/lxqt) text='lxqt breeze-icons sddm' ;;
        arch/budgie) text='budgie lightdm lightdm-gtk-greeter' ;;
        *) text=$1 ;;
    esac
    read -r -a NTL_FOUND <<<"$text"
}

# Gestionnaires de connexion présents, dans NTL_FOUND.
ntl_desktop_managers() {
    local name
    NTL_FOUND=()
    for name in gdm3 gdm sddm plasmalogin lightdm lxdm ly greetd; do
        if [ -f "/usr/lib/systemd/system/$name.service" ] && [ ! -L "/usr/lib/systemd/system/$name.service" ]; then NTL_FOUND+=("$name"); fi
    done
}

# Gestionnaire actif, sur la sortie.
ntl_desktop_manager() {
    local link
    link=$(readlink /etc/systemd/system/display-manager.service || true)
    link=${link##*/}
    if [ -z "$link" ] && [ -f /etc/X11/default-display-manager ]; then link=$(head -n 1 /etc/X11/default-display-manager); fi
    link=${link##*/}
    link=${link%.service}
    if [ -z "$link" ] || [ "$link" = display-manager ]; then
        ntl_desktop_managers
        link=${NTL_FOUND[0]:-}
    fi
    printf '%s' "$link"
}

# ntl_desktop_install ENVIRONNEMENT : installé, avec son gestionnaire de connexion ; le système démarre en mode graphique.
ntl_desktop_install() {
    local name wanted='' before link
    ntl_desktop_packages "$1"
    before=" ${NTL_FOUND[*]} "
    if [ "$NTL_FAMILY" = debian ]; then
        # Sans question : le gestionnaire choisi est posé ensuite.
        export DEBIAN_FRONTEND=noninteractive
    fi
    ntl_kernel_packages "${NTL_FOUND[@]}"
    ntl_desktop_managers
    for name in "${NTL_FOUND[@]}"; do case $before in *" $name "* | *" ${name%3} "*) wanted=$name ;; esac; done
    if [ -z "$wanted" ]; then
        case $1 in gnome) wanted='gdm3 gdm' ;; kde | lxqt) wanted='sddm plasmalogin' ;; xfce | cinnamon | mate | budgie) wanted='lightdm' ;; esac
        for name in $wanted ${NTL_FOUND[0]:-}; do case " ${NTL_FOUND[*]} " in *" $name "*) wanted=$name; break ;; esac; done
    fi
    case " ${NTL_FOUND[*]} " in
        *" ${wanted:-?} "*) ntl_desktop_manager_set "$wanted" ;;
        *) ntl_warn "Aucun gestionnaire de connexion : le système démarrera en mode texte" ;;
    esac
    link=/usr/lib/systemd/system/graphical.target
    if [ -f "$link" ]; then ln -sfn "$link" /etc/systemd/system/default.target; fi
}

# ntl_desktop_manager_set NOM : gestionnaire de connexion au démarrage.
ntl_desktop_manager_set() {
    local name path
    ntl_desktop_managers
    for name in "${NTL_FOUND[@]}"; do if [ "$name" != "$1" ]; then systemctl disable "$name.service" >/dev/null 2>&1 || true; fi; done
    if [ "$NTL_FAMILY" = debian ]; then
        path=$(command -v "$1" || true)
        printf '%s\n' "${path:-/usr/sbin/$1}" >/etc/X11/default-display-manager
        if command -v debconf-set-selections >/dev/null; then printf '%s shared/default-x-display-manager select %s\n' "$1" "$1" | debconf-set-selections || true; fi
    fi
    if [ -f "/usr/lib/X11/displaymanagers/$1" ] && command -v update-alternatives >/dev/null; then
        update-alternatives --set default-displaymanager "/usr/lib/X11/displaymanagers/$1" || true
    fi
    if [ -f /etc/sysconfig/displaymanager ]; then ntl_desktop_sysconfig DISPLAYMANAGER "$1"; fi
    ln -sfn "/usr/lib/systemd/system/$1.service" /etc/systemd/system/display-manager.service
    systemctl enable --force "$1.service" >/dev/null 2>&1 || true
}

ntl_desktop_sysconfig() {
    local file=/etc/sysconfig/displaymanager
    sed -i "/^$1=/d" "$file"
    printf '%s="%s"\n' "$1" "$2" >>"$file"
}

# Paquets qui font un environnement, dans NTL_FOUND ; ce qui n'a servi qu'à eux part avec eux.
ntl_desktop_core() {
    local text name pattern
    case $1 in
        gnome) text='gnome-shell gnome-shell-* gnome-session gnome-session-* ubuntu-session ubuntu-desktop ubuntu-desktop-minimal gnome-core gnome task-gnome-desktop mutter gnome-control-center gnome-initial-setup nautilus yaru-theme-gnome-shell patterns-gnome-*' ;;
        kde) text='plasma-desktop plasma-workspace plasma-workspace-* kde-plasma-desktop kubuntu-desktop kde-standard kde-full task-kde-desktop kwin kwin-* plasma-meta plasma6-desktop plasma6-workspace plasma6-session* kwin6* sddm-theme-* dolphin konsole patterns-kde-*' ;;
        xfce) text='xfce4 xfce4-* xfdesktop4* xfwm4* thunar xubuntu-desktop* task-xfce-desktop xfdesktop xfwm4-* patterns-xfce-*' ;;
        cinnamon) text='cinnamon cinnamon-* nemo* muffin* task-cinnamon-desktop ubuntucinnamon-desktop* patterns-cinnamon-*' ;;
        mate) text='mate-desktop-environment* mate-desktop mate-panel mate-session-manager mate-control-center mate-settings-daemon marco caja* task-mate-desktop ubuntu-mate-desktop* ubuntu-mate-core patterns-mate-*' ;;
        lxqt) text='lxqt lxqt-* task-lxqt-desktop lubuntu-desktop* pcmanfm-qt* patterns-lxqt-*' ;;
        budgie) text='budgie-desktop budgie-core* budgie-* ubuntu-budgie-desktop*' ;;
        *) text=$1 ;;
    esac
    NTL_FOUND=()
    read -r -a text <<<"$text"
    while IFS= read -r name; do
        for pattern in "${text[@]}"; do
            # shellcheck disable=SC2053
            if [[ $name == $pattern ]]; then NTL_FOUND+=("$name"); break; fi
        done
    done < <(
        case $NTL_FAMILY in
            debian) dpkg-query -W -f '${db:Status-Status} ${Package}\n' | sed -n 's/^installed //p' ;;
            redhat | suse) rpm -qa --qf '%{NAME}\n' ;;
            arch) pacman -Qq ;;
        esac)
}

# ntl_desktop_keep PAQUET… : avant le retrait de ces paquets, garde ce qui fait marcher le poste, même quand seul le bureau l'avait demandé.
# Si un autre bureau reste, garde aussi les applications que le métapaquet apportait sans qu'elles fassent partie de l'environnement.
ntl_desktop_keep() {
    local name section keep=() stays=''
    for name in initramfs-tools dracut linux-base linux-firmware amd64-microcode intel-microcode grub-common grub2-common grub-pc grub-efi-amd64 grub-efi-amd64-signed \
        shim-signed efibootmgr os-prober cryptsetup cryptsetup-initramfs lvm2 mdadm btrfs-progs xfsprogs ntfs-3g plymouth plymouth-theme-ubuntu-text \
        network-manager netplan.io systemd-resolved wpasupplicant wireless-regdb rfkill modemmanager bluez avahi-daemon openssh-server ufw \
        cloud-init snapd cups fwupd polkitd ubuntu-drivers-common xdg-user-dirs; do keep+=("$name"); done
    for name in gnome-shell plasma-workspace xfce4-session cinnamon mate-session-manager lxqt-session budgie-core; do
        case " $* " in *" $name "*) continue ;; esac
        if [ "$(dpkg-query -W -f '${db:Status-Status}' "$name" 2>/dev/null)" = installed ]; then stays=1; fi
    done
    if [ -n "$stays" ]; then
        keep+=(network-manager-gnome)
        while IFS= read -r name; do
            section=$(dpkg-query -W -f '${Section}' "$name" 2>/dev/null) || continue
            case ${section##*/}/$name in
                gnome/* | kde/* | xfce/* | metapackages/* | */gdm3 | */sddm | */lightdm | */gnome-* | */plasma-* | */kde-* | */xfce4-* | */mate-* | */cinnamon* | */nemo* | */lxqt-* | */budgie-*) ;;
                *) keep+=("$name") ;;
            esac
        done < <(dpkg-query -W -f '${Section} ${Depends}, ${Recommends}\n' "$@" 2>/dev/null | sed -nE 's/^([^ ]*\/)?metapackages //p' | sed 's/[,|]/\n/g' | sed -E 's/^ *([^ :(]*).*/\1/;/^$/d' | sort -u)
    fi
    while IFS= read -r name; do apt-mark manual "$name" >/dev/null; done < <(dpkg-query -W -f '${db:Status-Status} ${Package}\n' "${keep[@]}" 2>/dev/null | sed -n 's/^installed //p' | sort -u)
}

# ntl_desktop_dnf_remove PAQUET… : dnf refuse de retirer un paquet protégé (gnome-shell sur Fedora Workstation). La protection est levée pour
# ces paquets seulement ; ceux dont un autre paquet protégé a besoin restent.
ntl_desktop_dnf_remove() {
    local log guarded name code=0 kept=()
    log=$(mktemp)
    # dnf 5 a d'autres listes que ces fichiers. Une virgule en tête remplace la liste au lieu de la compléter.
    guarded=$({
        printf 'dnf\nyum\n'
        cat /etc/dnf/protected.d/*.conf /etc/yum/protected.d/*.conf 2>/dev/null || true
        { sed -nE 's/^protected_packages *= *//p' /etc/dnf/dnf.conf 2>/dev/null; dnf --dump-main-config 2>/dev/null | sed -n 's/^protected_packages = //p'; } | tr -s ', ' '\n' || true
    } | grep -E '^[A-Za-z0-9][A-Za-z0-9_.+-]*$' | sort -u | { grep -vxF -- "$(printf '%s\n' "$@")" || true; } | paste -sd ,)
    LC_ALL=C dnf -y "--setopt=protected_packages=,$guarded" remove "$@" 2>&1 | tee "$log" || code=$?
    if [ "$code" != 0 ] && grep -q 'protected packages: ' "$log"; then
        code=0
        for name in "$@"; do
            rpm -q --quiet "$name" || continue
            LC_ALL=C dnf -y "--setopt=protected_packages=,$guarded" remove "$name" 2>&1 || kept+=("$name")
        done
        [ ${#kept[@]} -eq 0 ] || ntl_warn "Gardés, un paquet protégé en dépend : ${kept[*]}"
    fi
    rm -f -- "$log"
    return "$code"
}

# ntl_desktop_remove ENVIRONNEMENT… : paquets, dépendances devenues inutiles et gestionnaires de connexion qui ne servent plus.
ntl_desktop_remove() {
    local name manager list=()
    for name in "$@"; do
        ntl_desktop_core "$name"
        if [ ${#NTL_FOUND[@]} -eq 0 ]; then ntl_warn "Environnement absent : $name"; fi
        list+=("${NTL_FOUND[@]}")
    done
    [ ${#list[@]} -gt 0 ] || return 0
    case $NTL_FAMILY in
        debian)
            ntl_desktop_keep "${list[@]}"
            apt-get -y -q --allow-remove-essential purge "${list[@]}"
            apt-get -y -q --purge autoremove
            ;;
        redhat) ntl_desktop_dnf_remove "${list[@]}" ;;
        suse) zypper --non-interactive remove --clean-deps "${list[@]}" ;;
        arch) pacman -Rcns --noconfirm "${list[@]}" ;;
    esac
    ntl_desktop_present
    manager=$(ntl_desktop_manager)
    if [ ${#NTL_DESKTOPS[@]} -eq 0 ]; then
        if [ -L /etc/systemd/system/display-manager.service ]; then unlink /etc/systemd/system/display-manager.service; fi
        if [ -f /usr/lib/systemd/system/multi-user.target ]; then ln -sfn /usr/lib/systemd/system/multi-user.target /etc/systemd/system/default.target; fi
        ntl_warn 'Plus aucun bureau : le système démarrera en mode texte'
    elif [ -n "$manager" ] && [ ! -f "/usr/lib/systemd/system/$manager.service" ]; then
        ntl_desktop_managers
        if [ ${#NTL_FOUND[@]} -gt 0 ]; then ntl_desktop_manager_set "${NTL_FOUND[0]}"; else ntl_warn 'Plus de gestionnaire de connexion : le système démarrera en mode texte'; fi
    fi
}

# Nom de fichier d'une session, d'après un environnement ou un nom donné ; vide si aucune ne correspond.
ntl_desktop_session_find() {
    local name names folder
    case $1 in
        gnome) names='ubuntu gnome gnome-wayland gnome-xorg' ;;
        kde) names='plasma plasmawayland plasmax11 plasma6' ;;
        xfce) names='xubuntu xfce' ;;
        cinnamon) names='cinnamon cinnamon-wayland cinnamon2d' ;;
        mate) names='mate' ;;
        lxqt) names='Lubuntu lxqt lxqt-wayland' ;;
        budgie) names='budgie-desktop' ;;
        *) names=$1 ;;
    esac
    for name in $names; do
        for folder in wayland-sessions xsessions; do
            if [ -f "/usr/share/$folder/$name.desktop" ]; then
                printf '%s' "/usr/share/$folder/$name.desktop"
                return
            fi
        done
    done
}

# ntl_desktop_session NOM : session proposée à chaque compte.
ntl_desktop_session() {
    local file name type
    file=$(ntl_desktop_session_find "$1")
    if [ -z "$file" ]; then
        ntl_warn "Session absente : $1"
        return
    fi
    name=${file##*/}
    name=${name%.desktop}
    # GDM, et les écrans de connexion qui passent par AccountsService.
    if [ -d /usr/share/accountsservice ] || [ -d /usr/share/gdm ]; then
        for type in standard administrator; do
            if [ ! -f "/etc/accountsservice/user-templates/$type" ] && [ -f "/usr/share/accountsservice/user-templates/$type" ]; then
                mkdir -p /etc/accountsservice/user-templates
                cat "/usr/share/accountsservice/user-templates/$type" >"/etc/accountsservice/user-templates/$type"
            fi
            ntl_desktop_ini "/etc/accountsservice/user-templates/$type" User Session "$name"
        done
    fi
    if [ -d /etc/lightdm ]; then
        ntl_desktop_ini /etc/lightdm/lightdm.conf.d/90-ntlike.conf 'Seat:*' user-session "$name"
        ntl_desktop_ini_drop /etc/lightdm/lightdm.conf user-session
    fi
    if [ -d /var/lib/sddm ]; then
        ntl_desktop_ini /var/lib/sddm/state.conf Last Session "$file"
        chown --reference=/var/lib/sddm /var/lib/sddm/state.conf
    fi
    if [ -f /etc/sysconfig/displaymanager ] && [ -f /etc/sysconfig/windowmanager ]; then sed -i "s/^DEFAULT_WM=.*/DEFAULT_WM=\"$name\"/" /etc/sysconfig/windowmanager; fi
}

# ntl_desktop_autologin COMPTE [SESSION] : session ouverte sans mot de passe au démarrage.
ntl_desktop_autologin() {
    local user=$1 file='' name='' done='' config
    if [ -n "${2:-}" ]; then file=$(ntl_desktop_session_find "$2"); fi
    if [ -z "$file" ]; then
        ntl_desktop_present
        if [ ${#NTL_DESKTOPS[@]} -gt 0 ]; then file=$(ntl_desktop_session_find "${NTL_DESKTOPS[0]}"); fi
    fi
    name=${file##*/}
    name=${name%.desktop}
    for config in /etc/gdm3/custom.conf /etc/gdm3/daemon.conf /etc/gdm/custom.conf; do
        if [ -d "${config%/*}" ] && { [ -f "$config" ] || [ "$config" = /etc/gdm/custom.conf ]; }; then
            ntl_desktop_ini "$config" daemon AutomaticLoginEnable True
            ntl_desktop_ini "$config" daemon AutomaticLogin "$user"
            done=1
        fi
    done
    if [ -f /etc/sysconfig/displaymanager ]; then ntl_desktop_sysconfig DISPLAYMANAGER_AUTOLOGIN "$user"; fi
    if [ -d /etc/lightdm ]; then
        config=/etc/lightdm/lightdm.conf.d/90-ntlike.conf
        ntl_desktop_ini "$config" 'Seat:*' autologin-user "$user"
        ntl_desktop_ini "$config" 'Seat:*' autologin-user-timeout 0
        if [ -n "$name" ]; then ntl_desktop_ini "$config" 'Seat:*' autologin-session "$name"; fi
        ntl_desktop_ini_drop /etc/lightdm/lightdm.conf autologin-user autologin-session autologin-user-timeout
        # Règle de PAM d'Arch et d'autres distributions.
        for config in autologin nopasswdlogin; do
            if grep -qs "pam_succeed_if.*ingroup $config" /etc/pam.d/lightdm /etc/pam.d/lightdm-autologin; then
                getent group "$config" >/dev/null || groupadd -r "$config"
                if id "$user" >/dev/null 2>&1; then usermod -aG "$config" "$user"; else ntl_warn "Le compte $user doit rejoindre le groupe $config"; fi
            fi
        done
        done=1
    fi
    if [ -f /usr/lib/systemd/system/sddm.service ]; then
        ntl_desktop_ini /etc/sddm.conf.d/90-ntlike.conf Autologin User "$user"
        if [ -n "$name" ]; then ntl_desktop_ini /etc/sddm.conf.d/90-ntlike.conf Autologin Session "$name"; fi
        ntl_desktop_sddm_drop Autologin
        done=1
    fi
    if [ -f /usr/lib/systemd/system/plasmalogin.service ]; then
        ntl_desktop_ini /etc/plasmalogin.conf Autologin User "$user"
        if [ -n "$name" ]; then ntl_desktop_ini /etc/plasmalogin.conf Autologin Session "$name"; fi
        done=1
    fi
    [ -n "$done" ] || ntl_warn 'Ouverture de session automatique : aucun gestionnaire de connexion connu'
}

# /etc/sddm.conf est lu après /etc/sddm.conf.d : la section y est mise en commentaire.
ntl_desktop_sddm_drop() {
    if [ -f /etc/sddm.conf ]; then sed -i -E "/^\[$1\]/,/^\[/{/^\[/!s/^[^#]/#&/}" /etc/sddm.conf; fi
}

# ntl_desktop_welcome [comptes] : assistants de première session passés ; « comptes » : le preset crée un compte, celui de GDM est inutile.
ntl_desktop_welcome() {
    local file name config
    for file in /etc/xdg/autostart/*.desktop /usr/etc/xdg/autostart/*.desktop; do
        name=${file##*/}
        case $name in
            gnome-initial-setup-* | mintwelcome.desktop | ubuntu-mate-welcome* | budgie-welcome* | *opensuse*[Ww]elcome* | lxqt-welcome* | manjaro-hello* | welcome.desktop | eos-welcome* | zorin-*welcome* | *plasma-welcome* | fedora-welcome* | cachyos-hello* | garuda-welcome* | io.elementary.onboarding.desktop)
                ntl_desktop_ini "/etc/xdg/autostart/$name" 'Desktop Entry' Hidden true
                ;;
        esac
    done
    if [ -f /usr/lib/systemd/user/gnome-initial-setup-first-login.service ]; then
        mkdir -p /etc/systemd/user
        ln -sfn /dev/null /etc/systemd/user/gnome-initial-setup-first-login.service
    fi
    if [ "${1:-}" = comptes ]; then
        for config in /etc/gdm3/custom.conf /etc/gdm3/daemon.conf /etc/gdm/custom.conf; do
            if [ -f "$config" ]; then ntl_desktop_ini "$config" daemon InitialSetupEnable False; fi
        done
    fi
    if ntl_desktop_has gnome; then ntl_desktop_dconf_set /org/gnome/shell/welcome-dialog-last-shown-version "'999'"; fi
    if ntl_desktop_has kde; then
        ntl_desktop_ini /etc/xdg/plasma-welcomerc General LastSeenVersion 999.0.0
        ntl_desktop_ini /etc/xdg/plasma-welcomerc General ShowUpdatePage false
    fi
}

# ntl_desktop_image ENTRÉE|CHEMIN NOM : image copiée dans /usr/share/backgrounds/ntlike ; NTL_IMAGE reçoit son chemin.
ntl_desktop_image() {
    case $1 in
        /*)
            NTL_IMAGE=$1
            [ -e "$1" ] || ntl_warn "Image absente : $1"
            ;;
        *)
            NTL_IMAGE=/usr/share/backgrounds/ntlike/$2
            ntl_file_copy "$1" "$NTL_IMAGE" 0644 root:root
            ;;
    esac
}

# Adresse d'un fichier : espaces et accents codés.
ntl_desktop_uri() {
    local LC_ALL=C value=$1 result='' char i
    for ((i = 0; i < ${#value}; i++)); do
        char=${value:i:1}
        case $char in
            [A-Za-z0-9/._~-]) result+=$char ;;
            *) printf -v char '%%%02X' "'$char"; result+=%${char: -2} ;;
        esac
    done
    printf 'file://%s' "$result"
}

# Texte GVariant.
ntl_desktop_text() {
    local value=${1//\\/\\\\}
    printf "'%s'" "${value//\'/\\\'}"
}

# ntl_desktop_wallpaper CHEMIN : fond d'écran de chaque environnement présent.
ntl_desktop_wallpaper() {
    local uri file name
    ntl_desktop_any || return 0
    uri=$(ntl_desktop_text "$(ntl_desktop_uri "$1")")
    for name in "${NTL_DESKTOPS[@]}"; do
        case $name in
            gnome | budgie)
                ntl_desktop_dconf_set /org/gnome/desktop/background/picture-uri "$uri"
                ntl_desktop_dconf_set /org/gnome/desktop/background/picture-uri-dark "$uri"
                ntl_desktop_dconf_set /org/gnome/desktop/background/picture-options "'zoom'"
                ;;
            cinnamon)
                ntl_desktop_dconf_set /org/cinnamon/desktop/background/picture-uri "$uri"
                ntl_desktop_dconf_set /org/cinnamon/desktop/background/picture-options "'zoom'"
                ;;
            mate)
                ntl_desktop_dconf_set /org/mate/desktop/background/picture-filename "$(ntl_desktop_text "$1")"
                ntl_desktop_dconf_set /org/mate/desktop/background/picture-options "'zoom'"
                ;;
            kde)
                ntl_desktop_plasma wallpaper "$(ntl_desktop_uri "$1")"
                ntl_desktop_lock_plasma "$1"
                ;;
            xfce) ntl_desktop_session_line xfce_wallpaper "$1" ;;
            lxqt)
                for file in /etc/xdg /etc/xdg/xdg-Lubuntu; do
                    if [ -d "$file" ]; then
                        ntl_desktop_lxqt_file "$file/pcmanfm-qt/lxqt/settings.conf"
                        ntl_desktop_ini "$file/pcmanfm-qt/lxqt/settings.conf" Desktop Wallpaper "$1"
                        ntl_desktop_ini "$file/pcmanfm-qt/lxqt/settings.conf" Desktop WallpaperMode zoom
                    fi
                done
                ;;
        esac
    done
}

# Le fichier de /etc remplace en entier celui de /usr/share : il part de lui.
ntl_desktop_lxqt_file() {
    local base=${1#/etc/xdg/}
    base=${base#xdg-Lubuntu/}
    if [ ! -f "$1" ]; then
        mkdir -p -- "${1%/*}"
        if [ -f "/etc/xdg/$base" ]; then cat "/etc/xdg/$base" >"$1"; elif [ -f "/usr/share/$base" ]; then cat "/usr/share/$base" >"$1"; fi
    fi
}

# ntl_desktop_lock CHEMIN : écran de verrouillage.
ntl_desktop_lock() {
    local name
    ntl_desktop_any || return 0
    for name in "${NTL_DESKTOPS[@]}"; do
        case $name in
            kde) ntl_desktop_lock_plasma "$1" ;;
            gnome) ntl_warn 'GNOME verrouille avec le fond du bureau' ;;
            *) ntl_warn "Écran de verrouillage : pas d'image à part sous $name" ;;
        esac
    done
}

ntl_desktop_lock_plasma() {
    ntl_desktop_ini /etc/xdg/kscreenlockerrc Greeter WallpaperPlugin org.kde.image
    ntl_desktop_ini /etc/xdg/kscreenlockerrc 'Greeter][Wallpaper][org.kde.image][General' Image "$(ntl_desktop_uri "$1")"
}

# ntl_desktop_login CHEMIN : écran de connexion.
ntl_desktop_login() {
    local file done='' warned='' uri
    uri=$(ntl_desktop_uri "$1")
    if [ -f /etc/gdm3/greeter.dconf-defaults ] || [ -d /usr/share/gdm ] || [ -d /etc/gdm ]; then
        if [ -f /usr/share/glib-2.0/schemas/com.ubuntu.login-screen.gschema.xml ]; then
            ntl_desktop_greeter_set /com/ubuntu/login-screen/background-picture-uri "$(ntl_desktop_text "$uri")"
            ntl_desktop_greeter_set /com/ubuntu/login-screen/background-size "'cover'"
            done=1
        else
            warned=1
            ntl_warn "GDM n'a pas de réglage d'image hors d'Ubuntu"
        fi
    fi
    if [ -d /etc/lightdm ]; then
        if [ -f /usr/share/xgreeters/slick-greeter.desktop ]; then
            ntl_desktop_ini /etc/lightdm/slick-greeter.conf Greeter background "$1"
            ntl_desktop_ini /etc/lightdm/slick-greeter.conf Greeter draw-user-backgrounds false
            done=1
        fi
        if [ -f /usr/share/xgreeters/lightdm-gtk-greeter.desktop ]; then
            ntl_desktop_ini /etc/lightdm/lightdm-gtk-greeter.conf greeter background "$1"
            ntl_desktop_ini /etc/lightdm/lightdm-gtk-greeter.conf greeter user-background false
            done=1
        fi
    fi
    # Chaque thème de SDDM a son image ; celui qui sert dépend de la distribution.
    for file in /usr/share/sddm/themes/*/theme.conf; do
        if [ -f "$file" ] && grep -qi '^background=' "$file"; then
            ntl_desktop_ini "$file.user" General background "$1"
            ntl_desktop_ini "$file.user" General type image
            done=1
        fi
    done
    if [ -f /usr/lib/systemd/system/plasmalogin.service ]; then
        ntl_desktop_ini /etc/plasmalogin.conf 'Greeter][Wallpaper][org.kde.image][General' Image "$uri"
        done=1
    fi
    [ -n "$done$warned" ] || ntl_warn "Écran de connexion : aucun qui accepte une image"
}

# Thème actuel d'une clé GSettings, sans apostrophes.
ntl_desktop_current() {
    local desktop
    command -v gsettings >/dev/null || return 0
    case $1 in org.cinnamon.*) desktop=X-Cinnamon ;; org.mate.*) desktop=MATE ;; *) if [ -f /usr/share/wayland-sessions/ubuntu.desktop ] || [ -f /usr/share/xsessions/ubuntu.desktop ]; then desktop=ubuntu:GNOME; else desktop=GNOME; fi ;; esac
    { XDG_CURRENT_DESKTOP=$desktop GSETTINGS_BACKEND=memory gsettings get "$1" "$2" 2>/dev/null || true; } | tr -d "'"
}

# ntl_desktop_twin THÈME true|false : pendant sombre ou clair d'un thème présent, sinon celui d'Adwaita, sinon rien.
ntl_desktop_twin() {
    local name list
    if [ "$2" = true ]; then
        list=("$1-dark" "$1-Dark" "${1/Mint-Y/Mint-Y-Dark}" "${1/Mint-X/Mint-X-Dark}" Adwaita-dark)
        case $1 in *[Dd]ark*) list=("$1") ;; esac
    else
        list=("${1%-[Dd]ark}" "${1/-Dark/}" "${1/-dark/}" Adwaita)
    fi
    for name in "${list[@]}"; do
        if [ -d "/usr/share/themes/$name" ] && { [ "$name" != "$1" ] || [ "$2" = false ] || [ ${#list[@]} -eq 1 ]; }; then
            printf '%s' "$name"
            return
        fi
    done
}

# ntl_desktop_look sombre|clair|- THÈME|- ICÔNES|- : apparence de chaque environnement.
ntl_desktop_look() {
    local dark='' theme=$2 icons=$3 name value file schema
    ntl_desktop_any || return 0
    case $1 in sombre) dark=true ;; clair) dark=false ;; esac
    [ "$theme" != - ] || theme=''
    [ "$icons" != - ] || icons=''
    for value in "$theme" "$icons"; do
        if [ -n "$value" ] && [ ! -d "/usr/share/themes/$value" ] && [ ! -d "/usr/share/icons/$value" ] && [ ! -d "/usr/local/share/themes/$value" ] &&
            [ ! -d "/usr/local/share/icons/$value" ] && [ ! -d "/usr/share/plasma/look-and-feel/$value" ] && [ ! -d "/usr/share/lxqt/themes/$value" ]; then
            ntl_warn "Thème absent : $value"
        fi
    done
    for name in "${NTL_DESKTOPS[@]}"; do
        case $name in
            gnome | budgie)
                schema=org.gnome.desktop.interface
                if [ -n "$dark" ]; then ntl_desktop_dconf_set /org/gnome/desktop/interface/color-scheme "$(if [ "$dark" = true ]; then printf "'prefer-dark'"; else printf "'default'"; fi)"; fi
                if [ "$name" = budgie ] && [ -n "$dark" ]; then ntl_desktop_dconf_set /com/solus-project/budgie-panel/dark-theme "$dark"; fi
                value=$theme
                if [ -z "$value" ] && [ -n "$dark" ]; then value=$(ntl_desktop_twin "$(ntl_desktop_current $schema gtk-theme)" "$dark"); fi
                if [ -n "$value" ]; then ntl_desktop_dconf_set /org/gnome/desktop/interface/gtk-theme "$(ntl_desktop_text "$value")"; fi
                if [ -n "$theme" ]; then ntl_desktop_dconf_set /org/gnome/desktop/wm/preferences/theme "$(ntl_desktop_text "$theme")"; fi
                if [ -n "$icons" ]; then ntl_desktop_dconf_set /org/gnome/desktop/interface/icon-theme "$(ntl_desktop_text "$icons")"; fi
                ;;
            cinnamon | mate)
                schema=org.$name.desktop.interface
                value=$theme
                if [ -z "$value" ] && [ -n "$dark" ]; then value=$(ntl_desktop_twin "$(ntl_desktop_current "$schema" gtk-theme)" "$dark"); fi
                if [ -n "$value" ]; then
                    ntl_desktop_dconf_set "/org/$name/desktop/interface/gtk-theme" "$(ntl_desktop_text "$value")"
                    if [ "$name" = cinnamon ] && [ -d "/usr/share/themes/$value/cinnamon" ]; then ntl_desktop_dconf_set /org/cinnamon/theme/name "$(ntl_desktop_text "$value")"; fi
                    if [ "$name" = mate ] && [ -d "/usr/share/themes/$value/metacity-1" ]; then ntl_desktop_dconf_set /org/mate/marco/general/theme "$(ntl_desktop_text "$value")"; fi
                fi
                if [ "$name" = cinnamon ] && [ -n "$dark" ]; then ntl_desktop_dconf_set /org/x/apps/portal/color-scheme "$(if [ "$dark" = true ]; then printf "'prefer-dark'"; else printf "'prefer-light'"; fi)"; fi
                if [ -n "$icons" ]; then ntl_desktop_dconf_set "/org/$name/desktop/interface/icon-theme" "$(ntl_desktop_text "$icons")"; fi
                ;;
            kde)
                value=$theme
                if [ -z "$value" ] && [ -n "$dark" ]; then value=$(if [ "$dark" = true ]; then printf org.kde.breezedark.desktop; else printf org.kde.breeze.desktop; fi); fi
                if [ -n "$value" ]; then
                    if [ -d "/usr/share/plasma/look-and-feel/$value" ]; then
                        ntl_desktop_ini /etc/xdg/kdeglobals KDE LookAndFeelPackage "$value"
                        ntl_desktop_ini /etc/xdg/kdeglobals KDE AutomaticLookAndFeel false
                    else
                        ntl_warn "Thème global de KDE absent : $value"
                    fi
                fi
                # Le thème global pose ses icônes après /etc : celles du preset passent par la première session.
                if [ -n "$icons" ]; then
                    ntl_desktop_ini /etc/xdg/kdeglobals Icons Theme "$icons"
                    ntl_desktop_session_line kde_icons "$icons"
                fi
                ;;
            xfce)
                value=$theme
                if [ -z "$value" ] && [ -n "$dark" ]; then
                    value=$({ sed -nE 's/.*name="ThemeName"[^>]*value="([^"]*)".*/\1/p' /etc/xdg/xfce4/xfconf/xfce-perchannel-xml/xsettings.xml /etc/xdg/xdg-xubuntu/xfce4/xfconf/xfce-perchannel-xml/xsettings.xml 2>/dev/null || true; } | tail -n 1)
                    value=$(ntl_desktop_twin "${value:-Adwaita}" "$dark")
                fi
                if [ -n "$value" ]; then ntl_desktop_session_line xfce_theme "$value"; elif [ -n "$dark" ]; then ntl_warn 'Xfce : aucun thème sombre dans cette image'; fi
                if [ -n "$icons" ]; then ntl_desktop_session_line xfce_icons "$icons"; fi
                ;;
            lxqt)
                value=$theme
                if [ -z "$value" ] && [ "$dark" = true ] && [ -d /usr/share/lxqt/themes/dark ]; then value=dark; fi
                if [ -z "$value" ] && [ "$dark" = false ] && [ -d /usr/share/lxqt/themes/light ]; then value=light; fi
                for file in /etc/xdg /etc/xdg/xdg-Lubuntu; do
                    if [ -d "$file" ]; then
                        if [ -n "$value$icons" ]; then ntl_desktop_lxqt_file "$file/lxqt/lxqt.conf"; fi
                        if [ -n "$value" ]; then ntl_desktop_ini "$file/lxqt/lxqt.conf" General theme "$value"; fi
                        if [ -n "$icons" ]; then ntl_desktop_ini "$file/lxqt/lxqt.conf" General icon_theme "$icons"; fi
                    fi
                done
                ;;
        esac
    done
    # L'écran de connexion de LightDM suit, avec les mêmes noms.
    if [ -n "$theme" ] && [ -f /usr/share/xgreeters/slick-greeter.desktop ]; then ntl_desktop_ini /etc/lightdm/slick-greeter.conf Greeter theme-name "$theme"; fi
    if [ -n "$theme" ] && [ -f /usr/share/xgreeters/lightdm-gtk-greeter.desktop ]; then ntl_desktop_ini /etc/lightdm/lightdm-gtk-greeter.conf greeter theme-name "$theme"; fi
}

# ntl_desktop_favorites APPLICATION.desktop… : dock, barre des tâches ou favoris du menu.
ntl_desktop_favorites() {
    local name application file keys='' plain='' number=0 ready
    ntl_desktop_any || return 0
    for name in "$@"; do
        keys=${keys:+$keys, }$(ntl_desktop_text "$name")
        plain=${plain:+$plain,}$name
        if ! ntl_desktop_application "$name"; then ntl_warn "Application absente : $name"; fi
    done
    keys="[$keys]"
    # Une liste vide a besoin de son type.
    if [ $# -eq 0 ]; then keys='@as []'; fi
    for name in "${NTL_DESKTOPS[@]}"; do
        case $name in
            gnome) ntl_desktop_dconf_set /org/gnome/shell/favorite-apps "$keys" ;;
            cinnamon) ntl_desktop_dconf_set /org/cinnamon/favorite-apps "$keys" ;;
            kde) ntl_desktop_plasma launchers "$plain" ;;
            xfce)
                ready=''
                for file in /etc/xdg/xfce4/whiskermenu/defaults.rc /etc/xdg/xdg-xubuntu/xfce4/whiskermenu/defaults.rc; do
                    if [ -f "$file" ]; then
                        ntl_desktop_ini_drop "$file" favorites
                        printf 'favorites=%s\n' "$plain" >>"$file"
                        ready=1
                    fi
                done
                [ -n "$ready" ] || ntl_warn "Xfce : pas d'applications épinglées sans le menu Whisker"
                ;;
            lxqt)
                for file in /etc/xdg /etc/xdg/xdg-Lubuntu; do
                    [ -d "$file" ] || continue
                    ntl_desktop_lxqt_file "$file/lxqt/panel.conf"
                    ntl_desktop_ini_drop "$file/lxqt/panel.conf" 'apps\\[0-9]+\\desktop' 'apps\\size'
                    number=0
                    for application in "$@"; do
                        # Un logiciel du preset vient après cette étape ; le panneau passe un fichier absent.
                        ntl_desktop_application "$application" || NTL_APPLICATION=/usr/share/applications/$application
                        number=$((number + 1))
                        ntl_desktop_ini "$file/lxqt/panel.conf" quicklaunch "apps\\$number\\desktop" "$NTL_APPLICATION"
                    done
                    ntl_desktop_ini "$file/lxqt/panel.conf" quicklaunch 'apps\size' "$number"
                done
                ;;
            *) ntl_warn "Applications épinglées : pas de réglage commun à tous les comptes sous $name" ;;
        esac
    done
}

# Fichier d'une application, dans NTL_APPLICATION ; les snaps n'ont le leur qu'au premier démarrage.
ntl_desktop_application() {
    local folder
    for folder in /usr/local/share/applications /usr/share/applications /var/lib/snapd/desktop/applications /var/lib/flatpak/exports/share/applications; do
        NTL_APPLICATION=$folder/$1
        if [ -e "$NTL_APPLICATION" ] || [ -L "$NTL_APPLICATION" ]; then return 0; fi
    done
    case $1 in *_*.desktop) if [ -d "/var/lib/snapd/seed/snaps" ] || [ -d "/snap/${1%%_*}" ]; then return 0; fi ;; esac
    return 1
}

# ntl_desktop_defaults [TYPE APPLICATION.desktop]… : applications par défaut.
ntl_desktop_defaults() {
    local file
    while [ $# -ge 2 ]; do
        if ! ntl_desktop_application "$2"; then ntl_warn "Application absente : $2"; fi
        # Un fichier propre à un environnement passe avant le commun.
        for file in /etc/xdg/mimeapps.list /etc/xdg/*-mimeapps.list; do
            if [ "$file" = /etc/xdg/mimeapps.list ] || [ -f "$file" ]; then
                ntl_desktop_ini "$file" 'Default Applications' "$1" "$2"
                ntl_desktop_ini "$file" 'Added Associations' "$1" "$2;"
            fi
        done
        shift 2
    done
}

# ntl_desktop_shortcut FICHIER NOM CIBLE ICÔNE TERMINAL MENU BUREAU SESSION : raccourci, ou programme lancé à chaque session ; CIBLE est une
# commande, un dossier, un fichier ou une adresse. À la suite des fichiers, des logiciels et des scripts : ce que le preset apporte est alors
# en place.
ntl_desktop_shortcut() {
    local file=$1 name=$2 target=$3 icon=$4 terminal=$5 menu=$6 desktop=$7 login=${8:-} command content
    case $target in
        *://* | mailto:*)
            command="xdg-open $(ntl_desktop_exec "$target")"
            icon=${icon:-applications-internet}
            ;;
        *)
            if [ -d "$target" ]; then
                command="xdg-open $(ntl_desktop_exec "$target")"
                icon=${icon:-folder}
            elif [ -f "$target" ] && [ -x "$target" ]; then
                command=$(ntl_desktop_exec "$target")
            elif [ -f "$target" ]; then
                command="xdg-open $(ntl_desktop_exec "$target")"
            elif [[ $target != /* ]] || { [ -f "${target%%[[:space:]]*}" ] && [ -x "${target%%[[:space:]]*}" ]; }; then
                command=$target
            else
                command=$(ntl_desktop_later "$target")
            fi
            ;;
    esac
    case $icon in
        entrée:*)
            mkdir -p /usr/local/share/ntlike/icons
            content=${icon#entrée:}
            icon=/usr/local/share/ntlike/icons/$file.${content##*.}
            ntl_file_copy "$content" "$icon" 0644 root:root
            ;;
        '') icon='application-x-executable' ;;
    esac
    content=$(printf '[Desktop Entry]\nType=Application\nVersion=1.0\nName=%s\nExec=%s\nIcon=%s\nTerminal=%s\n' "${name//\\/\\\\}" "$command" "$icon" "$terminal")
    if [ -n "$menu" ]; then
        mkdir -p /usr/local/share/applications
        printf '%s\n' "$content" >"/usr/local/share/applications/$file.desktop"
        chmod 0644 "/usr/local/share/applications/$file.desktop"
    fi
    if [ -n "$desktop" ]; then
        mkdir -p /usr/local/share/ntlike/desktop
        printf '%s\n' "$content" >"/usr/local/share/ntlike/desktop/$file.desktop"
        chmod 0755 "/usr/local/share/ntlike/desktop/$file.desktop"
        ntl_desktop_session_line shortcut "/usr/local/share/ntlike/desktop/$file.desktop"
        NTL_DESKTOP_ICONS=1
    fi
    if [ -n "$login" ]; then
        # Xfce 4.14 ne lit pas « %% » dans Exec, et systemd y remplace « $NOM » : une adresse passe par un script.
        if [[ $command == "xdg-open "* && $target == *[%\$\\\"\`]* ]]; then
            ntl_write "/usr/local/lib/ntlike/session/$file" 0755 "#!/bin/bash
exec xdg-open $(printf '%q' "$target")
"
            content=${content/$'\n'Exec=*$'\n'Icon=/$'\n'Exec=/usr/local/lib/ntlike/session/$file$'\n'Icon=}
        fi
        ntl_desktop_autostart "$file" "$content" "$terminal"
    fi
}
NTL_DESKTOP_ICONS=''

# Après les raccourcis : menu relu, et environnements qui ne montrent pas les icônes du bureau.
ntl_desktop_shortcuts_end() {
    if command -v update-desktop-database >/dev/null && [ -d /usr/local/share/applications ]; then update-desktop-database -q /usr/local/share/applications || true; fi
    if [ -n "$NTL_DESKTOP_ICONS" ] && ntl_desktop_has gnome; then
        local folder found=''
        for folder in /usr/share/gnome-shell/extensions/ding@* /usr/share/gnome-shell/extensions/gtk4-ding@* /usr/share/gnome-shell/extensions/desktop-icons*; do if [ -d "$folder" ]; then found=1; fi; done
        [ -n "$found" ] || ntl_warn "GNOME n'affiche pas les icônes du bureau sans extension"
    fi
}

# Mot d'une ligne Exec : guillemets doubles, « % » doublé.
ntl_desktop_exec() {
    local value=$1
    value=${value//\\/\\\\}
    value=${value//\"/\\\"}
    value=${value//\$/\\\$}
    value=${value//\`/\\\`}
    # La barre oblique inverse est lue deux fois : par la valeur, puis par Exec.
    value=${value//\\/\\\\}
    printf '"%s"' "${value//%/%%}"
}

# ntl_desktop_later CHEMIN : commande d'un raccourci vers un chemin absent, que le premier démarrage apportera peut-être : elle choisit à
# l'ouverture entre un dossier, un document, un programme, et une commande avec ses arguments.
# shellcheck disable=SC2016
ntl_desktop_later() {
    local words
    ntl_write "$NTL_DESKTOP_OPEN" 0755 '#!/bin/bash
# NTLike : ouvre CHEMIN ; à défaut, exécute la commande qui le suit.
if [ -f "$1" ] && [ -x "$1" ]; then exec "$1"; fi
if [ ! -e "$1" ] && [ $# -gt 1 ]; then shift; exec "$@"; fi
exec xdg-open "$1"
'
    printf '%s %s' "$NTL_DESKTOP_OPEN" "$(ntl_desktop_exec "$1")"
    # Des mots séparés, qu'une ligne Exec lirait tels quels : peut-être une commande et ses arguments.
    words=$(sed -E 's/"[^"]*"//g; s/%[fFuUick%]//g' <<<"$1")
    if [[ $words == *[[:space:]]* && $1 != *[\\\`\$]* && $words = "$(tr -d "\"'%<>~|&;*?#()" <<<"$words")" ]]; then printf ' %s' "$1"; fi
}
NTL_DESKTOP_OPEN=/usr/local/lib/ntlike/open

# ntl_desktop_fonts ENTRÉE NOM… : fichiers ou dossiers.
ntl_desktop_fonts() {
    while [ $# -ge 2 ]; do
        if [ -d "$NTL_DIR/inputs/$1" ]; then ntl_file_copy "$1" /usr/local/share/fonts/ntlike 0644 root:root; else ntl_file_copy "$1" "/usr/local/share/fonts/ntlike/$2" 0644 root:root; fi
        shift 2
    done
    if command -v fc-cache >/dev/null; then fc-cache -f || ntl_warn 'Cache des polices non refait'; fi
}

# ntl_desktop_dconf_set CLÉ VALEUR [verrou] : clé de la base du système. Écrites ensemble par ntl_desktop_finish.
ntl_desktop_dconf_set() {
    NTL_DCONF+=("$1" "$2" "${3:-}")
}
NTL_DCONF=()

# ntl_desktop_greeter_set CLÉ VALEUR [verrou] : clé de l'écran de connexion de GDM.
ntl_desktop_greeter_set() {
    NTL_GREETER+=("$1" "$2" "${3:-}")
}
NTL_GREETER=()

# Fichiers des bases dconf, leurs profils, et leur compilation. Une clé écrite deux fois garde la dernière valeur.
ntl_desktop_finish() {
    local file
    if [ ${#NTL_DCONF[@]} -gt 0 ]; then
        ntl_desktop_dconf_write /etc/dconf/db/local.d/91-ntlike-desktop "${NTL_DCONF[@]}"
        file=/etc/dconf/profile/user
        if [ ! -f "$file" ]; then
            mkdir -p /etc/dconf/profile
            printf 'user-db:user\nsystem-db:local\n' >"$file"
        elif ! grep -qx 'system-db:local' "$file"; then
            if grep -q '^user-db:' "$file"; then sed -i '0,/^user-db:.*/s//&\nsystem-db:local/' "$file"; else sed -i '1i system-db:local' "$file"; fi
        fi
    fi
    if [ ${#NTL_GREETER[@]} -gt 0 ]; then
        if [ -d /usr/share/gdm/dconf ]; then
            # Debian et Ubuntu recompilent ce dossier à chaque démarrage de GDM.
            ntl_desktop_dconf_write /usr/share/gdm/dconf/91-ntlike "${NTL_GREETER[@]}"
        elif [ -d /etc/gdm ] || [ -d /usr/share/gdm ]; then
            ntl_desktop_dconf_write /etc/dconf/db/gdm.d/91-ntlike "${NTL_GREETER[@]}"
            file=/etc/dconf/profile/gdm
            if [ ! -f "$file" ]; then printf 'user-db:user\nsystem-db:gdm\nfile-db:/usr/share/gdm/greeter-dconf-defaults\n' >"$file"
            elif ! grep -qx 'system-db:gdm' "$file"; then sed -i '0,/^user-db:.*/s//&\nsystem-db:gdm/' "$file"; fi
        else
            ntl_warn "Clés de l'écran de connexion : GDM est absent"
        fi
    fi
    if [ $((${#NTL_DCONF[@]} + ${#NTL_GREETER[@]})) -gt 0 ]; then
        if ! command -v dconf >/dev/null; then ntl_kernel_packages "$(if [ "$NTL_FAMILY" = debian ]; then printf dconf-cli; else printf dconf; fi)" || true; fi
        if command -v dconf >/dev/null; then dconf update; else ntl_warn "Outil dconf absent : clés écrites, base non compilée"; fi
    fi
    if [ -f "$NTL_DESKTOP_SESSION.d/actions" ]; then ntl_desktop_session_write; fi
}

# ntl_desktop_dconf_write FICHIER [CLÉ VALEUR verrou]… : fichier de NTLike, réécrit en entier, et ses verrous.
ntl_desktop_dconf_write() {
    local file=$1 key folder='?' name
    local -A values=() locks=()
    shift
    while [ $# -ge 3 ]; do
        values[$1]=$2
        if [ -n "$3" ]; then locks[$1]=1; fi
        shift 3
    done
    mkdir -p -- "${file%/*}"
    {
        printf '# NTLike\n'
        while IFS= read -r key; do
            if [ "${key%/*}" != "$folder" ]; then
                folder=${key%/*}
                name=${folder#/}
                printf '[%s]\n' "${name:-/}"
            fi
            printf '%s=%s\n' "${key##*/}" "${values[$key]}"
        done < <(printf '%s\n' "${!values[@]}" | sed 's|^\(.*\)/|\1\t|' | LC_ALL=C sort | tr '\t' /)
    } >"$file"
    chmod 0644 "$file"
    if [ ${#locks[@]} -gt 0 ]; then
        mkdir -p -- "${file%/*}/locks"
        printf '%s\n' "${!locks[@]}" | sort >"${file%/*}/locks/${file##*/}"
    elif [ -f "${file%/*}/locks/${file##*/}" ]; then
        unlink "${file%/*}/locks/${file##*/}"
    fi
}

# ntl_desktop_plasma wallpaper|launchers VALEUR : script que Plasma exécute une fois par compte, avant d'afficher le bureau.
ntl_desktop_plasma() {
    local folder=/usr/share/plasma/shells/org.kde.plasma.desktop/contents/updates file content name code=''
    mkdir -p "$folder"
    # Son nom change avec son contenu : Plasma retient les noms déjà exécutés.
    content=$(cat "$folder"/ntlike-*.js 2>/dev/null || true)
    content=$(printf '%s\n' "$content" | sed "/^\/\/ $1\$/,/^\/\/ fin/d")
    case $1 in
        wallpaper)
            code="desktops().forEach(function (d) {
    d.wallpaperPlugin = 'org.kde.image';
    d.currentConfigGroup = ['Wallpaper', 'org.kde.image', 'General'];
    d.writeConfig('Image', $(ntl_desktop_js "$2"));
});"
            ;;
        launchers)
            code=''
            IFS=, read -r -a NTL_FOUND <<<"$2"
            for name in "${NTL_FOUND[@]}"; do code=${code:+$code, }$(ntl_desktop_js "applications:$name"); done
            code="panels().forEach(function (p) {
    p.widgets().forEach(function (w) {
        if (w.type === 'org.kde.plasma.icontasks' || w.type === 'org.kde.plasma.taskmanager') {
            w.currentConfigGroup = ['General'];
            w.writeConfig('launchers', [$code]);
            w.reloadConfig();
        }
    });
});"
            ;;
    esac
    for file in "$folder"/ntlike-*.js; do if [ -f "$file" ]; then unlink "$file"; fi; done
    content=$(printf '%s\n// %s\n%s\n// fin\n' "$content" "$1" "$code" | sed '/^$/d')
    printf '%s\n' "$content" >"$folder/ntlike-$(printf '%s' "$content" | cksum | cut -d ' ' -f 1).js"
}

ntl_desktop_js() {
    local value=${1//\\/\\\\}
    printf "'%s'" "${value//\'/\\\'}"
}

# ntl_desktop_session_line ACTION VALEUR : action de la première session de chaque compte.
ntl_desktop_session_line() {
    mkdir -p "$NTL_DESKTOP_SESSION.d"
    if [ -z "$NTL_DESKTOP_LINES" ] && [ "$1" != shortcut ]; then
        # Une image déjà modifiée par NTLike : la liste est refaite, sauf les raccourcis, qui ont leur étape.
        { grep '^shortcut ' "$NTL_DESKTOP_SESSION.d/actions" 2>/dev/null || true; } >"$NTL_DESKTOP_SESSION.d/actions.new"
        mv -f "$NTL_DESKTOP_SESSION.d/actions.new" "$NTL_DESKTOP_SESSION.d/actions"
        NTL_DESKTOP_LINES=1
    fi
    grep -qsxF -- "$1 $2" "$NTL_DESKTOP_SESSION.d/actions" || printf '%s %s\n' "$1" "$2" >>"$NTL_DESKTOP_SESSION.d/actions"
}
NTL_DESKTOP_LINES=''

ntl_desktop_session_write() {
    chmod 0755 "${NTL_DESKTOP_SESSION%/*}" "$NTL_DESKTOP_SESSION.d"
    chmod 0644 "$NTL_DESKTOP_SESSION.d/actions"
    cat >"$NTL_DESKTOP_SESSION" <<'FIN'
#!/bin/bash
# NTLike : réglages de la première session, une fois par compte et par liste d'actions.
actions=/usr/local/lib/ntlike/desktop-session.d/actions
state=${XDG_STATE_HOME:-$HOME/.local/state}/ntlike
mark=$state/desktop-$(cksum <"$actions" | cut -d ' ' -f 1)
if [ -e "$mark" ]; then exit 0; fi
mkdir -p "$state"

is() { case ":${XDG_CURRENT_DESKTOP,,}:" in *":$1:"*) return 0 ;; esac; return 1; }

xfce_set() { xfconf-query -c "$1" -p "$2" -n -t string -s "$3"; }

xfce_wallpaper() {
    local list monitor name count
    is xfce || return 0
    # Clés que xfdesktop a déjà créées, puis celles de chaque écran branché.
    for ((count = 0; count < 20; count++)); do
        list=$(xfconf-query -c xfce4-desktop -l 2>/dev/null | grep '/last-image$')
        if [ -n "$list" ]; then break; fi
        sleep 0.5
    done
    for monitor in 0 $(xrandr --listactivemonitors 2>/dev/null | sed -n 's/^ [0-9]*:.* \([^ ]*\)$/\1/p'); do
        for name in 0 1 2 3; do list+=$'\n'/backdrop/screen0/monitor$monitor/workspace$name/last-image; done
    done
    while IFS= read -r name; do
        if [ -n "$name" ]; then
            xfce_set xfce4-desktop "$name" "$1"
            xfconf-query -c xfce4-desktop -p "${name%/*}/image-style" -n -t int -s 5
        fi
    done < <(printf '%s\n' "$list" | sort -u)
}

xfce_theme() {
    is xfce || return 0
    xfce_set xsettings /Net/ThemeName "$1"
    if [ -d "/usr/share/themes/$1/xfwm4" ]; then xfce_set xfwm4 /general/theme "$1"; fi
}

xfce_icons() { if is xfce; then xfce_set xsettings /Net/IconThemeName "$1"; fi; }

kde_icons() {
    local tool
    is kde || return 0
    for tool in /usr/lib/x86_64-linux-gnu/libexec/plasma-changeicons /usr/lib/*/libexec/plasma-changeicons /usr/libexec/plasma-changeicons /usr/lib/plasma-changeicons; do
        if [ -x "$tool" ]; then "$tool" "$1"; return; fi
    done
    for tool in kwriteconfig6 kwriteconfig5; do
        if command -v "$tool" >/dev/null; then "$tool" --file kdeglobals --group Icons --key Theme "$1"; return; fi
    done
}

shortcut() {
    local folder file
    folder=$(xdg-user-dir DESKTOP 2>/dev/null)
    # Sans dossier de bureau, xdg-user-dir répond par le dossier personnel.
    if [ -z "$folder" ] || [ "$folder" = "$HOME" ]; then folder=$HOME/Desktop; fi
    mkdir -p "$folder"
    file=$folder/${1##*/}
    cp -f "$1" "$file"
    chmod 0755 "$file"
    if command -v gio >/dev/null; then
        gio set "$file" metadata::trusted true
        gio set -t string "$file" metadata::xfce-exe-checksum "$(sha256sum "$file" | cut -d ' ' -f 1)"
    fi
}

face() {
    local user=/org/freedesktop/Accounts/User$UID name=org.freedesktop.Accounts
    command -v busctl >/dev/null || return 0
    busctl --system call "$name" /org/freedesktop/Accounts "$name" FindUserById x "$UID" >/dev/null || return 0
    # L'image que ce compte a déjà choisie reste.
    case $(busctl --system get-property "$name" "$user" "$name.User" IconFile) in *'/AccountsService/icons/'*) return 0 ;; esac
    busctl --system call "$name" "$user" "$name.User" SetIconFile s "$1"
}

while read -r action value; do
    case $action in xfce_wallpaper | xfce_theme | xfce_icons | kde_icons | shortcut | face) "$action" "$value" </dev/null ;; esac
done <"$actions" >"$state/desktop.log" 2>&1
: >"$mark"
FIN
    chmod 0755 "$NTL_DESKTOP_SESSION"
    mkdir -p /etc/xdg/autostart
    printf '[Desktop Entry]\nType=Application\nName=NTLike\nExec=%s\nNoDisplay=true\nTerminal=false\nX-GNOME-Autostart-enabled=true\n' "$NTL_DESKTOP_SESSION" >/etc/xdg/autostart/ntlike-desktop.desktop
}
