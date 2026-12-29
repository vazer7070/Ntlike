# Images Linux : conception

Une image Linux s'ouvre, se télécharge, se modifie, se construit et se déploie dans la même application que celles de Windows, avec les mêmes
gestes. Le système choisi (`preset.system`) décide des pages, des options et des étapes ; le reste est commun : aperçu, simulation, journal, export en
script, tâches, secrets, FOG, PXE, ligne de commande.

Options : [presets-linux.md](../presets-linux.md). Recherches et essais : `research/linux-*.md`.

## 1. Mots

| Mot | Sens |
|---|---|
| image | fichier ouvert : ISO, squashfs, archive, disque |
| variante | système que l'image sait installer (« Ubuntu Server (minimized) ») : l'équivalent d'une édition de Windows |
| couche | squashfs ou erofs de l'image ; une variante est une pile de couches, une langue une couche de plus |
| cible (`LinuxTarget`) | système modifié : variante, variante + langue, ou session live. Les modules sont planifiés une fois par cible |
| étape (`LinuxStep`) | modification décrite par un module, sans savoir où elle s'exécutera |
| moment (`LinuxMoment`) | `Image` : à la construction ; `Install` : à la fin de l'installation, disques en place ; `FirstBoot` : au premier démarrage de chaque poste |
| charge (`LinuxPayload`) | étapes réunies dans un dossier autonome, lancé par `run.sh` sans NTLike |
| hôte (`ILinuxHost`) | système Linux qui construit : distribution WSL 2 « NTLike », machine locale, machine jointe par SSH |

Un installeur sans système racine (Debian, Anaconda, YaST, Agama) a une seule cible, `system` : ses étapes `Image` s'exécutent à la fin de
l'installation, depuis une charge placée sur le support.

## 2. Du preset au plan

```
Preset ─► PlanBuilder.Build ─► LinuxPlanBuilder
             PresetValidator ─► LinuxModule.Check           contrôle des options, sans lire l'image
             LinuxModules.All ─► PlanMedia (une fois)        fichiers du support, entrées de menu, paramètres du noyau
                             └► Plan (par cible)            LinuxStep, triées par LinuxStage puis par ordre des modules
             LinuxMedia.For(kind).Plan(context, work)       où s'exécutent les étapes, comment l'image est refaite
             PxePlanner, FogPublishPlanner                  communs aux deux systèmes
```

- Un module = une section de `linux`, une classe d'options (`LinuxXxxOptions`), une classe `LinuxXxxModule` dans `Linux/<Dossier>/`, un préfixe de codes.
- Un module ne lit ni l'image ni le disque : tout vient des options et de `LinuxImageInfo`. Ce qui dépend du contenu réel (paquet présent ou non) est décidé par
  l'étape elle-même.
- Une image a **deux représentations** à connaître : `LinuxImageInfo` (ce que le plan sait d'elle, lu une fois à l'ouverture) et `ILinuxRoot` (son
  contenu, lu à la demande par les pages et la ligne de commande : paquets, services, fichiers).
- Les textes du support (`boot/grub/grub.cfg`, `isolinux/*.cfg`, `casper/install-sources.yaml`, réponses) sont calculés en C# au moment du plan, à partir de
  `LinuxImageInfo.Texts` ; bash ne fait que ce qui exige l'administrateur.

| Section | Dossier, classes | Codes | Page |
|---|---|---|---|
| `image` | `Images` | `NTL-LIMG` | Source |
| `repositories` | `Packages` | `NTL-LREP` | Dépôts |
| `registration` | `Registration` | `NTL-LSUB` | Dépôts |
| `packages` | `Packages` | `NTL-LPKG` | Paquets |
| `snaps`, `flatpaks` | `Packages` | `NTL-LSNP`, `NTL-LFLT` | Paquets |
| `kernel` | `Kernel` | `NTL-LKRN` | Noyau et pilotes |
| `identity` | `Identity` | `NTL-LSYS` | Système |
| `settings` | `Settings` | `NTL-LSET` | Réglages |
| `services` | `Services` | `NTL-LSVC` | Services |
| `network`, `security` | `Network`, `Security` | `NTL-LNET`, `NTL-LSEC` | Réseau et sécurité |
| `boot` | `Boot` | `NTL-LBOO` | Bureau, Réseau et sécurité (mot de passe) |
| `desktop` | `Desktop` | `NTL-LDSK` | Bureau |
| `files` | `Files` | `NTL-LFIC` | Fichiers |
| `domain` | `Domain` | `NTL-LDOM` | Domaine |
| `printers`, `shares` | `Devices` | `NTL-LDEV` | Bureau, Réseau et sécurité |
| `software` | `Software` | `NTL-LSOF` | Logiciels |
| `scripts` | `Scripts` | `NTL-LSCR` | Scripts |
| `install` | `Install` | `NTL-LINS` | Installation |
| `media` | `Media` | `NTL-LMED` | Support |
| `output` | `Output` | `NTL-LOUT` | Sortie |
| — | `Hosts` | `NTL-LHST` | Espace de travail |
| — | `Planning` | `NTL-LIN` | Source |

