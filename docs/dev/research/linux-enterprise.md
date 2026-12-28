# Active Directory pour une image Linux : jonction, comptes, droits

Recherche du 2026-12-23. **[E]** = essayé ici et vérifié. **[S]** = documentation de l'outil ou connaissance générale, non essayé ici : à vérifier avant de s'y fier. **[web]** = lu en ligne. **[N]** = non essayé.
Contrôleur : Samba AD 4.23.6 (Ubuntu 26.04) dans son propre espace de noms, domaine `essai.ntlike.test`. Postes : racine du serveur Ubuntu 26.04.1 démarrée avec systemd dans un espace de noms (pas de machine virtuelle). adcli 0.9.2, winbind 4.23.6.
**Aucun Active Directory de Microsoft ni aucun `djoin.exe` réel n'a servi.** Points 5 à 7 de la liste de recherche (comptes locaux, certificats, Wi-Fi, pare-feu…) : autres domaines, rien ici.

## 1. L'essentiel

- **Tout sauf la jonction s'écrit d'avance dans l'image** : `krb5.conf`, `sssd.conf` (ou `smb.conf`), PAM, nsswitch, sudoers, polkit, serveurs de temps. Il ne reste au premier démarrage qu'une commande. **[E]**
- **Trois moyens** : compte autorisé à joindre ; mot de passe à usage unique d'un compte préparé ; clés (`keytab`) d'un nom connu, tirées au besoin d'un fichier de `djoin`. Les deux derniers ne mettent aucun compte du domaine dans l'image. **[E]**
- Jonction par le vrai plan de NTLike, au premier démarrage, nom tiré au hasard : 7 à 8 s, puis plus aucun mot de passe sur le disque ni dans le journal. **[E]**
- SSSD par défaut. winbind quand il est demandé, mais il lui faut un compte ou un fichier `djoin` (§ 5). **[E]**

## 2. Ce qui a été prouvé

