#!/bin/sh
# Lancé par l'installeur Debian à la fin de l'installation : étapes de NTLike jointes au support ou à l'initrd.
for folder in /ntlike /cdrom/ntlike /hd-media/ntlike; do
    [ -f "$folder/install.sh" ] || continue
    if [ -f /ntlike-host ]; then NTL_HOST=$(cat /ntlike-host); export NTL_HOST; fi
    log-output -t ntlike sh "$folder/install.sh"
    break
done
exit 0
