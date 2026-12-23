# Imprimantes (linux.printers). Un service d'impression privé, sur une prise de fichier que rien d'autre ne connaît, crée les files dans
# /etc/cups ; celui du poste est arrêté le temps de l'étape.
#
# NTL_CUPS        : dossier du service privé ; vide quand la commande s'adresse à celui du poste.
# NTL_CUPS_LOGINS : « imprimante=VARIABLE=compte » dont l'adresse reçoit le mot de passe quand plus rien n'écrit printers.conf.
# NTL_CUPS_UNITS  : unités du poste à remettre en marche.
NTL_CUPS='' NTL_CUPS_LOGINS=() NTL_CUPS_UNITS=()
NTL_CUPS_LATER=/var/lib/ntlike-printers

# ntl_printers_packages [smb] [kerberos] [mdns] [package=NOM…] : ce qui manque, rien si tout est là.
ntl_printers_packages() {
    local item needed=() useful=() request=()
    case $NTL_FAMILY in
        debian) needed=(cups) useful=(cups-filters) ;;
        redhat) needed=(cups) useful=(cups-filters) ;;
        suse) needed=(cups cups-client) useful=(cups-filters) ;;
        arch) needed=(cups) useful=(cups-filters ghostscript) ;;
    esac
    for item in "$@"; do
        case $item in
            smb) case $NTL_FAMILY in debian | arch) needed+=(smbclient) ;; *) needed+=(samba-client) ;; esac ;;
            kerberos) case $NTL_FAMILY in redhat | suse) useful+=(samba-krb5-printing) ;; esac ;;
            mdns) case $NTL_FAMILY in debian) useful+=(avahi-daemon libnss-mdns) ;; *) useful+=(avahi nss-mdns) ;; esac ;;
            package=*) needed+=("${item#*=}") ;;
        esac
    done
    for item in "${needed[@]}"; do ntl_installed "$item" || request+=(package "$item"); done
    for item in "${useful[@]}"; do ntl_installed "$item" || request+=(group "$item"); done
    [ "${#request[@]}" -eq 0 ] || ntl_packages_install "${request[@]}"
}

ntl_printers_begin() {
    local unit
    [ -x /usr/sbin/cupsd ] || ntl_fail "Service d'impression absent (cups)."
    if ntl_live; then
        for unit in cups-browsed.service cups.path cups.socket cups.service; do
            if systemctl -q is-active "$unit"; then NTL_CUPS_UNITS=("$unit" "${NTL_CUPS_UNITS[@]}"); fi
        done
        [ "${#NTL_CUPS_UNITS[@]}" -eq 0 ] || systemctl stop cups-browsed.service cups.path cups.socket cups.service 2>/dev/null || true
    fi
    # /run est souvent monté sans droit d'exécution. La copie du programme échappe au profil AppArmor de l'original, qui refuserait ce dossier.
    NTL_CUPS=$(mktemp -d /var/cache/ntlike-cups.XXXXXX)
    chmod 0755 "$NTL_CUPS"
    mkdir -p "$NTL_CUPS/cache" "$NTL_CUPS/spool/tmp" "$NTL_CUPS/state/certs"
    cp -- /usr/sbin/cupsd "$NTL_CUPS/cupsd"
    printf '%s\n' "Listen $NTL_CUPS/socket" 'LogLevel warn' 'MaxLogSize 0' 'Browsing No' 'WebInterface No' \
        '<Location />' 'Order allow,deny' 'Allow all' '</Location>' \
        '<Policy default>' 'JobPrivateAccess all' 'JobPrivateValues none' 'SubscriptionPrivateAccess all' 'SubscriptionPrivateValues none' \
        '<Limit All>' 'Order allow,deny' 'Allow all' '</Limit>' '</Policy>' >"$NTL_CUPS/cupsd.conf"
    {
        if [ -e /etc/cups/cups-files.conf ]; then
            grep -vE '^[[:space:]]*(ServerRoot|CacheDir|RequestRoot|StateDir|TempDir|AccessLog|ErrorLog|PageLog)[[:space:]]' /etc/cups/cups-files.conf || true
        fi
        printf '%s\n' 'ServerRoot /etc/cups' "CacheDir $NTL_CUPS/cache" "RequestRoot $NTL_CUPS/spool" "TempDir $NTL_CUPS/spool/tmp" \
            "StateDir $NTL_CUPS/state" "AccessLog $NTL_CUPS/access_log" "ErrorLog $NTL_CUPS/error_log" "PageLog $NTL_CUPS/page_log"
    } >"$NTL_CUPS/cups-files.conf"
    "$NTL_CUPS/cupsd" -f -c "$NTL_CUPS/cupsd.conf" -s "$NTL_CUPS/cups-files.conf" </dev/null >"$NTL_CUPS/output" 2>&1 &
    NTL_CUPS_PROCESS=$!
    trap 'ntl_printers_stop' EXIT
    export CUPS_SERVER=$NTL_CUPS/socket
    for ((unit = 0; unit < 100; unit++)); do
        if grep -qx 'scheduler is running' <<<"$(LC_ALL=C lpstat -r 2>/dev/null)"; then return 0; fi
        kill -0 "$NTL_CUPS_PROCESS" 2>/dev/null || break
        sleep 0.1
    done
    cat -- "$NTL_CUPS/output" "$NTL_CUPS/error_log" 2>/dev/null || true
    ntl_fail "Le service d'impression ne démarre pas."
}

