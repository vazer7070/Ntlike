# Snaps livrés avec l'image (graine /var/lib/snapd/seed) ou, sur un poste en marche, installés.

# Dans une racine, « systemctl is-active » répond toujours oui.
ntl_snap_live() { [ "$NTL_MOMENT" != image ] && ntl_has snap && [ -d /run/systemd/system ] && [ -S /run/snapd.socket ]; }

# ntl_snaps_change GENRE VALEUR… : « remove MOTIF », « group MOTIF » (sans rien dire d'un absent), « keep MOTIF » ; « install NOM » puis, pour ce snap, « channel CANAL », « classic yes », « file ENTRÉE »
# et « assertion ENTRÉE ».
ntl_snaps_change() {
    local removed=() kept=() silent=' ' names=() channels=() classics=() files=() assertions=() last
    while [ $# -gt 1 ]; do
        last=$((${#names[@]} - 1))
        case $1 in
            remove) removed+=("$2") ;;
            keep) kept+=("$2") ;;
            group) removed+=("$2") silent+="$2 " ;;
            install) names+=("$2") channels+=(stable) classics+=(no) files+=('') assertions+=('') ;;
            channel) channels[last]=$2 ;;
            classic) classics[last]=$2 ;;
            file) files[last]=$NTL_DIR/inputs/$2 ;;
            assertion) assertions[last]=$NTL_DIR/inputs/$2 ;;
        esac
        shift 2
    done
    if ntl_snap_live; then ntl_snaps_live; else ntl_snaps_seed; fi
}

# Les listes de ces deux fonctions sont celles de ntl_snaps_change.
ntl_snaps_live() {
    local name i options pass
    # Un socle ne part qu'après les applications qui s'en servent : plusieurs passages.
    for pass in 1 2 3; do
        while IFS= read -r name; do
            if ntl_named "$name" "${removed[@]}" && ! ntl_named "$name" "${kept[@]}"; then snap remove --purge "$name" || [ "$pass" != 3 ] || ntl_warn "Snap gardé : $name"; fi
        done < <(snap list --unicode=never 2>/dev/null | ntl_awk 'NR > 1 { print $1 }')
    done
    for i in "${!names[@]}"; do
        options=("--channel=${channels[i]}")
        [ "${classics[i]}" != yes ] || options+=(--classic)
        if [ -z "${files[i]}" ]; then snap install "${options[@]}" "${names[i]}"
        elif [ -n "${assertions[i]}" ]; then snap ack "${assertions[i]}"; snap install "${options[@]}" "${files[i]}"
        else snap install --dangerous "${options[@]}" "${files[i]}"; fi
    done
}

ntl_snaps_seed() {
    local seed=/var/lib/snapd/seed name file i work pattern found before
    work=$(mktemp -d)
    if [ ! -d /var/lib/snapd ] || ! ntl_has snap; then
        [ "${#names[@]}" -eq 0 ] || ntl_fail "snapd n'est pas dans l'image."
        [[ $silent == " ${removed[*]} " ]] || ntl_warn "Aucun snap dans l'image."
        rm -rf -- "${work:?}"
        return 0
    fi
    ntl_snap_unprepare
    before=$(ntl_seed_needs)
    ntl_seed_kept
    for pattern in "${removed[@]}"; do
        found=''
        while IFS=$'\t' read -r name file; do
            if ntl_named "$name" "$pattern" && ! ntl_named "$name" "${kept[@]}"; then ntl_seed_remove "$name" "$file"; found=1; fi
        done < <(ntl_seed_list)
        [ -n "$found" ] || [[ $silent == *" $pattern "* ]] || ntl_warn "Snap absent de l'image : $pattern"
    done
    mkdir -p "$seed/snaps" "$seed/assertions"
    [ -s "$seed/seed.yaml" ] || printf 'snaps:\n' >"$seed/seed.yaml"
    if [ "${#names[@]}" -gt 0 ] && ! grep -aqs '^type: model$' "$seed"/assertions/*; then
        snap known --remote model series=16 brand-id=generic model=generic-classic >"$seed/assertions/generic-classic.model" || ntl_fail "Le modèle générique des snaps n'a pas pu être lu."
    fi
    for i in "${!names[@]}"; do ntl_seed_add "${names[i]}" "${channels[i]}" "${classics[i]}" "${files[i]}" "${assertions[i]}"; done
    [ "${#removed[@]}" -eq 0 ] || ntl_seed_unused "$before"
    if [ -z "$(ntl_seed_list)" ]; then
        # Les assertions du modèle restent : snapd les lit même sans snap.
        rm -rf -- /var/lib/snapd/seed/snaps /var/lib/snapd/seed/seed.yaml
    elif ! snap debug validate-seed "$seed/seed.yaml" >"$work/check" 2>&1; then
        cat "$work/check"
        ntl_fail "Snaps incomplets : $(sed -nE 's/^[ -]*//p' "$work/check" | tail -n 1)"
    fi
    rm -rf -- "${work:?}"
}

