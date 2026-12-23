# Réseau : interfaces, Wi-Fi, connexions importées, DNS, hosts, proxy.
#
# Le service qui configure le réseau est reconnu dans le système : netplan, NetworkManager, wicked, ifupdown ou systemd-networkd.
# NTL_NET          : service retenu par ntl_network_begin.
# NTL_NET_RENDERER : service demandé (networkManager, networkd), vide = celui du système.
# NTL_NET_IPV6     : 0 si IPv6 est désactivé.

# Vrai sur un poste en marche : les services se relancent tout de suite.
ntl_live() { [ "$NTL_MOMENT" = firstboot ] || [ "$NTL_MOMENT" = snapin ]; }

ntl_network_has() {
    case $1 in
        netplan) command -v netplan >/dev/null ;;
        networkManager) command -v NetworkManager >/dev/null ;;
        networkd) [ -e /usr/lib/systemd/systemd-networkd ] || [ -e /lib/systemd/systemd-networkd ] ;;
        wicked) command -v wicked >/dev/null ;;
        ifupdown) command -v ifup >/dev/null && [ -d /etc/network ] ;;
    esac
}

# ntl_network_begin SERVICE IPV6 : choisit le service et oublie ce qu'une exécution précédente avait écrit.
ntl_network_begin() {
    local name
    NTL_NET='' NTL_NET_RENDERER=${1:-} NTL_NET_IPV6=${2:-1} NTL_NET_ETHERNETS='' NTL_NET_VLANS=''
    NTL_NET_MATCHES=() NTL_NET_ENTRIES=()
    if [ "$NTL_NET_RENDERER" = networkManager ]; then
        ntl_provide NetworkManager network-manager NetworkManager NetworkManager networkmanager || NTL_NET_RENDERER=''
    fi
    if ntl_network_has netplan; then NTL_NET=netplan
    elif [ -n "$NTL_NET_RENDERER" ]; then NTL_NET=$NTL_NET_RENDERER
    else
        for name in networkManager wicked ifupdown networkd; do
            if ntl_network_has "$name"; then NTL_NET=$name; break; fi
        done
    fi
    [ -n "$NTL_NET" ] || { NTL_NET=networkd; ntl_warn 'Aucun service réseau reconnu : systemd-networkd supposé.'; }
    printf 'Réseau : %s\n' "$NTL_NET"
    rm -f -- /etc/netplan/90-ntlike.yaml /etc/NetworkManager/system-connections/ntlike-[0-9]*.nmconnection \
        /etc/systemd/network/05-ntlike-* /etc/systemd/network/89-ntlike.network /etc/network/interfaces.d/ntlike
}

# Texte entre apostrophes pour YAML.
ntl_yaml() { printf "'%s'" "${1//\'/\'\'}"; }

# ntl_network_kind CORRESPONDANCE : mac, pattern ou name.
ntl_network_kind() {
    if [[ $1 =~ ^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$ ]]; then printf mac
    elif [[ $1 == *[*?[]* ]]; then printf pattern
    else printf name
    fi
}

# Cartes physiques présentes qui correspondent, une par ligne ; seulement sur le poste.
ntl_network_cards() {
    local card mac
    for card in /sys/class/net/*; do
        [ -e "$card/device" ] || continue
        read -r mac <"$card/address" || mac=''
        # shellcheck disable=SC2053
        if [[ ${card##*/} == $1 || ${mac,,} == "${1,,}" ]]; then printf '%s\n' "${card##*/}"; fi
    done
}

# Une ligne « PRÉFIXE + adresse » par adresse de la famille demandée : ntl_network_family 4|6 PRÉFIXE ADRESSE…
ntl_network_family() {
    local family=$1 prefix=$2 value
    shift 2
    for value in "$@"; do
        case $family:$value in
            6:*:*) printf '%s%s\n' "$prefix" "$value" ;;
            4:*:*) ;;
            4:*) printf '%s%s\n' "$prefix" "$value" ;;
        esac
    done
}

ntl_join() { local IFS=$1; shift; printf '%s' "$*"; }

# ntl_network_interface match=… dhcp=0|1 [address=…]… [gateway=…]… [dns=…]… [search=…]… [mtu=…] [vlan=…] [wol=1]
# Retenue seulement : une carte et ses VLAN s'écrivent ensemble, quel que soit leur ordre (ntl_network_write).
ntl_network_interface() {
    local match=${1#match=}
    if [ "$(ntl_network_kind "$match")" = mac ]; then match=${match//-/:} match=${match,,}; fi
    NTL_NET_MATCHES+=("$match")
    shift
    NTL_NET_ENTRIES+=("$(printf '%q ' "$@")")
}

# Options d'une interface retenue, dans les variables de ntl_network_write.
ntl_network_read() {
    local option options=()
    eval "options=(${NTL_NET_ENTRIES[$1]})"
    dhcp=1 mtu='' vlan='' wol='' addresses=() gateways=() servers=() domains=()
    for option in "${options[@]}"; do
        case $option in
            address=*) addresses+=("${option#*=}") ;;
            gateway=*) gateways+=("${option#*=}") ;;
            dns=*) servers+=("${option#*=}") ;;
            search=*) domains+=("${option#*=}") ;;
            dhcp=* | mtu=* | vlan=* | wol=*) printf -v "${option%%=*}" '%s' "${option#*=}" ;;
        esac
    done
}

# Écrit chaque carte une seule fois, avec ses propres adresses (bare=1 : elle n'en a pas) et la liste de ses VLAN, puis chaque VLAN.
ntl_network_write() {
    local i j match kind id bare card_mtu card_wol tagged vlans written=()
    local dhcp mtu vlan wol addresses gateways servers domains
    for i in "${!NTL_NET_MATCHES[@]}"; do
        [ -z "${written[i]:-}" ] || continue
        match=${NTL_NET_MATCHES[i]} bare=$i card_mtu='' card_wol='' tagged=() vlans=()
        kind=$(ntl_network_kind "$match") id=ntlike-$((i + 1))
        for j in "${!NTL_NET_MATCHES[@]}"; do
            [ "${NTL_NET_MATCHES[j]}" = "$match" ] || continue
            written[j]=1
            ntl_network_read "$j"
            # Un VLAN ne peut pas avoir de plus grandes trames que sa carte.
            if [ "${mtu:-0}" -gt "${card_mtu:-0}" ]; then card_mtu=$mtu; fi
            [ "$wol" != 1 ] || card_wol=1
            if [ -n "$vlan" ]; then tagged+=("$j") vlans+=("$(ntl_network_vlan_name)"); else bare=-$j; fi
        done
        if [[ $bare == -* ]]; then
            ntl_network_read "${bare#-}"
            bare=''
            if [ -z "$mtu" ] && [ "${card_mtu:-0}" -le 1500 ]; then card_mtu=''; fi
        else
            ntl_network_read "$bare"
            bare=1
        fi
        mtu=$card_mtu wol=$card_wol vlan=''
        "ntl_network_card_$NTL_NET"
        for j in "${tagged[@]}"; do
            ntl_network_read "$j"
            "ntl_network_vlan_$NTL_NET"
        done
    done
}