# Arrête le service privé, efface son dossier et remet celui du poste en marche.
ntl_printers_stop() {
    trap - EXIT
    unset CUPS_SERVER
    if [ -n "$NTL_CUPS" ]; then
        kill "$NTL_CUPS_PROCESS" 2>/dev/null || true
        wait "$NTL_CUPS_PROCESS" 2>/dev/null || true
        ntl_printers_logins
        # Chaque poste calcule les siens : des files partagées de même identifiant se confondraient sur le réseau.
        if ! ntl_live && [ -e /etc/cups/printers.conf ]; then sed -i '/^UUID /d' /etc/cups/printers.conf; fi
        rm -rf --one-file-system -- "${NTL_CUPS:?}"
        rm -f -- /etc/cups/*.O /etc/cups/ppd/*.O
        NTL_CUPS=''
        if command -v restorecon >/dev/null; then restorecon -R /etc/cups 2>/dev/null || true; fi
    fi
    if ntl_live; then
        systemctl daemon-reload || true
        systemctl start cups.service "${NTL_CUPS_UNITS[@]}" || true
        NTL_CUPS_UNITS=()
    fi
}

# Le service démarre avec le poste ; s'il est déjà en marche, il relit sa configuration.
ntl_printers_enable() {
    local unit
    for unit in cups.service cups.socket cups.path; do
        if [ -e "/usr/lib/systemd/system/$unit" ] || [ -e "/lib/systemd/system/$unit" ]; then systemctl --root=/ enable "$unit" || true; fi
    done
    if ntl_live; then systemctl restart cups.service || true; fi
}

# lpadmin, sans ses rappels sur les pilotes ; son message sert d'erreur.
ntl_lpadmin() {
    local text code=0
    text=$(LC_ALL=C.UTF-8 lpadmin "$@" 2>&1) || code=$?
    text=$(grep -v 'are deprecated and will stop working' <<<"$text") || true
    [ -z "$text" ] || printf '%s\n' "$text"
    return "$code"
}

# Modèles du système. « lpinfo » renonce après une minute de silence : sur un poste lent, le catalogue est d'abord établi sans lui.
ntl_printer_models() {
    local text
    if ! text=$(LC_ALL=C.UTF-8 lpinfo -m 2>/dev/null); then
        [ -z "$NTL_CUPS" ] || CUPS_CACHEDIR=$NTL_CUPS/cache CUPS_SERVERROOT=/etc/cups /usr/lib/cups/daemon/cups-driverd list 1 0 '' >/dev/null 2>&1 || true
        text=$(LC_ALL=C.UTF-8 lpinfo -m) || ntl_warn 'Liste des pilotes illisible.'
    fi
    printf '%s\n' "$text"
}

# ntl_printer_model TEXTE : identifiant de « lpinfo -m » ; un nom de modèle en désigne un, de préférence celui qui est recommandé.
ntl_printer_model() {
    local found
    case $1 in raw | everywhere | *:/* | *.ppd | *.ppd.gz) printf '%s\n' "$1"; return 0 ;; esac
    found=$(ntl_printer_models | NTL_MODEL=$1 awk '
        function rank(name) { return name == wanted ? 1 : index(name, wanted " ") == 1 || index(name, wanted ",") == 1 ? 2 : index(name, wanted) ? 3 : 9 }
        BEGIN { wanted = tolower(ENVIRON["NTL_MODEL"]); best = 9 }
        {
            id = $1; name = tolower(substr($0, length(id) + 2)); level = rank(name)
            if (level < 9 && name !~ /recommended/) level += 0.5
            if (level < best) { best = level; chosen = id }
        }
        END { print chosen }')
    [ -n "$found" ] || return 1
    printf '%s\n' "$found"
}

# ntl_printer CLÉ=VALEUR… : crée ou modifie une file.
# name, uri, model (« everywhere » : demandé à l'imprimante) ou ppd (nom dans inputs), location, description, paper, sides (one, long, short),
# color (0, 1), option (NOM=VALEUR), allow, deny, shared (0, 1), default (1), auth, account et secret (variable du mot de passe).
ntl_printer() {
    local pair name='' uri='' model='' ppd='' location='' description='' paper='' sides='' color='' shared=0 default='' auth='' account='' secret=''
    local options=() allow=() deny=() driver=() arguments=()
    for pair in "$@"; do
        case $pair in
            name=*) name=${pair#*=} ;; uri=*) uri=${pair#*=} ;; model=*) model=${pair#*=} ;; ppd=*) ppd=${pair#*=} ;;
            location=*) location=${pair#*=} ;; description=*) description=${pair#*=} ;; paper=*) paper=${pair#*=} ;;
            sides=*) sides=${pair#*=} ;; color=*) color=${pair#*=} ;; option=*) options+=(-o "${pair#*=}") ;;
            allow=*) allow+=("${pair#*=}") ;; deny=*) deny+=("${pair#*=}") ;; shared=*) shared=${pair#*=} ;; default=*) default=${pair#*=} ;;
            auth=*) auth=${pair#*=} ;; account=*) account=${pair#*=} ;; secret=*) secret=${pair#*=} ;;
        esac
    done
    if [ -n "$ppd" ]; then
        ppd=$NTL_DIR/inputs/$ppd
        if [ "$(od -An -N2 -tx1 -- "$ppd" | tr -d ' ')" = 1f8b ]; then gzip -dc -- "$ppd" >"$NTL_CUPS/driver.ppd"; ppd=$NTL_CUPS/driver.ppd; fi
        driver=(-P "$ppd")
    else
        driver=(-m "$(ntl_printer_model "$model")") || { printf '%s\n' "Modèle inconnu : $model"; return 1; }
    fi
    arguments=(-p "$name" -v "$uri" "${driver[@]}" -D "${description:-$name}" -L "$location")
    if [ "$shared" = 1 ]; then arguments+=(-o printer-is-shared=true); else arguments+=(-o printer-is-shared=false); fi
    if [ "${#allow[@]}" -gt 0 ]; then arguments+=(-u "allow:$(ntl_printer_names "${allow[@]}")")
    elif [ "${#deny[@]}" -gt 0 ]; then arguments+=(-u "deny:$(ntl_printer_names "${deny[@]}")")
    else arguments+=(-u allow:all); fi
    arguments+=(-o "auth-info-required=${auth:-none}")
    ntl_lpadmin "${arguments[@]}" -E || return 1
    # Une imprimante du même nom, laissée en attente par une construction précédente, la remplacerait au démarrage.
    [ -z "$NTL_CUPS" ] || ntl_printer_forget "$name"
    case $uri in usb://*) ntl_printer_usb "$uri" ;; esac
    ntl_printer_defaults "$name" "$paper" "$sides" "$color"
    [ "${#options[@]}" -eq 0 ] || ntl_lpadmin -p "$name" "${options[@]}" || ntl_warn "Options refusées par $name."
    [ -z "$default" ] || ntl_lpadmin -d "$name"
    case $auth:$uri in negotiate:smb:*) ntl_printer_kerberos ;; esac
    if [ -n "$secret" ]; then NTL_CUPS_LOGINS+=("$name=$secret=$account"); fi
    ntl_printer_filters "$name"
}

# ipp-usb prend les imprimantes USB qui savent s'en servir, et la file du pilote classique ne les trouverait plus : il laisse ce modèle.
ntl_printer_usb() {
    local model=${1#usb://} file=/etc/ipp-usb/quirks/ntlike.conf
    [ -x /usr/sbin/ipp-usb ] || [ -x /usr/bin/ipp-usb ] || return 0
    model=${model%%\?*}
    case $model in Unknown/* | */) return 0 ;; */*) model=${model#*/} ;; *) return 0 ;; esac
    printf -v model '%b' "${model//%/\\x}"
    # La marque n'a pas la même écriture des deux côtés (« HP », « HP Inc. »).
    model="[*$(sed 's/[\\*?]/\\&/g' <<<"$model")]"
    if [ -e "$file" ] && grep -qxF -- "$model" "$file"; then return 0; fi
    install -d -m 0755 /etc/ipp-usb/quirks
    printf '%s\n  blacklist = true\n' "$model" >>"$file"
    if ntl_live; then systemctl try-restart ipp-usb.service || true; fi
}

