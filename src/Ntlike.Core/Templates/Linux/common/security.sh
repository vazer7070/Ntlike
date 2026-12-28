# Pare-feu, serveur SSH, autorités de certification, SELinux et AppArmor.

# Pare-feu ------------------------------------------------------------------------------------------------------------------
#
# NTL_FW : ufw, firewalld ou nftables. Pendant la construction, seuls les fichiers changent : le noyau est celui de la machine qui construit.

# ntl_firewall_begin ACTIF REFUSER [SORTIES] : ACTIF vide = état inchangé ; REFUSER=1 = ce qui arrive sans règle est refusé ;
# SORTIES=1 = ce qui sort sans règle l'est aussi, sauf DHCP, la découverte des voisins et les réponses aux connexions acceptées.
ntl_firewall_begin() {
    NTL_FW='' NTL_FW_ENABLED=$1 NTL_FW_BLOCK=$2 NTL_FW_OUT=${3:-0} NTL_FW_ZONE='' NTL_FW_RULES='' NTL_FW_OUTPUT='' NTL_FW_POLICY='' NTL_FW_FIRST=''
    if command -v ufw >/dev/null; then NTL_FW=ufw
    elif command -v firewall-offline-cmd >/dev/null; then NTL_FW=firewalld
    elif [ "$1" != 0 ]; then
        case $NTL_FAMILY in
            debian) ! ntl_provide ufw ufw ufw ufw ufw || NTL_FW=ufw ;;
            redhat | suse) ! ntl_provide firewall-offline-cmd '' firewalld firewalld firewalld || NTL_FW=firewalld ;;
        esac
    fi
    [ -n "$NTL_FW" ] || NTL_FW=nftables
    printf 'Pare-feu : %s\n' "$NTL_FW"
    if [ "$NTL_FW" = ufw ]; then sed -i '/--comment ntlike$/d' /etc/ufw/before.rules /etc/ufw/before6.rules 2>/dev/null || true; fi
    case $NTL_FW:$1 in
        ufw:1) if [ "$2" = 1 ]; then ntl_ufw default deny incoming; else ntl_ufw default allow incoming; fi
            if [ "$NTL_FW_OUT" = 1 ]; then
                ntl_ufw default deny outgoing
                ntl_ufw allow out proto udp from any port 68 to any port 67
                ntl_ufw allow out proto udp from any port 546 to any port 547
            fi ;;
        firewalld:1)
            NTL_FW_ZONE=ntlike
            ntl_firewalld --delete-zone=ntlike >/dev/null 2>&1 || true
            ntl_firewalld --delete-policy=ntlike-out >/dev/null 2>&1 || true
            ntl_firewalld --new-zone=ntlike
            if [ "$2" = 1 ]; then ntl_firewalld --zone=ntlike --add-service=dhcpv6-client; else ntl_firewalld --zone=ntlike --set-target=ACCEPT; fi
            if [ "$NTL_FW_OUT" = 1 ]; then ntl_firewalld_out; fi ;;
        firewalld:) NTL_FW_ZONE=$(if ntl_firewalld_running; then firewall-cmd --get-default-zone; else firewall-offline-cmd --get-default-zone; fi) ;;
    esac
}

# ufw interroge le noyau même pour écrire ses fichiers : un espace réseau à part protège celui de la machine qui construit, et lui
# montre IPv6 si elle n'en a pas, sans quoi les règles IPv6 manqueraient au poste.
ntl_ufw() {
    if ntl_live; then
        ufw "$@"
    else
        # shellcheck disable=SC2016
        unshare --net --mount bash -c '[ -d /proc/sys/net/ipv6 ] || { mount -t tmpfs ntlike /proc/sys/net && mkdir /proc/sys/net/ipv6; } 2>/dev/null; exec ufw "$@"' ufw "$@"
    fi
}

ntl_firewalld_running() { ntl_live && firewall-cmd --state >/dev/null 2>&1; }
ntl_firewalld() { if ntl_firewalld_running; then firewall-cmd --permanent "$@"; else firewall-offline-cmd "$@"; fi; }

