# Module R : langues et fonctionnalités à la demande

Langues d'une image (édition, WinRE, boot.wim, support), fonctionnalités à la demande et leurs fichiers. Le code est dans `src/Ntlike.Core/Languages/`,
les scripts dans `Templates/Languages/`, les tests dans `tests/Ntlike.Core.Tests/Languages/`.

| Fichier | Rôle |
|---|---|
| `Catalog/Data/languages.json` | 143 langues (nom, genre, langues de base, composants, polices, Server), supports de Microsoft à adresse publique |
| `Catalog/Data/features-on-demand.json` | 69 fonctionnalités hors langues : taille, dépendances, builds, système, présence d'origine |
| `LanguageCatalog.cs`, `FeatureOnDemandCatalog.cs` | Lecture des catalogues ; `ForImage(build, …)` donne ce qui vaut pour une image |
| `ImageLanguage.cs` | Langues lues dans les paquets CBS d'une image montée |
| `Sources/` | Contenu d'un dossier ou d'un ISO (UDF 1.02 à 2.60, ISO 9660, Joliet), lu **sans le monter** ; signature d'un `.cab` |
| `Files/` | Téléchargement d'un support, contrôle, sources déjà employées |
| `Planning/LanguageNeeds.cs` | Fichiers trouvés, à télécharger ou à fournir ; seul endroit qui choisit une source |
| `Planning/LanguagePlanner.cs` | Étapes ; `UpdateScheduler` y prend sa place entre les deux passes de la mise à jour cumulative |
| `Planning/LanguageEditions.cs` | Une édition par langue : la demande est élargie avant le plan, tous les modules voient des éditions ordinaires |

## D'où viennent les fichiers

1. `languages.sources` et `features.capabilitySource` : dossier ou ISO, reconnu à ses noms de fichiers ; le script exporté le monte et le démonte.
2. `languages.download` : ISO dont Microsoft publie l'adresse dans sa documentation (`languages media`). Taille attendue, puis signature Microsoft de
   plusieurs `.cab` du support ; un fichier refusé n'est jamais gardé. Reprise après coupure.
3. `features.limitAccess` = false : Windows Update, par DISM. Microsoft ne le garantit que pour un Windows en marche ; une source hors ligne reste préférable.
4. Sinon « Fichiers à fournir » : Windows 11 21H2 et 26H1, Windows 10 1809 à 1909, Server 2016 et 23H2 n'ont pas d'ISO publique. Aucune adresse n'est devinée.

| Image | Langues | Fonctionnalités | Windows PE |
|---|---|---|---|
| Windows 11 22H2, 23H2 | ISO publique | la même | la même |
| Windows 11 24H2, 25H2 | ISO publique (x64) | la même | la même |
| Windows 10 2004 à 22H2 | ISO publique ; modules d'interface en applications (ISO « LXP ») | ISO publique (FOD, disque 1) | ADK de la version |
| Server 2022, 2025 | ISO publique | la même | la même |
| Server 2019 | ISO publique | ISO publique (FOD) | ADK de la version |

Les langues de Windows client et de Windows Server ne sont pas interchangeables : les noms des paquets diffèrent (`Client`, `Server`), et
`LanguageSource` les distingue.

## Ordre

