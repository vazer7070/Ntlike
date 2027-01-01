# WDS et kit réseau

Pages **WDS** et **Kit réseau**, sections `deployment.wds` et `deployment.network` du preset ([référence](presets.md#wds)), commandes
[`ntlike wds`](cli.md#wds) et [`ntlike network-kit`](cli.md#kit-de-déploiement-réseau).

## Ce que WDS ne fait plus

| Date | Changement | Conséquence |
|---|---|---|
| Windows 11 | WDS refuse le `boot.wim` du support de Windows 11 | Démarrer les postes sur le WinPE du kit réseau. |
| Avril 2026 (KB5074952, CVE-2026-0386) | Mode mains libres bloqué : WDS ne donne plus son fichier de réponses aux postes | Installation sans intervention par le kit réseau. |
| Windows Server 2028 (KB5129631) | WDS est obsolète | FOG, ou iPXE avec le kit réseau. |

La combinaison qui marche : WDS pour le démarrage PXE, le kit réseau pour installer l'image depuis un partage.

## Installation sans intervention

1. Créer un preset avec le modèle **Déploiement WDS**.
2. Sur un serveur de fichiers, créer le partage `\\deploy01.contoso.local\NTLikeDeploy$`, en lecture seule pour un compte dédié,
   `CONTOSO\svc-ntlike-deploy`.
3. **Kit réseau**, **Réglages** :
   - le partage, le compte et **Copier le kit sur le partage** ;
   - **Écrire le mot de passe dans WinPE** : sinon, il est demandé à chaque démarrage ;
   - **Confirmer avant d'effacer le disque** : décocher seulement si aucun autre ordinateur ne peut démarrer sur ce WinPE.
4. **WDS** : le serveur, **Image de démarrage** (WinPE du kit réseau) et **Importer à la fin de la construction**.
5. **Appliquer**.
6. Dans **WDS**, **Serveur**, choisir ce WinPE comme image de démarrage par défaut.
7. Démarrer un poste par le réseau. Le kit partitionne le disque, applique l'image, ajoute les pilotes du modèle et redémarre.

Le WinPE est servi à toute machine du réseau : un mot de passe écrit dedans est lisible. Ce compte ne doit pouvoir que lire le partage.

## Importer dans WDS

![Page WDS](images/wds.png)

**Import** choisit les images à importer. À la construction, ou par **Importer dans WDS** dans **Scripts**.

| Script (`C:\NTLike\Output\WDS`) | Effet |
|---|---|
| `Import-NtlikeInstallImage.ps1` | Image d'installation, avec son groupe, son nom et son fichier de réponses |
| `Import-NtlikeBootImage.ps1` | WinPE du kit réseau, ou un autre `.wim` ; `-SetAsDefault` en fait l'image par défaut |
| `Set-NtlikeWdsClientUnattend.ps1` | Fichier de réponses du client WDS ; écrit seulement si l'option est cochée |

```powershell
ntlike wds scripts poste.ntlike.json -o wds
```

- Les scripts se lancent sur le serveur, ou à distance avec **Scripts lancés à distance (WinRM)**.
- WDS n'accepte que des `.wim` : NTLike exporte d'abord une image `.esd` ou `.swm`.
- Le partage REMINST de WDS est lisible par tout utilisateur du domaine. Un fichier de réponses qui contient des mots de passe n'est joint
  qu'avec **Même s'il contient des mots de passe**.
- Les cartes réseau du preset sont réglées sur le poste installé, pas dans le fichier de réponses du client WDS.
- Un import complet a pris 21 minutes sur un serveur d'essai (Windows 11 Entreprise).

## Gérer le serveur

**Serveur** lit et règle WDS, sur place ou à distance : rôle, initialisation, démarrage, groupes, images, réponse PXE, multidiffusion.
**Commande** lance n'importe quelle ligne `wdsutil`. `ntlike wds status` donne l'état.

**Mode mains libres** : la page le montre et sait le bloquer. Elle ne l'autorise jamais. **Autoriser le mode mains libres**, dans **Client**, prépare
un script à lancer à la main avec `-Force`, qui rouvre la faille CVE-2026-0386 : tout ordinateur du réseau peut lire le fichier de réponses et le
compte qu'il contient.

### WDS et DHCP sur le même serveur

WDS prend par défaut le port 67 : le serveur DHCP ne répond plus et les postes n'ont plus d'adresse. La page affiche « Bloqué par WDS (port 67) » ;
**Débloquer** corrige et redémarre les deux services. **Initialiser…** le fait d'office. À la main :

```powershell
wdsutil /Set-Server /UseDhcpPorts:No /DhcpOption60:Yes
Restart-Service WDSServer, DHCPServer
```

Si WDS et DHCP sont sur deux serveurs du même réseau, ne rien régler : le poste reçoit les deux réponses. Sur des réseaux différents, relayer aussi
le DHCP vers le serveur WDS.

## Démarrer iPXE par WDS

Pour installer Linux ou ouvrir le menu de FOG depuis un serveur WDS, sans perdre Windows.

1. Page **PXE**, **Serveurs** : cocher **WDS** et donner le **Serveur TFTP** (celui de FOG). Il est inutile si le script iPXE est à une adresse web.
2. Carte **WDS** :
   - **Programmes iPXE** : vide, ceux que FOG publie ; sinon un dossier ou une archive ;
   - **Démarrage** : l'entrée choisie d'office ;
   - **Montrer un menu** : sa durée, avec **Windows (WDS)** et **Disque local** ;
   - **Publier par IIS** : sert par le web les images de WDS, à cocher pour des postes UEFI (100 Mo en moins d'une seconde, contre 14 par TFTP), et les fichiers
     de Linux du **Dossier du serveur**.
3. **Générer…**, ou la construction, puis copier le dossier sur le serveur WDS et y lancer, en administrateur :

```powershell
.\Set-NtlikeWdsBoot.ps1
.\Set-NtlikeWdsBoot.ps1 -Remove
```

| Poste | **Windows (WDS)** |
|---|---|
| BIOS | WDS reprend le poste, avec ses réglages et ses images. |
| UEFI | Menu des images de démarrage activées dans WDS, sans ses postes prédéfinis ni son approbation des postes inconnus. Dans une séquence MDT, `%WDSServer%` est vide. |

- iPXE démarre sans touche. En BIOS, WDS demande ensuite F12 s'il est réglé ainsi ; pour l'éviter :
  `wdsutil /Set-Server /PxePromptPolicy /Known:NoPrompt /New:NoPrompt`.
- La tâche planifiée `NTLike-WDS` suit aussitôt les images ajoutées, renommées, désactivées ou retirées. L'image par défaut de WDS est la première du menu.
  Elle remet iPXE si WDS a remis ses programmes. Son dernier passage est dans `%ProgramFiles%\NTLike\WDS\journal.txt`.
- Un fichier changé à la main reste tel quel. Le script, relancé, le remplace et en garde une copie (`.old`).
- `-Remove` remet les programmes, les fichiers et IIS comme avant, sauf ce qui a été changé depuis, même si WDS a été désinstallé.
- Un serveur donné par son nom est remplacé par son adresse à l'écriture des fichiers : les générer de nouveau si l'adresse change.

## Kit réseau

![Page Kit réseau](images/kit-reseau.png)

Un WinPE et un partage. Il se démarre par WDS, par le menu PXE de [FOG](fog.md#publier) ou par `NTLike-WinPE.iso`.

```powershell
ntlike network-kit generate poste.ntlike.json -o kit
```

Cette commande écrit les scripts. Le WinPE se construit dans **Construction** ou avec l'image, à partir de l'ADK s'il est installé, sinon du
`boot.wim` de la source.

| Dossier du partage | Contenu |
|---|---|
| `Images\install.wim` | L'image |
| `Unattend\unattend.xml` | Le fichier de réponses |
| `Drivers\<modèle>` | Pilotes d'un modèle. Nom exact : `reg query HKLM\HARDWARE\DESCRIPTION\System\BIOS /v SystemProductName` |
| `Drivers\Common` | Pilotes de tous les postes |
| `Materiel` | Avec **Relever le matériel** : la liste de chaque poste démarré sur le kit, à importer dans **Pilotes**. Le compte du partage doit pouvoir y écrire. |
| `Scripts\menu.txt` | Images écrites par NTLike |
| `Scripts\menu-local.txt` | Vos autres images, une par ligne : `titre\|fichier\|index\|fichier de réponses`. NTLike n'y touche pas. |

- Avec plusieurs images, le kit affiche un menu.
- Le disque est effacé après la saisie de `OUI`. **Disque** dit lequel : seul disque interne, le plus petit, le plus grand, NVMe, puis SSD, ou un numéro
  fixe, à vérifier sur un poste à plusieurs disques. `deploy.log` donne chaque disque vu et le motif du choix.
- **Adapter au microprogramme (UEFI ou BIOS)** choisit GPT ou MBR d'après le poste. Sinon, un poste démarré dans l'autre mode n'est pas modifié.
- Pilotes réseau ou de stockage absents de WinPE : les ajouter à **Windows PE** dans la page **Pilotes**.
- L'ISO demande `oscdimg`, fourni par l'ADK.

En cas d'échec, l'invite de commandes reste ouverte sur le poste ; les journaux sont dans `X:\NTLike`, puis dans `C:\Windows\Logs\NTLike`.