# Ce que demande un snap gardé reste aussi ; « kept » est la liste de ntl_snaps_change.
ntl_seed_kept() {
    local name file needed count=-1
    while [ "$count" != "${#kept[@]}" ]; do
        count=${#kept[@]}
        while IFS=$'\t' read -r name file; do
            ntl_named "$name" "${kept[@]}" || continue
            while IFS= read -r needed; do ntl_named "$needed" "${kept[@]}" || kept+=("$needed"); done < <(ntl_snap_needs "/var/lib/snapd/seed/snaps/$file")
        done < <(ntl_seed_list)
    done
}

# Nom et fichier de chaque snap de la graine.
ntl_seed_list() {
    [ -s /var/lib/snapd/seed/seed.yaml ] || return 0
    ntl_awk '
function flush() { if (name != "") print name "\t" file; name = file = "" }
{ line = $0 }
line ~ /^ *-/ { flush(); sub(/^ *- */, "", line) }
line ~ /^ *name:/ { sub(/^ *name: */, "", line); name = line }
line ~ /^ *file:/ { sub(/^ *file: */, "", line); file = line }
END { flush() }' /var/lib/snapd/seed/seed.yaml
}

# ntl_seed_remove NOM FICHIER
ntl_seed_remove() {
    rm -f -- "/var/lib/snapd/seed/snaps/${2:?}" "/var/lib/snapd/seed/assertions/$(basename "$2" .snap).assert"
    ntl_awk -v name="$1" '
function flush() { if (block != "" && !skip) printf "%s", block; block = ""; skip = 0 }
/^snaps:/ { print; next }
/^ *-/ { flush() }
{ block = block $0 "\n"; line = $0; sub(/^ *-? */, "", line); if (line == "name: " name) skip = 1 }
END { flush() }' /var/lib/snapd/seed/seed.yaml >/var/lib/snapd/seed/seed.yaml.new
    ntl_replace /var/lib/snapd/seed/seed.yaml
}

# ntl_seed_add NOM CANAL CLASSIC FICHIER ASSERTION : sans fichier, le magasin ; le socle et les fournisseurs de contenu suivent.
ntl_seed_add() {
    local name=$1 channel=$2 classic=$3 file=$4 assertion=$5 folder needed old
    folder=$(mktemp -d)
    if [ -z "$file" ]; then
        (cd "$folder" && snap download "--channel=$channel" "$name") || ntl_fail "Snap introuvable dans le magasin : $name ($channel)"
        file=$(compgen -G "$folder/*.snap") assertion=$(compgen -G "$folder/*.assert")
    fi
    name=$(ntl_snap_field "$file" name)
    [ -n "$name" ] || ntl_fail "Ce fichier n'est pas un snap : $(basename "$4")"
    while IFS=$'\t' read -r old needed; do if [ "$old" = "$name" ]; then ntl_seed_remove "$old" "$needed"; fi; done < <(ntl_seed_list)
    # Un nom de fichier de la graine a la forme NOM_RÉVISION.snap.
    needed=${name}_x1
    if [ -n "$assertion" ]; then needed=${name}_$(sed -nE 's/^snap-revision: *//p' "$assertion" | head -n 1); fi
    install -m 600 -- "$file" "/var/lib/snapd/seed/snaps/$needed.snap"
    {
        printf '  -\n    name: %s\n    channel: %s\n' "$name" "$channel"
        if [ "$classic" = yes ] || [ "$(ntl_snap_field "$file" confinement)" = classic ]; then printf '    classic: true\n'; fi
        if [ -z "$assertion" ]; then printf '    unasserted: true\n'; fi
        printf '    file: %s\n' "$needed.snap"
    } >>/var/lib/snapd/seed/seed.yaml
    if [ -n "$assertion" ]; then install -m 644 -- "$assertion" "/var/lib/snapd/seed/assertions/$needed.assert"
    else ntl_warn "Snap sans assertion : $name ne sera ni vérifié ni mis à jour."; fi
    while IFS= read -r needed; do
        if ! ntl_seed_list | cut -f 1 | grep -x -- "$needed" >/dev/null; then ntl_seed_add "$needed" stable no '' ''; fi
    done < <(ntl_snap_needs "$file")
    rm -rf -- "${folder:?}"
}

ntl_snap_yaml() { unsquashfs -cat "$1" meta/snap.yaml 2>/dev/null; }

ntl_snap_field() { ntl_snap_yaml "$1" | ntl_awk -v key="$2:" '$1 == key && /^[a-z]/ && !done++ { gsub(/["'\'']/, "", $2); print $2 }'; }

