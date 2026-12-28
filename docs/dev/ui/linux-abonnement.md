# Onglet « Abonnement » (Dépôts) et recherche dans les dépôts (Paquets, Logiciels)

## Décisions

- L'enregistrement est une étape du poste, jamais de l'image : une identité par machine. Elle passe avant celles qui lisent des dépôts (`LinuxStage.Repositories`).
- Une clé n'entre ni dans une ligne de commande, ni dans un fichier : `pro` la lit sur son entrée (`--attach-config -`), `SUSEConnect` aussi (`--regcode -`). `subscription-manager` ne sait pas le faire : il est lancé par son interpréteur, qui reçoit les arguments par l'entrée standard.
- Les premières versions du `SUSEConnect` actuel prennent « - » pour le code : il leur est donné par leur ligne de commande, `/proc` caché aux autres comptes le temps de l'enregistrement.
- Le proxy est gardé par Ubuntu Pro et par Red Hat, sauf s'il a un mot de passe : leurs fichiers sont lisibles.
- Depuis SUSE Linux Enterprise 15, le produit seul n'a pas de paquets : `suse_register` nomme ses modules de base. Ceux de `enable` restent à l'étape du poste, où un échec n'arrête pas l'installation.
- Elle n'est dans le fichier de réponses (`LinuxRegistrationAnswers`) que si l'installeur ne trouve pas ses paquets sans elle. L'étape du poste reste : elle trouve la machine enregistrée et règle ce qui est activé.
- L'onglet n'existe que pour Ubuntu, la famille Red Hat (Satellite et Foreman servent aussi AlmaLinux et Rocky) et SUSE Linux Enterprise, ou si le preset contient un abonnement. Sans image, « Éditeur » choisit les noms des champs.
- Les dépôts sont lus par le gestionnaire de paquets de l'image, dans son système, avec les dépôts du preset (`LinuxPackageIndexReader`) : ce qui est montré est ce que la construction pourra installer.
- Une image sans système à ouvrir (installeur Debian, Anaconda, installeur SUSE) est lue d'ici : son support, les dépôts que son poste aura et ceux du preset (`LinuxPackageIndexSources`, `ntl_index_media`). Une liste à qui il manque un dépôt le dit (`partial`) ; aucun nom n'est alors dit introuvable.
- Un nom d'une autre architecture (`wine32:i386`) la fait accepter par l'image (`ntl_packages_architectures`) ; l'analyse ne le juge que si l'image l'acceptait déjà.
- Un nom que plusieurs paquets fournissent (`mail-transport-agent`) est refusé par apt : le contrôle le dit, avec les paquets à choisir.
- La liste est rangée par image et par dépôts (`LinuxPackageIndexStore`, un fichier `.tsv.gz` par clé) ; changer un dépôt la fait relire. Pages, analyse et construction lisent la même (`LinuxAvailablePackages` dans l'application).
- Sans liste lue, aucun nom n'est contrôlé : rien ne se télécharge sans « Rechercher… » ou « Actualiser ».
- La construction contrôle tous les noms d'un coup avant les étapes longues, liste lue ou non.

## Limites

- RHEL et SUSE Linux Enterprise n'ouvrent leurs dépôts qu'aux abonnés : seul le support de leur installeur est lu.
- Seul le premier système que le preset modifie est lu.
- Un nom suivi d'une version est contrôlé par son nom.
- L'installeur de RHEL ne prend qu'une clé d'activation ; celui de SUSE ne reçoit pas l'autorité de certification d'un serveur RMT.
- Une extension SUSE qui demande son propre code (LTSS, HA) s'ajoute par une commande libre.