Codes : à partir de 101 pour le validateur (`Check`), de 001 pour la planification et l'exécution.

## 3. Une étape

```csharp
yield return new LinuxStep
{
    Name = "packages-remove",             // identifiant d'étape et nom de fichier
    Title = "Retrait de 3 paquets",       // montré à l'utilisateur
    Stage = LinuxStage.Remove,            // place dans le moment
    Lines = options.Remove,               // aperçu
    Body = "ntl_packages_remove \"$@\"",  // appel d'une fonction de Templates/Linux/common
    Arguments = options.Remove,
};
```

- **Elle s'exécute toujours dans le système qu'elle modifie** : dans l'image ouverte (chroot), dans le système fraîchement installé, ou sur le poste. Les chemins
  sont donc ceux du système, sans préfixe. Une seule écriture sert aux trois.
- Le corps est court : il appelle des fonctions de `Templates/Linux/common/<sujet>.sh`. Les données passent par `Arguments` ou `LinuxShell.Quote`, jamais par
  une concaténation. Les fichiers de l'ordinateur passent par `Inputs`, les secrets par `Secrets` (entrée standard, `ntl_secrets` en fait des variables).
- Un chemin de l'ordinateur passe par `context.HostPath` : jetons remplacés, chemin relatif pris dans le dossier du preset. Une propriété qui en contient un
  a sa ligne dans `PresetValidator.LinuxPaths.cs` (`NTL-PRESET-026` à `028`).
- Une étape réussit deux fois de suite (idempotente) et ne suppose pas de réseau, sauf `NeedsNetwork`.
- `LinuxStage.BasePackages` passe après la remise en ordre : une étape placée là ne compte plus sur aucun outil du système, pas même son gestionnaire de paquets.
- `set -euo pipefail` est actif. Une fonction qui ne trouve pas sa cible appelle `ntl_warn` et continue ; une demande impossible à satisfaire appelle `ntl_fail`.

| Variable | Contenu |
|---|---|
| `NTL_FAMILY` | `debian`, `redhat`, `suse`, `arch` : outils de paquets du système |
| `NTL_ID`, `NTL_VERSION`, `NTL_CODENAME` | `ID`, `VERSION_ID`, `VERSION_CODENAME` d'os-release |
| `NTL_MOMENT` | `image`, `install`, `firstboot`, `snapin` |
| `NTL_DIR/inputs/NOM` | fichiers de l'ordinateur |
| `NTL_OUT` | moment `image` : résultats pour la suite de la construction ; `NTL_OUT/media/CHEMIN` rejoint l'ISO au même chemin |

| Fonction de base | Effet |
|---|---|
| `ntl_progress N`, `ntl_warn TEXTE`, `ntl_fail TEXTE` | progression, avertissement du résultat, arrêt de l'étape |
| `ntl_write CHEMIN DROITS CONTENU`, `ntl_copy ENTRÉE CHEMIN` | fichiers |
| `ntl_value FICHIER SECTION CLÉ [LIGNE]`, `ntl_vendor FICHIER` | change une clé sans toucher au reste ; copie d'abord `/usr/etc/X` dans `/etc/X` s'il y manque (openSUSE) |
| `ntl_first_boot_enable` | active les étapes du premier démarrage |

## 4. Fonctions bash

- `Templates/Linux/common/*.sh` : fonctions des étapes, réunies dans `common.sh`, un fichier par équipe. `Templates/Linux/host/*.sh` : fonctions de la machine qui
  construit (`host.sh`) : racine, couches, ISO, disques. Aucune équipe ne modifie le fichier d'une autre.
- Noms : `ntl_<sujet>_<verbe>`, identifiants en anglais, commentaires et messages en français. Contrôle : `shellcheck -s bash` sans remarque.
- Le système modifié peut être très réduit : bash, coreutils, grep, sed, awk. Ni python, ni perl, ni jq, ni curl sans vérifier leur présence.
- Le même texte de script sert dans la session, dans le script exporté et dans la charge : ne rien écrire qui n'existe que dans l'un des trois.

## 5. La machine qui construit

`Templates/Linux/session.sh` tient une session par plan : un espace de montage et de processus privé, piloté par son entrée standard. Montages et processus
disparaissent avec elle, même tuée. Les boucles et les volumes LUKS (`ntlike-*`), eux, sont ceux du noyau : `loops.sh`, inclus dans `session.sh` et `export.sh`
(`@@LOOPS@@`), libère à chaque fin ceux qui sont sous leur dossier, et eux seuls. La même session sert sous WSL 2, en local et par SSH ; seul le programme qui la lance change. Son
protocole (mots et marques en anglais) est décrit au début du fichier ; les étapes n'en connaissent que `ntl_progress`, `ntl_warn` et `ntl_fail`.

- Racine ouverte (`ntl_enter_root`) : `/dev` sans aucun disque de la machine, `/run` en mémoire, aucun service démarré (`policy-rc.d`), listes et paquets d'apt
  dans un cache hors de l'image (`NTL_CACHE`).
