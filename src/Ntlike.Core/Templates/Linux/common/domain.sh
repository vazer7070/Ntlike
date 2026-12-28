# Domaine Active Directory, et ce qu'il a de commun avec FreeIPA (ipa.sh) et LDAP (ldap.sh) : fichiers écrits d'avance, jonction, clés de l'ordinateur.
#
# ntl_domain CLÉ=VALEUR… lit les réglages ; les autres fonctions s'en servent. PASSWORD : mot de passe du compte, ou à usage unique ;
# KEYTAB, JOINFILE : fichier de clés ou de djoin, en base64. Tous trois sont des secrets de l'étape.

declare -gA NTL_DOM=()

# ntl_domain CLÉ=VALEUR…
#   domain=, netbios=, server=, unit=DN, path=UNITÉ/SOUS-UNITÉ, client=sssd|winbind, method=account|oneTimePassword|keytab, account=
#   host=NOM_OU_MODÈLE short=1 homes=1 home=MODÈLE shell= offline=1 directoryIds=1 gpo=1 dynamicDns=1 time=1 keep=1 passwordless=1 local=1
#   retries= delay= allow=user:NOM allow=group:NOM[@DOMAINE] admin=… line=LIGNE join=ARGUMENT dns=SERVEUR search=DOMAINE
ntl_domain() {
    local option
    NTL_DOM=([client]=sssd [retries]=1 [delay]=0)
    NTL_DOM_ALLOW=() NTL_DOM_ADMINS=() NTL_DOM_LINES=() NTL_DOM_JOIN=() NTL_DOM_DNS=() NTL_DOM_SEARCH=()
    for option in "$@"; do
        case $option in
            allow=*) NTL_DOM_ALLOW+=("${option#*=}") ;;
            admin=*) NTL_DOM_ADMINS+=("${option#*=}") ;;
            line=*) NTL_DOM_LINES+=("${option#*=}") ;;
            join=*) NTL_DOM_JOIN+=("${option#*=}") ;;
            dns=*) NTL_DOM_DNS+=("${option#*=}") ;;
            search=*) NTL_DOM_SEARCH+=("${option#*=}") ;;
            *) NTL_DOM[${option%%=*}]=${option#*=} ;;
        esac
    done
    # FreeIPA donne lui-même son domaine Kerberos.
    [ -n "${NTL_DOM[realm]:-}" ] || ntl_domain_is directory freeIpa || [ -z "${NTL_DOM[domain]:-}" ] || NTL_DOM[realm]=${NTL_DOM[domain]^^}
}

ntl_domain_is() { [ "${NTL_DOM[$1]:-}" = "${2:-1}" ]; }

# ---- Paquets

# ntl_domain_packages : client du domaine et outil de jonction, d'après la famille. adcli manque à Arch et à openSUSE Leap 16 : « net » de
# Samba le remplace.
ntl_domain_packages() {
    local wanted=() optional=()
    case $NTL_FAMILY:${NTL_DOM[client]} in
        debian:sssd) wanted=(sssd-ad sssd-tools libnss-sss libpam-sss adcli krb5-user) optional=(libsss-sudo libsasl2-modules-gssapi-mit) ;;
        debian:winbind) wanted=(winbind libnss-winbind libpam-winbind samba-common-bin krb5-user) optional=(adcli) ;;
        redhat:sssd) wanted=(sssd-ad sssd-tools adcli authselect krb5-workstation) ;;
        redhat:winbind) wanted=(samba-winbind samba-winbind-modules samba-winbind-clients samba-common-tools authselect krb5-workstation) optional=(samba-winbind-krb5-locator adcli) ;;
        suse:sssd) wanted=(sssd sssd-ad sssd-tools pam-config krb5-client) optional=(adcli) ;;
        suse:winbind) wanted=(samba-winbind samba-client pam-config krb5-client) optional=(adcli) ;;
        arch:sssd) wanted=(sssd samba krb5) ;;
        arch:winbind) wanted=(samba krb5) ;;
        *) ntl_fail 'Gestionnaire de paquets inconnu.' ;;
    esac
    if ntl_domain_is homes && [ "$NTL_FAMILY" = redhat ]; then wanted+=(oddjob oddjob-mkhomedir); fi
    if ntl_domain_is dynamicDns && ntl_domain_is client sssd; then
        case $NTL_FAMILY in debian) optional+=(bind9-dnsutils) ;; arch) optional+=(bind) ;; *) optional+=(bind-utils) ;; esac
    fi
    if [ "$NTL_FAMILY" = suse ] && ntl_domain_is client sssd; then optional+=(samba-client); fi
    ntl_domain_missing "${wanted[@]}" -- "${optional[@]}"
}

# ntl_domain_missing PAQUET… -- FACULTATIF… : installe ceux qui manquent.
ntl_domain_missing() {
    local kind=package name list=()
    for name in "$@"; do
        if [ "$name" = -- ]; then kind=group; elif ! ntl_installed "$name"; then list+=("$kind" "$name"); fi
    done
    if [ "${#list[@]}" -eq 0 ]; then echo 'Paquets déjà présents.'; return 0; fi
    ntl_packages_install "${list[@]}" recommended no
}

# ---- Fichiers écrits d'avance