# Champs communs aux cartes et aux VLAN de netplan ; IPv4 d'abord.
ntl_network_netplan_addresses() {
    local value text='' v6=true
    if [ "$NTL_NET_IPV6" = 0 ]; then v6=false; text+='      link-local: []\n      accept-ra: false\n'; fi
    if [ "$dhcp" = 1 ]; then text+="      dhcp4: true\n      dhcp6: $v6\n"; else text+='      dhcp4: false\n      dhcp6: false\n'; fi
    if [ "${#addresses[@]}" -gt 0 ]; then
        text+='      addresses:\n'
        for value in "${addresses[@]}"; do text+="        - $(ntl_yaml "$value")\n"; done
    fi
    if [ "${#gateways[@]}" -gt 0 ]; then
        text+='      routes:\n'
        for value in "${gateways[@]}"; do
            case $value in
                *:*) text+="        - to: \"::/0\"\n          via: \"$value\"\n" ;;
                *) text+="        - to: \"0.0.0.0/0\"\n          via: \"$value\"\n" ;;
            esac
        done
    fi
    if [ $((${#servers[@]} + ${#domains[@]})) -gt 0 ]; then
        text+='      nameservers:\n'
        if [ "${#servers[@]}" -gt 0 ]; then
            text+='        addresses:\n'
            for value in "${servers[@]}"; do text+="          - \"$value\"\n"; done
        fi
        if [ "${#domains[@]}" -gt 0 ]; then
            text+='        search:\n'
            for value in "${domains[@]}"; do text+="          - $(ntl_yaml "$value")\n"; done
        fi
    fi
    printf '%s' "$text"
}

ntl_network_card_netplan() {
    local text key=$id
    # Une carte nommée garde sa clé : netplan la réunit à celle que l'installeur aurait écrite, et la nôtre l'emporte.
    if [ "$kind" = name ]; then key=$match; fi
    text="    $(ntl_yaml "$key"):\n"
    case $kind in
        mac) text+="      match:\n        macaddress: \"$match\"\n" ;;
        pattern) text+="      match:\n        name: $(ntl_yaml "$match")\n      optional: true\n" ;;
    esac
    if [ -n "$mtu" ]; then text+="      mtu: $mtu\n"; fi
    if [ "$wol" = 1 ]; then text+='      wakeonlan: true\n'; fi
    if [ -n "$bare" ]; then text+='      dhcp4: false\n      dhcp6: false\n'; else text+=$(ntl_network_netplan_addresses); fi
    NTL_NET_ETHERNETS+=$text
}

ntl_network_vlan_netplan() {
    local key=$id
    if [ "$kind" = name ]; then key=$match; fi
    NTL_NET_VLANS+="    $(ntl_yaml "$(ntl_network_vlan_name)"):\n      id: $vlan\n      link: $(ntl_yaml "$key")\n${mtu:+      mtu: $mtu\n}$(ntl_network_netplan_addresses)"
}

# Nom de l'interface d'un VLAN : « carte.numéro » si le nom de la carte est connu et tient en 15 caractères.
ntl_network_vlan_name() {
    if [ "$kind" = name ] && [ "$((${#match} + ${#vlan}))" -lt 15 ]; then printf '%s.%s' "$match" "$vlan"; else printf 'vlan%s' "$vlan"; fi
}

# Section d'une famille d'adresses de NetworkManager : ntl_network_nm_family 4|6 ACTIVE
ntl_network_nm_family() {
    local family=$1 method=disabled value first='' list=() number=0
    printf '\n[ipv%s]\n' "$family"
    if [ "$2" = 0 ] || { [ "$family" = 6 ] && [ "$NTL_NET_IPV6" = 0 ]; }; then printf 'method=disabled\n'; return 0; fi
    mapfile -t list < <(ntl_network_family "$family" '' "${addresses[@]}")
    if [ "$dhcp" = 1 ]; then method=auto; elif [ "${#list[@]}" -gt 0 ]; then method=manual; elif [ "$family" = 6 ]; then method=link-local; fi
    printf 'method=%s\n' "$method"
    [ "$method" != disabled ] || return 0
    first=$(ntl_network_family "$family" , "${gateways[@]}" | sed -n 1p)
    for value in "${list[@]}"; do
        number=$((number + 1))
        printf 'address%s=%s%s\n' "$number" "$value" "$first"
        first=''
    done
    # Une passerelle sans adresse fixe : route par défaut en plus de celle du DHCP.
    if [ -n "$first" ]; then
        if [ "$family" = 4 ]; then printf 'route1=0.0.0.0/0%s\n' "$first"; else printf 'route1=::/0%s\n' "$first"; fi
    fi
    value=$(ntl_network_family "$family" '' "${servers[@]}" | tr '\n' ';')
    [ -z "$value" ] || printf 'dns=%s\n' "$value"
    [ "${#domains[@]}" -eq 0 ] || printf 'dns-search=%s;\n' "$(ntl_join ';' "${domains[@]}")"
}

# Début d'une connexion de NetworkManager : ntl_network_nm_header IDENTIFIANT TYPE
ntl_network_nm_header() {
    printf '[connection]\nid=%s\ntype=%s\nautoconnect-priority=100\n' "$1" "$2"
}

ntl_network_card_networkManager() {
    local text file=/etc/NetworkManager/system-connections/$id
    text=$(
        ntl_network_nm_header "$id" ethernet
        case $kind in
            name) printf 'interface-name=%s\n' "$match" ;;
            pattern) printf 'multi-connect=3\n\n[match]\ninterface-name=%s;\n' "$match" ;;
        esac
        printf '\n[ethernet]\n'
        [ "$kind" != mac ] || printf 'mac-address=%s\n' "$match"
        [ -z "$mtu" ] || printf 'mtu=%s\n' "$mtu"
        [ "$wol" != 1 ] || printf 'wake-on-lan=64\n'
        if [ -n "$bare" ]; then ntl_network_nm_family 4 0; ntl_network_nm_family 6 0; else ntl_network_nm_family 4 1; ntl_network_nm_family 6 1; fi
    )
    ntl_write "$file.nmconnection" 0600 "$text
"
}

ntl_network_vlan_networkManager() {
    local text
    if [ "$kind" = pattern ]; then ntl_warn "VLAN $vlan ignoré : NetworkManager demande le nom ou l'adresse MAC de la carte."; return 0; fi
    text=$(
        ntl_network_nm_header "$id-vlan$vlan" vlan
        printf 'interface-name=%s\n' "$(ntl_network_vlan_name)"
        if [ "$kind" = mac ] || [ -n "$mtu" ]; then printf '\n[ethernet]\n'; fi
        [ "$kind" != mac ] || printf 'mac-address=%s\n' "$match"
        [ -z "$mtu" ] || printf 'mtu=%s\n' "$mtu"
        printf '\n[vlan]\nid=%s\n' "$vlan"
        [ "$kind" != name ] || printf 'parent=%s\n' "$match"
        ntl_network_nm_family 4 1
        ntl_network_nm_family 6 1
    )
    ntl_write "/etc/NetworkManager/system-connections/$id-vlan$vlan.nmconnection" 0600 "$text
"
}