# Numéro de port d'un service, d'après /etc/services : ntl_port SERVICE PROTOCOLE
ntl_port() {
    local found='' file
    for file in /etc/services /usr/etc/services; do
        [ -r "$file" ] || continue
        found=$(awk -v name="$1" -v end="/$2" '$1 == name && substr($2, length($2) - 3) == end { sub("/.*", "", $2); print $2; exit }' "$file")
        break
    done
    if [ -z "$found" ]; then
        case $1/$2 in
            ssh/tcp) found=22 ;; http/tcp) found=80 ;; https/tcp) found=443 ;; domain/*) found=53 ;; ntp/udp) found=123 ;; tftp/udp) found=69 ;;
            smb/tcp | microsoft-ds/tcp) found=445 ;; nfs/tcp) found=2049 ;; rdp/tcp | ms-wbt-server/tcp) found=3389 ;; vnc/tcp) found=5900 ;; ipp/*) found=631 ;; mdns/udp) found=5353 ;;
        esac
    fi
    printf '%s' "$found"
}

# ntl_firewall_rule PORT PROTOCOLE ORIGINE REFUS [SORTIE DESTINATION] : port, plage « 6000-6010 » ou service, vide = tous ceux de l'adresse ;
# protocole vide = tcp et udp, icmp = les demandes de ping ; refus = 1 ; sortie = 1 pour ce que le poste envoie.
ntl_firewall_rule() {
    local port=$1 protocol=$2 from=$3 block=$4 out=${5:-} to=${6:-} action=allow found='' target way=()
    [ "$block" != 1 ] || action=deny
    [ "$out" != 1 ] || way=(out)
    if [ "$protocol" = icmp ]; then
        ntl_firewall_ping "$from" "$block" "$out" "$to"
        return
    fi
    if [ -z "$port" ]; then
        case $NTL_FW in
            ufw) ntl_ufw "$action" "${way[@]}" ${protocol:+proto "$protocol"} from "${from:-any}" to "${to:-any}" || ntl_warn "Règle refusée : ${to:-$from}" ;;
            firewalld) ntl_firewalld_rule "${protocol:+protocol value=\"$protocol\"}" "$from" "$block" "${protocol:+--add-protocol=$protocol}" "$out" "$to" "$protocol" ;;
            nftables)
                # Un système réduit n'a pas les noms de ces protocoles.
                case $protocol in igmp) protocol=2 ;; gre) protocol=47 ;; esac
                ntl_nftables_rule "${protocol:+meta l4proto $protocol }" "$from" "$block" "$out" "$to" ;;
        esac
        return
    fi
    if [[ ! $port =~ ^[0-9]+(-[0-9]+)?$ ]]; then
        # Un nom connu du pare-feu ouvre tous les ports du service ; sinon, /etc/services donne son numéro.
        case $NTL_FW in
            ufw) if ntl_ufw app info "$port" >/dev/null 2>&1; then ntl_ufw "$action" "${way[@]}" from "${from:-any}" to "${to:-any}" app "$port" || ntl_warn "Règle refusée : $port"; return; fi ;;
            firewalld)
                if [ -z "$protocol" ] && { [ "$out" != 1 ] || ntl_firewalld_policies; } && firewall-offline-cmd --info-service="$port" >/dev/null 2>&1; then
                    ntl_firewalld_rule "service name=\"$port\"" "$from" "$block" "--add-service=$port" "$out" "$to"
                    return
                fi ;;
        esac
    fi
    for protocol in ${protocol:-tcp udp}; do
        target=$port
        if [[ ! $port =~ ^[0-9] ]]; then target=$(ntl_port "$port" "$protocol"); fi
        [ -n "$target" ] || continue
        found=1
        case $NTL_FW in
            ufw) ntl_ufw "$action" "${way[@]}" proto "$protocol" from "${from:-any}" to "${to:-any}" port "${target//-/:}" || ntl_warn "Règle refusée : $port $from$to" ;;
            firewalld) ntl_firewalld_rule "port port=\"$target\" protocol=\"$protocol\"" "$from" "$block" "--add-port=$target/$protocol" "$out" "$to" "$protocol" "$target" ;;
            nftables) ntl_nftables_rule "$protocol dport $target " "$from" "$block" "$out" "$to" ;;
        esac
    done
    [ -n "$found" ] || ntl_warn "Service inconnu : $port"
}

# ntl_firewall_ping ORIGINE REFUS SORTIE DESTINATION : demandes de ping, en IPv4 et en IPv6 ; le reste d'ICMP est nécessaire au réseau.
ntl_firewall_ping() {
    local rules rule=()
    case $NTL_FW in
        ufw)
            case $1$4 in *:*) ;; *) ntl_ufw_ping before.rules ufw-before "-p icmp --icmp-type echo-request" "$@" ;; esac
            case $1$4 in *:* | '') ntl_ufw_ping before6.rules ufw6-before "-p icmpv6 --icmpv6-type echo-request" "$@" ;; esac ;;
        firewalld)
            if [ "$3" = 1 ]; then ntl_firewalld_out; fi
            if [ "$3" = 1 ] && [ "$NTL_FW_POLICY" = direct ]; then
                rule=(${1:+-s "$1"} ${4:+-d "$4"} -j "$(if [ "$2" = 1 ]; then echo DROP; else echo ACCEPT; fi)")
                case $1$4 in *:*) ;; *) ntl_firewalld --direct --add-rule ipv4 filter OUTPUT 1 -p icmp --icmp-type echo-request "${rule[@]}" ;; esac
                case $1$4 in *:* | '') ntl_firewalld --direct --add-rule ipv6 filter OUTPUT 1 -p ipv6-icmp --icmpv6-type echo-request "${rule[@]}" ;; esac
            else ntl_firewalld_rich 'icmp-type name="echo-request"' "$1" "$2" "$3" "$4"; fi ;;
        nftables)
            # Avant les autres : la chaîne d'entrée accepte ICMP.
            rules=$NTL_FW_RULES NTL_FW_RULES=''
            case $1$4 in *:*) ;; *) ntl_nftables_rule 'icmp type echo-request ' "$@" ;; esac
            case $1$4 in *:* | '') ntl_nftables_rule 'icmpv6 type echo-request ' "$@" ;; esac
            NTL_FW_FIRST+=$NTL_FW_RULES NTL_FW_RULES=$rules ;;
    esac
}

# ufw ne règle ICMP que par ces fichiers : ntl_ufw_ping FICHIER CHAÎNE CRITÈRE ORIGINE REFUS SORTIE DESTINATION
ntl_ufw_ping() {
    local file=/etc/ufw/$1 chain=$2-input line
    [ -f "$file" ] || return 0
    [ "$6" != 1 ] || chain=$2-output
    line="$chain $3${4:+ -s $4}${7:+ -d $7}"
    # Un refus passe avant ce que ces fichiers acceptent, l'ordinateur lui-même excepté.
    if [ "$5" = 1 ]; then line="-I $line ! -$(if [ "$6" = 1 ]; then echo o; else echo i; fi) lo -j DROP"; else line="-A $line -j ACCEPT"; fi
    sed -i "s|^COMMIT\$|$line -m comment --comment ntlike\n&|" "$file"
}

# ntl_nftables_rule CRITÈRE ORIGINE REFUS SORTIE DESTINATION
ntl_nftables_rule() {
    local line='        '
    case $2 in '') ;; *:*) line+="ip6 saddr $2 " ;; *) line+="ip saddr $2 " ;; esac
    case $5 in '') ;; *:*) line+="ip6 daddr $5 " ;; *) line+="ip daddr $5 " ;; esac
    line+="$1$(if [ "$3" = 1 ]; then echo drop; else echo accept; fi)"$'\n'
    if [ "$4" = 1 ]; then NTL_FW_OUTPUT+=$line; else NTL_FW_RULES+=$line; fi
}

# firewalld filtre les sorties par une politique depuis la version 0.9 ; avant, par des règles directes.
ntl_firewalld_policies() { firewall-offline-cmd --get-policies >/dev/null 2>&1; }

# Prépare les sorties de firewalld, une fois.
ntl_firewalld_out() {
    [ -z "$NTL_FW_POLICY" ] || return 0
    NTL_FW_POLICY=ntlike-out
    local name family
    if ntl_firewalld_policies; then
        ntl_firewalld --delete-policy=ntlike-out >/dev/null 2>&1 || true
        ntl_firewalld --new-policy=ntlike-out
        ntl_firewalld --policy=ntlike-out --add-ingress-zone=HOST
        ntl_firewalld --policy=ntlike-out --add-egress-zone=ANY
        [ "$NTL_FW_OUT" = 1 ] || return 0
        ntl_firewalld --policy=ntlike-out --set-target=DROP
        ntl_firewalld --policy=ntlike-out --add-rich-rule='rule family="ipv4" port port="67" protocol="udp" accept'
        ntl_firewalld --policy=ntlike-out --add-rich-rule='rule family="ipv6" port port="547" protocol="udp" accept'
        for name in neighbour-solicitation neighbour-advertisement router-solicitation; do
            ntl_firewalld --policy=ntlike-out --add-rich-rule="rule family=\"ipv6\" icmp-type name=\"$name\" accept"
        done
        return 0
    fi
    NTL_FW_POLICY=direct
    for family in ipv4 ipv6; do
        ntl_firewalld --direct --add-rule "$family" filter OUTPUT 0 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
        ntl_firewalld --direct --add-rule "$family" filter OUTPUT 0 -o lo -j ACCEPT
    done
    ntl_firewalld --direct --add-rule ipv4 filter OUTPUT 0 -p udp --sport 68 --dport 67 -j ACCEPT
    ntl_firewalld --direct --add-rule ipv6 filter OUTPUT 0 -p udp --sport 546 --dport 547 -j ACCEPT
    for name in 133 135 136 143; do ntl_firewalld --direct --add-rule ipv6 filter OUTPUT 0 -p ipv6-icmp --icmpv6-type "$name" -j ACCEPT; done
    [ "$NTL_FW_OUT" = 1 ] || return 0
    for family in ipv4 ipv6; do ntl_firewalld --direct --add-rule "$family" filter OUTPUT 9 -j DROP; done
}

# ntl_firewalld_rich ÉLÉMENT ORIGINE REFUS SORTIE DESTINATION : règle détaillée de la zone, ou de la politique des sorties.
ntl_firewalld_rich() {
    local family='' place=--zone=$NTL_FW_ZONE
    [ "$4" != 1 ] || place=--policy=$NTL_FW_POLICY
    case $2$5 in '') ;; *:*) family=' family="ipv6"' ;; *) family=' family="ipv4"' ;; esac
    ntl_firewalld "$place" --add-rich-rule="rule$family${2:+ source address=\"$2\"}${5:+ destination address=\"$5\"} $1 $(if [ "$3" = 1 ]; then echo drop; else echo accept; fi)"
}

# ntl_firewalld_rule ÉLÉMENT ORIGINE REFUS OPTION_SIMPLE [SORTIE DESTINATION PROTOCOLE PORT]
ntl_firewalld_rule() {
    local family='' place=--zone=$NTL_FW_ZONE verdict=accept addresses='' protocol
    [ "$3" != 1 ] || verdict=drop
    if [ "${5:-}" = 1 ]; then
        ntl_firewalld_out
        place=--policy=$NTL_FW_POLICY
        if [ "$NTL_FW_POLICY" = direct ]; then
            local rule=(${7:+-p "$7"} ${2:+-s "$2"} ${6:+-d "$6"} ${8:+--dport "${8//-/:}"} -j "$(if [ "$3" = 1 ]; then echo DROP; else echo ACCEPT; fi)")
            case $2${6:-} in *:*) ;; *) ntl_firewalld --direct --add-rule ipv4 filter OUTPUT 1 "${rule[@]}" ;; esac
            case $2${6:-} in *:* | '') ntl_firewalld --direct --add-rule ipv6 filter OUTPUT 1 "${rule[@]}" ;; esac
            return
        fi
    fi
    if [ -z "$2${6:-}" ] && [ "$3" != 1 ]; then ntl_firewalld "$place" "$4"; return; fi
    case $2${6:-} in '') ;; *:*) family=' family="ipv6"' ;; *) family=' family="ipv4"' ;; esac
    addresses=${2:+ source address=\"$2\"}${6:+ destination address=\"$6\"}
    if [ -n "$1" ]; then ntl_firewalld "$place" --add-rich-rule="rule$family$addresses $1 $verdict"; return; fi
    # Les versions anciennes refusent une destination seule : un protocole à la fois.
    if ! ntl_firewalld "$place" --add-rich-rule="rule$family$addresses $verdict" 2>/dev/null; then
        for protocol in tcp udp "$(case $family in *6*) echo ipv6-icmp ;; *) echo icmp ;; esac)"; do
            ntl_firewalld "$place" --add-rich-rule="rule$family$addresses protocol value=\"$protocol\" $verdict"
        done
    fi
}

ntl_firewall_end() {
    local key value output=''
    if [ "$NTL_FW" = ufw ] && [ -f /etc/sysctl.d/zz-ntlike.conf ]; then
        while IFS=' =' read -r key value; do ntl_sysctl_ufw "$key" "$value"; done < <(grep -E '^[a-z].*=' /etc/sysctl.d/zz-ntlike.conf || true)
    fi
    case $NTL_FW:$NTL_FW_ENABLED in
        ufw:1)
            if ntl_live; then ufw --force enable; else sed -i 's/^ENABLED=.*/ENABLED=yes/' /etc/ufw/ufw.conf; fi
            systemctl enable ufw.service ;;
        ufw:0) if ntl_live; then ufw disable; else sed -i 's/^ENABLED=.*/ENABLED=no/' /etc/ufw/ufw.conf; fi ;;
        firewalld:1)
            if ntl_firewalld_running; then firewall-cmd --reload; firewall-cmd --set-default-zone=ntlike; else firewall-offline-cmd --set-default-zone=ntlike; fi
            systemctl unmask firewalld.service 2>/dev/null || true
            systemctl enable firewalld.service
            if ntl_live; then systemctl restart firewalld.service; fi ;;
        firewalld:0)
            systemctl disable firewalld.service
            if ntl_live; then systemctl stop firewalld.service; fi ;;
        firewalld:) if ntl_firewalld_running; then firewall-cmd --reload; fi ;;
        nftables:0)
            systemctl disable nftables.service ntlike-firewall.service 2>/dev/null || true
            if ntl_live; then systemctl stop nftables.service ntlike-firewall.service 2>/dev/null || true; fi ;;
        nftables:*)
            if ! command -v nft >/dev/null && ! ntl_provide nft nftables nftables nftables nftables; then ntl_fail 'Aucun pare-feu installé.'; fi
            if [ "$NTL_FW_OUT" = 1 ] || [ -n "$NTL_FW_OUTPUT" ]; then
                output="    chain output {
        type filter hook output priority filter; policy $(if [ "$NTL_FW_ENABLED$NTL_FW_OUT" = 11 ]; then echo drop; else echo accept; fi);
        ct state established,related accept
        oifname \"lo\" accept
        udp sport 68 udp dport 67 accept
        udp sport 546 udp dport 547 accept
        icmpv6 type { nd-router-solicit, nd-neighbor-solicit, nd-neighbor-advert, mld2-listener-report } accept
