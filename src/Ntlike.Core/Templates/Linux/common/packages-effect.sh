# Ce qui part avec des paquets : même calcul que LinuxPackageGraph et LinuxPackagePattern, pour que l'image perde ce que la page a montré.
#
# Table neutre, une ligne par paquet installé, champs séparés par des tabulations :
#   nom, indicateurs (a automatique, e essentiel, r requis, h retenu), taille, section, dépendances, recommandations, suggestions
# Une dépendance est la liste « a|b » des paquets installés qui la satisfont ; elles sont séparées par des virgules.

ntl_awk() { LC_ALL=C awk "$@"; }

ntl_packages_table() {
    case $NTL_FAMILY in
        debian) ntl_table_debian ;;
        redhat | suse) ntl_table_rpm ;;
        arch) ntl_table_arch ;;
        *) ntl_fail "Gestionnaire de paquets inconnu." ;;
    esac | LC_ALL=C sort -t "$(printf '\t')" -k 1,1
}

# Ajout d'un groupe de fournisseurs à la liste d'un champ, sans doublon ni dépendance envers soi-même.
NTL_AWK_GROUPS='
function group_add(list, self, names, count,   i, text) {
    if (!count) return list
    for (i = 1; i <= count; i++) { if (names[i] == self) return list; text = text (i > 1 ? "|" : "") names[i] }
    return index("," list ",", "," text ",") ? list : list (list == "" ? "" : ",") text
}'

