# Onglet « Abonnement » (Dépôts) et recherche dans les dépôts (Paquets, Logiciels)

## Décisions

- L'enregistrement est une étape du poste, jamais de l'image : une identité par machine. Elle passe avant celles qui lisent des dépôts (`LinuxStage.Repositories`).
- Une clé n'entre ni dans une ligne de commande, ni dans un fichier : `pro` la lit sur son entrée (`--attach-config -`), `SUSEConnect` aussi (`--regcode -`). `subscription-manager` ne sait pas le faire : il est lancé par son interpréteur, qui reçoit les arguments par l'entrée standard.
- Elle n'est dans le fichier de réponses (`LinuxRegistrationAnswers`) que si l'installeur ne trouve pas ses paquets sans elle. L'étape du poste reste : elle trouve la machine enregistrée et règle ce qui est activé.
- L'onglet n'existe que pour Ubuntu, la famille Red Hat (Satellite et Foreman servent aussi AlmaLinux et Rocky) et SUSE Linux Enterprise, ou si le preset contient un abonnement. Sans image, « Éditeur » choisit les noms des champs.
- Les dépôts sont lus par le gestionnaire de paquets de l'image, dans son système, avec les dépôts du preset (`LinuxPackageIndexReader`) : ce qui est montré est ce que la construction pourra installer.
- La liste est rangée par image et par dépôts (`LinuxPackageIndexStore`, un fichier `.tsv.gz` par clé) ; changer un dépôt la fait relire. Pages, analyse et construction lisent la même (`LinuxAvailablePackages` dans l'application).
- Sans liste lue, aucun nom n'est contrôlé : rien ne se télécharge sans « Rechercher… » ou « Actualiser ».
- La construction contrôle tous les noms d'un coup avant les étapes longues, liste lue ou non.

## Limites

- Une image qui ne contient que son installeur montre les paquets de son support ; aucun nom n'est alors dit introuvable.
- Seul le premier système que le preset modifie est lu.
- Un nom suivi d'une version est contrôlé par son nom.
- L'installeur de RHEL ne prend qu'une clé d'activation ; celui de SUSE ne reçoit pas l'autorité de certification d'un serveur RMT.
- Une extension SUSE qui demande son propre code (LTSS, HA) s'ajoute par une commande libre.
