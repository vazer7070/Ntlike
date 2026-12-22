# Fonctions des étapes Linux de NTLike, exécutées dans le système qu'elles modifient.
#
# NTL_DIR     : dossier des étapes ; $NTL_DIR/inputs contient les fichiers de l'ordinateur.
# NTL_MOMENT  : image (construction), install (fin d'une installation), firstboot (premier démarrage) ou snapin (poste existant).
# NTL_OUT     : pendant la construction, résultats pour la suite ; $NTL_OUT/media/CHEMIN rejoint l'ISO au même chemin.
# NTL_TARGET  : vide ; racine de l'image pour les étapes de la machine qui construit.
# NTL_FAMILY  : debian, redhat, suse ou arch, d'après les outils présents ; vide si aucun n'est connu.
# NTL_ID, NTL_VERSION, NTL_CODENAME : ID, VERSION_ID et VERSION_CODENAME d'os-release.

# shellcheck disable=SC2034
ntl_system() {
    local root=${NTL_TARGET:=}
    NTL_FAMILY=''
    if [ -x "$root/usr/bin/dpkg" ] && [ -e "$root/var/lib/dpkg/status" ]; then NTL_FAMILY=debian
    elif [ -x "$root/usr/bin/zypper" ]; then NTL_FAMILY=suse
    elif [ -x "$root/usr/bin/pacman" ]; then NTL_FAMILY=arch
    elif [ -x "$root/usr/bin/rpm" ]; then NTL_FAMILY=redhat
    fi
    # shellcheck disable=SC1091
    { read -r NTL_ID && read -r NTL_VERSION && read -r NTL_CODENAME; } < <(
        if [ -r "$root/etc/os-release" ]; then . "$root/etc/os-release"; fi
        printf '%s\n%s\n%s\n' "${ID:-linux}" "${VERSION_ID:-}" "${VERSION_CODENAME:-}")
}
ntl_system

ntl_progress() { printf '##ntlike progression %s\n' "$1"; }
ntl_warn() { printf '##ntlike avertissement %s\n' "$*"; }
ntl_fail() { printf '%s\n' "$*" >&2; exit 1; }

# Secrets de l'étape, une ligne « NOM=base64 » sur l'entrée standard : jamais dans un fichier ni sur une ligne de commande.
ntl_secrets() {
    local line
    while IFS= read -r line || [ -n "$line" ]; do
        case $line in
            [A-Z]*=*) printf -v "${line%%=*}" '%s' "$(printf '%s' "${line#*=}" | base64 -d)" ;;
        esac
    done
}

