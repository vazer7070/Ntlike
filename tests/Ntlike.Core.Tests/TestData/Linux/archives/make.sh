#!/bin/bash
# Archives creuses de tests/Ntlike.Core.Tests/TestData/Linux/archives (GNU tar 1.35, bsdtar 3.7) : make.sh DOSSIER
set -euo pipefail
out=$1 root=$(mktemp -d)
mkdir -p "$root"/{usr/bin,usr/lib,var/lib}
printf 'ID=debian\nNAME="Debian GNU/Linux"\nVERSION_ID="13"\n' >"$root/usr/lib/os-release"
python3 - "$root" <<'P'
import os, sys
root = sys.argv[1]
def sparse(name, size, pieces):
    os.makedirs(os.path.dirname(root + name), exist_ok=True)
    with open(root + name, "wb") as f:
        for offset in pieces:
            f.seek(offset)
            f.write(bytes((offset // 4096 + i) % 251 + 1 for i in range(4096)))
        f.truncate(size)
# 30 morceaux : la description déborde de l'en-tête GNU ; le fichier finit par un trou.
sparse("/var/lib/creux", 3_000_000, range(65536, 65536 * 31, 65536))
sparse("/var/lib/" + "long/" * 25 + "fin", 200_704, [196_608])
sparse("/var/lib/vide", 100_000, [])
with open(root + "/usr/bin/sh", "wb") as f:
    f.write(b"\x7fELF\x02\x01\x01".ljust(18, b"\0") + b"\x3e".ljust(4078, b"\0"))
    f.truncate(120_000)
P
printf 'suite\n' >"$root/var/lib/zz"
ln "$root/var/lib/creux" "$root/var/lib/dur"
ln -s creux "$root/var/lib/lien"
find "$root" -exec touch -h -d '2026-01-02 03:04:05Z' {} +
tar() { command tar -C "$root" --sort=name --owner=0 --group=0 --numeric-owner -S "$@" .; }
mkdir -p "$out"
tar --format=gnu -cf - | gzip -9n >"$out/gnu.tar.gz"
for v in 0.0 0.1 1.0; do tar --format=pax --sparse-version=$v -cf - | gzip -9n >"$out/pax-$v.tar.gz"; done
(cd "$root" && bsdtar --format pax --uid 0 --gid 0 -cf - .) | gzip -9n >"$out/bsdtar.tar.gz"
rm -rf -- "$root"
