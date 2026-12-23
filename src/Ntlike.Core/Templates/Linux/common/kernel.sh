# Noyaux, modules, pilotes, microprogrammes.
#
# Une version de noyau est le nom de son dossier sous /usr/lib/modules (7.0.0-30-generic).

# ntl_kernel_versions : versions présentes, dans NTL_KERNELS.
ntl_kernel_versions() {
    local folder
    NTL_KERNELS=()
    for folder in /usr/lib/modules/*/; do
        folder=${folder%/}
        if [ -e "$folder/modules.builtin" ] || [ -e "$folder/vmlinuz" ] || [ -e "/boot/vmlinuz-${folder##*/}" ]; then NTL_KERNELS+=("${folder##*/}"); fi
    done
}

# ntl_kernel_packages NOM|FICHIER… : paquets des dépôts et fichiers de l'ordinateur, installés ensemble.
ntl_kernel_packages() {
    [ $# -gt 0 ] || return 0
    case $NTL_FAMILY in
        debian)
            # Hors connexion, un paquet de l'ordinateur s'installe encore si ses dépendances sont là.
            apt-get -q update || ntl_warn 'Dépôts injoignables'
            apt-get -y -q --allow-downgrades install "$@"
            ;;
        redhat) if command -v dnf >/dev/null; then dnf -y install "$@"; else yum -y install "$@"; fi ;;
        suse) zypper --non-interactive install --allow-unsigned-rpm --allow-vendor-change "$@" ;;
        arch) ntl_kernel_pacman "$@" ;;
        *) ntl_fail 'Outil de paquets inconnu' ;;
    esac
}

