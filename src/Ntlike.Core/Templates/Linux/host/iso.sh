# Images ISO : lues et refaites par xorriso, jamais montées ni extraites. Partout, IMAGE peut aussi être le dossier où l'image a été extraite.

# ntl_iso_table IMAGE : « GENRE<TAB>DÉCALAGE<TAB>TAILLE<TAB>CHEMIN » de chaque fichier (f), dossier (d) et lien (l).
ntl_iso_table() {
    if [ -d "$1" ]; then
        find "$1" -mindepth 1 -type f -printf 'f\t0\t%s\t/%P\n' -o -mindepth 1 -type d -printf 'd\t0\t0\t/%P\n' -o -mindepth 1 -type l -printf 'l\t0\t0\t/%P\n'
        return
    fi
    { xorriso -indev "$1" -find / -type f -exec report_lba -- 2>/dev/null
        xorriso -indev "$1" -find / -type d 2>/dev/null | sed 's/^/d /'
        xorriso -indev "$1" -find / -type l 2>/dev/null | sed 's/^/l /'; } | python3 -I -c '
import re, shlex, sys
def path(text): return shlex.split(text)[0]
expected = {}
for line in open(0, encoding="utf-8", errors="surrogateescape"):
    if line[:3] in ("d \x27", "l \x27"):
        name = path(line[2:])
        if name != "/": print(line[0], 0, 0, name, sep="\t")
        continue
    # Un fichier de plus de 4 Gio est en plusieurs morceaux, un par ligne, avec la taille du fichier entier.
    m = re.match(r"File data lba: *(\d+) , *(\d+) , *(\d+) , *(\d+) , (.*)", line)
    if not m: continue
    part, start, blocks, size, name = int(m[1]), int(m[2]), int(m[3]), int(m[4]), path(m[5])
    if part == 0: print("f", start * 2048, size, name, sep="\t")
    elif expected.get(name) != start: sys.exit("Fichier en morceaux séparés : " + name)
    expected[name] = start + blocks
'
}

# ntl_iso_files IMAGE : chemins des fichiers de l'image, un par ligne.
ntl_iso_files() { ntl_iso_table "$1" | awk -F '\t' '$1 == "f" { sub(/^[^\t]*\t[^\t]*\t[^\t]*\t/, ""); print }' | LC_ALL=C sort; }

# ntl_iso_extract IMAGE CHEMIN DESTINATION : copie un fichier ou un dossier de l'image ; ne dit rien s'il est absent.
ntl_iso_extract() {
    if [ -d "$1" ]; then
        if [ -e "$1/$2" ]; then cp -a -- "$1/${2#/}" "$3"; fi
        return 0
    fi
    xorriso -abort_on FATAL -return_with FATAL 32 -osirrox on:auto_chmod_on -indev "$1" -extract "$2" "$3" 2>/dev/null || true
}

# ntl_build_iso IMAGE SORTIE [VOLUME] : refait l'image avec ce que les étapes ont laissé dans $NTL_SESSION/media et $NTL_OUT/media, dossiers
# qui reproduisent la racine du support. SORTIE n'existe qu'une fois ntl_deliver_iso passé : jusque-là, SORTIE.partial.
ntl_build_iso() {
    ntl_keep_source "$1" "$2"
    mkdir -p -- "$NTL_SESSION/media"
    if [ -d "$NTL_OUT/media" ]; then cp -alf -- "$NTL_OUT/media/." "$NTL_SESSION/media/"; fi
    ntl_partial "$2.partial"
    ntl_rebuild_iso "$1" "$NTL_SESSION/media" "$2.partial" "${3:-}"
    ntl_partial ''
}

# ntl_keep_source IMAGE SORTIE : s'arrête si SORTIE, ou son nom provisoire, est l'image source : même fichier par un lien ou un autre montage.
ntl_keep_source() {
    if [ "$1" -ef "$2" ] || [ "$1" -ef "$2.partial" ]; then ntl_fail "Le résultat remplacerait l'image source : choisissez un autre nom."; fi
}

# ntl_partial FICHIER : l'efface si l'étape échoue ou s'arrête avant « ntl_partial '' ».
ntl_partial() {
    NTL_PARTIAL=$1
    trap 'if [ -n "$NTL_PARTIAL" ]; then rm -f -- "$NTL_PARTIAL"; fi' EXIT
    trap 'exit 130' TERM INT
}

