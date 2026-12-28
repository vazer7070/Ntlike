# Abonnement à l'éditeur de la distribution : Ubuntu Pro, Red Hat ou Satellite, SUSE ou RMT.

# ntl_registration GENRE VALEUR… : « publisher ubuntu|redhat|suse », « organization NOM », « account NOM », « email ADRESSE », « server ADRESSE »,
# « certificate ENTRÉE », « direct LISTE », « enable NOM », « disable NOM », « client removed ».
# Secrets : PROXY, KEY et PASSWORD, donnés aux programmes par leur entrée standard, jamais sur leur ligne de commande ni dans un fichier.
ntl_registration() {
    local program
    declare -gA NTL_REG=()
    NTL_REG_ENABLE=() NTL_REG_DISABLE=()
    while [ $# -gt 1 ]; do
        case $1 in enable) NTL_REG_ENABLE+=("$2") ;; disable) NTL_REG_DISABLE+=("$2") ;; *) NTL_REG[$1]=$2 ;; esac
        shift 2
    done
    ntl_registration_proxy
    case ${NTL_REG[publisher]} in
        ubuntu) program=pro; if ! ntl_has pro && ntl_has ua; then program=ua; fi ;;
        redhat) program=subscription-manager ;;
        suse) program=SUSEConnect ;;
        *) ntl_fail "Éditeur inconnu : ${NTL_REG[publisher]}" ;;
    esac
    if ! ntl_has "$program"; then
        if [ -n "${NTL_REG[client]:-}" ]; then ntl_warn "Abonnement non enregistré : $program est retiré."; return 0; fi
        ntl_provide "$program" ubuntu-pro-client subscription-manager suseconnect-ng '' || ntl_fail "Abonnement non enregistré : $program absent."
    fi
    "ntl_registration_${NTL_REG[publisher]}" "$program"
}

# Mandataire du poste : celui du preset, sinon celui que le système connaît déjà.
ntl_registration_proxy() {
    local url=${PROXY:-} direct=${NTL_REG[direct]:-}
    if [ -z "$url" ] && [ -r /etc/environment ]; then
        url=$(sed -n 's/^https_proxy="\{0,1\}\([^"]*\)"\{0,1\}$/\1/p' /etc/environment | sed -n 1p)
        direct=$(sed -n 's/^no_proxy="\{0,1\}\([^"]*\)"\{0,1\}$/\1/p' /etc/environment | sed -n 1p)
    fi
    [ -n "$url" ] || return 0
    NTL_REG[proxy]=$url
    export http_proxy="$url" https_proxy="$url" HTTP_PROXY="$url" HTTPS_PROXY="$url" no_proxy="$direct" NO_PROXY="$direct"
}

# ntl_registration_authority FICHIER : autorité du serveur du site, en PEM.
ntl_registration_authority() {
    local text
    [ -n "${NTL_REG[certificate]:-}" ] || return 0
    text=$(ntl_certificates "$NTL_DIR/inputs/${NTL_REG[certificate]}")
    [ -n "$text" ] || ntl_fail "Autorité du serveur : aucun certificat."
    ntl_write "$1" 0644 "$text"$'\n'
}

# ntl_registration_run COMMANDE… : montre sa sortie ; un échec finit par sa dernière ligne.
ntl_registration_run() {
    local text code=0
    # Sans tampon, les deux sorties restent dans l'ordre.
    text=$(PYTHONUNBUFFERED=1 LC_ALL=C.UTF-8 "$@" 2>&1) || code=$?
    [ -z "$text" ] || printf '%s\n' "$text"
    [ "$code" = 0 ] || ntl_fail "Abonnement non enregistré : $(printf '%s\n' "$text" | sed -n '/[^[:space:]]/h; ${ x; p; }')"
}

