#!/bin/bash
# Rapport de l'ordinateur pour FOG (preset @@PRESET@@) : même format que sous Windows. Le client FOG garde la fin de cette sortie.
# Code 0 : rapport complet ; 75 : premier démarrage en cours, FOG relance le snapin à son prochain passage.
# NTL_ROOT sert aux essais.
set -uo pipefail
export LC_ALL=C.UTF-8 PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
root=${NTL_ROOT:-} limit=3600
preset=@@PRESET_VALUE@@ expected_name=@@NAME@@ expected_domain=@@DOMAIN@@ expected_unit=@@UNIT@@ expected_fog=@@FOG@@

json() {
    local text=$1
    text=${text//\\/\\\\}
    text=${text//\"/\\\"}
    text=${text//[$'\001'-$'\037']/ }
    printf '"%s"' "$text"
}

# texts [LONGUEUR] TEXTE… : tableau JSON, sans les textes vides.
texts() {
    local text separator='' length=$1
    shift
    printf '['
    for text in "$@"; do
        [ -n "$text" ] || continue
        printf '%s' "$separator"
        json "${text:0:length}"
        separator=,
    done
    printf ']'
}

line() { if [ -r "$root$1" ]; then head -n 1 -- "$root$1" 2>/dev/null | tr -d '\000-\037' | sed 's/^ *//;s/ *$//'; fi; }

# Valeur d'un fichier au format de /etc/os-release.
value() { if [ -r "$root$1" ]; then sed -n "s/^$2=//p" "$root$1" | tail -n 1 | sed 's/^"\(.*\)"$/\1/;s/\\\(.\)/\1/g'; fi; }

# Champ d'une étape de results.json, que run.sh écrit une par ligne.
field() { sed -n "s/.*\"$1\": \"\(\(\\\\.\|[^\"\\\\]\)*\)\".*/\1/p" <<<"$2" | head -n 1 | sed 's/\\\(.\)/\1/g'; }
number() { sed -n "s/.*\"$1\": \([0-9]*\).*/\1/p" <<<"$2" | head -n 1; }

failed=() review=() waiting=() notes=() software=() devices=() phase='' code=0

# Premier démarrage
results=$root/var/log/ntlike/results.json
if [ -e "$root/var/lib/ntlike/run.sh" ]; then
    waiting+=('Premier démarrage en cours') code=75
fi
if [ -r "$results" ]; then
    content=$(cat -- "$results")
    moment=$(field moment "$content")
    begin=$(field started "$content") finish=$(field finished "$content") seconds=0
    if [ -n "$begin" ] && [ -n "$finish" ]; then seconds=$(($(date -d "$finish" +%s 2>/dev/null || echo 0) - $(date -d "$begin" +%s 2>/dev/null || echo 0))); fi
    restarts=$(number restarts "$content") success=0
    if [[ $content == *'"success": false'* ]]; then success=1; fi
    if [[ $content == *'"restartNeeded": true'* ]] && [ "$(date -d "$finish" +%s 2>/dev/null || echo 0)" -gt "$(sed -n 's/^btime //p' "$root/proc/stat" 2>/dev/null || echo 0)" ]; then waiting+=('Redémarrage attendu'); fi
    case $moment in firstboot) moment=PostSetup ;; install) moment=Installation ;; esac
    phase=$(printf '{"name":%s,"started":%s,"seconds":%s,"exitCode":%s,"restarts":%s}' "$(json "$moment")" "$(json "${begin:0:22}:${begin:22}")" "$seconds" "$success" "${restarts:-0}")
    while IFS= read -r step; do
        [[ $step == *'"result": '* ]] || continue
        title=$(field title "$step") result=$(field result "$step") message=$(field message "$step")
        if [ "$result" = failed ]; then failed+=("$title : ${message:-échec}"); fi
        [[ $(field name "$step") == *software* ]] || continue
        case $result in ok) state=succeeded ;; skipped) state=skipped ;; *) state=failed ;; esac
        software+=("$(printf '{"name":%s,"state":"%s","message":%s,"seconds":%s}' "$(json "${title:0:80}")" "$state" "$(if [ "$state" = succeeded ]; then json ''; else json "${message:0:80}"; fi)" "$(number seconds "$step")")")
    done <"$results"
fi

