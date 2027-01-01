# Joindre les postes à un domaine

Page **Domaine**, section `domain` du preset ([référence](presets.md#jonction-au-domaine)).

![Page Domaine](images/domaine.png)

**Tester** cherche un contrôleur dans le DNS et ouvre sa connexion LDAP, depuis l'ordinateur où tourne NTLike. Aucun mot de passe n'est
essayé.

## Choisir

| Situation | **Jonction** | `domain.mode` |
|---|---|---|
| Plusieurs postes, ISO, clé USB, kit réseau ou WDS | **Après l'installation** | `postSetup` |
| Postes gérés par FOG | **Par le client FOG** | `fogClient` |
| Un poste sans accès au domaine pendant l'installation | **Hors ligne (djoin)** | `offlineBlob` |
| Un poste, ISO ou clé gardée en lieu sûr | **Pendant l'installation (fichier de réponses)** | `unattend` |

| | Après l'installation | Client FOG | Hors ligne | Fichier de réponses |
|---|---|---|---|---|
| Une image pour plusieurs postes | oui | oui | non : un fichier par poste | oui |
| Nom d'après le numéro de série | oui | non : nom de l'hôte dans FOG | non : nom du fichier | non |
| Nouvelles tentatives | oui | oui | sans objet | non |
| Mot de passe sur le poste | jusqu'à la jonction, trente jours au plus | jamais | aucun compte | en clair dans le fichier de réponses |
| Administrateurs du poste | oui | non : par stratégie de groupe | oui | oui |

## Après l'installation

1. **Jonction** : **Après l'installation**.
2. **Domaine** : nom DNS complet, `corp.contoso.local`.
3. **Unité d'organisation** : `OU=Postes,DC=corp,DC=contoso,DC=local`. Vide : l'unité par défaut du domaine.
4. **Compte de jonction** : `svc-jonction` ou `svc-jonction@corp.contoso.local`. La forme `CORP\svc-jonction` est refusée ; **Domaine du
   compte** sert si ce compte vient d'un autre domaine.
5. **Mot de passe** : demandé à la construction, ou lu dans une variable d'environnement.

Le poste attend le réseau, cherche un contrôleur (DNS, puis ports 389 et 445), prend son nom définitif et joint le domaine : 10 tentatives à
30 secondes d'intervalle par défaut. Il redémarre ensuite. Sans réseau ou sans contrôleur, il réessaie à chaque démarrage et à chaque connexion à un
réseau, pendant trente jours.

**Refuser le compte d'un autre ordinateur** : avant de joindre, le poste cherche son nom dans l'annuaire. Le compte est repris s'il porte
l'identifiant SMBIOS de ce poste ; s'il porte celui d'un autre, la jonction attend. Sans identifiant, le journal le dit et Windows décide. Après la
jonction, l'identifiant est noté sur le compte (`netbootGUID`, sinon une description vide), si le compte de jonction peut l'écrire. Sur un compte
préparé dans WDS d'après l'adresse, c'est elle qui est comparée aux cartes du poste, et elle reste.

```jsonc
"domain": {
  "mode": "postSetup",
  "domain": "corp.contoso.local",
  "organizationalUnit": "OU=Postes,DC=corp,DC=contoso,DC=local",
  "username": "svc-jonction",
  "password": { "storage": "environment", "data": "NTLIKE_JOIN_PASSWORD" },
  "localAdministrators": [ "CORP\\Support-Postes" ]
}
```

## Hors ligne

Dans **Créer le fichier de jonction**, indiquer le nom du poste et l'unité, puis **Créer**. Windows crée le compte ordinateur avec le compte qui a
ouvert NTLike. Ailleurs, copier la commande affichée :

```powershell
djoin /provision /domain corp.contoso.local /machine PC-0042 /machineou "OU=Postes,DC=corp,DC=contoso,DC=local" /savefile PC-0042.txt
```

Le fichier contient le mot de passe du compte ordinateur : le garder comme un secret, et le supprimer après la construction. Un fichier vaut
pour un seul poste ; donner au poste le même nom.

## Fichier de réponses

La jonction a lieu pendant l'installation, sans nouvelle tentative : la carte réseau doit fonctionner avec les pilotes de l'image.

Une adresse fixe de la page **Réseau et sécurité** n'est connue avant la jonction que si la carte est désignée par son adresse MAC ou son nom exact,
sans **Postes**.

**Compte ordinateur créé à l'avance, sans identifiants** évite le compte de jonction : le compte ordinateur existe déjà dans l'annuaire, et le
mot de passe éventuel de ce compte est écrit dans le fichier.

## WDS

Choisir **Après l'installation**. Le partage REMINST, qui contient l'image, est lisible par tout utilisateur du domaine : utiliser un compte
limité à la jonction. Un fichier de réponses qui contient des mots de passe n'est joint à l'image que si **Même s'il contient des mots de passe**
est coché ([wds.md](wds.md)).

## Client FOG

1. **Domaine**, **Jonction** : **Par le client FOG**.
2. **FOG**, **Client** : installer l'agent dans Windows.
3. **FOG**, **Postes** : pour chaque hôte, **Joindre au domaine par le client FOG**. L'import CSV et **Domaine des postes des groupes**
   (**Image**, à la publication) le font pour plusieurs hôtes. L'[extension d'inscription](fog.md#extension-dinscription) le fait pour un
   poste inconnu dès son inscription ; **Appliquer aux postes…** corrige ceux qui sont déjà inscrits.

FOG ne remet le mot de passe qu'à un hôte approuvé : premier contact dans les 24 heures après un déploiement, ou bouton **Approuver**.

## Postes Linux

Page **Domaine** d'une image Linux : Active Directory, FreeIPA ou LDAP.

**FreeIPA.** Le compte de jonction doit pouvoir inscrire des ordinateurs. Sans ce compte, préparer l'ordinateur sur le serveur, avec un mot de passe à
usage unique ou un fichier de clés :

```bash
ipa host-add poste1.exemple.lan --password=…
ipa-getkeytab -s ipa.exemple.lan -p host/poste1.exemple.lan -k poste1.keytab
```

Un poste redéployé garde son nom dans FreeIPA : **Accepter un poste déjà inscrit** l'inscrit de nouveau.

**LDAP.** Sans jonction : SSSD lit les comptes. Il n'envoie jamais un mot de passe de session en clair : le serveur doit accepter StartTLS ou `ldaps`,
avec un certificat que le poste reconnaît. Le mot de passe du compte de lecture reste sur le poste, lisible par root et SSSD seulement.

## Droits du compte de jonction

Le compte n'a pas besoin d'être administrateur. Dans **Utilisateurs et ordinateurs Active Directory**, clic droit sur l'unité d'organisation,
**Délégation de contrôle…** :

1. ajouter le compte ou son groupe ;
2. **Créer une tâche personnalisée à déléguer** ;
3. **Seulement des objets suivants dans le dossier** : **Objets Ordinateur**, avec la création et la suppression des objets sélectionnés ;
4. autorisations : **Réinitialiser le mot de passe**, **Lire et écrire Restrictions de compte**, **Écriture validée vers le nom d'hôte DNS**,
   **Écriture validée vers le nom principal de service**.

Sans délégation, un utilisateur du domaine peut créer 10 comptes ordinateurs par défaut, dans l'unité par défaut seulement.

**Poste réinstallé sous le même nom.** Depuis octobre 2022 (KB5020276), Windows refuse de reprendre un compte ordinateur créé par quelqu'un
d'autre : erreur 2732. Garder toujours le même compte de jonction, supprimer l'ancien compte ordinateur, ou autoriser ce compte dans la stratégie
« Domain controller: Allow computer account re-use during domain join ».

## Nom du poste

| Choix | Valeur | Résultat |
|---|---|---|
| **Aléatoire** | | Nom donné par Windows |
| **Nom fixe** | `PC-0042` | Le même pour chaque installation |
| **Modèle** | `PC-{SERIAL:8}`, `LAB-{MAC:6}`, `WS-{RANDOM:5}` | Calculé sur le poste, 15 caractères au plus |
| **Demandé à l'installation** | Nom proposé, facultatif : `PC-` ou `PC-{SERIAL:8}` | Saisi à l'écran |

Un modèle n'est appliqué que sans domaine ou avec **Après l'installation**. Règles complètes : [presets.md](presets.md#nom-de-lordinateur).

Pour qu'une réinstallation redonne toujours le même nom :

1. **Modèle** : `UC{MAC:12}`.
2. **Carte de référence** : **Filaire intégrée seulement**, ou **Adresse principale de l'hôte FOG** pour un portable qui n'a de réseau que par un dock.
3. **Adresses ignorées** : docks et adaptateurs USB partagés.
4. **Nom de repli** : **Aucun**. Sans l'adresse voulue, le poste n'est ni renommé ni joint ; il réessaie à chaque démarrage pendant trente jours.
   Une jonction par le fichier de réponses est alors faite après l'installation.

Un hôte que FOG nomme autrement fait aussi attendre la jonction, sauf si FOG ne lui a donné que son adresse. Le poste garde la fiche du
déploiement : corrigez le nom dans FOG et redéployez, ou supprimez `C:\Windows\Setup\ntlike-fog-host.txt` pour garder le nom du modèle ; il
joint au démarrage suivant. Avec `{RANDOM}`, le poste prend le nom de l'hôte FOG.

La carte retenue et la raison sont dans `PostSetup.log` ; les essais suivants dans `DomainJoin.log` ou `ComputerName.log`, au même endroit.

## Administrateurs du poste

**Administrateurs du poste** accepte des groupes ou des comptes du domaine : `CORP\Support-Postes`, `support@corp.contoso.local`. Ceux que le
domaine ne connaît pas encore juste après la jonction sont ajoutés après le redémarrage, par une tâche qui essaie pendant 7 jours.

## Premier démarrage sans réseau

La page « Connexion à un réseau » de l'installation est masquée dès qu'un compte est fourni : compte local, compte Administrateur avec mot de
passe, ou domaine joint hors ligne ou par le fichier de réponses. Avec **Après l'installation**, ajouter un compte local. La case est dans
**Fichier de réponses**, **Système** (`unattend.hideWirelessSetup`).

## Où restent les secrets

| Mode | Secret | Jusqu'à |
|---|---|---|
| Après l'installation | Script réservé à SYSTEM et aux administrateurs, dans l'image | Sur le poste : jonction, refus du domaine, ou trente jours |
| Fichier de réponses | En clair dans l'image, l'ISO ou la clé | Sur le poste : fin de la post-installation. Sur le support : tant qu'il existe |
| Hors ligne | Mot de passe du compte ordinateur, dans l'image ou le fichier de réponses | Idem |
| Client FOG | Sur le serveur FOG | |

L'ISO et l'image gardent ces secrets : les protéger, et changer le mot de passe du compte s'ils sortent de l'entreprise.

## En cas d'échec

Sur le poste :

| Fichier | Contenu |
|---|---|
| `C:\Windows\Logs\NTLike\PostSetup.log` | Chaque tentative, avec la cause en français |
| `C:\Windows\Logs\NTLike\DomainJoin.log` | Jonction en attente : raison et essais suivants |
| `C:\Windows\Logs\NTLike\LocalAdministrators.log` | Administrateurs ajoutés après le redémarrage |
| `C:\Windows\debug\netsetup.log` | Détail de Windows, pour tous les modes |
| `C:\Windows\Panther\setuperr.log`, `C:\Windows\Panther\UnattendGC\setupact.log` | Fichier de réponses |

| Code | Cause | Remède |
|---|---|---|
| 1355 | Domaine introuvable | DNS du poste : il doit être celui du domaine. Vérifier le DHCP. Le poste réessaie tout seul. |
| 1326 | Compte ou mot de passe refusé | Corriger ; NTLike n'insiste pas, pour ne pas verrouiller le compte. |
| 1330, 1907 | Mot de passe expiré ou à changer | Mot de passe sans expiration pour ce compte. |
| 1331, 1909 | Compte désactivé ou verrouillé | Le rétablir dans l'annuaire. |
| 5 | Accès refusé | Droits sur l'unité d'organisation, ci-dessus. |
| 8557 | 10 comptes déjà créés, ou droit absent | Déléguer la création de comptes ordinateurs. |
| 2732 | Compte ordinateur créé par un autre compte | Voir « Poste réinstallé sous le même nom ». |

Codes 1326, 1330, 1331, 1907, 1909, 2732 et 8557 : une seule tentative.