# ntl_domain_configure : tout sauf la jonction ; le client du domaine reste arrêté jusqu'à elle.
ntl_domain_configure() {
    local service
    ntl_domain_kerberos
    service=$(ntl_domain_service)
    if [ "$service" = winbind ]; then ntl_domain_winbind; else ntl_domain_sssd; fi
    if [ ! -e "/usr/lib/systemd/system/$service.service" ] && [ ! -e "/lib/systemd/system/$service.service" ]; then
        ntl_warn "Client du domaine absent de ce système : $service"
    fi
    ntl_domain_pam
    ntl_domain_sudo
    ntl_domain_dns
    ntl_domain_multicast
    if ntl_domain_is time; then ntl_domain_time; fi
    # Sans clés, il échouerait à chaque démarrage.
    if ! ntl_domain_joined; then systemctl disable "$(ntl_domain_service).service" 2>/dev/null || true; fi
}

ntl_domain_service() { if ntl_domain_is client winbind; then printf winbind; else printf sssd; fi; }

# krb5.conf : clé par clé, ce que l'image y met reste.
ntl_domain_kerberos() {
    local file=/etc/krb5.conf domain=${NTL_DOM[domain]:-} realm=${NTL_DOM[realm]} server=${NTL_DOM[server]:-} text
    if grep -qsE '^includedir[[:space:]]+/etc/krb5\.conf\.d/?[[:space:]]*$' "$file"; then
        file=/etc/krb5.conf.d/ntlike-domain.conf
        rm -f -- "$file"
    fi
    [ -e "$file" ] || ntl_write "$file" 0644 ''
    ntl_value "$file" libdefaults default_realm "    default_realm = $realm"
    ntl_value "$file" libdefaults dns_lookup_kdc '    dns_lookup_kdc = true'
    ntl_value "$file" libdefaults rdns '    rdns = false'
    if [ -n "$server" ] && ! grep -qF "$realm = {" "$file"; then
        ntl_value "$file" realms "$realm" "    $realm = {
        kdc = $server
        admin_server = $(ntl_domain_bare "$server")
        kpasswd_server = $(ntl_domain_bare "$server")
    }"
    fi
    if [ -n "$domain" ]; then
        ntl_value "$file" domain_realm "$domain" "    $domain = $realm"
        text=$(grep -F "    .$domain = " "$file" || true)
        [ -n "$text" ] || ntl_value "$file" domain_realm ".$domain" "    .$domain = $realm"
    fi
    chmod 0644 -- "$file"
}

# ntl_domain_bare SERVEUR[:PORT] : sans le port ; une adresse IPv6 sans crochets a plusieurs « : » et n'en a pas.
ntl_domain_bare() { if [[ $1 =~ ^([^:]+|\[.*\]):[0-9]+$ ]]; then printf '%s' "${BASH_REMATCH[1]}"; else printf '%s' "$1"; fi; }