# Réveil par le réseau, pour les services qui ne le règlent pas eux-mêmes.
ntl_network_wake() {
    local rule
    [ "$wol" = 1 ] || return 0
    if [ "$kind" = mac ]; then rule="PermanentMACAddress=$match"; else rule="OriginalName=$match"; fi
    ntl_write "/etc/systemd/network/05-$id.link" 0644 "[Match]
$rule

[Link]
NamePolicy=keep kernel database onboard slot path
AlternativeNamesPolicy=database onboard slot path
MACAddressPolicy=persistent
WakeOnLan=magic
"
}

ntl_network_networkd_addresses() {
    local value
    printf '\n[Network]\n'
    if [ "$dhcp" = 0 ]; then printf 'DHCP=no\n'; elif [ "$NTL_NET_IPV6" = 0 ]; then printf 'DHCP=ipv4\n'; else printf 'DHCP=yes\n'; fi
    [ "$NTL_NET_IPV6" != 0 ] || printf 'LinkLocalAddressing=no\nIPv6AcceptRA=no\n'
    for value in "${addresses[@]}"; do printf 'Address=%s\n' "$value"; done
    for value in "${gateways[@]}"; do printf 'Gateway=%s\n' "$value"; done
    for value in "${servers[@]}"; do printf 'DNS=%s\n' "$value"; done
    [ "${#domains[@]}" -eq 0 ] || printf 'Domains=%s\n' "$(ntl_join ' ' "${domains[@]}")"
}

ntl_network_card_networkd() {
    local text
    text=$(
        if [ "$kind" = mac ]; then printf '[Match]\nPermanentMACAddress=%s\n' "$match"; else printf '[Match]\nName=%s\nType=ether\n' "$match"; fi
        printf '\n[Link]\n'
        [ -z "$mtu" ] || printf 'MTUBytes=%s\n' "$mtu"
        [ "$kind" != pattern ] || printf 'RequiredForOnline=no\n'
        if [ -n "$bare" ]; then printf '\n[Network]\nLinkLocalAddressing=no\n'; else ntl_network_networkd_addresses; fi
        [ "${#vlans[@]}" -eq 0 ] || printf 'VLAN=%s\n' "${vlans[@]}"
    )
    ntl_write "/etc/systemd/network/05-$id.network" 0644 "$text
"
    ntl_network_wake
}

ntl_network_vlan_networkd() {
    local name file=/etc/systemd/network/05-$id-vlan$vlan
    name=$(ntl_network_vlan_name)
    ntl_write "$file.netdev" 0644 "[NetDev]
Name=$name
Kind=vlan
${mtu:+MTUBytes=$mtu
}
[VLAN]
Id=$vlan
"
    ntl_write "$file.network" 0644 "[Match]
Name=$name
$(ntl_network_networkd_addresses)
"
}

ntl_network_card_ifupdown() {
    if [ -z "$bare" ]; then
        ntl_network_wake
        case $kind in
            mac) ntl_network_ifupdown "$id" "mac/$match=$id" ;;
            pattern) ntl_network_ifupdown "$id" "/$match=$id" ;;
            name) ntl_network_ifupdown "$match" "$match" ;;
        esac
    elif [ "$kind" = name ]; then
        ntl_network_wake
        ntl_network_ifupdown_text "auto $match\niface $match inet manual\n${mtu:+    mtu $mtu\n}"
    fi
    if [ "$kind" = name ]; then ntl_network_forget "$match"; fi
}

ntl_network_vlan_ifupdown() {
    if [ "$kind" != name ]; then ntl_warn "VLAN $vlan ignoré : ifupdown demande le nom de la carte."; return 0; fi
    ntl_network_ifupdown "$match.$vlan" "$match.$vlan" "    vlan-raw-device $match\n"
    ntl_network_forget "$match.$vlan"
}

ntl_network_ifupdown_text() {
    mkdir -p /etc/network/interfaces.d
    printf '%b\n' "$1" >>/etc/network/interfaces.d/ntlike
    chmod 0600 /etc/network/interfaces.d/ntlike
    if [ -e /etc/network/interfaces ] && ! grep -Eq '^[[:space:]]*source(-directory)?[[:space:]]+/etc/network/interfaces\.d' /etc/network/interfaces; then
        printf '\nsource /etc/network/interfaces.d/*\n' >>/etc/network/interfaces
    fi
}

# ntl_network_ifupdown NOM AUTO [LIGNES]
ntl_network_ifupdown() {
    local name=$1 address family first text='' lines=${3:-}
    [ -z "$mtu" ] || lines+="    mtu $mtu\n"
    if [ "${#servers[@]}" -gt 0 ]; then
        if command -v resolvconf >/dev/null; then lines+="    dns-nameservers ${servers[*]}\n"; else NTL_NET_SERVERS+=("${servers[@]}"); fi
    fi
    if [ "${#domains[@]}" -gt 0 ]; then
        if command -v resolvconf >/dev/null; then lines+="    dns-search ${domains[*]}\n"; else NTL_NET_DOMAINS+=("${domains[@]}"); fi
    fi
    text+="auto $2\n"
    if [ "$dhcp" = 1 ]; then
        text+="iface $name inet dhcp\n$lines"
        [ "$NTL_NET_IPV6" = 0 ] || text+="iface $name inet6 auto\n"
        lines=''
    fi
    for address in "${addresses[@]}"; do
        case $address in *:*) family=6 ;; *) family=4 ;; esac
        text+="iface $name inet$([ $family = 4 ] || printf 6) static\n    address $address\n$lines"
        first=$(ntl_network_family $family '' "${gateways[@]}" | sed -n 1p)
        if [ -n "$first" ] && [[ $text != *"gateway $first"* ]]; then text+="    gateway $first\n"; fi
        lines=''
    done
    ntl_network_ifupdown_text "$text"
}

# Retire d'/etc/network/interfaces ce qui configure une carte : ifupdown réunirait les deux descriptions.
ntl_network_forget() {
    local file=/etc/network/interfaces
    [ -e "$file" ] || return 0
    awk -v name="$1" '
        /^[[:space:]]*(iface|mapping|auto|allow-[a-z]+|rename|source|source-directory)([[:space:]]|$)/ { skip = 0 }
        $1 == "iface" && $2 == name { skip = 1 }
        ($1 == "auto" || $1 ~ /^allow-/) && NF >= 2 {
            line = $1
            for (i = 2; i <= NF; i++) if ($i != name) line = line " " $i
            if (line == $1) next
            if (line != $0) { print line; next }
        }
        !skip { print }' "$file" >"$file.ntlike"
    cat "$file.ntlike" >"$file"
    rm -f -- "$file.ntlike"
}