ntl_kernel_pacman() {
    local name files=() names=()
    for name in "$@"; do case $name in /*) files+=("$name") ;; *) names+=("$name") ;; esac; done
    if [ ${#names[@]} -gt 0 ]; then pacman -Sy --noconfirm --needed "${names[@]}"; fi
    if [ ${#files[@]} -gt 0 ]; then pacman -U --noconfirm "${files[@]}"; fi
}

# ntl_kernel_install NOM|FICHIER… : noyaux ajoutés ; NTL_KERNEL_KEEP reçoit leurs versions, que ntl_kernel_remove garde.
ntl_kernel_install() {
    local before version name names=()
    ntl_kernel_versions
    before=" ${NTL_KERNELS[*]} "
    ntl_kernel_packages "$@"
    ntl_kernel_versions
    for version in "${NTL_KERNELS[@]}"; do case $before in *" $version "*) ;; *) NTL_KERNEL_KEEP+=("$version") ;; esac; done
    # Déjà là : le noyau que le paquet demandé entraîne.
    if [ ${#NTL_KERNEL_KEEP[@]} -eq 0 ] && [ "$NTL_FAMILY" = debian ]; then
        for name in "$@"; do
            case $name in /*) name=$(dpkg-deb -f "$name" Package) ;; esac
            names+=("${name%%[=/]*}")
        done
        while IFS= read -r version; do NTL_KERNEL_KEEP+=("$version"); done < <(
            apt-cache depends --recurse --installed --no-recommends --no-suggests --no-conflicts --no-breaks --no-replaces --no-enhances "${names[@]}" |
                sed -nE 's/^linux-(image|image-unsigned)-([0-9].*)$/\2/p' | sort -u)
    fi
}
NTL_KERNEL_KEEP=()

# Paquets d'une version, dans NTL_FOUND : le noyau, ses modules, en-têtes et outils. Ceux qui servent à toutes les versions
# (linux-libc-dev, linux-base, linux-firmware) n'en font pas partie.
ntl_kernel_owned() {
    local version=$1 name base
    NTL_FOUND=()
    case $NTL_FAMILY in
        debian)
            # Les en-têtes communs (linux-headers-7.0.0-30) partent avec la dernière variante de leur version.
            base=${version%-*}
            for name in "${NTL_KERNELS[@]}"; do if [ "$name" != "$version" ] && [ "${name%-*}" = "$base" ]; then base=''; fi; done
            while IFS= read -r name; do
                case $name in
                    *-"$version" | *-"$version"-common) NTL_FOUND+=("$name") ;;
                    *-"${base:-?}" | *-"${base:-?}"-common) NTL_FOUND+=("$name") ;;
                esac
            done < <(dpkg-query -W -f '${db:Status-Status} ${Package}\n' 'linux-*' 2>/dev/null | sed -nE 's/^installed (linux-([a-z0-9.]+-)*(image|modules|main-modules|headers|tools|cloud-tools|buildinfo|kbuild)-.*)$/\1/p')
            ;;
        redhat | suse)
            while IFS= read -r name; do NTL_FOUND+=("$name"); done < <(
                {
                    rpm -qf "/usr/lib/modules/$version" "/usr/lib/modules/$version/kernel" "/usr/lib/modules/$version/vmlinuz" 2>/dev/null
                    rpm -qa --qf '%{VERSION}-%{RELEASE}.%{ARCH} %{NAME}-%{VERSION}-%{RELEASE}.%{ARCH}\n' 'kernel*' | sed -n "s/^${version%%+*} //p"
                } | grep -E '^kernel' | sort -u)
            ;;
        arch) while IFS= read -r name; do NTL_FOUND+=("$name"); done < <(pacman -Qoq "/usr/lib/modules/$version/vmlinuz" "/usr/lib/modules/$version/build" 2>/dev/null | sort -u) ;;
    esac
}

# Métapaquets « linux-* » qui exigent un paquet de NTL_FOUND, ajoutés à NTL_FOUND : laissés là, apt les satisferait par un noyau plus récent.
ntl_kernel_dependents() {
    local name depends item found=1
    [ ${#NTL_FOUND[@]} -gt 0 ] || return 0
    while [ -n "$found" ]; do
        found=''
        while IFS=$'\t' read -r name depends; do
            case " ${NTL_FOUND[*]} " in *" $name "*) continue ;; esac
            depends=" ${depends//,/ } "
            for item in "${NTL_FOUND[@]}"; do
                case $depends in
                    *" $item "* | *" $item:any "*)
                        NTL_FOUND+=("$name") found=1
                        break
                        ;;
                esac
            done
        done < <(dpkg-query -W -f '${db:Status-Status}\t${Package}\t${Pre-Depends}, ${Depends}\n' 'linux-*' 2>/dev/null | sed -n 's/^installed\t//p')
    done
}

# ntl_kernel_remove MOTIF… : versions ou paquets ; « * » et « ? » acceptés. Un noyau ajouté par le preset n'est jamais visé.
ntl_kernel_remove() {
    local pattern version name found list=()
    ntl_kernel_versions
    if [ ${#NTL_KERNELS[@]} -eq 0 ]; then
        ntl_warn "Aucun noyau dans ce système : celui de l'installeur ne change pas"
        return
    fi
    for pattern in "$@"; do
        found=''
        for version in "${NTL_KERNELS[@]}"; do
            ntl_kernel_owned "$version"
            for name in "$version" "${NTL_FOUND[@]}"; do
                # shellcheck disable=SC2053
                if [[ $name == $pattern ]]; then
                    found=1
                    case " ${NTL_KERNEL_KEEP[*]} ${list[*]} " in *" $version "*) ;; *) list+=("$version") ;; esac
                    break
                fi
            done
        done
        [ -n "$found" ] || ntl_warn "Aucun noyau ne correspond : $pattern"
    done
    for version in "${list[@]}"; do ntl_kernel_remove_one "$version"; done
    ntl_kernel_versions
    [ ${#NTL_KERNELS[@]} -gt 0 ] || ntl_warn "Plus aucun noyau : le système ne démarrera pas si l'installeur n'en pose pas un"
}

ntl_kernel_remove_one() {
    local version=$1 name
    ntl_kernel_owned "$version"
    if [ "$NTL_FAMILY" = debian ]; then ntl_kernel_dependents; fi
    printf 'Noyau retiré : %s\n' "$version"
    if [ ${#NTL_FOUND[@]} -gt 0 ]; then
        case $NTL_FAMILY in
            debian) apt-get -y -q --allow-remove-essential purge "${NTL_FOUND[@]}" ;;
            redhat) dnf -y --setopt=clean_requirements_on_remove=False remove "${NTL_FOUND[@]}" ;;
            suse) zypper --non-interactive remove "${NTL_FOUND[@]}" ;;
            arch) pacman -Rdd --noconfirm "${NTL_FOUND[@]}" ;;
        esac
    fi
    # Entrées du menu (BLS) que le retrait du paquet a laissées.
    for name in /boot/loader/entries/*.conf /efi/loader/entries/*.conf /boot/efi/loader/entries/*.conf; do
        if [ -f "$name" ] && grep -qE "^version[[:space:]]+${version//./\\.}[[:space:]]*$" "$name"; then unlink "$name"; fi
    done
    # Modules construits ou copiés pour cette version, initramfs.
    if [ -d "/usr/lib/modules/${version:?}" ]; then rm -rf --one-file-system -- "/usr/lib/modules/${version:?}"; fi
    for name in "/boot/initrd.img-$version" "/boot/initramfs-$version.img" "/boot/initrd-$version" /boot/{vmlinuz,config,System.map}-"$version"; do if [ -f "$name" ]; then unlink "$name"; fi; done
}

# ntl_kernel_args AJOUTS RETRAITS TEXTE : paramètres de TEXTE, sans les retraits ni ce que les ajouts remplacent, puis les ajouts. Une ligne
# par paramètre dans AJOUTS et RETRAITS ; « * » accepté dans les retraits. « console » et ses pareils peuvent se répéter.
ntl_kernel_args() {
    local added removed argument result=() pattern
    mapfile -t added <<<"$1"
    mapfile -t removed <<<"$2"
    for argument in "${added[@]}"; do
        case $argument in
            '') ;;
            console=* | earlycon=* | module_blacklist=* | modprobe.blacklist=* | rd.* | ip=*) removed+=("${argument//[\*\?\[]/?}") ;;
            *=*) removed+=("${argument%%=*}=*") ;;
            *) removed+=("$argument") ;;
        esac
    done
    ntl_kernel_words "$3"
    for argument in "${NTL_FOUND[@]}"; do
        # shellcheck disable=SC2053
        for pattern in "${removed[@]}"; do if [ -n "$pattern" ] && [[ $argument == $pattern ]]; then continue 2; fi; done
        result+=("$argument")
    done
    for argument in "${added[@]}"; do if [ -n "$argument" ]; then result+=("$argument"); fi; done
    printf '%s' "${result[*]}"
}

# Paramètres d'une ligne, dans NTL_FOUND ; une espace entre guillemets ne sépare pas.
ntl_kernel_words() {
    local word current='' quotes shell
    NTL_FOUND=()
    shell=$-
    set -f
    # shellcheck disable=SC2086
    for word in $1; do
        current=${current:+$current }$word
        quotes=${current//[^\"]/}
        if [ $((${#quotes} % 2)) -eq 0 ]; then
            NTL_FOUND+=("$current")
            current=''
        fi
    done
    case $shell in *f*) ;; *) set +f ;; esac
    if [ -n "$current" ]; then NTL_FOUND+=("$current"); fi
}

# ntl_kernel_parameters AJOUTS RETRAITS : pour chaque chargeur de démarrage présent, et pour le GRUB que l'installeur posera.
ntl_kernel_parameters() {
    local file line options done=''
    # systemd-boot et noyaux unifiés.
    if [ -f /etc/kernel/cmdline ]; then
        line=$(ntl_kernel_args "$1" "$2" "$(tr '\n' ' ' </etc/kernel/cmdline)")
        printf '%s\n' "$line" >/etc/kernel/cmdline
        done=1
    fi
    # Entrées déjà écrites (BLS) : Fedora, RHEL, systemd-boot.
    for file in /boot/loader/entries/*.conf /efi/loader/entries/*.conf /boot/efi/loader/entries/*.conf; do
        [ -f "$file" ] || continue
        done=1
        options=$(sed -nE 's/^options[[:space:]]+//p' -- "$file" | tr '\n' ' ')
        case $options in
            *\$kernelopts*)
                if command -v grubby >/dev/null; then grubby --update-kernel="/boot/vmlinuz-$(sed -nE 's/^version[[:space:]]+//p' -- "$file")" --remove-args="${2//$'\n'/ }" --args="${1//$'\n'/ }"; fi
                ;;
            *)
                line=$(ntl_kernel_args "$1" "$2" "$options")
                options=$(sed '/^options[[:space:]]/d' -- "$file")
                printf '%s\noptions %s\n' "$options" "$line" >"$file"
                ;;
        esac
    done
    if [ "$NTL_FAMILY" = debian ]; then
        ntl_kernel_parameters_drop "$1" "$2"
        done=1
    elif [ -f /etc/default/grub ]; then
        ntl_kernel_parameters_grub "$1" "$2"
        done=1
    fi
    if [ -z "$done" ] && [ "$NTL_MOMENT" != image ]; then ntl_warn 'Paramètres du noyau non changés : aucun chargeur de démarrage connu'; fi
    ntl_kernel_menu
}

# Debian et Ubuntu : un fichier de /etc/default/grub.d, lu après les réglages de l'image et ceux que l'installeur ajoute.
ntl_kernel_parameters_drop() {
    local argument text
    mkdir -p /etc/default/grub.d
    text=$(ntl_kernel_args "$1" '' '')
    # shellcheck disable=SC2016
    {
        printf '# NTLike : paramètres du noyau.\nntlike_keep() {\n    ntlike_kept=\n    for ntlike_word in $1; do\n        case $ntlike_word in\n'
        while IFS= read -r argument; do
            case $argument in
                '') continue ;;
                console=* | earlycon=* | module_blacklist=* | modprobe.blacklist=* | rd.* | ip=*) ;;
                *=*)
                    printf '            %s*) ;;\n' "$(ntl_kernel_quote "${argument%%=*}=")"
                    continue
                    ;;
            esac
            printf '            %s) ;;\n' "$(ntl_kernel_quote "$argument")"
        done <<<"$1"
        while IFS= read -r argument; do
            if [ -n "$argument" ]; then printf '            %s) ;;\n' "$(ntl_kernel_quote "$argument" | sed "s/\*/'*'/g")"; fi
        done <<<"$2"
        printf '            *) ntlike_kept=${ntlike_kept:+$ntlike_kept }$ntlike_word ;;\n        esac\n    done\n}\nset -f\n'
        printf 'ntlike_keep "${GRUB_CMDLINE_LINUX:-}"\nGRUB_CMDLINE_LINUX=${ntlike_kept:+$ntlike_kept }%s\n' "$(ntl_kernel_quote "$text")"
        printf 'ntlike_keep "${GRUB_CMDLINE_LINUX_DEFAULT:-}"\nGRUB_CMDLINE_LINUX_DEFAULT=$ntlike_kept\nset +f\n'
    } >/etc/default/grub.d/90-ntlike.cfg
}