# Socle et fournisseurs de contenu d'un snap ; « core » sans socle écrit.
ntl_snap_needs() {
    ntl_snap_yaml "$1" | ntl_awk '
{ gsub(/["'\'']/, "") }
/^base:/ { base = $2 }
/^type:/ { type = $2 }
/^ +default-provider:/ { sub(/:.*/, "", $2); print $2 }
END { if (base == "" && (type == "" || type == "app")) base = "core"; if (base != "" && base != "none" && type != "snapd") print base; if (type != "snapd") print "snapd" }' | sort -u
}

# Socles et contenus demandés par tous les snaps de la graine.
ntl_seed_needs() {
    local name file
    while IFS=$'\t' read -r name file; do ntl_snap_needs "/var/lib/snapd/seed/snaps/$file"; done < <(ntl_seed_list) | sort -u
}

# ntl_seed_unused AVANT : après un retrait, socles et contenus que plus aucun snap ne demande ; AVANT, ceux qui étaient demandés.
ntl_seed_unused() {
    local name file changed=1 needed before=$1
    while [ -n "$changed" ]; do
        changed=''
        needed=$(ntl_seed_needs)
        while IFS=$'\t' read -r name file; do
            if ntl_named "$name" "${kept[@]}" || grep -qx -- "$name" <<<"$needed"; then continue; fi
            if ! grep -qx -- "$name" <<<"$before" && ntl_snap_yaml "/var/lib/snapd/seed/snaps/$file" | grep '^apps:' >/dev/null; then continue; fi
            printf 'Snap devenu inutile : %s\n' "$name"
            ntl_seed_remove "$name" "$file"
            changed=1
        done < <(ntl_seed_list)
    done
}

# Oublie la préparation faite par Ubuntu, que la nouvelle graine contredirait ; snapd l'installe au premier démarrage.
ntl_snap_unprepare() {
    local i code=0
    if [ ! -x /usr/lib/snapd/snap-preseed ] || [ ! -e /var/lib/snapd/state.json ]; then return 0; fi
    # snap-preseed refuse « / » : la racine lui est montrée sous un second nom. Il monte aussi le snap « snapd ».
    [ -e /dev/loop-control ] || mknod -m 600 /dev/loop-control c 10 237
    for i in $(seq 0 255); do [ -e "/dev/loop$i" ] || mknod -m 600 "/dev/loop$i" b 7 "$i"; done
    mkdir -p /run/ntlike/racine
    mount --rbind / /run/ntlike/racine
    mount --make-rslave /run/ntlike/racine
    /usr/lib/snapd/snap-preseed --reset /run/ntlike/racine || code=$?
    umount -l /run/ntlike/racine
    rm -f /dev/loop-control /dev/loop[0-9]*
    [ "$code" = 0 ] || ntl_fail "La préparation des snaps n'a pas pu être annulée."
}
