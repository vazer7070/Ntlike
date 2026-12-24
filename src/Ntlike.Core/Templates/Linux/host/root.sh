# Racine d'une image, préparée pour y lancer des programmes.

# ntl_enter_root : /dev sans aucun disque de la machine, /run et /tmp hors de l'image. Un fichier « ntl_enter_FAMILLE » complète la
# préparation pour les outils de paquets de l'image ; ntl_lend_files ajoute, à chaque étape, ce qui remplace des fichiers de l'image.
ntl_enter_root() {
    local name device root=$NTL_ROOT
    for name in dev proc sys run tmp; do mkdir -p -- "$root/$name"; done
    mount -t proc proc "$root/proc"
    mount -t sysfs -o ro sysfs "$root/sys"
    mount -t tmpfs -o mode=0755,nosuid tmpfs "$root/dev"
    for device in 'null 1 3' 'zero 1 5' 'full 1 7' 'random 1 8' 'urandom 1 9' 'tty 5 0'; do
        # shellcheck disable=SC2086
        set -- $device
        mknod -m 666 "$root/dev/$1" c "$2" "$3"
    done
    mkdir -- "$root/dev/pts" "$root/dev/shm"
    mount -t devpts -o newinstance,ptmxmode=666,mode=620,gid=5 devpts "$root/dev/pts"
    mount -t tmpfs -o mode=1777,nosuid,nodev tmpfs "$root/dev/shm"
    ln -s pts/ptmx "$root/dev/ptmx"
    ln -s /proc/self/fd "$root/dev/fd"
    ln -s fd/0 "$root/dev/stdin"
    ln -s fd/1 "$root/dev/stdout"
    ln -s fd/2 "$root/dev/stderr"
    mount -t tmpfs -o mode=0755,nosuid,nodev tmpfs "$root/run"
    # Sur le disque : certains programmes d'installation y déposent des gigaoctets.
    mount --bind -- "$NTL_SESSION/tmp" "$root/tmp"
    chmod 1777 "$root/tmp"
    mkdir -p -- "$root/run/ntlike" "$root/run/lock"
    mount --rbind -- "$NTL_SHARE" "$root/run/ntlike"
    # Une entrée ajoutée plus tard au partage y apparaît ; démonter cette copie ne démonte pas le partage.
    mount --make-rslave -- "$root/run/ntlike"
    ntl_enter_tools
    if [ -x "$root/usr/bin/dpkg" ]; then ntl_enter_debian; fi
}

# Le temps d'une étape : noms de domaine de cette machine, aucun service démarré, dépôt du support (« cdrom.sources », 26.04 et suivants)
# vide tant qu'il n'est pas présent.
ntl_lend_files() {
    local root=$NTL_ROOT names=/etc/resolv.conf
    if [ -s "$names" ]; then ntl_lend /etc/resolv.conf 0644 <"$names"; fi
    [ -x "$root/usr/bin/dpkg" ] || return 0
    printf '#!/bin/sh\nexit 101\n' | ntl_lend /usr/sbin/policy-rc.d 0755
    if [ -f "$root/etc/apt/sources.list.d/cdrom.sources" ] && [ ! -d "$root/cdrom/dists" ]; then ntl_lend /etc/apt/sources.list.d/cdrom.sources 0644 </dev/null; fi
}