# Noms des cartes pour wicked, une par ligne.
ntl_network_wicked_cards() {
    if [ "$kind" = name ]; then printf '%s\n' "$match"
    elif [ "$NTL_MOMENT" != image ]; then ntl_network_cards "$match"
    fi
}

ntl_network_card_wicked() {
    local card cards=() text
    mapfile -t cards < <(ntl_network_wicked_cards)
    if [ "${#cards[@]}" -eq 0 ]; then ntl_warn "Carte $match : wicked demande un nom."; return 0; fi
    for card in "${cards[@]}"; do
        text=''
        [ "$wol" != 1 ] || text="ETHTOOL_OPTIONS='wol g'
"
        ntl_network_wicked "$card" "$text"
    done
}

ntl_network_vlan_wicked() {
    local card cards=()
    mapfile -t cards < <(ntl_network_wicked_cards)
    for card in "${cards[@]}"; do ntl_network_wicked "$card.$vlan" "ETHERDEVICE='$card'
VLAN_ID='$vlan'
"; done
}

# ntl_network_wicked NOM LIGNES
ntl_network_wicked() {
    local name=$1 value number='' method=static text=''
    if [ -n "$bare" ] && [ -z "$vlan" ]; then method=none
    elif [ "$dhcp" = 1 ]; then if [ "$NTL_NET_IPV6" = 0 ]; then method=dhcp4; else method=dhcp; fi
    fi
    if [ "$method" != none ]; then
        for value in "${addresses[@]}"; do
            text+="IPADDR$number='$value'
"
            number=_$((${number#_} + 1))
        done
        for value in "${servers[@]}"; do [[ " ${NTL_NET_SERVERS[*]} " == *" $value "* ]] || NTL_NET_SERVERS+=("$value"); done
        for value in "${domains[@]}"; do [[ " ${NTL_NET_DOMAINS[*]} " == *" $value "* ]] || NTL_NET_DOMAINS+=("$value"); done
    fi
    ntl_write "/etc/sysconfig/network/ifcfg-$name" 0600 "STARTMODE='auto'
BOOTPROTO='$method'
MTU='$mtu'
$2$text"
    text=''
    if [ "$method" != none ]; then
        for value in "${gateways[@]}"; do text+="default $value - $name
"; done
    fi
    if [ -n "$text" ]; then ntl_write "/etc/sysconfig/network/ifroute-$name" 0644 "$text"; else rm -f -- "/etc/sysconfig/network/ifroute-$name"; fi
}

NTL_NET_SERVERS=() NTL_NET_DOMAINS=()

# systemd-networkd ne touche aucune carte sans qu'on la lui décrive : DHCP par défaut si rien d'autre ne le fait. Le nom range ces
# fichiers après ceux que cloud-init ou l'installeur écriraient ensuite.
ntl_network_default() {
    local file name
    for file in /etc/netplan/*.yaml /usr/lib/netplan/*.yaml; do
        if [ "$NTL_NET" = netplan ] && [ -f "$file" ] && grep -Eq '^ *(ethernets|wifis|bonds|bridges) *:' "$file"; then return 0; fi
    done
    for file in /etc/systemd/network/*.network; do if [ -f "$file" ]; then return 0; fi; done
    if [ "$NTL_NET" = netplan ]; then
        local dhcp=1 addresses=() gateways=() servers=() domains=()
        for name in en eth; do
            NTL_NET_ETHERNETS+="    zz-ntlike-$name:\n      match:\n        name: '$name*'\n      optional: true\n$(ntl_network_netplan_addresses)"
        done
    else
        ntl_write /etc/systemd/network/89-ntlike.network 0644 "[Match]
Name=en* eth*
Type=ether

[Link]
RequiredForOnline=no

[Network]
$(if [ "$NTL_NET_IPV6" = 0 ]; then printf 'DHCP=ipv4\nLinkLocalAddressing=no\nIPv6AcceptRA=no'; else printf 'DHCP=yes'; fi)
"
    fi
}

# Écrit ce qui a été réuni et active le service.
ntl_network_end() {
    local text
    ntl_network_write
    if [ "$NTL_NET_RENDERER" = networkd ] && [ "${#NTL_NET_ENTRIES[@]}" -eq 0 ]; then ntl_network_default; fi
    if [ "$NTL_NET" = netplan ] && { [ -n "$NTL_NET_ETHERNETS" ] || [ -n "$NTL_NET_RENDERER" ]; }; then
        text='network:\n  version: 2\n'
        case $NTL_NET_RENDERER in
            networkManager) text+='  renderer: NetworkManager\n' ;;
            networkd) text+='  renderer: networkd\n' ;;
        esac
        [ -z "$NTL_NET_ETHERNETS" ] || text+="  ethernets:\n$NTL_NET_ETHERNETS"
        [ -z "$NTL_NET_VLANS" ] || text+="  vlans:\n$NTL_NET_VLANS"
        ntl_write /etc/netplan/90-ntlike.yaml 0600 "$(printf '%b' "$text")
"
        # cloud-init ne réécrit pas le réseau au premier démarrage.
        if [ "${#NTL_NET_ENTRIES[@]}" -gt 0 ] && [ -d /etc/cloud/cloud.cfg.d ]; then ntl_write /etc/cloud/cloud.cfg.d/99-ntlike-network.cfg 0644 'network: {config: disabled}
'; fi
    fi
    if [ "$((${#NTL_NET_SERVERS[@]} + ${#NTL_NET_DOMAINS[@]}))" -gt 0 ]; then
        ntl_network_dns "${NTL_NET_SERVERS[*]}" "${NTL_NET_DOMAINS[*]}"
        # Le poste reprend ces valeurs à son premier démarrage.
        if [ "$NTL_MOMENT" = image ]; then printf '%s\n%s\n' "${NTL_NET_SERVERS[*]}" "${NTL_NET_DOMAINS[*]}" >/etc/ntlike-dns; fi
    fi
    case ${NTL_NET_RENDERER:-$NTL_NET} in
        networkManager) systemctl enable NetworkManager.service 2>/dev/null || true ;;
        networkd) systemctl enable systemd-networkd.service 2>/dev/null || true ;;
    esac
    if [ -n "$NTL_NET_RENDERER" ] && [ "$NTL_NET" != netplan ]; then
        if [ "$NTL_NET_RENDERER" = networkd ]; then systemctl disable NetworkManager.service 2>/dev/null || true; fi
        systemctl disable wicked.service networking.service 2>/dev/null || true
    fi
    if ntl_live; then ntl_network_apply; fi
}

# Applique la configuration sur un poste en marche.
ntl_network_apply() {
    case $NTL_NET in
        netplan) netplan apply || ntl_warn 'Réseau appliqué au prochain démarrage.' ;;
        networkManager) systemctl restart NetworkManager.service || true ;;
        networkd) systemctl restart systemd-networkd.service || true ;;
        wicked) systemctl reload-or-restart wicked.service || true ;;
        ifupdown) systemctl restart networking.service || true ;;
    esac
}

# Cartes d'un fichier de netplan, isolé dans un dossier : « clé nom… » par ligne, noms, motifs et adresses MAC compris.
ntl_network_planned() {
    local key value names card
    while IFS= read -r key; do
        names=$key
        for value in match.name match.macaddress set-name; do
            value=$(netplan get --root-dir "$1" "ethernets.${key//./\\.}.$value" 2>/dev/null) || value=null
            value=${value//[\"\']/}
            if [ "$value" != null ] && [ -n "$value" ]; then names+=" $value"; fi
        done
        # Les autres noms de la même carte, sur le poste.
        for value in $names; do
            while IFS= read -r card; do names+=" $card $(cat "/sys/class/net/$card/address")"; done < <(ntl_network_cards "$value")
        done
        printf '%s\n' "$names"
    done < <(netplan get --root-dir "$1" ethernets 2>/dev/null | sed -n 's/^\([^[:space:]#].*\):.*/\1/p' | tr -d "\"'")
}

# ntl_network_unplan FICHIER : retire du fichier de l'installeur les cartes que le preset configure. Vrai s'il a changé.
ntl_network_unplan() {
    local file=/etc/netplan/$1.yaml root changed='' names=() ours=() line one name
    root=$(mktemp -d)
    mkdir -p "$root/ours/etc/netplan" "$root/theirs/etc/netplan"
    cp /etc/netplan/90-ntlike.yaml "$root/ours/etc/netplan/"
    cp "$file" "$root/theirs/etc/netplan/"
    set -f
    while IFS= read -r line; do
        # Le DHCP par défaut de NTLike s'efface devant toute autre description.
        [[ $line == zz-ntlike-* ]] || for one in $line; do ours+=("${one,,}"); done
    done < <(ntl_network_planned "$root/ours")
    while IFS= read -r line; do
        read -ra names <<<"${line,,}"
        for name in "${names[@]}"; do
            for one in "${ours[@]}"; do
                # shellcheck disable=SC2053
                if [[ $name == $one || $one == $name ]]; then
                    line=${line%% *}
                    ! netplan set --root-dir "$root/theirs" --origin-hint "$1" "ethernets.${line//./\\.}=null" || changed=1
                    break 2
                fi
            done
        done
    done < <(ntl_network_planned "$root/theirs")
    set +f
    if [ -n "$changed" ]; then
        if [ -e "$root/theirs/etc/netplan/$1.yaml" ] && grep -Eq '^ *(ethernets|wifis|modems|bonds|bridges|vlans|tunnels|renderer) *:' "$root/theirs/etc/netplan/$1.yaml"; then
            cat "$root/theirs/etc/netplan/$1.yaml" >"$file"
        else rm -f -- "$file"
        fi
    fi
    rm -rf -- "$root"
    [ -n "$changed" ]
}

# ntl_network_settle "SERVEURS" "DOMAINES" [LIGNE_HOSTS…] : premier démarrage. Ce que l'installeur a écrit après la construction ne
# s'ajoute pas à la configuration demandée, et ce qu'il a remplacé revient.
ntl_network_settle() {
    local file changed='' card cards=() dns=$1 search=$2 more=''
    shift 2
    if ntl_network_has netplan && [ -e /etc/netplan/90-ntlike.yaml ]; then
        for file in 00-installer-config 01-netcfg 50-cloud-init 00-network-manager-all; do
            if [ -e "/etc/netplan/$file.yaml" ] && ntl_network_unplan "$file"; then changed=1; fi
        done
        if [ -n "$changed" ]; then NTL_NET=netplan; ntl_network_apply; fi
    fi
    if [ -e /etc/network/interfaces.d/ntlike ] && [ -e /etc/network/interfaces ]; then
        mapfile -t cards < <(sed -n 's/^auto //p' /etc/network/interfaces.d/ntlike)
        for file in "${cards[@]}"; do
            case $file in
                /* | mac/*)
                    file=${file%%=*} file=${file#mac/}
                    while IFS= read -r card; do ntl_network_forget "$card"; done < <(ntl_network_cards "${file#/}") ;;
                *) ntl_network_forget "$file" ;;
            esac
        done
    fi
    if [ -e /etc/ntlike-dns ]; then
        { read -r more || true; dns+="${dns:+ }$more"; read -r more || true; search+="${search:+ }$more"; } </etc/ntlike-dns
        rm -f /etc/ntlike-dns
    fi
    dns=${dns% } search=${search% }
    if [ -n "$dns$search" ]; then ntl_network_dns "$dns" "$search"; fi
    [ $# -eq 0 ] || ntl_network_hosts "$@"
}

# ntl_network_dns "SERVEURS" "DOMAINES" : pour tout le système, séparés par des espaces.
ntl_network_dns() {
    local dns=$1 search=$2 text
    if systemctl is-enabled --quiet systemd-resolved.service 2>/dev/null; then
        # « ~. » envoie toutes les questions à ces serveurs, avant ceux du DHCP.
        ntl_write /etc/systemd/resolved.conf.d/90-ntlike.conf 0644 "[Resolve]
${dns:+DNS=$dns
}Domains=$search${dns:+ ~.}
"
        if ntl_live; then systemctl try-restart systemd-resolved.service || true; fi
        # shellcheck disable=SC2086
        [ -n "$dns" ] || ntl_network_local $search
    elif ntl_network_has networkManager; then
        if [ -n "$dns" ] || printf '1.44\n%s\n' "$(NetworkManager --version)" | sort -VC; then
            text="[global-dns]
${search:+searches=${search// /,}
}"
            [ -z "$dns" ] || text+="
[global-dns-domain-*]
servers=${dns// /,}
"
            ntl_write /etc/NetworkManager/conf.d/90-ntlike-dns.conf 0644 "$text"
        else
            # Avant la version 1.44, [global-dns] sans serveur est ignoré : chaque connexion reçoit les domaines quand elle s'ouvre.
            ntl_write /etc/NetworkManager/dispatcher.d/90-ntlike-search 0755 '#!/bin/sh
[ "$2" = up ] && [ "$1" != lo ] && [ -n "$CONNECTION_UUID" ] || exit 0
changed=
for family in ipv4 ipv6; do
    for domain in '"$search"'; do
        case ",$(nmcli -g $family.dns-search connection show "$CONNECTION_UUID" | tr -d " ")," in *",$domain,"*) continue ;; esac
        nmcli connection modify "$CONNECTION_UUID" "+$family.dns-search" "$domain" 2>/dev/null && changed=1
    done
done
[ -z "$changed" ] || nmcli device reapply "$1"
'
        fi
        if ntl_live; then systemctl reload NetworkManager.service || true; fi
    elif [ -e /etc/sysconfig/network/config ]; then
        sed -i -E "s|^NETCONFIG_DNS_STATIC_SERVERS=.*|NETCONFIG_DNS_STATIC_SERVERS=\"$dns\"|; s|^NETCONFIG_DNS_STATIC_SEARCHLIST=.*|NETCONFIG_DNS_STATIC_SEARCHLIST=\"$search\"|" /etc/sysconfig/network/config
        if ntl_live; then netconfig update -f || true; fi
    elif [ -d /etc/resolvconf/resolv.conf.d ]; then
        ntl_write /etc/resolvconf/resolv.conf.d/head 0644 "$(ntl_network_resolv "$dns" "$search")
"
        if ntl_live; then resolvconf -u || true; fi
    else
        # Le client DHCP réécrit /etc/resolv.conf à chaque bail.
        if [ -e /etc/dhcp/dhclient.conf ]; then
            sed -i '/# NTLike$/d' /etc/dhcp/dhclient.conf
            [ -z "$dns" ] || printf 'supersede domain-name-servers %s; # NTLike\n' "${dns// /, }" >>/etc/dhcp/dhclient.conf
            [ -z "$search" ] || printf 'supersede domain-search "%s"; # NTLike\n' "${search// /\", \"}" >>/etc/dhcp/dhclient.conf
        fi
        if [ -e /etc/dhcpcd.conf ]; then
            sed -i '/^static domain_\(name_servers\|search\)=/d' /etc/dhcpcd.conf
            [ -z "$dns" ] || printf 'static domain_name_servers=%s\n' "$dns" >>/etc/dhcpcd.conf
            [ -z "$search" ] || printf 'static domain_search=%s\n' "$search" >>/etc/dhcpcd.conf
        fi
        # Pendant la construction, ce fichier est une copie de celui de la machine ; remplacé, il reste dans l'image.
        if [ -n "$dns" ]; then
            rm -f -- /etc/resolv.conf
            ntl_write /etc/resolv.conf 0644 "$(ntl_network_resolv "$dns" "$search")
"
        fi
    fi
}

ntl_network_resolv() {
    local server
    [ -z "$2" ] || printf 'search %s\n' "$2"
    for server in $1; do printf 'nameserver %s\n' "$server"; done
}

# ntl_network_local DOMAINE… : pour un domaine en « .local », sans serveur DNS choisi. systemd-resolved garde ces noms pour le réseau local
# (mDNS) et ne les demande jamais aux serveurs reçus par les cartes : les programmes s'adressent alors à eux par /etc/resolv.conf, que
# systemd-resolved tient à jour. Pendant la construction, seule une étape qui voit les fichiers de l'image change ce lien.
ntl_network_local() {
    local file=/etc/resolv.conf
    case " ${*,,} " in *[.\ ]local' '*) ;; *) return 0 ;; esac
    ntl_network_multicast
    systemctl is-enabled --quiet systemd-resolved.service 2>/dev/null || return 0
    ntl_network_switch 's/[[:space:]]+resolve([[:space:]]+\[[^]]*\])?([[:space:]]|$)/\2/;/[[:space:]]dns([[:space:]]|$)/!s/[[:space:]]*$/ dns/'
    case $(readlink "$file") in
        */run/systemd/resolve/stub-resolv.conf | */lib/systemd/resolv.conf) ;;
        *) if [ -e "$file" ] || [ -L "$file" ]; then return 0; fi ;;   # absent : systemd-resolved poserait son lien au démarrage
    esac
    ln -sfn ../run/systemd/resolve/resolv.conf "$file"
}

# Un nom que mDNS ne trouve pas est aussi demandé au DNS.
ntl_network_multicast() { ntl_network_switch 's/(mdns[a-z0-9_]*)[[:space:]]+\[NOTFOUND=return\]/\1/'; }

# ntl_network_switch COMMANDE_SED : change la ligne « hosts » de nsswitch.conf, et de celui dont authselect le refait.
ntl_network_switch() {
    local file
    ntl_vendor /etc/nsswitch.conf
    for file in /etc/nsswitch.conf /etc/authselect/user-nsswitch.conf; do
        if [ -e "$file" ]; then sed -i -E --follow-symlinks "/^hosts:/{$1}" "$file"; fi
    done
}

# ntl_network_hosts LIGNE… : ajoutées une seule fois.
ntl_network_hosts() {
    local line
    [ -e /etc/hosts ] || ntl_write /etc/hosts 0644 '127.0.0.1 localhost
::1 localhost
'
    [ -z "$(tail -c 1 /etc/hosts)" ] || echo >>/etc/hosts
    for line in "$@"; do
        if ! grep -Fqx -- "$line" /etc/hosts; then printf '%s\n' "$line" >>/etc/hosts; fi
    done
}

# IPv6 refusé par le noyau ; NetworkManager le rétablirait sur ses cartes, d'où aussi « ipv6.disable=1 » au démarrage.
ntl_network_ipv6_off() {
    ntl_write /etc/sysctl.d/90-ntlike-ipv6.conf 0644 '-net.ipv6.conf.all.disable_ipv6 = 1
-net.ipv6.conf.default.disable_ipv6 = 1
'
    if [ -e /etc/default/ufw ]; then sed -i 's/^IPV6=.*/IPV6=no/' /etc/default/ufw; fi
    if ntl_live; then sysctl -q -p /etc/sysctl.d/90-ntlike-ipv6.conf || true; fi
}

# Dossier des certificats lus par les services réseau, avec l'étiquette SELinux attendue.
ntl_network_certificates() { if [ "$NTL_FAMILY" = redhat ]; then printf /etc/pki/ntlike; else printf /etc/ssl/ntlike; fi; }

# Valeur d'une clé de NetworkManager.
ntl_network_nm_value() {
    local text=${1//\\/\\\\}
    case $text in ' '*) text='\s'${text# } ;; esac
    printf '%s' "$text"
}

ntl_hex() { printf '%s' "$1" | od -An -v -tx1 | tr -d ' \n'; }

# ntl_network_wifi NUMÉRO ssid=… security=open|wpa2|wpa3|enterprise|enterpriseCertificate [identity=…] [authority=1] [certificate=1] [hidden=1] [auto=0]
# La clé est dans la variable WIFI_NUMÉRO, les certificats dans les entrées wifi-NUMÉRO-ca et wifi-NUMÉRO-p12.
ntl_network_wifi() {
    local number=$1 option ssid='' security=wpa2 identity='' authority='' certificate='' hidden='' auto=1 folder text byte
    local -n key=WIFI_$1
    shift
    for option in "$@"; do printf -v "${option%%=*}" '%s' "${option#*=}"; done
    folder=$(ntl_network_certificates)
    if [ -n "$authority$certificate" ]; then install -d -m 0755 "$folder"; fi
    if [ -n "$authority" ]; then ntl_copy "wifi-$number-ca" "$folder/wifi-$number-ca.pem"; authority=$folder/wifi-$number-ca.pem; chmod 0644 "$authority"; fi
    if [ -n "$certificate" ]; then ntl_copy "wifi-$number-p12" "$folder/wifi-$number.p12"; certificate=$folder/wifi-$number.p12; chmod 0600 "$certificate"; fi
    if ntl_network_has networkManager; then
        text=$ssid
        # Octets séparés par « ; » : la seule écriture sans ambiguïté pour un nom quelconque.
        if [[ ! $ssid =~ ^[A-Za-z][A-Za-z0-9_.-]*$ ]]; then
            text=''
            while read -r byte; do text+="$byte;"; done < <(printf '%s' "$ssid" | od -An -v -tu1 -w1)
        fi
        ntl_write "/etc/NetworkManager/system-connections/ntlike-wifi-$number.nmconnection" 0600 "$(
            printf '[connection]\nid=%s\ntype=wifi\n' "$(ntl_network_nm_value "$ssid")"
            [ "$auto" != 0 ] || printf 'autoconnect=false\n'
            printf '\n[wifi]\nmode=infrastructure\nssid=%s\n' "$text"
            [ "$hidden" != 1 ] || printf 'hidden=true\n'
            case $security in
                wpa2) printf '\n[wifi-security]\nkey-mgmt=wpa-psk\npsk=%s\n' "$(ntl_network_nm_value "$key")" ;;
                wpa3) printf '\n[wifi-security]\nkey-mgmt=sae\npsk=%s\n' "$(ntl_network_nm_value "$key")" ;;
                enterprise*)
                    printf '\n[wifi-security]\nkey-mgmt=wpa-eap\n\n[802-1x]\nidentity=%s\n' "$(ntl_network_nm_value "$identity")"
                    [ -z "$authority" ] || printf 'ca-cert=%s\n' "$authority"
                    if [ "$security" = enterprise ]; then
                        printf 'eap=peap;\nphase2-auth=mschapv2\npassword=%s\n' "$(ntl_network_nm_value "$key")"
                    else
                        printf 'eap=tls;\nclient-cert=%s\nprivate-key=%s\nprivate-key-password=%s\n' "$certificate" "$certificate" "$(ntl_network_nm_value "$key")"
                    fi ;;
            esac
            printf '\n[ipv4]\nmethod=auto\n\n[ipv6]\nmethod=%s\n' "$(if [ "${NTL_NET_IPV6:-1}" = 0 ]; then echo disabled; else echo auto; fi)"
        )