ntl_table_debian() {
    local native states=/var/lib/apt/extended_states
    native=$(head -n 1 /var/lib/dpkg/arch 2>/dev/null) || native=
    [ -n "$native" ] || native=$(dpkg --print-architecture)
    [ -e "$states" ] || states=/dev/null
    # shellcheck disable=SC2016
    ntl_awk -v native="$native" "$NTL_AWK_GROUPS"'
function weight(c) { return c == "" || c ~ /[0-9]/ ? 0 : c == "~" ? -1 : c ~ /[A-Za-z]/ ? code[c] : code[c] + 256 }
function digits(text) { match(text, /^[0-9]*/); return RLENGTH > 0 ? RLENGTH : 0 }
function compare_part(a, b,   x, y) {
    while (a != "" || b != "") {
        while ((a != "" && a !~ /^[0-9]/) || (b != "" && b !~ /^[0-9]/)) {
            x = weight(substr(a, 1, 1)); y = weight(substr(b, 1, 1))
            if (x != y) return x - y
            a = substr(a, 2); b = substr(b, 2)
        }
        x = digits(a); y = substr(a, 1, x); a = substr(a, x + 1); sub(/^0+/, "", y); left = y
        x = digits(b); y = substr(b, 1, x); b = substr(b, x + 1); sub(/^0+/, "", y)
        if (length(left) != length(y)) return length(left) - length(y)
        if (("n" left) != ("n" y)) return ("n" left) < ("n" y) ? -1 : 1
    }
    return 0
}
function compare(a, b,   i, ea, eb, ra, rb, x) {
    if (i = index(a, ":")) { ea = substr(a, 1, i - 1); a = substr(a, i + 1) }
    if (i = index(b, ":")) { eb = substr(b, 1, i - 1); b = substr(b, i + 1) }
    if (ea + 0 != eb + 0) return ea - eb
    if (match(a, /-[^-]*$/)) { ra = substr(a, RSTART + 1); a = substr(a, 1, RSTART - 1) }
    if (match(b, /-[^-]*$/)) { rb = substr(b, RSTART + 1); b = substr(b, 1, RSTART - 1) }
    x = compare_part(a, b)
    return x ? x : compare_part(ra, rb)
}
function satisfies(version, operator, wanted,   x) {
    if (operator == "") return 1
    if (version == "") return 0
    x = compare(version, wanted)
    return operator == "<<" ? x < 0 : operator == "<=" ? x <= 0 : operator == "=" ? x == 0 : operator == ">=" ? x >= 0 : x > 0
}
# « nom:arch (>= version) » dans d_name, d_operator, d_version
function dependency(text,   i) {
    d_name = d_operator = d_version = ""
    gsub(/^[ \t\n]+/, "", text)
    if (!match(text, /^[a-z0-9][a-z0-9+.-]*/)) return 0
    d_name = substr(text, 1, RLENGTH)
    if ((i = index(text, "(")) && match(text, /\([ ]*(<<|<=|=|>=|>>)[ ]*[^) ]+/)) {
        text = substr(text, RSTART + 1, RLENGTH - 1); gsub(/ /, "", text)
        match(text, /^[<=>]+/); d_operator = substr(text, 1, RLENGTH); d_version = substr(text, RLENGTH + 1)
    }
    return 1
}
function provide(name, by, version) { count[name]++; provider[name, count[name]] = by; provided[name, count[name]] = version }
function flush(   n, i, items, key) {
    if (states) { if (f["Auto-Installed"] == 1) auto[f["Package"] ":" (f["Architecture"] == "" ? native : f["Architecture"])] = 1 }
    else if (f["Package"] != "" && f["Status"] ~ / installed$/) {
        if (f["Architecture"] == "") f["Architecture"] = "all"
        key = f["Package"] (f["Architecture"] == "all" || f["Architecture"] == native ? "" : ":" f["Architecture"])
        total++; name[total] = key; plain[total] = f["Package"]; arch[total] = f["Architecture"]
        size[total] = f["Installed-Size"] * 1024; section[total] = f["Section"]
        flags[total] = (f["Essential"] == "yes" || f["Protected"] == "yes" || f["Important"] == "yes" ? "e" : "") (f["Priority"] == "required" ? "r" : "") (f["Status"] ~ /^hold/ ? "h" : "")
        depends[total] = f["Pre-Depends"] "," f["Depends"]; recommends[total] = f["Recommends"]; suggests[total] = f["Suggests"]
        provide(f["Package"], key, f["Version"])
        n = split(f["Provides"], items, ",")
        for (i = 1; i <= n; i++) if (dependency(items[i])) provide(d_name, key, d_version)
    }
    split("", f)
}
function groups(text, self,   n, i, m, j, k, items, choices, names, found, seen, list) {
    n = split(text, items, ",")
    for (i = 1; i <= n; i++) {
        found = 0; split("", seen); m = split(items[i], choices, "|")
        for (j = 1; j <= m; j++) if (dependency(choices[j])) for (k = 1; k <= count[d_name]; k++)
            if (!(provider[d_name, k] in seen) && satisfies(provided[d_name, k], d_operator, d_version)) { seen[provider[d_name, k]] = 1; names[++found] = provider[d_name, k] }
        list = group_add(list, self, names, found)
    }
    return list
}
BEGIN { for (i = 32; i < 127; i++) code[sprintf("%c", i)] = i }
FILENAME != file { flush(); file = FILENAME; states = file ~ /extended_states$/ }
/^$/ { flush(); field = ""; next }
/^[ \t]/ { if (field != "" && field != "Description" && field != "Conffiles") f[field] = f[field] " " $0; next }
{ i = index($0, ":"); field = substr($0, 1, i - 1); value = substr($0, i + 1); sub(/^[ \t]+/, "", value); sub(/[ \t]+$/, "", value); f[field] = value }
END {
    flush()
    for (i = 1; i <= total; i++) {
        a = plain[i] ":" (arch[i] == "all" ? native : arch[i])
        printf "%s\t%s\t%.0f\t%s\t%s\t%s\t%s\n", name[i], (a in auto || (plain[i] ":all") in auto ? "a" : "") flags[i], size[i], section[i], \
            groups(depends[i], name[i]), groups(recommends[i], name[i]), groups(suggests[i], name[i])
    }
}' /var/lib/dpkg/status "$states"
}

