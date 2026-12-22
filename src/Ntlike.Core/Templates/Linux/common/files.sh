# Fichiers.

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
        cp --preserve=mode,timestamps -- "$from" "$path"
    fi
}

