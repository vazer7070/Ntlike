# Fonctions des étapes Linux de NTLike.
# NTL_DIR : dossier des étapes et de leurs entrées. NTL_TARGET : racine du système à modifier, vide dans l'image même.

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