# Les autres distributions ne lisent que /etc/default/grub.
ntl_kernel_parameters_grub() {
    local file=/etc/default/grub name line extra=$1
    for name in GRUB_CMDLINE_LINUX GRUB_CMDLINE_LINUX_DEFAULT; do
        # shellcheck disable=SC1090
        line=$(set +eu; . "$file" >/dev/null 2>&1; printf '%s' "${!name}")
        line=$(if [ -n "$extra" ]; then ntl_kernel_args "$extra" "$2" "$line"; else ntl_kernel_args '' "$2"$'\n'"$(ntl_kernel_replaced "$1")" "$line"; fi)
        if [ -n "$line" ] || grep -q "^$name=" "$file"; then
            sed -i "/^$name=/d" "$file"
            printf '%s=%s\n' "$name" "$(ntl_kernel_quote "$line")" >>"$file"
        fi
        extra=''
    done
}

# Motifs des paramètres que des ajouts remplacent.
ntl_kernel_replaced() {
    local argument
    while IFS= read -r argument; do
        case $argument in
            '' | console=* | earlycon=* | module_blacklist=* | modprobe.blacklist=* | rd.* | ip=*) ;;
            *=*) printf '%s=*\n' "${argument%%=*}" ;;
            *) printf '%s\n' "$argument" ;;
        esac
    done <<<"$1"
}

