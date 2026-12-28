# Annuaire LDAP : comptes lus par SSSD, sans jonction. PASSWORD : mot de passe du compte de lecture, secret de l'étape.
#
# Clés de ntl_domain propres à LDAP : name=SECTION uri=ADRESSES base=DN schema=rfc2307|rfc2307bis|ad startTls=1 trust=1 bind=DN
#   signIn=ldap|krb5 filter=FILTRE authority=ENTRÉE sudo=1 ssh=1 ; server= et realm= : ceux de Kerberos.

ntl_ldap_packages() {
    local wanted=() optional=()
    case $NTL_FAMILY in
        debian)
            wanted=(sssd-ldap sssd-tools libnss-sss libpam-sss)
            if ntl_domain_is signIn krb5; then wanted+=(sssd-krb5 krb5-user); fi
            if ntl_domain_is sudo; then wanted+=(libsss-sudo); fi ;;
        redhat)
            wanted=(sssd-ldap sssd-tools authselect)
            if ntl_domain_is signIn krb5; then wanted+=(sssd-krb5 krb5-workstation); fi
            if ntl_domain_is sudo; then wanted+=(libsss_sudo); fi
            if ntl_domain_is homes; then wanted+=(oddjob oddjob-mkhomedir); fi ;;
        suse)
            wanted=(sssd sssd-ldap sssd-tools pam-config)
            if ntl_domain_is signIn krb5; then wanted+=(sssd-krb5 krb5-client); fi
            if ntl_domain_is sudo; then optional+=(libsss_sudo sudo-plugin-sssd); fi ;;
        arch)
            wanted=(sssd)
            if ntl_domain_is signIn krb5; then wanted+=(krb5); fi ;;
        *) ntl_fail 'Gestionnaire de paquets inconnu.' ;;
    esac
    ntl_domain_missing "${wanted[@]}" -- "${optional[@]}"
}

# ntl_ldap_configure : tout est écrit d'avance, et SSSD démarre avec le système.
ntl_ldap_configure() {
    if ntl_domain_is signIn krb5; then ntl_domain_kerberos; fi
    ntl_ldap_sssd
    if [ ! -e /usr/lib/systemd/system/sssd.service ] && [ ! -e /lib/systemd/system/sssd.service ]; then ntl_warn 'Client du domaine absent de ce système : sssd'; fi
    ntl_domain_pam
    ntl_domain_sudo
    if ntl_domain_is sudo; then ntl_domain_sudo_rules; fi
    if ntl_domain_is ssh; then ntl_ldap_ssh; fi
    ntl_domain_dns
    [ -z "${NTL_DOM[domain]:-}" ] || ntl_domain_multicast
    systemctl enable sssd.service 2>/dev/null || true
}

