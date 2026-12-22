# Paquets.

ntl_apt_remove() {
    local name known=()
    for name in "$@"; do
        if dpkg-query -W -f '${db:Status-Status}\n' "$name" 2>/dev/null | grep -qx installed; then
            known+=("$name")
        else
            ntl_warn "Paquet absent : $name"
        fi
    done
    [ "${#known[@]}" -eq 0 ] || apt-get -y -q purge --auto-remove "${known[@]}"
}

ntl_apt_install() {
    apt-get -q update
    apt-get -y -q install "$@"
}

ntl_dnf_remove() { dnf -y remove "$@"; }
ntl_dnf_install() { dnf -y install "$@"; }