# ntl_registration_hidden PROGRAMME ARGUMENT… : exécute un programme en Python ou en Ruby dont les arguments arrivent par l'entrée standard :
# la liste des processus ne montre que son nom.
ntl_registration_hidden() {
    local first words=()
    IFS= read -r first < <(sed -n 1p "$1" | tr -d '\0') || true
    read -ra words <<<"${first#\#!}"
    # « #!/usr/bin/env python3 »
    if [[ ${words[0]:-} == */env ]]; then words=("${words[@]:1}"); fi
    case $first in
        '#!'*python*)
            printf '%s\0' "$@" | "${words[@]}" -c 'import os, runpy, sys
sys.argv = [os.fsdecode(a) for a in sys.stdin.buffer.read().split(b"\0")[:-1]]
sys.path[0] = os.path.dirname(sys.argv[0])
runpy.run_path(sys.argv[0], run_name="__main__")' ;;
        '#!'*ruby*)
            # shellcheck disable=SC2016
            printf '%s\0' "$@" | "${words[@]}" -e 'a = STDIN.read.b.split(0.chr, -1)[0..-2].map { |x| x.force_encoding("UTF-8") }
$0 = a.shift
ARGV.replace(a)
load $0' ;;
        *) printf '%s\n' "$1 ne peut pas recevoir la clé sans la montrer."; return 1 ;;
    esac
}

# ---- Ubuntu Pro

ntl_registration_ubuntu() {
    local name failed=() quote="'"
    if ntl_registration_attached "$1"; then
        echo 'Déjà rattaché à Ubuntu Pro.'
    elif [ -n "${KEY:-}" ]; then
        ntl_registration_ubuntu_server
        # Pour les services qui tournent ensuite ; une adresse avec un mot de passe resterait dans un fichier lisible.
        if [ -n "${NTL_REG[proxy]:-}" ] && [[ ${NTL_REG[proxy]} != *@* ]]; then
            for name in http_proxy https_proxy; do "$1" config set "$name" "${NTL_REG[proxy]}" || ntl_warn "Ubuntu Pro n'a pas accepté le proxy."; done
        fi
        # Un service recommandé qui ne s'active pas ne défait pas le rattachement.
        if ! (ntl_registration_run ntl_registration_attach "$1" "token: '${KEY//$quote/$quote$quote}'"); then
            ntl_registration_attached "$1" || exit 1
            ntl_warn "Services recommandés d'Ubuntu Pro non activés."
        fi
    else
        ntl_warn 'Aucun jeton Ubuntu Pro.'
        return 0
    fi
    for name in "${NTL_REG_DISABLE[@]}"; do ntl_registration_service "$1" disable "$name" 'not currently enabled' || failed+=("$name"); done
    for name in "${NTL_REG_ENABLE[@]}"; do ntl_registration_service "$1" enable "$name" 'already enabled' || failed+=("$name"); done
    [ "${#failed[@]}" = 0 ] || ntl_fail "Services Ubuntu Pro non réglés : ${failed[*]}"
}