# ntl_rebuild_iso IMAGE DOSSIER SORTIE [VOLUME] : nouvelle image à partir de l'originale. DOSSIER reproduit la racine du support, avec
# les seuls fichiers ajoutés ou changés ; DOSSIER/.remove (facultatif) : un chemin ou un motif à retirer par ligne, « ! » devant ceux à
# garder. Le démarrage (BIOS, UEFI, Secure Boot, clé USB) est repris à l'identique ; md5sum.txt suit les changements.
ntl_rebuild_iso() {
    local iso=$1 folder=$2 output=$3 volume=${4:-} work=$NTL_SESSION/iso options uuid
    rm -rf --one-file-system -- "$work"
    mkdir -p -- "$work" "$(dirname -- "$output")"
    ntl_iso_table "$iso" >"$work/table"
    ntl_iso_extract "$iso" /md5sum.txt "$work/before"
    ntl_iso_plan "$iso" "$folder" "$work"
    rm -f -- "$output"
    if [ -d "$iso" ]; then
        ntl_iso_boot "$iso" "$folder" "$work" "$volume"
        options=(-as mkisofs -o "$output" -graft-points -path-list "$work/paths")
        mapfile -t -O "${#options[@]}" options <"$work/boot"
    else
        options=(-abort_on FAILURE -return_with SORRY 32 -indev "$iso" -outdev "$output" -joliet on -compliance joliet_long_names)
        if [ -n "$volume" ]; then options+=(-volid "$volume"); fi
        # Les menus d'Arch et certains GRUB cherchent leur support par cet identifiant, qui est une date.
        uuid=$(blkid -p -o value -s UUID -- "$iso" | tr -d -)
        if [[ $uuid =~ ^[0-9]{16}$ ]]; then options+=(-volume_date uuid "$uuid"); fi
        # Des milliers d'ordres ne tiendraient pas sur la ligne de commande.
        options+=(-options_from_file "$work/orders" -boot_image any replay)
        # Une image de démarrage remplacée n'est plus reconnue par « replay » : ses réglages sont écrits en toutes lettres.
        xorriso -indev "$iso" -report_el_torito plain 2>/dev/null | sed -nE 's/^El Torito img path +: +[0-9]+ +//p' >"$work/eltorito"
        if grep -qxF -f "$work/eltorito" -- "$work/added"; then
            xorriso -indev "$iso" -report_system_area cmd 2>/dev/null | grep '^-boot_image ' >>"$work/orders"
            unset "options[-1]" "options[-1]" "options[-1]"
        fi
        # Partition EFI refaite (ntl_efi_menus) : elle prend la place de celle de l'image.
        if [ -f "$NTL_SESSION/efi.img" ]; then options+=(-append_partition 2 0xef "$NTL_SESSION/efi.img"); fi
        options+=(-commit)
    fi
    # « xorriso : UPDATE : … 45.2% done » devient la progression de l'étape.
    xorriso "${options[@]}" 2>&1 |
        tee -- "$work/journal" | sed -unE 's/^xorriso : UPDATE :.* ([0-9]+)(\.[0-9]+)?% done.*/\1/p' | while IFS= read -r percent; do ntl_progress "$percent"; done || {
        grep -E ' : (SORRY|FAILURE|FATAL) : ' "$work/journal" | tail -n 5 >&2 || tail -n 20 -- "$work/journal" >&2
        rm -f -- "$output"
        return 1
    }
}

