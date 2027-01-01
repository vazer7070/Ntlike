# Essai complet sur une image Windows réelle

Les tests unitaires n'exigent ni Windows, ni DISM. Cet essai fait l'inverse : il utilise `ntlike.exe` sur une vraie image,
puis contrôle le résultat **sans NTLike**, avec DISM, le registre et une installation réelle.

| Script | Rôle |
|---|---|
| `Invoke-FullTest.ps1` | Enchaîne les parties, les plus courtes d'abord, et affiche le bilan ; l'échec de l'une n'arrête pas celles qui n'en dépendent pas. |
| `New-TestInputs.ps1` | Prépare le dossier du preset : pilotes, installateurs, logo, associations, dossier `$OEM$`, tous les réglages sans risque du catalogue. |
| `Test-Image.ps1` | Monte l'ISO produite en lecture seule et vérifie applications, capacités, fonctionnalités, pilotes, fichiers, chaque valeur de registre, services, WinRE et boot.wim. |
| `Test-Convert.ps1` | Conversions d'images. D'abord sur `boot.wim` de l'ISO (600 Mo, deux éditions, dont celle qui démarre) : copie, refus, éditions renommées, copiées et supprimées, conversion tuée puis refaite, WIM découpé puis rassemblé, support fait de deux sources. Puis sur l'image d'installation entière : ISO vers WIM, support de deux éditions découpé pour une clé FAT32, disque virtuel, capture, ESD. Chaque résultat est relu sans NTLike : DISM, en-tête du fichier, fichiers montés, registre du disque. À part ; il télécharge lui-même l'ISO dont il reçoit l'adresse. Dix minutes et 10 Go avec `-Quick`, une heure et 30 Go sans. |
| `Test-Window.ps1` | La vraie fenêtre, avec ses vrais services, conduite par un programme qui trouve les boutons par leur nom : ISO ouverte, édition montée, pages comparées à ce que disent DISM et le registre, recherche, modifications, Ctrl+Z, preset, construction pendant qu'une autre page répond, rapport, construction arrêtée, reprise, abandonnée après une fin brutale. L'ISO est relue sans NTLike. Mesure l'affichage de chaque page et chaque attente de la fenêtre. Avec `-Quick`, aucune construction, mais une petite image `.esd` reçue et préparée par la page « Télécharger » ; avec `-Download`, l'image de départ vient de cette page. À part. |
| `Images.ps1` | Fonctions des deux scripts suivants, de `Test-Compose.ps1`, de `Test-Window.ps1`, de `Test-Import.ps1` et de `Test-Host.ps1` : parties indépendantes, image copiée, montée et relue sans NTLike, journaux d'une construction. |
| `Test-Resume.ps1` | Coupe trois fois une construction, pendant un retrait, une commande DISM et l'inventaire final : programmes arrêtés, abandon, reprises, puis image comparée avec celle d'une construction d'une traite (fichiers, services, applications, paquets). À part. |
| `Test-Protection.ps1` | Image montée par `ntlike image mount`, liens entre composants comparés au registre et aux manifestes, fonctions protégées, second retrait après les ajouts, anciennes versions des applications. À part : `Invoke-FullTest.ps1` ne le lance pas. |
| `Test-Updates.ps1` | Catalogue Microsoft Update, mises à jour lues dans une vraie image et comparées avec DISM, intégration (cumulative, .NET, Safe OS, programme d'installation, Microsoft Defender), second passage qui ne doit rien ajouter, tâche de nettoyage du poste. À part, comme le précédent. |
| `Test-Servicing.ps1` | Petite image (`boot.wim` d'une ISO, sinon WinRE de l'ordinateur) construite avec un seul processeur pendant qu'un programme garde un de ses fichiers ouvert : il doit être nommé, et chaque processus de DISM n'avoir qu'un processeur. Avec `-Esd`, la compression la plus longue. Avec `-Recovery`, WinRE de l'ordinateur mis à jour puis relu. À part. |
| `Test-Languages.ps1` | Compare à DISM les langues lues dans l'édition, dans WinRE et dans boot.wim. Avec l'ISO officielle ou la vôtre, ajoute une langue à toutes ces images et des capacités à l'édition, puis relit avec DISM langues, textes des fonctionnalités déjà présentes, capacités, réglages régionaux et `lang.ini`. Si la source n'a aucun paquet `WinPE-Setup` pour la langue et que le rapport de NTLike dit les textes du programme d'installation introuvables, ces textes ne sont pas comparés : la ligne du rapport reste un échec. Retire ensuite la langue d'origine ; DISM le refuse à une image qui a une installation à finir à son premier démarrage, ce que l'essai dit sans le compter pour un échec. À part. |
| `Test-Compose.ps1` | `ntlike compose`, chaque image relue par DISM. Avant de télécharger l'ISO : composition gardée, relue, refusée faute d'image de départ. Catalogue Microsoft Update : mise à jour cumulative demandée par son numéro KB, numéro inconnu refusé. L'install.wim de l'ISO, seul, est composé en WIM ; sa mise à jour, avec un preset et le numéro KB de son niveau, est tuée au milieu : image précédente intacte, autre construction refusée, même demande qui reprend et la remplace. Puis l'ISO à jour en une demande : install.wim, WinRE, boot.wim et programme d'installation. Redemandées ensemble, aucune n'est refaite. À part ; il télécharge lui-même l'ISO dont il reçoit l'adresse. Une heure et quart et 60 Go libres avec `-Quick`, qui n'intègre pas la mise à jour cumulative ; deux à trois heures et 80 Go sans ; une demi-heure de moins avec `-DiscOnly`, qui n'a que l'ISO. Après `-TimeLimit` minutes, la composition en cours est arrêtée, en échec : le script finit avant la limite du travail. |
| `Test-Drivers.ps1` | Relève le matériel de l'ordinateur, importe les listes de pnputil, Get-PnpDevice et msinfo32, compare le pilote que NTLike prévoit et son rang à ceux de Windows, exporte les pilotes et contrôle leur signature. Avec `-Image`, compare les pilotes de boot.wim et de l'édition à DISM et au registre, puis construit avec les pilotes exportés, un pilote abîmé que DISM doit refuser et un pilote à retirer. À part. |
| `Test-Host.ps1` | `ntlike host` sur la machine d'essai, chaque effet relu sans NTLike : comparer, corriger, refaire les retraits après une fausse mise à jour, changer une fonctionnalité, une application et des langues, réparer de vrais dégâts, installer une petite mise à jour. Avec `-Image` : Windows éteint sur un disque virtuel, démarrage réécrit, preset repris d'après l'image, contrôle d'une mise à niveau. Avec `-Full` : programme de Windows remplacé, puis retrouvé. Ce qui dépend de Windows Update vient après sa réparation ; une tâche qui attend la fin d'une maintenance de Windows et un agent Windows Update muet sont laissés après dix minutes, et ignorés. Trois quarts d'heure ; vingt minutes de plus et 30 Go avec `-Image`, vingt-cinq de plus avec `-Full` ; machine jetable. |
| `Test-Wds.ps1` | Installe un serveur WDS autonome, vérifie les images importées par NTLike, puis remplace celle de démarrage : l'ancienne reste servie si la nouvelle est refusée. |
| `Test-Snapins.ps1` | Installe des snapins produits sur la machine d'essai, comme le client FOG : 32 bits, compte SYSTEM. |
| `Test-ComputerName.ps1` | Nom de l'ordinateur sur de vraies cartes réseau, adresse déposée par FOG, étape en attente rejouée avec ses secrets puis supprimée. Ne renomme pas la machine. Lancé à chaque version par `ci.yml`. |
| `Test-Report.ps1` | Rapport d'un ordinateur réel, comparé avec ce que Windows dit par d'autres commandes ; déposé dans un partage par le compte de l'ordinateur, puis rendu à FOG par chacun de ses clients. Deux minutes ; retire ce qu'il crée. |
| `Test-Import.ps1` | Import de cet ordinateur comparé avec ce que dit Windows, avant, pendant et après l'ajout d'un réglage, d'un service, d'une imprimante et d'un lecteur réseau ; Wi-Fi avec et sans clés, mot de passe chiffré puis relu, versions précédentes, export winget. Ce que Windows refuse, n'a pas (carte Wi-Fi, winget, imprimante) ou change de lui-même pendant l'essai (démarrage d'un service) est ignoré. À part ; trois minutes ; retire ce qu'il ajoute. |
| `Test-Assistant.ps1` | `ntlike mcp` lancé comme le fait un assistant : outils selon les droits, accord demandé, secrets, preset ouvert dans la fenêtre (`-Window`) modifié puis annulé. À part ; ne change rien à l'ordinateur. |
| `Test-SecureBoot.ps1` | `secureboot host` comparé au micrologiciel et au Registre de cet ordinateur, avant que l'image soit téléchargée (`-Image` accepte une adresse https) ; signataire, empreinte et numéro de version (SVN) des chargeurs d'une vraie image comparés avec ce que lit Windows, dans l'ISO, boot.wim et install.wim ; chargeur d'un support changé, une ISO par choix de certificat, dont l'image d'amorçage est comparée aux `efisys*.bin` du support : celle qui attend une touche rendrait la main au micrologiciel comme une ISO refusée, et ses démarrages sont alors ignorés. Avec `-Machine` : Windows est appliqué sur un disque virtuel et démarré dans une machine Hyper-V avec Secure Boot, où l'état est comparé de la même façon, où `secureboot prepare deploy` est suivi de redémarrage en redémarrage et où chaque ISO est démarrée ; avec `-Revoke`, 2011 y est révoqué, son ISO doit être refusée et celle de 2023 démarrer encore. Quand Windows de l'image ne finit pas une étape, le contrôle est ignoré avec la raison que Windows donne, et la révocation doit alors être refusée. À part ; vingt minutes, une heure à une heure et demie avec `-Machine -Revoke`, Hyper-V et 40 Go libres. |
| `Test-Installation.ps1` | Installe l'ISO dans une machine virtuelle Hyper-V sans TPM, sans aucune intervention, puis interroge le poste par PowerShell Direct. Avec `-PowerCut`, le courant est coupé pendant une étape de la phase système. Les fenêtres de la session sont listées pendant que les scripts de NTLike y travaillent, et la carte à adresse fixe est raccordée à la fin. Le disque virtuel produit démarre ensuite sans réseau : la première session doit s'ouvrir quand même. |
| `Test-Disks.ps1` | Règle du disque cible : machine virtuelle à deux disques, support d'origine et fichier de réponses de NTLike. Le bon disque reçoit Windows, l'autre reste identique ; avec une règle ambiguë, rien n'est effacé, et le journal de WinPE le confirme. `-Quick` ne lit que les disques de l'ordinateur et boot.wim. |
| `Test-UsbKey.ps1` | `ntlike usb create` sur des disques virtuels. Avant de télécharger l'ISO : disque vide listé, disque de Windows refusé, petite clé faite d'un dossier. Puis une clé MBR, une FAT32 et NTFS tuée en pleine copie et redemandée, une GPT ; chaque fichier est comparé à l'ISO, l'image découpée relue par DISM. Les clés MBR et FAT32 et NTFS démarrent ensuite dans Hyper-V, avec un disque vide : l'image s'applique au bon disque et la clé ne change pas. Sans `-Quick` : une installation jusqu'à la première session, les autres couples de clé et de micrologiciel, le fichier de réponses sur la clé, une ISO Ubuntu copiée telle quelle. Hyper-V montre la clé comme un disque fixe : ni lecteur amovible, ni micrologiciel d'un vrai PC. À part. |
| `Test-Trial.ps1` | `ntlike trial` sur un vrai Hyper-V. Pendant le téléchargement et la construction, une répétition sans Windows : machine à deux disques lue dans Hyper-V, essai qui s'arrête seul, autre essai tué puis nettoyé. Puis une ISO construite pour l'occasion s'installe sans réseau, avec un second disque que Windows relit ensuite ; si elle n'y parvient pas, un second essai lui donne un réseau. La machine, gardée, est relue sans NTLike : nom, compte, service, jeu retiré, commande, mots de passe. Son disque est essayé avec un preset qui demande autre chose : code 10, deux échecs exactement ; puis `compare`, `show`, `list`, `delete`. Sans `-Quick` : coupure de courant et réinstallation. Deux machines étrangères, dont une au nom trompeur, doivent rester identiques. Une petite heure avec `-Quick`, deux heures sinon ; 50 Go libres. Après `-TimeLimit` minutes, rien de long ne commence et l'essai en cours est arrêté, en échec : le script finit avant la limite du travail, ses journaux et ses écrans restent lisibles. |
| `Test-OtherImages.ps1` | Une image que NTLike télécharge lui-même (`-System`) : Windows 11 ou 10, Windows Server 2025, 2022, 2019 ou 2016. Pour Windows 11, les commandes de la « Première image » du README, lues dans ce fichier. Pour les autres, les mêmes avec un preset fait de ce que l'image contient : retraits de chaque sorte, service, réglage, valeur du registre, pilote de l'ordinateur, nom, compte. Éditions et inventaire sont comparés à DISM et au registre, sur Server Core aussi ; l'ISO est relue : ce qui est demandé est absent ou ajouté, le reste n'a pas bougé, et le rapport de construction dit la même chose. `trial run` l'installe ensuite, et la machine est relue sans NTLike. `-Core` construit et installe Server Core. Une heure ; une heure et demie pour Windows 11 et 10, dont l'image .esd est d'abord convertie. 60 Go libres, 80 pour ces deux-là. |
| `domain/Start-DomainController.ps1` | Démarre un contrôleur de domaine jetable (Samba AD, machine virtuelle Ubuntu) que le poste installé rejoint. |
| `linux/Test-Wsl.ps1` | Installe WSL 2 et la distribution « NTLike » avec `ntlike.exe`, construit des images Linux, dont une par le script PowerShell exporté, en coupe une, exporte, réinstalle sans Internet, puis retire tout. |
| `linux/Test-Wds.ps1` | Fait de WDS un serveur iPXE avec le script de NTLike, lit par TFTP et par IIS ce que les postes liront, puis retire tout et compare avec le départ. |
| `linux/Test-WdsMachines.ps1` | Une machine Hyper-V BIOS et une UEFI démarrent par le réseau sur cet ordinateur, serveur DHCP et WDS : menu de NTLike, avec Secure Boot aussi, puis Windows PE par ce menu. Les images de WDS changent entre-temps. Puis le script du DHCP de Windows Server, et les retraits. |
| `src/Ntlike.Core/Templates/Trials/Find-Secrets.ps1` | Cherche des mots de passe d'essai dans tout un Windows (fichiers, registre, journaux, tâches, secret LSA), sous toutes leurs formes, et dit où ils sont, jamais leur valeur. |
| `Get-VmScreen.ps1` | Photographie l'écran de la machine virtuelle. |
| `Show-Machine.ps1` | Décrit la machine d'essai (place, virtualisation, pilotes). |

