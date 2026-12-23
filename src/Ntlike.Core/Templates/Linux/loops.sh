# detach_loops DOSSIER : libère les périphériques en boucle posés sur ce dossier, avec les volumes LUKS que NTLike y a ouverts (ntlike-*) ; à
# appeler en tenant son verrou. Le chemin affiché ne suffit pas : quand l'espace de montage a disparu, il devient relatif au montage qui portait
# le dossier. L'inode reste sûr.
detach_loops() {
  local loop number inode file here
  [[ $1 == /?* && -d $1 ]] || return 0
  here=$(stat -c '%Hd:%Ld' "$1")
  while read -r loop number inode file; do
    if [[ $file != "$1"/* ]]; then   # chemin exact mais ailleurs (snaps…) : pas à nous ; chemin devenu faux : chercher l'inode
      [[ $number == "$here" && $(stat -c '%Hd:%Ld %i' "$file") != "$number $inode" && -n $(find "$1" -xdev -inum "$inode" -print -quit) ]] || continue
    fi
    release_device "${loop##*/}"
    losetup -d "$loop"
  done < <(losetup -l -n -O NAME,BACK-MAJ:MIN,BACK-INO,BACK-FILE) 2>/dev/null
  return 0
}

# release_device NOM : ferme ce que NTLike a posé sur ce périphérique, le dernier ouvert d'abord : volume LUKS, boucles sur les volumes de LVM.
release_device() {
  local number loop holder name file
  number=$(cat "/sys/block/$1/dev") || return 0
  for loop in /sys/block/loop*; do
    file=$(cat "$loop/loop/backing_file") || continue
    [[ $file == /dev/* && $(stat -L -c '%Hr:%Lr' "$file") == "$number" ]] || continue
    release_device "${loop##*/}"
    losetup -d "/dev/${loop##*/}"
  done
  for holder in "/sys/block/$1/holders"/dm-*; do
    name=$(cat "$holder/dm/name") || continue
    [[ $name == ntlike-* ]] || continue
    release_device "${holder##*/}"
    cryptsetup close "$name"
  done
}
