# Profil d'Agama ou d'AutoYaST du support, complété sur le poste : disques, partitions existantes, produit.
umask 077
mkdir -p /run/ntlike
ntl_profile=''
ntl_edits=(-e '')
ntl_moves=()
ntl_boot=''

# ntl_profile_get FICHIER PARAMÈTRE : profil du support, ou servi à côté du script que nomme ce paramètre du noyau.
ntl_profile_get() {
    ntl_profile=$1
    if [ -f "$1" ]; then return; fi
    local url
    url=$(tr ' ' '\n' </proc/cmdline | sed -n "s/^$2=//p" | tail -n 1)
    ntl_profile=/run/ntlike/${1##*/}
    curl -fsSL --retry 5 --retry-connrefused -o "$ntl_profile" "${url%/*}/${1##*/}" || { echo 'NTLike : profil introuvable.'; exit 1; }
}

# ntl_profile_product : l'installeur peut nommer le produit autrement (« Leap_16.0 »).
ntl_profile_product() {
    local wanted known
    wanted=$(sed -n '/"product"/,/}/s/.*"id": "\([^"]*\)".*/\1/p' "$ntl_profile" | sed -n 1p)
    known=$(sed -n 's/^id: *//p' /usr/share/agama/products.d/*.yaml 2>/dev/null)
    if [ -z "$wanted" ] || [ -z "$known" ] || grep -qxF -- "$wanted" <<<"$known"; then return; fi
    known=$(grep -i -- "^${wanted#openSUSE_}" <<<"$known" || cat <<<"$known")
    if [ "$(wc -l <<<"$known")" = 1 ]; then ntl_edits+=(-e "s|\"id\": \"$wanted\"|\"id\": \"$known\"|"); fi
}

# ntl_profile_region : langue et clavier que cet Agama ignore, remplacés : il n'installerait rien. Les étapes de NTLike remettent ceux du preset.
ntl_profile_region() {
    local known value
    known=$(cat /etc/agama.d/locales 2>/dev/null || localectl list-locales 2>/dev/null)
    value=$(sed -nE 's/.*"(locale|language)": "([^"]*)".*/\2/p' "$ntl_profile" | sed -n 1p)
    if [ -n "$value" ] && grep -q '^en_US' <<<"$known" && ! grep -qixE -- "${value%%.*}(\.utf-?8)?" <<<"$known"; then
        ntl_edits+=(-e "s/\"\(locale\|language\)\": \"$value\"/\"\1\": \"en_US.UTF-8\"/")
    fi
    known=$(localectl list-keymaps 2>/dev/null)
    value=$(sed -nE 's/.*"(keymap|keyboard)": "([^"]*)".*/\2/p' "$ntl_profile" | sed -n 1p)
    if [ -z "$value" ] || ! grep -qx us <<<"$known" || grep -qxF -- "$(tr '(' - <<<"${value%)}")" <<<"$known"; then return; fi
    if grep -qxF -- "${value%%(*}" <<<"$known"; then value=${value%%(*}; else value=us; fi
    ntl_edits+=(-e "s/\"\(keymap\|keyboard\)\": \"[^\"]*\"/\"\1\": \"$value\"/")
}

# ntl_profile_cards : nom, sur ce poste, des cartes que le preset désigne par leur adresse MAC.
ntl_profile_cards() {
    local mark card name
    for mark in $(grep -o '@MAC[0-9a-f]*@' "$ntl_profile" | sort -u); do
        name=absent0
        for card in /sys/class/net/*; do
            if [ -e "$card/device" ] && [ "@MAC$(tr -d : <"$card/address")@" = "$mark" ]; then name=${card##*/}; fi
        done
        ntl_edits+=(-e "s|$mark|$name|g")
    done
}

# ntl_profile_disks NOMBRE DISQUE… : disques choisis, dans l'ordre du preset.
ntl_profile_disks() {
    local count=$1 number=0 disk
    shift
    if [ $# != "$count" ]; then echo "NTLike : disques demandés introuvables."; exit 1; fi
    ntl_disks_found=("$@")
    for disk in "$@"; do
        number=$((number + 1))
        ntl_edits+=(-e "s|@DISK$number@|$disk|g")
    done
}

# ntl_profile_part REPÈRE DISQUE NUMÉRO|ÉTIQUETTE|UUID|CHEMIN : partition existante.
ntl_profile_part() {
    local part number parent index disk=${ntl_disks_found[$2 - 1]}
    case $3 in
        *[!0-9]*) if [ -b "$3" ]; then part=$3; else part=$(blkid -U "$3" || blkid -L "$3"); fi ;;
        *) part=$(ntl_disk_part "$disk" "$3") ;;
    esac
    if [ ! -b "$part" ]; then echo "NTLike : partition « $3 » introuvable."; exit 1; fi
    number=$(cat "/sys/class/block/$(basename "$(readlink -f "$part")")/partition" 2>/dev/null)
    case $ntl_profile in *.xml) if [ -z "$number" ]; then echo "NTLike : « $3 » n'est pas une partition."; exit 1; fi ;; esac
    # AutoYaST attend un numéro, Agama un chemin ; tous deux les cherchent dans le disque où le profil range la partition.
    ntl_edits+=(-e "s|@$1@|$part|g" -e "s|@$1#@|$number|g")
    parent=$(lsblk -nrpo PKNAME "$part" 2>/dev/null | sed -n 1p)
    if [ -z "$parent" ] || [ "$parent" = "$disk" ]; then return; fi
    for index in "${!ntl_disks_found[@]}"; do if [ "${ntl_disks_found[index]}" = "$parent" ]; then parent="@DISK$((index + 1))@"; fi; done
    ntl_moves+=("$1" "$parent")
}

