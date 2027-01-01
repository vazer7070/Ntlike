# Essai d'iPXE servi par WDS

Le script `Set-NtlikeWdsBoot.ps1` écrit par NTLike est lancé sur un serveur Windows simulé, puis des postes QEMU (BIOS et UEFI) démarrent par
le réseau jusqu'à l'installeur de Debian ou d'Ubuntu, reviennent à WDS par le menu, et le script est retiré.

```bash
sudo apt-get install qemu-system-x86 ovmf ipxe-qemu socat dnsmasq-base
dotnet build src/Ntlike.Cli
sudo tests/EndToEnd/linux/wds/essai.sh /tmp/essai-wds /tmp/image.iso /tmp/programmes
```

- `/tmp/image.iso` : une image Linux que `ntlike pxe linux` sait servir ; une petite démarre plus vite.
- `/tmp/programmes` : `undionly.kkpxe` de FOG (il lit `default.ipxe`) et `snponly.efi`. Autre programme UEFI en quatrième argument :
  `shimx64.efi`, avec iPXE à côté sous le nom `grubx64.efi`, essaie un chargeur signé.
- En cinquième argument, le dossier de `temoin.sh <sources d'iPXE> <dossier>` remplace les programmes de Windows par un témoin, qui affiche les
  réponses DHCP qu'iPXE leur rend : serveur, fichier et BCD (option 252).
- PowerShell 7 (`pwsh`) est nécessaire. Durée : environ 6 minutes sans virtualisation matérielle.
- Rien ne sort du réseau 10.78.0.0/24, créé dans un espace de noms. Écrans et journaux des postes : `<dossier de travail>/screens`.

| Fichier | Rôle |
|---|---|
| `Serveur-Simule.ps1` | Registre, services, `wdsutil`, fonctionnalités, IIS, droits et pare-feu simulés. `-Slash` choisit ce que `wdsutil` fait d'un chemin écrit avec « / » : le garder, le refuser ou le réécrire. Les tests unitaires l'emploient aussi. |
| `serveur-wds.py` | Répond aux postes comme WDS, d'après ce registre : proxyDHCP (ports 67 et 4011), le même programme à tous, iPXE compris ; TFTP limité par `ReadFilter`. |
| `temoin.sh` | Fait le témoin, avec les outils de compilation d'iPXE (`gcc`, `make`, `liblzma-dev`). |
| `wds.sh` | Réseau et postes, une commande à la fois. |

Les programmes de Windows (`pxeboot.n12`, `bootmgfw.efi`) sont des fichiers vides de sens, ou le témoin : l'essai prouve qu'ils sont demandés et ce qu'ils reçoivent, pas qu'ils démarrent. Le
vrai WDS donne d'abord `wdsnbp.com` (BIOS) ou `wdsmgfw.efi` (UEFI), qui lui redemande le programme : ce détour n'est pas simulé. `../Test-WdsMachines.ps1` l'essaie.
