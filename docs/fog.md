# FOG et démarrage réseau

Pages **FOG** et **PXE**, sections `deployment.fog` et `deployment.pxe` du preset ([référence](presets.md#fog)), commandes
[`ntlike fog`](cli.md#fog) et [`ntlike pxe`](cli.md#pxe). NTLike vise FOG 1.8.

![Page FOG](images/fog.png)

## Connexion

1. Dans FOG, **Administration** > **API** > **API Tokens** : créer un jeton et le copier, FOG ne le montre qu'une fois.
2. Dans NTLike, page **FOG** : saisir l'adresse, `https://fog.contoso.local/fog`.
3. **Connexion**, **Identifiants** : coller le jeton, puis **Connecter**.

| Identifiant | Quand |
|---|---|
| Jeton de l'API (`fog_…`) | Cas général. |
| Client OAuth 2 | Compte de service déclaré dans FOG. |
| Jetons d'API et d'utilisateur | FOG sans jetons `fog_…`. |
| Compte de l'interface web, en plus | Envoi du WinPE, groupes d'un profil d'inscription, snapins des groupes, place des disques. |

**Certificat.** FOG a sa propre autorité, que Windows ne connaît pas. **Accepter le certificat** lit l'autorité publiée par le serveur et garde
son empreinte. La comparer avec la ligne **Root** de **FOG Configuration** > **Certificates**. `ntlike fog test` affiche l'empreinte,
`--ca-fingerprint` l'accepte.

```powershell
$env:FOG_TOKEN = Read-Host 'Jeton'
ntlike fog test --server https://fog.contoso.local/fog --token-env FOG_TOKEN
ntlike fog status --server https://fog.contoso.local/fog --token-env FOG_TOKEN
```

## Publier

**Image** : cocher **Publier pour FOG pendant la construction**, puis dans **Publication** ce qui doit être écrit sur le serveur. **Publier
maintenant…** le fait sans reconstruire ; un aperçu montre d'abord les différences.

| Élément | Effet dans FOG |
|---|---|
| **Créer ou mettre à jour l'image** | Définition de l'image : nom (40 caractères au plus), système, type, dossier. Son contenu vient d'une capture. |
| **Envoyer les snapins** | Un snapin par logiciel, avec ses fichiers. Seuls ceux qui ont changé sont renvoyés. |
| **Envoyer WinPE** | WinPE du [kit réseau](wds.md#kit-réseau) et son entrée dans le menu PXE. |
| **Valeurs Active Directory du serveur** | Domaine, unité d'organisation et compte de jonction par défaut. |
| **Groupes associés** | Créés s'ils manquent ; leurs postes reçoivent l'image, les snapins et, sur demande, le domaine. |
| **Disque**, **Arguments du noyau** | Écrits sur la fiche de chaque poste de ces groupes : FOG n'applique pas ceux du groupe. |

NTLike ne supprime rien sur le serveur. Après un échec, relancer : ce qui est déjà fait n'est pas refait.

```powershell
ntlike fog publish poste.ntlike.json --what-if
ntlike fog publish poste.ntlike.json --yes
```

## Remplir l'image : capture

### Sans sysprep

**Capture**, **Faire l'image FOG à la fin de la construction**. NTLike applique l'image sur un disque virtuel, crée une machine Hyper-V, l'inscrit
dans FOG et lance la capture. Windows n'a jamais démarré : sysprep est inutile, chaque poste fait sa première installation. La machine et son
hôte sont supprimés ensuite.

Il faut Hyper-V sur l'ordinateur de construction et un commutateur externe relié au réseau de FOG. Valeurs par défaut : 4096 Mo, disque de
40 Go, 120 minutes au plus. `ntlike fog capture` relance la capture seule.

En cas d’interruption, NTLike vérifie le nom, l’adresse MAC et la description de l’hôte de capture avant de le reprendre.
Une MAC ambiguë, une autre tâche ou un nom déjà pris (capture d'un autre ordinateur, par exemple) bloque la capture, avant la construction.
Vérifier la fiche dans FOG et le nom de la VM dans Hyper-V. Si l’identité de l’hôte a changé pendant la capture,
NTLike le conserve et signale le contrôle à effectuer. Une image protégée dans FOG n'est pas remplacée.

### Sans machine

**Capture**, **Méthode**, **Directe**. NTLike écrit lui-même les fichiers de l'image, les envoie dans `/images` par SSH et crée sa définition.
C'est la méthode des images Linux. Pour Windows, il faut un système Linux (**Espace de travail**, **Linux**), mais ni Hyper-V ni commutateur.

Si le remplacement échoue après le transfert, NTLike tente de remettre l’ancienne image en place.
Après une coupure, relancer la même publication. Si le dossier cible est absent, NTLike restaure d’abord la sauvegarde
`dev/ntlike-….previous`. Si les deux dossiers existent, comparer leur contenu avant de relancer.
Une ancienne image déjà remplacée mais pas encore effacée s'appelle `dev/ntlike-….old.…` : la publication suivante l'efface.
Les noms composés et les sous-dossiers ont désormais chacun leur propre dossier temporaire.
Un transfert interrompu avec une version antérieure peut donc devoir repartir de zéro. Vérifier les anciens dossiers avant de les retirer.

Un disque Linux a sa racine en dernier : FOG l'agrandit à la taille du disque du poste. Il démarre en BIOS et en UEFI.

### Avec une machine de référence

Pour une image personnalisée à la main ou des logiciels qui doivent déjà être installés :

1. Partir du modèle **Référence FOG (capture sysprep)** et construire l'ISO.
2. Installer la machine de référence avec cette ISO, l'inscrire dans FOG, la personnaliser.
3. Copier `C:\NTLike\Output\FOG\CaptureKit` sur une clé ou un partage, pas sur le disque capturé.
4. Dans une console PowerShell d'administrateur, sur cette machine :

   ```powershell
   powershell.exe -ExecutionPolicy Bypass -File .\prepare-capture.ps1 -CreateCaptureTask
   ```

   Un nettoyage `/ResetBase` demandé au premier démarrage est d'abord terminé ici ; s'il échoue, chaque poste le fait.

5. La machine s'arrête. La démarrer par le réseau : FOG capture.

Avec `-CreateCaptureTask`, l'hôte est retrouvé par les adresses MAC de l'ordinateur. Si elles désignent plusieurs hôtes (station d'accueil
inscrite ailleurs), le kit retient, comme FOG, celui dont la MAC principale est sur l'ordinateur ; sans un seul hôte de ce genre, il s'arrête.
Si la MAC principale de l'hôte trouvé n'est pas sur l'ordinateur, le kit demande une confirmation ; `-Force` s'en passe.
Le kit refuse une tâche déjà active, une image protégée ou plusieurs images du même nom.
Si FOG ne confirme pas l’association de l’image ou la création de la tâche, le kit s’arrête avant Sysprep.
Vérifier la fiche et les tâches dans FOG avant de relancer, car une écriture peut déjà avoir eu lieu.

Ne pas lancer ce script depuis un snapin, une tâche SYSTEM ou `SetupComplete.cmd` : sysprep n'y est pas pris en charge. BitLocker et le
chiffrement automatique doivent être désactivés (réglage « chiffrement automatique du disque », dans **Réglages**).

La post-installation s'exécute sur la machine de référence, pas sur les postes. Pour ceux-ci, confier le nom et le domaine au
[client FOG](domaine.md#client-fog).

## Postes

**Postes** liste les hôtes de FOG. Cocher plusieurs lignes, puis **Modifier…** ou **Lancer une tâche…** les traite ensemble ; seuls les champs
remplis sont écrits.

Pour nommer les postes d’après l’inventaire, renseigner **Préfixe du nom par MAC** avec `UC` puis cliquer sur **Vérifier**.
Une ligne avec `A4:BB:CC:01:02:03` donne `UCA4BBCC010203`. Le préfixe compte 1 à 3 lettres, chiffres ou tirets, dont une lettre (`UC-`, `P1`).
Si une ligne donne plusieurs adresses, la première nomme le poste et devient la principale, les autres sont ajoutées : mettre en tête une MAC stable,
par exemple celle de la carte intégrée. Écarter les docks partagés : une adresse répétée invalide toutes les lignes qui la contiennent dans ce mode.
Un poste déjà inscrit sous un autre nom est renommé avec **Mettre à jour les postes inscrits**, si la première adresse est sa MAC principale et
si le nouveau nom est libre. La ligne est refusée si le fichier indique un nom différent ou si le nom est déjà pris.
Ce réglage concerne l’import CSV. L’inscription PXE d’une machine inconnue conserve ses propres règles.

**Importer…** lit un CSV : séparateur, encodage et colonnes sont reconnus, et **Vérifier** montre chaque ligne avant l'écriture.

```text
Nom;MAC;Image;Groupes
PC-0001;AA-BB-CC-00-00-01;W11;Salle 12
PC-0002;AA-BB-CC-00-00-02;W11;Salle 12
```

```powershell
ntlike fog hosts import postes.csv --preset poste.ntlike.json --what-if
ntlike fog hosts import postes.csv --preset poste.ntlike.json --group "Salle 12" --update --yes
```

Le CSV exporté par FOG est accepté tel quel. FOG n'y met ni le mot de passe de jonction ni la clé de produit.

La colonne **Disque** montre celui que FOG a inventorié, un par poste. Dans un CSV, la colonne « disque » accepte : seul, plus petit, plus grand, un
chemin `/dev/…` ou un numéro de série.

**Inscription** permet de nommer un poste inconnu d'après son numéro de série (`PC-{SYSSERIAL}`), un compteur (`S12-***`) ou son adresse MAC.
L'exemple `PC-***` donne `PC-000` si le premier numéro vaut zéro. Ce numéro sert uniquement à créer un profil.
L’aperçu de publication indique la valeur du compteur existant quand FOG la fournit.
FOG conserve ce compteur et saute les noms déjà utilisés. Le premier nom libre peut donc différer de l'exemple.
Utiliser un seul bloc d'étoiles. `PC-**-**` bloque la publication avant toute écriture (`NTL-FOG-223`), comme le modèle Windows `UC{MAC:12}`
sans l'[extension d'inscription](#extension-dinscription). Le masque FOG `MAC` donne l'adresse seule, sans préfixe.
Si le réglage de nommage `FOG_QUICKREG_SYS_NAME` est inaccessible, NTLike refuse de configurer l’inscription rapide.

Avec le déploiement immédiat, choisir cette inscription par défaut peut **effacer sans confirmation** tout poste inconnu qui démarre par le réseau.
L'avertissement `NTL-FOG-219` couvre la case **Démarrée par défaut par les postes inconnus** et le choix de la même entrée dans **Menu PXE**.
Un nom sans compteur règle l'inscription rapide de tout le serveur : l'entrée `fog.reg` de FOG fait alors la même chose. L'avertissement couvre
aussi ce choix.

Une publication sans construction dit les avertissements du preset à côté de l'inscription et des réglages du menu, dans l'aperçu et dans le résultat.
Le contrôle avant construction, l'aperçu et le résultat jugent en plus l'entrée par défaut réellement en vigueur, même si elle vient
de FOG ou d'un autre preset : selon les réglages du serveur ou le profil qu'elle nomme, ils préviennent qu'un poste inconnu sera effacé, aussi quand
le preset ne fait que montrer le menu ou lui donner une durée. Il n'y a pas d'avertissement avec un menu masqué, qui démarre le disque
(`NTL-FOG-222` si l'inscription devait partir par défaut), ni avec une durée de `0`, qui attend une touche.

Si l'image demandée manque ou si FOG refuse sa publication, NTLike bloque l'inscription avec déploiement immédiat et ignore les réglages
du menu PXE. Sans déploiement immédiat, l'inscription reste possible avec un avertissement sur l'ancienne affectation.
FOG applique les écritures une à une. En cas d'échec, vérifier l'image et le menu actifs sur le serveur avant tout démarrage réseau.
Quand le modèle de nom gagne ou perd son compteur, l'inscription précédente du même identifiant ne sert plus : son entrée est masquée et
n'est plus choisie par défaut, son profil est désactivé (ou le déploiement de l'inscription rapide arrêté). L'aperçu montre chacun de ces changements.
Une inscription refusée laisse la précédente active, et le résultat dit quelle autre image elle déploie encore ; celle d'un autre identifiant n'est pas
touchée. Le contenu du disque capturé n'est pas vérifié.

Lorsqu’un groupe est demandé, NTLike vérifie sa publication avant de changer l’inscription. Une erreur sur le groupe bloque aussi
les réglages du menu PXE. L’inscription rapide utilise le premier groupe et exige le réglage `FOG_QUICKREG_GROUP_ASSOC`.
Un profil numéroté tient compte de tous les groupes demandés. Leur association au profil nécessite le compte web FOG.
Si elle échoue, un nouveau profil reste désactivé jusqu'à la prochaine publication réussie.

### Extension d'inscription

Sans elle, FOG donne à un poste inconnu l'image et le premier groupe, jamais le domaine ni un nom avec préfixe. Avec **Déployer dès l'inscription**,
il est déployé sans la règle du disque (`NTL-FOG-073`) : FOG choisit le disque lui-même.

1. **Pilotes**, **Accès SSH** : compte `root`, ou compte qui a `sudo` sans mot de passe.
2. **Inscription** : cocher **Finir l'inscription par l'extension NTLike du serveur**, et choisir un modèle comme `UC{MAC:12}`.
3. **Image**, **Publier** : l'aperçu montre l'extension, sa règle et les postes qu'elle concerne.

L'extension s'installe dans `/opt/fog/plugins/ntlike`. À chaque inscription d'un poste d'une image ou d'un groupe du preset, elle donne le nom, le domaine
et l'unité d'organisation, l'application forcée, le disque et les arguments du noyau de **Publication**, puis écrit une ligne dans le journal PHP du serveur. Le compte de jonction et son mot de
passe viennent des réglages chiffrés de FOG : aucun fichier de l'extension n'a de secret.

Sans accès SSH : **Enregistrer l'installateur…**, copier ses fichiers sur le serveur, y lancer `sudo sh install.sh`, et activer les extensions dans FOG
(`FOG_PLUGINSYS_ENABLED`). La publication active ensuite l'extension, sans pouvoir comparer sa règle.

Quand le nom, le domaine ou le disque des postes dépendent d'elle et qu'elle ne peut pas être en place (ni installée, ni accès SSH en root), la
publication s'arrête avant d'écrire.

Un poste suit le preset qui publie l'image que FOG lui a donnée ; un groupe ne sert que si aucun preset ne la cite. Une image publiée n'a qu'une
règle : la publication retire celle d'un ancien identifiant, et l'aperçu la montre « retirée ».

Un nom déjà pris n'est jamais volé : le poste garde son adresse comme nom, n'est pas joint, et la liste **Postes** le montre **À renommer**.

```powershell
ntlike fog plugin poste.ntlike.json                  # état et règles sur le serveur
ntlike fog plugin poste.ntlike.json --remove --yes
ntlike fog artifacts poste.ntlike.json -o fog --only registration   # installateur, dans fog\Registration
```

### Appliquer aux postes déjà inscrits

**Appliquer aux postes…** compare chaque hôte des groupes du preset à ce qu'il demande : image, domaine, unité, application forcée et, si la case est
cochée, nom d'après l'adresse principale. Seuls les écarts cochés sont écrits, puis relus. Deux hôtes n'ont jamais le même nom.
Un hôte pas encore joint ne reçoit le domaine que sous le nom voulu : pas sous son adresse ni, sans nom de repli, sous un autre nom que celui du modèle.

```powershell
ntlike fog hosts sync poste.ntlike.json --rename --what-if
ntlike fog hosts sync poste.ntlike.json --rename --yes --json
```

Dans le Planificateur de tâches : code 0 si tout est conforme ou corrigé, 7 si un hôte n'a pas pu l'être ou si un groupe manque sur
le serveur, 8 si le serveur ou tous les groupes manquent.

### Docks et adaptateurs USB

Un dock partagé présente la même adresse pour plusieurs portables. FOG prend alors le deuxième portable pour le premier.

1. **Inscription**, **Adresses ignorées** : adresse du dock, ou début commun à ses adresses (`00:50:B6`). Aucun poste n'en tire son nom.
2. **Reconnaître les postes** : **Par le firmware, même neuf sur un dock connu**. C'est le réglage `FOG_HOST_IDENTIFY_SMBIOS`, commun à tout le serveur.
3. Postes déjà inscrits : **Postes**, **Modifier…**, **Docks ignorés**. L'adresse reste sur l'hôte ; FOG ne s'en sert plus pour l'imagerie ni pour l'agent.
   Un dock qui est la seule adresse de l'hôte n'est pas écarté : FOG ne le reconnaîtrait plus.

`ntlike fog test` dit ce que ferait un dock partagé avec les réglages actuels.

## Tâches

**Lancer une tâche…** : déploiement, capture, multicast, snapins, inventaire, réveil, effacement du disque, mot de passe Windows… maintenant, à
une date ou répétée. **Tâches** les suit et les annule.

```powershell
ntlike fog task deploy --group "Salle 12" --preset poste.ntlike.json --yes
ntlike fog task start multicast --group "Salle 12" --preset poste.ntlike.json --yes
ntlike fog task list --preset poste.ntlike.json
```

- Tous les postes d'un groupe doivent avoir une image, sinon FOG refuse la tâche.
- FOG n'accepte une image de tâche que pour un groupe. Celle qui est choisie pour un poste devient donc la sienne dans FOG, avant la tâche ; la
  confirmation l'annonce, et elle le reste si la tâche échoue. Une tâche déjà active sur le poste empêche ce changement.
- Une capture remplace l'image nommée dans la confirmation.
- Un multicast envoie à tous la même image, celle de l'hôte au plus petit numéro.
- Les dates sont à l'heure du serveur FOG.

## Pilotes par modèle

1. **Pilotes** : cocher **Installer les pilotes du modèle au déploiement**.
2. **Ajouter** : modèle et dossier de `.inf`, ou **Pack…** pour un pack Dell, HP ou Lenovo. **Modèles des postes de FOG** reprend ceux que FOG a
   inventoriés ; **Modèle de cet ordinateur** donne le nom exact.
3. **Accès SSH** : serveur, compte, mot de passe ou clé. **Lire et accepter** garde l'empreinte du serveur.
4. **Envoyer maintenant**, ou à la construction.

Au déploiement, FOG compare le modèle du poste et copie ses pilotes dans `C:\Windows\Setup\NTLikeDrivers`. Ils sont installés au premier
démarrage, aussi avec une clé OEM : pendant specialize, puis par la première des tâches ou commandes de NTLike qui démarre. Le dossier est
ensuite supprimé, et `C:\Windows\Logs\NTLike\Drivers.log` garde le résultat. Sans SSH, les fichiers et `install.sh` sont dans `C:\NTLike\Output\FOG\Drivers`, à copier et lancer sur le serveur. `install.sh
--remove` retire tout.

## Snapins

**Fichiers**, **Snapins** : chaque logiciel de la page **Logiciels** devient un snapin, avec ses conditions, sa détection, ses arguments et ses
fichiers. Le choix **Snapin FOG** de chaque logiciel décide :

| Choix | Dans l'image | Snapin |
|---|---|---|
| Image et snapin | oui | oui |
| **Snapin seulement** | non | oui |
| **Image seulement** | oui | non |

Un snapin s'exécute sous le compte SYSTEM, sans session ouverte, une fois par ordinateur. Ses arguments secrets sont lisibles par les
administrateurs du serveur FOG.

## Rapports

**Post-installation**, **Options**, **Rapport de chaque ordinateur** : à la fin du premier démarrage, même après un échec, l'ordinateur note
l'image reçue, son nom, son domaine, le client FOG, les pilotes manquants, chaque logiciel, les durées et les erreurs, avec un verdict : conforme,
à vérifier ou échec. Le rapport ne contient aucun secret. L'ordinateur le refait pendant un mois tant qu'une étape attend (jonction, nom, logiciel, première session,
redémarrage), et pendant une semaine tant qu'une raison peut disparaître seule (pilote, client FOG arrêté, canal du domaine). Un logiciel installé
pour chaque utilisateur est dit à partir de la première session ; ensuite, à la demande.

| Destination | Ce qu'il faut |
|---|---|
| **Envoyer à FOG** | Le client FOG dans l'image et l'image publiée : NTLike ajoute le snapin « NTLike - Rapport - *preset* », à donner aux hôtes ou aux groupes comme les autres. FOG garde la fin de sa sortie, où tient un rapport court. Le snapin passe une fois : le rapport refait ensuite sur l'ordinateur arrive par **Demander un rapport**. |
| **Dossier partagé** | Un partage où les ordinateurs du domaine écrivent. Un fichier complet par ordinateur ; s'il est injoignable, nouvel essai tous les quarts d'heure pendant un mois. |
| Aucune | `C:\Windows\Logs\NTLike\Report.json` seulement. |

Droits du dossier partagé, en plus de ceux de vos administrateurs : **Ordinateurs du domaine**, créer des fichiers et lister, sur ce dossier seulement ;
**CREATEUR PROPRIETAIRE**, modifier, sur les fichiers seulement. Un ordinateur ne peut alors pas changer le rapport d'un autre.

L'onglet **Rapports** lit FOG ou le dossier : une ligne par ordinateur, comparée au preset et à l'hôte de FOG. Double clic : tout le détail, et le
rapport de la construction de son image si elle a été faite sur ce poste. Un ordinateur que FOG a déployé et qui n'a rien rendu depuis est « Sans
rapport ». **Demander un rapport** relance le snapin ; **En attente seulement** montre les ordinateurs dont le dernier rapport attendait encore une étape. En ligne
de commande : `ntlike fog report` ; code de sortie 10 si un ordinateur n'est pas conforme.

Sur l'ordinateur, en administrateur, pour le refaire :

```powershell
powershell -ExecutionPolicy Bypass -File C:\Windows\Setup\NTLike\Report\Report.ps1
```

Une image Linux rend le même rapport par FOG, sans dossier partagé ; les microprogrammes absents et les services en échec y sont notés.

## Client FOG

**Client** installe l'agent dans l'image. Fournir le fichier téléchargé depuis le serveur FOG, ou son adresse : `.msi` pour Windows,
programme de l'agent pour Linux. Le client sert au nom, au domaine, aux snapins et aux redémarrages.

Sans client, un poste Linux prend quand même son nom dans FOG : **Image**, **Donner au système le nom du poste**.

## Menu PXE

**Menu PXE** règle l'attente, l'entrée par défaut, le démarrage sur le disque et les entrées du serveur, WinPE compris.

## DHCP et démarrage réseau

Page **PXE** : choisir le serveur DHCP, donner l'adresse du serveur TFTP (celle de FOG), puis **Générer…**. Les fichiers vont dans
`C:\NTLike\Output\PXE`.

Si le diagnostic PXE signale une erreur de lecture des interfaces, vérifier la carte sélectionnée et les autorisations du système.
Une erreur proxyDHCP après une réponse DHCP concerne la liaison avec le serveur de démarrage sur le port UDP 4011.
Le diagnostic continue avec les autres réponses reçues.

![Page PXE](images/pxe.png)

```powershell
ntlike pxe config poste.ntlike.json -o pxe --dhcp windows --dhcp dnsmasq --tftp 192.168.1.10
```

| Serveur | Fichier | Usage |
|---|---|---|
| DHCP de Windows Server | `Set-NtlikePxeDhcp.ps1` | Lancer sur le serveur. Se relance sans risque ; `-Remove` retire tout. |
| DHCP qu'on ne peut pas modifier | `dnsmasq-proxy.conf` | Copier dans `/etc/dnsmasq.d` d'une machine du même réseau. |
| ISC dhcpd | `dhcpd.conf` ou `dhcpd-pxe.conf` | Fichier complet si l'étendue est renseignée, sinon extrait à inclure. |
| Kea | `kea-dhcp4.conf` ou `kea-client-classes.json` | De même. |
| WDS | `Set-NtlikeWdsBoot.ps1`, `autoexec.ipxe` et le dossier `ipxe` | Lancer sur le serveur WDS : il fait démarrer iPXE, qui ouvre le menu de FOG. `-Remove` remet WDS comme avant. |

Chaque type de poste reçoit son fichier, d'après l'option DHCP 93. Ne pas remplir en plus les options 66 et 67 de l'étendue : elles imposeraient
le même fichier à tous.

| Poste | Fichier par défaut | Secure Boot |
|---|---|---|
| BIOS | `undionly.kkpxe` | — |
| UEFI x64 | `secureboot/snponly-shimx64.efi` | accepté |
| UEFI ARM64 | `secureboot/arm64-efi/snponly-shimaa64.efi` | accepté |
| UEFI 32 bits | `i386-efi/snponly.efi` | non |

Avec Secure Boot, le menu de FOG s'affiche sans préparation. Le système de capture et de déploiement de FOG est signé par votre serveur : enrôler
une fois sa clé sur chaque poste, par l'entrée Secure Boot du menu de FOG, ou désactiver Secure Boot le temps du déploiement.

Le démarrage HTTP des postes UEFI demande une adresse web qui publie le dossier TFTP. L'installation de FOG n'en crée pas.

### Installer Linux par le réseau

Page **PXE**, **Installation**. La construction, ou **Préparer maintenant** avec une ISO déjà faite, copie l'image sur le serveur et écrit `boot.ipxe`, que le menu
de FOG, un serveur DHCP ou une clé iPXE enchaîne. Un tableau donne à chaque poste, par son adresse MAC, un nom, une entrée et des paramètres.

Ubuntu et Mint chargent l'ISO entière en mémoire par le web : prévoir sa taille plus 2 Go. Par NFS, 2 Go suffisent.

```powershell
ntlike pxe linux serveur.ntlike.json --iso C:\NTLike\Output\serveur.iso
```

### Diagnostic

**Diagnostic**, **Tester le démarrage réseau** se présente au réseau comme un poste de chaque type, montre les serveurs qui répondent et lit les
fichiers annoncés. Lancer en administrateur, sur le réseau des postes ; le pare-feu doit laisser entrer UDP 68.

```powershell
ntlike pxe test --tftp 192.168.1.10
```

Chaque constat vient avec son remède.

## Gros fichiers

- Un `boot.wim` passe par HTTP, pas par TFTP. Mesure avec 97 Mo sur une machine émulée : 9 s en UEFI, 40 s en BIOS.
- L'installation de FOG limite un envoi à 3000 Mo (`post_max_size` et `upload_max_filesize` de PHP). Pour un snapin plus gros, augmenter les deux
  sur le serveur.
- Les pilotes passent par SSH, sans cette limite.

## Plusieurs nœuds de stockage

L'image va sur le nœud maître du **Groupe de stockage** choisi, qu'elle soit capturée par la machine virtuelle ou par le kit de la machine
de référence, ou faite sans machine. FOG met toujours une nouvelle image dans son premier groupe : NTLike donne ensuite le rôle de groupe
principal au groupe choisi, pour une image nouvelle ou déjà connue. Les postes la lisent là, et FOG la recopie dans ses autres groupes.

Sans machine, si ce nœud n'est pas le serveur FOG, donner son accès SSH dans **Capture**, **Nœud de stockage sur une autre machine**.

Si le groupe choisi ne contient aucun nœud actif avec un dossier d’images, NTLike s’arrête avant la construction ou l’envoi.
Lorsque FOG fournit l’adresse du nœud, NTLike vérifie que la connexion SSH par défaut y mène avant d’envoyer les fichiers.
Un accès distinct configuré dans **Capture** reste utilisable avec un avertissement si la correspondance est incertaine.
Lors d’un changement de groupe principal, NTLike attend la confirmation du nouveau groupe avant de retirer ce rôle à l’ancien.
En cas de refus, vérifier les associations sur le serveur avant de relancer. Les fichiers peuvent déjà être arrivés.

FOG recopie les images et les snapins sur les nœuds du groupe. Il ne recopie pas `/images/drivers` : sur les autres nœuds, le poste affiche
« dossier absent » et continue sans pilotes. Copier ce dossier sur chaque nœud, par exemple avec `rsync`.

`ntlike fog status` donne l'état et la place de chaque nœud.

## Ce qui a été essayé

Serveur FOG 1.8.1 et machines virtuelles QEMU :

| Point | Résultat |
|---|---|
| Connexion, publication, postes, import, tâches, multicast, menu | fonctionne |
| ISC dhcpd, Kea, dnsmasq en proxyDHCP | BIOS, UEFI x64, UEFI HTTP |
| DHCP de Windows Server 2025 | BIOS et UEFI x64, avec deux machines Hyper-V ; `-Remove` ne laisse rien |
| Secure Boot, clés de Microsoft | jusqu'au menu de FOG |
| Capture puis déploiement | en BIOS, par NFS |
| Image FOG d'un Ubuntu Server 26.04 faite par NTLike | déployée par FOS sur un disque plus grand, en UEFI et en BIOS ; démarre avec le nom de l'hôte |
| Ubuntu Server 26.04 installé par le menu de FOG, en UEFI et par NFS | sans intervention ; nom donné par l'adresse MAC, compte créé, secrets effacés au premier démarrage |
| Image FOG d'un disque Windows virtuel | déployée par FOS sur un disque plus grand (GPT, UEFI) ; NTFS agrandi, fichiers identiques. Windows de remplacement, jamais démarré |
| Agent FOG sous Linux | inscrit seul, snapin installé avec ses arguments, code de retour reçu par FOG |
| Extension d'inscription : deux postes inscrits après la publication, dock partagé, réinstallation, nom déjà pris | nom, image, groupe, domaine et disque donnés ; nom pris refusé. Inscriptions envoyées comme le fait FOS, sans machine ; extension installée sur place, pas par SSH |
| Mise en accord des postes et renommage | hôtes corrigés et relus ; seconde vérification sans écart |
| Pilotes par modèle | modèle reconnu, fichiers copiés |
| Rapport d'un ordinateur par FOG | agent FOG sous Linux : inscrit, snapin relancé pendant le premier démarrage, rapport relu ; client historique : rapport du script Windows, lancé sous Linux avec des réponses simulées, reçu et relu |

Le reste est dans [limites.md](limites.md#fog-et-démarrage-réseau).
