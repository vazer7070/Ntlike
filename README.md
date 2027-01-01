# NTLike

NTLike modifie une image de Windows 10, 11, Windows Server ou Linux avant son installation, puis la déploie : ISO, clé USB, disque virtuel, FOG, WDS
ou PXE.

![Page Composants](docs/images/composants.png)

| | |
|---|---|
| **Image** | ISO, dossier, WIM, ESD ou SWM ; ISO, disque ou archive Linux ; ou téléchargement d'une image officielle depuis le logiciel. |
| **Retirer** | Applications, composants, paquets, fonctionnalités, pilotes, services, tâches planifiées, fichiers, éditions ; les fonctions à garder sont protégées. |
| **Ajouter** | Mises à jour, pilotes (dossiers ou packs Dell, HP et Lenovo), logiciels (MSI, EXE, MSIX, winget, Chocolatey), scripts, fichiers, certificats, polices, imprimantes, Wi-Fi. |
| **Configurer** | Registre, services, réglages, bureau, réseau, fichier de réponses, comptes, disques. |
| **Langues** | Langues d'affichage et fonctionnalités à la demande : une image multilingue, ou une édition par langue. |
| **Reprendre** | Fichier de réponses, preset NTLite, MDT, `.reg`, liste winget ou Chocolatey, cet ordinateur. |
| **Domaine** | Jonction à l'installation ou hors ligne, unité d'organisation, nom du poste. |
| **Secure Boot** | Contrôle des supports et des ordinateurs, chargeur signé en 2023, mise à jour des certificats. |
| **FOG** | Publication de l'image, postes, tâches, snapins, pilotes par modèle, menu PXE. |
| **Linux** | Ubuntu, Debian, Mint, Fedora, Red Hat, AlmaLinux, Rocky, openSUSE, SUSE, Arch : paquets, dépôts, noyau, services, réglages, bureau, domaine, installation sans question. [Guide](docs/linux.md) |
| **Windows installé** | Comparer avec le preset, corriger, réparer, mettre à jour ou à niveau : cet ordinateur, un disque virtuel, ou un parc par FOG. |
| **WDS et réseau** | Import dans WDS, kit WinPE, serveurs DHCP pour BIOS et UEFI. |
| **Obtenir** | ISO, clé USB, WIM, ESD, SWM, disque virtuel, archive ou distribution WSL pour Linux, script équivalent. |
| **Image à jour** | Image officielle, dernières mises à jour et preset en une étape ; refaite seulement quand l'éditeur publie du nouveau. |
| **Convertir** | Une image dans un autre format, ses éditions renommées, copiées ou supprimées, plusieurs images en un seul support, constructions à la suite. |
| **Essayer** | L'image installée dans une machine virtuelle (Hyper-V, ou QEMU pour Linux), puis contrôlée d'après le preset. |
| **Suivre** | Rapport de la construction, reprise après un arrêt, comparaison de deux images, rapport de chaque ordinateur déployé. |
| **Assistants** | Serveur MCP : lire les presets, les plans et les rapports, et les modifier si on l'autorise. |

## Installation

Il faut Windows 10, 11 ou Server en 64 bits, un compte administrateur et environ 40 Go libres. L'ADK de Microsoft est facultatif ; il
devient utile pour modifier une image plus récente que votre Windows. Une image Linux demande WSL 2, que NTLike installe, ou une machine Linux.

1. Ouvrir la dernière exécution réussie de [CI](../../actions/workflows/ci.yml), hors « Essais choisis, sans le programme ».
2. Télécharger l'archive `ntlike-win-x64`, en bas de la page, et l'extraire.
3. Lancer `NTLikeGui.exe`. Le programme n'est pas signé : si Windows affiche « Windows a protégé votre ordinateur », choisir **Informations
   complémentaires**, puis **Exécuter quand même**. La ligne de commande est `ntlike.exe`.

## Première image

1. **Accueil** : ouvrir une image, ou **Télécharger**.
2. **Source** : cocher les éditions ou les variantes à traiter.
3. Faire ses choix dans les pages ; un modèle (**Accueil**, **Modèles…**) donne un point de départ.
4. **Sortie** et **Support** : choisir le résultat.
5. **Appliquer** : relire le plan, puis **Appliquer**.

En ligne de commande, dans PowerShell ouvert en administrateur :

```powershell
$source = (ntlike download get windows11-consumer --language fr-FR --json | ConvertFrom-Json).path
$index = ((ntlike info $source --json | ConvertFrom-Json).editions | Where-Object editionId -eq 'Professional').index
ntlike preset new --template windows11-pro-allege -o poste.ntlike.json
ntlike plan poste.ntlike.json --source $source --index $index
ntlike build poste.ntlike.json --source $source --index $index --iso C:\NTLike\Output\Win11-perso.iso
```

## Documentation

- [Guide](docs/guide.md) : chaque page, et quatre exemples complets
- [Images Linux](docs/linux.md)
- [Télécharger une image](docs/telechargement.md)
- [Joindre un domaine](docs/domaine.md)
- [FOG et démarrage réseau](docs/fog.md)
- [WDS et kit réseau](docs/wds.md)
- [Limites, risques et secrets](docs/limites.md)
- [Recette de l'audit](docs/recette.md) : chaque constat, son essai et sa preuve
- [Ligne de commande](docs/cli.md)
- [Format des presets](docs/presets.md), [images Linux](docs/presets-linux.md) et [schéma JSON](docs/presets.schema.json)
- [Exemples](samples)

## Développement

SDK .NET 10. L'interface se compile aussi sous Linux.

```powershell
dotnet build Ntlike.sln
dotnet test Ntlike.sln
dotnet publish src/Ntlike.Gui -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish src/Ntlike.Cli -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

[Architecture](docs/dev/architecture.md) · [Interface](docs/dev/gui-conventions.md) · [Composants tiers](THIRD-PARTY-NOTICES.md)

Licence : à définir.
