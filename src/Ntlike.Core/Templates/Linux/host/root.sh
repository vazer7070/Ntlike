# Racine d'une image, préparée pour y lancer des programmes.

# ntl_enter_root : /dev sans aucun disque de la machine, /run et /tmp en mémoire, aucun service démarré. Un fichier « ntl_enter_FAMILLE »
# complète la préparation pour les outils de paquets de l'image.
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
    ntl_enter_names
    ntl_enter_tools
    if [ -x "$root/usr/bin/dpkg" ]; then ntl_enter_debian; fi
}

# Noms de domaine : /etc/resolv.conf est le plus souvent un lien vers /run, qu'il suffit de remplir ; sinon il est recouvert.
ntl_enter_names() {
    local root=$NTL_ROOT target
    if [ -L "$root/etc/resolv.conf" ]; then
        target=/run/$(readlink "$root/etc/resolv.conf" | sed 's|^.*run/||')
        mkdir -p -- "$(dirname -- "$root$target")"
        cp -L /etc/resolv.conf "$root$target" 2>/dev/null || true
    elif [ -e "$root/etc/resolv.conf" ] && [ -e /etc/resolv.conf ]; then
        mount --bind /etc/resolv.conf "$root/etc/resolv.conf"
    fi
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

# Debian et Ubuntu : listes et paquets téléchargés hors de l'image, communs aux constructions de la même version ; aucun service démarré.
ntl_enter_debian() {
    local root=$NTL_ROOT cache
    # shellcheck disable=SC1091
    cache=$NTL_CACHE/apt/$(. "$root/etc/os-release" 2>/dev/null; printf '%s-%s' "${ID:-debian}" "${VERSION_ID:-${VERSION_CODENAME:-x}}")-$(chroot "$root" dpkg --print-architecture)
    mkdir -p -- "$cache/lists/partial" "$cache/archives/partial" "$root/var/lib/apt/lists" "$root/var/cache/apt/archives" "$root/etc/apt/apt.conf.d"
    mount --bind -- "$cache/lists" "$root/var/lib/apt/lists"
    mount --bind -- "$cache/archives" "$root/var/cache/apt/archives"
    # Le dépôt du support (« cdrom.sources », 26.04 et suivants) est masqué tant qu'il n'est pas présent.
    if [ -f "$root/etc/apt/sources.list.d/cdrom.sources" ] && [ ! -d "$root/cdrom/dists" ]; then
        mount --bind "$root/dev/null" "$root/etc/apt/sources.list.d/cdrom.sources"
    fi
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
    if [ ! -e "$root/usr/sbin/policy-rc.d" ]; then
        : >"$root/usr/sbin/policy-rc.d"
        : >"$NTL_SESSION/policy"
    fi
    printf '#!/bin/sh\nexit 101\n' >"$root/run/policy-rc.d"
    chmod 0755 "$root/run/policy-rc.d"
    mount --bind "$root/run/policy-rc.d" "$root/usr/sbin/policy-rc.d"
}

# Démonte tout ce qui est sous la racine et retire ce que ntl_enter_root y a écrit.
ntl_leave_root() {
    local mounted root=$NTL_ROOT
    while IFS= read -r mounted; do umount -l -- "$mounted"; done < <(
        awk -v root="$root/" 'index($5, root) == 1 { print $5 }' /proc/self/mountinfo | tac | while IFS= read -r mounted; do printf '%b\n' "$mounted"; done)
    rm -f -- "$root/etc/apt/apt.conf.d/zzzz-ntlike"
    if [ -e "$NTL_SESSION/policy" ]; then rm -f -- "$root/usr/sbin/policy-rc.d" "$NTL_SESSION/policy"; fi
    if [ -e "$NTL_SESSION/man-db" ]; then
        rm -f -- "$NTL_SESSION/man-db"
        if [ -d "$root/var/lib/man-db" ]; then : >"$root/var/lib/man-db/auto-update"; fi
    fi
}
