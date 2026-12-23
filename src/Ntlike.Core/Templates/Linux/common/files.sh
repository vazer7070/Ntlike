# Fichiers : copies, textes, remplacements, liens, droits, retraits.
#
# Un motif suit l'arborescence : « * » et « ? » valent pour un nom, « ** » pour tous les niveaux.

# ntl_write CHEMIN DROITS CONTENU
ntl_write() {
    local path=$NTL_TARGET$1
    mkdir -p -- "$(dirname -- "$path")"
    printf '%s' "$3" >"$path"
    chmod -- "$2" "$path"
}

# ntl_copy ENTRÉE CHEMIN : fichier ou dossier de l'ordinateur, visible sous $NTL_DIR/inputs.
ntl_copy() {
    local from=$NTL_DIR/inputs/$1 path=$NTL_TARGET$2
    mkdir -p -- "$(dirname -- "$path")"
    if [ -d "$from" ]; then
        mkdir -p -- "$path"
        cp -R --preserve=mode,timestamps,links -- "$from/." "$path/"
    else
        # Sinon, « cp » le poserait dans le dossier, sous le nom de l'entrée.
        [ ! -d "$path" ] || ntl_fail "Un dossier porte ce nom : $2"
        cp --preserve=mode,timestamps -- "$from" "$path"
    fi
}

# Dossiers en mémoire du système : ce qui y est écrit disparaît, rien n'y est retiré.
ntl_files_volatile() { case $1 in /proc | /proc/* | /sys | /sys/* | /dev | /dev/* | /run | /run/*) return 0 ;; *) return 1 ;; esac }

# ntl_files_expand MOTIF : éléments désignés, dans NTL_FOUND.
ntl_files_expand() {
    local pattern=${1%/} part base item shell next IFS
    NTL_FOUND=()
    case $pattern in
        *[*?]*) ;;
        *)
            if [ -e "$pattern" ] || [ -L "$pattern" ]; then NTL_FOUND=("$pattern"); fi
            return 0
            ;;
    esac
    # « /a/** » : tout ce que contient /a.
    case $pattern in */'**') pattern=$pattern/'*' ;; esac
    shell=$(shopt -p dotglob nullglob globstar || true)
    shopt -s dotglob nullglob globstar
    NTL_FOUND=('')
    while IFS= read -r -d / part; do
        next=()
        case $part in
            '') continue ;;
            '**')
                for base in "${NTL_FOUND[@]}"; do
                    next+=("$base")
                    for item in "$base"/*; do
                        if [ -d "$item" ] && [ ! -L "$item" ] && ! ntl_files_volatile "$item"; then
                            next+=("$item")
                            ntl_files_folders "$item"
                        fi
                    done
                done
                ;;
            *[*?]*)
                part=${part//\\/\\\\}
                part=${part//\[/\\[}
                IFS=''
                # shellcheck disable=SC2206
                for base in "${NTL_FOUND[@]}"; do next+=("$base"/$part); done
                unset IFS
                ;;
            *) for base in "${NTL_FOUND[@]}"; do if [ -e "$base/$part" ] || [ -L "$base/$part" ]; then next+=("$base/$part"); fi; done ;;
        esac
        NTL_FOUND=()
        for item in "${next[@]}"; do if ! ntl_files_volatile "$item"; then NTL_FOUND+=("$item"); fi; done
    done <<<"${pattern#/}/"
    eval "$shell"
}

# Sous-dossiers à tous les niveaux, ajoutés à « next » de l'appelant.
ntl_files_folders() {
    local item
    for item in "$1"/**/; do
        item=${item%/}
        if [ "$item" != "$1" ] && [ ! -L "$item" ]; then next+=("$item"); fi
    done
}

# ntl_files_real CHEMIN : le même dans NTL_REAL, liens de ses dossiers suivis ; le dernier nom ne l'est pas.
ntl_files_real() {
    local parent=${1%/*}
    if [ "$parent" != "${NTL_REAL_FROM-?}" ]; then
        cd -P -- "$parent/" 2>/dev/null || return 1
        NTL_REAL_FROM=$parent NTL_REAL_TO=${PWD%/}
        cd /
    fi
    NTL_REAL=$NTL_REAL_TO/${1##*/}
}