- Fichiers prêtés (`ntl_lend_files`) : le temps de chaque étape, `/etc/resolv.conf` est une copie de celui de la machine, jamais un montage. Celui de l'image
  (fichier, lien ou absence) revient ensuite, sauf si l'étape l'a changé ou retiré : son résultat reste. Les étapes de `LinuxStage.Files` voient toujours les
  fichiers de l'image (`UsesImageFiles`), donc sans noms de domaine.
- Domaine en « .local » sans serveur DNS choisi (`ntl_network_local`) : systemd-resolved ne demande pas ces noms aux serveurs reçus par les cartes.
  `/etc/resolv.conf` mène alors à `/run/systemd/resolve/resolv.conf`, à la construction, à l'installation et au premier démarrage.
- Entrées (`ntl_input`) : démontées à la fin de l'étape ; un nom peut resservir. Un nom d'étape n'a que des lettres, des chiffres, « - », « . » et « _ »
  (`LinuxShell.Slug`) ; tout autre texte lu dans une image passe par `LinuxShell.Quote`.
- Dossier de travail (`LinuxHostSettings.WorkFolder`) : toujours nommé « ntlike », dans celui qui est choisi s'il a un autre nom. Une seule construction à la fois
  s'en sert, script exporté compris (verrou). Le ménage ne retire que `session-n` et 12 chiffres hexadécimaux, `export.` et un numéro, et `cache`.
- Fin d'une session : l'espace de noms rend « bye », puis le script efface son dossier de travail, plusieurs Go pour un poste de bureau. `StopTimeout` (20 s) ne
  borne que l'attente de « bye » ; l'effacement va à son terme (`CleanAsync`, 10 minutes au plus), sinon le dossier reste jusqu'à la session suivante.
- Couches (`ntl_open_layers`) : lues dans l'ISO à leur position, sans extraction ; un overlay reçoit les changements ; à la fermeture, les traces du travail sont
  effacées **dans la couche** et non dans la racine, où elles deviendraient des retraits.
- ISO (`ntl_build_iso`) : refaite par xorriso à partir de l'original (fichier ou dossier extrait), avec les seuls fichiers changés ; démarrage repris à
  l'identique. Elle porte un nom provisoire jusqu'à `ntl_deliver_iso`, qui la contrôle (démarrage, sommes, systèmes, menus, dépôt) puis lui donne le sien.
- Place : `LayeredMedia.Space` l'estime d'après le plan ; `OpenLinuxSessionAction` la compare à celle qui reste. Rien n'est extrait en entier.
- Sous Windows : l'ISO source et les résultats restent sur les disques de Windows (`/mnt/c`), tout le reste vit dans la distribution.

Trois systèmes derrière `ILinuxHost` : `WslLinuxHost` (distribution « NTLike »), `LocalLinuxHost`, `SshLinuxHost`. `LinuxHostSelector` rend celui que désignent les
réglages (`LinuxHostSettings`, propriété `linux` de `%APPDATA%\NTLike\settings.json`), relus à chaque usage ; `ILinuxHostManager` l'installe, le répare, le vide
et le retire. La fenêtre (`LinuxHostViewModel`) et `ntlike linux` n'appellent que lui.

- État (`LinuxHostState`) : une phrase et une action (`LinuxHostStates`), relus sur la machine après chaque opération, jamais déduits d'un code de sortie.
- Programmes : une seule liste, `LinuxTools.Packages`. La changer change `LinuxTools.Stamp` : les distributions installées sont alors à mettre à jour.
- Droits : seule l'installation du paquet et des composants de WSL demande l'élévation (`IWslMachine.RunElevatedAsync`).
- SSH : clé de la machine épinglée ; image envoyée une fois, reprise si l'envoi est coupé ; une liaison sans réponse depuis 90 s est perdue ; jamais de signal à une
  commande qui vient de finir (OpenSSH couperait la liaison). Le mot de passe est demandé sur le fil de l'interface (`DispatchedSecretResolver`).

## 6. Types d'images

`LinuxMedia` : une classe par famille de supports, dans `Linux/Media/`. `LayeredMedia` ouvre chaque cible, exécute ses étapes, paquète la couche des
modifications, puis `Rebuild` refait l'image. Un installeur reçoit la charge et les réponses sur son support, qu'il lit à la fin de l'installation.

| Classe | Images | Changement du système installé |
|---|---|---|
| `CasperMedia` | Ubuntu et dérivées | une couche ajoutée par cible, nommée dans le catalogue ; `filesystem.squashfs` refait pour les anciennes |
| `DebianLiveMedia` | Debian live et dérivées | `live/filesystem.squashfs` |
| `FedoraLiveMedia` | Fedora live et dérivées | `LiveOS/squashfs.img` |
| `ArchisoMedia` | Arch et dérivées | `airootfs` |
| `RootMedia`, `DiskMedia` | archive, squashfs seul, distribution WSL ; disque | sur place |
| `DebianInstallerMedia`, `AnacondaMedia`, `SuseMedia` | installeurs | charge à la fin de l'installation |

