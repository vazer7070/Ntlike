# Windows installé

- La page n'ouvre rien d'elle-même : seule la liste des volumes est lue. « Ouvrir » fait du Windows choisi l'image montée de la session
  (`MountedImageState.Installed`, lecture seule) : les autres pages montrent son contenu.
- `InstalledContext` est partagé par les onglets : `Windows`, `Host`, `Operation`, et `RunAsync(titre, plan, simulation, conséquence)`, qui demande une
  confirmation nommant l'ordinateur, exécute et suit le plan sous les onglets.
- Un onglet = un `Installed…ViewModel` et sa vue `Views/Installed/…View`, reliés par `ViewLocator`.
- « Mettre à niveau » écrit `deployment.upgrade` ; les autres onglets ne changent pas le preset.
- « Secure Boot » lit le micrologiciel et lance une étape de `SecureBootPreparation` ; la page « Secure Boot » y mène (`InstalledContext.ShowTab`).
- Une lecture (comparer, vérifier, contrôler) ne demande rien. Un résultat disparaît quand il n'est plus vrai : autre Windows, preset remplacé, réparation faite.
- Tests : `FakeInstalledHost` (`TestHost.Installed`) rend des réponses préparées et note les appels.