ntl_ldap_sssd() {
    local file=/etc/sssd/sssd.conf name=${NTL_DOM[name]} services='nss, pam' authority='' users groups base
    mkdir -p /etc/sssd
    [ -e "$file" ] || (umask 077; : >"$file")
    ntl_value "$file" sssd domains "domains = $name"
    if ntl_domain_is sudo; then services+=', sudo'; fi
    if ntl_domain_is ssh; then services+=', ssh'; fi
    # Debian et Ubuntu démarrent chaque service à la demande ; ailleurs, sssd les démarre lui-même.
    if [ -z "$(find /etc/systemd/system -name sssd-nss.socket -print -quit 2>/dev/null)" ]; then
        ntl_value "$file" sssd services "services = $services"
    fi
    if [ -n "${NTL_DOM[authority]:-}" ]; then authority=$(ntl_domain_authority)
    else
        for base in /etc/ssl/certs/ca-certificates.crt /etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem /etc/pki/tls/certs/ca-bundle.crt /etc/ssl/ca-bundle.pem; do
            if [ -e "$base" ]; then authority=$base; break; fi
        done
    fi
    ntl_domain_put id_provider ldap
    ntl_domain_put auth_provider "${NTL_DOM[signIn]}"
    ntl_domain_put chpass_provider "${NTL_DOM[signIn]}"
    ntl_domain_put sudo_provider "$(ntl_domain_bool sudo ldap none)"
    ntl_domain_put autofs_provider none
    ntl_domain_put ldap_uri "${NTL_DOM[uri]}"
    ntl_domain_put dns_discovery_domain "${NTL_DOM[domain]:-}"
    ntl_domain_put ldap_search_base "${NTL_DOM[base]}"
    ntl_domain_put ldap_schema "${NTL_DOM[schema]}"
    ntl_domain_put ldap_id_use_start_tls "$(ntl_domain_bool startTls True False)"
    ntl_domain_put ldap_tls_reqcert "$(ntl_domain_bool trust demand never)"
    ntl_domain_put ldap_tls_cacert "$authority"
    ntl_domain_put ldap_default_bind_dn "${NTL_DOM[bind]:-}"
    ntl_domain_put ldap_default_authtok_type "${PASSWORD:+password}"
    ntl_domain_put ldap_default_authtok "${PASSWORD:-}"
    if ntl_domain_is schema ad; then
        ntl_domain_put ldap_id_mapping "$(ntl_domain_bool directoryIds False True)"
        ntl_domain_put ldap_referrals False
    fi
    if ntl_domain_is ssh; then ntl_domain_put ldap_user_ssh_public_key sshPublicKey; fi
    ntl_domain_put krb5_realm "$(if ntl_domain_is signIn krb5; then printf '%s' "${NTL_DOM[realm]}"; fi)"
    ntl_domain_put krb5_server "${NTL_DOM[server]:-}"
    ntl_domain_put krb5_store_password_if_offline "$(if ntl_domain_is signIn krb5; then ntl_domain_bool offline True False; fi)"
    ntl_domain_put use_fully_qualified_names "$(ntl_domain_bool short False True)"
    ntl_domain_put cache_credentials "$(ntl_domain_bool offline True False)"
    ntl_domain_put fallback_homedir "$(ntl_domain_bool short /home/%u /home/%u@%d)"
    ntl_domain_put default_shell /bin/bash
    ntl_domain_put override_homedir "${NTL_DOM[home]:-}"
    ntl_domain_put override_shell "${NTL_DOM[shell]:-}"
    users=$(ntl_domain_names user "${NTL_DOM_ALLOW[@]}") groups=$(ntl_domain_names group "${NTL_DOM_ALLOW[@]}")
    ntl_domain_put access_provider "$(if [ -n "$users$groups" ]; then echo simple; elif [ -n "${NTL_DOM[filter]:-}" ]; then echo ldap; else echo permit; fi)"
    ntl_domain_put simple_allow_users "$users"
    ntl_domain_put simple_allow_groups "$groups"
    ntl_domain_put ldap_access_filter "${NTL_DOM[filter]:-}"
    ntl_domain_lines "$file" "domain/$name"
    ntl_domain_private "$file"
}

# Clés publiques de l'annuaire (attribut sshPublicKey), demandées par sshd à SSSD.
ntl_ldap_ssh() {
    [ -x /usr/bin/sss_ssh_authorizedkeys ] || return 0
    [ -e /usr/sbin/sshd ] || [ -e /usr/bin/sshd ] || return 0
    ntl_setting_key /etc/ssh/sshd_config.d/20-ntlike-domain.conf '' AuthorizedKeysCommand 'AuthorizedKeysCommand /usr/bin/sss_ssh_authorizedkeys'
    ntl_setting_key /etc/ssh/sshd_config.d/20-ntlike-domain.conf '' AuthorizedKeysCommandUser 'AuthorizedKeysCommandUser nobody'
}

# ntl_ldap_start : au poste lui-même, les serveurs DNS que l'installeur a pu réécrire.
ntl_ldap_start() {
    ntl_domain_dns
    [ -z "${NTL_DOM[domain]:-}" ] || ntl_domain_multicast
    systemctl enable sssd.service
    if ntl_live; then systemctl restart sssd.service || ntl_warn 'Service en échec : sssd'; fi
}