"
        if ntl_live; then nmcli connection reload || true; fi
        return 0
    fi
    NTL_NET_WIFI+="network={
    ssid=$(ntl_hex "$ssid")
$(
        [ "$hidden" != 1 ] || echo '    scan_ssid=1'
        [ "$auto" != 0 ] || echo '    disabled=1'
        case $security in
            open) echo '    key_mgmt=NONE' ;;
            wpa2) printf '    key_mgmt=WPA-PSK WPA-PSK-SHA256\n    psk=%s\n' "$(ntl_network_psk "$key")" ;;
            wpa3) printf '    key_mgmt=SAE\n    ieee80211w=2\n    sae_password="%s"\n' "$key" ;;
            enterprise*)
                printf '    key_mgmt=WPA-EAP WPA-EAP-SHA256\n    identity=%s\n' "$(ntl_hex "$identity")"
                [ -z "$authority" ] || printf '    ca_cert="%s"\n' "$authority"
                if [ "$security" = enterprise ]; then
                    printf '    eap=PEAP\n    phase2="auth=MSCHAPV2"\n    password="%s"\n' "$key"
                else
                    printf '    eap=TLS\n    private_key="%s"\n    private_key_passwd="%s"\n' "$certificate" "$key"
                fi ;;
        esac
    )
}
"
}
NTL_NET_WIFI=''