# ntl_lend CHEMIN DROITS : met de côté le fichier, le lien ou l'absence de fichier de l'image et le remplace par l'entrée standard. Une copie,
# jamais un montage : une étape peut la changer, la remplacer ou la retirer sans toucher à celle de cette machine.
ntl_lend() {
    local file=$NTL_ROOT$1 kept=$NTL_SESSION/lent/${1//\//%}
    if [ ! -d "${file%/*}" ] || { [ -d "$file" ] && [ ! -L "$file" ]; }; then return 0; fi
    mkdir -p -- "$kept"
    cat >"$kept/lent"
    while mountpoint -q -- "$file"; do umount -l -- "$file"; done
    if [ -e "$file" ] || [ -L "$file" ]; then cp -a -- "$file" "$kept/own"; fi
    rm -f -- "$file"
    cp -- "$kept/lent" "$file"
    chmod "$2" "$file"
    stat -c '%y' -- "$file" >"$kept/date"
    stat -c '%a %u:%g' -- "$file" >"$kept/rights"
}

# ntl_take_back : remet les fichiers de l'image mis de côté. Ce qu'une étape a écrit, remplacé ou retiré reste.
ntl_take_back() {
    local kept file rights
    for kept in "$NTL_SESSION/lent"/*; do
        [ -d "$kept" ] || continue
        file=${kept##*/}
        file=$NTL_ROOT${file//%//}
        if [ -f "$file" ] && [ ! -L "$file" ] && [ "$(stat -c '%y' -- "$file")" = "$(cat -- "$kept/date")" ] && cmp -s -- "$file" "$kept/lent"; then
            rights=$(stat -c '%a %u:%g' -- "$file")
            # L'étiquette de SELinux que l'étape a pu donner.
            if [ -f "$kept/own" ] && [ ! -L "$kept/own" ]; then cp --attributes-only --preserve=xattr -- "$file" "$kept/own"; fi
            rm -f -- "$file"
            if [ -e "$kept/own" ] || [ -L "$kept/own" ]; then cp -a -- "$kept/own" "$file"; fi
            if [ "$rights" != "$(cat -- "$kept/rights")" ] && [ -f "$file" ] && [ ! -L "$file" ]; then
                chown "${rights#* }" -- "$file"
                chmod "${rights% *}" -- "$file"
            fi
        fi
        rm -rf -- "$kept"
    done
}

# ntl_forget_lent SYSTÈME : un fichier mis de côté puis remis est dans la couche des modifications ; il la quitte s'il n'a pas changé.
ntl_forget_lent() {
    local name file layer base=$NTL_SESSION/$1
    for name in etc/resolv.conf usr/sbin/policy-rc.d etc/apt/sources.list.d/cdrom.sources; do
        file=$base/upper/$name
        if [ ! -f "$file" ] && [ ! -L "$file" ]; then continue; fi
        while IFS= read -r layer; do
            layer=$base/lower/$layer/$name
            if [ ! -e "$layer" ] && [ ! -L "$layer" ]; then continue; fi
            if [ "$(stat -c '%f %u %g %s %Y' -- "$file")" = "$(stat -c '%f %u %g %s %Y' -- "$layer")" ] &&
                { if [ -L "$file" ]; then [ "$(readlink -- "$file")" = "$(readlink -- "$layer")" ]; else cmp -s -- "$file" "$layer"; fi; }; then rm -f -- "$file"; fi
            break
        done < <(find "$base/lower" -mindepth 1 -maxdepth 1 -printf '%f\n' | sort -rn)
    done
}

# Certaines images n'ont pas awk ou find, qu'emploient les étapes : ceux de cette machine leur sont prêtés, avec leurs bibliothèques.
ntl_enter_tools() {
    local file name program bin=$NTL_SHARE/bin
    for name in awk find; do
        # shellcheck disable=SC2016
        if [ -e "$bin/$name" ] || chroot "$NTL_ROOT" /bin/sh -c 'command -v "$1"' sh "$name" >/dev/null 2>&1; then continue; fi
        program=$(readlink -f -- "$(command -v "$name")") || continue
        mkdir -p -- "$bin/lib"
        cp -L -- "$program" "$bin/lib/$name"
        while IFS= read -r file; do
            cp -L -- "$file" "$bin/lib/"
            case ${file##*/} in ld-* | ld[0-9]*) printf '#!/bin/sh\nexec /run/ntlike/bin/lib/%s --library-path /run/ntlike/bin/lib /run/ntlike/bin/lib/%s "$@"\n' "${file##*/}" "$name" >"$bin/$name" ;; esac
        done < <(ldd "$program" | sed -nE 's|^[^/]*(/[^ ]+) \(0x.*|\1|p')
        if [ -f "$bin/$name" ]; then chmod 0755 "$bin/$name"; fi
    done
}

# Debian et Ubuntu : listes et paquets téléchargés hors de l'image, communs aux constructions de la même version.
ntl_enter_debian() {
    local root=$NTL_ROOT cache
    # shellcheck disable=SC1091
    cache=$NTL_CACHE/apt/$(. "$root/etc/os-release" 2>/dev/null; printf '%s-%s' "${ID:-debian}" "${VERSION_ID:-${VERSION_CODENAME:-x}}")-$(chroot "$root" dpkg --print-architecture)
    mkdir -p -- "$cache/lists/partial" "$cache/archives/partial" "$root/var/lib/apt/lists" "$root/var/cache/apt/archives" "$root/etc/apt/apt.conf.d"
    mount --bind -- "$cache/lists" "$root/var/lib/apt/lists"
    mount --bind -- "$cache/archives" "$root/var/cache/apt/archives"
    cat >"$root/etc/apt/apt.conf.d/zzzz-ntlike" <<'CONF'
#clear APT::Update::Post-Invoke-Success;
#clear APT::Update::Post-Invoke;
#clear DPkg::Post-Invoke;
APT::Sandbox::User "root";
APT::Keep-Downloaded-Packages "true";
Acquire::Retries "3";
Acquire::Languages "none";
Dpkg::Use-Pty "0";
CONF
    # Index des pages de manuel : refait plus tard par le système installé.
    if [ -e "$root/var/lib/man-db/auto-update" ]; then
        rm -f -- "$root/var/lib/man-db/auto-update"
        : >"$NTL_SESSION/man-db"
    fi
}

# Démonte tout ce qui est sous la racine et retire ce que ntl_enter_root y a écrit.
ntl_leave_root() {
    local mounted root=$NTL_ROOT
    # Le noyau écrit une espace \040 : un chemin se compare une fois relu.
    while IFS= read -r mounted; do
        printf -v mounted '%b' "$mounted"
        if [[ $mounted == "$root"/* ]]; then umount -l -- "$mounted"; fi
    done < <(cut -d ' ' -f 5 /proc/self/mountinfo | tac)
    ntl_take_back
    rm -f -- "$root/etc/apt/apt.conf.d/zzzz-ntlike"
    if [ -e "$NTL_SESSION/man-db" ]; then
        rm -f -- "$NTL_SESSION/man-db"
        if [ -d "$root/var/lib/man-db" ]; then : >"$root/var/lib/man-db/auto-update"; fi
    fi
}
