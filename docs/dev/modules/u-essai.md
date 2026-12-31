# Module U : essai dans une machine virtuelle

Installer l'image construite dans une machine virtuelle, seule, et dire ce qui est conforme au preset. Le code est dans `src/Ntlike.Core/Trials/`, les
scripts dans `Templates/Trials/`, les commandes dans `src/Ntlike.Cli/Commands/Trials/`, la page dans `TrialViewModel` (`docs/dev/ui/trial.md`). Tests :
`tests/Ntlike.Core.Tests/Trials/`, `TrialCommandTests`, `TrialViewModelTests`, `tests/EndToEnd/Test-Trial.ps1`.

## Chemin d'un essai

1. `TrialPlanner.Create(TrialRequest, IPlanInputs)` : pur. Image, matériel, un `TrialScenarioPlan` par scénario, ajouts, remarques `NTL-VM-…`.
2. `TrialPlan.Resolve(ISecretResolver)` lit les secrets avant que la machine n'existe. `TrialSecrets` ne s'écrit nulle part.
3. `TrialRunner.RunAsync` : restes effacés, puis pour chaque scénario machine créée, démarrée, suivie, contrôlée, effacée. Le rapport existe toujours, même
   arrêté ou en panne.
4. `TrialStore` range `rapport.json`, `rapport.html` et `captures\` dans le dossier de la construction, ou dans `<travail>\Essais\<identifiant>`.

`ITrialHost` : `HyperVTrialHost` (Windows) et `QemuTrialHost` (NTLike lancé sous Linux, images Linux). `FakeTrialHost`, dans `tests/Shared`, sert aux tests
du moteur, de la ligne de commande et de la page.

## Ce qui appartient à un essai

- Une machine est à NTLike si son nom commence par `NTLike-Essai-` **et** si elle porte la marque `TrialMark` : note de la machine sous Hyper-V, `essai.json`
  dans son dossier. L'un sans l'autre ne suffit pas.
- `TrialActivity` dit quelles machines ce processus fait tourner : après un effacement raté, la machine n'est plus « en cours ».
- La marque dit quel programme a créé la machine. `BuildJournals.Lives` compare numéro et date de départ : un essai en cours n'est pas un reste.
- Les disques sont dans le dossier de la machine. Aucun commutateur ni point de contrôle n'est créé ; les points de contrôle automatiques sont arrêtés.
- Une machine gardée (`Kept`) n'est effacée que sur demande.
- `TrialFolders.DeleteAsync` efface la marque en dernier, après plusieurs essais : un disque encore tenu par Hyper-V serait sinon perdu de vue.

## Fin de l'installation

- Windows : PowerShell Direct lit l'état (`Guest.ps1`) toutes les quinze secondes ; la fin doit être vue deux fois de suite, un redémarrage peut encore venir.
- Sans compte, ou sous Linux : la machine est finie quand elle ne fait plus rien pendant dix minutes, puis elle est éteinte et son disque est lu
  (`TrialDiskReader`, `InstalledHost` pour Windows, `TrialLinuxChecks` pour Linux).
- Le disque dit si c'est vraiment fini : `SYSTEM\Setup` pour Windows, `TrialLinuxStart` (journal, `random-seed`, `wtmp` comparés à l'image) pour Linux.
- `vmicvmsession` désactivé ou retiré (`TrialPlanner.IsClosed`), ou Windows antérieur à Windows 10 et Server 2016 : PowerShell Direct ne
  répondra pas (`TrialPlan.OpensNoSession`), le disque est lu au bout de dix minutes de calme.
- Une ISO qui attend une touche (`IsoBootPrompt`, d'après son image El Torito) reçoit la barre d'espace jusqu'à ce que le message disparaisse.
- Redémarrage pendant une installation depuis une ISO : la machine repart sur son disque. Sous QEMU, `-no-reboot` l'éteint ; elle est relancée sans le support.

## Contrôles

- `TrialChecks` réunit la comparaison `InstalledScript` (retraits, réglages, services, logiciels), le rapport du poste, l'image de la construction, les
  secrets, l'espace, les pilotes et le journal d'événements. Les fonctions protégées sont comparées au
  contenu que la construction a gardé (`protections-<index>.json`) ; sans lui, ce qui manque est à regarder.
- L'édition attendue est celle que l'essai choisit (`TrialPlan.Edition`) ou que le fichier de réponses du preset désigne ; `WimEditions` lit celles de l'image.
- Un scénario demandé est toujours dans le rapport : `Failed` si l'installation n'a pas fini, `Skipped` avec sa raison sinon (`TrialPlan.Refused`).
- `TrialComparison` : un contrôle qui n'est plus fait vaut moins que conforme, dans un scénario que les deux essais ont ; un essai arrêté est moins bien.
- `Skipped` avec sa raison quand le réseau est isolé : domaine, logiciels à télécharger, activation.
- Seul `Failed` donne le code 10. `trial.ignoredChecks` garde le contrôle visible, sans effet.
- Un contrôle de plus : une ligne dans `TrialChecks`, et un cas dans `TrialChecksTests`.

## Secrets

- Vers PowerShell de l'ordinateur : environnement du processus enfant. Vers la machine : table passée par la session PowerShell Direct. Jamais dans un script,
  un paramètre de cmdlet, une ligne de commande ou le rapport.
- `Find-Secrets.ps1` cherche dans la machine les secrets du preset, sous toutes leurs formes, et dit où, jamais lesquels. `Guest.ps1` lui donne
  `-Since` : la construction de l'image (`HKLM\SOFTWARE\NTLike\Build`, `Date`), ou douze heures plus tôt si elle est plus récente. Sans cette date, rien ne
  dit de quand datent les fichiers de l'image : tout est lu.
- Un script de la machine a sa limite (`TrialGuestJob.Timeout`), hors de `trial.timeoutMinutes` : `HyperV.ps1` l'arrête avec ses enfants et efface
  `C:\Windows\Temp\NTLike-Essai-*`. Le script de l'ordinateur a quinze minutes de plus ; s'il les dépasse, c'est Hyper-V qui ne répond pas.

## Limites

- QEMU : ni TPM, ni commande dans la machine, ni image Windows. Sans `/dev/kvm`, un essai est dix fois plus long.
- Le gardien local que Hyper-V crée pour la première puce TPM reste sur l'ordinateur : d'autres machines peuvent s'en servir.