ntl_network_psk() { if [[ $1 =~ ^[0-9A-Fa-f]{64}$ ]]; then printf '%s' "$1"; else printf '"%s"' "$1"; fi; }

# Sans NetworkManager : wpa_supplicant démarre avec chaque carte Wi-Fi qui apparaît, systemd-networkd demande son adresse.
ntl_network_wifi_end() {
    [ -n "$NTL_NET_WIFI" ] || return 0
    ntl_provide wpa_supplicant wpasupplicant wpa_supplicant wpa_supplicant wpa_supplicant || true
    ntl_write /etc/wpa_supplicant/ntlike.conf 0600 "ctrl_interface=/run/wpa_supplicant
$NTL_NET_WIFI"
    ntl_write /etc/systemd/system/ntlike-wifi@.service 0644 '[Unit]
Description=Wi-Fi (%I)
BindsTo=sys-subsystem-net-devices-%i.device
After=sys-subsystem-net-devices-%i.device
Before=network.target
Wants=network.target

[Service]
ExecStart=/bin/sh -c "exec wpa_supplicant -c /etc/wpa_supplicant/ntlike.conf -i %I -D nl80211,wext"
Restart=on-failure
RestartSec=5
'
    # shellcheck disable=SC2016
    ntl_write /etc/udev/rules.d/90-ntlike-wifi.rules 0644 'ACTION=="add", SUBSYSTEM=="net", ENV{DEVTYPE}=="wlan", TAG+="systemd", ENV{SYSTEMD_WANTS}+="ntlike-wifi@$name.service"
'
    ntl_write /etc/systemd/network/06-ntlike-wifi.network 0644 "[Match]
Type=wlan

[Link]
RequiredForOnline=no

[Network]
DHCP=$(if [ "${NTL_NET_IPV6:-1}" = 0 ]; then echo ipv4; else echo yes; fi)
IgnoreCarrierLoss=3s
"
    systemctl enable systemd-networkd.service 2>/dev/null || true
    if ntl_live; then udevadm control --reload || true; udevadm trigger --action=add --subsystem-match=net || true; systemctl restart systemd-networkd.service || true; fi
}