Pour chaque ligne : `id`, `pamtester` accepté (utilisateur et membre d'un groupe) et refusé, sudo pour les seuls administrateurs, ordinateur dans la bonne unité d'organisation, sous son nom définitif.

| Client | Moyen | Moment | Résultat |
|---|---|---|---|
| SSSD | compte, par `adcli` | premier démarrage | joint **[E]** |
| SSSD | compte, par `net ads` (sans adcli), noms complets | premier démarrage | joint **[E]** |
| SSSD | compte | fin de l'installation | joint **[E]** (étape lancée au moment `install`, sans vrai installateur) |
| SSSD | compte, DNS du domaine | construction, puis renouvellement au démarrage | joint **[E]** |
| SSSD | mot de passe à usage unique | premier démarrage | joint ; mauvais mot de passe : « Jonction refusée : mot de passe refusé » **[E]** |
| SSSD | clés d'un fichier au format `djoin` fait par Samba | hors ligne, puis renouvellement | joint **[E]** |
| winbind | compte | premier démarrage | joint, `wbinfo -t` bon, DNS inscrit **[E]** |
| winbind | fichier au format `djoin` fait par Samba | hors ligne, réseau coupé à la construction | joint **[E]** |

- Hors connexion : un compte déjà venu ouvre sa session, un mauvais mot de passe est refusé. **[E]**
- Stratégies de groupe (`ad_gpo_access_control = enforcing`), `uidNumber`/`gidNumber`, `NOPASSWD`, shell et lignes libres : configuration acceptée et session ouverte. **[E]** Refus par une vraie stratégie « Interdire l'ouverture de session » : **[N]**.

## 3. Outils de jonction

| | Mot de passe | Remarques |
|---|---|---|
| `adcli join` | entrée standard (`--stdin-password`) | OU, nom, `--host-fqdn` ; écrit les clés. Moyen retenu. **[E]** |
| `net ads join` | descripteur nommé par `PASSWD_FD` | **relit le mot de passe à chaque connexion** : le servir en boucle. OU au format `Postes/Linux`. **[E]** |
| `realm join` | entrée standard | refait `sssd.conf` et PAM à sa façon : contraire à des fichiers écrits d'avance, non retenu. **[S]** |

- `adcli join --one-time-password` ne lit le mot de passe que **sur la ligne de commande**, visible de tous. NTLike le change en clé avec `ktutil` (sel `REALMhostnom.domaine`, versions AES 256 et 128), puis `adcli update --computer-password-lifetime=0` pose aussitôt un mot de passe neuf. **[E]**
- Compte réinitialisé dans l'annuaire : son mot de passe est le nom de l'ordinateur en minuscules. **[S]**
- Messages d'échec : reconnus dans la sortie en anglais (`LC_ALL=C`) ; un refus définitif (mot de passe, compte, droits, OU) arrête les tentatives, une panne de réseau les poursuit. Mot de passe refusé **[E]**, les autres **[N]**.
- Nom court (« NetBIOS ») coupé à 15 caractères ; `dNSHostName` garde le nom complet. `adcli update` ne corrige pas un `dNSHostName` déjà faux dans l'annuaire. **[E]**
- Sur un compte préparé, l'ordinateur n'a pas toujours le droit d'écrire `operatingSystem` : « Insufficient access », sans effet sur la jonction. **[E]**

## 4. Fichier de `djoin /provision`

- Base64 d'une structure NDR `ODJ_PROVISION_DATA` : domaine, nom du poste, mot de passe de l'ordinateur en clair, SID. NTLike la lit lui-même et calcule les clés AES. **[E, fichiers produits par Samba seulement]**
- Le fichier vaut un mot de passe : il ne quitte pas les secrets du plan, et le mot de passe est renouvelé au premier démarrage. **[E]**
- winbind : `net offlinejoin requestodj` exige le bon `workgroup` et, sans contrôleur, `kerberos method = secrets only` le temps de la commande. **[E]**

## 5. SSSD et winbind

- `config_file_version` n'est plus admis par SSSD 2.12. `use_fully_qualified_names` veut `True`/`False`. **[E]**
- Ubuntu démarre chaque service de SSSD par un « socket » ; `sssd-pac.socket` échoue alors avec Active Directory : désactivé. **[E]**
- **winbind ne sait pas partir d'une clé seule** : `secrets.tdb` lui manque, `net changesecretpw` refuse de la créer et le compte de l'ordinateur ne peut pas se joindre lui-même. D'où les remarques NTL-LDOM-124 et 007. **[E]**
- winbind n'applique la liste des comptes acceptés qu'à la **saisie d'un mot de passe** : une clé SSH ou un `su` lancé par root passe. SSSD filtre partout. **[E]**
- DNS dynamique : inscription par winbind à la jonction **[E]** ; `nsupdate` avec les clés du poste **[E]** ; inscription périodique par SSSD programmée, mais **jamais observée** dans le DNS **[N]**.

## 6. Par famille

La configuration a été appliquée dans la racine de chaque système ; **la jonction réelle n'a été faite que sur Ubuntu 26.04**, les dépôts des autres n'étant pas accessibles d'ici : leurs noms de paquets sont **[S]**.

| Système | PAM et nsswitch | Essai |
|---|---|---|
| Ubuntu 26.04 | `pam-auth-update --package --enable sss mkhomedir` | paquets, configuration, jonction **[E]** |
| Debian 13, Mint 22 | idem | configuration **[E]** |
| Fedora | `authselect select sssd|winbind … --force` | configuration **[E]** |
| Rocky 9, AlmaLinux 10 | authselect absent de la racine essayée : averti, PAM inchangé (le paquet est ajouté par l'étape précédente) | configuration **[E]**, authselect **[N]** |
| openSUSE Leap, Tumbleweed | pam-config absent de la racine essayée : averti | configuration **[E]**, pam-config **[N]** |
| Arch | `system-auth` modifié : `pam_unix` d'abord, puis `pam_sss` | comptes locaux (`su`, `passwd`) toujours bons **[E]** |

- authselect fait de `nsswitch.conf` un **lien** : `sed -i` sans `--follow-symlinks` le remplace par un fichier. **[E]**
- adcli manque aux dépôts d'Arch (AUR seulement) et d'openSUSE Leap 16 : `net ads` le remplace. **[web]**
- openSUSE : `Defaults targetpw` demande le mot de passe de root ; `!targetpw` pour les administrateurs du domaine. **[S]**

## 7. Heure et noms

- Kerberos refuse plus de cinq minutes d'écart. L'heure d'un contrôleur se lit sans compte dans l'attribut LDAP `currentTime`. Lecture et calcul de l'écart **[E]** ; mise à l'heure par `date -s` essayée avec une commande simulée seulement **[N]**.
- **L'horloge n'est pas isolée par un espace de noms** : `date -s` dans une « machine » d'essai change celle de tout l'hôte. Retirer `CAP_SYS_TIME` avant tout essai. **[E, à nos dépens]**
- Contrôleurs peu précis : `maxdistance 16.0` (chrony), `RootDistanceMaxSec=30` (timesyncd). **[S]**
- Domaine en `.local` : `mdns4_minimal [NOTFOUND=return]` de nsswitch empêche le DNS de répondre ; NTLike retire ce `return`. **[S]**

## 8. Hors d'Active Directory

- **FreeIPA** : `ipa-client-install --unattended --password MOTDEPASSE` (à usage unique, compte créé par `ipa host-add --random`). Annuaire **LDAP** seul : `id_provider = ldap` de SSSD. Possibles par un script libre ; pas de réglage dans NTLike. **[N]**
- **Microsoft Entra ID** : himmelblau (PAM et NSS, inscription du poste) et aad-auth de Canonical existent, chacun avec ses dépôts **[web]**. À ma connaissance, l'inscription passe par la connexion d'une personne (navigateur ou code), donc pas de jonction sans intervention **[N]**. Aucune option dans NTLike.

## 9. Pour refaire les essais

- Chercher un secret dans le journal : `journalctl -o json --all`, pas seulement les messages. systemd y garde la **ligne de commande** (`_CMDLINE`) de chaque programme : `su -c "echo MOTDEPASSE | sudo -S …"` dans le script d'essai l'y laisse. **[E]**
- Un compte qui a `unixHomeDirectory` dans l'annuaire garde ce dossier personnel ; le modèle ne sert qu'aux autres (`fallback_homedir`). **[E]**
- Les couches de l'ISO montées pour le laboratoire empêchent les autres programmes de les monter : tout démonter dès la fin. **[E]**
