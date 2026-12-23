# Téléchargements du script exporté ; NTLike les fait lui-même quand il exécute le plan.

# ntl_fetch ADRESSE FICHIER SHA256 : un fichier dont l'empreinte est connue n'est pas repris.
ntl_fetch() {
    mkdir -p -- "$(dirname -- "$2")" || return 1
    if [ -n "$3" ] && [ -f "$2" ] && printf '%s  %s\n' "$3" "$2" | sha256sum -c --status; then return 0; fi
    if command -v curl >/dev/null; then curl -fL --retry 3 -o "$2" -- "$1"; else wget -O "$2" -- "$1"; fi || return 1
    if [ -n "$3" ]; then printf '%s  %s\n' "$3" "$2" | sha256sum -c --quiet; fi
}
