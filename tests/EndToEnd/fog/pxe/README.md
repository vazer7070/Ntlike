# Essai du démarrage réseau

Un serveur FOG 1.8.1 complet, trois serveurs DHCP configurés par NTLike et des postes QEMU (BIOS, UEFI, Secure Boot, HTTP) dans un
réseau isolé : publication du WinPE, menu de FOG, pilotes par modèle, capture et déploiement par FOS, mot de passe de jonction.

```bash
sudo apt-get install mariadb-server nginx php8.3-{fpm,mysql,bcmath,curl,xml,mbstring,ssh2} openssh-server sudo \
    qemu-system-x86 ovmf ipxe-qemu socat dnsmasq-base isc-dhcp-server kea-dhcp4-server nfs-ganesha-vfs rpcbind ntfs-3g wimtools
dotnet build tests/Ntlike.Core.Tests
sudo tests/EndToEnd/fog/pxe/essai.sh /tmp/essai-pxe /tmp/fogproject
```

- `/tmp/fogproject` : dépôt de FOG 1.8.1 (commande `git clone` dans [../../README.md](../../README.md)).
- Durée : environ 15 minutes, sans virtualisation matérielle ; 3 Go de disque et 2 Go de mémoire.
- Le premier lancement télécharge les fichiers publiés par FOG (iPXE, noyau et système de FOS) et vérifie leur empreinte.
- Rien ne sort du réseau 10.77.0.0/24, créé dans un espace de noms ; comptes et mots de passe sont tirés au hasard, puis effacés.
- Pas de serveur FTP : FOG y lit les snapins, qui ne se téléchargent donc pas sur les postes.
- Après avoir effacé un dossier de `/images`, relancer `ganesha.nfsd` : il garde l'ancien et le montre vide aux postes.
- Les écrans, consoles et journaux web des postes restent dans `<dossier de travail>/screens`.

`pxe.sh`, sans argument valable, liste les commandes à lancer une par une (réseau, DHCP, poste, étape de NTLike).