# Paquets installés comme dépendance d'après dnf 5, dnf 4 ou zypper.
ntl_rpm_automatic() {
    local python history=/var/lib/dnf/history.sqlite found=
    if [ -e /usr/lib/sysimage/libdnf5/packages.toml ]; then
        found=$(sed -nE 's/^"?([^"=[]+)\.[a-z0-9_]+"? *= *(\{ *reason *= *)?"([Ww]eak )?[Dd]ependency".*/\1/p' /usr/lib/sysimage/libdnf5/packages.toml)
    fi
    if [ -z "$found" ] && [ -e "$history" ]; then
        for python in python3 /usr/libexec/platform-python; do
            command -v "$python" >/dev/null || continue
            found=$("$python" -I -c '
import sqlite3, sys
last = dict(sqlite3.connect(sys.argv[1]).execute("select r.name, t.reason from trans_item t join rpm r on r.item_id = t.item_id where t.action in (1, 3, 5, 6, 8, 9) order by t.id"))
print("\n".join(n for n, reason in last.items() if reason in (1, 4)))' "$history" 2>/dev/null) || found=
            break
        done
    fi
    printf '%s\n' "$found"
    if [ -e /var/lib/zypp/AutoInstalled ]; then grep -v '^#' /var/lib/zypp/AutoInstalled || true; fi
}

ntl_rpm_held() {
    if [ -e /etc/dnf/plugins/versionlock.list ]; then sed -E '/^ *([#!]|$)/d; s/^[0-9]+://; s/-([0-9]+:|\*:)?[0-9].*$//' /etc/dnf/plugins/versionlock.list; fi
    if [ -e /etc/dnf/versionlock.toml ]; then sed -nE 's/^ *name *= *"([^"]+)".*/\1/p' /etc/dnf/versionlock.toml; fi
    if [ -e /etc/zypp/locks ]; then sed -nE 's/^ *solvable_name: *([^ ]+).*/\1/p' /etc/zypp/locks; fi
}

ntl_table_rpm() {
    local work path
    work=$(mktemp -d)
    rpm -qa --qf 'N\t%{NAME}\t%{LONGSIZE}\t%{GROUP}\n[P\t%{=NAME}\t%{PROVIDENAME}\n][R\t%{=NAME}\t%{REQUIRENAME}\t%{REQUIREFLAGS:deptype}\n][W\t%{=NAME}\t%{RECOMMENDNAME}\n]' >"$work/all" 2>/dev/null
    ntl_rpm_automatic | sed 's/^/A\t/' >"$work/marks"
    ntl_rpm_held | sed 's/^/H\t/' >>"$work/marks"
    if [ -d /etc/dnf/protected.d ]; then find /etc/dnf/protected.d -name '*.conf' -exec sed -nE 's/^ *([A-Za-z0-9_.+-]+) *$/E\t\1/p' {} + >>"$work/marks"; fi
    # Chemins exigés que personne n'annonce : les fichiers des paquets répondent.
    ntl_awk -F '\t' '$1 == "P" { known[$3] = 1 } ($1 == "R" || $1 == "W") && $3 ~ /^\// { wanted[$3] = 1 } END { for (p in wanted) if (!(p in known)) print p }' "$work/all" |
        LC_ALL=C sort >"$work/paths"
    while IFS= read -r path; do
        rpm -q --whatprovides --qf "P\t%{NAME}\t$path\n" "$path" 2>/dev/null | grep '^P' >>"$work/marks" || true
    done <"$work/paths"
    # shellcheck disable=SC2016
    ntl_awk -F '\t' "$NTL_AWK_GROUPS"'
function provide(what, by) { if (!((what, by) in known)) { known[what, by] = 1; count[what]++; provider[what, count[what]] = by } }
function resolve(what, names,   n, i, words, left, right, word) {
    if (what !~ /^\(/) { for (i = 1; i <= count[what]; i++) names[i] = provider[what, i]; return count[what] + 0 }
    n = split(substr(what, 2, length(what) - 2), words, " ")
    left = words[1]; i = words[2] ~ /^[<>=]+$/ ? 4 : 2; word = words[i]; right = words[i + 1]
    if (right == "" || (word != "or" && word != "with" && word != "and" && !(word == "if" && count[right]))) return 0
    n = 0; split("", both)
    for (i = 1; i <= count[left]; i++) { both[provider[left, i]] = 1; names[++n] = provider[left, i] }
    if (word == "or") for (i = 1; i <= count[right]; i++) if (!(provider[right, i] in both)) names[++n] = provider[right, i]
    return n
}
$2 == "gpg-pubkey" { next }
$1 == "N" { if (!($2 in size)) order[++total] = $2; size[$2] = $3; section[$2] = $4 == "Unspecified" ? "" : $4; provide($2, $2) }
$1 == "P" { provide($3, $2) }
$1 == "R" && $3 != "(none)" && $3 !~ /^rpmlib\(/ {
    kinds = "," $4 ","; gsub(/,(pre|post|pretrans|posttrans|interp)/, "", kinds); wanted = "," $4 ","
    needed[++needs] = $3; by[needs] = $2; weak[needs] = kinds == "," && wanted ~ /,(pre|post|pretrans|posttrans),/
}
$1 == "W" && $3 != "(none)" { needed[++needs] = $3; by[needs] = $2; weak[needs] = 1 }
$1 ~ /^[AHE]$/ { mark[$1, $2] = 1 }
END {
    for (i = 1; i <= needs; i++) {
        found = resolve(needed[i], names); self = by[i]
        if (weak[i]) recommends[self] = group_add(recommends[self], self, names, found); else depends[self] = group_add(depends[self], self, names, found)
    }
    for (i = 1; i <= total; i++) {
        p = order[i]
        printf "%s\t%s%s%s\t%s\t%s\t%s\t%s\t\n", p, ("A", p) in mark ? "a" : "", ("E", p) in mark ? "e" : "", ("H", p) in mark ? "h" : "", size[p], section[p], depends[p], recommends[p]
    }
}' "$work/all" "$work/marks"
    rm -rf -- "${work:?}"
}

ntl_table_arch() {
    # shellcheck disable=SC2016
    ntl_awk "$NTL_AWK_GROUPS"'
function bare(text) { sub(/:.*/, "", text); sub(/[<>=].*/, "", text); gsub(/ /, "", text); return text }
function provide(what, by) { if (!((what, by) in known)) { known[what, by] = 1; count[what]++; provider[what, count[what]] = by } }
function groups(text, self,   n, i, k, items, names, list) {
    n = split(text, items, "\n")
    for (i = 1; i <= n; i++) if (items[i] != "") {
        for (k = 1; k <= count[items[i]]; k++) names[k] = provider[items[i], k]
        list = group_add(list, self, names, count[items[i]] + 0)
    }
    return list
}
FILENAME == "/etc/pacman.conf" {
    if ($0 ~ /^[ \t]*(HoldPkg|IgnorePkg)[ \t]*=/) { flag = $0 ~ /HoldPkg/ ? "e" : "h"; sub(/^[^=]*=/, ""); n = split($0, words, " "); for (i = 1; i <= n; i++) mark[flag, words[i]] = 1 }
    next
}
/^%[A-Z0-9_]+%$/ { field = $0; next }
$0 == "" { next }
field == "%NAME%" { name = $0; order[++total] = name; provide(name, name) }
field == "%SIZE%" { size[name] = $0 }
field == "%REASON%" { reason[name] = $0 }
field == "%GROUPS%" { section[name] = section[name] (section[name] == "" ? "" : " ") $0 }
field == "%PROVIDES%" { provide(bare($0), name) }
field == "%DEPENDS%" { depends[name] = depends[name] "\n" bare($0) }
field == "%OPTDEPENDS%" { suggests[name] = suggests[name] "\n" bare($0) }
END {
    for (i = 1; i <= total; i++) {
        p = order[i]
        printf "%s\t%s%s%s\t%.0f\t%s\t%s\t\t%s\n", p, reason[p] == 1 ? "a" : "", ("e", p) in mark ? "e" : "", ("h", p) in mark ? "h" : "", size[p], section[p], groups(depends[p], p), groups(suggests[p], p)
    }
}' /etc/pacman.conf /var/lib/pacman/local/*/desc
}

# ntl_packages_effect TABLE <demandes : ce qui part, une ligne « genre<TAB>nom<TAB>taille ».
# Demandes, une par ligne : « remove MOTIF » ou « group MOTIF » (sans remarque s'il ne désigne rien), « alone MOTIF », « keep MOTIF »,
# « language CODE », « unused no ». Genres : asked, dependent, unused, alone ; « absent » pour un nom que l'image n'a pas ;
# « idle » pour ce que plus rien ne retient avant tout retrait.
ntl_packages_effect() {
    # shellcheck disable=SC2016
    ntl_awk -F '\t' -v base="${NTL_BASE_PACKAGES//$'\n'/ }" '
# Langues à trois lettres : même liste que LinuxPackagePattern.LongLanguages.
BEGIN { any = "[a-z][a-z]|ast|ber|bho|ckb|crh|csb|dsb|fil|fur|gez|haw|hne|hsb|kab|kmr|kok|lij|lzh|mag|mai|mni|nan|nds|nso|sat|sco|szl|tig|trv|wae|wal|yue|zgh"; kept = "en"; clean = 1; n = split(base, items, " "); for (i = 1; i <= n; i++) isBase[items[i]] = 1 }
function expression(text, languages,   i, c, j, out) {
    out = "^"
    for (i = 1; i <= length(text); i++) {
        c = substr(text, i, 1)
        if (substr(text, i, 3) == "{l}") { out = out "(" languages ")([-_@][A-Za-z0-9]+)?"; i += 2 }
        else if (c == "[" && (j = index(substr(text, i + 1), "]")) > 1) { out = out "[" substr(text, i + 1, j - 1) "]"; i += j }
        else if (c == "*") out = out ".*"
        else if (c == "?") out = out "."
        else if (c ~ /[A-Za-z0-9:_@~=-]/) out = out c
        else out = out "[" c "]"
    }
    return out "$"
}
function choose(set, text,   off, bySection, isPattern, any_, kept_, i, value, found) {
    off = text ~ /^!/; if (off) text = substr(text, 2)
    bySection = text ~ /^section:/; if (bySection) text = substr(text, 9)
    isPattern = text ~ /[*?[]/ || index(text, "{l}")
    if (isPattern) { any_ = expression(text, any); kept_ = index(text, "{l}") ? expression(text, kept) : "" }
    if (!isPattern && !bySection) { if (text in size) { if (off) delete chosen[set, text]; else chosen[set, text] = 1; return 1 } return off }
    for (i = 1; i <= total; i++) {
        value = bySection ? last[name[i]] : name[i]
        if (isPattern ? value ~ any_ && !(kept_ != "" && value ~ kept_) : value == text) { found = 1; if (off) delete chosen[set, name[i]]; else chosen[set, name[i]] = 1 }
    }
    return found || off
}
# Un groupe est parti quand tous ses fournisseurs le sont.
function lost(list,   n, i, m, j, items, choices, left) {
    n = split(list, items, ",")
    for (i = 1; i <= n; i++) {
        m = split(items[i], choices, "|"); left = 0
        for (j = 1; j <= m; j++) if (!(choices[j] in gone)) { left = 1; break }
        if (!left) return 1
    }
    return 0
}
function reach(p) { if (!(p in seen) && !(p in gone)) { seen[p] = 1; queue[++tail] = p } }
function reach_all(list,   n, i, items) { gsub(/\|/, ",", list); n = split(list, items, ","); for (i = 1; i <= n; i++) reach(items[i]) }
function mark_unused(result,   i, p, head) {
    split("", seen); split("", queue); tail = 0; head = 1
    for (i = 1; i <= total; i++) { p = name[i]; if (p in root || (!clean && (("k", p) in chosen || ("s", p) in chosen))) reach(p) }
    if (!clean) for (i = 1; i <= total; i++) { p = name[i]; if (p in gone && !(("r", p) in chosen) && (last[p] == "metapackages" || last[p] == "tasks")) reach_all(depends[p] "," recommends[p]) }
    while (head <= tail) { p = queue[head++]; reach_all(depends[p]); reach_all(recommends[p]); reach_all(suggests[p]) }
    for (i = 1; i <= total; i++) { p = name[i]; if (!(p in seen) && !(p in gone)) result[p] = 1 }
}
FNR == NR {
    name[++total] = $1; flags[$1] = $2; size[$1] = $3; depends[$1] = $5; recommends[$1] = $6; suggests[$1] = $7
    last[$1] = $4; sub(/^.*\//, "", last[$1])
    if ($1 ~ /^linux-image-[0-9]+\./) kernel[++kernels] = substr($1, 12)
    n = split($5, items, /[,|]/)
    for (i = 1; i <= n; i++) if (!((items[i], $1) in isUser)) { isUser[items[i], $1] = 1; users[items[i]] = users[items[i]] " " $1 }
    next
}
$1 == "language" { split($2, words, /[-_@.]/); word = tolower(words[1]); if (word ~ /^[a-z][a-z][a-z]?$/) kept = kept "|" word; next }
$1 == "unused" { withoutUnused = $2 == "no"; next }
NF >= 2 { kind[++requests] = $1; wanted[requests] = $2 }
END {
    for (i = 1; i <= total; i++) {
        p = name[i]
        isRoot = flags[p] !~ /a/ || p in isBase || flags[p] ~ /[erh]/ || p ~ /^(firmware-linux.*|linux-firmware|linux-image-[a-z0-9]*|linux-image-[a-z0-9]*-[a-z0-9]*)$/
        for (k = 1; !isRoot && k <= kernels; k++) if (length(p) > length(kernel[k]) && substr(p, length(p) - length(kernel[k]) + 1) == kernel[k]) {
            start = substr(p, 1, length(p) - length(kernel[k])); isRoot = start ~ /^linux-/ || start ~ /-(modules|kernel)$/
        }
        if (isRoot) root[p] = 1
    }
    mark_unused(before)
    for (p in before) print "idle\t" p "\t" size[p]
    if (!requests) exit
    clean = 0
    for (i = 1; i <= requests; i++) {
        found = choose(kind[i] == "alone" ? "s" : kind[i] == "keep" ? "k" : "r", wanted[i])
        if (!found && (kind[i] == "remove" || kind[i] == "alone")) print "absent\t" wanted[i] "\t0"
    }
    # Demandé seul l emporte sur demandé ; demandé l emporte sur gardé.
    for (i = 1; i <= total; i++) { p = name[i]; if (("s", p) in chosen) delete chosen["r", p]; if (("r", p) in chosen) delete chosen["k", p] }
    head = 1; tail = 0
    for (i = 1; i <= total; i++) if (("k", name[i]) in chosen) { protected[name[i]] = 1; line[++tail] = name[i] }
    while (head <= tail) {
        p = line[head++]; n = split(depends[p], items, ",")
        for (i = 1; i <= n; i++) {
            m = split(items[i], choices, "|"); found = 0; next_ = ""
            for (j = 1; j <= m; j++) { q = choices[j]; if (q in protected || ("s", q) in chosen) found = 1; if (next_ == "" && !(("r", q) in chosen)) next_ = q }
            if (found) continue
            if (next_ != "") { protected[next_] = 1; line[++tail] = next_ }
            else chosen["s", choices[1]] = 1
        }
    }
    head = 1; tail = 0
    for (i = 1; i <= total; i++) { p = name[i]; if (("s", p) in chosen) delete chosen["r", p]; else if (("r", p) in chosen) { gone[p] = 1; pending[++tail] = p } }
    while (head <= tail) {
        n = split(users[pending[head++]], items, " ")
        for (i = 1; i <= n; i++) { p = items[i]; if (!(p in gone) && !(p in protected) && !(("s", p) in chosen) && lost(depends[p])) { gone[p] = 1; pending[++tail] = p } }
    }
    if (!withoutUnused) mark_unused(after)
    for (i = 1; i <= total; i++) {
        p = name[i]
        if (("r", p) in chosen) print "asked\t" p "\t" size[p]
        else if (("s", p) in chosen) print "alone\t" p "\t" size[p]
        else if (p in gone) print "dependent\t" p "\t" size[p]
        else if (p in after && !(p in before)) print "unused\t" p "\t" size[p]
    }
}' "$1" -
}
