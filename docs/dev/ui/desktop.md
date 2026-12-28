# Interface — Bureau, réseau et sécurité, support

Sections écrites : `settings.appearance`, `additions` (raccourcis, polices, cartes, proxy, lecteurs réseau, certificats, Wi-Fi, pare-feu, hosts, variables, imprimantes,
stratégies), `media`. Les tâches planifiées d'`additions` sont dans la page « Tâches planifiées ».

## Décisions

- Une seule présentation pour toutes les listes : `AdditionListViewModel` (barre, liste, élément choisi à côté) et une ligne
  `AdditionRowViewModel` par type d'ajout, avec sa vue. « Ajouter » crée toujours un élément vide : un chemin se saisit sans dialogue.
- `AdditionInspector` place l'élément seul dans un preset et lui applique le validateur et les planificateurs du moteur. Les remarques et le
  contenu lu (sujet, expiration, noms de police, valeurs d'une stratégie) sont donc ceux de la construction.
- L'examen suit la saisie de 300 ms, hors du fil de l'interface, et s'arrête quand la page est quittée. Un élément désactivé n'a pas de remarque.
- Une erreur sur un champ vide s'affiche « À indiquer. » ; le message du moteur est en infobulle.
- Un mot de passe saisi est chiffré aussitôt. Sans chiffrement disponible, le choix est « Demandé », « Variable » ou « En clair ».
- « Cet ordinateur » (`ILocalNetwork`) reprend les cartes, le proxy et les lecteurs du poste qui exécute NTLike, sans rien y modifier. Une
  carte à adresse fixe est désignée par son adresse MAC ; un mot de passe de lecteur n'est pas lisible.
- « Importer… » des cartes (`NetworkTable`) lit un tableau d'une ligne par poste. Avec une adresse MAC, le nom du poste n'est pas repris : pendant
  l'installation, un poste ne connaît pas toujours le sien.
- Le magasin d'un certificat ajouté est déduit de son contenu : racine, intermédiaire, éditeur, personnel pour un `.pfx`.
- Une icône prise sur l'ordinateur est copiée par `settings.files` dans `ProgramData\NTLike\Icones` ; les copies inutilisées sont retirées en
  quittant la page.
- Les valeurs d'une stratégie dont le nom évoque un secret sont masquées.
- Sur le support, rétablir une partie d'un dossier retiré ajoute un motif `!`, comme sur la page « Fichiers » (`PathRemovals`).
- Cocher `ei.cfg` reprend le contenu du fichier du support ouvert.

## Limites

- Les remarques qui comparent deux éléments (doublons) n'apparaissent que dans « Appliquer », sauf pour les cartes et les lecteurs réseau, examinés
  avec toute leur liste.
- Un mot de passe demandé à la construction ou lu dans une variable n'est pas essayé.
- Le contenu du support n'est montré que pour un support extrait ou un dossier, pas pour une image `.wim` seule.
