# Conditions évaluées sur le poste : une image unique sert à plusieurs modèles.
#
# NTL_DMI : dossier de la table DMI, changé par les essais.

# ntl_match TEXTE MOTIF : comparaison entière, sans tenir compte de la casse ; seuls * et ? sont spéciaux.
ntl_match() {
    local text=${1,,} pattern=${2,,}
    pattern=${pattern//\\/\\\\}
    pattern=${pattern//\[/\\[}
    # shellcheck disable=SC2053
    [[ $text == $pattern ]]
}

ntl_dmi() {
    local value=''
    { IFS= read -r value <"${NTL_DMI:-/sys/class/dmi/id}/$1"; } 2>/dev/null
    value=${value%"${value##*[![:space:]]}"}
    printf '%s' "$value"
}

# Fabricant du poste ; les cartes sans table DMI (ARM) n'en ont pas.
ntl_computer_maker() { ntl_dmi sys_vendor; }

# Modèle, famille, référence et nom commercial, un par ligne.
ntl_computer_models() {
    local name value
    for name in product_name product_family product_sku product_version; do
        value=$(ntl_dmi "$name")
        [ -z "$value" ] || printf '%s\n' "$value"
    done
    if [ -z "${NTL_DMI:-}" ] && [ -r /proc/device-tree/model ]; then tr -d '\0' </proc/device-tree/model; echo; fi
}

# virtualMachine, laptop ou desktop, d'après le fabricant, le modèle et le châssis.
ntl_computer_kind() {
    local text
    while IFS= read -r text; do
        case ${text,,} in
            'virtual machine' | vmware* | virtualbox* | innotek* | qemu* | kvm* | xen* | 'hvm domu' | parallels* | bochs* | 'standard pc'* | 'google compute engine' | 'amazon ec2')
                printf 'virtualMachine'
                return ;;
        esac
    done < <({ ntl_computer_maker; echo; ntl_computer_models; } 2>/dev/null)
    case $(ntl_dmi chassis_type) in
        8 | 9 | 10 | 11 | 12 | 14 | 18 | 21 | 30 | 31 | 32) printf 'laptop' ;;
        *) printf 'desktop' ;;
    esac
}

ntl_computer_architecture() {
    case $(uname -m) in
        x86_64) printf 'amd64' ;;
        aarch64) printf 'arm64' ;;
        i?86) printf 'x86' ;;
        *) uname -m ;;
    esac
}

# Textes comparés aux motifs d'une condition, un par ligne.
ntl_condition_texts() {
    case $1 in
        architecture) ntl_computer_architecture ;;
        edition)
            printf '%s\n' "$NTL_ID" "$NTL_ID $NTL_VERSION" "$NTL_ID-$NTL_VERSION"
            # shellcheck disable=SC1090,SC1091
            if [ -r "${NTL_TARGET:-}/etc/os-release" ]; then
                (. "${NTL_TARGET:-}/etc/os-release"; printf '%s\n' "${VARIANT_ID:-}" "${NAME:-}" "${PRETTY_NAME:-}" "${VERSION_CODENAME:-}")
            fi ;;
        manufacturer) ntl_computer_maker ;;
        model) ntl_computer_models ;;
        kind) ntl_computer_kind ;;
        # À la fin d'une installation, le noyau porte encore le nom de l'installeur.
        name) if [ "$NTL_MOMENT" = install ] && [ -s /etc/hostname ]; then head -n 1 /etc/hostname; else uname -n; fi ;;
    esac
}

# ntl_unmet CLÉ=MOTIF… : première condition non remplie, en une phrase ; rien si l'étape doit être exécutée. Une valeur d'une même clé
# suffit, toutes les clés données comptent.
ntl_unmet() {
    local key label option text found seen
    for key in architecture edition manufacturer model kind name; do
        found='' seen=''
        for option in "$@"; do
            if [ "${option%%=*}" = "$key" ]; then found=no; fi
        done
        [ -n "$found" ] || continue
        while IFS= read -r text; do
            [ -n "$text" ] || continue
            seen=${seen:-$text}
            for option in "$@"; do
                if [ "${option%%=*}" = "$key" ] && ntl_match "$text" "${option#*=}"; then found=yes; fi
            done
        done < <(ntl_condition_texts "$key"; echo)
        if [ "$found" = no ]; then
            case $key in
                architecture) label=architecture ;;
                edition) label=système ;;
                manufacturer) label=fabricant ;;
                model) label=modèle ;;
                kind) label="type d'ordinateur" ;;
                *) label=nom ;;
            esac
            printf '%s %s' "$label" "${seen:-inconnu}"
            return 0
        fi
    done
}
