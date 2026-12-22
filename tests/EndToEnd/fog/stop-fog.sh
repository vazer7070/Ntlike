#!/usr/bin/env bash
# Arrête le serveur FOG démarré par start-fog.sh (les processus dont les numéros sont dans <dossier de travail>/run).
for name in nginx fpm sshd db; do
    file="$1/run/$name.pid"
    [ -f "$file" ] && kill "$(cat "$file")" 2> /dev/null
done
exit 0
