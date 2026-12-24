# Ce que les systèmes d'un support préparent pour lui.

# ntl_media_packages PAQUET|FICHIER.deb… : télécharge ces paquets et ce qui leur manque dans ce système, pour le dépôt du support ; rien n'est installé.
ntl_media_packages() {
    local folder=$NTL_OUT/pool item file names=()
    if [ "$NTL_FAMILY" != debian ]; then ntl_warn "Paquets joints au support : images Debian et Ubuntu seulement."; return 0; fi
    mkdir -p -- "$folder/partial"
    for item in "$@"; do
        if [ -d "$item" ]; then
            while IFS= read -r -d '' file; do names+=("$file"); done < <(find "$item" -name '*.deb' -print0)
        else names+=("$item"); fi
    done
    ntl_apt_update
    apt-get install -y --download-only --reinstall -o Dir::Cache::archives="$folder" -- "${names[@]}"
    for item in "${names[@]}"; do if [ -f "$item" ]; then cp -- "$item" "$folder/"; fi; done
    rm -rf -- "$folder/partial" "$folder/lock"
}

# ntl_media_whitelabel ENTRÉE : présentation du programme d'installation d'Ubuntu Desktop, fichier ou dossier.
ntl_media_whitelabel() {
    local folder=$NTL_TARGET/usr/share/desktop-provision
    mkdir -p -- "$folder"
    if [ -d "$NTL_DIR/inputs/$1" ]; then cp -r -- "$NTL_DIR/inputs/$1/." "$folder/"; else install -m 0644 -- "$NTL_DIR/inputs/$1" "$folder/whitelabel.yaml"; fi
    chmod -R u=rwX,go=rX -- "$folder"
}

# ntl_media_seed : la session live ne démarre pas si sa liste de snaps en nomme un absent.
ntl_media_seed() {
    local name file changed=''
    while IFS=$'\t' read -r name file; do
        if [ -e "/var/lib/snapd/seed/snaps/$file" ]; then continue; fi
        ntl_warn "Session live : snap absent, retiré de sa liste : $name"
        if [ -z "$changed" ]; then changed=1; ntl_snap_unprepare; fi
        ntl_seed_remove "$name" "$file"
    done < <(ntl_seed_list)
    # Les installeurs d'Ubuntu sont des snaps, ou des paquets sur les images anciennes et dérivées.
    if ! grep -qxE 'subiquity|ubuntu-desktop-bootstrap|ubuntu-desktop-installer' <<<"$(ntl_seed_list | cut -f1)" && ! ntl_has ubiquity && ! ntl_has calamares; then
        ntl_warn "Session live sans programme d'installation."
    fi
}

# ntl_media_kernel PAQUET : noyau que pose l'installeur. Avant Ubuntu 26.04, il lit son nom dans la session live : /run/kernel-meta-package, écrit
# par l'initrd des images serveur, puis /etc/subiquity/kernel-meta-package, celui du bureau.
ntl_media_kernel() { ntl_write /etc/tmpfiles.d/ntlike-kernel.conf 0644 "f+ /run/kernel-meta-package 0644 root root - $1
"; }

# ntl_media_start : la session live exécute /cdrom/ntlike/live-start.sh une fois démarrée ; un système installé n'a pas ce fichier.
ntl_media_start() {
    ntl_write /etc/systemd/system/ntlike-live.service 0644 '[Unit]
Description=Commandes du support
ConditionPathExists=/cdrom/ntlike/live-start.sh
After=basic.target

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=/bin/bash /cdrom/ntlike/live-start.sh

[Install]
WantedBy=multi-user.target
'
    mkdir -p /etc/systemd/system/multi-user.target.wants
    ln -sf ../ntlike-live.service /etc/systemd/system/multi-user.target.wants/ntlike-live.service
}
