#!/bin/bash
# Faux wsl.exe : ses options, et des distributions tenues par des espaces privés et un chroot. Ne prouve rien sur WSL lui-même.
# Dossier d'état : celui du script, avec « distributions/NOM » (dossier Windows de la distribution), « calls » et « broken ».
# « var/tmp » est commun à tous les appels : deux vues superposées ne partagent pas leurs verrous.
# Une archive tar devient la couche basse, sans être dépliée ici ; tout autre fichier donne une vue de cette machine, dont les changements restent dans l'état : c'est un
# script, lancé avec le dossier de ces changements.
set -uo pipefail
state=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$state/distributions"
printf '%s\n' "$*" >>"$state/calls"

# Messages en UTF-16 sans marque, sauf avec WSL_UTF8=1.
say() { if [[ ${WSL_UTF8:-} == 1 ]]; then printf '%s\r\n' "$@"; else printf '%s\r\n' "$@" | iconv -f UTF-8 -t UTF-16LE; fi; }
fail() { say "$1" "Code d'erreur : $2"; exit 255; }
known() { [[ -e $state/distributions/$1 ]] || fail "Aucune distribution ne porte ce nom." Wsl/Service/WSL_E_DISTRO_NOT_FOUND; }
# Arrête les programmes que ce script a lancés dans la distribution.
end() {
  local pid
  [[ -e $state/disks/$1/pids ]] || return 0
  while read -r pid; do
    if [[ $(tr '\0' ' ' <"/proc/$pid/cmdline" 2>/dev/null) == *ntlike* ]]; then kill -KILL "$pid" 2>/dev/null; fi
  done <"$state/disks/$1/pids"
  rm -f "$state/disks/$1/pids"
}

[[ ! -e $state/broken ]] || fail "WSL2 ne peut pas démarrer, car la virtualisation n'est pas activée." "$(<"$state/broken")"
case ${1:-} in
  --install) : >"$state/installed"; say "Le système demandé a été installé."; exit 0 ;;
  --import)
    [[ ! -e $state/distributions/$2 ]] || fail "Une distribution de ce nom existe déjà." Wsl/Service/RegisterDistro/ERROR_ALREADY_EXISTS
    [[ -r $4 && "$5 $6" == "--version 2" ]] || fail "Fichier introuvable." Wsl/Service/RegisterDistro/ERROR_FILE_NOT_FOUND
    mkdir -p "$3" "$state/disks/$2/root" "$state/disks/$2/upper" "$state/disks/$2/work" "$state/disks/$2/run" "$state/disks/$2/var" "$state/disks/$2/lower"
    if tar -tf "$4" >/dev/null 2>&1; then
      if [[ $(head -c 2 "$4" | od -An -tx1) == " 1f 8b" ]]; then gzip -dc "$4"; else cat "$4"; fi | sqfstar -comp zstd -quiet -no-progress "$state/disks/$2/root.squashfs" >/dev/null || exit 1
    else
      bash "$4" "$state/disks/$2/upper" || exit 1
    fi
    : >"$3/ext4.vhdx"
    printf '%s' "$3" >"$state/distributions/$2" ;;
  --terminate) known "$2"; end "$2" ;;
  --unregister) known "$2"; end "$2"; rm -f "$(<"$state/distributions/$2")/ext4.vhdx"; rm -rf "$state/disks/$2" "$state/distributions/$2" ;;
  --export) known "$2"; printf 'distribution\n' >"$3" ;;
  --distribution)
    known "$2"
    [[ "$3 $4 $5" == "--user root --exec" ]] || fail "Argument incorrect : $3" Wsl/E_INVALIDARG
    disk=$state/disks/$2 name=$2
    shift 5
    printf '%s\n' $$ >>"$disk/pids"
    # shellcheck disable=SC2016
    exec unshare --mount --propagation private -- /bin/bash -c '
      disk=$0 name=$1; shift
      lower=/
      if [[ -e $disk/root.squashfs ]]; then lower=$disk/lower; mount -t squashfs -o loop,ro "$disk/root.squashfs" "$lower" || exit 71; fi
      mount -t overlay fake -o "lowerdir=$lower,upperdir=$disk/upper,workdir=$disk/work" "$disk/root" || exit 71
      cd "$disk/root" || exit 71
      mount -t proc proc proc; mount --rbind /dev dev; mount --bind "$disk/run" run; mount -t tmpfs tmp tmp
      mount --bind "$disk/var" var/tmp
      if [[ -e $disk/root.squashfs ]]; then rm -f etc/resolv.conf; cat /etc/resolv.conf >etc/resolv.conf; fi
      exec chroot . /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin WSL_DISTRO_NAME="$name" "$@"' "$disk" "$name" "$@" ;;
  *) fail "Argument incorrect : ${1:-}" Wsl/E_INVALIDARG ;;
esac
say "L'opération a réussi."
