# Dépôts et applications Flatpak, pour toute la machine.

# ntl_flatpaks_change GENRE VALEUR… : « remote NOM » puis « url ADRESSE », « file ENTRÉE » ; « remove MOTIF »,
# « group MOTIF » (sans rien dire d'un absent), « keep MOTIF » ; « install [DÉPÔT/]NOM » ;
# « bundle ENTRÉE » (.flatpak ou .flatpakref).
ntl_flatpaks_change() {
    local work name url line silent=' ' removed=() kept=() installed=() bundles=() remotes=() urls=()
    while [ $# -gt 1 ]; do
        case $1 in
            remote) remotes+=("$2") urls+=('') ;;
            url) urls[${#urls[@]} - 1]=$2 ;;
            file) urls[${#urls[@]} - 1]=$NTL_DIR/inputs/$2 ;;
            remove) removed+=("$2") ;;
            keep) kept+=("$2") ;;
            group) removed+=("$2") silent+="$2 " ;;
            install) installed+=("$2") ;;
            bundle) bundles+=("$NTL_DIR/inputs/$2") ;;
        esac
        shift 2
    done
    if ! ntl_has flatpak; then
        if [ $((${#installed[@]} + ${#bundles[@]} + ${#remotes[@]})) -eq 0 ]; then
            [[ $silent == " ${removed[*]} " ]] || ntl_warn "Aucun Flatpak dans l'image."
            return 0
        fi
        ntl_packages_install package flatpak
    fi
    for name in "${!remotes[@]}"; do
        url=${urls[name]}
        case $url in
            *.flatpakrepo) flatpak remote-add --system --if-not-exists --from "${remotes[name]}" "$url" ;;
            *) flatpak remote-add --system --if-not-exists --no-gpg-verify "${remotes[name]}" "$url"; ntl_warn "Dépôt Flatpak sans signature : ${remotes[name]}" ;;
        esac
    done
    if [ "${#removed[@]}" -gt 0 ]; then
        work=$(mktemp)
        flatpak list --system --columns=application,ref | sort -u >"$work"
        while IFS=$'\t' read -r name line; do
            if ntl_named "$name" "${kept[@]}" || ntl_named "$line" "${kept[@]}"; then continue; fi
            if ntl_named "$name" "${removed[@]}" || ntl_named "$line" "${removed[@]}"; then flatpak uninstall --system -y --noninteractive --force-remove "$line"; fi
        done <"$work"
        for name in "${removed[@]}"; do
            line=''
            while IFS=$'\t' read -r url _; do if ntl_named "$url" "$name"; then line=1; fi; done <"$work"
            [ -n "$line" ] || [[ $silent == *" $name "* ]] || ntl_warn "Application Flatpak absente : $name"
        done
        rm -f -- "${work:?}"
    fi
    for name in "${installed[@]}"; do
        # « dépôt/nom » choisit le dépôt ; « nom//branche » et une référence entière sont ceux de flatpak.
        case $name in
            app/* | runtime/*) flatpak install --system -y --noninteractive "$name" ;;
            [!/]*/[!/]*.*) flatpak install --system -y --noninteractive "${name%%/*}" "${name#*/}" ;;
            *) flatpak install --system -y --noninteractive "$name" ;;
        esac || ntl_fail "Application Flatpak introuvable : $name"
    done
    for name in "${bundles[@]}"; do
        case $name in
            *.flatpakref) flatpak install --system -y --noninteractive --from "$name" ;;
            *) flatpak install --system -y --noninteractive --reinstall --bundle "$name" ;;
        esac
    done
    [ "${#removed[@]}" -eq 0 ] || flatpak uninstall --system -y --noninteractive --unused
}
