# Nom d'un poste installé par le réseau : les réponses sont les mêmes pour tous, iPXE et FOG savent qui démarre.

# ntl_net_name : prend « ntlike.name=NOM » sur la ligne du noyau, sinon demande à FOG (« ntlike.fog=ADRESSE ») l'hôte de l'adresse MAC.
ntl_net_name() {
    local word name='' fog='' path mac words=()
    read -ra words <"${NTL_CMDLINE:-/proc/cmdline}" || true
    for word in "${words[@]}"; do
        case $word in
            ntlike.name=*) name=${word#*=} ;;
            ntlike.fog=*) fog=${word#*=} ;;
        esac
    done
    if [ -z "$name" ] && [ -n "$fog" ]; then
        for path in "${NTL_CARDS:-/sys/class/net}"/*; do
            if [ ! -e "$path/device" ] || [ ! -r "$path/address" ]; then continue; fi
            mac=$(cat "$path/address")
            name=$(ntl_net_ask "$fog/service/man.hostexists.php?host=ntlike&mac=$mac") || ntl_warn "FOG n'a pas répondu : $fog"
            # Réponse d'un hôte connu : « This machine already registered as NOM ».
            if [[ $name =~ registered\ as\ ([A-Za-z0-9._-]+)[[:space:]]*$ ]]; then name=${BASH_REMATCH[1]}; break; else name=''; fi
        done
    fi
    if [ -z "$name" ]; then
        if [ -n "$fog" ]; then echo 'Poste inconnu de FOG : son nom ne change pas.'; fi
        return 0
    fi
    [[ $name =~ ^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$ ]] || ntl_fail "Nom de poste impossible : $name"
    ntl_identity_host "$name"
    # Le premier démarrage garde ce nom.
    if [ "$NTL_MOMENT" = install ] && [ -d "$NTL_TARGET/var/lib/ntlike" ]; then printf '%s\n' "$name" >"$NTL_TARGET/var/lib/ntlike/host"; fi
    echo "Nom du poste : $name"
}

# ntl_net_ask ADRESSE : contenu d'une page, avec l'outil présent.
ntl_net_ask() {
    if command -v curl >/dev/null; then curl -fsSL --retry 3 --max-time 30 -- "$1"
    elif command -v wget >/dev/null; then wget -q -T 30 -t 3 -O - -- "$1"
    elif command -v python3 >/dev/null; then python3 -I -c 'import sys, urllib.request; sys.stdout.write(urllib.request.urlopen(sys.argv[1], timeout=30).read().decode())' "$1"
    elif command -v perl >/dev/null; then perl -MHTTP::Tiny -e '$r = HTTP::Tiny->new(timeout => 30)->get($ARGV[0]); exit 1 unless $r->{success}; print $r->{content}' "$1"
    else return 1
    fi
}