# Valeur entre apostrophes, lisible par tout shell.
ntl_kernel_quote() { printf "'%s'" "${1//\'/\'\\\'\'}"; }

# Menu de GRUB, s'il est déjà écrit ; l'installeur ou la création du disque le fait sinon.
ntl_kernel_menu() {
    if [ -f /boot/grub/grub.cfg ] && command -v update-grub >/dev/null; then
        update-grub || ntl_warn 'Menu de démarrage non refait'
    elif [ -f /boot/grub2/grub.cfg ] && [ "$NTL_FAMILY" = suse ]; then
        grub2-mkconfig -o /boot/grub2/grub.cfg || ntl_warn 'Menu de démarrage non refait'
    elif [ -f /boot/grub/grub.cfg ] && command -v grub-mkconfig >/dev/null; then
        grub-mkconfig -o /boot/grub/grub.cfg || ntl_warn 'Menu de démarrage non refait'
    fi
}

# ntl_kernel_modules load|block NOM…, ntl_kernel_modules options MODULE OPTIONS… : réglages de NTLike, réécrits en entier.
ntl_kernel_modules() {
    local action=$1 name
    shift
    case $action in
        load) printf '%s\n' "$@" | ntl_kernel_file /etc/modules-load.d/ntlike.conf ;;
        block)
            # « blacklist » n'empêche que le chargement automatique ; « install » vaut aussi pour les dépendances et « modprobe ».
            for name in "$@"; do printf 'blacklist %s\ninstall %s /bin/false\n' "$name" "$name"; done | ntl_kernel_file /etc/modprobe.d/ntlike-block.conf
            ;;
        options)
            while [ $# -ge 2 ]; do
                printf 'options %s %s\n' "$1" "$2"
                shift 2
            done | ntl_kernel_file /etc/modprobe.d/ntlike-options.conf
            ;;
    esac
    if [ "$action" != load ] && ntl_kernel_dracut; then ntl_kernel_dracut_items; fi
}

ntl_kernel_dracut() { [ -d /etc/dracut.conf.d ] || command -v dracut >/dev/null; }

# dracut ne copie /etc/modprobe.d que dans un initramfs propre au poste (« hostonly ») : ces fichiers sont nommés.
ntl_kernel_dracut_items() {
    local file=/etc/dracut.conf.d/90-ntlike.conf name items=''
    for name in /etc/modprobe.d/ntlike-block.conf /etc/modprobe.d/ntlike-options.conf; do if [ -e "$name" ]; then items+=" $name"; fi; done
    if [ -e "$file" ]; then sed -i '/^install_items+=/d' "$file"; fi
    ntl_kernel_line "$file" "install_items+=\"$items \""
}