**Supports live.** `LiveMedia` réunit ce que Casper et Debian live ont en commun : dépôt du support, initramfs, commandes au démarrage, noyau, ISO. Un
`Arrangement` dit quels systèmes ouvrir (`Jobs`), les étapes avant (`First`) et après (`Last`), les fichiers à écrire, les chemins sans objet et le script final.
- Catalogue d'Ubuntu (`casper/install-sources.yaml`) : `InstallSources` le lit et ne change que les lignes concernées. Les tailles, connues une fois les
  couches faites, y sont mises par `ntl_casper_sizes` (`ntl-size:SYSTÈME`), et `kernel: default:` nomme le noyau resté dans les systèmes quand un retrait
  (en-têtes, microprogrammes) a emporté `linux-generic` : l'installeur le reprendrait sur le réseau, ou s'arrêterait sans lui.
- Ubuntu Desktop 24.04 et les images plus anciennes n'ont pas de noyau dans leurs systèmes : l'installeur le pose, avec ce qu'il demande et recommande.
  Les systèmes installés par ubiquity en ont les modules seuls : `ntl_disk_live_kernel` donne à un disque produit le fichier du support.
  `ntl_packages_remember` note les paquets de l'image finie, et l'étape « packages-remove-again » retire à la fin de l'installation ceux qui sont revenus.
  Sans réponses écrites par NTLike, `ntl_media_kernel` donne à l'installeur le noyau choisi par le preset.
- Une couche ajoutée porte le nom de sa couche du dessous suivi de `.ntlike` : casper déduit l'empilement de ces noms. Celle de la session live est choisie par
  le paramètre `layerfs-path` des menus.
- Noyau et initramfs du support changent sur place : les chemins qu'un serveur PXE ou FOG emploie restent valables.
- Fichiers ajoutés à l'initramfs (`ntl_initrd_place`) : l'archive suit les liens de l'initrd du support (`lib` → `usr/lib`), qu'un dossier du même nom
  remplacerait, et un script de `scripts/<étape>/` est inscrit dans une copie du fichier `ORDER` de l'image, sans quoi il ne s'exécuterait pas.
- Le résultat ne remplace jamais la source : `LinuxPlanBuilder` compare chaque chemin de `LinuxMedia.Outputs` (`NTL-ISO-006`), et `ntl_keep_source` suit les
  liens au moment d'écrire. Une nouvelle sortie doit être dans `Outputs` et appeler `ntl_keep_source`.
- Dépôt du support (`pool.sh`) : l'image modifiée a une autre clé que celle d'Ubuntu. Les index sont signés d'une clé faite pour la construction, dont seule la
  partie publique rejoint les systèmes ; la clé privée reste en mémoire, dans un dossier au chemin court de `/tmp`, et disparaît après la signature.
- Commandes au démarrage : une unité systemd posée dans la session live exécute `/ntlike/live-start.sh` du support ; Debian live : un hook de live-config,
  `live/config-hooks/0900-ntlike`.
- `linux.output.compact` : les fichiers qu'une couche ajoutée cache à tous les systèmes gardés sortent des couches du dessous, refaites.
- Utilisateur de la session live : casper, live-config et ubiquity passent par `is_system_user` de user-setup, qui répond « déjà fait » dès que l'image a un
  compte ordinaire, et par un numéro fixe (999 ou 1000). `ntl_identity_live`, à la fermeture de chaque système, change cette fonction ; sans elle, ni session
  live ni installeur.

**Compte de l'installeur.** `LinuxAccounts.OfInstaller` : le premier compte ordinaire, que les réponses donnent et qu'une étape complète après
l'installation (`ntl_identity_plain` lui ôte les droits que l'installeur donne toujours au premier compte). Subiquity, l'installeur de Debian et ubiquity
s'arrêtent sur certains noms (`InstallerNames` : « admin », un point, un groupe qui existe déjà) : le compte est alors créé dans l'image comme les autres et
les réponses n'en donnent aucun, sauf dans un fichier de réponses donné seul.

**Page « Support ».** `LinuxMediaContents` lit la table de l'ISO ; `LinuxMediaRules` applique `linux.media.remove` comme `ntl_iso_plan` : une ligne vise un
chemin et ce qu'il contient, « * » traverse les dossiers, « ! » l'emporte toujours. Changer l'un change l'autre. `LinuxMediaModule.Destinations` donne à l'arbre et au plan la place des copies : un fichier
au nom d'un dossier du support va dans ce dossier. Un fichier absent de l'ordinateur est une erreur du plan, `NTL-LMED-006`.

**Menus de démarrage.** `LinuxBootMenus` lit et change les menus d'après `LinuxImageInfo.Texts` : GRUB (`grub.cfg`, `loopback.cfg`) et isolinux ou syslinux avec
leurs fichiers inclus ; tous les menus d'un support reçoivent les mêmes changements, et le texte qui ne change pas reste au caractère près.
`Read` donne les entrées, `Main` celle que suit un démarrage par le réseau, `Apply` les fichiers changés d'après `LinuxMediaContent` et `linux.media`.
- Une entrée ajoutée (`LinuxBootEntry`) est une copie de l'entrée principale, placée en tête ; `Parameters`, `Without`, `Kernel`, `Initrd` et `Initrds` disent ce
  qui change. Sans `IsDefault`, le choix d'origine reste celui de l'image.
