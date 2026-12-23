# Étiquettes de SELinux des fichiers écrits hors du système.

# ntl_labels : étiquette tout le système d'après sa propre politique, noyau sans SELinux compris : il démarre alors en mode strict sans refus ni
# second démarrage. Sans setfiles, le premier démarrage s'en charge ; pas pour une session live (« --live »), qui redémarrerait sans fin.
ntl_labels() {
    local type contexts path live='' hidden=() skipped=() places=(/)
    if [ "${1:-}" = --live ]; then live=1; shift; fi
    if ! grep -qsE '^SELINUX=(enforcing|permissive)' /etc/selinux/config; then return 0; fi
    type=$(sed -n 's/^SELINUXTYPE=//p' /etc/selinux/config | tail -n 1)
    contexts=/etc/selinux/${type:-targeted}/contexts/files/file_contexts
    [ -f "$contexts" ] || return 0
    # Montages : ceux qui gardent des étiquettes (/boot, /home) sont faits comme la racine.
    for path in /proc /sys /dev /run /tmp "$@"; do hidden+=(-path "$path" -o); skipped+=(-e "$path"); done
    while IFS=' ' read -r path type; do
        case $path in / | /proc | /sys | /dev | /run | /tmp | /proc/* | /sys/* | /dev/* | /run/* | /tmp/*) continue ;; esac
        case " $* " in *" $path "*) continue ;; esac
        case $type in ext[234] | xfs | btrfs | f2fs) places+=("$path") ;; *) hidden+=(-path "$path" -o); skipped+=(-e "$path") ;; esac
    done < <(cut -d ' ' -f 2,3 /proc/self/mounts)
    # -m : sans SELinux dans le noyau, setfiles prendrait tous les montages pour des systèmes de fichiers sans étiquette. Dans un overlay, il
    # saute sans rien dire les fichiers, dont le numéro de périphérique n'est pas celui de leur dossier : ils lui sont donnés un à un.
    if command -v setfiles >/dev/null && setfiles -F -q -m "${skipped[@]}" "$contexts" "${places[@]}" && { [ "$(stat -f -c %T /)" != overlayfs ] ||
        find / \( "${hidden[@]}" -false \) -prune -o ! -type d -print0 | setfiles -F -q -m -0 -f - "$contexts"; }; then rm -f /.autorelabel
    elif [ -n "$live" ]; then ntl_warn "SELinux : étiquettes non refaites, setfiles absent ou en échec."
    else : >/.autorelabel; fi
}