# ntl_profile_move FICHIER REPÈRE DISQUE : range une partition sous son propre disque.
ntl_profile_move() {
    case $ntl_profile in
        *.xml)
            # Le profil porte aussi ce script : seule sa section « partitioning » est lue.
            awk -v mark="@$2#@" -v device="$3" '
                { line[NR] = $0 }
                END {
                    for (i = 1; i <= NR; i++) {
                        if (line[i] ~ /^ *<partitioning /) begin = i
                        if (line[i] ~ /^ *<\/partitioning>$/) end = i
                    }
                    for (i = begin; i <= end; i++) {
                        if (line[i] ~ /^ *<partition>$/) start = i
                        if (index(line[i], mark)) first = start
                        if (first && !last && line[i] ~ /^ *<\/partition>$/) last = i
                    }
                    for (i = first; i <= last; i++) moved = moved line[i] "\n"
                    list = "<partitions config:type=\"list\">\n"
                    for (i = 1; i <= NR; i++) {
                        if (i >= first && i <= last) continue
                        text = line[i] "\n"
                        if (i < begin || i > end) { printf "%s", text; continue }
                        if (text ~ /^ *<drive>\n$/) { drive = ""; inside = 1; here = 0; count = 0 }
                        if (text ~ /^ *<partition>\n$/) count++
                        if (index(text, "<device>" device "</device>")) here = 1
                        if (here && !placed && text ~ /^ *(<\/partitions>|<partitions [^>]*\/>)\n$/) {
                            text = (text ~ /\/>/ ? list : "") moved "</partitions>\n"
                            placed = 1; count++
                        }
                        if (i == end && !placed)
                            printf "<drive>\n<device>%s</device>\n<type config:type=\"symbol\">CT_DISK</type>\n<initialize config:type=\"boolean\">false</initialize>\n<use>free</use>\n%s%s</partitions>\n</drive>\n", device, list, moved
                        if (inside) drive = drive text; else printf "%s", text
                        if (text ~ /<\/drive>/) { inside = 0; if (count) printf "%s", drive }
                    }
                }' "$1" ;;
        *)
            jq --arg part "@$2@" --arg disk "$3" '[.storage.drives[].partitions[]? | select(.search == $part)] as $moved
                | .storage.drives |= map(if .partitions then .partitions |= map(select(.search != $part)) else . end)
                | if any(.storage.drives[]; .search == $disk) then .storage.drives |= map(if .search == $disk then .partitions += $moved else . end)
                  else .storage.drives += [{search: $disk, partitions: $moved}] end' "$1" ;;
    esac >"$1.moved" || { echo 'NTLike : profil illisible.'; exit 1; }
    mv -f "$1.moved" "$1"
}

# ntl_profile_boot DISQUE : disque du chargeur de démarrage d'Agama.
ntl_profile_boot() {
    if [ -z "$1" ]; then echo 'NTLike : disque du chargeur de démarrage introuvable.'; exit 1; fi
    ntl_boot=$1
    ntl_edits+=(-e "s|@BOOTDISK@|$1|g")
}

# ntl_profile_write FICHIER : profil définitif. Agama refuse un disque nommé deux fois : celui du chargeur rejoint le même disque.
ntl_profile_write() {
    cp -- "$ntl_profile" "$1.new" || return
    set -- "$1" "${ntl_moves[@]}"
    while [ $# -gt 1 ]; do ntl_profile_move "$1.new" "$2" "$3"; set -- "$1" "${@:4}"; done
    sed "${ntl_edits[@]}" "$1.new" >"$1.edited" && mv -f "$1.edited" "$1.new" || return
    if [ -n "$ntl_boot" ]; then
        jq '(.storage.drives[] | select(.alias == "boot-disk")) as $boot
            | if any(.storage.drives[]; .alias != "boot-disk" and .search == $boot.search) then
                .storage.drives |= (map(select(.alias != "boot-disk"))
                    | map(if .search == $boot.search then .alias = (.alias // "boot-disk") | .partitions += ($boot.partitions // []) else . end))
                | .storage.boot.device = first(.storage.drives[] | select(.search == $boot.search) | .alias)
              else . end' "$1.new" >"$1.boot" && mv -f "$1.boot" "$1.new" || return
    fi
    mv -f "$1.new" "$1"
}

# ntl_profile_own FICHIER : profil de l'utilisateur, avec les étapes de NTLike après ses propres scripts.
ntl_profile_own() {
    agama config generate "file://$ntl_profile" </dev/null >/run/ntlike/own.json || { echo 'NTLike : profil illisible.'; exit 1; }
    jq --rawfile hook /run/ntlike/hook.sh '.scripts.post += [{name: "ntlike.sh", content: $hook, chroot: false}]' /run/ntlike/own.json >"$1.new" && mv -f "$1.new" "$1"
}