- Un paramètre du support s'écrit avant « --- », un paramètre du système installé après (images Casper et installeur Debian seulement) ; « clé=valeur » remplace la
  même clé, sauf `console`, `ip` et les autres clés qui se répètent.
- Une entrée par défaut dans un menu qui attendait sans fin démarre après 10 secondes.
- `md5sum.txt` est remis à jour par `ntl_build_iso`.
- systemd-boot (`SystemdBootMenu`) : une entrée par fichier de `loader/entries` ; `loader.conf` donne le choix par défaut.
- Copie d'un menu dans la partition EFI de l'ISO (`images/efiboot.img`, archiso) : `ntl_efi_menus` (`host/efi.sh`) la change dans l'image FAT, agrandie s'il le faut.

**Fedora, Red Hat, openSUSE, Arch.**
- Étiquette du volume : dracut et Anaconda cherchent le support par elle. La changer (`MediaLabel`) change les menus, `.treeinfo` et la partition EFI ; Agama
  l'a dans son initrd, Arch cherche un fichier `boot/<date>.uuid`. Une image extraite l'a perdue : `FolderMedia` la lit dans les menus, et `ntl_iso_boot_other`
  refait la partition EFI et le démarrage.
- `AnacondaMedia`, `SuseMedia` : `ntlike/auto.ks`, `auto.json` ou `auto.xml`, la charge `ntlike/run.sh`, et une entrée de menu qui les nomme. `install/media.sh` retrouve le
  support de l'installeur monté, démonté ou servi par le réseau (`ntlike/.list`), puis lance `install.sh` dans le système installé.
- Disques : `storage.sh` choisit et prépare sur le poste. Kickstart : `%pre` écrit la partie `part`. Agama : `inst.script` complète le profil avant `inst.auto`.
  AutoYaST : `pre-scripts` écrit `modified.xml`. archinstall : NTLike partitionne et monte, archinstall installe dans `/mnt` (`pre_mounted_config`).
  `ntl_storage_clear` vide un ancien RAID avant de l'arrêter ; `ntl_storage_group` prend un autre nom si un disque non choisi porte déjà ce groupe LVM.
- Chargeur de démarrage sur un autre disque : Anaconda exige que ce disque soit permis (`ignoredisk`) et porte `biosboot` ou, en UEFI, la partition EFI ; `%pre` les y met sans
  l'ajouter à `clearpart`. Agama : un `drive` de plus, `boot-disk`, sans rien à supprimer. AutoYaST : `boot_custom`.
- SUSE Linux Enterprise 15 : le noyau et le système de base sont dans `Module-Basesystem`. `add_on_products` le prend à la source d'installation (`relurl://`), support, PXE ou miroir.
- AutoYaST : `second_stage` est coupé, donc tout ce que YaST remet à cette étape (`do_online_update`, `final_reboot`) se fait dans les `chroot-scripts`. Le dernier,
  `ntlike-end.sh`, retire les copies du profil et attend une touche si `end` le demande.
- archinstall n'active aucun écran de connexion de lui-même et s'arrête sur un nom qu'il ignore : `greeter` n'a que des noms connus de toutes ses versions depuis 3.0.9.
  Il attend l'heure du réseau sans fin : `ntl_arch_time` l'attend une minute, puis lui passe `--skip-ntp`. Il ne connaît que les claviers de la console :
  `ntl_arch_keyboard` écrit celui que donne `ntl_identity_keymap`, que l'initramfs copie pour la phrase de passe du disque.
- Dépôt du support (`rpm.sh`, `RpmMediaPool`) : `ntlike/repo`, paquets et dépendances pris par `dnf` dans un système vide de la même version, index de `createrepo_c`.
- `LiveRootMedia` (`FedoraLiveMedia`, `ArchisoMedia`) : le système entier est refait dans sa forme (squashfs, erofs, ext4 dans un squashfs) par
  `ntl_live_pack` ; son noyau et son initrd (dracut, mkinitcpio) suivent ceux du système (`ntl_live_kernel`) ; la somme et la signature d'archiso sont refaites ou retirées.
- SELinux : `ntl_labels` étiquette avec la règle de l'image (`setfiles`) tout le système. Dans un overlay, `setfiles` saute les fichiers sans rien dire : ils lui sont nommés un à un. C'est la dernière
  chose faite dans une session live, un disque, une archive et un système installé. Sans `setfiles`, `/.autorelabel` ; pas pour une session live, qui l'exécuterait à chaque
  démarrage.
- Somme inscrite dans l'ISO (`implantisomd5`), que contrôle « Test this media » : refaite par `ntl_media_sum`.
- Installeur de la session live (`ntl_live_install`) : un `post-scripts/*.ks` d'Anaconda, ou un `shellprocess` de Calamares avant le dernier « umount ».