## Dans GitHub Actions

Onglet **Actions** > **Essai complet** > **Run workflow**. L'essai n'est jamais lancé automatiquement : il dure une à deux
heures, et les minutes Windows comptent double dans le quota d'un dépôt privé. Avec « Joindre le poste installé à un domaine
d'essai », le poste rejoint `essai.ntlike.test` ; l'essai vérifie son unité d'organisation, le canal sécurisé, les
administrateurs locaux et l'effacement du mot de passe de jonction. L'image est la version d'évaluation de
Windows 11 Entreprise publiée par Microsoft ; le champ « Autre image » accepte l'adresse https d'une autre ISO. La variante
**leger** modifie peu l'image et ne vérifie que l'installation : une heure environ.
Le mode **correctifs** intègre les quatre mises à jour de Windows et Microsoft Defender : deux à trois heures ; **leger** s'en tient à .NET
et à Microsoft Defender : trois quarts d'heure. Le mode **pilotes** lance `Test-Drivers.ps1` : une demi-heure, dix minutes sans image pour la
variante **leger**. Le mode **langues** lance `Test-Languages.ps1` : une heure à deux heures ; une demi-heure au plus pour la variante **leger**,
qui lit les langues de l'image et l'ISO de langues, sans rien ajouter ni retirer.
Le mode **retraits** lance `Test-Protection.ps1`, puis `Test-Resume.ps1`, qui compare ses reprises à l'image du premier : une heure ; vingt minutes
pour la variante **leger**, qui n'en garde que les premières parties.
Le mode **compose** lance `Test-Compose.ps1` : une heure et quart pour la variante **leger** (`-Quick`), sans la mise à jour cumulative (5 Go) ; deux heures ensuite pour la
complète, qui n'a que l'ISO, avec cette mise à jour (`-DiscOnly`), et une demi-heure de plus si la coupure est demandée.
Le mode **convertir** lance `Test-Convert.ps1` : une heure et quart ; un quart d'heure pour la variante **leger** (`-Quick`), qui s'en tient à `boot.wim` : ni image d'installation entière,
ni clé FAT32, ni disque virtuel, ni capture, ni ESD.
Le mode **fenetre** lance `Test-Window.ps1` : une heure et quart ; trois quarts d'heure sans construction pour la variante **leger**. Avec « Télécharger l'image de départ
avec NTLike », sauf pour **leger**, une heure de plus et 60 Go.
Le mode **cle** lance `Test-UsbKey.ps1` : une heure ; trente-cinq minutes pour la variante **leger** (`-Quick`).
Le mode **entretien** lance `Test-Servicing.ps1` : dix minutes sur WinRE de la machine avec la variante `leger`, sinon une demi-heure sur `boot.wim` de l'ISO avec
`-Esd -Recovery`.
Le mode **disques** lance `Test-Disks.ps1`, avec `-Quick` pour la variante **leger**. Le mode **essai** lance `Test-Trial.ps1` : deux heures ; une petite heure,
sans la coupure de courant ni la réinstallation, pour la variante **leger**.
Le mode **images** lance `Test-OtherImages.ps1` sur l'image du champ « l'image à télécharger », une par lancement : une heure, arrêté après deux ;
une heure et demie pour windows11 et windows10, arrêté après deux heures vingt-cinq. Sans « Installer l'image dans une machine virtuelle », il s'arrête à l'ISO relue. La variante ne change rien.
Hyper-V n'ouvre pas de session dans server-2012r2 : NTLike puis le script lisent sa machine éteinte, sur son disque ; le compte, les applications des
utilisateurs et les capacités, que ce Windows n'a pas, sont marqués « ignoré ». En anglais si Microsoft n'a pas de version française.
Le mode **installe** lance `Test-Import.ps1` puis `Test-Host.ps1` : une heure trois quarts, arrêté après trois heures trois quarts ; une heure, arrêté après
deux heures et quart, pour la variante **leger**, sans image à télécharger, Windows éteint, contrôle d'une mise à niveau ni fichiers système. Le mode **secureboot** lance `Test-SecureBoot.ps1` : une heure à une heure et demie ; vingt minutes pour la variante **leger**, sans machine
virtuelle : aucune ISO n'y est démarrée, les certificats de 2023 n'y sont pas demandés et rien n'y est révoqué.