# Envoi à un serveur Windows avec le ticket de l'utilisateur : le programme de Samba qui prend son identité, exécuté par root seul. Fedora,
# RHEL et openSUSE le mettent en place eux-mêmes.
ntl_printer_kerberos() {
    local file backend=/usr/lib/cups/backend/smb
    [ "$NTL_FAMILY" = debian ] || [ "$NTL_FAMILY" = arch ] || return 0
    for file in /usr/libexec/samba/smbspool_krb5_wrapper /usr/lib/samba/smbspool_krb5_wrapper /usr/lib/*/samba/smbspool_krb5_wrapper; do
        if [ -x "$file" ]; then
            if [ "$NTL_FAMILY" = debian ] && [ -z "$(dpkg-divert --list "$backend")" ]; then dpkg-divert --local --rename --divert "$backend.distrib" --add "$backend"; fi
            rm -f -- "$backend"
            install -m 0700 -- "$file" "$backend"
            return 0
        fi
    done
    ntl_warn "Impression avec le ticket de l'utilisateur impossible : smbspool_krb5_wrapper absent."
}

# Liste « nom,nom » de lpadmin : la barre oblique inverse et l'espace y ont un sens. Un nom seul n'est pas une liste, et y reste tel quel.
ntl_printer_names() {
    local name text=''
    [ $# -ne 1 ] || { printf '%s' "$1"; return 0; }
    for name in "$@"; do
        name=${name//\\/\\\\}
        text+=,${name// /\\ }
    done
    printf '%s' "${text#,}"
}

# ntl_printer_defaults IMPRIMANTE PAPIER RECTO-VERSO COULEUR : dans les mots du pilote quand il en a, sinon dans ceux d'IPP.
ntl_printer_defaults() {
    local name=$1 paper=$2 sides=$3 color=$4 line key label choices choice wanted found=' ' set=()
    [ -n "$paper$sides$color" ] || return 0
    while IFS= read -r line; do
        case $line in */*': '*) ;; *) continue ;; esac
        key=${line%%/*} label=${line#*/} choices=" ${line##*: } "
        choices=${choices// \*/ } label=${label%%: *} wanted=''
        case $key in
            PageSize)
                [ -n "$paper" ] || continue
                for choice in $choices; do if [ "${choice,,}" = "${paper,,}" ]; then wanted=$choice; fi; done
                [ -n "$wanted" ] || { ntl_warn "$name : papier $paper inconnu du pilote."; continue; }
                found+='paper ' ;;
            Duplex | *[!n]Duplex)
                [ -n "$sides" ] || continue
                case $sides in one) line='None Simplex SimplexNoTumble Off 1Sided OneSided False' ;; long) line='DuplexNoTumble LongEdge Long 2SidedLong' ;; *) line='DuplexTumble ShortEdge Short 2SidedShort' ;; esac
                wanted=$(ntl_printer_choice "$choices" "$line") || continue
                found+='sides ' ;;
            ColorModel | ColorMode | HPColorMode | Color | ColorCorrection | CNColorMode | SelectColor | ARCMode)
                [ -n "$color" ] || continue
                case $color in 1) line='RGB CMYK CMY Color Colour ICC Auto True CMColor' ;; *) line='Gray KGray Grayscale FastGray Monochrome Mono Black BlackAndWhite BW K CMBW False' ;; esac
                wanted=$(ntl_printer_choice "$choices" "$line") || continue
                found+='color ' ;;
            *)
                # Module recto-verso déclaré absent : le choix du recto-verso resterait sans effet.
                case $sides:${key,,}/${label,,} in long:*duplex* | short:*duplex*) wanted=$(ntl_printer_choice "$choices" 'True Installed') || continue ;; *) continue ;; esac ;;
        esac
        set+=(-o "$key=$wanted")
    done < <(LC_ALL=C.UTF-8 lpoptions -p "$name" -l 2>/dev/null)
    case $found in *' paper '*) ;; *) [ -z "$paper" ] || set+=(-o "media-default=$paper") ;; esac
    if [ -n "$sides" ]; then case $sides in one) set+=(-o sides-default=one-sided) ;; long) set+=(-o sides-default=two-sided-long-edge) ;; *) set+=(-o sides-default=two-sided-short-edge) ;; esac; fi
    if [ -n "$color" ]; then if [ "$color" = 1 ]; then set+=(-o print-color-mode-default=color); else set+=(-o print-color-mode-default=monochrome); fi; fi
    [ "${#set[@]}" -eq 0 ] || ntl_lpadmin -p "$name" "${set[@]}" || ntl_warn "Réglages refusés par $name."
}

