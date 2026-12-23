#!/bin/sh
# @@HEADER@@
# Sur le serveur FOG : sudo sh install.sh ; --remove retire les scripts et les pilotes.
set -eu

here=$(cd "$(dirname "$0")" && pwd)
root=${NTLIKE_ROOT:-}
data=@@DIRECTORY@@
target="$root$data"
include='. ${postdownpath}@@SCRIPT@@'

if [ -z "$root" ] && [ "$(id -u)" -ne 0 ]; then
    echo "Droits root requis : sudo sh $0" >&2
    exit 1
fi

# Dossier rendu inscriptible au compte SSH qui depose les pilotes.
if [ "${1:-}" = --prepare ]; then
    mkdir -p "$target"
    chown "$2" "$target"
    chmod 0755 "$target"
    exit 0
fi

program=$(sed -n "s/^fogprogramdir=[\"']\{0,1\}\([^\"']*\).*/\1/p" "$root/opt/fog/.fogsettings" 2>/dev/null | tail -n 1)
store="$root${program:-/opt/fog}/fos-scripts"

# FOG 1.8.1 et suivants servent les scripts de ce dossier, un par groupe de stockage ; les versions precedentes, ceux du partage.
folders=
for folder in "$store"/[0-9]*/postdownload; do
    [ -d "$folder" ] && folders="$folders $folder"
done
mode=0640
if [ -z "$folders" ] && [ -d "$root/images/postdownloadscripts" ]; then
    folders="$root/images/postdownloadscripts"
    mode=0755
fi
if [ -z "$folders" ]; then
    echo "Dossier des scripts de FOG introuvable." >&2
    exit 1
fi

for folder in $folders; do
    entry="$folder/fog.postdownload"
    script="$folder/@@SCRIPT@@"
    if [ -L "$entry" ] || [ -L "$script" ]; then
        echo "Lien refuse : $folder" >&2
        exit 1
    fi
    if [ "${1:-}" = --remove ]; then
        rm -f "$script"
        if [ -f "$entry" ]; then
            grep -vxF "$include" "$entry" > "$entry.ntlike" || true
            cat "$entry.ntlike" > "$entry"
            rm -f "$entry.ntlike"
        fi
        continue
    fi
    cp "$here/@@SCRIPT@@" "$script"
    [ -f "$entry" ] || printf '#!/bin/bash\n' > "$entry"
    grep -qxF "$include" "$entry" || printf '\n%s\n' "$include" >> "$entry"
    chmod "$mode" "$script" "$entry"
    chown --reference="$folder" "$script" "$entry"
    echo "Script : $script"
done

if [ -z "$data" ]; then exit 0; fi
if [ "${1:-}" = --remove ]; then
    for name in @@FOLDERS@@; do
        rm -rf "${target:?}/$name"
    done
    rmdir "$target" 2>/dev/null || true
    exit 0
fi

mkdir -p "$target"
if [ -d "$here/models" ]; then
    for folder in "$here"/models/*/; do
        [ -d "$folder" ] || continue
        name=$(basename "$folder")
        rm -rf "${target:?}/$name"
        cp -R "$folder" "$target/$name"
    done
fi
chmod -R u+rwX,a+rX "$target"
echo "Pilotes : $target"
