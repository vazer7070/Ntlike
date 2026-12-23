# Partition EFI d'un support de Fedora, de Red Hat, d'openSUSE ou d'Arch : une image FAT, fichier de l'ISO ou partition à sa suite, qui porte
# sa propre copie des menus. Un démarrage UEFI ne lit que celle-là.

# ntl_efi_find IMAGE : « file CHEMIN » ou « part DÉBUT TAILLE », en octets, de chaque image EFI.
ntl_efi_find() {
    if [ -d "$1" ]; then
        find "$1" -ipath '*/images/efiboot.img' -printf 'file /%P\n' -o -ipath '*/loader/efiboot.img' -printf 'file /%P\n' -o -ipath "*/$NTL_EFI_X86" -printf 'file /%P\n'
        return
    fi
    xorriso -indev "$1" -report_el_torito plain -report_system_area plain 2>/dev/null | awk '
        /^El Torito boot img/ && $7 == "UEFI" { uefi[$6] = 1 }
        /^El Torito img path/ { path = $0; sub(/^[^:]*: *[0-9]+ +/, "", path); if ($6 in uefi) { print "file " path; found = 1 } }
        /^GPT type GUID/ { gpt[$5] = $6 }
        /^GPT start and size/ { from[$6] = $7; blocks[$6] = $8 }
        /^MBR partition +:/ && $6 == "0xef" { mbr = $7 " " $8 }
        END {
            if (found) exit
            for (n in gpt) if (gpt[n] == "28732ac11ff8d211ba4b00a0c93ec93b") { printf "part %.0f %.0f\n", from[n] * 512, blocks[n] * 512; exit }
            if (mbr != "") { split(mbr, m, " "); printf "part %.0f %.0f\n", m[1] * 512, m[2] * 512 }
        }'
}
NTL_EFI_X86=boot/x86_64/efi

