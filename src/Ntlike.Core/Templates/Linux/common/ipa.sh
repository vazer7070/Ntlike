# FreeIPA : inscription par ipa-client-install, qui écrit lui-même Kerberos, SSSD et SSH.
#
# Clés de ntl_domain propres à FreeIPA : directory=freeIpa force=1 sudo=1 ssh=1 automount=EMPLACEMENT authority=ENTRÉE.
# PASSWORD : mot de passe du compte, ou à usage unique ; KEYTAB : clés de l'ordinateur, en base64. Ce sont des secrets de l'étape.

declare -gA NTL_DOM

ntl_ipa_packages() {
    local wanted=() optional=()
    case $NTL_FAMILY:$NTL_ID in
        debian:*)
            wanted=(freeipa-client sssd-tools)
            if ntl_domain_is sudo; then wanted+=(libsss-sudo); fi
            if ntl_domain_is dynamicDns; then optional+=(bind9-dnsutils); fi
            if [ -n "${NTL_DOM[automount]:-}" ]; then wanted+=(autofs nfs-common); fi ;;
        redhat:* | suse:*)
            wanted=(ipa-client sssd-tools)
            case $NTL_FAMILY:$NTL_ID in suse:* | redhat:fedora) wanted=(freeipa-client sssd-tools) ;; esac
            if ntl_domain_is homes && [ "$NTL_FAMILY" = redhat ]; then wanted+=(oddjob oddjob-mkhomedir); fi
            if ntl_domain_is sudo; then optional+=(libsss_sudo); fi
            if [ -n "${NTL_DOM[automount]:-}" ]; then wanted+=(autofs); fi ;;
        arch:*) ntl_warn "Arch Linux n'a pas de client FreeIPA dans ses dépôts."; return 0 ;;
        *) ntl_fail 'Gestionnaire de paquets inconnu.' ;;
    esac
    ntl_domain_missing "${wanted[@]}" -- "${optional[@]}"
}

# ntl_ipa_configure : ce que l'inscription n'écrit pas ; SSSD reste arrêté jusqu'à elle.
ntl_ipa_configure() {
    if ! command -v ipa-client-install >/dev/null; then ntl_warn 'Client FreeIPA absent de ce système : ipa-client-install'; fi
    [ -z "${NTL_DOM[authority]:-}" ] || ntl_domain_authority >/dev/null
    ntl_domain_pam
    ntl_domain_sudo
    if ntl_domain_is sudo; then ntl_domain_sudo_rules; fi
    ntl_domain_dns
    ntl_domain_multicast
    # sssd démarre lui-même le service « pac » de FreeIPA : le « socket » serait en échec à chaque démarrage.
    if [ -n "$(find /etc/systemd/system -name sssd-pac.socket -print -quit 2>/dev/null)" ]; then systemctl disable sssd-pac.socket; fi
    systemctl disable sssd.service 2>/dev/null || true
}

# Python du client FreeIPA, qui a ses modules.
ntl_ipa_python() { sed -n '1s/^#! *\([^ ]*\).*/\1/p' "$(command -v ipa-client-install)"; }

# ntl_ipa_records NOM : serveurs d'un enregistrement SRV, du préféré au dernier.
ntl_ipa_records() {
    timeout 20 "$(ntl_ipa_python)" -I -c 'import sys
import dns.exception
import dns.resolver
try:
    records = getattr(dns.resolver, "resolve", None) or dns.resolver.query
    for record in sorted(records(sys.argv[1], "SRV"), key=lambda r: (r.priority, -r.weight)):
        print(record.target.to_text().rstrip("."))
except dns.exception.DNSException:
    pass' "$1" || true
}

# ntl_ipa_find : un serveur répond ; retient son nom.
ntl_ipa_find() {
    local host hosts=("${NTL_DOM[server]:-}")
    command -v ipa-client-install >/dev/null || ntl_fail 'Client FreeIPA absent de ce système : ipa-client-install'
    if [ -z "${hosts[0]}" ]; then mapfile -t hosts < <(ntl_ipa_records "_ldap._tcp.${NTL_DOM[domain]}"); fi
    if [ "${#hosts[@]}" -eq 0 ]; then echo "Aucun serveur annoncé par le DNS : ${NTL_DOM[domain]}"; return 1; fi
    for host in "${hosts[@]}"; do
        # shellcheck disable=SC2016
        if timeout 10 bash -c ': 3<>"/dev/tcp/$1/443"' _ "$host" 2>/dev/null; then NTL_DOM[found]=$host; return 0; fi
        echo "Pas de réponse : $host"
    done
    return 1
}

