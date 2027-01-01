# Essai d'iPXE servi par WDS

Le script `Set-NtlikeWdsBoot.ps1` écrit par NTLike est lancé sur un serveur Windows simulé, puis des postes QEMU (BIOS et UEFI) démarrent par
le réseau jusqu'à l'installeur de Debian ou d'Ubuntu, puis Windows par le menu : rendus à WDS en BIOS, par wimboot en UEFI. Le script est ensuite retiré. Deux
tours : images par TFTP, puis par le web.

```bash
sudo apt-get install qemu-system-x86 ovmf ipxe-qemu socat dnsmasq-base wimtools
dotnet build src/Ntlike.Cli
sudo tests/EndToEnd/linux/wds/essai.sh /tmp/essai-wds /tmp/image.iso /tmp/programmes
```

- `/tmp/image.iso` : une image Linux que `ntlike pxe linux` sait servir ; une petite démarre plus vite.
- `/tmp/programmes` : `undionly.kkpxe` de FOG (il lit `default.ipxe`), `snponly.efi` et `wimboot`. Autre programme UEFI en quatrième argument :
  `shimx64.efi`, avec iPXE à côté sous le nom `grubx64.efi`, essaie un chargeur signé.
- En cinquième argument, le dossier de `temoin.sh <sources d'iPXE> <dossier>` remplace les programmes de Windows par un témoin. En BIOS, il affiche les
  réponses DHCP qu'iPXE lui rend : serveur, fichier et BCD (option 252) ; en UEFI, il montre que wimboot a lancé le programme de l'image.
- PowerShell 7 (`pwsh`) est nécessaire. Durée : environ 4 minutes sans virtualisation matérielle.
- Rien ne sort du réseau 10.78.0.0/24, créé dans un espace de noms. Écrans et journaux des postes : `<dossier de travail>/screens`.

| Fichier | Rôle |
|---|---|
| `Serveur-Simule.ps1` | Fichiers, registre, services, images de démarrage, tâches planifiées, fonctionnalités, IIS, droits et pare-feu d'un Windows Server 2025 neuf, simulés. Les tests unitaires l'emploient aussi. |
| `serveur-wds.py` | Répond aux postes comme WDS : proxyDHCP (ports 67 et 4011), toujours son premier programme, à iPXE aussi ; TFTP limité par le `ReadFilter` de ce registre. |
| `temoin.sh` | Fait le témoin, avec les outils de compilation d'iPXE (`gcc`, `make`, `liblzma-dev`). |
| `wds.sh` | Réseau et postes, une commande à la fois. |

Les programmes de Windows (`wdsnbp.com`, `bootmgfw.efi`) sont remplacés par un fichier quelconque ou par le témoin : l'essai prouve qu'ils sont lancés et ce qu'ils reçoivent, pas que
Windows démarre. `../Test-WdsMachines.ps1` l'essaie avec un vrai serveur.