# Image et matériel
image=$(value /etc/ntlike-build BUILD_ID)
[ -n "$image" ] || [ -e "$results" ] || review+=('Image faite sans NTLike')
name=$(value /etc/ntlike-build PRESET)
dmi=/sys/class/dmi/id
serial=$(line $dmi/product_serial) uuid=$(line $dmi/product_uuid)
case ${serial,,} in *'to be filled'* | *'default string'* | 'not specified' | none) serial='' ;; esac
addresses=()
for card in "$root"/sys/class/net/*; do
    if [ -e "$card/device" ] && [ -r "$card/address" ]; then
        address=$(tr -d ':\n' <"$card/address")
        addresses+=("${address^^}")
    fi
done
mapfile -t networks < <(ip -o addr show scope global 2>/dev/null | awk '{ sub("/.*", "", $4); print $4 }')
key=${uuid//-/}
[ -n "${key//[0Ff]/}" ] || key=${addresses[0]:-}

# Nom, domaine
host=$(line /proc/sys/kernel/hostname)
[ -n "$host" ] || host=$(uname -n)
if [ -n "$expected_name" ] && [ "${host,,}" != "${expected_name,,}" ] && [ "${host%%.*}" != "$expected_name" ] && [ "$code" = 0 ]; then review+=("Nom $host au lieu de $expected_name"); fi
domain='' joined=false channel=null
for file in "$root/etc/sssd/sssd.conf" "$root"/etc/sssd/conf.d/*.conf; do
    if [ -z "$domain" ] && [ -r "$file" ]; then domain=$(sed -n 's/^[[:space:]]*\(ad_domain\|ipa_domain\)[[:space:]]*=[[:space:]]*//p' "$file" | head -n 1); fi
done
if [ -z "$domain" ] && [ -r "$root/etc/samba/smb.conf" ] && grep -Eiq '^[[:space:]]*security[[:space:]]*=[[:space:]]*ads' "$root/etc/samba/smb.conf"; then
    domain=$(sed -n 's/^[[:space:]]*realm[[:space:]]*=[[:space:]]*//Ip' "$root/etc/samba/smb.conf" | head -n 1)
    domain=${domain,,}
fi
if [ -n "$domain" ] && [ -s "$root/etc/krb5.keytab" ]; then
    joined=true
    if [ -z "$root" ] && command -v adcli >/dev/null; then if timeout 20 adcli testjoin >/dev/null 2>&1; then channel=true; else channel=false review+=("Canal sécurisé avec $domain non établi"); fi; fi
else domain=''
fi
if [ -n "$expected_domain" ] && [ "$code" = 0 ]; then
    if [ "$joined" = false ]; then failed+=("Non joint au domaine $expected_domain")
    elif [ "${domain,,}" != "${expected_domain,,}" ]; then review+=("Domaine $domain au lieu de $expected_domain"); fi
fi

# Client FOG
fog=null
for unit in fog-agent FOGService; do
    if [ -e "$root/etc/systemd/system/$unit.service" ]; then
        running=true approved=null server=''
        if [ -z "$root" ] && ! systemctl is-active --quiet "$unit"; then running=false; fi
        if [ $unit = fog-agent ]; then
            server=$(sed -n 's/.*"server_url":"\([^"]*\)".*/\1/p' "$root/var/lib/fog-agent/config.json" 2>/dev/null)
            approved=false
            if [ -s "$root/var/lib/fog-agent/cert.pem" ]; then approved=true; fi
        fi
        fog="{\"client\":\"$unit\",\"running\":$running,\"version\":\"\",\"server\":$(json "$server"),\"approved\":$approved}"
        break
    fi
done
if [ "$expected_fog" = 1 ] && [ "$fog" = null ]; then failed+=('Client FOG absent'); fi

# Matériel sans pilote : stockage, réseau, affichage, son et sans-fil ; microprogrammes que le noyau n'a pas trouvés.
missing=()
for device in "$root"/sys/bus/pci/devices/*; do
    [ -r "$device/class" ] || continue
    [ ! -e "$device/driver" ] || continue
    case $(cat -- "$device/class") in 0x01* | 0x02* | 0x03* | 0x0401* | 0x0403* | 0x0d*) ;; *) continue ;; esac
    id=$(printf 'PCI\\VEN_%s&DEV_%s' "$(cut -c3-6 "$device/vendor")" "$(cut -c3-6 "$device/device")")
    label=''
    if [ -z "$root" ] && command -v lspci >/dev/null; then label=$(lspci -s "${device##*/}" 2>/dev/null | cut -d' ' -f2-); fi
    missing+=("${label:-${id^^}}")
    devices+=("{\"name\":$(json "${label:0:80}"),\"id\":$(json "${id^^}"),\"code\":28}")
done
if [ "${#missing[@]}" -gt 0 ]; then
    text=$(printf ', %s' "${missing[@]:0:3}")
    review+=("${#missing[@]} pilote(s) manquant(s) : ${text:2}")
fi
if [ -z "$root" ]; then
    mapfile -t firmware < <(dmesg 2>/dev/null | sed -n 's/.*Direct firmware load for \([^ ]*\) failed.*/\1/p' | sort -u | head -n 5)
    for text in "${firmware[@]}"; do notes+=("Microprogramme absent : $text"); done
    mapfile -t units < <(systemctl list-units --failed --plain --no-legend 2>/dev/null | awk '{ print $1 }' | head -n 5)
    for text in "${units[@]}"; do notes+=("Service en échec : $text"); done
fi

# Démarrage et disque
uefi=false secure=null tpm=''
if [ -d "$root/sys/firmware/efi" ]; then
    uefi=true
    for file in "$root"/sys/firmware/efi/efivars/SecureBoot-*; do
        if [ -r "$file" ]; then if [ "$(od -An -tu1 -j4 -N1 -- "$file" | tr -d ' ')" = 1 ]; then secure=true; else secure=false; fi; fi
    done
