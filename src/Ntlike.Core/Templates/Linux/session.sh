#!/bin/bash
# session.sh IDENTIFIANT — exécute en root des étapes (scripts bash) reçues sur l'entrée standard, dans un espace de montage et de
# processus privé : quand la session s'arrête, même brutalement, ses processus et ses montages disparaissent.
# session.sh IDENTIFIANT --stop — arrête cette session de l'extérieur, si la fermeture de son entrée n'a pas suffi.
#
# Entrée : lignes terminées par LF ; les contenus suivent en octets bruts.
#   ntlike 1 JETON        première ligne ; JETON marque les lignes de la session dans la sortie
#   work DOSSIER          dossier de travail (chemin absolu), réservé à cette session par un verrou
#   file NOM OCTETS       écrit dans $NTLIKE_FILES/NOM (mémoire, visible de cette session seulement)
#   secret NOM OCTETS     écrit dans $NTLIKE_SECRETS/NOM (idem)
#   step NOM OCTETS       script exécuté tout de suite ; attendre sa ligne « done » avant d'envoyer autre chose que « cancel »
#   cancel                arrête l'étape en cours, la session continue
#   end                   termine la session
# La fermeture de l'entrée arrête l'étape en cours et termine la session.
# Sortie : celle des étapes, et les marques « ##ntlike:JETON … » : ready, waiting, work, start NOM, left PROCESSUS…, done NOM CODE,
# error TEXTE, bye. Une marque peut suivre une sortie sans fin de ligne : la chercher partout dans la ligne, pas seulement au début.
# Codes : 0 terminée ; 130 interrompue ; 64 demande incorrecte ; 70 isolement impossible ; 73 identifiant déjà utilisé ;
# 75 session impossible à arrêter ; 77 droits insuffisants.
set -uo pipefail
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C.UTF-8
umask 077
cd / || exit 70   # wsl.exe traduit le dossier courant de Windows : ne pas en dépendre

base=/run/ntlike
id=${1:-}
[[ $id =~ ^[A-Za-z0-9_-]{1,64}$ ]] || { echo "Identifiant de session incorrect." >&2; exit 64; }
[[ $EUID -eq 0 ]] || { echo "Droits d'administrateur (root) requis." >&2; exit 77; }
folder=$base/$id
delay=${NTLIKE_STOP_DELAY:-10}   # secondes laissées aux scripts pour ranger avant l'arrêt forcé

# Vrai si le processus $1 est une session.
is_session() { [[ $1 =~ ^[0-9]+$ && -d /proc/$1 && $(tr '\0' ' ' <"/proc/$1/cmdline" 2>/dev/null) == *"$base"/.ntlike-session.* ]]; }

