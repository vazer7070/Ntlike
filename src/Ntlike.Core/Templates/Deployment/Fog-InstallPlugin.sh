#!/bin/sh
# @@HEADER@@
# Sur le serveur FOG : sudo sh install.sh ; --remove retire la regle du preset, puis l'extension si aucune regle ne reste.
set -eu
umask 022

here=$(cd "$(dirname "$0")" && pwd)
root=${NTLIKE_ROOT:-}
rule=@@RULE@@

if [ -z "$root" ] && [ "$(id -u)" -ne 0 ]; then
    echo "Droits root requis : sudo sh $0" >&2
    exit 1
fi

program=$(sed -n "s/^fogprogramdir=[\"']\{0,1\}\([^\"']*\).*/\1/p" "$root/opt/fog/.fogsettings" 2>/dev/null | tail -n 1)
base="$root${program:-/opt/fog}"
plugins="$base/plugins"
target="$plugins/ntlike"
if [ ! -d "$base" ]; then
    echo "Dossier de FOG introuvable : $base" >&2
    exit 1
fi
if [ -L "$plugins" ] || [ -L "$target" ]; then
    echo "Lien refuse : $target" >&2
    exit 1
fi

# FOG garde quelques minutes la liste des extensions et de leurs classes.
forget() {
    rm -f "$base"/cache/pluginsrc.*.json "$base"/cache/srcmap.*.json "$base"/cache/filelist.*.json 2>/dev/null || true
}

if [ "${1:-}" = --remove ]; then
    rm -f "$target/config/rules/$rule.php"
    if [ -d "$target" ] && ! ls "$target"/config/rules/*.php >/dev/null 2>&1; then
        rm -rf "${plugins:?}/ntlike"
        echo "Extension retiree : $target"
    else
        echo "Regle retiree : $rule"
    fi
    forget
    exit 0
fi

mkdir -p "$target/config/rules" "$target/src/Hooks"
# Chaque fichier est remplace d'un coup : une inscription en cours n'en lit jamais un incomplet.
put() {
    cp "$here/$1" "$target/$2.ntlike"
    chmod 0644 "$target/$2.ntlike"
    mv -f "$target/$2.ntlike" "$target/$2"
}
put plugin.config.php config/plugin.config.php
put NtlikeRegistration.php src/Hooks/NtlikeRegistration.php
put rule.php "config/rules/$rule.php"
# Une image publiee n'a qu'une regle : celle qu'un ancien identifiant du preset a laissee est retiree.
own=$(sed -n 's/.*\("image":"[^"][^"]*"\).*/\1/p' "$here/rule.php")
if [ -n "$own" ]; then
    for file in "$target"/config/rules/*.php; do
        if [ "$file" != "$target/config/rules/$rule.php" ] && grep -qiF -- "$own" "$file"; then
            rm -f "$file"
            echo "Regle retiree : $(basename "$file" .php)"
        fi
    done
fi
chmod 0755 "$target" "$target/config" "$target/config/rules" "$target/src" "$target/src/Hooks"
[ "$(id -u)" -ne 0 ] || chown -R 0:0 "$target"
forget
echo "Extension : $target"