$NTL_FW_OUTPUT    }
"
            fi
            ntl_write /etc/nftables.d/ntlike.nft 0644 "table inet ntlike
delete table inet ntlike

table inet ntlike {
    chain input {
        type filter hook input priority filter; policy $(if [ "$NTL_FW_ENABLED$NTL_FW_BLOCK" = 11 ]; then echo drop; else echo accept; fi);
        ct state established,related accept
        iifname \"lo\" accept
$NTL_FW_FIRST        meta l4proto { icmp, ipv6-icmp } accept
        udp sport 67 udp dport 68 accept
        udp sport 547 udp dport 546 accept
$NTL_FW_RULES    }
$output}
"
            unshare --net nft -c -f /etc/nftables.d/ntlike.nft || ntl_fail 'Règles refusées par nftables.'
            ntl_write /etc/systemd/system/ntlike-firewall.service 0644 "[Unit]
Description=Pare-feu
Wants=network-pre.target
Before=network-pre.target shutdown.target
Conflicts=shutdown.target
DefaultDependencies=no
After=nftables.service

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=$(command -v nft) -f /etc/nftables.d/ntlike.nft
ExecReload=$(command -v nft) -f /etc/nftables.d/ntlike.nft
ExecStop=$(command -v nft) delete table inet ntlike