# ntl_printer_choice CHOIX CANDIDATS : premier candidat que le pilote propose, dans son écriture.
ntl_printer_choice() {
    local wanted choice
    for wanted in $2; do
        for choice in $1; do if [ "${choice,,}" = "${wanted,,}" ]; then printf '%s' "$choice"; return 0; fi; done
    done
    return 1
}

# Programmes que le pilote demande et que le système n'a pas : la file existerait sans rien imprimer.
ntl_printer_filters() {
    local file filter found=''
    # CUPS garde l'écriture du nom d'une file qui existait déjà.
    for file in /etc/cups/ppd/*.ppd; do [ "${file,,}" != "/etc/cups/ppd/${1,,}.ppd" ] || found=$file; done
    [ -r "$found" ] || return 0
    while IFS= read -r filter; do
        case $filter in '' | -) continue ;; /*) ;; *) filter=/usr/lib/cups/filter/$filter ;; esac
        [ -x "$filter" ] || ntl_warn "$1 : le pilote demande ${filter##*/}, absent de l'image."
    done < <(sed -nE 's/^\*cupsFilter2?: *"([^"]*)".*/\1/p' "$found" | awk '{ print $NF }' | sort -u)
}

# Compte et mot de passe rejoignent l'adresse dans printers.conf, lisible par root seul ; CUPS les cache dans tout ce qu'il montre.
ntl_printers_logins() {
    local item name variable account
    for item in "${NTL_CUPS_LOGINS[@]}"; do
        name=${item%%=*} item=${item#*=} variable=${item%%=*} account=${item#*=}
        account=$(ntl_url_encode "$account"):$(ntl_url_encode "${!variable}")@
        # CUPS ne distingue pas les majuscules, et garde l'écriture du nom d'une file qui existait déjà.
        (umask 077; NTL_LOGIN=$account LC_ALL=C awk -v name="$name" '
            /^<(Default)?Printer / { inside = tolower($2) == tolower(name) ">" }
            inside && /^DeviceURI / { done = 1; at = index($2, "://"); rest = substr($2, at + 3); sub(/^[^\/]*@/, "", rest); print "DeviceURI " substr($2, 1, at + 2) ENVIRON["NTL_LOGIN"] rest; next }
            { print }
            END { exit !done }' /etc/cups/printers.conf >"/etc/cups/.printers.ntlike.$$") || ntl_warn "$name : compte non enregistré."
        [ ! -s "/etc/cups/.printers.ntlike.$$" ] || cat -- "/etc/cups/.printers.ntlike.$$" >/etc/cups/printers.conf
        rm -f -- "/etc/cups/.printers.ntlike.$$"
    done
    NTL_CUPS_LOGINS=()
}

ntl_url_encode() {
    local LC_ALL=C text=$1 out='' char i
    for ((i = 0; i < ${#text}; i++)); do
        char=${text:i:1}
        case $char in
            [A-Za-z0-9._~-]) out+=$char ;;
            *) printf -v char '%d' "'$char"; printf -v char '%%%02X' "$((char & 255))"; out+=$char ;;
        esac
    done
    printf '%s' "$out"
}

# Le poste reçoit et annonce les travaux du réseau, comme « cupsctl --share-printers », sans perdre les commentaires du fichier.
ntl_printers_share() {
    local file=/etc/cups/cupsd.conf text
    [ -e "$file" ] || return 0
    text=$(awk '
        /^[[:space:]]*Listen[[:space:]]+(localhost|127\.0\.0\.1|\[::1\]):631[[:space:]]*$/ { if (!port++) print "Port 631"; next }
        /^[[:space:]]*Port[[:space:]]+631[[:space:]]*$/ { port++ }
        /^[[:space:]]*Browsing[[:space:]]/ { if (!browsing++) print "Browsing Yes"; next }
        /^[[:space:]]*<Location[[:space:]]+\/>/ { root = 1 }
        root && /^[[:space:]]*Allow[[:space:]]+(@LOCAL|all)[[:space:]]*$/ { allowed = 1 }
        root && /<\/Location>/ { if (!allowed) print "  Allow @LOCAL"; root = 0; seen = 1 }
        { print }
        END { if (!port) print "Port 631"; if (!browsing) print "Browsing Yes"; if (!seen) print "<Location />\n  Order allow,deny\n  Allow @LOCAL\n</Location>" }' "$file")
    printf '%s\n' "$text" >"$file"
}

# ntl_printers_later : dépose l'unité qui interroge les imprimantes automatiques, puis disparaît ; le démarrage ne l'attend pas.
# ntl_printer_later CLÉ=VALEUR… [secret=VARIABLE] : imprimante à interroger. Celles d'une construction précédente restent, sauf la même.
ntl_printer_later() {
    local file='' pair variable='' arguments=()
    for pair in "$@"; do case $pair in name=*) file=${pair#*=} ;; esac; done
    ntl_printer_forget "$file"
    file=$(LC_ALL=C; ntl_url_encode "${file,,}")
    # Un nom de fichier a 255 octets au plus.
    [ ${#file} -le 240 ] || file=$(sha256sum <<<"$file" | cut -d' ' -f1)
    file=$NTL_CUPS_LATER/$file.printer
    for pair in "$@"; do case $pair in secret=*) variable=${pair#*=}; arguments+=(secret=PASSWORD) ;; *) arguments+=("${pair//$'\n'/ }") ;; esac; done
    install -d -m 0700 -- "$NTL_CUPS_LATER"
    ntl_write "$file" 0600 "$(printf '%s\n' "${arguments[@]}")"$'\n'
    [ -z "$variable" ] || ntl_write_secrets "${file%.printer}.secret" 0600 "PASSWORD=$variable"
}

# ntl_printer_forget NOM : n'interroge plus cette imprimante.
ntl_printer_forget() {
    local file
    for file in "$NTL_CUPS_LATER"/*.printer; do
        if [ -e "$file" ] && LC_ALL=C grep -qixF -- "name=$1" "$file"; then rm -f -- "$file" "${file%.printer}.secret"; fi
    done
}

ntl_printers_later() {
    local name text='#!/bin/bash
# NTLike : imprimantes automatiques, interrogées jusqu'\''à leur réponse.
set -uo pipefail
'
    command -v systemctl >/dev/null || ntl_fail 'Imprimante automatique impossible : ce système démarre sans systemd.'
    for name in ntl_warn ntl_fail ntl_secrets ntl_lpadmin ntl_printer ntl_printer_model ntl_printer_names ntl_printer_defaults ntl_printer_choice \
        ntl_printer_filters ntl_printer_kerberos ntl_printer_usb ntl_printers_logins ntl_url_encode ntl_printers_answer; do
        text+=$(declare -f "$name")$'\n'
    done
    text+="NTL_FAMILY=$NTL_FAMILY NTL_CUPS='' NTL_CUPS_LOGINS=()"$'\n'"NTL_CUPS_LATER=$NTL_CUPS_LATER"$'\n''ntl_printers_answer'$'\n'
    ntl_write "$NTL_CUPS_LATER/run.sh" 0700 "$text"
    ntl_write /etc/systemd/system/ntlike-printers.service 0644 "[Unit]
Description=NTLike, imprimantes du réseau
After=cups.service network.target avahi-daemon.service
Wants=cups.service
ConditionPathExists=$NTL_CUPS_LATER/run.sh

[Service]
Type=exec
ExecStart=/bin/bash $NTL_CUPS_LATER/run.sh

[Install]
WantedBy=multi-user.target
"
    systemctl --root=/ enable ntlike-printers.service
    if ntl_live; then systemctl daemon-reload; systemctl restart --no-block ntlike-printers.service; fi
}

ntl_printers_answer() {
    local delay=5 file left arguments PASSWORD
    while :; do
        left=0
        for file in "$NTL_CUPS_LATER"/*.printer; do
            [ -e "$file" ] || continue
            mapfile -t arguments <"$file"
            # shellcheck disable=SC2034
            PASSWORD=''
            [ ! -e "${file%.printer}.secret" ] || ntl_secrets <"${file%.printer}.secret"
            if ntl_printer "${arguments[@]}"; then
                if [ "${#NTL_CUPS_LOGINS[@]}" -gt 0 ]; then
                    systemctl stop cups.path cups.socket cups.service
                    ntl_printers_logins
                    systemctl start cups.service
                fi
                rm -f -- "$file" "${file%.printer}.secret"
            else
                left=1
            fi
        done
        [ "$left" = 1 ] || break
        sleep "$delay"
        delay=$((delay < 150 ? delay * 2 : 300))
    done
    systemctl disable ntlike-printers.service
    rm -rf --one-file-system -- /etc/systemd/system/ntlike-printers.service "$NTL_CUPS_LATER"
    systemctl daemon-reload
}
