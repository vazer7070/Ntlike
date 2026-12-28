# Pages « Fichier de réponses » et « Domaine »

## Décisions

- **Un onglet par sujet.** Les trois cases qui décident de l'existence du fichier (création, support, image) restent au-dessus des
  onglets. Un onglet dont un réglage est signalé porte l'icône de la remarque la plus grave.
- **Partitions manuelles = fragment XML.** Le preset n'a pas de propriété pour des partitions libres : `PartitionPlan` les écrit
  dans un fragment de la passe `windowsPE` (`DiskConfiguration` et `InstallTo`), avec `diskLayout` à `none`. Choisir une
  disposition automatique désactive ce fragment sans l'effacer. Un fragment qui contient autre chose que ce que l'éditeur écrit
  n'est modifiable qu'en XML, pour ne rien perdre.
- **Disque.** `TargetDiskViewModel` et `TargetDiskView` (`Shared/`) servent aussi au kit réseau et à FOG : mêmes mots, mêmes contrôles. Le numéro
  n'est demandé que pour « Par numéro », la conduite à tenir que si un script peut la suivre.
- **Aperçu = plan réel.** `AnswerFileService` lance le planificateur avec un résolveur qui ne rend que des étoiles : les commandes
  ajoutées par les autres pages y figurent, aucun secret n'est lu. `AnswerFileMask` masque aussi les mots de passe d'un fichier
  existant ou d'un fragment. « Copier » copie ce texte masqué ; « Enregistrer… » écrit les vrais mots de passe.
- **Mots de passe.** Une saisie est chiffrée si l'ordinateur le permet, sinon demandée à la construction. « En clair » est un choix
  explicite. Un mot de passe enregistré n'est jamais relu.
- **Messages.** `UnattendText` donne une phrase courte par code ; le message complet et le code sont dans l'infobulle. Les
  informations qui décrivent le fonctionnement normal ne sont pas affichées.
- **Nom.** Carte de référence, adresses ignorées et nom de repli ne se montrent qu'avec un modèle. « Tentatives » se montre dès que la jonction
  est faite après l'installation, même si le preset demande le fichier de réponses (`DomainPlanner.EffectiveJoin`).
- **Client FOG.** Domaine, unité et compte se saisissent aussi dans ce mode quand l'intégration FOG est active : la publication, l'extension
  d'inscription et la mise en accord des hôtes les donnent au serveur.
- **djoin.** La commande affichée est celle qui est exécutée. Une fois le compte créé, le fichier et le nom du poste (nom fixe)
  vont dans le preset. Les autres choix du formulaire n'y sont pas enregistrés.
- **Essai du domaine.** Même recherche que Windows : enregistrement SRV `_ldap._tcp.dc._msdcs.<domaine>`, puis connexion au port
  annoncé. `SrvLookup` est un client DNS minimal, .NET ne sachant pas demander un enregistrement SRV.

## Limites

- Les attributs GPT d'une partition de récupération ne sont posés que pour les dispositions automatiques.
- L'essai du domaine n'ouvre pas de session et ne vérifie ni le compte ni l'unité d'organisation.
- WDS n'a pas de mode de jonction propre : un poste installé par WDS rejoint le domaine par l'un des autres modes.
