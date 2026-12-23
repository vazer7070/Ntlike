# Étiquettes de SELinux des fichiers écrits hors du système.

# ntl_labels : étiquette tout le système d'après sa propre politique, noyau sans SELinux compris : il démarre alors en mode strict sans refus ni
# second démarrage. Sans setfiles, le premier démarrage s'en charge ; pas pour une session live (« --live »), qui redémarrerait sans fin.
ntl_labels() {
    local type contexts path live='' options=()
    if [ "${1:-}" = --live ]; then live=1; shift; fi
    if ! grep -qsE '^SELINUX=(enforcing|permissive)' /etc/selinux/config; then return 0; fi
    type=$(sed -n 's/^SELINUXTYPE=//p' /etc/selinux/config | tail -n 1)
    contexts=/etc/selinux/${type:-targeted}/contexts/files/file_contexts
    [ -f "$contexts" ] || return 0
    for path in /proc /sys /dev /run "$@"; do if [ -d "$path" ]; then options+=(-e "$path"); fi; done
    # -m : sans SELinux dans le noyau, setfiles prendrait tous les montages pour des systèmes de fichiers sans étiquette.
    if command -v setfiles >/dev/null && setfiles -F -q -m "${options[@]}" "$contexts" /; then rm -f /.autorelabel
    elif [ -n "$live" ]; then ntl_warn "SELinux : étiquettes non refaites, setfiles absent ou en échec."
    else : >/.autorelabel; fi
}
