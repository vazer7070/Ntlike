# Page « Domaine » (Linux)

## Décisions

- « Aucune » retire la jonction et garde les réglages : la choisir puis revenir ne fait rien perdre.
- Un champ sans objet pour la méthode choisie disparaît, sauf s'il est rempli : rien ne reste dans le preset sans se voir.
- « Nom de l'ordinateur » est celui de la page « Système » (`linux.identity.hostName`), car le compte de l'annuaire porte ce nom.
- « Tester » cherche un contrôleur dans le DNS et ouvre sa connexion LDAP, comme la page Windows. Le résultat s'efface quand le domaine change.
- « Créer le fichier de jonction » est le formulaire de la page Windows (`OfflineJoinViewModel`) ; `OfflineJoinTarget` dit quel preset il lit et remplit.
- Les utilisateurs et les groupes sont dans une seule liste, le groupe commençant par `@`, comme dans le preset et dans `sudoers`.
- Les remarques viennent de `PresetValidator` par `LinuxSectionChecker`, sous le champ concerné ; un fichier absent est un avertissement.

## Limites

- L'essai part du poste de construction, sans compte : il ne vérifie ni le mot de passe ni les droits du compte de jonction.
- `djoin` n'existe que sous Windows : ailleurs, le formulaire donne la commande à copier.
