#!/bin/sh
# Lance les étapes de NTLike dans le système qui vient d'être installé. Appelé par les réponses de l'installeur (late-commands,
# success_command) ou par son propre crochet de fin (Debian, Anaconda, Agama). Lu par le sh réduit de l'installeur Debian : ni bash, ni
# option longue.
# NTL_ROOT : système installé (/target) ; NTL_HOST : nom d'ordinateur propre à cette installation, jetons compris ; NTL_MEDIA : adresse du support, lu par le réseau.
# Rend toujours 0 : un échec est noté dans /var/log/ntlike/install et montré à l'ouverture de session, l'installation se termine.
root=${NTL_ROOT:-/target}
here=$(cd "$(dirname "$0")" && pwd)
place=/var/lib/ntlike-install
logs=/var/log/ntlike/install
list=/etc/apt/sources.list.d/ntlike-media.list
for repos in /etc/zypp/repos.d /etc/yum.repos.d; do if [ -d "$root$repos" ]; then break; fi; done
media=/var/lib/ntlike-media
[ -d "$root/usr" ] && [ -f "$here/run.sh" ] || exit 0

say() { if command -v logger >/dev/null 2>&1; then logger -t ntlike "$*"; fi; echo "NTLike : $*"; }
mounted() { grep -q " $1 " /proc/mounts; }

# Exécute dans le système installé, avec /proc, /sys, /dev et sans démarrer de service : l'installeur a son propre outil pour cela.
inside() {
    if command -v in-target >/dev/null 2>&1; then in-target "$@"; return; fi
    if command -v curtin >/dev/null 2>&1; then curtin in-target -t "$root" -- "$@"; return; fi
    for point in proc sys dev dev/pts run; do
        if mounted "$root/$point"; then continue; fi
        mkdir -p "$root/$point"
        mount -o bind "/$point" "$root/$point" && points="$root/$point $points"
    done
    policy=''
    if [ ! -e "$root/usr/sbin/policy-rc.d" ]; then
        policy=$root/usr/sbin/policy-rc.d
        printf '#!/bin/sh\nexit 101\n' >"$policy" && chmod 755 "$policy"
    fi
    result=0
    chroot "$root" "$@" || result=$?
    [ -z "$policy" ] || rm -f "$policy"
    for point in $points; do umount "$point" 2>/dev/null || umount -l "$point"; done
    points=''
    return $result
}
points=''

mkdir -p "$root$place" "$root$logs"
chmod 700 "$root$place"
mount -o bind "$here" "$root$place" || cp -a "$here/." "$root$place/"

# Le dépôt du support sert aux étapes qui ajoutent des paquets.
if [ -d "$here/../dists" ] && [ -d "$root${list%/*}" ]; then
    mkdir -p "$root$media"
    if mount -o bind "$here/.." "$root$media"; then
        for suite in "$root$media"/dists/*; do
            if [ -L "$suite" ] || [ ! -f "$suite/Release" ]; then continue; fi
            names=$(sed -n 's/^Components: *//p' "$suite/Release")
            parts=''
            for part in $names; do if [ -d "$suite/$part" ]; then parts="$parts $part"; fi; done
            if [ -n "$parts" ]; then echo "deb [trusted=yes] file:$media ${suite##*/}$parts" >>"$root$list"; fi
        done
    fi
fi

# Dépôts rpm du support, dont .repos donne les dossiers : l'image et les paquets joints.
found=''
if [ -s "$here/.repos" ] && [ -d "$root$repos" ] && { [ -n "$NTL_MEDIA" ] || mkdir -p "$root$media" && mount -o bind "$here/.." "$root$media"; }; then
    found=$repos/ntlike-media.repo
    number=0
    while IFS= read -r folder; do
        number=$((number + 1))
        printf '[ntlike-media-%s]\nname=ntlike-media-%s\nbaseurl=%s\nenabled=1\ngpgcheck=0\nrepo_gpgcheck=0\n' "$number" "$number" "${NTL_MEDIA:-file://$media}$folder"
        if [ "$repos" = /etc/zypp/repos.d ]; then echo pkg_gpgcheck=0; fi
    done <"$here/.repos" >"$root$found"
fi

code=0
inside env NTL_MOMENT=install NTL_HOST="$NTL_HOST" bash "$place/run.sh" "$logs" || code=$?
if [ -f "$root$list" ]; then rm -f "$root$list" "$root"/var/lib/apt/lists/*ntlike-media*; fi
if [ -n "$found" ]; then rm -rf "$root$found" "$root"/var/cache/dnf/ntlike-media-* "$root"/var/cache/libdnf5/ntlike-media-* "$root"/var/cache/zypp/*/ntlike-media-*; fi
if mounted "$root$media"; then umount "$root$media" 2>/dev/null || umount -l "$root$media"; fi
rmdir "$root$media" 2>/dev/null

# Le premier démarrage n'a pas à refaire ces étapes, ni à remettre le nom commun à toutes les installations.
if [ -d "$root/var/lib/ntlike" ]; then
    : >"$root/var/lib/ntlike/installed"
    if [ -n "$NTL_HOST" ] && [ ! -e "$root/var/lib/ntlike/host" ]; then cp "$root/etc/hostname" "$root/var/lib/ntlike/host"; fi
fi

if [ "$code" = 0 ]; then
    say "terminé"
else
    say "échec (code $code) : $logs/ntlike.log"
    mkdir -p "$root/etc/motd.d"
    echo "NTLike : des étapes de l'installation ont échoué (/var/log/ntlike/install/ntlike.log)." >"$root/etc/motd.d/ntlike"
fi

# Les fichiers écrits ici n'ont pas les étiquettes de SELinux.
if [ -f "$root/etc/selinux/config" ]; then
    # shellcheck disable=SC2016
    inside env NTL_DIR="$place" NTL_TARGET= NTL_MOMENT=install bash -c '. "$NTL_DIR/common.sh"; ntl_labels "$NTL_DIR"' || :
fi

# Jamais d'effacement à travers un montage resté actif : le contenu d'une clé USB disparaîtrait.
if mounted "$root$place"; then umount "$root$place" 2>/dev/null || umount -l "$root$place"; fi
if ! mounted "$root$place"; then rm -rf "${root:?}$place"; fi
exit 0