# ntl_domain_name GENRE:NOM[@DOMAINE] : nom tel que le poste le montre ; échoue tant que le nom court du domaine est nécessaire et inconnu.
ntl_domain_name() {
    local name=${1#*:} domain=''
    if [[ $name == *@* ]]; then domain=${name##*@} name=${name%@*}; fi
    if ntl_domain_is client winbind; then
        if [ -z "$domain" ] && ntl_domain_is short; then printf '%s' "$name"; return 0; fi
        domain=${domain:-${NTL_DOM[netbios]:-}}
        [ -n "$domain" ] || return 1
        domain=${domain%%.*}
        printf '%s\\%s' "${domain^^}" "$name"
    elif [ -n "$domain" ]; then printf '%s@%s' "$name" "$domain"
    elif ntl_domain_is short; then printf '%s' "$name"
    else printf '%s@%s' "$name" "${NTL_DOM[domain]}"
    fi
}

# ntl_domain_names GENRE ÉLÉMENT… : noms de ce genre, séparés par une virgule.
ntl_domain_names() {
    local kind=$1 item text=''
    shift
    for item in "$@"; do
        if [ "${item%%:*}" = "$kind" ]; then text+=${text:+, }$(ntl_domain_name "$item") || return 1; fi
    done
    printf '%s' "$text"
}

# ntl_domain_lines FICHIER SECTION : lignes libres du preset, chacune à la place de la même clé.
ntl_domain_lines() {
    local file=$1 section=$2 line key
    for line in "${NTL_DOM_LINES[@]}"; do
        if [[ $line =~ ^[[:space:]]*\[(.*)\][[:space:]]*$ ]]; then section=${BASH_REMATCH[1]}; continue; fi
        [[ $line == *=* ]] || continue
        key=${line%%=*} key=${key#"${key%%[![:space:]]*}"} key=${key%"${key##*[![:space:]]}"}
        ntl_value "$file" "$section" "$key" "$line"
    done
}

ntl_domain_sssd() {
    local file=/etc/sssd/sssd.conf domain=${NTL_DOM[domain]} section users groups home
    section=domain/$domain
    mkdir -p /etc/sssd
    [ -e "$file" ] || (umask 077; : >"$file")
    ntl_value "$file" sssd domains "domains = $domain"
    # Debian et Ubuntu démarrent chaque service à la demande ; ailleurs, sssd les démarre lui-même.
    if [ -z "$(find /etc/systemd/system -name sssd-nss.socket -print -quit 2>/dev/null)" ]; then
        grep -qsE '^services[[:space:]]*=' "$file" || ntl_value "$file" sssd services 'services = nss, pam'
    elif [ -n "$(find /etc/systemd/system -name sssd-pac.socket -print -quit)" ]; then
        # Avec Active Directory, sssd démarre celui-ci lui-même : le « socket » serait en échec à chaque démarrage.
        systemctl disable sssd-pac.socket
    fi
    home=${NTL_DOM[home]:-}
    if [ -z "$home" ]; then if ntl_domain_is short; then home=/home/%u; else home=/home/%u@%d; fi; fi
    ntl_domain_put id_provider ad
    ntl_domain_put ad_domain "$domain"
    ntl_domain_put krb5_realm "${NTL_DOM[realm]}"
    ntl_domain_put ad_server "${NTL_DOM[server]:+${NTL_DOM[server]}, _srv_}"
    ntl_domain_put use_fully_qualified_names "$(ntl_domain_bool short False True)"
    ntl_domain_put ldap_id_mapping "$(ntl_domain_bool directoryIds False True)"
    ntl_domain_put cache_credentials "$(ntl_domain_bool offline True False)"
    ntl_domain_put krb5_store_password_if_offline "$(ntl_domain_bool offline True False)"
    ntl_domain_put fallback_homedir "$home"
    ntl_domain_put default_shell "${NTL_DOM[shell]:-/bin/bash}"
    ntl_domain_put dyndns_update "$(ntl_domain_bool dynamicDns True False)"
    ntl_domain_put ad_maximum_machine_account_password_age "$(ntl_domain_bool keep 0 '')"
    users=$(ntl_domain_names user "${NTL_DOM_ALLOW[@]}") groups=$(ntl_domain_names group "${NTL_DOM_ALLOW[@]}")
    # « ad » refuse aussi les comptes désactivés ou expirés, et applique au besoin les stratégies de groupe.
    ntl_domain_put access_provider "$([ -n "$users$groups" ] && echo simple || echo ad)"
    ntl_domain_put simple_allow_users "$users"
    ntl_domain_put simple_allow_groups "$groups"
    ntl_domain_put ad_gpo_access_control "$(ntl_domain_bool gpo enforcing disabled)"
    ntl_domain_lines "$file" "$section"
    ntl_domain_private "$file"
}

# ntl_domain_private FICHIER : lu par SSSD seul.
ntl_domain_private() {
    if grep -q '^sssd:' /etc/group && grep -qs '^User=sssd' /usr/lib/systemd/system/sssd.service; then
        chown root:sssd "$1" && chmod 0640 "$1"
    else
        chown root:root "$1" && chmod 0600 "$1"
    fi
}

# ntl_domain_put CLÉ VALEUR : dans la section du domaine de sssd.conf ; sans valeur, la clé est retirée.
ntl_domain_put() { ntl_value /etc/sssd/sssd.conf "domain/${NTL_DOM[name]:-${NTL_DOM[domain]}}" "$1" "${2:+$1 = $2}"; }

# ntl_domain_authority : pose le certificat de l'autorité et donne son chemin.
ntl_domain_authority_file() { printf '%s/annuaire.pem' "$(ntl_network_certificates)"; }
ntl_domain_authority() {
    local file text
    file=$(ntl_domain_authority_file)
    text=$(ntl_certificates "$NTL_DIR/inputs/${NTL_DOM[authority]}")
    [ -n "$text" ] || ntl_fail "Certificat illisible : autorité de l'annuaire"
    ntl_write "$file" 0644 "$text"$'\n'
    printf '%s' "$file"
}

# ntl_domain_bool CLÉ OUI NON
ntl_domain_bool() { if ntl_domain_is "$1"; then printf '%s' "$2"; else printf '%s' "$3"; fi; }

# smb.conf : les partages déjà décrits restent. Sans le nom court du domaine, la jonction complète le fichier.
ntl_domain_winbind() {
    local file=/etc/samba/smb.conf netbios=${NTL_DOM[netbios]:-} home=${NTL_DOM[home]:-} names
    [ -e "$file" ] || ntl_write "$file" 0644 $'[global]\n'
    if [ -z "$home" ]; then if ntl_domain_is short; then home=/home/%u; else home=/home/%u@%d; fi; fi
    home=${home//%u/%U} home=${home//%d/%D}
    ntl_domain_global security ads
    ntl_domain_global 'server role' 'member server'
    ntl_domain_global realm "${NTL_DOM[realm]}"
    ntl_domain_global 'password server' "${NTL_DOM[server]:+${NTL_DOM[server]}, *}"
    ntl_domain_global 'kerberos method' 'secrets and keytab'
    ntl_domain_global 'winbind use default domain' "$(ntl_domain_bool short yes no)"
    ntl_domain_global 'winbind refresh tickets' yes
    ntl_domain_global 'winbind offline logon' "$(ntl_domain_bool offline yes no)"
    ntl_domain_global 'template homedir' "$home"
    ntl_domain_global 'template shell' "${NTL_DOM[shell]:-/bin/bash}"
    ntl_domain_global 'machine password timeout' "$(ntl_domain_bool keep 0 '')"
    ntl_domain_global 'idmap config * : backend' tdb
    ntl_domain_global 'idmap config * : range' 1000000-1999999
    if [ -n "$netbios" ]; then
        netbios=${netbios^^}
        ntl_domain_global workgroup "$netbios"
        if ntl_domain_is directoryIds; then
            ntl_domain_global "idmap config $netbios : backend" ad
            ntl_domain_global "idmap config $netbios : schema_mode" rfc2307
            ntl_domain_global "idmap config $netbios : unix_nss_info" yes
            ntl_domain_global "idmap config $netbios : range" 1000-999999
        else
            ntl_domain_global "idmap config $netbios : backend" rid
            ntl_domain_global "idmap config $netbios : range" 2000000-2999999
        fi
        file=/etc/security/pam_winbind.conf
        [ -e "$file" ] || ntl_write "$file" 0644 $'[global]\n'
        names=$(ntl_domain_membership)
        ntl_value "$file" global require_membership_of "${names:+require_membership_of = $names}"
        ntl_value "$file" global cached_login "cached_login = $(ntl_domain_bool offline yes no)"
        ntl_value "$file" global krb5_auth 'krb5_auth = yes'
        ntl_value "$file" global krb5_ccache_type 'krb5_ccache_type = FILE'
    fi
    ntl_domain_lines /etc/samba/smb.conf global
}

# ntl_domain_global CLÉ VALEUR : dans [global] de smb.conf ; sans valeur, la clé est retirée.
ntl_domain_global() { ntl_value /etc/samba/smb.conf global "$1" "${2:+   $1 = $2}"; }

# pam_winbind attend DOMAINE\NOM, que les noms soient courts ou non.
ntl_domain_membership() {
    local item name domain text=''
    for item in "${NTL_DOM_ALLOW[@]}"; do
        name=${item#*:} domain=${NTL_DOM[netbios]}
        if [[ $name == *@* ]]; then domain=${name##*@} name=${name%@*} domain=${domain%%.*}; fi
        text+=${text:+,}${domain^^}\\$name
    done
    printf '%s' "$text"
}

# ---- Ouverture de session

ntl_domain_pam() {
    local module=sss tool feature features=() file line
    if ntl_domain_is client winbind; then module=winbind; fi
    case $NTL_FAMILY in
        debian)
            ntl_domain_nss "$module"
            features=("$([ "$module" = sss ] && echo sss || echo winbind)")
            if ntl_domain_is homes; then features+=(mkhomedir); fi
            pam-auth-update --package --enable "${features[@]}" ;;
        redhat)
            tool=$([ "$module" = sss ] && echo sssd || echo winbind)
            if ! command -v authselect >/dev/null; then ntl_warn 'authselect absent : PAM et nsswitch inchangés'; return 0; fi
            # Les options de l'ancien profil que le nouveau connaît restent.
            while IFS= read -r feature; do features+=("$feature"); done < <(authselect current --raw 2>/dev/null | tr ' ' '\n' | sed 1d; printf '%s\n' "${NTL_DOM[features]:-}")
            if ntl_domain_is homes; then features+=(with-mkhomedir); fi
            if ntl_domain_is sudo; then features+=(with-sudo); fi
            if [ "$module" = winbind ]; then features+=(with-krb5); fi
            mapfile -t features < <(ntl_lines "${features[@]}" | sort -u | grep -Fxf <(authselect list-features "$tool") || true)
            authselect select "$tool" "${features[@]}" --force
            if ntl_domain_is homes; then systemctl enable oddjobd.service || ntl_warn 'oddjobd absent : dossiers personnels non créés'; fi ;;
        suse)
            ntl_domain_nss "$module"
            features=("--$module")
            if ntl_domain_is homes; then features+=(--mkhomedir); fi
            if command -v pam-config >/dev/null; then pam-config --add "${features[@]}"; else ntl_warn 'pam-config absent : PAM inchangé'; fi ;;
        arch)
            ntl_domain_nss "$module"
            file=/etc/pam.d/system-auth
            if ! grep -q "pam_$module.so" "$file"; then
                # Un succès saute le reste jusqu'après pam_faillock authfail, comme celui de pam_systemd_home.
                line=$(grep -nE '^auth[[:space:]].*pam_unix\.so' "$file" | cut -d: -f1)
                [ -n "$line" ] || ntl_fail "$file : pam_unix.so introuvable"
                sed -i -E "${line}s/success=1/success=2/;${line}s/default=bad/default=ignore/
${line}a auth       [success=1 default=bad]     pam_$module.so           use_first_pass
s/^(-auth[[:space:]]+\[success=)2( .*pam_systemd_home)/\13\2/
/^account[[:space:]].*pam_unix\.so/a account    [default=bad success=ok user_unknown=ignore authinfo_unavail=ignore] pam_$module.so
/^session[[:space:]].*pam_unix\.so/a session    optional                    pam_$module.so
s/^password[[:space:]]+required([[:space:]]+pam_unix\.so.*)/password   [success=1 user_unknown=ignore default=die] \1\npassword   required                    pam_$module.so/" "$file"
            fi
            if ntl_domain_is homes && ! grep -q pam_mkhomedir "$file"; then
                sed -i -E '0,/^session[[:space:]].*pam_unix\.so/s//session    required                    pam_mkhomedir.so     umask=0077\n&/' "$file"
            fi ;;
    esac
}

# ntl_domain_nss MODULE : ajouté à la fin des utilisateurs et des groupes de nsswitch.conf.
ntl_domain_nss() {
    local file=/etc/nsswitch.conf
    ntl_vendor "$file"
    [ -e "$file" ] || ntl_write "$file" 0644 $'passwd: files\ngroup: files\nshadow: files\nhosts: files dns\n'
    sed -i -E --follow-symlinks "/^(passwd|group):/{/[[:space:]]$1([[:space:]]|\$)/!s/[[:space:]]*\$/ $1/}" "$file"
}

# Règles sudo de l'annuaire (FreeIPA, LDAP). sudo-rs, celui d'Ubuntu depuis la 25.10, ne lit que les fichiers : l'autre sudo prend sa place.
ntl_domain_sudo_rules() {
    local file=/etc/nsswitch.conf
    if [ "$(readlink /etc/alternatives/sudo)" = /usr/lib/cargo/bin/sudo ] && [ -x /usr/bin/sudo.ws ]; then update-alternatives --set sudo /usr/bin/sudo.ws; fi
    case $NTL_FAMILY in redhat) return 0 ;; esac   # authselect l'a fait
    if grep -q '^sudoers:' "$file"; then sed -i -E --follow-symlinks '/^sudoers:/{/[[:space:]]sss([[:space:]]|$)/!s/[[:space:]]*$/ sss/}' "$file"
    else printf 'sudoers: files sss\n' >>"$file"; fi
}

# Administrateurs : sudo, et polkit pour les fenêtres du bureau.
ntl_domain_sudo() {
    local item name rules='' groups=() tag='' file
    [ "${#NTL_DOM_ADMINS[@]}" -gt 0 ] || return 0
    if ntl_domain_is passwordless; then tag='NOPASSWD: '; fi
    for item in "${NTL_DOM_ADMINS[@]}"; do
        name=$(ntl_domain_name "$item") || return 0   # à la jonction, avec le nom court du domaine
        if [ "${item%%:*}" = group ]; then groups+=("$name") name=%$name; fi
        name="\"${name//\\/\\\\}\""
        # openSUSE demande le mot de passe de root.
        if [ "$NTL_FAMILY" = suse ]; then rules+="Defaults:$name !targetpw"$'\n'; fi
        rules+="$name ALL=(ALL:ALL) ${tag}ALL"$'\n'
    done
    ntl_identity_sudo ntlike-3-domain "$rules"
    [ "${#groups[@]}" -gt 0 ] || return 0
    if [ -d /usr/share/polkit-1/rules.d ] || [ -d /etc/polkit-1/rules.d ]; then
        file=''
        for name in "${groups[@]}"; do file+=", \"unix-group:${name//\\/\\\\}\""; done
        name=wheel
        if [ "$NTL_FAMILY" = debian ]; then name=sudo; fi
        ntl_write /etc/polkit-1/rules.d/40-ntlike-domain.rules 0644 "polkit.addAdminRule(function (action, subject) {
    return [\"unix-user:0\", \"unix-group:$name\"$file];
});
"
    elif [ -d /etc/polkit-1/localauthority.conf.d ]; then
        file=''
        for name in "${groups[@]}"; do file+=";unix-group:$name"; done
        ntl_write /etc/polkit-1/localauthority.conf.d/60-ntlike-domain.conf 0644 "[Configuration]
AdminIdentities=unix-user:0;unix-group:sudo;unix-group:admin$file
"
    fi
}

# ---- Noms et heure

ntl_domain_dns() {
    [ "${#NTL_DOM_DNS[@]}" -gt 0 ] || return 0
    ntl_network_dns "${NTL_DOM_DNS[*]}" "${NTL_DOM_SEARCH[*]}"
}

# Un domaine en « .local » est aussi cherché par le DNS, et non seulement sur le réseau local (mDNS). « local » : aucun serveur DNS choisi.
ntl_domain_multicast() {
    if ntl_domain_is local; then ntl_network_local "${NTL_DOM[domain]}"
    elif [[ ${NTL_DOM[domain],,} == *.local ]]; then ntl_network_multicast; fi
}

# Serveurs DNS reçus par les cartes, une ligne « nameserver » par serveur : fichier de systemd-resolved, celui de l'installeur compris.
ntl_domain_received() { grep -s '^nameserver' /run/systemd/resolve/resolv.conf || true; }

# Les contrôleurs annoncent souvent une précision que ces clients refusent d'origine.
ntl_domain_time() {
    local file
    ntl_identity_time_servers "${NTL_DOM[server]:-${NTL_DOM[domain]}}"
    for file in /etc/chrony/chrony.conf /etc/chrony.conf; do if [ -f "$file" ]; then ntl_value "$file" '' maxdistance 'maxdistance 16.0'; fi; done
    if [ -e /etc/systemd/timesyncd.conf.d/90-ntlike.conf ]; then ntl_value /etc/systemd/timesyncd.conf.d/90-ntlike.conf Time RootDistanceMaxSec RootDistanceMaxSec=30; fi
}

# ntl_domain_clock : au-delà d'une minute d'écart, prend l'heure d'un contrôleur (attribut currentTime, lisible sans compte) ; Kerberos
# refuse plus de cinq minutes.
ntl_domain_clock() {
    local host=${NTL_DOM[server]:-${NTL_DOM[domain]}} text now
    ntl_live || return 0
    if ntl_domain_is directory freeIpa; then now=$(ntl_ipa_now); ntl_domain_clock_set "$now"; return 0; fi
    # Le contrôleur garde la liaison ouverte : la lecture s'arrête d'elle-même.
    # shellcheck disable=SC2016
    text=$(timeout 10 bash -c 'exec 3<>"/dev/tcp/$1/389" &&
        printf "\x30\x32\x02\x01\x01\x63\x2d\x04\x00\x0a\x01\x00\x0a\x01\x00\x02\x01\x00\x02\x01\x00\x01\x01\x00\x87\x0bobjectClass\x30\x0d\x04\x0bcurrentTime" >&3 &&
        { timeout 2 cat <&3 || true; }' _ "$host" 2>/dev/null | tr -c '0-9Z.' '\n' | sed -nE 's/^([0-9]{14})\.0Z.*/\1/p') || return 0
    [ -n "$text" ] || return 0
    now=$(date -u -d "${text:0:8} ${text:8:2}:${text:10:2}:${text:12:2}" +%s) || return 0
    ntl_domain_clock_set "$now"
}

# ntl_domain_clock_set SECONDES
ntl_domain_clock_set() {
    local now=$1 gap
    [ -n "$now" ] || return 0
    gap=$((now - $(date +%s)))
    if [ "${gap#-}" -lt 60 ]; then return 0; fi
    echo "Horloge corrigée de $gap s"
    date -u -s "@$now" >/dev/null || ntl_warn "Horloge décalée de $gap s"
}

# ---- Jonction

# ntl_domain_host : nom de l'ordinateur dans l'annuaire, complet et court ; /etc/hosts le connaît.
ntl_domain_host() {
    local name='' pattern=${NTL_DOM[host]:-}
    case $NTL_MOMENT in
        image) name=$(ntl_identity_name "$pattern") ;;
        install) if [ -n "${NTL_HOST:-}" ] || [[ $pattern == *'{'* ]]; then ntl_identity_host_token "$pattern"; fi ;;
        *) name=$(uname -n) ;;
    esac
    if [ -z "$name" ]; then name=$(tr -d '[:space:]' </etc/hostname) || name=''; fi
    case ${name%%.*} in '' | localhost | '(none)') ntl_fail "Nom de l'ordinateur à choisir : le système n'en a pas." ;; esac
    NTL_DOM[short_host]=${name%%.*}
    if [[ $name == *.* ]]; then NTL_DOM[fqdn]=$name; else NTL_DOM[fqdn]=$name.${NTL_DOM[domain]}; fi
    NTL_DOM[fqdn]=${NTL_DOM[fqdn],,}
    name=${name%%.*} name=${name:0:15}
    while [[ $name == *- ]]; do name=${name%-}; done
    NTL_DOM[computer]=${name^^}
    ntl_value /etc/hosts '' 127.0.1.1 "127.0.1.1"$'\t'"${NTL_DOM[fqdn]} ${NTL_DOM[short_host]}"
}