## Sur une machine de test

Dans une console PowerShell ouverte en administrateur :

```powershell
.\tests\EndToEnd\Invoke-FullTest.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\essai -Install -Domain
```

`-Launch afterOobe` se passe de `SetupComplete.cmd`, que Windows ignore avec une clé OEM : la phase système part alors du
second déclencheur. `-Naming demande` fait demander le nom pendant l'installation (champ **nom** dans Actions) : l'essai tape au clavier de
la machine virtuelle un nom refusé, puis `POSTECHOISI`, contrôlé ensuite sur le poste, dans le domaine et dans le rapport. `-PowerCut` éteint la machine pendant une étape de cette phase, puis la rallume : l'étape doit être refaite,
elle seule.

Protections, sur l'image que l'essai vient d'alléger :

```powershell
.\tests\EndToEnd\Test-Protection.ps1 -Program D:\NTLike\ntlike.exe -Image D:\essai\espace\Output\essai.iso -Updates D:\MisesAJour -Capabilities E:\LanguagesAndOptionalFeatures
```

Une ligne par contrôle ; sans `-Updates` ni `-Capabilities`, ce qui en dépend est marqué « ignoré ». Avec `-ExportedScript`, l'image est construite par le
script exporté. `-Quick` ne construit rien : sept minutes.

