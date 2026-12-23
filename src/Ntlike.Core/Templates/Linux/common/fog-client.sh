# Client FOG : agent FOG (un seul programme) ou client historique (Mono).

# ntl_fog_wait ATTENDRE : lignes d'unité qui retiennent le client pendant une session d'essai et, avec ATTENDRE=1, jusqu'à la fin du premier
# démarrage : il renommerait ou redémarrerait le poste au milieu.
ntl_fog_wait() {
    local path
    for path in "${NTL_LIVE_PATHS[@]}"; do printf 'ConditionPathExists=!%s\n' "$path"; done
    if [ "$1" = 1 ]; then
        printf '\n[Service]\nTimeoutStartSec=infinity\nExecStartPre=/bin/sh -c "while [ -e /var/lib/ntlike/run.sh ]; do sleep 5; done"\n'
    fi
}

# ntl_fog_certificate FICHIER : le certificat en PEM, qu'il soit en PEM ou en DER.
ntl_fog_certificate() {
    if grep -aq -- '-----BEGIN CERTIFICATE-----' "$1"; then tr -d '\r' <"$1"
    elif [ "$(od -An -tx1 -N1 -- "$1" | tr -d ' ')" = 30 ]; then printf -- '-----BEGIN CERTIFICATE-----\n%s\n-----END CERTIFICATE-----\n' "$(base64 -w64 -- "$1")"
    else ntl_fail 'Autorité de FOG : le fichier ne contient pas de certificat.'
    fi
}

# ntl_fog_agent SERVEUR EMPREINTE ATTENDRE : agent FOG de l'entrée « client », autorité de l'entrée « ca » s'il y en a une, jeton dans TOKEN.
# L'agent garde son état dans /var/lib/fog-agent ; il se met à jour lui-même et reprend son ancienne version si la nouvelle ne démarre pas.
ntl_fog_agent() {
    local server=$1 fingerprint=$2 program=/usr/local/sbin/fog-agent state=/var/lib/fog-agent source="$NTL_DIR/inputs/client" config
    [ "$(od -An -tx1 -N4 -- "$source" | tr -d ' ')" = 7f454c46 ] || ntl_fail "Agent FOG : ce fichier n'est pas un programme Linux."
    mkdir -p -- "${NTL_TARGET}${program%/*}"
    install -m 0755 -- "$source" "$NTL_TARGET$program"
    "$NTL_TARGET$program" version >/dev/null || ntl_fail 'Agent FOG : ce programme ne démarre pas sur ce système (architecture ?).'
    mkdir -p -- "$NTL_TARGET$state"
    chmod 0700 "$NTL_TARGET$state"
    if [ -e "$NTL_DIR/inputs/ca" ]; then ntl_write "$state/ca.pem" 0600 "$(ntl_fog_certificate "$NTL_DIR/inputs/ca")
"; fi
    config="{\"server_url\":\"$server\""
    if [ -n "${TOKEN:-}" ]; then config+=",\"pending_token\":\"$TOKEN\""; fi
    ntl_write "$state/config.json" 0600 "$config}
"
    ntl_write /etc/systemd/system/fog-agent.service 0644 "[Unit]
Description=Agent FOG
Wants=network-online.target
After=network-online.target ntlike-first-boot.service
StartLimitIntervalSec=600
StartLimitBurst=5
OnFailure=fog-agent-revert.service
$(ntl_fog_wait "$3")

[Service]
ExecStart=$program run${fingerprint:+ --ca-fingerprint $fingerprint}
Restart=always
RestartSec=20
KillMode=process

[Install]
WantedBy=multi-user.target
"
    ntl_write /etc/systemd/system/fog-agent-revert.service 0644 "[Unit]
Description=Agent FOG : version précédente

[Service]
Type=oneshot
ExecStart=-$program update-revert
ExecStart=-/usr/bin/env systemctl reset-failed fog-agent.service
ExecStart=/usr/bin/env systemctl --no-block start fog-agent.service
"
    ntl_fog_start fog-agent.service
}

# ntl_fog_start UNITÉ : active l'unité ; sur un système démarré, la lance sans l'attendre.
ntl_fog_start() {
    if command -v systemctl >/dev/null; then systemctl --root="${NTL_TARGET:-/}" enable "$1"
    else ntl_warn "systemd absent : $1 ne démarrera pas."
    fi
    if [ "$NTL_MOMENT" != image ] && [ -z "$NTL_TARGET" ] && [ -d /run/systemd/system ]; then
        systemctl daemon-reload
        systemctl --no-block restart "$1" || ntl_warn "Service non démarré : $1"
    fi
}

# ntl_fog_mono : Mono, dont le client historique a besoin.
ntl_fog_mono() { ntl_provide mono-service mono-complete mono-complete mono-complete mono || ntl_fail 'Client FOG historique : Mono est absent des dépôts de ce système.'; }

# ntl_fog_legacy HÔTE RACINE HTTPS ICÔNE ATTENDRE [ADRESSE SHA256] : client historique, dont l'installateur demande le certificat au serveur. Il vient de
# l'entrée « client », ou de cette adresse.
ntl_fog_legacy() {
    local place=/opt/fog-service unit=FOGService.service work code=0 options=("--server=$1" "--webroot=${2:-/}")
    [ "$3" = 1 ] && options+=(--https)
    [ "$4" = 1 ] && options+=(--tray)
    ntl_fog_mono
    ntl_network_wait || ntl_fail 'Réseau absent : le client FOG demande son certificat au serveur.'
    work=$(mktemp -d /var/tmp/ntlike.XXXXXX)
    # shellcheck disable=SC2064
    trap "rm -rf -- '$work'" EXIT
    if [ -e "$NTL_DIR/inputs/client" ]; then cp -- "$NTL_DIR/inputs/client" "$work/SmartInstaller.exe"
    else
        if [ -e "$NTL_DIR/inputs/ca" ]; then
            ntl_fog_certificate "$NTL_DIR/inputs/ca" >"$work/ca.pem"
            export CURL_CA_BUNDLE=$work/ca.pem
        fi
        ntl_download "$6" "$work/SmartInstaller.exe" "${7:-}"
        unset CURL_CA_BUNDLE
    fi
    mono "$work/SmartInstaller.exe" "${options[@]}" || code=$?
    rm -rf -- "$work"
    trap - EXIT
    if [ "$code" != 0 ] || [ ! -e "$place/FOGService.exe" ]; then ntl_fail "Client FOG historique non installé (code $code)."; fi
    # L'installateur reconnaît systemd au nom d'un processus ; l'unité est la même que la sienne, sans le verrou qu'un arrêt brutal laisse.
    ntl_write "/etc/systemd/system/$unit" 0644 "[Unit]
Description=FOGService
Wants=network-online.target
After=network-online.target ntlike-first-boot.service
$(ntl_fog_wait "$5")

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStartPre=/bin/rm -f $place/service.lock
ExecStart=$place/control.sh start
ExecStop=$place/control.sh stop

[Install]
WantedBy=multi-user.target
"
    ntl_fog_start "$unit"
}