# L'ordinateur a déjà ses clés.
ntl_domain_joined() { [ -s /etc/krb5.keytab ]; }

# ntl_domain_find : le domaine répond ; retient son nom court.
ntl_domain_find() {
    local text='' name
    if ntl_domain_is directory freeIpa; then ntl_ipa_find; return; fi
    if command -v adcli >/dev/null; then text=$(LC_ALL=C adcli info ${NTL_DOM[server]:+--domain-controller="${NTL_DOM[server]}"} "${NTL_DOM[domain]}" 2>&1) || { printf '%s\n' "$text"; return 1; }
    elif command -v net >/dev/null; then text=$(LC_ALL=C net ads lookup --configfile=/dev/null -S "${NTL_DOM[server]:-${NTL_DOM[domain]}}" 2>&1) || { printf '%s\n' "$text"; return 1; }
    else ntl_fail "Ni adcli ni net dans ce système : jonction impossible."; fi
    name=$(sed -nE 's/^(domain-short = |Pre-Win2k Domain:[[:space:]]*)([^[:space:]]+).*/\2/p' <<<"$text" | sed -n 1p)
    [ -n "${NTL_DOM[netbios]:-}" ] || NTL_DOM[netbios]=$name
}

# ntl_domain_wait ESSAIS SECONDES : attend un contrôleur du domaine.
ntl_domain_wait() {
    local try
    ntl_network_wait || true
    for ((try = 1; ; try++)); do
        if ntl_domain_find; then return 0; fi
        [ "$try" -lt "$1" ] || return 1
        sleep "$2"
    done
}