# ntl_efi_menus IMAGE [ANCIENNE NOUVELLE] : reporte dans l'image EFI ce qui a changé dans $NTL_SESSION/media, menus, noyau et initrd compris, et le
# nouveau nom du volume. systemd-boot ne lit que là ses entrées et ce qu'elles démarrent.
ntl_efi_menus() {
    local iso=$1 old=${2:-} new=${3:-} media=$NTL_SESSION/media work kind place size image file number changed from
    work=$(mktemp -d -p "$NTL_SESSION/tmp")
    # Originaux des menus changés, reconnus ensuite à leur contenu.
    mkdir -p -- "$work/before" "$work/after"
    number=0
    while IFS= read -r file; do
        number=$((number + 1))
        ntl_iso_extract "$iso" "/$file" "$work/before/$number"
        cp -- "$media/$file" "$work/after/$number"
    done < <(cd -- "$media" 2>/dev/null && find . -type f \( -iname '*.cfg' -o -iname '*.conf' \) ! -path './ntlike/*' -printf '%P\n')
    while read -r kind place size; do
        image=$work/image
        rm -f -- "$image"
        if [ "$kind" = file ]; then ntl_iso_extract "$iso" "$place" "$image"; else dd if="$iso" of="$image" bs=1M iflag=skip_bytes,count_bytes skip="$place" count="$size" status=none; fi
        [ -s "$image" ] || continue
        chmod u+w -- "$image"
        changed=''
        mdir -/ -b -i "$image" :: 2>/dev/null | sed -n 's/^:://p' >"$work/list"
        while IFS= read -r file; do
            rm -f -- "$work/file" "$work/new"
            case ${file,,} in
                *.cfg | *.conf)
                    mcopy -n -i "$image" "::$file" "$work/file"
                    cp -- "$work/file" "$work/new"
                    for number in "$work/before"/*; do
                        if [ -f "$number" ] && cmp -s -- "$number" "$work/file"; then cp -- "$work/after/${number##*/}" "$work/new"; break; fi
                    done
                    if [ -n "$old" ] && [ "$old" != "$new" ]; then ntl_media_rename "$work/new" "$old" "$new"; fi ;;
                */) continue ;;
                *)
                    # Noyau, initrd et programmes : au même chemin sur le support.
                    from=$(find "$media" -type f -ipath "$media$file" -print -quit)
                    [ -n "$from" ] || continue
                    mcopy -n -i "$image" "::$file" "$work/file"
                    cp -- "$from" "$work/new" ;;
            esac
            if cmp -s -- "$work/file" "$work/new"; then continue; fi
            changed=1
            ntl_efi_put "$image" "$work/new" "$file"
        done <"$work/list"
        if grep -qi '^/loader/entries/' "$work/list" && [ -d "$media/loader/entries" ]; then
            for file in "$media/loader/entries"/*.conf; do
                if [ ! -f "$file" ] || grep -qixF -- "${file#"$media"}" "$work/list"; then continue; fi
                changed=1
                ntl_efi_put "$image" "$file" "${file#"$media"}"
            done
            while IFS= read -r file; do
                if [ ! -f "$media$file" ] || grep -qixF -- "$file" "$work/list"; then continue; fi
                changed=1
                ntl_efi_put "$image" "$media$file" "$file"
            done < <(cat -- "$media/loader/entries"/*.conf | awk '$1 == "linux" || $1 == "initrd" { print $2 }' | sort -u)
        fi
        if [ -z "$changed" ]; then continue; fi
        # ntl_rebuild_iso remet la partition à sa place.
        if [ "$kind" = file ]; then install -D -m 0644 -- "$image" "$media$place"; else install -m 0644 -- "$image" "$NTL_SESSION/efi.img"; fi
    done < <(ntl_efi_find "$iso")
    rm -rf -- "${work:?}"
}

# ntl_iso_boot_other DOSSIER AJOUTS TRAVAIL : options de mkisofs qui refont le démarrage d'une image extraite de Fedora, de Red Hat,
# d'openSUSE ou d'Arch ; échoue sans rien écrire s'il n'est pas de ceux-là.
ntl_iso_boot_other() {
    local folder=$1 changes=$2 work=$3 file bios='' efi='' date
    for file in images/eltorito.img boot/eltorito.img boot/grub2/i386-pc/eltorito.img boot/x86_64/loader/eltorito.img \
        boot/syslinux/isolinux.bin syslinux/isolinux.bin boot/x86_64/loader/isolinux.bin; do
        if [ -f "$folder/$file" ]; then bios=$file; break; fi
    done
    for file in images/efiboot.img "$NTL_EFI_X86" boot/x86_64/loader/efiboot.img; do
        if [ -f "$folder/$file" ]; then efi=$folder/$file; fi
        if [ -f "$changes/$file" ]; then efi=$changes/$file; fi
        if [ -n "$efi" ]; then break; fi
    done
    if [ -z "$efi" ]; then efi=$work/efi.img; ntl_efi_make "$folder" "$changes" "$efi"; fi
    if [ -z "$bios" ] && [ ! -f "$efi" ]; then return 1; fi
    # Arch cherche son support par cette date.
    date=$(cd -- "$folder" && for file in boot/*.uuid; do if [ -f "$file" ]; then file=${file##*/}; printf '%s' "${file%.uuid}" | tr -cd 0-9; break; fi; done)
    if [ ${#date} = 16 ]; then printf '%s\n' "--modification-date=$date"; fi
    case $bios in
        *eltorito.img) printf '%s\n' --grub2-mbr /usr/lib/grub/i386-pc/boot_hybrid.img ;;
        *isolinux.bin) printf '%s\n' -isohybrid-mbr /usr/lib/ISOLINUX/isohdpfx.bin --mbr-force-bootable ;;
    esac
    printf '%s\n' -partition_offset 16
    if [ -f "$efi" ]; then printf '%s\n' -append_partition 2 C12A7328-F81F-11D2-BA4B-00A0C93EC93B "$efi" -appended_part_as_gpt; fi
    printf '%s\n' -c /boot.cat --boot-catalog-hide
    if [ -n "$bios" ]; then
        printf '%s\n' -b "/$bios" -no-emul-boot -boot-load-size 4 -boot-info-table
        case $bios in *eltorito.img) echo --grub2-boot-info ;; esac
    fi
    if [ -f "$efi" ]; then printf '%s\n' -eltorito-alt-boot -e '--interval:appended_partition_2:all::' -no-emul-boot; fi
}

