# Profil d'Agama ou d'AutoYaST du support, complété sur le poste : disques, partitions existantes, produit.
umask 077
mkdir -p /run/ntlike
ntl_profile=''
ntl_edits=(-e '')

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
    local part disk=${ntl_disks_found[$2 - 1]}
    case $3 in
        *[!0-9]*) if [ -b "$3" ]; then part=$3; else part=$(blkid -U "$3" || blkid -L "$3"); fi ;;
        *) part=$(ntl_disk_part "$disk" "$3") ;;
    esac
    if [ ! -b "$part" ]; then echo "NTLike : partition « $3 » introuvable."; exit 1; fi
    # AutoYaST attend un numéro, Agama un chemin.
    ntl_edits+=(-e "s|@$1@|$part|g" -e "s|@$1#@|$(cat "/sys/class/block/$(basename "$(readlink -f "$part")")/partition" 2>/dev/null)|g")
}

# ntl_profile_write FICHIER : profil définitif.
ntl_profile_write() { sed "${ntl_edits[@]}" "$ntl_profile" >"$1.new" && mv -f "$1.new" "$1"; }

# ntl_profile_own FICHIER : profil de l'utilisateur, avec les étapes de NTLike après ses propres scripts.
ntl_profile_own() {
    agama config generate "file://$ntl_profile" </dev/null >/run/ntlike/own.json || { echo 'NTLike : profil illisible.'; exit 1; }
    jq --rawfile hook /run/ntlike/hook.sh '.scripts.post += [{name: "ntlike.sh", content: $hook, chroot: false}]' /run/ntlike/own.json >"$1.new" && mv -f "$1.new" "$1"
}
