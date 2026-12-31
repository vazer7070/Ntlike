# Télécharger une image

Page **Télécharger**, onglet **Téléchargements**, ou `ntlike download`. Pour une image déjà mise à jour, voir [Image à jour](#image-à-jour).

![Page Télécharger](images/telecharger.png)

1. Choisir **Système**, **Version**, puis pour Windows **Langue**, **Architecture** et **Éditions** ; pour Linux **Architecture**, **Édition** et
   **Fichier**.
2. **Télécharger**. L'image arrive dans la liste **Images**.
3. **Utiliser** l'ouvre dans la page **Source** ; **Ouvrir après le téléchargement** le fait de lui-même. Pour Windows, **Créer un ISO…** et
   **Clé USB…** la produisent telle quelle.

En ligne de commande :

```powershell
ntlike download list windows11 --language fr-FR
ntlike download get windows11-consumer --language fr-FR
ntlike download list ubuntu --release 24.04 --edition serveur
ntlike download get ubuntu/24.04/serveur
```

`download get` accepte une partie de l'identifiant : `windows11-consumer`, `windows11-25h2-business`, `server-2025`. Entre plusieurs
images, il prend x64, puis la version la plus récente. Options : [cli.md](cli.md#téléchargement).

## Image à jour

Onglet **Image à jour**, ou [`ntlike compose`](cli.md#ntlike-compose-build) : l'image de l'éditeur, ses dernières mises à jour et un preset, en une étape.

1. Choisir **Système**, **Version**, **Éditions**, **Langue** et **Mises à jour** ; un **Preset** au besoin. **Ajouter**.
2. La ligne dit ce qu'il faut télécharger, la place et la durée. **Construire**.
3. **Vérifier** lit ce qui a été publié depuis ; **Mettre à jour** refait l'image. La précédente reste en place tant que la nouvelle n'est pas prête.

**Mises à jour** : les dernières, aucune, ou jusqu'à un build (`26100.4349`, `KB5060842`). **Essai avant remplacement** installe la nouvelle image dans une
machine virtuelle ; un essai en échec ne remplace et ne publie rien. Une langue que l'éditeur ne publie pas est ajoutée au support d'une autre.
Une image du disque garde ses langues tant qu'aucune n'est choisie ; son fichier n'est jamais modifié. Un fichier `.wim`, `.esd` ou `.swm` ne donne qu'un WIM.

Une construction arrêtée reprend avec **Reprendre**. Chaque nuit, sans personne : l'icône **Copier la commande** donne celle à mettre dans le planificateur de
tâches ; elle ne fait rien quand rien n'est nouveau.

## Windows

| Système | Versions | Forme | D'où |
|---|---|---|---|
| Windows 11 | 26H2, 25H2, 24H2 | `.esd` | Catalogues de Microsoft, relus une fois par jour |
| Windows 10 | 22H2 | `.esd` | Catalogue de Microsoft |
| Windows 10 et 11, versions antérieures | Celles dont Microsoft sert encore les fichiers | `.esd` | **Versions plus anciennes…**, en bas de la liste des versions |
| Windows 10 et 11 Entreprise, LTSC | Versions d'évaluation | `.iso` | **Évaluations…**, en bas de la liste des éditions |
| Windows Server | 2025, 2022, 2019, 2016, 2012 R2, 2008 R2 SP1 : versions d'évaluation | `.iso` | Pages d'évaluation de Microsoft, lues quand Windows Server est choisi |

Au 23 décembre 2026, la version la plus récente publiée était Windows 11 26H2 (build 26300). Les versions Insider ne sont pas proposées.

Les fichiers `.esd` existent pour chaque langue de Windows, en deux familles :

| Famille | Éditions |
|---|---|
| `consumer` | Famille, Professionnel, Éducation |
| `business` | Professionnel, Entreprise, Éducation, en licence en volume |

La liste des catalogues anciens vient de l'index public du projet WoR ; les fichiers, eux, viennent toujours de Microsoft. Cet index
s'arrête à fin 2023. Une version sans fichier est marquée « indisponible » : le bouton ouvre alors la page de Microsoft.

**Actualiser** relit les catalogues (`--refresh`). Si une page de Microsoft change ou ne répond plus, la dernière copie sert ; sinon,
télécharger `products.xml` ou `products.cab` et l'ouvrir par **Importer un catalogue…** (`--catalog`).

## Linux

| Système | Ce qui est listé |
|---|---|
| Ubuntu | Toutes les versions depuis 4.10 : bureau, serveur, Raspberry Pi, WSL, cloud, démarrage réseau, base, versions d'essai |
| Kubuntu, Xubuntu, Lubuntu, Ubuntu MATE, Budgie, Studio, Unity, Cinnamon, Kylin, Edubuntu, Ubuntu GNOME, Mythbuntu | Toutes les versions encore servies |
| Ubuntu Core | 16 à 26 |
| Debian, Fedora, CentOS Stream, CentOS Linux, AlmaLinux, Rocky Linux, Oracle Linux, openSUSE, Arch Linux, Linux Mint, LMDE, Kali, Proxmox VE, Alpine, Manjaro, Pop!_OS, NixOS | Versions publiées par l'éditeur |
| Red Hat Enterprise Linux, SUSE Linux Enterprise, Zorin OS, elementary OS | Pas de liste publique : le bouton ouvre la page officielle ; coller l'adresse obtenue dans le champ |

Seules les listes d'Ubuntu, de ses variantes et de NixOS ont été lues pour de vrai ; voir [limites.md](limites.md#téléchargement-et-clé-usb).

- La dernière version maintenue longtemps est proposée d'abord.
- **Quotidienne**, en bas de la liste **Édition**, donne les images du jour. Une version « en développement » n'a que celles-là.
- Un site muet est nommé ; les listes des autres restent utilisables.
- La date de fin de maintenance est affichée. Une version ancienne reste téléchargeable.

## Contrôles

- **Fichier `.esd`** : taille et empreinte SHA-256 ou SHA-1 du catalogue. Un fichier différent est refusé.
- **Évaluation** : Microsoft ne publie pas d'empreinte. NTLike contrôle la taille annoncée par le serveur et le contenu de l'ISO. Pour les
  évaluations en anglais qu'il connaît, il contrôle aussi l'empreinte SHA-256.
- **Linux** : empreinte publiée par l'éditeur, lue en https sur son site : SHA-256, SHA-512, SHA-1, ou MD5 pour les plus anciennes. Sans empreinte
  publiée, un message le dit ; seule la taille est contrôlée. La signature GPG des listes n'est pas vérifiée.
- **Adresse personnelle** : l'empreinte donnée, sinon la taille. Une adresse `http` sans empreinte demande une confirmation
  (`--allow-http`).
- **Place libre** : vérifiée avant le téléchargement et avant la préparation.

## Pause et reprise

**Pause**, une coupure du réseau ou la fermeture de NTLike gardent la partie reçue. En ligne de commande, relancer la même commande après Ctrl+C.

NTLike reprend au même point si le serveur accepte la reprise et si une empreinte attendue permet de vérifier le fichier complet.
Sans empreinte, le serveur doit confirmer la même version du fichier (ETag fort ou date de modification). Sinon, le téléchargement
recommence au début pour éviter de mélanger deux versions de même taille. Après plusieurs coupures, NTLike demande l'empreinte : la
donner à côté de l'adresse, ou par `--sha256`.

Pendant la réception, le fichier s'appelle `<nom>.partiel`. **Annuler** le supprime.

## Préparation

Un `.esd` est converti en support d'installation, avec `boot.wim` et `install.wim`. Il faut Windows, les droits d'administrateur et,
en plus du fichier, une fois et demie sa taille plus 1 Go. Cette étape ne peut pas être mise en pause.

Sans ces droits, l'image reste « À préparer » : relancer NTLike en administrateur, puis **Préparer**.

Le `.esd` est supprimé ensuite, sauf avec **Garder le fichier ESD** (`--no-prepare` s'arrête avant la préparation). Une ISO ne demande aucune
préparation.

## Versions d'évaluation

| | Durée | Pour la garder |
|---|---|---|
| Windows 10 et 11 | 90 jours | Réinstaller avec une image sous licence : Windows ne convertit pas ces éditions. |
| Windows Server | 180 jours | **Paramètres système**, **Édition** : NTLike prépare la conversion, faite sur le serveur après l'installation. |

## Images à obtenir soi-même

| Image | Où la prendre |
|---|---|
| Windows Server et LTSC sous licence | [Centre d'administration Microsoft 365](https://admin.microsoft.com/), licences en volume |
| Images d'un abonnement Visual Studio | [my.visualstudio.com](https://my.visualstudio.com/) |
| ISO de Windows 11 ou 10 | **Page Microsoft** : la page publique, dont NTLike n'automatise pas le formulaire |

Le lien obtenu se colle dans le champ d'adresse de la page, ou :

```powershell
ntlike download url https://serveur.contoso.example/Win11.iso --sha256 <empreinte>
```

Un fichier déjà téléchargé se dépose dans `C:\NTLike\Images`, où la liste **Images** le trouve, ou s'ouvre directement dans la page
**Source**. ISO, WIM, ESD, images de disque et dossiers de support sont acceptés, sans changer leur nom.

Un fichier chiffré par Microsoft ne peut pas être utilisé.

## Emplacements

| Chemin | Contenu |
|---|---|
| `C:\NTLike\Images` | Images. **Changer…** choisit un autre dossier. |
| `C:\NTLike\Images\<nom>.image.json` | Origine de l'image. L'adresse complète y est écrite, y compris un jeton qu'elle contient. |
| `%LOCALAPPDATA%\NTLike\Catalogues` | Copie des catalogues ; `Linux` pour les distributions. |