# ntl_ipa_now : heure du serveur, celle de ses réponses HTTP.
ntl_ipa_now() {
    local text
    # shellcheck disable=SC2016
    text=$(timeout 10 bash -c 'exec 3<>"/dev/tcp/$1/80" && printf "HEAD / HTTP/1.0\r\nHost: %s\r\n\r\n" "$1" >&3 && { timeout 5 cat <&3 || true; }' _ "${NTL_DOM[found]}" 2>/dev/null |
        tr -d '\r' | sed -n 's/^[Dd]ate: *//p') || return 0
    [ -z "$text" ] || date -u -d "$text" +%s 2>/dev/null || true
}

# Enveloppe d'ipa-client-install. Le nom de l'ordinateur reste celui du preset. Le mot de passe à usage unique, qu'il ne prend que sur sa
# ligne de commande et passe de même à ipa-join et à ipa-getkeytab, est lu sur l'entrée standard ; la jonction se fait alors ici : liaison
# LDAP chiffrée de l'ordinateur, demande d'inscription, puis ipa-getkeytab, qui le relit sur son entrée.
NTL_IPA_CLIENT='import os
import socket
import sys

# Pendant la construction, le noyau a le nom de la machine qui construit, et ces modules le cherchent dans le DNS.
name = os.environ.pop("NTL_FQDN")
socket.gethostname = lambda: name

from types import SimpleNamespace
from ipaclient.install import client, ipa_client_install
from ipaplatform.tasks import tasks

once = os.environ.pop("NTL_ONCE", "") == "1"
secret = sys.stdin.readline().rstrip("\n") if once else None
run = client.run

def join(args, **options):
    if not once or "-w" not in args or not args[0].endswith("ipa-join"):
        return run(args, **options)
    import ldap
    from ldap.extop import ExtendedRequest
    server, base, host, keytab = (args[args.index(name) + 1] for name in ("-s", "-b", "-h", "-k"))
    computer = "fqdn=%s,cn=computers,cn=accounts,%s" % (host, base)
    failed = 14
    try:
        link = ldap.initialize("ldap://" + server)
        link.set_option(ldap.OPT_NETWORK_TIMEOUT, 20)
        link.set_option(ldap.OPT_X_TLS_CACERTFILE, "/etc/ipa/ca.crt")
        link.set_option(ldap.OPT_X_TLS_REQUIRE_CERT, ldap.OPT_X_TLS_DEMAND)
        link.set_option(ldap.OPT_X_TLS_NEWCTX, 0)
        link.start_tls_s()
        link.simple_bind_s(computer, secret)
        failed = 13
        principal = link.extop_s(ExtendedRequest("2.16.840.1.113730.3.8.10.3", host.encode()))[1]
        link.unbind_s()
    except (ldap.INVALID_CREDENTIALS, ldap.INAPPROPRIATE_AUTH):
        return SimpleNamespace(returncode=15, error_output="Incorrect password.")
    except ldap.LDAPError as error:
        return SimpleNamespace(returncode=failed, error_output=str(error))
    return run(["/usr/sbin/ipa-getkeytab", "-s", server, "-p", principal.decode().rstrip("\0"), "-k", keytab, "-D", computer, "-W"],
               stdin=secret + "\n", raiseonerr=False, capture_error=True, nolog=(secret,), env=options.get("env"))

client.run = join
tasks.set_hostname = lambda name: None
# Sans ce choix, il ajouterait tout de même au DNS un ordinateur qui y manque.
if os.environ.pop("NTL_DNS", "") != "1":
    client.update_dns = lambda *args, **options: None
sys.argv = ["ipa-client-install"] + sys.argv[1:] + (["--password=" + secret] if once else [])
ipa_client_install.run()'

NTL_IPA_AUTOMOUNT='import os
import socket
import sys

