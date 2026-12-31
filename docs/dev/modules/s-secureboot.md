# Module S : Secure Boot

Dire qui a signé chaque fichier de démarrage et sur quels PC il démarre, choisir le chargeur d'un support, préparer les ordinateurs aux certificats de 2023.
Le code est dans `src/Ntlike.Core/SecureBoot/`, les scripts dans `Templates/SecureBoot/`, les commandes dans `src/Ntlike.Cli/Commands/SecureBoot/`, la page
dans `SecureBootViewModel`. Tests : `tests/Ntlike.Core.Tests/SecureBoot/`, `SecureBootCommandTests`, `SecureBootViewModelTests`,
`tests/EndToEnd/Test-SecureBoot.ps1`.

## Lecture d'un fichier

- `BootFileReader` lit le PE lui-même : empreinte Authenticode (SHA-256), signatures imbriquées ou en table, chaîne, SBAT, SVN, version. Une signature n'est
  valide que si l'empreinte, les attributs signés et la chaîne se vérifient ; les dates ne comptent pas, comme dans un micrologiciel.
- Les certificats de Microsoft sont dans `Catalog/Data/secureboot-certificates.json` ; `BootFileTests` compare leurs empreintes avec celles publiées.
- `SignatureDatabase` lit `db`, `dbx`, `PK`, `KEK` et un fichier `.esl` ou `.auth`. Un SVN de `dbx` est une fausse empreinte SHA-256 au nom d'une application.
- `SignatureDatabase.Published` (`Catalog/Data/secureboot-revocations.json`) : les 676 empreintes révoquées par Microsoft (x64, x86, ARM64, ARM), à jour du
  7 juillet 2026, refusées par les trois sortes de PC. Pour la mettre à jour : les `authenticodeHash` de `PreSignedObjects/DBX/dbx_info_msft_latest.json`
  (microsoft/secureboot_objects), triés. Une révocation plus récente n'est vue qu'avec un fichier `dbx`.
- `SiteCertificates` : `.cer`, `.der`, `.pem`, `.esl`, `.auth` d'un site.

## Règles du micrologiciel

`FirmwareTrust.Check` suit UEFI 32.5.3.3 : une empreinte ou une autorité refusée arrête tout, même si une autre signature conviendrait ; sinon une signature
acceptée suffit. Un fichier ouvert par shim est aussi accepté par le certificat de celui-ci. Quinze démarrages de QEMU avec OVMF donnent les mêmes résultats.

`FirmwareTrust.Families` : les trois sortes de PC des tableaux (2011 seul, 2011 et 2023, 2011 révoqué). La troisième
exige aussi le SVN 5.0 du gestionnaire de démarrage : KB5025885 l'applique avec la révocation depuis avril 2026. Le SVN de `cdboot.efi`, dans `efisys.bin`,
et celui de `wdsmgfw.efi` sont à part (`BootFile.Kind`). `ComputerSecureBoot.Family` place un PC lu.

## Contrôle d'une source

- `BootAuditor.ReadAsync(source)` : fichier, dossier, ISO, WIM, image FAT, `http(s)://`, `tftp://`, et ce qu'ils contiennent. Ni montage, ni droits.
  `Sources/` lit WIM (XPRESS, LZX), FAT et UDF. La compression solide (`.esd`) et les `.swm` donnent un problème dans `BootAudit.Problems`.
  D'une ISO, les fichiers viennent de l'UDF quand il y en a un, et l'image El Torito de l'enregistrement d'amorçage (`Iso9660Image.BootImagesOf`) :
  une ISO faite par Windows (IMAPI2) n'a que l'UDF, et peut ne garder de l'ISO 9660 que ses descripteurs.
- `BootAuditRow.IsEntry` : premier fichier que le micrologiciel ouvre. `BootAudit.Blocked(famille)` ne garde que ceux-là.
- `BootForecast.Of(preset, audit)` : chargeurs que le preset donnera à l'ISO, au kit réseau et au disque des PC, avant la construction.
- `VerifyBootFilesAction` relit le support produit (étapes `iso.secureboot`, `net-kit-secureboot`, clé USB) et l'inscrit au rapport.

## Chargeur d'un support

