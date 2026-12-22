using Ntlike.Core.Catalog;

namespace Ntlike.App.Services.Remove;

/// <summary>Application système connue de <c>Windows\SystemApps</c>.</summary>
/// <param name="Folder">Nom du dossier.</param>
/// <param name="Effect">Conséquence du retrait, si elle n'est pas évidente.</param>
public sealed record KnownSystemApp(string Folder, string Name, RiskLevel Risk, string? Effect = null, int? MaxBuild = null, int? MinBuild = null)
{
    public bool AppliesToBuild(int? build) =>
        build is null || ((MinBuild is null || build >= MinBuild) && (MaxBuild is null || build <= MaxBuild));
}

/// <summary>Noms français et risques des applications système, d'après une image Windows 11 25H2 et les images Windows 10.</summary>
public static class SystemAppDirectory
{
    private const string Inbox = "_cw5n1h2txyewy";
    private const string Store = "_8wekyb3d8bbwe";
    private const int Windows11 = 22000;

    public static IReadOnlyList<KnownSystemApp> Entries { get; } =
    [
        new("Microsoft.AAD.BrokerPlugin" + Inbox, "Compte professionnel ou scolaire", RiskLevel.Risky, "Plus de connexion Microsoft Entra ID ni Microsoft 365."),
        new("Microsoft.AccountsControl" + Inbox, "Choix d'un compte", RiskLevel.Risky, "Plus d'ajout de compte dans les applications."),
        new("Microsoft.AsyncTextService" + Store, "Service de texte", RiskLevel.Caution),
        new("Microsoft.BioEnrollment" + Inbox, "Configuration de Windows Hello", RiskLevel.Caution, "Plus d'inscription du visage ni des empreintes."),
        new("Microsoft.CredDialogHost" + Inbox, "Demande d'identifiants", RiskLevel.Risky, "Plus de saisie de code PIN ni d'identifiants Windows Hello."),
        new("Microsoft.ECApp" + Store, "Contrôle oculaire", RiskLevel.Safe),
        new("Microsoft.LockApp" + Inbox, "Écran de verrouillage", RiskLevel.Risky, "La session s'ouvre directement sur l'écran de connexion."),
        new("Microsoft.MicrosoftEdge" + Store, "Microsoft Edge (ancienne version)", RiskLevel.Safe, MaxBuild: 19045),
        new("Microsoft.MicrosoftEdgeDevToolsClient" + Store, "Outils de développement Edge", RiskLevel.Safe),
        new("Microsoft.UI.Xaml.CBS" + Store, "Bibliothèque WinUI", RiskLevel.Dangerous, "L'interface de Windows en dépend.", MinBuild: Windows11),
        new("Microsoft.Win32WebViewHost" + Inbox, "Affichage web des applications", RiskLevel.Caution),
        new("Microsoft.Windows.AddSuggestedFoldersToLibraryDialog" + Inbox, "Dossiers suggérés des bibliothèques", RiskLevel.Safe),
        new("Microsoft.Windows.AppRep.ChxApp" + Inbox, "Avertissements SmartScreen", RiskLevel.Caution, "Plus d'avertissement avant une application inconnue."),
        new("Microsoft.Windows.AppResolverUX" + Inbox, "Choix d'une application", RiskLevel.Caution, "Plus de fenêtre « Ouvrir avec »."),
        new("Microsoft.Windows.AssignedAccessLockApp" + Inbox, "Mode plein écran (kiosque)", RiskLevel.Safe),
        new("Microsoft.Windows.AugLoop.CBS" + Store, "Service AugLoop", RiskLevel.Safe, MinBuild: Windows11),
        new("Microsoft.Windows.CapturePicker" + Inbox, "Sélecteur de capture d'écran", RiskLevel.Caution),
        new("Microsoft.Windows.CloudExperienceHost" + Inbox, "Première configuration", RiskLevel.Dangerous, "La première configuration (OOBE) échoue ; plus de Windows Hello."),
        new("Microsoft.Windows.ContentDeliveryManager" + Inbox, "Suggestions et Windows à la une", RiskLevel.Safe, "Plus d'images à la une ni d'applications suggérées."),
        new("Microsoft.Windows.FileExplorer" + Inbox, "Explorateur (version tactile)", RiskLevel.Caution),
        new("Microsoft.Windows.FilePicker" + Inbox, "Sélecteur de fichiers", RiskLevel.Risky, "Les applications du Store ne peuvent plus ouvrir de fichier."),
        new("Microsoft.Windows.NarratorQuickStart" + Store, "Démarrage rapide du Narrateur", RiskLevel.Safe),
        new("Microsoft.Windows.OOBENetworkCaptivePortal" + Inbox, "Portail captif de la première configuration", RiskLevel.Safe),
        new("Microsoft.Windows.OOBENetworkConnectionFlow" + Inbox, "Réseau de la première configuration", RiskLevel.Risky, "Plus de choix du réseau pendant la première configuration."),
        new("Microsoft.Windows.ParentalControls" + Inbox, "Contrôle parental", RiskLevel.Safe),
        new("Microsoft.Windows.PeopleExperienceHost" + Inbox, "Contacts", RiskLevel.Safe),
        new("Microsoft.Windows.PinningConfirmationDialog" + Inbox, "Confirmation d'épinglage", RiskLevel.Safe),
        new("Microsoft.Windows.PrintQueueActionCenter" + Inbox, "File d'attente d'impression", RiskLevel.Caution, MinBuild: Windows11),
        new("Microsoft.Windows.Search" + Inbox, "Recherche", RiskLevel.Risky, "Plus de recherche dans la barre des tâches ni le menu Démarrer.", MaxBuild: 19045),
        new("Microsoft.Windows.SecureAssessmentBrowser" + Inbox, "Passer un test", RiskLevel.Safe),
        new("Microsoft.Windows.SecHealthUI" + Inbox, "Sécurité Windows", RiskLevel.Caution, MaxBuild: 19045),
        new("Microsoft.Windows.StartMenuExperienceHost" + Inbox, "Menu Démarrer", RiskLevel.Dangerous, "Plus de menu Démarrer."),
        new("Microsoft.Windows.XGpuEjectDialog" + Inbox, "Éjection d'une carte graphique externe", RiskLevel.Safe),
        new("Microsoft.WindowsAppRuntime.CBS" + Store, "Windows App Runtime", RiskLevel.Dangerous, "L'interface de Windows en dépend.", MinBuild: Windows11),
        new("Microsoft.WindowsAppRuntime.vNext.CBS" + Store, "Windows App Runtime (suivant)", RiskLevel.Dangerous, "L'interface de Windows en dépend.", MinBuild: Windows11),
        new("Microsoft.XboxGameCallableUI" + Inbox, "Interface de jeu Xbox", RiskLevel.Safe),
        new("MicrosoftWindows.Client.AIX" + Inbox, "Fonctions d'intelligence artificielle", RiskLevel.Caution, MinBuild: Windows11),
        new("MicrosoftWindows.Client.CBS" + Inbox, "Barre des tâches, recherche et widgets", RiskLevel.Dangerous, "Le bureau de Windows ne fonctionne plus."),
        new("MicrosoftWindows.Client.Core" + Inbox, "Composants du bureau", RiskLevel.Dangerous, "Le bureau de Windows ne fonctionne plus.", MinBuild: Windows11),
        new("MicrosoftWindows.Client.CoreAI" + Inbox, "Composants d'intelligence artificielle", RiskLevel.Caution, "Plus de Recall ni de Click to Do.", MinBuild: Windows11),
        new("MicrosoftWindows.Client.FileExp" + Inbox, "Explorateur de fichiers", RiskLevel.Dangerous, "L'Explorateur perd son interface.", MinBuild: Windows11),
        new("MicrosoftWindows.Client.OOBE" + Inbox, "Interface de la première configuration", RiskLevel.Dangerous, "La première configuration (OOBE) échoue.", MinBuild: Windows11),
        new("MicrosoftWindows.Client.Photon" + Inbox, "Composants Photon", RiskLevel.Risky, MinBuild: Windows11),
        new("MicrosoftWindows.UndockedDevKit" + Inbox, "Kit de développement du bureau", RiskLevel.Risky),
        new("NcsiUwpApp" + Store, "Détection de la connexion Internet", RiskLevel.Caution),
        new("ParentalControls" + Inbox, "Contrôle parental", RiskLevel.Safe),
        new("ShellExperienceHost" + Inbox, "Zone de notification et calendrier", RiskLevel.Dangerous, "Le bureau de Windows ne fonctionne plus."),
        new("Windows.CBSPreview" + Inbox, "Aperçu des composants", RiskLevel.Safe),
        new("Windows.PrintDialog" + Inbox, "Fenêtre d'impression", RiskLevel.Caution, "Les applications du Store ne peuvent plus imprimer."),
    ];

    public static KnownSystemApp? Find(string? folder) =>
        folder is null ? null : Entries.FirstOrDefault(e => string.Equals(e.Folder, folder.Trim(), StringComparison.OrdinalIgnoreCase));
}