[Install]
WantedBy=sysinit.target
"
            systemctl enable ntlike-firewall.service
            if ntl_live; then systemctl daemon-reload; systemctl restart ntlike-firewall.service; fi ;;
    esac
}

# SSH -----------------------------------------------------------------------------------------------------------------------

ntl_ssh_units() { local name; for name in ssh.socket ssh.service sshd.socket sshd.service; do if [ -e "/usr/lib/systemd/system/$name" ] || [ -e "/lib/systemd/system/$name" ]; then printf '%s\n' "$name"; fi; done; }

ntl_ssh_value() { ntl_setting_key /etc/ssh/sshd_config.d/00-ntlike.conf '' "$1" "$1 $2"; }

# ntl_ssh_selinux PORT : SELinux refuse à sshd un port qu'il ne connaît pas.
ntl_ssh_selinux() {
    if [ "$1" = 22 ] || ! grep -qsE '^SELINUX=(enforcing|permissive)' "$NTL_TARGET/etc/selinux/config"; then return 0; fi
    if ! ntl_provide semanage '' policycoreutils-python-utils policycoreutils-python-utils ''; then
        ntl_warn "SELinux : port SSH $1 à déclarer."
        return 0
    fi
    semanage port -N -a -t ssh_port_t -p tcp "$1" 2>/dev/null || semanage port -N -m -t ssh_port_t -p tcp "$1" || ntl_warn "SELinux : port SSH $1 non déclaré."
}