# ntl_network_import ENTRÉE FICHIER : connexion NetworkManager, netplan, WireGuard ou OpenVPN, d'après son extension.
ntl_network_import() {
    local file=$2 name=${2%.*} from=$NTL_DIR/inputs/$1
    case ${file,,} in
        *.nmconnection)
            ntl_provide NetworkManager network-manager NetworkManager NetworkManager networkmanager || true
            ntl_copy "$1" "/etc/NetworkManager/system-connections/$file"
            chown root:root "/etc/NetworkManager/system-connections/$file"
            chmod 0600 "/etc/NetworkManager/system-connections/$file"
            if ntl_live; then nmcli connection reload || true; fi ;;
        *.yaml | *.yml)
            ntl_network_has netplan || ntl_warn "« $file » sans effet : netplan absent."
            ntl_copy "$1" "/etc/netplan/$name.yaml"
            chown root:root "/etc/netplan/$name.yaml"
            chmod 0600 "/etc/netplan/$name.yaml"
            if ntl_live && ntl_network_has netplan; then netplan apply || true; fi ;;
        *.ovpn)
            ntl_provide openvpn openvpn openvpn openvpn openvpn || true
            name=$(ntl_network_unit_name "$name")
            ntl_copy "$1" "/etc/openvpn/client/$name.conf"
            chown root:root "/etc/openvpn/client/$name.conf"
            chmod 0600 "/etc/openvpn/client/$name.conf"
            if grep -Eq '^[[:space:]]*auth-user-pass[[:space:]]*$' "$from"; then
                ntl_warn "« $file » : identifiants demandés, la connexion ne démarre pas seule."
            else
                systemctl enable "openvpn-client@$name.service" || ntl_warn "« $file » ne démarre pas seule : service absent."
                if ntl_live; then systemctl --no-block restart "openvpn-client@$name.service" || true; fi
            fi
            if grep -Eq '^[[:space:]]*(ca|cert|key|tls-auth|tls-crypt|pkcs12)[[:space:]]+[^/[[:space:]]' "$from"; then ntl_warn "« $file » désigne des fichiers voisins, à copier dans /etc/openvpn/client."; fi ;;
        *.conf)
            grep -Eqi '^[[:space:]]*\[Interface\]' "$from" || ntl_fail "« $file » n'est pas une configuration WireGuard."
            ntl_provide wg-quick wireguard-tools wireguard-tools wireguard-tools wireguard-tools || true
            name=$(ntl_network_unit_name "$name")
            name=${name:0:15}
            ntl_copy "$1" "/etc/wireguard/$name.conf"
            chown root:root "/etc/wireguard/$name.conf"
            chmod 0600 "/etc/wireguard/$name.conf"
            chmod 0700 /etc/wireguard
            systemctl enable "wg-quick@$name.service" || ntl_warn "« $file » ne démarre pas seule : service absent."
            if ntl_live; then systemctl --no-block restart "wg-quick@$name.service" || true; fi ;;
        *) ntl_fail "« $file » : format inconnu." ;;
    esac
}