Celui de Microsoft (« Update Windows installation media with Dynamic Update ») : pile de maintenance, langues, composants de langue, autres
fonctionnalités, mise à jour cumulative, applications (modules d'interface de Windows 10), nettoyage, `lang.ini`.

- Mise à jour cumulative dans le preset : première passe, langues et fonctionnalités, seconde passe, une seule fois.
- Aucune : `UpdatePlanner.RequestCumulative(context, "les langues")` dit que l'ajout n'est pas à jour.
- Rien à ajouter (langue par défaut, retraits) : avant les mises à jour, sans seconde passe ; après le module linguistique de `updates.packages` s'il y en a un.
- Windows installé : éteint, les étapes d'une image ; démarré, `Templates/Installed/Languages.ps1` (voir `p-installe.md`). `LanguageNeeds` cherche les mêmes
  sources ; le support de Microsoft n'est téléchargé que si Windows Update ne peut pas servir (`UsesWindowsUpdate`), et sert s'il l'est déjà.
- `ServicedImages` : langues et fonctionnalités entrent dans l'empreinte (étapes, taille et date des sources) ; `lang.ini` et la relecture viennent après.

Édition : langues et réglages (`languages-add`), puis composants (`languages-features`, `Basic`, `OCR`, `Handwriting`, `TextToSpeech`, enfin `Speech`).
Windows PE : `lp.cab`, langue de chaque composant présent, polices, synthèse vocale. Une langue dont DISM refuse un paquet n'est pas dite ajoutée.

Le retrait est une autre étape (`languages-remove`, `Remove.ps1`), qui suit : interface, composants dans l'ordre inverse, textes des fonctionnalités
(paquets dont le champ de langue est la langue retirée), application qui doublait le module. L'interface est le module ou, sans module, l'application :
si DISM la garde, rien d'autre de cette langue ne part ; la cause connue (`pending.xml`, `reboot.xml`, état « Pending », langue du système) ne sert
qu'à le dire. Un Windows démarré suit la même règle. Avec `components.unhidePackages`, DISM montre aussi
`Client-LanguagePack-Package-Wrapper` et `WindowsFoundation-LanguagePack-Package` : ils sont retirés comme des textes. Avant Windows 10 (capacités) et
sur Server Core (applications), DISM refuse ces listes : elles ne lui sont pas demandées.

Une langue de l'édition introuvable ou refusée arrête la construction. Un composant de langue ou un retrait refusé, une langue de Windows PE ou du
programme d'installation non : l'étape échoue et la construction finit avec des erreurs (code 7). L'édition n'est alors pas gardée
(`PlanStep.CleanSince`), et l'avertissement nomme l'étape.

## `lang.ini`

Le support et l'index 2 de boot.wim ont le même fichier. Édition multilingue : `dism /Gen-LangINI` sur l'édition montée. Une édition par langue :
aucune édition ne connaît toutes les langues, il est écrit d'après boot.wim s'il les reçoit (`languages.setup`), sinon d'après la première édition,
complété par les langues des autres. `/Set-SetupUILang` choisit la langue au démarrage du programme.

Les textes viennent d'un support traduit, ou des fichiers `WinPE-Setup*_<langue>.cab` ajoutés à boot.wim. Sans eux, ni sur le support, le plan le dit
(`NTL-LANG-019`, avertissement) et la langue ne devient celle du démarrage que si le preset la nomme
(`languages.default` avec `languages.setup`) ; sinon `lang.ini` garde une langue dont le support a les textes.

## .NET Framework 3.5

- Jusqu'à la build 27999 : fonctionnalité `NetFx3`, fichiers dans `sources\sxs`.
- Depuis la build 28000 (Windows 11 26H1) : programme séparé, sans installation hors ligne. Il est copié dans l'image et lancé au premier démarrage
  (`features.netFx3Installer`, ou téléchargé avec `languages.download`).

## Langues inutilisées

Windows retire après l'installation les langues que personne n'utilise. `languages.keepUnused` écrit les deux stratégies documentées et désactive les
trois tâches (`LPRemove`, `Pre-staged app cleanup`, `Uninstallation`).

## Limites

- Une image déjà montée ne peut pas être copiée : une édition par langue demande une source non montée.
- Le nom des paquets d'une fonctionnalité hors langue est dans le catalogue (`package`), sauf pour quatre d'entre elles : leur origine affichée est la
  première source qui contient des fonctionnalités, et DISM dit au moment de l'ajout ce qui manque.
- Les tailles sont celles que Microsoft publie ; une fonctionnalité sans taille connue n'en affiche pas.
- La signature d'une application (`.appx`) n'est pas contrôlée par NTLike ; DISM refuse une application mal signée.

## Sources

`learn.microsoft.com` : `windows-hardware/manufacture/desktop/available-language-packs-for-windows`, `features-on-demand-language-fod`,
`features-on-demand-non-language-fod`, `winpe-add-packages--optional-components-reference`, `windows/deployment/update/media-dynamic-update`,
`azure/virtual-desktop/windows-11-language-packs`, `azure/virtual-desktop/language-packs`,
`windows-server/get-started/server-core-app-compatibility-feature-on-demand`, `dotnet/framework/install/dotnet-35-windows-11`.
