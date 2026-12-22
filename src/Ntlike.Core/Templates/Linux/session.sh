#!/bin/bash
# ntlike-session IDENTIFIANT — exécute en root des étapes (scripts bash) reçues sur l'entrée standard, dans un espace de montage et de
# processus privé : quand la session s'arrête, même brutalement, ses processus et ses montages disparaissent.
#
# Entrée : lignes terminées par LF ; les contenus suivent en octets bruts.
#   ntlike 1 JETON        première ligne ; JETON marque les lignes de la session dans la sortie
#   travail DOSSIER       dossier de travail (chemin absolu), réservé à cette session par un verrou
#   fichier NOM OCTETS    écrit dans $NTLIKE_FICHIERS/NOM (mémoire, visible de cette session seulement)
#   secret NOM OCTETS     écrit dans $NTLIKE_SECRETS/NOM (idem)
#   etape NOM OCTETS      script exécuté tout de suite ; attendre sa ligne « fin » avant d'envoyer autre chose que « annuler »
#   annuler               arrête l'étape en cours, la session continue
#   fin                   termine la session
# La fermeture de l'entrée arrête l'étape en cours et termine la session.
# Sortie : celle des étapes, et les marques « ##ntlike:JETON … » : pret, attente, debut NOM, reste PROCESSUS…, fin NOM CODE, erreur TEXTE, adieu.
# Une marque peut suivre une sortie sans fin de ligne : la chercher partout dans la ligne, pas seulement au début.
# Codes : 0 terminée ; 130 interrompue ; 64 demande incorrecte ; 70 isolement impossible ; 73 identifiant déjà utilisé.
set -uo pipefail
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C.UTF-8
umask 077
cd / || exit 70   # wsl.exe traduit le dossier courant de Windows : ne pas en dépendre

base=/run/ntlike
id=${1:-}
[[ $id =~ ^[A-Za-z0-9_-]{1,64}$ ]] || { echo "ntlike-session : identifiant incorrect" >&2; exit 64; }
d=$base/$id
delai=${NTLIKE_DELAI_ARRET:-10}   # secondes laissées aux scripts pour ranger avant l'arrêt forcé

