# Nom d'un poste installé par le réseau : les réponses sont les mêmes pour tous, iPXE, la liste du preset et FOG savent qui démarre.

# ntl_net_name [FOG [MAC=NOM…]] : nom de ce poste, pris dans l'ordre sur la ligne du noyau (« ntlike.name=NOM »), dans cette liste, puis chez FOG,
# qui connaît l'hôte de l'adresse MAC (« ntlike.fog=ADRESSE », sinon FOG). run.sh le donne aux étapes suivantes.
ntl_net_name() {
    local word name='' fog=${1:-} path mac words=() macs=()
    if [ "$#" -gt 0 ]; then shift; fi
    read -ra words <"${NTL_CMDLINE:-/proc/cmdline}" || true
    for word in "${words[@]}"; do
        case $word in
            ntlike.name=*) name=${word#*=} ;;
            ntlike.fog=*) fog=${word#*=} ;;
        esac
    done
    for path in "${NTL_CARDS:-/sys/class/net}"/*; do
        if [ -e "$path/device" ] && [ -r "$path/address" ]; then macs+=("$(cat "$path/address")"); fi
    done
    for mac in "${macs[@]}"; do
        for word in "$@"; do if [ -z "$name" ] && [ "${word%%=*}" = "$mac" ]; then name=${word#*=}; fi; done
    done
    if [ -z "$name" ] && [ -n "$fog" ]; then
        for mac in "${macs[@]}"; do
            word=$(ntl_net_ask "${fog%/}/service/man.hostexists.php?host=ntlike&mac=$mac") || { ntl_warn "FOG n'a pas répondu : $fog"; break; }
            # Réponse d'un hôte connu : « This machine already registered as NOM ».
            if [[ $word =~ registered\ as\ ([A-Za-z0-9._-]+)[[:space:]]*$ ]]; then name=${BASH_REMATCH[1]}; break; fi
        done
    fi
    if [ -z "$name" ]; then
        if [ -n "$fog" ]; then echo 'Poste inconnu de FOG : son nom ne change pas.'; fi
        return 0
    fi
    [[ $name =~ ^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$ ]] || ntl_fail "Nom de poste impossible : $name"
    ntl_identity_host "$name"
    if [ -n "${NTL_NAMED:-}" ]; then printf '%s\n' "$name" >"$NTL_NAMED"; fi
    echo "Nom du poste : $name"
}

# ntl_net_ask ADRESSE : contenu d'une page, avec l'outil présent. Comme FOS, se passe du contrôle d'un certificat que ce système ne connaît pas :
# FOG signe le sien lui-même, et la page ne dit rien de secret.
ntl_net_ask() {
    local code=0
    if command -v curl >/dev/null; then
        curl -fsSL --retry 3 --max-time 30 -- "$1" || code=$?
        case $code in 60 | 77) code=0; curl -kfsSL --retry 3 --max-time 30 -- "$1" || code=$? ;; esac
    elif command -v wget >/dev/null; then
        wget -q -T 30 -t 3 -O - -- "$1" || code=$?
        if [ "$code" = 5 ]; then code=0; wget -q --no-check-certificate -T 30 -t 3 -O - -- "$1" || code=$?; fi
    elif command -v python3 >/dev/null; then
        python3 -I - "$1" <<'PYTHON' || code=$?
import ssl, sys
from urllib.error import URLError
from urllib.request import urlopen
try:
    page = urlopen(sys.argv[1], timeout=30)
except URLError as error:
    if not isinstance(error.reason, ssl.SSLCertVerificationError):
        raise
    page = urlopen(sys.argv[1], timeout=30, context=ssl._create_unverified_context())
sys.stdout.write(page.read().decode())
PYTHON
    elif command -v perl >/dev/null; then
        perl -MHTTP::Tiny -e '$r = HTTP::Tiny->new(timeout => 30, verify_SSL => 0)->get($ARGV[0]); exit 1 unless $r->{success}; print $r->{content}' "$1" || code=$?
    else return 1
    fi
    return "$code"
}