name = os.environ.pop("NTL_FQDN")
socket.gethostname = lambda: name

from ipaclient.install.ipa_client_automount import main

sys.argv[0] = "ipa-client-automount"
main()'

# Une tentative.
ntl_ipa_enroll() {
    local options=() once='' dns='' secret=${PASSWORD:-} folder code=0
    # Il laisse dans son dossier temporaire un ticket de l'ordinateur.
    folder=$(mktemp -d)
    options=(--unattended --no-ntp "--domain=${NTL_DOM[domain]}" "--hostname=${NTL_DOM[fqdn]}")
    [ -z "${NTL_DOM[server]:-}" ] || options+=("--server=${NTL_DOM[server]}")
    [ -z "${NTL_DOM[realm]:-}" ] || options+=("--realm=${NTL_DOM[realm]}")
    [ -z "${NTL_DOM[authority]:-}" ] || options+=("--ca-cert-file=$(ntl_domain_authority_file)")
    if ntl_domain_is homes; then options+=(--mkhomedir); fi
    # Hors du poste lui-même, l'adresse serait celle de la machine qui construit : SSSD l'écrira dans le DNS au premier démarrage.
    if ntl_domain_is dynamicDns && ntl_live; then dns=1 options+=(--enable-dns-updates); fi
    if ! ntl_domain_is sudo; then options+=(--no-sudo); fi
    if ! ntl_domain_is ssh; then options+=(--no-ssh --no-sshd --no-dns-sshfp); fi
    if ! ntl_domain_is offline; then options+=(--no-krb5-offline-passwords); fi
    if ntl_domain_is force && ! ntl_domain_is method keytab; then options+=(--force-join); fi
    case ${NTL_DOM[method]} in
        account) options+=("--principal=${NTL_DOM[account]}") ;;
        oneTimePassword) once=1 ;;
        keytab)
            printf '%s' "$KEYTAB" | base64 -d >"$folder/keytab"
            options+=("--keytab=$folder/keytab") secret='' ;;
    esac
    # Le profil d'authselect est remplacé : ses options reviennent ensuite.
    if command -v authselect >/dev/null; then NTL_DOM[features]=$(authselect current --raw 2>/dev/null | tr ' ' '\n' | sed 1d) || true; fi
    printf '%s\n' "$secret" | TMPDIR=$folder NTL_ONCE=$once NTL_DNS=$dns NTL_FQDN=${NTL_DOM[fqdn]} LC_ALL=C.UTF-8 "$(ntl_ipa_python)" -I -c "$NTL_IPA_CLIENT" "${options[@]}" "${NTL_DOM_JOIN[@]}" || code=$?
    rm -rf -- "$folder"
    [ "$code" -eq 3 ] || return "$code"
    # Reprise après une coupure : le poste est inscrit, ou l'a été à moitié.
    if ntl_ipa_known; then return 0; fi
    ipa-client-install --uninstall --unattended || true
    return 1
}

# ntl_ipa_refusal FICHIER : raison d'un échec qui ne changera pas en recommençant ; échoue si la suite peut réussir.
ntl_ipa_refusal() {
    case $(LC_ALL=C tr '\n' ' ' <"$1") in
        *'Incorrect password.'*) echo 'mot de passe à usage unique refusé' ;;
        *'Host is already joined'* | *'already enrolled'*) echo 'poste déjà inscrit' ;;
        *'Password incorrect'* | *'Preauthentication failed'*) if ntl_domain_is method keytab; then echo 'fichier de clés refusé'; else echo 'mot de passe refusé'; fi ;;
        *'not found in Kerberos database'*) echo 'compte inconnu du domaine' ;;
        *'credentials have been revoked'*) echo 'compte désactivé ou verrouillé' ;;
        *'Password has expired'* | *'Password change required'*) echo 'mot de passe expiré' ;;
        *'nsufficient access'* | *'nsufficient privilege'* | *'No permission to join'*) echo "droits insuffisants dans l'annuaire" ;;
        *'provided realm name'*'does not match'*) echo 'domaine Kerberos différent' ;;
        *'certificate verify failed'*) echo 'certificat du serveur refusé' ;;
        *'nrecognized arguments'* | *'no such option'* | *'Usage: '*) echo 'arguments refusés par ipa-client-install' ;;
        *) return 1 ;;
    esac
}