Construction coupée, abandonnée, puis reprise :

```powershell
.\tests\EndToEnd\Test-Resume.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\reprise
```

Trois quarts d'heure ; une demi-heure avec `-Reference`, le dossier que `Test-Protection.ps1 -Reference` a rempli.

Image composée, coupée et reprise, puis ISO à jour en une demande :

```powershell
.\tests\EndToEnd\Test-Compose.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\composition
```

Clés USB d'installation, sans clé USB (`-Image` accepte une adresse https) :

```powershell
.\tests\EndToEnd\Test-UsbKey.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\cle -Quick
```

Une image téléchargée par NTLike, modifiée puis installée ; avec `-Image`, une ISO déjà sur le disque :

```powershell
.\tests\EndToEnd\Test-OtherImages.ps1 -Program D:\NTLike\ntlike.exe -System server-2025 -WorkDirectory D:\images
```

Mises à jour, avec la dernière de .NET (100 Mo) prise dans le catalogue :

```powershell
.\tests\EndToEnd\Test-Updates.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -Download dotNet -Defender
```

`-Download dotNet, setupDynamicUpdate, safeOS, cumulative` : 5 Go à télécharger, deux heures de plus, 70 Go libres. `-RunResetBase` nettoie
vraiment l'ordinateur d'essai : machine jetable. Les dernières parties ne commencent pas si elles dépassent `-TimeLimit` (200 minutes).

