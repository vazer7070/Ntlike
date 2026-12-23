# Pages « Réseau et sécurité » et « Logiciels » (Linux)

## Décisions

- Une carte se désigne par un nom, un motif (`en*`) ou une adresse MAC ; un VLAN est une seconde ligne sur la même carte.
- « Inchangé » laisse le réglage de l'image. Une valeur du preset hors de la liste (protocole d'une règle) y est ajoutée, jamais remplacée.
- Les remarques viennent de `PresetValidator` avec l'image ouverte, par `LinuxSectionChecker` ; elles s'affichent sous le champ ou la liste concernés. Un fichier absent est un avertissement.
- « Logiciels » reprend la liste par moments de la page Windows (`StagedListViewModel`) : l'ordre affiché est l'ordre d'exécution.
- Un identifiant Flatpak saisi sans dépôt devient `flathub:identifiant` ; un snap part au premier démarrage, car snapd n'existe que sur un système démarré.
- Le catalogue propose les moyens possibles pour l'image ouverte : dépôt de la distribution, dépôt de l'éditeur, téléchargement, Flatpak, snap. Ajouter une entrée remplit des options visibles et modifiables ; un paquet de dépôt va dans « Paquets », un dépôt dans « Dépôts ».

## Limites

- Une carte citée deux fois n'est signalée que sur « Appliquer » : une ligne est contrôlée seule.
- Le catalogue n'affiche pas ce que l'image contient déjà.