fi
if [ -r "$root/sys/class/tpm/tpm0/tpm_version_major" ]; then case $(line /sys/class/tpm/tpm0/tpm_version_major) in 2) tpm=2.0 ;; 1) tpm=1.2 ;; esac; fi
read -r size free < <(df -B1 --output=size,avail -- "${root:-/}" 2>/dev/null | tail -n 1)
if [ "${free:-0}" -gt 0 ] && [ "$free" -lt 5368709120 ]; then review+=("Espace libre : $((free / 1073741824)) Go"); fi

verdict=right journal=()
if [ "${#failed[@]}" -gt 0 ]; then verdict=failed; elif [ "${#review[@]}" -gt 0 ] || [ "${#waiting[@]}" -gt 0 ]; then verdict=review; fi
if [ "$verdict" != right ] && [ -r "$root/var/log/ntlike/ntlike.log" ]; then
    mapfile -t journal < <(grep -E 'échec|absent' "$root/var/log/ntlike/ntlike.log" | tail -n 8)
fi

list() { local IFS=,; printf '[%s]' "$*"; }

# report NIVEAU : plus le nombre est grand, moins il y a de détails.
report() {
    local cut=$1 kept=("${software[@]}") lines=("${journal[@]}") item
    if [ "$cut" -ge 2 ]; then lines=(); fi
    if [ "$cut" -ge 5 ]; then
        kept=()
        for item in "${software[@]}"; do if [[ $item != *'"state":"succeeded"'* ]] && [ "${#kept[@]}" -lt 10 ]; then kept+=("$item"); fi; done
        phase=''
    fi
    if [ "$cut" -ge 6 ]; then kept=() devices=() failed=("${failed[@]:0:3}") review=("${review[@]:0:3}") notes=(); fi
    printf '{"format":1,"kind":"ntlike-computer","written":"%s","trigger":"Snapin","key":%s,"verdict":"%s","reasons":%s,"waiting":%s,"notes":%s,' \
        "$(date '+%Y-%m-%dT%H:%M:%S%:z')" "$(json "${key^^}")" "$verdict" "$(texts 160 "${failed[@]}" "${review[@]}")" "$(texts 160 "${waiting[@]}")" "$(texts 120 "${notes[@]}")"
    printf '"image":{"id":%s,"preset":%s,"date":%s,"tool":%s,"edition":%s,"release":"","version":%s},' \
        "$(json "$image")" "$(json "${name:-$preset}")" "$(json "$(value /etc/ntlike-build DATE)")" "$(json "$(value /etc/ntlike-build VERSION)")" \
        "$(json "$(value /etc/os-release PRETTY_NAME)")" "$(json "$(line /proc/sys/kernel/osrelease)")"
    printf '"computer":{"manufacturer":%s,"model":%s,"serial":%s,"addresses":%s,"networks":%s},' \
        "$(json "$(line $dmi/sys_vendor)")" "$(json "$(line $dmi/product_name)")" "$(json "$serial")" "$(texts 12 "${addresses[@]:0:6}")" "$(texts 45 "${networks[@]:0:6}")"
    printf '"name":{"current":%s,"next":"","expected":%s},"domain":{"joined":%s,"name":%s,"unit":"","channel":%s,"expected":%s,"expectedUnit":%s},"fog":%s,' \
        "$(json "$host")" "$(json "$expected_name")" "$joined" "$(json "$domain")" "$channel" "$(json "$expected_domain")" "$(json "$expected_unit")" "$fog"
    printf '"devices":%s,"software":%s,"phases":[%s],"start":{"uefi":%s,"secureBoot":%s,"tpm":"%s","bitLocker":""},"disk":{"size":%s,"free":%s},"journal":%s,"cut":%s}' \
        "$(list "${devices[@]:0:10}")" "$(list "${kept[@]}")" "$phase" "$uefi" "$secure" "$tpm" "${size:-0}" "${free:-0}" "$(texts 160 "${lines[@]}")" "$cut"
}

for cut in 0 2 5 6; do
    packed=$(report "$cut" | gzip -9n | base64 -w0)
    if [ "${#packed}" -le "$limit" ]; then break; fi
done
case $verdict in right) text=conforme ;; failed) text=echec ;; *) text='a verifier' ;; esac
output="$host - $text"$'\n'"NTLIKE-RAPPORT:1:$packed:FIN"

# Le client historique n'envoie que le code de sortie : le rapport est rendu à sa place.
if [ -n "${FOG_URL:-}" ] && [ -n "${FOG_SNAPIN_TASK_ID:-}" ] && [ -n "${FOG_MAC_ADDRESSES:-}" ] && command -v curl >/dev/null; then
    curl -fsS -o /dev/null --max-time 30 --data-urlencode "exitdesc=$output" \
        "${FOG_URL%/}/service/snapins.checkin.php?taskid=$FOG_SNAPIN_TASK_ID&exitcode=$code&mac=${FOG_MAC_ADDRESSES//|/%7C}" 2>/dev/null || printf 'Rapport non rendu par le client historique\n'
fi
printf '%s\n' "$output"
exit "$code"