# ntl_ssh enabled=1|0|'' port=… password=yes|no|'' root=yes|no|'' [allow=UTILISATEUR|@GROUPE]…
ntl_ssh() {
    local option enabled='' port='' password='' root='' users=() groups=() unit config=/etc/ssh/sshd_config own=/etc/ssh/sshd_config.d/00-ntlike.conf
    for option in "$@"; do
        case $option in
            allow=@*) groups+=("${option#allow=@}") ;;
            allow=*) users+=("${option#allow=}") ;;
            *) printf -v "${option%%=*}" '%s' "${option#*=}" ;;
        esac
    done
    if [ "$enabled" = 1 ]; then ntl_provide sshd openssh-server openssh-server openssh-server openssh || ntl_fail 'Serveur SSH non installé.'; fi
    # sshd garde la première valeur lue : ce fichier passe avant les autres.
    if [ -n "$port$root$password${users[*]}${groups[*]}" ] && [ -e "$config" ] && ! grep -Eqi '^[[:space:]]*Include[[:space:]]+/etc/ssh/sshd_config\.d/' "$config"; then
        ntl_setting_save "$config" "Include /etc/ssh/sshd_config.d/*.conf"$'\n'"$(cat "$config")"$'\n'
    fi
    # Une clé à la fois : les réglages du catalogue sont dans le même fichier.
    [ -z "$port" ] || ntl_ssh_value Port "$port"
    [ -z "$root" ] || ntl_ssh_value PermitRootLogin "$root"
    [ -z "$password" ] || ntl_ssh_value PasswordAuthentication "$password"
    # PAM accepte aussi un mot de passe par ce moyen.
    [ "$password" != no ] || ntl_ssh_value KbdInteractiveAuthentication no
    if [ $((${#users[@]} + ${#groups[@]})) -gt 0 ]; then
        ntl_value "$own" '' AllowUsers
        ntl_value "$own" '' AllowGroups
        [ ! -e "$own" ] || sed -i '/^Match User /{N;N;/\n    AllowGroups \*\nMatch all$/d}' "$own"
        if [ "${#groups[@]}" -eq 0 ]; then ntl_ssh_value AllowUsers "${users[*]}"
        else
            ntl_ssh_value AllowGroups "${groups[*]}"
            # sshd exige l'utilisateur ET le groupe ; ici l'un ou l'autre suffit.
            [ "${#users[@]}" -eq 0 ] || printf 'Match User %s\n    AllowGroups *\nMatch all\n' "$(ntl_join , "${users[@]}")" >>"$own"
        fi
    fi
    [ ! -e "$own" ] || chmod 0600 "$own"
    case $enabled in
        1)
            unit=''
            # Ubuntu : le socket suit le port de sshd_config grâce à un générateur.
            if [ -e /usr/lib/systemd/system-generators/sshd-socket-generator ] && [ -e /usr/lib/systemd/system/ssh.socket ]; then unit=ssh.socket
            else
                for option in ssh.service sshd.service; do if grep -qx "$option" <<<"$(ntl_ssh_units)"; then unit=$option; break; fi; done
            fi
            [ -n "$unit" ] || ntl_fail 'Service SSH introuvable.'
            systemctl unmask "$unit" 2>/dev/null || true
            systemctl enable "$unit" ;;
        0)
            while IFS= read -r unit; do
                systemctl disable "$unit" || true
                if ntl_live; then systemctl stop "$unit" || true; fi
            done < <(ntl_ssh_units) ;;
    esac
    if [ "$NTL_MOMENT" = image ] && ! compgen -G '/etc/ssh/ssh_host_*_key' >/dev/null; then ntl_ssh_keys; fi
    if ntl_live && [ "$enabled" != 0 ]; then
        systemctl daemon-reload
        while IFS= read -r unit; do systemctl try-restart "$unit" || true; done < <(ntl_ssh_units)
        [ "$enabled" != 1 ] || systemctl start "$(ntl_ssh_units | while IFS= read -r unit; do if systemctl is-enabled --quiet "$unit"; then echo "$unit"; break; fi; done)"
    fi
}

# Clés faites pendant la construction, au nom de la machine qui construit, retirées de l'image (ntl_close_layers) : chaque poste crée les siennes
# à son démarrage. Celles que l'image avait, ou que l'utilisateur a copiées, restent.
ntl_ssh_keys() {
    local file unit
    command -v ssh-keygen >/dev/null || return 0
    for file in /etc/ssh/ssh_host_*_key.pub; do
        if [ -f "$file" ] && [[ $(<"$file") == *" root@$(uname -n)" ]]; then rm -f -- "$file" "${file%.pub}"; fi
    done
    [ -n "$(ntl_ssh_units)" ] || return 0
    # Service de la distribution, sauf celui qui ne sert qu'aux images sans identifiant de machine (Debian, Ubuntu).
    for unit in sshd-keygen.target sshd-keygen.service sshdgenkeys.service; do
        if [ -e "/usr/lib/systemd/system/$unit" ] && ! grep -q '^ConditionFirstBoot=' "/usr/lib/systemd/system/$unit"; then return 0; fi
    done
    ntl_write /etc/systemd/system/ntlike-ssh-keys.service 0644 '[Unit]
Description=Clés SSH de cet ordinateur
Before=ssh.service sshd.service
ConditionPathExists=|!/etc/ssh/ssh_host_rsa_key
ConditionPathExists=|!/etc/ssh/ssh_host_ecdsa_key
ConditionPathExists=|!/etc/ssh/ssh_host_ed25519_key

[Service]
Type=oneshot
ExecStart=/usr/bin/ssh-keygen -A

[Install]
WantedBy=multi-user.target '"$(ntl_ssh_units | grep '\.service$' | tr '\n' ' ')"'
'
    systemctl enable ntlike-ssh-keys.service
}

# Autorités de certification --------------------------------------------------------------------------------------------------

# ntl_certificates ENTRÉE : ses certificats, en PEM, quel que soit le format (PEM, DER, PKCS #7).
ntl_certificates() {
    local form=DER
    if grep -aq -e '-----BEGIN \(TRUSTED \|X509 \)\{0,1\}CERTIFICATE-----' "$1"; then
        tr -d '\r' <"$1" | sed -n 's/BEGIN X509 CERT/BEGIN CERT/; s/END X509 CERT/END CERT/; /-----BEGIN CERTIFICATE-----/,/-----END CERTIFICATE-----/p'
        return
    fi
    if grep -aq -e '-----BEGIN PKCS7-----' "$1"; then form=PEM
    elif [[ $(head -c 32 "$1" | od -An -v -tx1 | tr -d ' \n') != *06092a864886f70d010702* ]]; then
        printf -- '-----BEGIN CERTIFICATE-----\n%s\n-----END CERTIFICATE-----\n' "$(base64 -w 64 "$1")"
        return
    fi
    ntl_provide openssl openssl openssl openssl openssl >&2 || return 0
    openssl pkcs7 -inform "$form" -in "$1" -print_certs | sed -n '/-----BEGIN/,/-----END/p'
}

# ntl_authorities ENTRÉE NOM [ENTRÉE NOM]… : ajoutées au magasin du système et, s'il y a un bureau, à celui des navigateurs.
ntl_authorities() {
    local folder command input name file number line order=0 files=()
    case $NTL_FAMILY in
        debian) folder=/usr/local/share/ca-certificates command=update-ca-certificates ;;
        redhat) folder=/etc/pki/ca-trust/source/anchors command=update-ca-trust ;;
        suse) folder=/etc/pki/trust/anchors command=update-ca-certificates ;;
        arch) folder=/etc/ca-certificates/trust-source/anchors command=update-ca-trust ;;
        *) ntl_fail 'Magasin de certificats inconnu.' ;;
    esac
    ntl_provide "$command" ca-certificates ca-certificates ca-certificates ca-certificates-utils || true
    mkdir -p -- "$folder"
    rm -f -- "$folder"/ntlike-*.crt /etc/firefox/policies/certificates/ntlike-*.crt
    while [ $# -gt 0 ]; do
        # Le rang sépare deux fichiers de même nom.
        order=$((order + 1))
        input=$NTL_DIR/inputs/$1 name=$order-$(printf '%s' "$2" | tr -cs 'A-Za-z0-9_.-' '-') number=0
        shift 2
        # Un certificat par fichier : update-ca-certificates n'en lit qu'un.
        while IFS= read -r line; do
            if [ "$line" = '-----BEGIN CERTIFICATE-----' ]; then
                number=$((number + 1)) file=$folder/ntlike-$name.crt
                [ "$number" = 1 ] || file=$folder/ntlike-$name-$number.crt
                : >"$file"
                chmod 0644 "$file"
                files+=("$file")
            fi
            printf '%s\n' "$line" >>"$file"
        done < <(ntl_certificates "$input")
        [ "$number" -gt 0 ] || ntl_fail "${name#*-} : aucun certificat."
        if command -v openssl >/dev/null && ! openssl x509 -noout -in "$file" 2>/dev/null; then ntl_fail "${name#*-} : certificat illisible."; fi
    done
    if command -v "$command" >/dev/null; then "$command"; else ntl_warn "$command absent : certificats copiés dans $folder."; fi
    if compgen -G '/usr/share/xsessions/*.desktop' >/dev/null || compgen -G '/usr/share/wayland-sessions/*.desktop' >/dev/null; then ntl_browser_authorities "${files[@]}"; fi
}