# ntl_domain_refusal FICHIER : raison d'un échec qui ne changera pas en recommençant ; échoue si la suite peut réussir.
ntl_domain_refusal() {
    if ntl_domain_is directory freeIpa; then ntl_ipa_refusal "$1"; return; fi
    case $(LC_ALL=C tr '\n' ' ' <"$1") in
        *'Preauthentication failed'* | *'LOGON_FAILURE'* | *'WRONG_PASSWORD'* | *'password is not correct'*) echo 'mot de passe refusé' ;;
        *'not found in Kerberos database'* | *'NO_SUCH_USER'*) echo "compte inconnu du domaine" ;;
        *'credentials have been revoked'* | *'ACCOUNT_DISABLED'* | *'ACCOUNT_LOCKED_OUT'*) echo 'compte désactivé ou verrouillé' ;;
        *'Password has expired'* | *'PASSWORD_EXPIRED'* | *'PASSWORD_MUST_CHANGE'*) echo 'mot de passe expiré' ;;
        *'nsufficient access'* | *'nsufficient permissions'* | *'ACCESS_DENIED'* | *'Access denied'*) echo "droits insuffisants dans l'annuaire" ;;
        *"organizational unit doesn't exist"* | *'organizational unit does not exist'* | *'OBJECT_PATH_NOT_FOUND'* | *'No such object'*) echo "unité d'organisation introuvable" ;;
        *) return 1 ;;
    esac
}