# ntl_iso_plan IMAGE DOSSIER TRAVAIL : écrit dans TRAVAIL les fichiers retirés (removed) et ajoutés (added), le nouveau md5sum.txt, les
# ordres de xorriso (orders) et, pour une image extraite, la liste complète de ses fichiers (paths).
ntl_iso_plan() {
    python3 -I - "$@" <<'PY'
import hashlib, os, re, shlex, stat, sys
iso, folder, work = sys.argv[1:]
text = dict(encoding='utf-8', errors='surrogateescape')
def lines(path): return open(path, newline='\n', **text).read().split('\n') if os.path.exists(path) else []
def write(name, items): open(os.path.join(work, name), 'w', newline='\n', **text).writelines(i + '\n' for i in items)
kinds = {}
for line in lines(work + '/table'):
    if line: kind, _, _, name = line.split('\t', 3); kinds[name] = kind
added, empty = [], []
for root, folders, files in os.walk(folder):
    here = root[len(folder):]
    for name in list(folders):
        if os.path.islink(os.path.join(root, name)): folders.remove(name); files.append(name)
    if here and not folders and not files and here not in kinds: empty.append(here)
    added += [here + '/' + n for n in files if here or n not in ('.remove', 'md5sum.txt')]
added.sort()
for name in added:
    if kinds.get(name) == 'd': sys.exit(f"« {name} » est un dossier du support : terminez la destination par « / » pour y copier le fichier.")
def pattern(p): return re.compile(''.join('.*' if c == '*' else '.' if c == '?' else re.escape(c) for c in p.rstrip('/')) + '(/.*)?', re.S)
wanted = [p for p in lines(folder + '/.remove') if p]
kept = [pattern('/' + p[1:].lstrip('/')) for p in wanted if p.startswith('!')]
wanted = [pattern('/' + p.lstrip('/')) for p in wanted if not p.startswith('!')]
fresh = set(added)
files = [n for n, k in kinds.items() if k != 'd']
removed = sorted(n for n in files if n not in fresh and any(p.fullmatch(n) for p in wanted) and not any(p.fullmatch(n) for p in kept))
gone = set(removed)
# Un dossier vidé part avec ses fichiers.
full = set()
for name in [n for n in files if n not in gone] + added + empty:
    while (name := name.rsplit('/', 1)[0]): full.add(name)
hollow = set()
for name in removed:
    while (name := name.rsplit('/', 1)[0]):
        if name not in full: hollow.add(name)
hollow |= {n for n, k in kinds.items() if k == 'd' and n not in full and any(p.fullmatch(n) for p in wanted) and not any(p.fullmatch(n) for p in kept)}
write('removed', removed)
write('added', added)

def digest(path):
    h = hashlib.md5()
    with open(path, 'rb') as f:
        while block := f.read(1 << 20): h.update(block)
    return h.hexdigest()
sums = None
if '/md5sum.txt' in kinds and '/md5sum.txt' not in gone:
    before = [l for l in lines(work + '/before') if l]
    name = lambda l: '/' + re.sub(r'^[0-9a-f]+ [ *]', '', l).removeprefix('./').lstrip('/')
    known = {name(l) for l in before}
    # xorriso inscrit dans ces fichiers leur place sur le support : leur somme change à chaque image.
    moved = {'/boot/grub/i386-pc/eltorito.img', '/isolinux/isolinux.bin', '/isolinux/boot.cat', '/boot.catalog'}
    # Un fichier que l'image ne contrôle pas (menus, isolinux) ne l'est pas davantage une fois changé.
    listed = [n for n in added if (n in known or n not in kinds) and n not in moved and os.path.isfile(folder + n) and not os.path.islink(folder + n)]
    after = [l for l in before if name(l) not in gone | fresh | moved] + [f'{digest(folder + n)}  .{n}' for n in listed]
    write('md5sum.txt', sorted(after, key=lambda l: l.split(None, 1)[1]))
    sums = work + '/md5sum.txt'

if os.path.isdir(iso):
    paths = {n: iso + n for n, k in kinds.items() if n not in gone and not (k == 'd' and n in hollow)}
    # L'équipement de démarrage est refait ; les anciens catalogues n'ont plus d'objet.
    for name in list(paths):
        if name in ('/boot.catalog', '/boot.cat', '/isolinux/boot.cat') or name.startswith('/[BOOT]'): del paths[name]
    paths |= {n: folder + n for n in added + empty}
    if sums: paths['/md5sum.txt'] = sums
    escape = lambda p: p.replace('\\', '\\\\').replace('=', '\\=')
    # Un dossier est nommé seul, sans son contenu : « /=vide » n'existe pas, chaque fichier crée le sien.
    write('paths', (f'{escape(n[1:])}={escape(p)}' for n, p in sorted(paths.items()) if kinds.get(n) != 'd' or n in added))
    sys.exit()
orders = [f'-rm_r {shlex.quote(n)} --' for n in sorted(hollow) if n.rsplit('/', 1)[0] not in hollow]
orders += [f'-rm {shlex.quote(n)} --' for n in removed if n.rsplit('/', 1)[0] not in hollow]
def place(source, target, mode):
    q = shlex.quote(target)
    orders.append(f'-map {shlex.quote(source)} {q}')
    orders.append(f'-chown 0 {q} --')
    orders.append(f'-chgrp 0 {q} --')
    if mode: orders.append(f'-chmod {mode} {q} --')
for name in empty: place(folder + name, name, '0555')
for name in added:
    info = os.lstat(folder + name)
    place(folder + name, name, None if stat.S_ISLNK(info.st_mode) else '0555' if info.st_mode & 0o111 else '0444')
if sums: place(sums, '/md5sum.txt', '0444')
write('orders', orders)
PY
}