# ntl_efi_make DOSSIER AJOUTS IMAGE : partition EFI d'une image extraite, qui n'en garde que le contenu ; rien sans dossier EFI.
ntl_efi_make() {
    local folder=$1 changes=$2 image=$3 root file from blocks
    [ -n "$(find "$folder" -maxdepth 2 -ipath '*/efi/boot' -print -quit)" ] || return 0
    root=$(mktemp -d -p "$NTL_SESSION/tmp")
    for from in "$folder" "$changes"; do
        while IFS= read -r file; do cp -r -- "$file" "$root/"; done < <(find "$from" -mindepth 1 -maxdepth 1 \( -iname efi -o -iname loader -o -iname 'shell*.efi' \))
    done
    # systemd-boot ne lit que cette partition : elle porte ce que démarrent ses entrées.
    if [ -d "$root/loader/entries" ]; then
        while IFS= read -r file; do
            for from in "$folder" "$changes"; do if [ -f "$from$file" ]; then install -D -m 0644 -- "$from$file" "$root$file"; fi; done
        done < <(cat -- "$root/loader/entries"/*.conf | awk '$1 == "linux" || $1 == "initrd" || $1 == "efi" { print $2 }' | sort -u)
    fi
    blocks=$(($(du -s -B1024 --apparent-size -- "$root" | cut -f1) * 11 / 10 + 1024))
    mkfs.vfat -C -n EFI "$image" "$blocks" >/dev/null
    find "$root" -mindepth 1 -maxdepth 1 -exec mcopy -s -m -i "$image" {} :: \;
    rm -rf -- "${root:?}"
}

# ntl_efi_put IMAGE FICHIER CHEMIN : copie dans l'image FAT, agrandie si elle est pleine.
ntl_efi_put() {
    local folder label blocks
    while IFS= read -r folder; do mmd -D s -i "$1" "$folder" >/dev/null 2>&1 || true; done < <(ntl_efi_parents "$3")
    if mcopy -o -i "$1" "$2" "::$3" 2>/dev/null; then return 0; fi
    folder=$(mktemp -d -p "$NTL_SESSION/tmp")
    mcopy -s -n -m -i "$1" '::*' "$folder/" || true
    mkdir -p -- "$(dirname -- "$folder$3")"
    cp -- "$2" "$folder$3"
    label=$(mlabel -s -i "$1" :: 2>/dev/null | sed -nE 's/^ *Volume label is ([^ ]+).*/\1/p')
    blocks=$(($(du -s -B1024 --apparent-size -- "$folder" | cut -f1) * 11 / 10 + 1024))
    rm -f -- "$1"
    mkfs.vfat -C -n "${label:-EFI}" "$1" "$blocks" >/dev/null
    find "$folder" -mindepth 1 -maxdepth 1 -exec mcopy -s -m -i "$1" {} :: \;
    rm -rf -- "${folder:?}"
}

# Dossiers parents d'un chemin, du plus haut au plus bas.
ntl_efi_parents() {
    local folder='' part
    while IFS= read -r part; do folder+=/$part; printf '::%s\n' "$folder"; done < <(dirname -- "$1" | tr '/' '\n' | grep .)
}

# ntl_media_label IMAGE ANCIENNE NOUVELLE : nouveau nom du volume dans tous les menus du support, que les entrées cherchent par ce nom.
ntl_media_label() {
    local iso=$1 path work=$NTL_SESSION/tmp/menu media=$NTL_SESSION/media
    if [ "$2" = "$3" ] || [ -z "$2" ]; then return 0; fi
    while IFS= read -r path; do
        if [ -f "$media$path" ]; then ntl_media_rename "$media$path" "$2" "$3"; continue; fi
        ntl_iso_extract "$iso" "$path" "$work"
        cp -- "$work" "$work.new"
        ntl_media_rename "$work.new" "$2" "$3"
        if ! cmp -s -- "$work" "$work.new"; then install -D -m 0644 -- "$work.new" "$media$path"; fi
        rm -f -- "$work" "$work.new"
    done < <(ntl_iso_files "$iso" | grep -iE '^/(boot|efi|isolinux|syslinux|loader)/.*\.(cfg|conf)$' || true)
}

# ntl_media_rename FICHIER ANCIENNE NOUVELLE : change le nom du volume dans un menu, tel quel ou écrit pour udev (« \x20 »).
ntl_media_rename() {
    python3 -I - "$@" <<'PY'
import re, sys
path, old, new = sys.argv[1:]
def udev(label): return ''.join(c if c.isalnum() and c.isascii() or c in '#+-.:=@_/' else ''.join('\\x%02x' % b for b in c.encode()) for c in label)
data = open(path, encoding='utf-8', errors='surrogateescape', newline='').read()
isGrub = re.search(r'(?m)^\s*(menuentry|search|linux)\s', data) and not re.search(r'(?mi)^\s*(label|title)\s', data)
kept = r'(?![\w-]|\\x)'
lines = []
for line in data.split('\n'):
    changed = re.sub(r'(LABEL=|archisolabel=|label://)(?:' + re.escape(udev(old)) + '|' + re.escape(old) + ')' + kept, lambda m: m[1] + udev(new), line)
    if isGrub:
        # Hors guillemets, GRUB retire les barres obliques inverses et coupe aux espaces.
        if changed != line and '\\' in udev(new): changed = re.sub(r'''(?<!\S)[^\s'"]*LABEL=[^\s'"]*(?!\S)''', lambda m: "'" + m[0] + "'", changed, flags=re.I)
        if re.match(r'\s*(search|set)\s', changed):
            changed = re.sub(r'''(['"]?)(?<![\w-])''' + re.escape(old) + r'\1' + kept, lambda m: (m[1] or "'") + new + (m[1] or "'") if m[1] or ' ' in new else new, changed)
    lines.append(changed)
open(path, 'w', encoding='utf-8', errors='surrogateescape', newline='').write('\n'.join(lines))
PY
}