Langues et fonctionnalités à la demande, 40 Go libres (`-Source` : dossier ou ISO déjà sur le disque ; `-Quick` lit l'image et les fichiers de
langue, sans rien construire) :

```powershell
.\tests\EndToEnd\Test-Languages.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -Download -Language de-DE
```

Pilotes, de préférence sur un ordinateur physique (20 Go libres ; sans `-Image`, l'ordinateur seul) :

```powershell
.\tests\EndToEnd\Test-Drivers.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\pilotes
```

`-Install`, `-Domain` et `-Wds` configurent la machine (Hyper-V, DHCP, NAT, rôle WDS) : utilisez une machine jetable. Sans ces
options, seul le dossier de travail est modifié.

## Images Linux

```powershell
.\tests\EndToEnd\linux\Test-Wsl.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\ubuntu-26.04.1-live-server-amd64.iso
```

Une ligne par contrôle ; le code de sortie est le nombre d'échecs, ou 3010 si Windows doit redémarrer pour finir d'installer WSL : relancez alors le
script. Sans `-Image`, l'image est téléchargée (3 Go). La distribution « NTLike » de l'ordinateur n'est refaite qu'avec `-Force`.

Dans GitHub Actions, c'est le mode **linux** de l'essai complet ; la variante **leger** correspond à `-Quick`.

## Démarrage réseau avec Windows Server

```powershell
.\tests\EndToEnd\linux\Test-Wds.ps1 -Program D:\NTLike\ntlike.exe -Keep
.\tests\EndToEnd\linux\Test-WdsMachines.ps1 -Program D:\NTLike\ntlike.exe
```

Windows Server jetable, en administrateur. Le premier dure dix minutes, dont quatre pour installer le rôle WDS, qu'il retire ensuite s'il l'a installé, sauf
avec `-Keep` ; les programmes iPXE viennent des versions que FOG publie, et wimboot de son auteur. Le second, vingt minutes, demande Hyper-V : il installe le
serveur DHCP et fait ses images de démarrage du Windows RE de l'ordinateur, ou du `boot.wim` de `-Image`. Windows PE, une fois démarré, appelle un témoin web ;
le journal de WDS dit ce que chaque machine demande. Redémarrer entre les deux :
IIS, retiré par le premier, attend ce redémarrage, et le rôle DHCP s'installerait sans ses outils. Dans GitHub Actions, c'est le mode **pxe**, un ordinateur pour
chacun ; la variante **leger** ne joue que le second.

`linux/wds/essai.sh` fait démarrer des postes virtuels sur un serveur WDS simulé : voir [linux/wds/README.md](linux/wds/README.md).

## Serveur FOG jetable

`fog/start-fog.sh` démarre l'interface web et l'API d'un vrai serveur FOG (ni DHCP, ni TFTP, ni NFS), à l'écoute de
127.0.0.1 seulement, avec sa propre autorité de certification et un nœud de stockage joignable par SSH. Les tests
`FogLiveServerTests` y essaient les trois modes d'authentification, l'épinglage du certificat, les images, les hôtes, les
tâches, les groupes, le menu iPXE et l'envoi de snapins. Sans serveur décrit par les variables `NTLIKE_FOG_*`, ils sont ignorés.

```bash
git clone --depth 1 --branch 1.8.1.30 https://github.com/FOGProject/fogproject /tmp/fogproject
sudo tests/EndToEnd/fog/start-fog.sh /tmp/fogproject /tmp/fog-server
set -a; . /tmp/fog-server/fog.env; set +a
dotnet test tests/Ntlike.Core.Tests --filter "FullyQualifiedName~FogLiveServerTests"
sudo tests/EndToEnd/fog/stop-fog.sh /tmp/fog-server
```

Le script installe des identifiants et un compte local : utilisez une machine jetable, jamais votre serveur FOG. Dans
GitHub Actions, c'est le mode **fog** de l'essai complet (quelques minutes de machine Linux).

## Démarrage réseau

`fog/pxe/essai.sh` fait démarrer par le réseau des postes virtuels, dans un réseau isolé, avec les fichiers écrits par NTLike :
voir [fog/pxe/README.md](fog/pxe/README.md). Environ 15 minutes, jamais dans GitHub Actions.
