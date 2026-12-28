# Pages « WDS » et « Kit réseau »

## Décisions

- Le serveur WDS n'est lu ou modifié qu'à la demande. Changer de serveur ou de preset oublie ce qui a été lu.
- Lecture et commandes passent par Windows PowerShell 5.1, sur place ou par WinRM (`WdsServerClient`). La réponse est un JSON en base64 : elle ne dépend pas de la langue du serveur.
- Les actions sur le serveur sont des lignes `wdsutil` (`WdsCommands`). Une ligne libre couvre le reste ; la sortie s'affiche sous la page.
- NTLike n'autorise jamais le mode mains libres (CVE-2026-0386). L'option du preset ne change que le fichier du client et la commande copiée (`-Force`) ; la page sait le bloquer.
- WDS et DHCP sur le même serveur : par défaut, WDS prend le port 67 et le serveur DHCP ne répond plus. La page le signale et le corrige (`/UseDhcpPorts:No /DhcpOption60:Yes`, puis redémarrage des deux services) ; « Initialiser… » le fait d'office.
- Scripts et kit hors construction : `WdsNetworkKitPlans` établit le plan complet sur une copie du preset, puis garde les étapes voulues. Les fichiers sont donc ceux d'une construction.
- Seuls les mots de passe présents dans ces étapes sont demandés. L'aperçu les masque sans les lire.
- « Image à importer » et « Image à copier » ne sont pas enregistrées dans le preset : elles remplacent l'image construite pour cette seule opération.
- Un export remplace les chemins de l'espace de travail par ceux du dossier choisi et fonctionne sans Windows ni droits d'administrateur.
- « Pilotes » et « Menu » modifient le dossier du kit ou le partage publié. Une construction n'y touche pas : elle n'écrit que `menu.txt`, jamais `menu-local.txt`.
- Le disque du kit suit la règle commune (docs/dev/modules/f-deployment.md, § 5.5) ; « Demander confirmation » s'y ajoute.
- Les titres du menu perdent leurs accents, que la console de WinPE n'affiche pas.
- Les remarques de niveau « information » ne sont pas montrées : elles répètent les réglages.

## Limites

- La réponse PXE et la multidiffusion agissent sur le serveur ; le preset n'a pas de champ pour elles.
- Les multidiffusions sont montrées telles que `wdsutil` les écrit, sans liste.
- Le nom d'un dossier de pilotes doit être exactement le `SystemProductName` du poste, sans caractère interdit dans un nom de fichier.
- Sans ADK ni `boot.wim`, le kit est construit sans WinPE ; le résultat le dit.
- L'état, les commandes et l'installation du rôle n'ont pas été essayés sur un vrai serveur WDS.
