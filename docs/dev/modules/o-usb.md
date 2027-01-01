# Module O : clé USB

Une clé amorçable à partir d'un ISO ou d'un dossier de support (`Media`, image téléchargée, WinPE du kit réseau). Le code est dans
`src/Ntlike.Core/Media/Usb/`, les scripts dans `src/Ntlike.Core/Templates/Media/Usb/`, les tests dans `tests/Ntlike.Core.Tests/Media/Usb/`,
`tests/Ntlike.App.Tests/ViewModels/Usb/`, `tests/Ntlike.Cli.Tests/Commands/UsbCommandTests.cs` et `tests/Ntlike.Gui.Tests/UsbKeyDialogTests.cs`.

## Disques (`IUsbDiskReader`)

- `ListDisks.ps1` lit `Get-Disk`, `Get-Partition` et `Get-Volume`, et rend du JSON en base 64 derrière `NTLIKE-DISKS:` (la console peut changer les accents).
- `UsbDisk.IsRemovable` : USB ou SD. `UsbDisk.FindBlocker` : raison du refus (Windows, disque dynamique, espace de travail, image), ou null. Un disque
  interne est accepté avec l'avertissement `NTL-USB-007`.
- Identité d'un disque : chemin du périphérique, taille, numéro de série, signature MBR ou identifiant GPT. Le numéro seul ne suffit pas.

## Plan (`UsbKeyPlanner.BuildPlan`)

| Étape | Script | Rôle |
|---|---|---|
| `usb:workspace` | — | Dossiers `Temp\usb` et `Logs` |
| `usb:source` | `OpenSource.ps1` | Monte l'ISO, contrôle la place et la taille des fichiers ; ouvre la portée `usb` |
| `usb:disk` | `PrepareDisk.ps1` | Vérifie l'identité, efface, partitionne, formate (diskpart), étiquette `INACHEVEE` |
| `usb:copy` | `CopyFiles.ps1` | Copie avec avancement, sans les fichiers à découper |
| `usb:split` | `SplitImage.ps1` | `dism /Split-Image` de `install.wim` directement vers la clé ; absente si elle est inutile |
| `usb:boot` | `WriteBoot.ps1` | `bootsect /nt60 X: /force /mbr`, contrôle des fichiers de démarrage |
| `usb:finish` | `Finish.ps1` | Vide les caches, pose l'étiquette, démonte l'ISO ; avertit si `autounattend.xml` est sur un disque que Windows voit comme fixe (SSD USB) |

- **Rien n'est effacé avant `usb:disk`** : une image illisible ou trop grande s'arrête à `usb:source`.
- **Annulation ou échec** : la portée lance `CloseSource.ps1`, qui démonte l'ISO et supprime sa copie locale. La clé garde `INACHEVEE`.
- **Reprise** : depuis `usb:source`. `PrepareDisk.ps1` accepte le disque choisi, un disque vide, ou la clé qu'il a formatée (`cle.txt`), et rien d'autre.
  La signature est notée aussi quand diskpart échoue après `clean` : le second essai et la reprise restent possibles.
- **État** entre les scripts : `Temp\usb\etat.json`. Les scripts relisent le disque avant chaque écriture (`Assert-NtlikeUsbLetters`).
- **ISO** : un montage refusé (partage réseau, fichier fragmenté) passe par une copie locale.
- **bootsect** : celui du support, sinon l'ADK, sinon `System32`. Sans lui, un avertissement : la clé démarre en UEFI.
- **ISO de Linux** : `UsbKeyRequest.Linux` (`LinuxImageProbe`) ; la copie brute est proposée d'abord.
  - D'un fichier qui n'est pas une ISO (disque brut), seule la copie brute est possible : elle est proposée.
  - `Raw` : étapes `usb:disk` (`RawErase.ps1`, diskpart `clean`), `usb:write` (`RawWrite.ps1`), `usb:verify` (`RawVerify.ps1`, SHA-256 de ce qui a été écrit).
    Le premier Mo, qui porte la table des partitions, attend dans `debut.bin` et s'écrit après la comparaison : dès qu'il voit la table GPT d'une image plus
    petite que la clé, Windows l'adapte (en-tête, MBR, copie de secours), et la clé ne serait plus égale à l'image. Aucun montage ; reprise depuis
    n'importe quelle étape.
  - FAT32 : `usb:menu` (`LinuxMenu.ps1`) remplace dans les menus l'étiquette de l'ISO par celle de la clé et remet `md5sum.txt` à jour.
  - `Persistent` (casper) : « persistent » dans les menus et place libre derrière la partition ; casper y crée `writable` au premier démarrage. En copie brute, le
    paramètre doit être dans l'image (`linux.media.kernelParameters`).