# Serveur de contrats du site et son autorité.
ntl_registration_ubuntu_server() {
    local file=/etc/ubuntu-advantage/uaclient.conf text server=${NTL_REG[server]:-}
    if [ -n "$server" ]; then
        [[ $server == *://* ]] || server=https://$server
        text=$(sed '/^contract_url:/d' "$file" 2>/dev/null) || text=''
        ntl_write "$file" 0644 "contract_url: '${server%/}'"$'\n'"$text"$'\n'
    fi
    # Un nom en « ntlike- » partirait avec les autorités du preset.
    ntl_registration_authority /usr/local/share/ca-certificates/abonnement-ntlike.crt
    if [ -n "${NTL_REG[certificate]:-}" ]; then update-ca-certificates; fi
}

ntl_registration_attached() { [ -s /var/lib/ubuntu-advantage/private/machine-token.json ] || grep -q '"attached": true' <<<"$("$1" status --format json 2>/dev/null)"; }

ntl_registration_attach() { "$1" attach --attach-config - <<<"$2"; }

# ntl_registration_service PROGRAMME enable|disable NOM RÉPONSE : RÉPONSE dit que rien n'est à faire.
ntl_registration_service() {
    local text code=0
    text=$(LC_ALL=C "$1" "$2" "$3" --assume-yes 2>&1 </dev/null) || code=$?
    printf '%s\n' "$text"
    [ "$code" = 0 ] || grep -q "$4" <<<"$text"
}

# ---- Red Hat, Satellite

ntl_registration_redhat() {
    local program=/usr/sbin/$1 arguments=() name key=${KEY:-}
    while [[ $key == *' ,'* || $key == *', '* ]]; do key=${key// ,/,} key=${key//, /,}; done
    [ -f "$program" ] || program=$(command -v "$1")
    if "$program" identity >/dev/null 2>&1; then
        echo 'Déjà enregistré auprès de Red Hat.'
    elif [ -n "${KEY:-}" ]; then
        arguments=(register "--org=${NTL_REG[organization]:-}" "--activationkey=$key")
    elif [ -n "${NTL_REG[account]:-}" ]; then
        arguments=(register "--username=${NTL_REG[account]}" "--password=${PASSWORD:-}")
        [ -z "${NTL_REG[organization]:-}" ] || arguments+=("--org=${NTL_REG[organization]}")
    else
        ntl_warn "Ni clé d'activation, ni compte Red Hat."
        return 0
    fi
    if [ "${#arguments[@]}" -gt 0 ]; then
        ntl_registration_redhat_proxy "$program"
        ntl_registration_redhat_server "$program"
        ntl_registration_run ntl_registration_hidden "$program" "${arguments[@]}"
    fi
    arguments=()
    # L'ordre compte : tout désactiver (« * »), puis n'activer que certains dépôts.
    for name in "${NTL_REG_DISABLE[@]}"; do arguments+=("--disable=$name"); done
    for name in "${NTL_REG_ENABLE[@]}"; do arguments+=("--enable=$name"); done
    [ "${#arguments[@]}" = 0 ] || "$program" repos "${arguments[@]}" || ntl_fail 'Dépôts Red Hat non réglés.'
}

# Mandataire gardé pour ce qui suit l'enregistrement (rhsmcertd, dépôts) ; une adresse avec un mot de passe resterait dans un fichier lisible.
ntl_registration_redhat_proxy() {
    local url=${NTL_REG[proxy]:-} scheme=http host port
    if [ -z "$url" ] || [[ $url == *@* ]]; then return 0; fi
    if [[ $url == *://* ]]; then scheme=${url%%://*} url=${url#*://}; fi
    host=${url%%/*} port=3128
    if [[ $host =~ ^(.*):([0-9]+)$ ]]; then host=${BASH_REMATCH[1]} port=${BASH_REMATCH[2]}; fi
    "$1" config "--server.proxy_hostname=$host" "--server.proxy_port=$port" || { ntl_warn "Red Hat n'a pas accepté le proxy."; return 0; }
    # Réglages absents des versions anciennes.
    "$1" config "--server.proxy_scheme=$scheme" "--server.no_proxy=${no_proxy:-}" >/dev/null 2>&1 || true
}

# Adresse du serveur du site : « hôte », « hôte:port » ou adresse complète.
ntl_registration_redhat_server() {
    local program=$1 host port=443 prefix=/rhsm base settings=()
    [ -n "${NTL_REG[server]:-}" ] || return 0
    host=${NTL_REG[server]#*://}
    if [[ $host == */?* ]]; then prefix=/${host#*/}; fi
    host=${host%%/*}
    if [[ $host =~ ^(.*):([0-9]+)$ ]]; then host=${BASH_REMATCH[1]} port=${BASH_REMATCH[2]}; fi
    settings=("--server.hostname=$host" "--server.port=$port" "--server.prefix=${prefix%/}")
    # Le contenu de Satellite vient de lui ; celui du portail, du réseau de Red Hat.
    if [[ $host != *.redhat.com ]]; then
        base=https://$host/pulp/content
        settings+=("--rhsm.baseurl=$base")
    fi
    ntl_registration_authority /etc/rhsm/ca/katello-server-ca.pem
    [ -z "${NTL_REG[certificate]:-}" ] || settings+=(--rhsm.repo_ca_cert=/etc/rhsm/ca/katello-server-ca.pem)
    ntl_registration_run "$program" config "${settings[@]}"
}

# ---- SUSE, RMT

ntl_registration_suse() {
    local program url=() arguments=() name failed=() status
    program=$(command -v "$1")
    # Sans protocole, celui de RMT.
    if [ -n "${NTL_REG[server]:-}" ]; then
        name=${NTL_REG[server]}
        [[ $name == *://* ]] || name=https://$name
        url=(--url "$name")
    fi
    if [ -s /etc/zypp/credentials.d/SCCcredentials ]; then
        echo 'Déjà enregistré auprès de SUSE.'
    elif [ -n "${KEY:-}" ] || [ "${#url[@]}" -gt 0 ]; then
        ntl_registration_authority /etc/pki/trust/anchors/abonnement-ntlike.crt
        if [ -n "${NTL_REG[certificate]:-}" ]; then update-ca-certificates; fi
        arguments=("${url[@]}")
        [ -z "${NTL_REG[email]:-}" ] || arguments+=(--email "${NTL_REG[email]}")
        ntl_registration_run ntl_registration_suse_connect "$program" "${arguments[@]}"
    else
        ntl_warn "Aucun code d'enregistrement SUSE."
        return 0
    fi
    status=$("$program" --status 2>/dev/null </dev/null | tr -d ' \n' | tr '}' '\n') || status=''
    for name in "${NTL_REG_DISABLE[@]}"; do
        # Désactiver un module absent serait un échec.
        if [ -n "$status" ] && ! grep -qF '"status":"Registered"' <<<"$(grep -F "\"identifier\":\"${name%%/*}\"" <<<"$status")"; then echo "$name : pas activé."; continue; fi
        "$program" --de-register --product "$(ntl_registration_module "$name")" </dev/null || failed+=("$name")
    done
    for name in "${NTL_REG_ENABLE[@]}"; do "$program" --product "$(ntl_registration_module "$name")" </dev/null || failed+=("$name"); done
    [ "${#failed[@]}" = 0 ] || ntl_fail "Modules SUSE non réglés : ${failed[*]}"
}

# Le programme actuel lit le code sur son entrée avec « --regcode - » ; l'ancien, en Ruby, le reçoit par son interpréteur. Les premières versions du
# programme actuel prennent « - » pour le code : elles ne le reçoivent que par leur ligne de commande, que seul root peut alors lire.
ntl_registration_suse_connect() {
    local program=$1 text code=0
    shift
    if [ -z "${KEY:-}" ]; then "$program" "$@" </dev/null; return; fi
    if [ "$(head -c 2 -- "$program")" = '#!' ]; then ntl_registration_hidden "$program" "$@" --regcode "$KEY"; return; fi
    text=$("$program" "$@" --regcode - 2>&1 <<<"$KEY") || code=$?
    if [ "$code" != 0 ] && grep -qi 'registration code' <<<"$text" && ntl_registration_hide; then
        code=0
        text=$("$program" "$@" --regcode "$KEY" 2>&1 </dev/null) || code=$?
        ntl_registration_show
    fi
    printf '%s\n' "$text"
    return "$code"
}

# Cache un moment les processus de root aux autres comptes.
ntl_registration_hide() {
    NTL_REG[hidepid]=$(sed -n 's/^[^ ]* [^ ]* [^ ]* [^ ]* \/proc .*hidepid=\([a-z0-9]*\).*/\1/p' /proc/self/mountinfo | sed -n 1p)
    [ -z "${NTL_REG[hidepid]}" ] || return 0
    mount -o remount,hidepid=2 /proc 2>/dev/null
}

ntl_registration_show() { [ -n "${NTL_REG[hidepid]}" ] || mount -o remount,hidepid=0 /proc; }

# « nom », « nom/version » ou « nom/version/architecture » : le reste vient du système.
ntl_registration_module() {
    local IFS=/ parts=()
    read -ra parts <<<"$1"
    printf '%s/%s/%s\n' "${parts[0]}" "${parts[1]:-$NTL_VERSION}" "${parts[2]:-$(uname -m)}"
}