# ntl_domain_reason FICHIER : dernière ligne utile d'un échec.
ntl_domain_reason() {
    local noise='^( \*|$)'
    if ntl_domain_is directory freeIpa; then noise+='|^(This program will set up|Version |Installation failed|Disabling client|nscd |nslcd |Client uninstall|The ipa-client-install command|Unconfigured|Restoring )'; fi
    if grep -q 'No credentials were supplied' "$1"; then echo 'fichier de clés refusé, ou serveur Kerberos injoignable'; return 0; fi
    grep -vE "$noise" "$1" | tail -n 1
}

# ntl_domain_start join|renew|check : au poste lui-même, ou à la construction (join) pour un nom fixe.
ntl_domain_start() {
    local mode=$1 try log refusal='' resolv='' servers=''
    ntl_domain_host
    if [ "$NTL_MOMENT" != image ]; then
        ntl_domain_dns
        # L'installeur a pu réécrire ces fichiers après la construction.
        ntl_domain_multicast
        if ntl_domain_is local && [ -f /etc/resolv.conf ] && [ ! -L /etc/resolv.conf ] && grep -q '^nameserver 127\.0\.0\.53' /etc/resolv.conf; then servers=$(ntl_domain_received); fi
    elif [ "${#NTL_DOM_DNS[@]}" -gt 0 ]; then servers=$(printf 'nameserver %s\n' "${NTL_DOM_DNS[@]}")
    fi
    if [ -n "$servers" ]; then
        # Le nom d'un contrôleur est demandé à ces serveurs, le temps de l'étape.
        resolv=$(mktemp)
        cat /etc/resolv.conf >"$resolv" 2>/dev/null || true
        { printf '%s\n' "$servers"; cat "$resolv"; } >/etc/resolv.conf
    fi
    if [ "$mode" != join ]; then
        # Le poste a ses clés : sans contrôleur, il attendra celui-ci tout seul.
        if ntl_domain_wait 3 10; then
            ntl_domain_clock
            if ntl_domain_is client winbind; then ntl_domain_winbind; fi
            [ "$mode" != renew ] || ntl_domain_renew || ntl_warn "Mot de passe de l'ordinateur non renouvelé."
        else
            ntl_warn "Aucun contrôleur ne répond : ${NTL_DOM[domain]}"
        fi
    else
        ntl_domain_wait "${NTL_DOM[retries]}" "${NTL_DOM[delay]}" || ntl_fail "Aucun contrôleur ne répond : ${NTL_DOM[domain]}"
        ntl_domain_clock
        if ntl_domain_is client winbind; then ntl_domain_winbind; fi
        log=$(mktemp)
        for ((try = 1; ; try++)); do
            if ntl_domain_enroll >"$log" 2>&1; then cat "$log"; break; fi
            cat "$log"
            if refusal=$(ntl_domain_refusal "$log"); then break; fi
            refusal=''
            if [ "$try" -ge "${NTL_DOM[retries]}" ]; then refusal=$(ntl_domain_reason "$log"); break; fi
            sleep "${NTL_DOM[delay]}"
        done
        rm -f -- "$log"
    fi
    if [ -n "$resolv" ]; then cat "$resolv" >/etc/resolv.conf; rm -f -- "$resolv"; fi
    [ -z "$refusal" ] || ntl_fail "Jonction refusée : $refusal"
    ntl_domain_open
}