# ---------------------------------------------------------------- à l'extérieur : prépare l'isolement, range après la fin
if [[ ${2:-} != --dedans ]]; then
  # Libère les périphériques en boucle posés sur le dossier de travail, puis oublie la session.
  ranger() {
    local travail='' dev fichier
    [[ -r $1/travail ]] && travail=$(<"$1/travail")
    if [[ $travail == /?* ]]; then
      while read -r dev fichier; do
        [[ $fichier == "$travail"/* ]] && losetup -d "$dev"
      done < <(losetup -l -n -O NAME,BACK-FILE 2>/dev/null)
      # Hors de l'espace privé : plus aucun montage n'y est visible. Un dossier par session : la suivante a déjà pu commencer.
      [[ ! -d $travail/session-${1##*/} ]] || rm -rf --one-file-system -- "$travail/session-${1##*/}"
    fi
    rm -rf --one-file-system -- "$1"
  }
  mkdir -p "$base"
  exec 8>"$base/.verrou"; flock 8
  find "$base" -maxdepth 1 -name '.ntlike-session.*' -mmin +1 -delete   # programmes reçus par des sessions tuées ; déjà ouverts sinon
  for ancien in "$base"/*/; do   # sessions tuées sans avoir pu ranger
    [[ -d $ancien ]] || continue
    p=$(cat "$ancien/pid" 2>/dev/null) || p=
    [[ -n $p && -d /proc/$p && $(tr '\0' ' ' <"/proc/$p/cmdline" 2>/dev/null) == *ntlike-session* ]] || ranger "${ancien%/}"
  done
  mkdir "$d" 2>/dev/null || { echo "ntlike-session : $id existe déjà" >&2; exit 73; }
  setpriv --pdeathsig KILL unshare --mount --propagation private --pid --fork --kill-child=KILL --mount-proc \
    -- /bin/bash "$0" "$id" --dedans <&0 8>&- &
  fils=$!
  echo "$fils" >"$d/pid"
  exec 8>&- </dev/null
  trap 'pkill -TERM -P "$fils"' TERM HUP INT
  while :; do wait "$fils"; code=$?; [[ -d /proc/$fils ]] || break; done
  ranger "$d"
  [[ $0 != "$base"/.ntlike-session.* ]] || rm -f -- "$0"
  exit "$code"
fi

# ---------------------------------------------------------------- à l'intérieur : processus 1 de son propre espace
# « kill -1 » vise tous les processus de l'espace : jamais ailleurs que dans le nôtre.
[[ $$ -eq 1 && $(readlink /proc/self/ns/mnt) != "" ]] || { echo "ntlike-session : isolement impossible" >&2; exit 70; }
exec 3<&0 </dev/null
prive=$d/prive
mkdir -p "$prive" && mount -t tmpfs -o mode=700 ntlike "$prive" && mkdir "$prive/fichiers" "$prive/secrets" || exit 70
jeton='' travail=''

dire() { printf '##ntlike:%s %s\n' "$jeton" "$*"; }
refuser() { dire "erreur $*"; exit 64; }
nom_correct() { [[ $1 =~ ^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$ && $2 =~ ^[0-9]{1,12}$ ]]; }
recevoir() { head -c "$2" <&3 >"$1" && [[ $(stat -c %s "$1") -eq $2 ]]; }

autres() {   # processus encore présents dans l'espace, sauf le nôtre
  local p n=
  for p in /proc/[0-9]*; do
    p=${p#/proc/}
    [[ $p -eq 1 || $p -eq $BASHPID ]] && continue
    { read -r n <"/proc/$p/comm"; } 2>/dev/null && printf '%s ' "$n"
  done
}
vider() {    # arrête tout le reste : demande d'abord, force ensuite ; $1 = secondes laissées
  local i
  [[ $$ -eq 1 ]] || exit 70
  kill -TERM -1 2>/dev/null || return 0
  for ((i = 0; i < $1 * 10; i++)); do
    [[ -z $(autres) ]] && return 0
    sleep 0.1
  done
  kill -KILL -1 2>/dev/null
  while [[ -n $(autres) ]] && ((i++ < $1 * 10 + 50)); do sleep 0.1; done
  return 0
}
interrompre() { trap '' TERM; vider "$delai"; dire "adieu"; exit 130; }
trap interrompre TERM

executer() {   # $1 = nom, $2 = script
  local premier='' code=0 reste
  dire "debut $1"
  # Droits habituels des fichiers créés par l'étape : ceux de la session (077) rendraient l'image illisible pour ses utilisateurs.
  ( umask 022
    exec env -i PATH="$PATH" HOME=/root LANG=C.UTF-8 LC_ALL=C.UTF-8 TERM=dumb \
      NTLIKE_FICHIERS="$prive/fichiers" NTLIKE_SECRETS="$prive/secrets" NTLIKE_TRAVAIL="$travail" \
      setsid /bin/bash "$2" ) </dev/null 2>&1 3<&- 4<&- &
  etape=$!
  # Veille sur l'entrée pendant l'étape : « annuler » (10), fermeture (11), autre chose (12)
  ( trap - TERM; IFS= read -r mot || exit 11; [[ ${mot%$'\r'} == annuler ]] && exit 10; exit 12 ) <&3 4<&- &
  veille=$!
  wait -n -p premier "$etape" "$veille"; code=$?
  if [[ $premier == "$etape" ]]; then
    kill -KILL "$veille" 2>/dev/null; wait "$veille" 2>/dev/null
    reste=$(autres)
    [[ -z $reste ]] || { dire "reste $reste"; vider 2; }   # démons laissés par l'étape : ils bloqueraient les démontages
    dire "fin $1 $code"
    return
  fi
  vider "$delai"
  dire "fin $1 130"
  [[ $code -eq 10 ]] && return
  [[ $code -eq 12 ]] && refuser "demande reçue pendant une étape"
  dire adieu
  exit 130
}

IFS= read -r ligne <&3 || exit 64
ligne=${ligne%$'\r'}; ligne=${ligne#$'\xef\xbb\xbf'}   # Windows PowerShell peut écrire une marque d'ordre des octets
[[ $ligne =~ ^ntlike\ 1\ ([A-Za-z0-9]{8,64})$ ]] || refuser "première ligne incorrecte"
jeton=${BASH_REMATCH[1]}
dire pret

while IFS= read -r ligne <&3; do
  ligne=${ligne%$'\r'}
  mot=${ligne%% *}; suite=${ligne#"$mot"}; suite=${suite# }
  case $mot in
    travail)
      [[ $suite == /?* && $suite != */../* ]] || refuser "dossier de travail incorrect"
      mkdir -p "$suite" && exec 4<"$suite" || refuser "dossier de travail impossible à ouvrir"
      if ! flock -n 4; then
        dire attente
        until flock -w 1 4; do
          read -r -t 0 -u 3 && { IFS= read -r ligne <&3 && [[ $ligne != annuler* ]] && refuser "demande reçue pendant l'attente"; exit 130; }
        done
      fi
      travail=$suite; printf '%s' "$travail" >"$d/travail"
      dire "travail" ;;
    fichier | secret)
      nom=${suite% *} taille=${suite##* }
      nom_correct "$nom" "$taille" || refuser "nom ou taille incorrects"
      recevoir "$prive/${mot}s/$nom" "$taille" || refuser "contenu incomplet : $nom" ;;
    etape)
      nom=${suite% *} taille=${suite##* }
      nom_correct "$nom" "$taille" || refuser "nom ou taille incorrects"
      recevoir "$prive/etape" "$taille" || refuser "contenu incomplet : $nom"
      executer "$nom" "$prive/etape" ;;
    annuler) ;;   # arrivé après la fin de l'étape visée
    fin) dire adieu; exit 0 ;;
    *) refuser "demande inconnue" ;;
  esac
done
dire adieu