ntl_network_unit_name() { printf '%s' "$1" | tr -c 'A-Za-z0-9_=+.-' '-'; }

# ntl_environment_set NOM VALEUR : variable de tous les utilisateurs ; valeur vide = retirée.
ntl_environment_set() {
    ntl_vendor /etc/environment
    [ ! -e /etc/environment ] || sed -i "/^[[:space:]]*\(export[[:space:]][[:space:]]*\)\{0,1\}$1=/d" /etc/environment
    [ -z "$2" ] || printf '%s="%s"\n' "$1" "$2" >>/etc/environment
}

# ntl_network_proxy ADRESSE ADRESSE_AUTOMATIQUE [EXCEPTION…] : système, gestionnaires de paquets, bureau.
ntl_network_proxy() {
    local url=${1%/} auto=$2 name value direct='localhost,127.0.0.1,::1' text='' address host port folder
    shift 2
    for value in "$@"; do direct+=",$value"; done
    for name in http_proxy https_proxy HTTP_PROXY HTTPS_PROXY; do ntl_environment_set "$name" "$url"; done
    for name in no_proxy NO_PROXY; do ntl_environment_set "$name" "${url:+$direct}"; done
    if [ -n "$url" ]; then
        ntl_write /etc/systemd/system.conf.d/90-ntlike-proxy.conf 0644 "[Manager]
DefaultEnvironment=\"http_proxy=${url//%/%%}\" \"https_proxy=${url//%/%%}\" \"no_proxy=$direct\"
"
        case $NTL_FAMILY in
            debian)
                text="Acquire::http::Proxy \"$url\";
Acquire::https::Proxy \"$url\";
"
                for value in "$@"; do
                    case $value in *'*'* | .* | */*) ;; *) text+="Acquire::http::Proxy::$value \"DIRECT\";
Acquire::https::Proxy::$value \"DIRECT\";
" ;; esac
                done
                ntl_write /etc/apt/apt.conf.d/90ntlike-proxy 0644 "$text" ;;
            redhat)
                [ -e /etc/dnf/dnf.conf ] || ntl_write /etc/dnf/dnf.conf 0644 '[main]
'
                text=$(PROXY=$url awk '
                    /^proxy[[:space:]]*=/ { next }
                    { print }
                    /^\[main\]/ { print "proxy=" ENVIRON["PROXY"]; done = 1 }
                    END { if (!done) print "[main]\nproxy=" ENVIRON["PROXY"] }' /etc/dnf/dnf.conf)
                printf '%s\n' "$text" >/etc/dnf/dnf.conf ;;
            suse)
                ntl_write /etc/sysconfig/proxy 0644 "PROXY_ENABLED=\"yes\"
HTTP_PROXY=\"$url\"
HTTPS_PROXY=\"$url\"
NO_PROXY=\"$direct\"
" ;;
        esac
    fi
    # Bureau : base dconf du système (GNOME, Cinnamon, MATE, Budgie, Xfce) et réglages de KDE.
    address=${url#*://} address=${address##*@}
    host=${address%:*} port=${address##*:}
    [[ $port =~ ^[0-9]+$ ]] || host=$address port=80
    if [ -d /usr/share/glib-2.0/schemas ] && [ -e /usr/share/glib-2.0/schemas/org.gnome.system.proxy.gschema.xml ]; then
        text='[system/proxy]
'
        if [ -n "$auto" ]; then text+="mode='auto'
autoconfig-url='$auto'
"; else text+="mode='manual'
"; fi
        name=''
        for value in ${direct//,/ }; do name+="${name:+, }'$value'"; done
        text+="ignore-hosts=[$name]
"
        if [ -n "$url" ]; then
            for name in http https; do text+="
[system/proxy/$name]
host='$host'
port=$port
"; done
        fi
        folder=$(ntl_network_dconf)
        ntl_write "$folder/90-ntlike-proxy" 0644 "$text"
        if command -v dconf >/dev/null; then dconf update; else ntl_warn 'Proxy du bureau : programme dconf absent.'; fi
    fi
    if [ -d /usr/share/plasma ] || [ -e /etc/xdg/kioslaverc ]; then
        if [ -n "$auto" ]; then text="ProxyType=2
Proxy Config Script=$auto"; else text="ProxyType=1
httpProxy=http://$host $port
httpsProxy=http://$host $port
NoProxyFor=$direct"; fi
        ntl_write /etc/xdg/kioslaverc 0644 "[Proxy Settings]
$text
"
    fi
}

# Dossier de la première base dconf du système, déclarée au besoin dans le profil des utilisateurs.
ntl_network_dconf() {
    local name=''
    if [ -e /etc/dconf/profile/user ]; then name=$(sed -n 's/^system-db://p' /etc/dconf/profile/user | sed -n 1p); fi
    if [ -z "$name" ]; then
        name=local
        mkdir -p /etc/dconf/profile
        if [ -e /etc/dconf/profile/user ]; then echo "system-db:$name" >>/etc/dconf/profile/user; else printf 'user-db:user\nsystem-db:%s\n' "$name" >/etc/dconf/profile/user; fi
    fi
    printf '/etc/dconf/db/%s.d' "$name"
}