# Libère les périphériques en boucle posés sur le dossier $1 ; à appeler en tenant son verrou. Le chemin affiché ne suffit pas : quand
# l'espace de montage a disparu, il devient relatif au montage qui portait le dossier. L'inode reste sûr.
detach_loops() {
  local loop number inode file here
  [[ $1 == /?* && -d $1 ]] || return 0
  here=$(stat -c '%Hd:%Ld' "$1")
  while read -r loop number inode file; do
    if [[ $file != "$1"/* ]]; then   # chemin exact mais ailleurs (snaps…) : pas à nous ; chemin devenu faux : chercher l'inode
      [[ $number == "$here" && $(stat -c '%Hd:%Ld %i' "$file") != "$number $inode" && -n $(find "$1" -xdev -inum "$inode" -print -quit) ]] || continue
    fi
    losetup -d "$loop"
  done < <(losetup -l -n -O NAME,BACK-MAJ:MIN,BACK-INO,BACK-FILE) 2>/dev/null
  return 0
}

# ---------------------------------------------------------------- second canal : arrête une session
if [[ ${2:-} == --stop ]]; then
  [[ $0 != "$base"/.ntlike-session.* ]] || rm -f -- "$0"   # déjà ouvert
  pid=$(cat "$folder/pid" 2>/dev/null) || exit 0
  is_session "$pid" || exit 0
  pkill -TERM -P "$pid"
  for ((i = 0; i < (delay + 5) * 10; i++)); do is_session "$pid" || exit 0; sleep 0.1; done
  kill -KILL "$pid"   # unshare entraîne tout l'espace avec lui
  for ((i = 0; i < 50; i++)); do is_session "$pid" || exit 0; sleep 0.1; done
  exit 75
fi

# ---------------------------------------------------------------- à l'extérieur : prépare l'isolement, range après la fin
if [[ ${2:-} != --inside ]]; then
  # Oublie une session finie : ses boucles, si personne d'autre ne se sert de son dossier de travail, et ses fichiers.
  forget() {
    local work=''
    [[ -r $1/work ]] && work=$(<"$1/work")
    if [[ $work == /?* && -d $work ]] && exec 9<"$work"; then
      flock -n 9 && detach_loops "$work"
      exec 9<&-
      # Hors de l'espace privé : plus aucun montage n'y est visible. Un dossier par session : la suivante a déjà pu commencer.
      [[ ! -f $work/session-${1##*/}/pool/home ]] || rmdir -- "$(<"$work/session-${1##*/}/pool/home")"   # clé du dépôt, en mémoire : ntl_pool_key
      [[ ! -d $work/session-${1##*/} ]] || rm -rf --one-file-system -- "$work/session-${1##*/}"
    fi
    rm -rf --one-file-system -- "$1"
  }
  mkdir -p "$base"
  exec 8>"$base/.lock"; flock 8
  find "$base" -maxdepth 1 -name '.ntlike-session.*' -mmin +1 -delete   # programmes reçus par des sessions tuées ; déjà ouverts sinon
  for old in "$base"/*/; do   # sessions tuées sans avoir pu ranger
    [[ -d $old ]] || continue
    is_session "$(cat "$old/pid" 2>/dev/null)" || forget "${old%/}"
  done
  mkdir "$folder" 2>/dev/null || { echo "La session $id existe déjà." >&2; exit 73; }
  setpriv --pdeathsig KILL unshare --mount --propagation private --pid --fork --kill-child=KILL --mount-proc \
    -- /bin/bash "$0" "$id" --inside <&0 8>&- &
  child=$!
  echo "$child" >"$folder/pid"
  exec 8>&- </dev/null
  trap 'pkill -TERM -P "$child"' TERM HUP INT
  while :; do wait "$child"; code=$?; [[ -d /proc/$child ]] || break; done
  forget "$folder"
  [[ $0 != "$base"/.ntlike-session.* ]] || rm -f -- "$0"
  exit "$code"
fi

# ---------------------------------------------------------------- à l'intérieur : processus 1 de son propre espace
# « kill -1 » vise tous les processus de l'espace : jamais ailleurs que dans le nôtre.
[[ $$ -eq 1 && $(readlink /proc/self/ns/mnt) != "" ]] || { echo "Isolement impossible." >&2; exit 70; }
exec 3<&0 </dev/null
private=$folder/private
mkdir -p "$private" && mount -t tmpfs -o mode=700 ntlike "$private" && mkdir "$private/files" "$private/secrets" || exit 70
token='' work=''

say() { printf '##ntlike:%s %s\n' "$token" "$*"; }
refuse() { say "error $*"; exit 64; }
valid_name() { [[ $1 =~ ^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$ && $2 =~ ^[0-9]{1,12}$ ]]; }
receive() { head -c "$2" <&3 >"$1" && [[ $(stat -c %s "$1") -eq $2 ]]; }

others() {   # processus encore présents dans l'espace, sauf le nôtre
  local p name=
  for p in /proc/[0-9]*; do
    p=${p#/proc/}
    [[ $p -eq 1 || $p -eq $BASHPID ]] && continue
    { read -r name <"/proc/$p/comm"; } 2>/dev/null && printf '%s ' "$name"
  done
}
clear_processes() {    # arrête tout le reste : demande d'abord, force ensuite ; $1 = secondes laissées
  local i
  [[ $$ -eq 1 ]] || exit 70
  kill -TERM -1 2>/dev/null || return 0
  for ((i = 0; i < $1 * 10; i++)); do
    [[ -z $(others) ]] && return 0
    sleep 0.1
  done
  kill -KILL -1 2>/dev/null
  while [[ -n $(others) ]] && ((i++ < $1 * 10 + 50)); do sleep 0.1; done
  return 0
}
leave() { [[ -z $work ]] || detach_loops "$work"; say bye; exit "$1"; }   # ici, les chemins sont encore exacts
# shellcheck disable=SC2317
interrupt() { trap '' TERM; clear_processes "$delay"; leave 130; }
trap interrupt TERM

run_step() {   # $1 = nom, $2 = script
  local first='' code=0 left
  say "start $1"
  # Droits habituels des fichiers créés par l'étape : ceux de la session (077) rendraient l'image illisible pour ses utilisateurs.
  ( umask 022
    exec env -i PATH="$PATH" HOME=/root LANG=C.UTF-8 LC_ALL=C.UTF-8 TERM=dumb \
      NTLIKE_FILES="$private/files" NTLIKE_SECRETS="$private/secrets" NTLIKE_WORK="$work" \
      ${SUDO_UID:+NTLIKE_OWNER="$SUDO_UID:${SUDO_GID:-$SUDO_UID}"} \
      setsid /bin/bash "$2" ) </dev/null 2>&1 3<&- 4<&- &
  step=$!
  # Veille sur l'entrée pendant l'étape : « cancel » (10), fermeture (11), autre chose (12)
  ( trap - TERM; IFS= read -r word || exit 11; [[ ${word%$'\r'} == cancel ]] && exit 10; exit 12 ) <&3 4<&- &
  watch=$!
  wait -n -p first "$step" "$watch"; code=$?
  if [[ $first == "$step" ]]; then
    kill -KILL "$watch" 2>/dev/null; wait "$watch" 2>/dev/null
    left=$(others)
    [[ -z $left ]] || { say "left $left"; clear_processes 2; }   # démons laissés par l'étape : ils bloqueraient les démontages
    say "done $1 $code"
    return
  fi
  clear_processes "$delay"
  say "done $1 130"
  [[ $code -eq 10 ]] && return
  [[ $code -eq 12 ]] && refuse "demande reçue pendant une étape"
  leave 130
}

IFS= read -r line <&3 || exit 64
line=${line%$'\r'}; line=${line#$'\xef\xbb\xbf'}   # Windows PowerShell peut écrire une marque d'ordre des octets
[[ $line =~ ^ntlike\ 1\ ([A-Za-z0-9]{8,64})$ ]] || refuse "première ligne incorrecte"
token=${BASH_REMATCH[1]}
say ready

while IFS= read -r line <&3; do
  line=${line%$'\r'}
  word=${line%% *}; rest=${line#"$word"}; rest=${rest# }
  case $word in
    work)
      [[ $rest == /?* && $rest != */../* ]] || refuse "dossier de travail incorrect"
      if ! mkdir -p "$rest" || ! exec 4<"$rest"; then refuse "dossier de travail impossible à ouvrir"; fi
      if ! flock -n 4; then
        say waiting
        until flock -w 1 4; do
          read -r -t 0 -u 3 && { IFS= read -r line <&3 && [[ $line != cancel* ]] && refuse "demande reçue pendant l'attente"; exit 130; }
        done
      fi
      work=$rest; printf '%s' "$work" >"$folder/work"
      # Restes de sessions et de scripts tués : le verrou garantit que personne ne s'en sert.
      detach_loops "$work"
      find "$work" -regextype posix-extended -mindepth 1 -maxdepth 1 -type d -regex '.*/(session-n[0-9a-f]{12}|export\.[0-9]+)' -exec rm -rf --one-file-system -- {} +
      say work ;;
    file | secret)
      name=${rest% *} size=${rest##* }
      valid_name "$name" "$size" || refuse "nom ou taille incorrects"
      receive "$private/${word}s/$name" "$size" || refuse "contenu incomplet : $name" ;;
    step)
      name=${rest% *} size=${rest##* }
      valid_name "$name" "$size" || refuse "nom ou taille incorrects"
      receive "$private/step" "$size" || refuse "contenu incomplet : $name"
      run_step "$name" "$private/step" ;;
    cancel) ;;   # arrivé après la fin de l'étape visée
    end) leave 0 ;;
    *) refuse "demande inconnue" ;;
  esac
done
leave 0