**Réponses de l'installeur.** Un `LinuxAnswerWriter` par format, une installation par `LinuxAnswers` (la principale, puis les profils).
- `LinuxStorage.Of(options, installeur)` est le seul calcul des volumes : fichiers de réponses, contrôles et barre du disque le suivent. Avec une phrase de passe,
  un volume nouveau est toujours chiffré (`IsEncrypted`) : dans son propre conteneur, ou dans le groupe LVM chez partman, qui ne sait pas faire autrement.
- `Check` est appelé pour chaque installation dont NTLike écrit les réponses ; un profil ne montre que ce que la principale n'a pas.
- `extra` : les commandes et les scripts s'ajoutent à ceux de NTLike, une autre clé remplace la sienne (`AutoinstallWriter.Merge`, `PreseedText.Commands`,
  `AnswerJson.Merge`, `AutoYastWriter.AddScripts`).
- `PlanMedia` relit chaque fichier (`Validate`, `NTL-LINS-002`) : une erreur si NTLike l'a écrit, un avertissement si c'est celui de l'utilisateur.
- `NTL-LINS-003` nomme les étapes de fin d'installation dont les secrets restent sur le support, et les scripts de première session dont l'image garde le secret (`LinuxStep.SecretNames`) ; `NTL-PXE-131` la remplace quand l'image est servie par le réseau.
- Agama n'installe rien pour un fuseau, une langue ou un clavier qu'il ignore : `AgamaRegion` écrit ceux qu'il connaît (« UTC », « fr_FR.UTF-8 », la première
  disposition), `ntl_profile_region` contrôle les deux derniers dans la session live, et l'étape « Nom, langue et heure » remet les valeurs du preset.
- Les installeurs d'Ubuntu et de Debian s'arrêtent sur un clavier ou un fuseau hors de leur liste : `LinuxKeyboardNames` et `LinuxTimeZoneNames` leur donnent le
  plus proche, et une commande de fin ou l'étape « Nom, langue et heure » remet la valeur du preset.
- Le disque se trouve sur le poste, jamais celui qui porte le support : `LinuxDiskShell.Words` donne la règle à `storage.py` (clé `storage.ntlike`, que Subiquity
  ignore), à `disks.sh` et à `PreseedStorage.Command`. Un chemin exact est écrit tel quel.
- ZFS par Subiquity : sur un disque seul, sa disposition `zfs` sans rien d'autre ; ailleurs, `AutoinstallStorage` écrit ses volumes `bpool` et `rpool`
  (« guided_zfs ») sur des partitions. `/boot` est toujours en ZFS : le GRUB d'Ubuntu ne trouve pas le noyau autrement. `ZfsListCommand` donne à systemd la
  liste des volumes : sans elle, ils sont montés les derniers et cachent `/boot/efi` et le journal du système.
- RAID redondant sous Ubuntu (`LinuxStorage.IsRedundant`) : le système démarre sans un de ses disques. `raid1` et ZFS : une partition par disque, puis `zpool attach`
  (`storage.py --mirror`, en fin d'installation : curtin ne connaît pas les miroirs ZFS) ; chaque autre volume a son RAID. `/boot/efi` reçoit `nofail`. dracut (Ubuntu
  25.10 et suivants) attend sans limite tout ce qui était monté à la génération, donc la partition EFI du disque perdu : `hostonly_cmdline="no"`, et `rd.auto=1` pour
  que les RAID s'assemblent encore, avec `rd.luks.uuid` pour n'ouvrir que les volumes chiffrés du système. ZFS sur un RAID (`raid5`, `raid6`, `raid10`, chiffré) : `rd.md.uuid`, et `zfs-import-cache.service` après `dracut-initqueue.service`,
  car un RAID incomplet ne démarre qu'aux deux tiers de `rd.retry`. Un échec est noté dans `/var/log/ntlike/install/mirror.log` et montré à la connexion.