`BootLoaderSwitch.Apply(racine, choix)` prend dans `boot.wim` les fichiers de `Windows\Boot\EFI` ou `EFI_EX`. `Both` ajoute celui de 2011 dans
`efi\boot2011` ; une ISO n'en démarre qu'un (`NTL-SB-001`), et `bcdboot` n'en écrit qu'un. Revenir à 2011 retire aussi les images `efisys*_EX.bin`,
dont une ISO démarrerait.

## Ordinateurs

- `Templates/SecureBoot/State.ps1` (`Get-NtlikeSecureBoot`) lit variables, registre, tâche et événements TPM-WMI. Le même script sert au rapport des
  ordinateurs, à `secureboot host` et à la préparation.
- Le gestionnaire de démarrage de la partition EFI est jugé par la signature écrite dans le fichier : `Get-AuthenticodeSignature` rend celle du catalogue
  de Windows quand le fichier en a une, la même quelle que soit l'autorité du chargeur.
- `Templates/SecureBoot/Prepare.ps1` pose `AvailableUpdates` et lance la tâche `Secure-Boot-Update` de Windows : `0x5944`, puis `0x80`, puis `0x200`
  (KB5025885, KB5085046). NTLike n'écrit jamais dans `db` ou `dbx`.
- La tâche est cherchée avant de suspendre BitLocker et de poser la demande : sans elle, rien n'est écrit. Sur cet ordinateur, l'étape finit par 3010
  tant qu'un redémarrage est attendu : `secureboot prepare` rend alors le code 11, et 0 quand elle est en place. Un refus décidé avant d'avoir rien
  modifié finit par 10 (`PowerShellAction.RefusalExitCode`), un échec par 4.
- Certificats de 2023 : pas de redémarrage de plus quand Windows ne finira pas (`Get-NtlikeSbObstacle`). C'est le cas s'il ne reste à écrire que la KEK
  (`AvailableUpdates` à `0x4004`) et que l'événement 1803 dit qu'elle n'est pas signée, ou si un refus (1795, 1796, 1802, 1803) date d'avant le
  démarrage et que rien n'a été accepté depuis (1036, 1043 à 1045, 1799, 1808). La demande reste : Windows la finit si le constructeur la débloque.
- Les certificats sont en place quand « Windows UEFI CA 2023 » est dans `db` et que `UEFICA2023Status` vaut `Updated` (KB5025885). Un Windows qui n'écrit
  pas cette valeur : KEK et gestionnaire de démarrage de 2023, rien en attente. Rien d'attendu et pas `Updated` : la demande est refaite.
- Avant une révocation ou le SVN, le script refuse si ces certificats ne sont pas en place, si le gestionnaire de démarrage n'est pas celui de 2023,
  ou si un événement récent dit que le micrologiciel bloque ; BitLocker est suspendu pour deux redémarrages. Pour les certificats, il ne l'est que si
  l'événement 1032 est plus récent que la dernière variable écrite (KB5016061).
- L'arrêt ne lit que `AvailableUpdates` et n'efface que les bits de NTLike (`0x5BC4`).
- Après l'installation : trois passages pour les certificats, deux pour chaque étape suivante, un redémarrage entre eux (`PostSetupHook.RestartAfter`).
- `SecureBootFleet.Of(rapports)` : modèles à 2011 seul, modèles révoqués, chargeur que tous démarrent.
- `secureBoot.revoke2011` et `secureBoot.applySvn` ne se défont pas : jamais dans un exemple, un modèle ou une valeur par défaut.

## Codes

| Code du plan | Gravité | Sens |
|---|---|---|
| `NTL-SB-001` | Information | Support à deux chargeurs : l'ISO démarre avec celui de 2023, celui de 2011 sert à une clé. |
| `NTL-SB-002` | Avertissement | Révoquer 2011 ne se défait pas : les supports et serveurs PXE signés en 2011 ou trop anciens ne démarreront plus ces ordinateurs. |
| `NTL-SB-003` | Avertissement | Le SVN ne se défait pas : les gestionnaires de démarrage plus anciens ne démarreront plus ces ordinateurs. |

Les codes `NTL-SB-1xx` du validateur sont dans `docs/presets.md`.
