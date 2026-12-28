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

ntl_progress() { printf '##ntlike progress %s\n' "$1"; }
ntl_warn() { printf '##ntlike warning %s\n' "$*"; }
# ntl_report SECTION ÉTAT NOM : ligne du rapport de construction (ReportEntry).
ntl_report() {
    local name=${3//\\/\\\\}
    printf '##ntlike report {"section":"%s","status":"%s","name":"%s"}\n' "$1" "$2" "${name//\"/\\\"}"
}
ntl_fail() { printf '%s\n' "$*" >&2; exit 1; }

# ntl_vendor FICHIER : à appeler avant de changer un fichier d'/etc. openSUSE garde les siens dans /usr/etc, et celui d'/etc les remplace en
# entier : il commence donc par leur copie.
ntl_vendor() {
    if [[ $1 == /etc/* ]] && [ ! -e "$NTL_TARGET$1" ] && [ -f "$NTL_TARGET/usr$1" ]; then
        mkdir -p -- "$(dirname -- "$NTL_TARGET$1")"
        cp -L --preserve=mode -- "$NTL_TARGET/usr$1" "$NTL_TARGET$1"
    fi
}

# Secrets de l'étape, une ligne « NOM=base64 » sur l'entrée standard : jamais dans un fichier ni sur une ligne de commande.
ntl_secrets() {
    local line
    while IFS= read -r line || [ -n "$line" ]; do
        case $line in
            [A-Z]*=*) printf -v "${line%%=*}" '%s' "$(printf '%s' "${line#*=}" | base64 -d)" ;;
        esac
    done
}

# ntl_write_secrets CHEMIN DROITS NOM=VARIABLE… : fichier que lira ntl_secrets, avec le contenu de ces variables.
ntl_write_secrets() {
    local path=$1 mode=$2 pair name text=''
    shift 2
    for pair in "$@"; do
        name=${pair#*=}
        text+=${pair%%=*}=$(printf '%s' "${!name}" | base64 -w0)$'\n'
    done
    ntl_write "$path" "$mode" "$text"
}