ntl_kernel_file() {
    mkdir -p -- "${1%/*}"
    cat >"$1"
    chmod 0644 "$1"
}

# ntl_kernel_initramfs MODULE… : modules chargés dès l'initramfs, quel que soit l'outil qui le fait.
ntl_kernel_initramfs() {
    local name found=''
    [ $# -gt 0 ] || return 0
    if [ -d /etc/initramfs-tools ]; then
        found=1
        touch /etc/initramfs-tools/modules
        for name in "$@"; do grep -qxF -- "$name" /etc/initramfs-tools/modules || printf '%s\n' "$name" >>/etc/initramfs-tools/modules; done
    fi
    if ntl_kernel_dracut; then
        found=1
        # « add_drivers » les copierait sans les charger.
        ntl_kernel_line /etc/dracut.conf.d/90-ntlike.conf "force_drivers+=\" $* \""
    fi
    if [ -f /etc/mkinitcpio.conf ]; then
        found=1
        ntl_kernel_line /etc/mkinitcpio.conf.d/ntlike.conf "MODULES+=($*)"
    fi
    [ -n "$found" ] || ntl_warn "Aucun outil d'initramfs dans ce système : modules non ajoutés"
}

# ntl_kernel_line FICHIER LIGNE : ajoutée si elle n'y est pas.
ntl_kernel_line() {
    mkdir -p -- "${1%/*}"
    if ! grep -qsxF -- "$2" "$1"; then printf '%s\n' "$2" >>"$1"; fi
}

# Demande le redémarrage qui suit les étapes du premier démarrage.
ntl_kernel_restart() { if declare -F ntl_restart >/dev/null; then ntl_restart; fi; }

# Nom, version et modules d'un dkms.conf, un par ligne.
ntl_kernel_dkms_read() (
    set +eu
    export kernelver=x arch=x86_64
    # shellcheck disable=SC1090
    . "$1" >/dev/null 2>&1
    printf '%s\n' "$PACKAGE_NAME" "$PACKAGE_VERSION" "${BUILT_MODULE_NAME[@]:-$PACKAGE_NAME}"
)

# Noms des modules hors du noyau d'origine, un par ligne.
ntl_kernel_extra_modules() {
    local file shell
    shell=$(shopt -p globstar nullglob || true)
    shopt -s globstar nullglob
    for file in /usr/lib/modules/*/{updates,extra,weak-updates}/**/*.ko*; do
        file=${file##*/}
        printf '%s\n' "${file%%.ko*}"
    done
    for file in /usr/src/*/dkms.conf; do ntl_kernel_dkms_read "$file" | sed 1,2d; done
    eval "$shell"
}

# ntl_kernel_drivers [PILOTE initramfs|-]… : PILOTE est une entrée de l'ordinateur, ou « paquet:NOM » pour un paquet des dépôts. Les paquets
# s'installent ensemble : ils peuvent dépendre les uns des autres.
ntl_kernel_drivers() {
    local known unsigned name early='' modules=()
    NTL_KERNEL_PACKAGES=()
    unsigned=" $(ntl_kernel_unsigned | tr '\n' ' ')"
    ntl_kernel_dkms_key
    while [ $# -ge 2 ]; do
        name=${#NTL_KERNEL_PACKAGES[@]}
        NTL_FOUND=()
        case $1 in
            paquet:*) NTL_KERNEL_PACKAGES+=("${1#paquet:}") ;;
            *.deb | *.rpm | *.pkg.tar.*) NTL_KERNEL_PACKAGES+=("$NTL_DIR/inputs/$1") ;;
            *) ntl_kernel_driver "$NTL_DIR/inputs/$1" ;;
        esac
        if [ "$2" = initramfs ]; then
            modules+=("${NTL_FOUND[@]}")
            if [ "$name" != ${#NTL_KERNEL_PACKAGES[@]} ]; then early=1; fi
        fi
        shift 2
    done
    if [ ${#NTL_KERNEL_PACKAGES[@]} -gt 0 ]; then
        known=" $(ntl_kernel_extra_modules | tr '\n' ' ')"
        ntl_kernel_packages "${NTL_KERNEL_PACKAGES[@]}"
        if [ -n "$early" ]; then
            while IFS= read -r name; do case $known in *" $name "*) ;; *) modules+=("$name") ;; esac; done < <(ntl_kernel_extra_modules | sort -u)
        fi
    fi
    ntl_kernel_dkms_forget
    while IFS= read -r name; do
        case $unsigned in *" $name "*) ;; *) ntl_warn "Module non signé, refusé si Secure Boot est actif : ${name##*/}" ;; esac
    done < <(ntl_kernel_unsigned)
    ntl_kernel_initramfs "${modules[@]}"
}
NTL_KERNEL_PACKAGES=()

# Modules sans signature, hors de ceux du noyau d'origine, un chemin par ligne.
ntl_kernel_unsigned() {
    local file
    while IFS= read -r -d '' file; do ntl_kernel_is_signed "$file" || printf '%s\n' "$file"; done < <(
        find /usr/lib/modules/*/updates /usr/lib/modules/*/extra /usr/lib/modules/*/kernel/drivers/extra -type f -name '*.ko*' -print0 2>/dev/null)
}

# DKMS signe avec la clé du preset, le temps de l'étape : elle ne reste pas sur le poste.
ntl_kernel_dkms_key() {
    NTL_KERNEL_KEY=''
    if [ -f /var/lib/dkms/mok.key ]; then NTL_KERNEL_KEY=1; fi
    if [ -f "$NTL_DIR/inputs/kernel-key" ]; then
        NTL_KERNEL_CERTIFICATE=$(mktemp)
        ntl_kernel_der "$NTL_KERNEL_CERTIFICATE"
        mkdir -p /etc/dkms/framework.conf.d
        printf 'mok_signing_key="%s"\nmok_certificate="%s"\n' "$NTL_DIR/inputs/kernel-key" "$NTL_KERNEL_CERTIFICATE" >/etc/dkms/framework.conf.d/ntlike.conf
    fi
}

ntl_kernel_dkms_forget() {
    if [ -f /etc/dkms/framework.conf.d/ntlike.conf ]; then
        unlink /etc/dkms/framework.conf.d/ntlike.conf
        unlink "$NTL_KERNEL_CERTIFICATE"
        rmdir --ignore-fail-on-non-empty /etc/dkms/framework.conf.d /etc/dkms
    fi
    # Clé que DKMS vient de créer : commune à tous les postes, elle permettrait de signer pour chacun d'eux.
    if [ -z "$NTL_KERNEL_KEY" ] && [ "$NTL_MOMENT" = image ]; then rm -f /var/lib/dkms/mok.key /var/lib/dkms/mok.pub; fi
}

# ntl_kernel_driver CHEMIN : module compilé, dossier ou archive de sources, de modules ou de paquets ; NTL_FOUND reçoit les noms des
# modules, NTL_KERNEL_PACKAGES les paquets.
ntl_kernel_driver() {
    local path=$1 work file shell sources=() compiled=() packages=() names=()
    work=$(mktemp -d)
    if [ -d "$path" ]; then
        cp -R -- "$path/." "$work/"
    else
        case $path in
            *.ko | *.ko.xz | *.ko.zst | *.ko.gz) cp -- "$path" "$work/" ;;
            *.zip) if command -v unzip >/dev/null; then unzip -q "$path" -d "$work"; else python3 -m zipfile -e "$path" "$work"; fi ;;
            *) tar -xf "$path" -C "$work" ;;
        esac
    fi
    shell=$(shopt -p globstar nullglob || true)
    shopt -s globstar nullglob
    sources=("$work"/**/dkms.conf)
    compiled=("$work"/**/*.ko "$work"/**/*.ko.xz "$work"/**/*.ko.zst "$work"/**/*.ko.gz)
    case $NTL_FAMILY in debian) packages=("$work"/**/*.deb) ;; arch) packages=("$work"/**/*.pkg.tar.*) ;; *) packages=("$work"/**/*.rpm) ;; esac
    eval "$shell"
    if [ ${#sources[@]} -gt 0 ]; then
        for file in "${sources[@]}"; do ntl_kernel_dkms "${file%/dkms.conf}"; names+=("${NTL_FOUND[@]}"); done
    elif [ ${#compiled[@]} -gt 0 ]; then
        for file in "${compiled[@]}"; do ntl_kernel_module "$file"; names+=("${NTL_FOUND[@]}"); done
    elif [ ${#packages[@]} -gt 0 ]; then
        # Lisibles jusqu'à leur installation, avec les autres.
        NTL_KERNEL_PACKAGES+=("${packages[@]}")
        NTL_FOUND=()
        return
    else
        ntl_fail "Ni module .ko, ni sources DKMS (dkms.conf), ni paquet : ${path##*/}"
    fi
    rm -rf --one-file-system -- "${work:?}"
    NTL_FOUND=("${names[@]}")
}

# ntl_kernel_firmware ENTRÉE NOM : fichier, ou dossier dont le contenu rejoint celui des microprogrammes.
ntl_kernel_firmware() {
    local folder=/usr/lib/firmware
    if [ ! -L /lib ] && [ -d /lib/firmware ]; then folder=/lib/firmware; fi
    if [ -d "$NTL_DIR/inputs/$1" ]; then ntl_file_copy "$1" "$folder" 0644 root:root; else ntl_file_copy "$1" "$folder/$2" 0644 root:root; fi
}

# sign-file vient avec les en-têtes ; sans eux, le module n'est pas signé.
ntl_kernel_headers_for_sign() {
    if [ -f "$NTL_DIR/inputs/kernel-key" ] && [ -d "/usr/lib/modules/$1" ] && ! command -v kmodsign >/dev/null; then ntl_kernel_headers "$1" || true; fi
}

# Texte d'un module, compressé ou non.
ntl_kernel_module_text() {
    case $1 in *.xz) xz -dc -- "$1" ;; *.zst) zstd -dcq -- "$1" ;; *.gz) gzip -dc -- "$1" ;; *) cat -- "$1" ;; esac
}

# Module compilé : rangé dans « updates » du noyau pour lequel il a été fait.
ntl_kernel_module() {
    local file=$1 name=${1##*/} version folder
    version=$(ntl_kernel_module_text "$file" | tr '\0' '\n' | sed -n 's/^vermagic=\([^ ]*\).*/\1/p' | sed -n 1p) || true
    [ -n "$version" ] || ntl_fail "Pas un module du noyau : $name"
    ntl_kernel_headers_for_sign "$version"
    folder=/usr/lib/modules/$version
    if [ ! -d "$folder" ]; then ntl_warn "$name est fait pour le noyau $version, absent de ce système"; fi
    mkdir -p -- "$folder/updates/ntlike"
    cp -- "$file" "$folder/updates/ntlike/$name"
    chmod 0644 "$folder/updates/ntlike/$name"
    ntl_kernel_sign "$version" "$folder/updates/ntlike/$name"
    NTL_FOUND=("${name%%.ko*}")
}

# ntl_kernel_der FICHIER : certificat du preset au format DER, que tous les outils lisent.
ntl_kernel_der() {
    if grep -aq 'BEGIN CERTIFICATE' "$NTL_DIR/inputs/kernel-certificate"; then
        sed -n '/BEGIN CERTIFICATE/,/END CERTIFICATE/p' "$NTL_DIR/inputs/kernel-certificate" | sed '/-----/d' | tr -d '\r\n' | base64 -d >"$1"
    else
        cat -- "$NTL_DIR/inputs/kernel-certificate" >"$1"
    fi
}

ntl_kernel_is_signed() { ntl_kernel_module_text "$1" | tail -c 28 | grep -a 'Module signature appended' >/dev/null; }

# ntl_kernel_sign VERSION MODULE : avec la clé du preset (NTL_DIR/inputs/kernel-key et kernel-certificate), s'il en a une.
ntl_kernel_sign() {
    local tool certificate file=$2
    if [ -f "$NTL_DIR/inputs/kernel-key" ]; then
        case $file in *.xz | *.zst | *.gz) ntl_kernel_module_text "$file" >"${file%.*}"; unlink "$file"; file=${file%.*} ;; esac
        certificate=$(mktemp)
        ntl_kernel_der "$certificate"
        for tool in "/usr/src/linux-headers-$1/scripts/sign-file" "/usr/lib/modules/$1/build/scripts/sign-file" "$(command -v kmodsign || true)"; do
            if [ -x "$tool" ]; then "$tool" sha512 "$NTL_DIR/inputs/kernel-key" "$certificate" "$file"; break; fi
        done
        unlink "$certificate"
        if ! ntl_kernel_is_signed "$file"; then printf "L'outil sign-file du noyau %s manque (paquet d'en-têtes).\n" "$1"; fi
    fi
}

# En-têtes d'un noyau, pour construire des modules.
ntl_kernel_headers() {
    [ ! -e "/usr/lib/modules/$1/build/Makefile" ] || return 0
    case $NTL_FAMILY in
        debian) ntl_kernel_packages "linux-headers-$1" ;;
        redhat) ntl_kernel_packages "kernel-devel-uname-r = $1" ;;
        suse) ntl_kernel_packages "kernel-${1##*-}-devel" ;;
        arch) ntl_kernel_packages "$(pacman -Qoq "/usr/lib/modules/$1/vmlinuz")-headers" ;;
    esac
}

