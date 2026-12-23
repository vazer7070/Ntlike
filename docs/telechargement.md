# Télécharger une image Windows

Page **Télécharger**, ou `ntlike download`.

![Page Télécharger](images/telecharger.png)

1. Choisir **Système**, **Version**, **Langue**, **Architecture** et **Éditions**.
2. **Télécharger**. L'image arrive dans la liste **Images**.
3. **Utiliser** l'ouvre dans la page **Source**. **Créer un ISO…** et **Clé USB…** la produisent telle quelle.

En ligne de commande :

```powershell
ntlike download list windows11 --language fr-FR
ntlike download get windows11-consumer --language fr-FR
```

`download get` accepte une partie de l'identifiant : `windows11-consumer`, `windows11-25h2-business`, `server-2025`. Entre plusieurs
images, il prend x64, puis la version la plus récente. Options : [cli.md](cli.md#téléchargement).

## Versions

| Système | Versions | Forme | D'où |
|---|---|---|---|
| Windows 11 | 26H2, 25H2, 24H2 | `.esd` | Catalogues de Microsoft, relus une fois par jour |
| Windows 10 | 22H2 | `.esd` | Catalogue de Microsoft |
| Windows 10 et 11, versions antérieures | Celles dont Microsoft sert encore les fichiers | `.esd` | **Versions plus anciennes…**, en bas de la liste des versions |
| Windows 10 et 11 Entreprise, LTSC | Versions d'évaluation | `.iso` | **Évaluations…**, en bas de la liste des éditions |
| Windows Server | 2025, 2022, 2019, 2016, 2012 R2, 2008 R2 SP1 : versions d'évaluation | `.iso` | Pages d'évaluation de Microsoft, lues quand Windows Server est choisi |

Au 23 décembre 2026, la version la plus récente publiée était Windows 11 26H2 (build 26300).

Les fichiers `.esd` existent pour chaque langue de Windows, en deux familles :

| Famille | Éditions |
|---|---|
| `consumer` | Famille, Professionnel, Éducation |
| `business` | Professionnel, Entreprise, Éducation, en licence en volume |

La liste des catalogues anciens vient de l'index public du projet WoR ; les fichiers, eux, viennent toujours de Microsoft. Cet index
s'arrête à fin 2023. Une version sans fichier est marquée « indisponible » : le bouton ouvre alors la page de Microsoft.

**Actualiser** relit les catalogues (`--refresh`). Si une page de Microsoft change ou ne répond plus, la dernière copie sert ; sinon,
télécharger `products.xml` ou `products.cab` et l'ouvrir par **Importer un catalogue…** (`--catalog`).

## Contrôles

- **Fichier `.esd`** : taille et empreinte SHA-256 ou SHA-1 du catalogue. Un fichier différent est refusé.
- **Évaluation** : Microsoft ne publie pas d'empreinte. NTLike contrôle la taille annoncée par le serveur et le contenu de l'ISO. Pour les
  évaluations en anglais qu'il connaît, il contrôle aussi l'empreinte SHA-256.
- **Adresse personnelle** : l'empreinte SHA-256 donnée, sinon la taille. Une adresse `http` sans empreinte demande une confirmation
  (`--allow-http`).
- **Place libre** : vérifiée avant le téléchargement et avant la préparation.

## Pause et reprise

**Pause**, une coupure du réseau ou la fermeture de NTLike gardent la partie reçue ; le téléchargement reprend au même point. En ligne de
commande, relancer la même commande après Ctrl+C.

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
**Source**. ISO, WIM, ESD et dossiers de support sont acceptés, sans changer leur nom.

Un fichier chiffré par Microsoft ne peut pas être utilisé.

## Emplacements

| Chemin | Contenu |
|---|---|
| `C:\NTLike\Images` | Images. **Changer…** choisit un autre dossier. |
| `C:\NTLike\Images\<nom>.image.json` | Origine de l'image. L'adresse complète y est écrite, y compris un jeton qu'elle contient. |
| `%LOCALAPPDATA%\NTLike\Catalogues` | Copie des catalogues. |