# Les clés du poste ouvrent-elles une session de l'ordinateur ?
ntl_ipa_known() {
    local cache code=0
    ntl_domain_joined && command -v kinit >/dev/null || return 1
    cache=$(mktemp)
    KRB5CCNAME=FILE:$cache LC_ALL=C kinit -k "host/${NTL_DOM[fqdn]}" || code=$?
    rm -f -- "$cache"
    return "$code"
}

# Nouvelles clés de l'ordinateur : celles que l'image portait ne valent plus rien.
ntl_ipa_renew() {
    local folder code=0
    folder=$(mktemp -d)
    {
        export KRB5CCNAME=FILE:$folder/cache
        LC_ALL=C kinit -k "host/${NTL_DOM[fqdn]}" &&
            LC_ALL=C ipa-getkeytab -s "${NTL_DOM[found]}" -p "host/${NTL_DOM[fqdn]}" -k "$folder/keys" &&
            cat "$folder/keys" >/etc/krb5.keytab
    } || code=$?
    unset KRB5CCNAME
    rm -rf -- "$folder"
    return "$code"
}

# Dossiers montés à la demande. ipa-client-install le ferait, mais tairait un échec, et chercherait l'ordinateur sous le nom du noyau,
# qui est à la construction celui d'une autre machine.
ntl_ipa_automount() {
    local try code=0
    [ -n "${NTL_DOM[automount]:-}" ] && [ -n "${NTL_DOM[found]:-}" ] || return 0
    for try in 1 2 3; do
        if grep -q '^ipa_automount_location' /etc/sssd/sssd.conf; then return 0; fi
        code=0
        NTL_FQDN=${NTL_DOM[fqdn]} LC_ALL=C.UTF-8 "$(ntl_ipa_python)" -I -c "$NTL_IPA_AUTOMOUNT" --unattended "--server=${NTL_DOM[found]}" "--location=${NTL_DOM[automount]}" || code=$?
        [ "$code" -ne 0 ] || return 0
        [ "$try" -eq 3 ] || sleep 5
    done
    ntl_warn "Dossiers montés non réglés : ${NTL_DOM[automount]}"
}

# ntl_ipa_settings : choix du preset, dans les fichiers qu'ipa-client-install vient d'écrire.
ntl_ipa_settings() {
    local file=/etc/sssd/sssd.conf users groups servers=()
    [ -e "$file" ] || return 0
    ntl_ipa_automount
    NTL_DOM[domain]=$(sed -n 's/^domain *= *//p' /etc/ipa/default.conf | sed -n 1p)
    # Debian et Ubuntu démarrent chaque service à la demande : la liste du fichier les mettrait en échec.
    if [ -n "$(find /etc/systemd/system -name sssd-nss.socket -print -quit 2>/dev/null)" ]; then
        ntl_value "$file" sssd services
    fi
    ntl_domain_put use_fully_qualified_names "$(ntl_domain_bool short '' True)"
    ntl_domain_put cache_credentials "$(ntl_domain_bool offline True False)"
    ntl_domain_put dyndns_update "$(ntl_domain_bool dynamicDns True '')"
    ntl_domain_put override_homedir "${NTL_DOM[home]:-}"
    ntl_domain_put override_shell "${NTL_DOM[shell]:-}"
    users=$(ntl_domain_names user "${NTL_DOM_ALLOW[@]}") groups=$(ntl_domain_names group "${NTL_DOM_ALLOW[@]}")
    if [ -n "$users$groups" ]; then
        ntl_domain_put access_provider simple
        ntl_domain_put simple_allow_users "$users"
        ntl_domain_put simple_allow_groups "$groups"
    fi
    ntl_domain_lines "$file" "domain/${NTL_DOM[domain]}"
    if command -v authselect >/dev/null; then ntl_domain_pam; fi
    if ntl_domain_is time; then
        mapfile -t servers < <(ntl_ipa_records "_ntp._udp.${NTL_DOM[domain]}")
        if [ "${#servers[@]}" -gt 0 ]; then ntl_identity_time_servers "${servers[@]}"; fi
    fi
}