- RAID redondant avec les autres installeurs : `LinuxBootScripts`, étape « boot-raid », `common/raid.sh`. Elle trouve seule ses disques : ceux des RAID qui
  portent « / », `/boot` ou la partition EFI. Un autre RAID du poste, système ou données, n'est jamais touché ; `ntlike-efi.service` suit la même règle.
  - Partition EFI par disque (Debian, SUSE) : celle qui est montée est copiée sur les autres. `ntlike-efi.service`, après le montage, refait la copie à chaque démarrage et à
    chaque arrêt : les paquets de GRUB et de shim n'écrivent que sur la partition montée. Un disque remplacé (`sgdisk -R`) est donc rempli au démarrage suivant ; le
    service ne formate qu'une partition vide, et avertit devant un contenu inconnu.
    Quand son disque manque, le service donne à `fstab` la partition d'un autre disque et la monte. Un même identifiant FAT partout éviterait ce changement, mais udev
    déplace alors le lien `by-uuid` d'une partition à l'autre pendant qu'elle est montée. Elle reçoit `nofail`, après les options du
    preset s'il en donne (`LinuxStorage.MountOptions` : `late_command` les écrit après les étapes du support) ; en BIOS aussi, car les profils de SUSE la montent toujours.
  - Partition EFI en RAID 1 (Anaconda, archinstall) : rien à copier ; ses membres prennent le type « EFI ». `grub-install` d'Arch reçoit `--no-nvram` : il s'arrête
    quand il doit nommer un RAID au micrologiciel.
  - Une entrée de démarrage par disque, après celles qui existent, sans le nom de la distribution : `grub-install` efface toutes les entrées qui le portent.
    Une réinstallation retire celles de NTLike dont la partition n'est plus sur aucun disque.
  - dracut réglé par `hostonly_cmdline="yes"` (openSUSE, SUSE) attend les volumes du poste : même `60-ntlike-raid.conf` qu'Ubuntu. Fedora et Red Hat ont déjà « no ».
  - Arch : `mdadm_udev` n'a pas `mdadm-last-resort@`, sans qui un RAID incomplet ne démarre pas ; `ntlike-raid` l'ajoute à l'initramfs.
  - SUSE en BIOS : `grub2-install` sur chaque disque, noté dans `/etc/default/grub_installdevice`. Les profils créent les partitions de démarrage sur chaque disque
    (`LinuxStorage.EachBoot`).
  - YaST lance les scripts `chrooted=false`, donc les étapes du support, avant d'écrire le chargeur : son profil porte `ntlike-boot.sh`, remis à
    `bash` : l'interpréteur `shell` de YaST est `/bin/sh`, et le bash 4.4 de SUSE 15 n'y lit pas « <( ». Un fichier de réponses donné
    seul le porte aussi, quel que soit l'installeur.
- Anaconda s'arrête si son chargeur ne lit ni `/boot` ni « / » : `LinuxStorage.Of` ajoute alors `/boot` (LVM, RAID autre que 1, F2FS ; btrfs sur Red Hat).
- Preseed et ubiquity : les commandes tiennent sur une ligne (`PreseedText.Command` protège commentaires, « & » et sauts de ligne). partman n'écrit que les options de
  montage de ses listes : une commande de fin les met toutes dans `fstab`.
- Nom propre à un profil : le modèle voyage dans `NTL_HOST` jusqu'à `run.sh`, qui calcule le nom avant les étapes ; `/var/lib/ntlike/host` le garde pour le premier démarrage.

**Sorties d'un système.** `LinuxRootOutputs.Plan` prend une racine ouverte (couches, archive ou disque) et ajoute disques, archives et distribution WSL.
- La racine à livrer est une vue par-dessus le système ouvert : préparation générale, noyau et GRUB n'y changent que le résultat, jamais l'ISO.
- `LinuxDiskScheme` traduit `linux.output.disk` et `linux.install` en partitions ; ce qu'un disque ne reprend pas est `NTL-LOUT-104`.
- `disk.sh` : `ntl_disk_make` (partitions, LVM, LUKS, systèmes de fichiers), `ntl_disk_install` (contenu, noyau, fstab, GRUB), `ntl_disk_save` (formats).
  Un disque LUKS garde des secteurs de 512 octets : XFS dans LVM refuse un volume dont les disques n'ont pas la même taille de secteur.
- Un disque neuf ne garde rien de l'ancien : `ntl_disk_fstab` et `ntl_disk_crypttab` retirent les partitions dont le contenu a rejoint la racine et rendent
  facultatives celles qui manquent ; `ntl_disk_forget` retire l'ancienne racine et l'ancien échange de GRUB, de dracut, d'initramfs-tools et de `/etc/kernel/cmdline`.
- Les images « minimal » d'Ubuntu n'ont pas d'initramfs : `GRUB_FORCE_PARTUUID` y nomme la nouvelle partition tant que le noyau lit seul la racine ; sinon
  (`ntl_disk_alone`) `initramfs-tools` est ajouté.
- `prefix` et `rootflags` : le sous-volume btrfs de la racine et celui d'un `/boot` à part sont deux valeurs.
- Famille Red Hat : les chargeurs signés viennent de la partition UEFI du disque ouvert (`ntl_disk_copy_esp`).
- Le même code prépare l'image FOG et le disque (`ntl_disk_identity`) : identifiant, clés SSH, baux, journaux, historiques, cloud-init.
- `TarScanner` lit les archives tar, fichiers creux compris (`tar -S`, formats GNU et pax) ; `sqfstar` refuse ceux-ci : `ntl_archive_read` passe alors par `tar` et un
  dossier provisoire.
- `archive.sh` : archives avec attributs étendus et capacités, `.wsl`, dossier ; `ntl_content_save` livre le contenu de l'ISO, découpé au besoin.
- `image.sh` : une image de disque est travaillée sur une copie brute, agrandie au besoin ; partitions, LVM et LUKS sont retrouvés d'après leur contenu et `fstab`.
  Un échange placé après la racine est refait à la fin du disque, avec ses identifiants (`ntl_image_swap`) ; une autre partition arrête l'agrandissement.
- `LinuxMedia.RebuildIso` et `IsoOutputs` produisent l'ISO et son contenu : un support qui les emploie a les deux.

**Clé USB.** `UsbKeyPlanner` fait aussi celles de Linux : copie brute, ou FAT32 dont le menu est adapté (`docs/dev/modules/o-usb.md`).

## 7. Premier démarrage

Dans une session d'essai (casper, live-boot, dracut, archiso), l'unité, `run.sh` et les scripts de première session ne font rien : l'image
y est la même que celle du poste installé. Casper est essayé sur Xubuntu 20.04 ; les autres chemins viennent de leur documentation.

Les secrets d'une étape sont dans `secrets/NOM`, écrit par `LinuxSecretFile.Write`. Où que ce contenu soit copié, le script exporté reconnaît sa première ligne et
demande chaque secret (`MOT_etape`), jamais le fichier.

Un script exporté sans secrets part d'un second plan, fait par `DeferredSecretResolver` : chaque secret y est une marque, et l'exporteur en
déduit ses questions (`ntl_ask`), ses empreintes (`ntl_hash`) et les textes à composer (`ntl_compose`), avec l'écriture que le format a donnée à la
marque. Un module n'a rien à savoir de l'export, à trois conditions : résoudre un secret par `context.Secret` avec son chemin de preset, lire un
fichier secret par `context.SecretFile`, ne pas découper ni transformer la valeur au moment du plan. Sinon l'export s'arrête en nommant
`--sensitive-dir`. Un nouveau secret s'ajoute à `ExportedSecretsTests`. Une `HostedAction` déclare les siens dans `CommandSecrets` : le script les
donne à ce seul appel de `ntlike`, en variables `NTLIKE_SECRET_…` (`PresetSecrets.EnvironmentVariable`). Le `.ps1` lance les parties bash
(`--steps A-B`) et, entre elles, `ntlike` lui-même.

Un fichier de réponses de l'utilisateur n'appelle pas `install.sh` : si une installation du menu en a un, ou si l'installation manuelle y reste, les étapes
`Install` sont aussi au premier démarrage, avec le mot `installed` : `run.sh` les dit « ignorée (déjà fait à l'installation) » quand l'installation a laissé
`/var/lib/ntlike/installed`.

Les étapes `FirstBoot` sont déposées dans `/var/lib/ntlike` avec une unité systemd : exécution dans l'ordre, reprise après un redémarrage demandé, journal et
résultats dans `/var/log/ntlike`, secrets effacés dès qu'ils ont servi, retrait complet à la fin. Conditions par modèle et redémarrages : mêmes options que
pour Windows (`DeploymentConditions`, `RestartBehavior`).

**Réseau.** `ntl_network_interface` retient les cartes, `ntl_network_end` les écrit : une carte une seule fois, avec ses adresses et tous ses VLAN. cloud-init ne
perd la main que si le preset décrit une carte. Service `networkd` seul : DHCP par défaut (`zz-ntlike-*`, `89-ntlike.network`), effacé par toute autre description.
Au premier démarrage, `ntl_network_settle` retire des fichiers netplan de l'installeur les seules cartes que le preset décrit.
Domaines de recherche sans serveur DNS : `[global-dns]` à partir de NetworkManager 1.44, qui l'ignorait avant ; un script de `dispatcher.d` les ajoute alors aux connexions.

**SSH.** Les clés faites pendant la construction (commentaire `root@machine`) quittent l'image, celles d'origine ou copiées y restent ;
`ntlike-ssh-keys.service` crée celles qui manquent sur chaque poste.

## 8. Application

- Une page déclare ses systèmes (`Systems`) ; `ViewModels/Linux/LinuxXxxViewModel` ↔ `Views/Linux/LinuxXxxView`.
- `LinuxContents` : cible regardée et lectures gardées (`ReadAsync("packages", (root, token) => …)`), fermées avec l'image.
- Les blocs communs servent aux deux systèmes (listes, explorateur, champs de secret). Une liste de noms Linux respecte la casse (`ignoreCase: false`).
- Règles d'interface : [gui-conventions.md](gui-conventions.md). Rien d'inutile à l'écran, rien d'interdit : un retrait dangereux avertit et passe.

## 9. Commandes libres

`commands` d'un preset Linux s'exécute sur l'ordinateur qui construit, avant (`beforeBuild`) et après (`afterBuild`) ; les autres moments sont propres à Windows
(`NTL-CMD-104`). Pour agir dans l'image : `linux.scripts`.

## 10. Essais

- `tests/Shared/` : images d'exemple (`LinuxSamples`), système racine en mémoire (`FakeLinuxRoot`), communs aux quatre projets d'essais.
- Règles du validateur : `tests/Ntlike.Core.Tests/Presets/PresetRuleCases.Linux<Section>.cs`, une classe par domaine.
- Exécution réelle (root, Linux) : essais qui ne font rien sans `NTLIKE_LINUX_ISO`, le chemin d'une image `ubuntu-…-live-server`.
- Fonctions bash : `LinuxStepTrial.Functions` les exécute sur la machine des essais. Les gestionnaires de paquets y sont remplacés, sinon ils agiraient pour de vrai.
- `fake-wsl.sh` tient lieu de `wsl.exe` ; `NTLIKE_LINUX_BASE=1` y installe la vraie distribution (téléchargement et dépôt Ubuntu, 2 minutes).
- Vrai WSL 2 : `tests/EndToEnd/linux/Test-Wsl.ps1`, à lancer à la main sous Windows.