- Contrôles faits à la planification et refaits par les scripts, pour le script exporté.

## Partitions (`UsbKeyLayout`)

| Valeur | CLI | Partitions |
|---|---|---|
| `MbrFat32` | `mbr` | MBR, FAT32 active, 32 000 Mo au plus |
| `GptFat32` | `gpt` | GPT, FAT32, 32 000 Mo au plus |
| `Fat32Ntfs` | `ntfs` | MBR ; FAT32 active avec le démarrage et `sources\boot.wim`, puis NTFS avec tous les fichiers, sans découpage. Un fichier de plus de 4 Go hors de `boot` et `efi` n'est que sur NTFS |
| `Raw` | `raw` | celles de l'image |

## Codes

| Code | Sens |
|---|---|
| `NTL-USB-001` | Image introuvable, vide, ou dossier qui contient l'espace de travail |
| `NTL-USB-002` | Disque refusé |
| `NTL-USB-003` | Étiquette invalide (11 caractères, FAT32) |
| `NTL-USB-004` | Pas assez de place |
| `NTL-USB-005` | Fichier de plus de 4 Go qui ne se découpe pas |
| `NTL-USB-006` | `sources\boot.wim` absent, `efi\boot` absent (Linux), ou copie brute d'une ISO qui n'est pas de Linux (avertissement) |
| `NTL-USB-007` | Ni clé USB ni carte SD (avertissement) |
| `NTL-USB-008` | Copie brute d'un dossier |
| `NTL-USB-009` | Changements non gardés (avertissement) |
| `NTL-USB-010` | Copie brute d'un qcow2, VHDX, VMDK, VDI ou VHD dynamique, reconnu à son en-tête : la clé ne démarre pas (avertissement) |

## Interface

- `IUsbKeyDialog.Show(source, name)` ouvre la boîte ; elle est appelée par « Sortie », « Appliquer » (`PlanRunOptions.MediaFolder`, sinon l'ISO produit) et
  « Télécharger ». La page « Sortie » de Linux propose l'ISO du preset, sinon son disque brut, quand le fichier existe. Sans WPF, `NoUsbKeyDialog` ne fait rien.
- `UsbKeyViewModel` est créé à chaque ouverture. L'exécution passe par `PlanRunService` : fermer la boîte ne l'arrête pas, elle reste visible sur « Appliquer »
  et dans une boîte rouverte.
- `UsbKeyPlanner.IsUsbPlan` reconnaît le plan d'une clé dans le suivi commun.

## Limites

- Un `install.esd` de plus de 4 Go ne se découpe pas : `NTL-USB-005`, prendre `Fat32Ntfs`.
- Une clé Linux en FAT32 ne démarre qu'en UEFI : la copie brute démarre aussi en BIOS.
- Au-delà de 32 000 Mo, le reste d'une clé FAT32 n'est pas partitionné.
- La disposition FAT32 et NTFS fait trouver à l'installation ses fichiers sur la seconde partition : usage répandu, pas essayé ici sur un vrai PC.
  Un utilisateur a vu le nouveau programme d'installation de 24H2 échouer ainsi, et réussir avec `install.swm` sur une seule partition FAT32
  ([récit](https://www.elevenforum.com/t/unable-to-clean-install-windows-24h2-preview-26100-560-using-install-media-with-2-partitions.25853/)). Le script
  d'installation de NTLike (règle du disque) n'en dépend pas : il cherche l'image sur tous les lecteurs.
- L'installation de Windows cherche `autounattend.xml` à la racine des supports amovibles, pas à celle d'un disque fixe
  ([ordre de Microsoft](https://learn.microsoft.com/windows-hardware/manufacture/desktop/windows-setup-automation-overview)).
- `tests/EndToEnd/Test-UsbKey.ps1` (mode `cle` de l'essai complet) écrit les trois sortes de clés, les compare à l'ISO et les démarre dans Hyper-V.
- `Real_disk_becomes_a_key_on_windows_ci` efface et remplit un vrai VHDX ; il ne s'exécute que sous Windows, élevé, avec `CI=true`.