# Navigateurs qui ne lisent pas le magasin du système : Firefox de Debian et d'Ubuntu, Chromium et ses dérivés.
ntl_browser_authorities() {
    local file list='' folder name
    if [ "$NTL_FAMILY" = debian ]; then
        # Le snap de Firefox ne voit que /etc/firefox.
        mkdir -p /etc/firefox/policies/certificates
        for file in "$@"; do
            name=/etc/firefox/policies/certificates/${file##*/}
            install -m 0644 -- "$file" "$name"
            list+="${list:+, }\"$name\""
        done
        ntl_policy /etc/firefox/policies/policies.json policies.Certificates.Install "[$list]"
    fi
    list=''
    for file in "$@"; do list+="${list:+, }\"$(sed '/-----/d' "$file" | tr -d '\n')\""; done
    for folder in /etc/opt/chrome /etc/chromium /etc/chromium-browser /etc/opt/edge /etc/brave; do
        ntl_write "$folder/policies/managed/ntlike-certificates.json" 0644 "{ \"CACertificates\": [$list] }
"
    done
}

# ntl_policy FICHIER CHEMIN LISTE_JSON : ajoute des valeurs à une liste d'un fichier JSON, en gardant le reste.
ntl_policy() {
    local file=$1
    if [ -s "$file" ]; then
        if ! command -v python3 >/dev/null; then ntl_warn "$file gardé tel quel : python3 absent."; return 0; fi
        python3 - "$@" <<'PYTHON'
import json, sys
file, path, values = sys.argv[1], sys.argv[2].split("."), json.loads(sys.argv[3])
with open(file, encoding="utf-8") as stream:
    data = json.load(stream)
node = data
for key in path[:-1]:
    node = node.setdefault(key, {})
items = node.setdefault(path[-1], [])
items.extend(value for value in values if value not in items)
with open(file, "w", encoding="utf-8") as stream:
    json.dump(data, stream, indent=2, ensure_ascii=False)
PYTHON
        return
    fi
    local IFS=. key text=$3 keys=()
    read -ra keys <<<"$2"
    for ((key = ${#keys[@]} - 1; key >= 0; key--)); do text="{ \"${keys[key]}\": $text }"; done
    ntl_write "$file" 0644 "$text
"
}

# Contrôle d'accès --------------------------------------------------------------------------------------------------------------

# ntl_access_control enforcing|permissive|disabled : SELinux s'il est là, AppArmor sinon. L'arrêt complet passe aussi par le noyau.
ntl_access_control() {
    local state=$1 config=/etc/selinux/config before='' file=/etc/apparmor/parser.conf known=''
    if [ -e "$config" ] || compgen -G '/etc/selinux/*/policy' >/dev/null; then
        known=1
        [ -e "$config" ] || ntl_write "$config" 0644 "SELINUX=permissive
SELINUXTYPE=$(basename "$(dirname "$(compgen -G '/etc/selinux/*/policy' | sed -n 1p)")")
"
        before=$(sed -n 's/^SELINUX=//p' "$config" | tail -n 1)
        if grep -q '^SELINUX=' "$config"; then sed -i "s/^SELINUX=.*/SELINUX=$state/" "$config"; else echo "SELINUX=$state" >>"$config"; fi
        # Les fichiers créés sans SELinux n'ont pas d'étiquette.
        if [ "$before" = disabled ] && [ "$state" != disabled ]; then : >/.autorelabel; fi
        if ntl_live && command -v setenforce >/dev/null; then
            case $state in enforcing) setenforce 1 || true ;; *) setenforce 0 || true ;; esac
        fi
    fi
    if [ -d /etc/apparmor.d ] || command -v apparmor_parser >/dev/null; then
        known=1
        case $state in
            disabled) systemctl disable apparmor.service || true ;;
            *)
                command -v apparmor_parser >/dev/null || ntl_provide apparmor_parser apparmor apparmor-parser apparmor-parser apparmor || true
                systemctl enable apparmor.service || true
                ntl_vendor "$file"
                [ ! -e "$file" ] || sed -i '/^Complain$/d' "$file"
                if [ "$state" = permissive ]; then mkdir -p /etc/apparmor; echo Complain >>"$file"; fi ;;
        esac
        if ntl_live && [ "$state" != disabled ]; then systemctl reload apparmor.service || true; fi
    fi
    [ -n "$known" ] || ntl_warn 'Ni SELinux ni AppArmor dans ce système.'
}