# En-têtes de chaque noyau présent.
ntl_kernel_headers_all() {
    local version
    ntl_kernel_versions
    if [ ${#NTL_KERNELS[@]} -eq 0 ]; then ntl_warn "Aucun noyau dans ce système : en-têtes non ajoutés"; fi
    for version in "${NTL_KERNELS[@]}"; do ntl_kernel_headers "$version"; done
}

# ntl_kernel_dkms DOSSIER : sources ajoutées à DKMS et construites pour chaque noyau ; un noyau posé plus tard les reconstruit.
ntl_kernel_dkms() {
    local name release version modules=()
    command -v dkms >/dev/null || ntl_kernel_packages dkms
    { read -r name && read -r release && mapfile -t modules; } < <(ntl_kernel_dkms_read "$1/dkms.conf")
    if [ -z "$name" ] || [ -z "$release" ]; then ntl_fail "dkms.conf sans PACKAGE_NAME ou PACKAGE_VERSION"; fi
    mkdir -p -- "/usr/src/${name:?}-${release:?}"
    cp -R -- "$1/." "/usr/src/$name-$release/"
    [ -n "$(dkms status -m "$name" -v "$release" 2>/dev/null)" ] || dkms add -m "$name" -v "$release"
    ntl_kernel_versions
    if [ ${#NTL_KERNELS[@]} -eq 0 ]; then ntl_warn "Aucun noyau dans ce système : $name sera construit avec celui de l'installeur, s'il a ses en-têtes"; fi
    for version in "${NTL_KERNELS[@]}"; do
        ntl_kernel_headers "$version"
        if ! dkms install --force -m "$name" -v "$release" -k "$version"; then
            tail -n 40 "/var/lib/dkms/$name/$release/build/make.log" 2>/dev/null || true
            ntl_fail "Pilote $name $release non construit pour le noyau $version"
        fi
    done
    NTL_FOUND=("${modules[@]}")
}

# ntl_kernel_certificate_store : certificat du preset gardé sur le poste, au format DER, avec l'outil qui l'inscrira.
ntl_kernel_certificate_store() {
    local certificate=/usr/local/share/ntlike/mok.der
    mkdir -p -- "${certificate%/*}"
    ntl_kernel_der "$certificate"
    chmod 0644 "$certificate"
    command -v mokutil >/dev/null || ntl_kernel_packages mokutil
}

# ntl_kernel_certificate_enroll : demande l'inscription au micrologiciel ; MokManager la propose au redémarrage, avec MOK_PASSWORD.
ntl_kernel_certificate_enroll() {
    local certificate=/usr/local/share/ntlike/mok.der code=0
    if ! mokutil --sb-state >/dev/null 2>&1; then
        printf 'Pas de Secure Boot sur ce poste.\n'
        return
    fi
    if grep -q 'already enrolled' <<<"$(mokutil --test-key "$certificate" 2>/dev/null)"; then return; fi
    printf '%s\n%s\n' "$MOK_PASSWORD" "$MOK_PASSWORD" | mokutil --import "$certificate" || code=$?
    [ "$code" = 0 ] || ntl_fail 'Certificat non inscrit'
    ntl_kernel_restart
}

# ntl_kernel_recommended : pilotes que la distribution propose pour le matériel du poste.
ntl_kernel_recommended() {
    local before
    if [ "$NTL_FAMILY" = debian ] && ! command -v ubuntu-drivers >/dev/null; then ntl_kernel_packages ubuntu-drivers-common || true; fi
    if ! command -v ubuntu-drivers >/dev/null; then
        ntl_warn 'Cette distribution ne recommande pas de pilotes'
        return
    fi
    before=$(dpkg-query -W | wc -l)
    ubuntu-drivers install || ntl_warn 'Pilotes recommandés non installés'
    if [ "$(dpkg-query -W | wc -l)" != "$before" ]; then ntl_kernel_restart; fi
}

# ntl_kernel_finish : dépendances des modules, puis initramfs de chaque noyau, une seule fois. Une image que l'installeur copie n'en a pas :
# il le fait lui-même, avec les réglages posés ici.
ntl_kernel_finish() {
    local version file initramfs=''
    ntl_kernel_versions
    for file in /boot/initrd.img-* /boot/initramfs-*.img /boot/initrd-*; do if [ -s "$file" ]; then initramfs=1; fi; done
    for version in "${NTL_KERNELS[@]}"; do
        if command -v depmod >/dev/null; then depmod "$version"; fi
        if [ -z "$initramfs" ] && [ "$NTL_MOMENT" = image ]; then continue; fi
        if [ "$NTL_FAMILY" = debian ]; then
            if command -v update-initramfs >/dev/null; then env -u INITRD update-initramfs -c -k "$version"; fi
        elif command -v mkinitcpio >/dev/null || ! command -v dracut >/dev/null; then
            :
        elif [ "$NTL_FAMILY" = suse ]; then
            dracut --force --no-hostonly --kver "$version" "/boot/initrd-$version"
        else
            dracut --force --no-hostonly --kver "$version" "/boot/initramfs-$version.img"
        fi
    done
    # L'outil est parti avec un retrait demandé : l'initramfs d'avant reste.
    if [ -n "$initramfs" ] && ! command -v update-initramfs >/dev/null && ! command -v mkinitcpio >/dev/null && ! command -v dracut >/dev/null; then ntl_warn 'Initramfs non refait : son outil est absent.'; fi
    if command -v mkinitcpio >/dev/null && { [ -n "$initramfs" ] || [ "$NTL_MOMENT" != image ]; }; then mkinitcpio -P; fi
    ntl_kernel_menu
}