# Une tentative.
ntl_domain_enroll() {
    local options=() configuration='' text code=0
    if ntl_domain_is directory freeIpa; then ntl_ipa_enroll; return; fi
    if ntl_domain_is method oneTimePassword; then ntl_domain_once; return; fi
    if ntl_domain_is client winbind || ! command -v adcli >/dev/null; then
        # Sous SSSD, net a sa propre configuration : smb.conf reste celui de l'image.
        if ! ntl_domain_is client winbind; then
            configuration=$(mktemp)
            printf '[global]\nsecurity = ads\nrealm = %s\nworkgroup = %s\nkerberos method = secrets and keytab\n' "${NTL_DOM[realm]}" "${NTL_DOM[netbios]}" >"$configuration"
            options+=("--configfile=$configuration")
        fi
        [ -z "${NTL_DOM[server]:-}" ] || options+=(-S "${NTL_DOM[server]}")
        options+=(-U "${NTL_DOM[account]}" dnshostname="${NTL_DOM[fqdn]}")
        [ -z "${NTL_DOM[path]:-}" ] || options+=(createcomputer="${NTL_DOM[path]}")
        if ! ntl_domain_is dynamicDns; then options+=(--no-dns-updates); fi
        text=$(ntl_domain_net "${options[@]}" osName="$(ntl_domain_system NAME)" osVer="$(ntl_domain_system VERSION_ID)" 2>&1) || code=$?
        printf '%s\n' "$text"
        # Un compte qui a le seul droit de créer des ordinateurs n'écrit pas le nom du système dans l'annuaire.
        if [ "$code" -ne 0 ] && [[ $text == *'os attributes'* ]]; then code=0; ntl_domain_net "${options[@]}" || code=$?; fi
        [ -z "$configuration" ] || rm -f -- "$configuration"
        return "$code"
    fi
    [ -z "${NTL_DOM[unit]:-}" ] || options+=(--domain-ou="${NTL_DOM[unit]}")
    # shellcheck disable=SC2153
    printf '%s' "$PASSWORD" | ntl_domain_adcli join --login-type=user --login-user="${NTL_DOM[account]}" --stdin-password "${options[@]}"
}

# ntl_domain_net ARGUMENT… : net relit le mot de passe à chaque connexion, dans le descripteur nommé par PASSWD_FD.
ntl_domain_net() {
    PASSWD_FD=3 LC_ALL=C net ads join "$@" "${NTL_DOM_JOIN[@]}" 3< <(while printf '%s\n' "$PASSWORD"; do :; done 2>/dev/null)
}

ntl_domain_system() { sed -nE "s/^$1=\"?([^\"]*)\"?\$/\1/p" /etc/os-release | sed -n 1p; }

# ntl_domain_adcli join|update ARGUMENT…
ntl_domain_adcli() {
    local verb=$1 options=()
    shift
    [ -z "${NTL_DOM[server]:-}" ] || options+=(--domain-controller="${NTL_DOM[server]}")
    if ntl_domain_is client winbind; then options+=(--add-samba-data --samba-data-tool="$(command -v net)"); fi
    LC_ALL=C adcli "$verb" --verbose --domain="${NTL_DOM[domain]}" --host-fqdn="${NTL_DOM[fqdn]}" --computer-name="${NTL_DOM[computer]}" \
        --os-name="$(ntl_domain_system NAME)" --os-version="$(ntl_domain_system VERSION_ID)" "${options[@]}" "$@" "${NTL_DOM_JOIN[@]}"
}

