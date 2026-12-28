# Clavier de la console d'après celui de X11. Aussi employé par la session live d'Arch : ces fonctions ne dépendent que de NTL_TARGET.

# ntl_identity_keymap_known NOM : la console a ce clavier.
ntl_identity_keymap_known() {
    [ -n "$(find "$NTL_TARGET/usr/share/kbd/keymaps" "$NTL_TARGET/usr/lib/kbd/keymaps" \( -name "$1.map" -o -name "$1.map.*" \) -print -quit 2>/dev/null)" ]
}

# ntl_identity_keymap DISPOSITION VARIANTE : le premier clavier qui convient et qui existe, sinon « us » ; un nom inconnu laisserait la phrase de passe
# du disque se taper en « us ».
ntl_identity_keymap() {
    local map layout variant exact=() loose=() names=() folder
    case ${2:+$1-$2} in
        fr-bepo*) names=("fr-$2" fr-bepo) ;;
        fr-oss*) names=("fr-$2" fr-oss fr-latin9) ;;
        us-altgr-intl | gb-intl) names=("$1-$2" "$1-acentos") ;;
        gb-dvorak*) names=("gb-$2" dvorak-uk) ;;
        se-dvorak*) names=("se-$2" dvorak-sv-a1) ;;
        us-dvorak*) names=("us-$2" dvorak) ;;
        *-dvorak*) names=("$1-$2" "dvorak-$1" dvorak) ;;
        *-colemak*) names=("$1-$2" colemak) ;;
        *-nodeadkeys) names=("$1-$2" "$1-latin1-nodeadkeys") ;;
        gb-mac*) names=("gb-$2" mac-uk) ;;
        ch-fr_mac) names=(ch-fr_mac mac-fr_CH-latin1) ;;
        ch-*mac*) names=("ch-$2" mac-de_CH) ;;
        *-mac*) names=("$1-$2" "mac-$1" "mac-$1-latin1") ;;
        *-*) names=("$1-$2") ;;
    esac
    if [ -r "$NTL_TARGET/usr/share/systemd/kbd-model-map" ]; then
        while read -r map layout _ variant _; do
            case $map in '' | \#*) continue ;; esac
            [ "$variant" != - ] || variant=''
            [ "$layout" = "$1" ] || [ "${layout%%,*}" = "$1" ] || continue
            if [ "${variant%,}" = "$2" ]; then exact+=("$map"); elif [ -z "$variant" ]; then loose+=("$map"); fi
        done <"$NTL_TARGET/usr/share/systemd/kbd-model-map"
    fi
    case $1 in
        gb) map=uk ;; be) map=be-latin1 ;; ch) map=sg ;; at) map=de ;; latam) map=la-latin1 ;; br) map=br-abnt2 ;; pt) map=pt-latin1 ;; jp) map=jp106 ;;
        se) map=sv-latin1 ;; tr) map=trq ;; ma) map=fr ;; *) map=$1 ;;
    esac
    loose=("${exact[@]}" "${loose[@]}" "$map" "$1")
    for folder in /usr/share/kbd/keymaps /usr/lib/kbd/keymaps; do
        [ -d "$NTL_TARGET$folder" ] || continue
        for map in "${names[@]}" "${loose[@]}"; do
            if ntl_identity_keymap_known "$map"; then printf '%s' "$map"; return 0; fi
        done
        printf us
        return 0
    done
    printf '%s' "${loose[0]}"
}
