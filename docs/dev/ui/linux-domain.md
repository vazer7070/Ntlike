# Page « Domaine » (Linux)

## Décisions

- « Annuaire » est le premier choix de la page : Aucun, Active Directory, FreeIPA ou LDAP. « Aucun » garde les réglages : le choisir puis revenir ne fait rien perdre.
- Chaque annuaire ne montre que ses champs. Ce qu'ils ont en commun (domaine, mot de passe, comptes autorisés, administrateurs, dossier, sessions hors connexion, serveurs DNS, lignes libres) est le même champ, à la même place.
- Une propriété dont le libellé change d'un annuaire à l'autre a deux champs (`Account` et `Reader`, `Server` et `IpaServer`, `ExtraLines` et `SssdLines`, `JoinArguments` et `IpaArguments`, `KeytabFile` et `HostKeys`, `Methods` et `IpaMethods`) ; ils sont relus quand l'annuaire change.
- LDAP n'a ni jonction, ni moment, ni tentatives : SSSD est réglé dans l'image.
- FreeIPA avec un fichier de clés garde « Moment » : `ipa-client-install` inscrit alors le poste au moment choisi. Avec Active Directory, les clés suffisent et le champ disparaît.
- Un champ sans objet pour la méthode de jonction choisie disparaît, sauf s'il est rempli : rien ne reste sans se voir pour l'annuaire choisi.
- « Nom de l'ordinateur » est celui de la page « Système » (`linux.identity.hostName`), car le compte de l'annuaire porte ce nom.
- « Tester » (`LinuxDirectoryTester`) : pour Active Directory, celui de la page Windows ; pour FreeIPA, l'enregistrement `_ldap._tcp`, le port 443 et le certificat que donne `http://serveur/ipa/config/ca.crt` ; pour LDAP, chaque serveur avec les choix de la page (chiffrement, certificat, compte de lecture, base), puis un compte lu. Le résultat s'efface quand un des champs qu'il a lus change.
- L'essai LDAP a son propre client (`LdapProbe`, RFC 4511 réduite à StartTLS, liaison simple et recherche) : `System.DirectoryServices.Protocols` dépend de la bibliothèque LDAP du système, et ses réglages TLS diffèrent entre Windows et Linux.
- Avec un annuaire lu en clair, l'essai demande aussi StartTLS : SSSD n'envoie jamais un mot de passe de session en clair, et aucune session ne s'ouvrirait sans lui.
- « Créer le fichier de jonction » est le formulaire de la page Windows (`OfflineJoinViewModel`) ; `OfflineJoinTarget` dit quel preset il lit et remplit.
- Les utilisateurs et les groupes sont dans une seule liste, le groupe commençant par `@`, comme dans le preset et dans `sudoers`.
- Les remarques viennent de `PresetValidator` par `LinuxSectionChecker`, sous le champ concerné ; un fichier absent est un avertissement.

## Limites

- L'essai part du poste de construction, avec ses serveurs DNS et, sans certificat donné, ses autorités. Il ne vérifie ni le mot de passe ni les droits du compte de jonction ; seul le compte de lecture LDAP est essayé.
- Le filtre des comptes acceptés n'est pas essayé.
- `djoin` n'existe que sous Windows : ailleurs, le formulaire donne la commande à copier.
