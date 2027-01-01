# Un utilisateur fait de code

`tests/Ntlike.Gui.Tests/Journey` ouvre la vraie fenêtre et s'en sert comme une personne. Le même parcours joue à deux endroits :

| Où | Image et programmes | Lancement |
|---|---|---|
| `WindowJourneyTests` | image simulée de `GuiSession`, DISM et processus simulés | essai ordinaire de `Ntlike.Gui.Tests` |
| `RealJourney` | `App.CreateServices`, vraie image, vrai DISM | `Ntlike.Gui.Tests.exe --real …`, lancé par `tests/EndToEnd/Test-Window.ps1`, mode **fenetre** |

## Règles

- `WindowUser` trouve un contrôle par le nom qu'un lecteur d'écran lit, sur la page affichée, et agit par son `AutomationPeer`. Un contrôle
  désactivé, caché ou absent est un échec. Aucune commande de ViewModel n'est exécutée, aucune propriété n'est changée.
- Un contrôle sans nom ne se laisse pas trouver : lui donner un `AutomationProperties.Name`, qui sert aussi aux lecteurs d'écran.
- `PlannedDialogs` répond aux boîtes de Windows et aux questions, annoncées par `Expect(titre, réponse)` avant le clic. Une question que
  personne n'attend est un échec, son texte entier dans le journal ; une question annoncée qui ne vient pas aussi.
- `IShellService` note ce qui devait s'ouvrir (Explorateur, navigateur) sans le lancer. Réglages, historique, caches et espace de travail
  sont dans le dossier de l'essai. Tout le reste est le programme.
- Avant de compter une liste, de quitter une page ou de fermer la fenêtre, `WaitForRest` attend la fin de sa lecture. La variante **leger** quitte exprès
  des pages pendant la leur (`Leave`), puis ferme la fenêtre de même (`CloseWhileReading`) : il ne doit rester ni image montée, ni ruche chargée.
- Un essai ordinaire ne dépend d'aucune durée : ses programmes et son serveur simulés attendent que l'utilisateur ait vu la barre avancer,
  ouvert d'autres pages ou annulé (`SlowPrograms`, `LocalPublisher.Seen`).
- L'écran d'un ordinateur de GitHub peut être petit (1024 × 768) : des colonnes y sont cachées. Une ligne se reconnaît donc aussi à ce qu'elle reste seule
  après une recherche (`Only`), pas seulement à son identité ; `The_window_is_used_on_a_small_screen` joue le parcours à cette taille.
- Le nombre de lignes et les noms attendus (`ImageFacts`) viennent de DISM et du registre, lus par le script, jamais de NTLike.

## Ce qui est surveillé tout du long

`Heartbeat` envoie un message au fil de la fenêtre toutes les 50 ms : au-delà de 250 ms, l'attente est écrite avec la page et l'action ;
au-delà de 2 s, c'est un échec (30 s dans un essai ordinaire, sur un ordinateur occupé à autre chose). Une erreur de liaison, une
exception, une erreur du journal d'activité, une boîte de message du programme et, hors de `--part telechargement`, tout contact avec un
autre ordinateur sont aussi des échecs.

La fenêtre ne contacte rien d'elle-même au démarrage. La page « Télécharger » lit ses listes dès qu'elle s'ouvre : le parcours ne l'ouvre
que dans sa propre partie.

## Ajouter une étape

1. Une méthode dans `WindowJourney` : `Go("Page")`, puis `user.Click`, `Check`, `Pick`, `Type`… avec le texte affiché.
2. `user.Wait("ce qui est attendu", () => …)` après chaque action ; jamais de durée fixe.
3. `log.Check(…)` pour ce qui doit être vrai. Une exception (`UserException`) arrête l'étape et celles qui en ont besoin.
4. `Step("Nom", Méthode, étapes nécessaires)` dans `Run`.
5. Le script relit le résultat sans NTLike (`Confirm-Result`).

Parties de `--real` : `parcours`, `telechargement` (avec `--esd FICHIER`, `LocalPublisher` remplace les serveurs), `coupure` (reprend une
construction, puis meurt), `abandon`.
