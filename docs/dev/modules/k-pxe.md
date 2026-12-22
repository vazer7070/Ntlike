# Module K : démarrage réseau, pilotes par modèle et capture automatique

## 1. Configurations DHCP (`Deployment/Pxe`)

`PxePlanner` écrit dans `{output}\PXE`, d'après `deployment.pxe` :

| Fichier | Serveur |
|---|---|
| `Set-NtlikePxeDhcp.ps1` | DHCP de Windows Server : classes de fournisseur et stratégies par type de poste, relançable, `-Remove` retire tout. |
| `dhcpd.conf` ou `dhcpd-pxe.conf` | ISC dhcpd : configuration complète si `subnet`, `rangeStart` et `rangeEnd` sont donnés, sinon extrait à inclure. |
| `kea-dhcp4.conf` ou `kea-client-classes.json` | Kea DHCPv4, même règle. |
| `dnsmasq-proxy.conf` | dnsmasq en proxyDHCP : le serveur DHCP du réseau n'est pas modifié. |

Types de postes (option 93, RFC 4578 et registre IANA) : `PxeClientType.All`. iPXE est reconnu à sa classe d'utilisateur (option 77)
et reçoit `ipxeBootFile` au lieu du premier fichier, ce qui évite la boucle. `httpBootUrl` ajoute les postes UEFI en démarrage HTTP
(option 60 `HTTPClient`). Un serveur donné par son nom est résolu pendant la construction.

## 2. Diagnostic : `PxeProbe`

`PxeProbe` envoie les demandes d'un vrai poste (DHCPDISCOVER avec les options 60, 93, 94 et 97, puis PXE sur le port 4011) pour
chaque type, lit les réponses de tous les serveurs, puis lit les fichiers annoncés en TFTP ou en HTTP. Il n'accepte aucune adresse
(aucun DHCPREQUEST). `PxeProbeOptions.FromPreset` reprend le preset ; `PxeReport` et `PxeCheck` portent le résultat.

## 3. Pilotes par modèle (`Deployment/Fog/ModelDrivers`)

- FOS exécute `ntlike.drivers` après l'image (`fog.postdownload`) : il lit le modèle du poste (DMI), le compare aux modèles du
  preset et copie le dossier des pilotes dans `C:\Windows\Setup\NTLikeDrivers`.
- Dans l'image, `DevicePath` contient ce dossier, et une commande de la passe specialize installe les pilotes avant une jonction au
  domaine, si NTLike écrit le fichier de réponses.
- `install.sh` met les fichiers en place sur le serveur, `--remove` les retire. Avec `deployment.fog.ssh`, `PublishFogDriversAction`
  envoie les pilotes par SFTP (fichiers modifiés seulement) et lance ce script ; sinon le kit et les pilotes sont dans `{output}\FOG\Drivers`.
- La clé du serveur est comparée à `hostKeyFingerprint` avant tout identifiant. Sans empreinte, l'envoi s'arrête en montrant celle
  du serveur (`FogServerShell.ReadHostKeyAsync`).

## 4. Capture automatique (`Deployment/Fog/Capture`)

1. l'image produite est appliquée sur un disque virtuel (`VirtualDiskPlanner.CreateDisk`) ;
2. une machine Hyper-V de deuxième génération est créée, sans Secure Boot, carte réseau en premier ;
3. l'hôte (adresse MAC de la machine) et l'image sont créés dans FOG, puis la tâche de capture ;
4. la machine démarre, FOS capture, NTLike suit la tâche jusqu'à la fin ou `timeoutMinutes` ;
5. la machine, son disque et l'hôte sont supprimés (`removeWhenDone`).

Windows n'a jamais démarré : sysprep est inutile. `FogCapturePlanner.CaptureOnly` garde du plan les seules étapes de la capture.

## 5. Tests

- Configurations : contenu, encodage et syntaxe PowerShell 5.1. Pendant le développement, `dhcpd -t`, `kea-dhcp4 -t` et
  `dnsmasq --test` ont accepté les fichiers, et `PxeProbe` a reçu le bon fichier pour chaque type dans un réseau isolé.
- Pilotes : scripts exécutés sous bash avec des commandes simulées ; accès SSH contre un vrai sshd local s'il est présent.
- Capture : client FOG simulé, et `[LiveFogFact]` contre un serveur réel.

## 6. Limites

- Les pilotes de `/images/drivers` ne sont pas recopiés par FOG sur les autres nœuds de stockage.
- La capture exige Hyper-V sur l'ordinateur de construction et un commutateur externe relié au réseau de FOG.
- Le script du DHCP de Windows, la création du disque et la machine Hyper-V n'ont pas été exécutés sur un vrai Windows.
- Sous Windows, le pare-feu doit laisser entrer les réponses DHCP (UDP 68) pendant le diagnostic.