# Mot de passe à usage unique : il devient une clé, que le poste remplace aussitôt par la sienne. adcli ne le lirait que sur sa ligne de
# commande. Vide : celui d'un compte réinitialisé, le nom de l'ordinateur en minuscules.
ntl_domain_once() {
    local password=${PASSWORD:-} principal="${NTL_DOM[computer]}\$@${NTL_DOM[realm]}" type code=0
    [ -n "$password" ] || password=${NTL_DOM[computer],,}
    if ! command -v ktutil >/dev/null; then echo 'ktutil absent : mot de passe à usage unique impossible'; return 1; fi
    # Jonction reprise après une coupure : le poste a déjà ses clés, et ce mot de passe ne vaut plus rien.
    ntl_domain_known || code=$?
    case $code in 0) ntl_domain_renew; return ;; 2) return 1 ;; esac
    rm -f -- /etc/krb5.keytab
    {
        for type in aes256-cts-hmac-sha1-96 aes128-cts-hmac-sha1-96; do
            printf 'addent -password -p %s -k 1 -e %s -s %s\n%s\n' "$principal" "$type" "${NTL_DOM[realm]}host${NTL_DOM[computer],,}.${NTL_DOM[domain],,}" "$password"
        done
        printf 'wkt /etc/krb5.keytab\nquit\n'
    } | LC_ALL=C ktutil >/dev/null
    chmod 0600 /etc/krb5.keytab
    if ntl_domain_renew; then return 0; fi
    code=0; ntl_domain_known || code=$?
    [ "$code" -ne 1 ] || rm -f -- /etc/krb5.keytab
    return 1
}

# Les clés du poste ouvrent-elles une session de l'ordinateur ? 1 : absentes ou refusées, 2 : le contrôleur n'a pas répondu.
ntl_domain_known() {
    local principal="${NTL_DOM[computer]}\$@${NTL_DOM[realm]}" cache answer code=0
    ntl_domain_joined && command -v kinit >/dev/null && LC_ALL=C klist -k /etc/krb5.keytab 2>/dev/null | grep -F -- " $principal" >/dev/null || return 1
    cache=$(mktemp)
    answer=$(KRB5CCNAME=$cache LC_ALL=C kinit -k "$principal" 2>&1) || code=$?
    rm -f -- "$cache"
    if [ "$code" -eq 0 ]; then return 0; fi
    if grep -E 'Cannot (contact|find|resolve)|Clock skew|unavailable|timed out' <<<"$answer"; then return 2; fi
    return 1
}

# Nouveau mot de passe de l'ordinateur : celui que l'image portait ne vaut plus rien.
ntl_domain_renew() {
    if ntl_domain_is directory freeIpa; then ntl_ipa_renew; return; fi
    if ! command -v adcli >/dev/null; then
        KRB5CCNAME=$(mktemp) LC_ALL=C bash -c 'kinit -k "$1"; code=$?; rm -f -- "$KRB5CCNAME"; exit $code' _ "${NTL_DOM[computer]}\$@${NTL_DOM[realm]}" || return 1
        ntl_warn "adcli absent : le mot de passe de l'ordinateur reste celui de l'image."
        return 0
    fi
    ntl_domain_adcli update --computer-password-lifetime=0
}

# ntl_domain_keytab : pose les clés de l'ordinateur reçues avec l'image.
ntl_domain_keytab() {
    if [ -n "${KEYTAB:-}" ]; then
        (umask 077; printf '%s' "$KEYTAB" | base64 -d >/etc/krb5.keytab)
        chmod 0600 /etc/krb5.keytab
    fi
    if ntl_domain_is client winbind && [ -n "${JOINFILE:-}" ]; then
        # Le fichier de djoin porte aussi l'identifiant du domaine, que winbind demande. Sans contrôleur ici : les clés sont déjà posées.
        (umask 077; code=0; folder=$(mktemp -d)
            printf '%s' "$JOINFILE" | base64 -d >"$folder/join"
            sed 's/^\( *kerberos method = \).*/\1secrets only/' /etc/samba/smb.conf >"$folder/smb.conf"
            LC_ALL=C net offlinejoin requestodj --configfile="$folder/smb.conf" loadfile="$folder/join" || code=$?
            rm -rf -- "$folder"; exit "$code") || ntl_fail 'Fichier de jonction refusé par Samba.'
    fi
    systemctl enable "$(ntl_domain_service).service" || ntl_warn "Client du domaine absent de ce système : $(ntl_domain_service)"
}

# Clés en place : le client du domaine démarre, maintenant et à chaque démarrage.
ntl_domain_open() {
    local service account try
    service=$(ntl_domain_service)
    if ntl_domain_is directory freeIpa; then ntl_ipa_settings
    elif ntl_domain_is client winbind; then ntl_domain_winbind; ntl_domain_sudo
    else
        ntl_domain_put ad_hostname "${NTL_DOM[fqdn]}"
        ntl_domain_lines /etc/sssd/sssd.conf "domain/${NTL_DOM[domain]}"
    fi
    if [ -e /etc/krb5.keytab ]; then
        chmod 0600 /etc/krb5.keytab
        if command -v restorecon >/dev/null; then restorecon /etc/krb5.keytab /etc/krb5.conf 2>/dev/null || true; fi
    fi
    systemctl enable "$service.service"
    ntl_live || return 0
    systemctl restart "$service.service" || { ntl_warn "Service en échec : $service"; return 0; }
    account=${NTL_DOM[account]:-}
    if [ -z "$account" ] || [[ $account == *@* ]]; then return 0; fi
    account=$(ntl_domain_name "user:$account")
    for ((try = 0; try < 15; try++)); do
        if getent passwd "$account" >/dev/null; then echo "Domaine joint : $account trouvé"; return 0; fi
        sleep 2
    done
    ntl_warn "Domaine joint, mais $account reste introuvable."
}