# ntl_iso_boot DOSSIER AJOUTS TRAVAIL [VOLUME] : options de mkisofs qui refont le démarrage perdu par l'extraction (MBR, El Torito,
# partition EFI), une par ligne dans TRAVAIL/boot.
ntl_iso_boot() {
    local folder=$1 changes=$2 work=$3 volume=${4:-} efi file size
    if [ -z "$volume" ]; then
        # « Ubuntu 26.04 LTS "Resolute Raccoon" - Release amd64 (date) » : « Ubuntu 26.04 LTS amd64 », 32 caractères au plus.
        volume=$(sed -nE '1s/^([^"]*[^" ]) *"[^"]*" *- *[A-Za-z]+ *([a-z0-9]+).*/\1 \2/p' "$folder/.disk/info" 2>/dev/null || true)
        volume=${volume:0:32}
    fi
    {
        printf '%s\n' -r -J -joliet-long -l -iso-level 3 -V "${volume:-ISO}"
        if [ -f "$folder/boot/grub/i386-pc/eltorito.img" ]; then
            efi=$(find "$folder" -mindepth 2 -maxdepth 2 -ipath '*/efi/boot' -type d -print -quit)
            [ -n "$efi" ] || ntl_fail "Dossier EFI/boot absent : l'image ne démarrerait pas en UEFI."
            mkdir -p -- "$work/efi"
            cp -r -- "$efi/." "$work/efi/"
            if [ -d "$changes/${efi#"$folder/"}" ]; then cp -r -- "$changes/${efi#"$folder/"}/." "$work/efi/"; fi
            size=$(du -sb -- "$work/efi" | cut -f1)
            mformat -C -i "$work/efi.img" -v ESP -T $(((size / 512 + 2048) / 32 * 32)) -h 2 -s 32 :: >&2
            mmd -i "$work/efi.img" ::/EFI ::/EFI/boot >&2
            for file in "$work/efi"/*; do mcopy -s -i "$work/efi.img" "$file" ::/EFI/boot/ >&2; done
            printf '%s\n' --grub2-mbr /usr/lib/grub/i386-pc/boot_hybrid.img --protective-msdos-label -partition_cyl_align off -partition_offset 16 --mbr-force-bootable \
                -append_partition 2 28732ac11ff8d211ba4b00a0c93ec93b "$work/efi.img" -appended_part_as_gpt -iso_mbr_part_type a2a0d0ebe5b9334487c068b6b72699c7 \
                -c /boot.catalog -b /boot/grub/i386-pc/eltorito.img -no-emul-boot -boot-load-size 4 -boot-info-table --grub2-boot-info \
                -eltorito-alt-boot -e '--interval:appended_partition_2:all::' -no-emul-boot
        elif [ -f "$folder/isolinux/isolinux.bin" ]; then
            printf '%s\n' -isohybrid-mbr /usr/lib/ISOLINUX/isohdpfx.bin -c /isolinux/boot.cat -b /isolinux/isolinux.bin -no-emul-boot -boot-load-size 4 -boot-info-table
            for file in boot/grub/efi.img boot/grub/efiboot.img EFI/boot/efi.img images/efiboot.img; do
                [ -f "$folder/$file" ] || continue
                printf '%s\n' -eltorito-alt-boot -e "/$file" -no-emul-boot -isohybrid-gpt-basdat -isohybrid-apm-hfsplus
                break
            done
        else ntl_iso_boot_other "$folder" "$changes" "$work" || ntl_fail "Ni GRUB ni isolinux dans ce dossier : l'image ne démarrerait pas."; fi
    } >"$work/boot"
}
