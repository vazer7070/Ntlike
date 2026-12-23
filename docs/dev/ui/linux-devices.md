# Onglets « Imprimantes » (Bureau) et « Partages » (Réseau et sécurité)

## Décisions

- Un élément est contrôlé à sa place dans la liste, avec le domaine, le pare-feu et le bureau du preset : un nom en double ou un ticket Kerberos sans jonction se voient à côté du champ. Modifier une ligne fait contrôler les autres.
- Un champ sans objet disparaît, sauf s'il est rempli.
- Un modèle de la liste « Modèles » attend l'adresse : le champ reste en erreur tant qu'elle manque.
- « Pilote » propose les modèles des fichiers `.drv` et `.ppd` de l'image (`LinuxPrinterInventory`), sous le nom que `lpinfo -m` leur donne. Tout autre nom, un identifiant ou `raw` se saisit.
- Une imprimante automatique est interrogée au démarrage par `ntlike-printers.service`, et non par une étape du premier démarrage : celles-ci retiennent l'écran de connexion. L'unité se retire une fois toutes les imprimantes ajoutées.
- L'installeur récrit `/etc/fstab` : les partages y sont remis à la fin de l'installation ou au premier démarrage.

## Limites

- Les modèles des archives de `/usr/lib/cups/driver` (`postscript-hp`, `openprinting-ppds`) ne sont pas proposés : seul leur programme les connaît. Ils se saisissent par leur nom.
- Un partage monté au démarrage dont le serveur est absent n'est pas essayé de nouveau ; « Monté à la première ouverture » l'essaie à chaque accès.