# ntl_files_mounts file|any CHEMIN : montages de la construction à cet endroit ou dessous (noms de domaine, dépôt du support, listes
# d'apt), du plus profond au moins profond, dans NTL_MOUNTS.
ntl_files_mounts() {
    local mounted all=()
    NTL_MOUNTS=()
    [ "$NTL_MOMENT" = image ] || return 0
    while read -r _ _ _ _ mounted _; do
        printf -v mounted '%b' "$mounted"
        if ! ntl_files_volatile "$mounted" && [ "$mounted" != /tmp ] && [ "$mounted" != / ]; then
            case $mounted in "${2%/}" | "${2%/}"/*) all+=("$mounted") ;; esac
        fi
    done </proc/self/mountinfo
    [ ${#all[@]} -gt 0 ] || return 0
    while IFS= read -r mounted; do
        if [ "$1" = any ] || [ ! -d "$mounted" ]; then NTL_MOUNTS+=("$mounted"); fi
    done < <(printf '%s\n' "${all[@]}" | sort -r)
}

# ntl_files_uncover CHEMIN : découvre les fichiers de l'image que la construction recouvre, pour changer les bons ; ntl_files_cover les
# recouvre de nouveau, et la suite de la construction garde ses noms de domaine.
ntl_files_uncover() {
    local mounted
    ntl_files_mounts file "$1"
    for mounted in "${NTL_MOUNTS[@]}"; do
        ntl_files_save "$mounted"
        umount -- "$mounted"
    done
    if [ -L "$1" ] && ntl_files_volatile "$(readlink -m -- "$1")"; then
        # Lien vers la mémoire (resolv.conf) ou vers /dev/null (unité masquée) : il devient un fichier.
        if [ "$NTL_MOMENT" = image ] && [ -f "$1" ]; then ntl_files_save "$1"; fi
        unlink "$1"
    fi
}

ntl_files_save() {
    local copy
    copy=$(mktemp /run/ntlike-file.XXXXXX)
    cat -- "$1" >"$copy"
    chmod 0644 "$copy"
    NTL_COVERED+=("$1" "$copy")
}

ntl_files_cover() {
    local index
    for ((index = 0; index < ${#NTL_COVERED[@]}; index += 2)); do
        if [ -f "${NTL_COVERED[index]}" ]; then mount --bind -- "${NTL_COVERED[index + 1]}" "${NTL_COVERED[index]}" || true; fi
    done
    NTL_COVERED=()
}
NTL_COVERED=()

# ntl_files_batch COMMANDE… -- ÉLÉMENT… : la commande, par paquets de 500 éléments.
ntl_files_batch() {
    local command=() code=0
    while [ "$1" != -- ]; do
        command+=("$1")
        shift
    done
    shift
    while [ $# -gt 0 ]; do
        "${command[@]}" -- "${@:1:500}" || code=1
        shift $(($# > 500 ? 500 : $#))
    done
    return "$code"
}

# ntl_files_own PROPRIÉTAIRE ÉLÉMENT… : à faire avant les droits, que chown réduit.
ntl_files_own() {
    local owner=$1
    shift
    ntl_files_batch chown "$owner" -- "$@" || ntl_warn "Propriétaire non changé en $owner : $1"
}

# Le même, pour des liens : eux, et non leur cible.
ntl_files_own_links() {
    local owner=$1
    shift
    ntl_files_batch chown -h "$owner" -- "$@" || ntl_warn "Propriétaire non changé en $owner : $1"
}

# ntl_files_parents CHEMIN PROPRIÉTAIRE : dossier du chemin ; ceux qui manquent reçoivent le propriétaire.
ntl_files_parents() {
    local parent=${1%/*} missing=()
    while [ -n "$parent" ] && [ ! -d "$parent" ]; do
        missing+=("$parent")
        parent=${parent%/*}
    done
    [ ${#missing[@]} -gt 0 ] || return 0
    mkdir -p -- "${missing[0]}"
    ntl_files_own "$2" "${missing[@]}"
}

# Droits d'un fichier copié, dans NTL_MODE : 0755 pour un programme, d'après ses premiers octets.
ntl_files_mode() {
    local LC_ALL=C first=''
    { IFS= read -r -n 4 -d '' first <"$1"; } 2>/dev/null || true
    case $first in '#!'* | $'\177ELF') NTL_MODE=0755 ;; *) NTL_MODE=0644 ;; esac
}

# ntl_file_copy ENTRÉE CHEMIN DROITS|'' PROPRIÉTAIRE [NOM] : fichier ou dossier de l'ordinateur. Un dossier rejoint celui qui existe ; ce qui
# y est déjà et n'est pas copié ne change pas. Un fichier va, sous son NOM, dans le dossier qui porte ce chemin.
ntl_file_copy() {
    local from=$NTL_DIR/inputs/$1 path=${2%/} mode=$3 owner=$4
    if [ -d "$from" ]; then
        ntl_files_copy_folder "$from" "$path" "$mode" "$owner"
        return
    fi
    if [ -n "${5:-}" ] && [ -d "${path:-/}" ]; then path=$path/$5; fi
    [ ! -d "$path" ] || ntl_fail "Un dossier porte ce nom : $path"
    ntl_files_parents "$path" "$owner"
    ntl_files_uncover "$path"
    cp -f --preserve=timestamps -- "$from" "$path"
    ntl_files_mode "$path"
    ntl_files_own "$owner" "$path"
    chmod -- "${mode:-$NTL_MODE}" "$path"
    ntl_files_cover
}

ntl_files_copy_folder() {
    local from=$1 path=${2:-/.} mode=$3 owner=$4 name shell folders=() links=() files=() plain=() programs=()
    ntl_files_parents "$path/." "$owner"
    ntl_files_mounts file "$2"
    for name in "${NTL_MOUNTS[@]}"; do if [ -f "$from${name#"$2"}" ]; then ntl_files_uncover "$name"; fi; done
    shell=$(shopt -p dotglob nullglob globstar || true)
    shopt -s dotglob nullglob globstar
    cd -- "$from" || return
    for name in **; do
        if [ -L "$name" ]; then
            if [ -d "$path/$name" ] && [ ! -L "$path/$name" ]; then
                ntl_warn "Un dossier porte le nom du lien : $path/$name"
            else
                links+=("$name")
            fi
        elif [ -d "$name" ]; then
            if [ ! -d "$path/$name" ]; then
                if [ -e "$path/$name" ] || [ -L "$path/$name" ]; then unlink "$path/$name"; fi
                folders+=("$path/$name")
            fi
        elif [ ! -f "$name" ]; then
            ntl_warn "Ni fichier, ni dossier, ni lien : $name"
        elif [ -d "$path/$name" ]; then
            ntl_warn "Un dossier porte ce nom : $path/$name"
        else
            if [ -L "$path/$name" ]; then ntl_files_uncover "$path/$name"; fi
            files+=("$name")
            ntl_files_mode "$name"
            if [ "$NTL_MODE" = 0755 ]; then programs+=("$path/$name"); else plain+=("$path/$name"); fi
        fi
    done
    eval "$shell"
    ntl_files_batch mkdir -p -- "${folders[@]}"
    ntl_files_batch cp -f --parents --preserve=timestamps -t "$path/" -- "${files[@]}"
    ntl_files_batch cp -P --remove-destination --parents -t "$path/" -- "${links[@]}"
    cd /
    ntl_files_own "$owner" "${folders[@]}" "${files[@]/#/$path/}"
    ntl_files_own_links "$owner" "${links[@]/#/$path/}"
    ntl_files_batch chmod 0755 -- "${folders[@]}"
    ntl_files_batch chmod "${mode:-0755}" -- "${programs[@]}"
    ntl_files_batch chmod "${mode:-0644}" -- "${plain[@]}"
    ntl_files_cover
}

# ntl_file_write CHEMIN DROITS PROPRIÉTAIRE CONTENU
ntl_file_write() {
    [ ! -d "$1" ] || ntl_fail "Un dossier porte ce nom : $1"
    ntl_files_parents "$1" "$3"
    ntl_files_uncover "$1"
    printf '%s' "$4" >"$1"
    ntl_files_own "$3" "$1"
    chmod -- "$2" "$1"
    ntl_files_cover
}

# ntl_file_append CHEMIN DROITS PROPRIÉTAIRE CONTENU : à la fin du fichier, sauf si ces lignes y sont déjà. Les droits d'un fichier
# existant ne changent pas.
ntl_file_append() {
    local text=$4 known line=$'\n' end=$'\n'
    if [ ! -f "$1" ]; then
        ntl_file_write "$@"
        return
    fi
    ntl_files_uncover "$1"
    if ntl_files_crlf "$1"; then end=$'\r\n' text=${text//"$line"/$'\r\n'}; fi
    known=$line$(tr -d '\0' <"$1")$line
    if [ -n "$text" ] && [[ $known != *"$line${text%"$line"}$line"* ]]; then
        if [ -n "$(tail -c 1 -- "$1" | tr -d '\n\0')" ]; then text=$end$text; fi
        printf '%s' "$text" >>"$1"
    fi
    ntl_files_cover
}

# Vrai si toutes les lignes finissent par CR LF.
ntl_files_crlf() {
    local lines
    lines=$(wc -l <"$1")
    [ "$lines" -gt 0 ] && [ "$(grep -ac $'\r$' -- "$1")" -ge "$lines" ]
}

# ntl_file_edit MOTIF line|whole EXPRESSION REMPLACEMENT : syntaxe de « sed -E », ligne par ligne ou sur le fichier entier. Droits,
# propriétaire et fins de ligne du fichier sont gardés.
ntl_file_edit() {
    local path crlf text before='' after='' flags=''
    # Fichier entier : lu d'un coup, sa dernière ligne finie comme les autres. « sed -z » ne reconnaît pas « ^ » et « $ » à chaque ligne.
    if [ "$2" = whole ]; then before='H;1h;$!d;x;s/$/\n/;' after=';s/\n$//' flags=M; fi
    ntl_files_expand "$1"
    [ ${#NTL_FOUND[@]} -gt 0 ] || ntl_warn "Introuvable : $1"
    text=$(mktemp)
    for path in "${NTL_FOUND[@]}"; do
        [ -f "$path" ] || continue
        ntl_files_uncover "$path"
        crlf=''
        if ntl_files_crlf "$path"; then
            crlf=1
            sed 's/\r$//' -- "$path" >"$text"
        else
            cat -- "$path" >"$text"
        fi
        if [ -z "$(sed -nE "$before/$3/$flags{=;q}" -- "$text")" ]; then
            ntl_warn "Texte introuvable dans $path"
        elif [ -n "$crlf" ]; then
            sed -E "${before}s/$3/$4/g$flags$after" -- "$text" | sed 's/$/\r/' >"$path"
        else
            sed -E "${before}s/$3/$4/g$flags$after" -- "$text" >"$path"
        fi
        ntl_files_cover
    done
    unlink "$text"
}

# ntl_file_link CHEMIN DESTINATION
ntl_file_link() {
    if [ -d "$1" ] && [ ! -L "$1" ] && ! rmdir -- "$1" 2>/dev/null; then
        ntl_warn "Lien non créé, un dossier porte ce nom : $1"
        return
    fi
    ntl_files_parents "$1" root:root
    ntl_files_mounts file "$1"
    if [ ${#NTL_MOUNTS[@]} -gt 0 ]; then umount -- "${NTL_MOUNTS[@]}"; fi
    ln -sfn -- "$2" "$1"
}

# ntl_file_permissions MOTIF DROITS|'' DROITS_DES_DOSSIERS|'' PROPRIÉTAIRE|'' [recursive]
ntl_file_permissions() {
    local mode=$2 folder=$3 owner=$4 path name capabilities='' special=() files=() folders=() links=()
    ntl_files_expand "$1"
    [ ${#NTL_FOUND[@]} -gt 0 ] || ntl_warn "Introuvable : $1"
    for path in "${NTL_FOUND[@]}"; do
        ntl_files_uncover "$path"
        if [ -L "$path" ] && { [ "${5:-}" = recursive ] || [ "$path" != "${1%/}" ]; }; then
            links+=("$path")
        elif [ -d "$path" ]; then
            folders+=("$path")
            if [ "${5:-}" = recursive ]; then ntl_files_contents "$path"; fi
        else
            files+=("$path")
        fi
    done
    if [ -n "$owner" ]; then
        # Un changement de propriétaire efface setuid, setgid et les capacités des programmes.
        for name in "${files[@]}"; do if [ -u "$name" ] || [ -g "$name" ]; then special+=("$(stat -c %a -- "$name")" "$name"); fi; done
        if command -v getcap >/dev/null; then capabilities=$(ntl_files_batch getcap -- "${files[@]}" 2>/dev/null || true); fi
        ntl_files_own_links "$owner" "${links[@]}"
        ntl_files_own "$owner" "${files[@]}" "${folders[@]}"
        if [ -z "$mode" ]; then
            for ((path = 0; path < ${#special[@]}; path += 2)); do chmod -- "${special[path]}" "${special[path + 1]}"; done
        fi
        while IFS= read -r name; do
            if [ -n "$name" ]; then setcap -- "${name##* }" "${name% *}" || true; fi
        done <<<"$capabilities"
    fi
    if [ -n "$mode" ]; then ntl_files_batch chmod "$mode" -- "${files[@]}"; fi
    if [ -n "$folder" ]; then ntl_files_batch chmod "$folder" -- "${folders[@]}"; fi
    ntl_files_cover
}

# Contenu d'un dossier, ajouté à « files », « folders » et « links » de l'appelant ; les montages ne sont pas parcourus.
ntl_files_contents() {
    local item mounted shell
    ntl_files_mounts any "$1"
    shell=$(shopt -p dotglob nullglob globstar || true)
    shopt -s dotglob nullglob globstar
    for item in "$1"/**; do
        if [ "$item" = "$1/" ] || ntl_files_volatile "$item"; then continue; fi
        for mounted in "${NTL_MOUNTS[@]}"; do case $item in "$mounted" | "$mounted"/*) continue 2 ;; esac; done
        if [ -L "$item" ]; then links+=("$item"); elif [ -d "$item" ]; then folders+=("$item"); else files+=("$item"); fi
    done
    eval "$shell"
}

# ntl_files_remove LIGNE… : chemins et motifs retirés, « ! » devant ce qui est gardé ; la dernière ligne qui désigne un élément l'emporte.
# Un dossier retiré garde ce qui est gardé dedans, et perd le reste.
ntl_files_remove() {
    local line index=0 action path parent list=()
    local -A state=() order=() below=()
    for line in "$@"; do
        index=$((index + 1)) action=remove
        case $line in '!'*) action=keep line=${line#!} ;; esac
        ntl_files_expand "$line"
        if [ ${#NTL_FOUND[@]} -eq 0 ] && [ "$action" = remove ]; then ntl_warn "Introuvable : $line"; fi
        for path in "${NTL_FOUND[@]}"; do
            ntl_files_real "$path" || continue
            path=$NTL_REAL
            [ "$path" != / ] || continue
            if ntl_files_volatile "$path"; then
                [ "$action" = keep ] || ntl_warn "Dossier en mémoire, ignoré : $path"
                continue
            fi
            state[$path]=$action order[$path]=$index
        done
    done
    # Une ligne plus tardive sur un dossier l'emporte sur les précédentes pour tout ce qu'il contient.
    for path in "${!order[@]}"; do
        parent=${path%/*}
        while [ -n "$parent" ]; do
            if [ "${order[$parent]:-0}" -gt "${order[$path]}" ]; then
                state[$path]=''
                break
            fi
            parent=${parent%/*}
        done
    done
    for path in "${!state[@]}"; do
        [ "${state[$path]}" = keep ] || continue
        parent=${path%/*}
        while [ -n "$parent" ] && [ -z "${below[$parent]:-}" ]; do
            below[$parent]=1
            parent=${parent%/*}
        done
    done
    for path in "${!state[@]}"; do
        [ "${state[$path]}" = remove ] || continue
        if [ -n "${below[$path]:-}" ]; then ntl_files_prune "$path"; else list+=("$path"); fi
    done
    for path in "${list[@]}"; do
        ntl_files_mounts any "$path"
        for line in "${NTL_MOUNTS[@]}"; do umount -- "$line" || true; done
    done
    ntl_files_batch rm -rf --one-file-system -- "${list[@]}" || true
    for path in "${list[@]}"; do if [ -e "$path" ] || [ -L "$path" ]; then ntl_warn "Non retiré : $path"; fi; done
}

# ntl_files_replace CHEMIN LIGNE… : vide un chemin que l'étape va remplir ; les lignes « ! » gardent ce qu'elles désignent.
ntl_files_replace() {
    if [ -e "$1" ] || [ -L "$1" ]; then ntl_files_remove "$@"; fi
}

# Contenu d'un dossier retiré dont une partie est gardée, ajouté à « list » de l'appelant.
ntl_files_prune() {
    local item shell items
    shell=$(shopt -p dotglob nullglob || true)
    shopt -s dotglob nullglob
    items=("$1"/*)
    eval "$shell"
    for item in "${items[@]}"; do
        if [ -n "${state[$item]:-}" ] || ntl_files_volatile "$item"; then continue; fi
        if [ -n "${below[$item]:-}" ]; then ntl_files_prune "$item"; else list+=("$item"); fi
    done
}
