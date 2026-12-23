# setup.sh VERSION DÉPÔT PAQUET… — installe les programmes dont NTLike a besoin ; relançable, sans question.
# VERSION : celle de la distribution « NTLike », dont les réglages sont alors écrits aussi ; vide : seuls les paquets sont ajoutés.
# DÉPÔT   : adresse du dépôt Ubuntu de la distribution ; vide : celui d'Ubuntu.
stamp=$1 mirror=$2
shift 2
export DEBIAN_FRONTEND=noninteractive DEBCONF_NONINTERACTIVE_SEEN=true NEEDRESTART_SUSPEND=1

command -v apt-get >/dev/null || ntl_fail "apt est absent de ce système : installez les programmes avec son gestionnaire de paquets."

if [ -n "$stamp" ]; then
    # shellcheck disable=SC1091
    . /etc/os-release
    [ "${ID:-}" = ubuntu ] || ntl_fail "La distribution NTLike doit être une Ubuntu (${ID:-inconnue})."
    if [ -z "$mirror" ]; then
        case $(dpkg --print-architecture) in amd64 | i386) mirror=http://archive.ubuntu.com/ubuntu ;; *) mirror=http://ports.ubuntu.com/ubuntu-ports ;; esac
    fi
    # Aucun service ne démarre pendant une installation.
    printf '#!/bin/sh\nexit 101\n' >/usr/sbin/policy-rc.d
    chmod 755 /usr/sbin/policy-rc.d
    cat >/etc/apt/apt.conf.d/90ntlike <<'END'
APT::Install-Recommends "false";
APT::Install-Suggests "false";
Acquire::Languages "none";
Dpkg::Options { "--force-confdef"; "--force-confold"; "--force-unsafe-io"; };
END
    {
        printf 'path-exclude=/usr/share/%s/*\n' doc man info locale
        echo 'path-include=/usr/share/doc/*/copyright'
        # Émulateurs : arm64, arm et riscv64 suffisent aux images prises en charge ; les autres pèsent 130 Mo.
        printf 'path-exclude=/usr/bin/qemu-%s*\n' alpha amd64 armeb cris hexagon hppa i386 loong m68k microblaze mips nios2 or1k power ppc riscv32 s390x sh4 sparc \
            xtensa aarch64_be
    } >/etc/dpkg/dpkg.cfg.d/90ntlike
    rm -f /etc/apt/sources.list /etc/apt/sources.list.d/ubuntu.sources
    printf '%s\n' 'Types: deb' "URIs: $mirror" "Suites: $VERSION_CODENAME $VERSION_CODENAME-updates $VERSION_CODENAME-security" \
        'Components: main universe' 'Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg' >/etc/apt/sources.list.d/ntlike.sources
    printf '%s\n' '[boot]' systemd=false '[automount]' enabled=true mountFsTab=false root=/mnt/ '[interop]' enabled=false appendWindowsPath=false \
        '[network]' hostname=ntlike '[user]' default=root >/etc/wsl.conf
    printf '%s\n' '[oobe]' defaultName=NTLike '[shortcut]' enabled=false '[windowsterminal]' enabled=false >/etc/wsl-distribution.conf
fi

# setup_apt DÉBUT TÉLÉCHARGÉ FIN COMMANDE… : apt-get, dont l'avancement devient celui de l'étape.
setup_apt() {
    local from=$1 middle=$2 to=$3 code=0 reader
    shift 3
    exec 5> >(
        while IFS=: read -r kind _ percent _; do
            percent=${percent%%.*}
            [[ $percent =~ ^[0-9]+$ ]] || continue
            case $kind in
                dlstatus) ntl_progress $((from + percent * (middle - from) / 100)) ;;
                pmstatus) ntl_progress $((middle + percent * (to - middle) / 100)) ;;
            esac
        done | uniq)
    reader=$!
    apt-get -q -y -o Acquire::Retries=3 -o DPkg::Lock::Timeout=300 -o Dpkg::Use-Pty=false -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold \
        -o APT::Status-Fd=5 "$@" || code=$?
    exec 5>&-
    wait "$reader" || :
    return "$code"
}

echo "Listes de paquets"
setup_apt 1 8 8 update
if [ -n "$stamp" ]; then
    echo "Mises à jour"
    setup_apt 8 14 20 upgrade
fi

known=$(apt-cache pkgnames)
setup_known() { grep -qxF -- "$1" <<<"$known" && [[ $(apt-cache policy -- "$1") != *"Candidate: (none)"* ]]; }
packages=()
for name in "$@"; do
    if [ "$name" = qemu-user ] && setup_known qemu-user-static; then continue; fi   # même rôle, sans dépendre des bibliothèques du système
    if setup_known "$name"; then packages+=("$name"); else echo "Paquet absent du dépôt : $name"; fi
done
echo "Programmes (${#packages[@]} paquets)"
setup_apt 20 55 98 --no-install-recommends install "${packages[@]}"

if [ -n "$stamp" ]; then
    apt-get -q clean
    rm -rf /var/lib/apt/lists/*
    printf '%s\n' "$stamp" >/etc/ntlike-version
fi
ntl_progress 100
