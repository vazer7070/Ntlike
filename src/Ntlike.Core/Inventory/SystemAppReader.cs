using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Applications système : dossiers de <c>Windows\SystemApps</c> qui ont un manifeste et paquets inscrits dans
/// <c>AppxAllUserStore\InboxApplications</c>, où qu'ils soient.
/// </summary>
internal sealed partial class SystemAppReader(ImageFileTree files, ImageHives hives)
{
    private const string AppsFolder = @"Windows\SystemApps";
    private const string InboxKey = @"Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications";
    private const string Manifest = "AppxManifest.xml";

    /// <summary>Nom affiché quand le manifeste ne donne qu'une référence de ressource (<c>ms-resource:</c>).</summary>
    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1527c705-839a-4832-9118-54d4Bd6a0c89"] = "Sélecteur de fichiers",
        ["c5e2524a-ea46-4f67-841f-6a9465d9d515"] = "Explorateur de fichiers (application)",
        ["E2A4F912-2574-4A75-9BB0-0D023378592B"] = "Choix de l'application par défaut",
        ["F46D4000-FD22-4DB4-AC8E-4E1DDDE828FE"] = "Ajout de dossiers suggérés aux bibliothèques",
        ["Microsoft.AAD.BrokerPlugin"] = "Compte professionnel ou scolaire",
        ["Microsoft.AccountsControl"] = "Choix d'un compte Microsoft",
        ["Microsoft.AsyncTextService"] = "Service de texte asynchrone",
        ["Microsoft.BioEnrollment"] = "Configuration de Windows Hello",
        ["Microsoft.CredDialogHost"] = "Fenêtre d'identification",
        ["Microsoft.ECApp"] = "Commande oculaire",
        ["Microsoft.LockApp"] = "Écran de verrouillage",
        ["Microsoft.MicrosoftEdge"] = "Microsoft Edge (ancienne version)",
        ["Microsoft.MicrosoftEdgeDevToolsClient"] = "Outils de développement d'Edge",
        ["Microsoft.PPIProjection"] = "Connexion d'un écran sans fil",
        ["Microsoft.UI.Xaml.CBS"] = "Bibliothèque WinUI 2",
        ["Microsoft.Win32WebViewHost"] = "Vue web des applications de bureau",
        ["Microsoft.Windows.Apprep.ChxApp"] = "Avertissement SmartScreen",
        ["Microsoft.Windows.AssignedAccessLockApp"] = "Écran de verrouillage du mode plein écran",
        ["Microsoft.Windows.AugLoop.CBS"] = "Suggestions des applications (AugLoop)",
        ["Microsoft.Windows.CallingShellApp"] = "Appels vidéo",
        ["Microsoft.Windows.CapturePicker"] = "Choix de la fenêtre à capturer",
        ["Microsoft.Windows.CloudExperienceHost"] = "Première configuration et comptes",
        ["Microsoft.Windows.ContentDeliveryManager"] = "Contenu Microsoft (publicités, Windows à la une)",
        ["Microsoft.Windows.Cortana"] = "Cortana et recherche",
        ["Microsoft.Windows.HolographicFirstRun"] = "Première utilisation de la réalité mixte",
        ["Microsoft.Windows.NarratorQuickStart"] = "Prise en main du Narrateur",
        ["Microsoft.Windows.OOBENetworkCaptivePortal"] = "Portail captif de la première configuration",
        ["Microsoft.Windows.OOBENetworkConnectionFlow"] = "Connexion réseau de la première configuration",
        ["Microsoft.Windows.ParentalControls"] = "Contrôle parental",
        ["Microsoft.Windows.PeopleExperienceHost"] = "Contacts de la barre des tâches",
        ["Microsoft.Windows.PinningConfirmationDialog"] = "Confirmation d'épinglage",
        ["Microsoft.Windows.PrintQueueActionCenter"] = "File d'attente d'impression",
        ["Microsoft.Windows.Search"] = "Recherche",
        ["Microsoft.Windows.SecHealthUI"] = "Sécurité Windows",
        ["Microsoft.Windows.SecureAssessmentBrowser"] = "Navigateur d'examen",
        ["Microsoft.Windows.ShellExperienceHost"] = "Interface de la barre des tâches",
        ["Microsoft.Windows.StartMenuExperienceHost"] = "Menu Démarrer",
        ["Microsoft.Windows.XGpuEjectDialog"] = "Éjection d'un processeur graphique externe",
        ["Microsoft.WindowsAppRuntime.CBS"] = "Environnement d'exécution Windows App SDK",
        ["Microsoft.WindowsAppRuntime.CBS.1.6"] = "Environnement d'exécution Windows App SDK 1.6",
        ["Microsoft.XboxGameCallableUI"] = "Interface de jeu Xbox",
        ["MicrosoftWindows.Client.AIX"] = "Recall et Click to Do",
        ["MicrosoftWindows.Client.CBS"] = "Fonctionnalités de Windows (barre, recherche, widgets)",
        ["MicrosoftWindows.Client.Core"] = "Composants d'interface de Windows",
        ["MicrosoftWindows.Client.CoreAI"] = "Composants d'IA de Windows",
        ["MicrosoftWindows.Client.FileExp"] = "Explorateur de fichiers (interface)",
        ["MicrosoftWindows.Client.OOBE"] = "Première configuration (interface)",
        ["MicrosoftWindows.Client.Photon"] = "Composants d'interface (Photon)",
        ["MicrosoftWindows.UndockedDevKit"] = "Kit d'interface de Windows",
        ["NcsiUwpApp"] = "Connexion aux portails captifs",
        ["Windows.CBSPreview"] = "Aperçu des codes-barres de l'appareil photo",
        ["windows.immersivecontrolpanel"] = "Paramètres",
        ["Windows.PrintDialog"] = "Boîte de dialogue d'impression",
    };

    public IReadOnlyList<ImageSystemAppInfo> Read(CancellationToken cancellationToken)
    {
        var apps = new Dictionary<string, ImageSystemAppInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in hives.TryOpen(OfflineHiveKind.Software)?.OpenKey(InboxKey)?.EnumerateSubKeys() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = package.GetString("Path") is { } manifest ? IndirectStringResolver.ToImagePath(manifest) : null;
            var folder = path is null ? null : WinPath.GetDirectoryName(path);
            var identity = PackageFullName().Match(package.Name);
            var family = identity.Success ? identity.Groups["name"].Value + "_" + identity.Groups["publisher"].Value : package.Name;
            apps.TryAdd(folder ?? family, Describe(folder, folder is null ? family : WinPath.GetFileName(folder), cancellationToken) with
            {
                PackageFullName = package.Name,
                Version = identity.Success ? identity.Groups["version"].Value : null,
                DisplayName = NameOf(folder, identity.Success ? identity.Groups["name"].Value : package.Name),
                Applications = ApplicationsOf(folder, family),
            });
        }

        foreach (var parent in new[] { AppsFolder, AppsFolder + @"\SxS" })
        {
            foreach (var folder in files.FindDirectory(parent) is { } apparent ? files.Enumerate(apparent).OfType<DirectoryInfo>() : [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = parent + "\\" + folder.Name;
                if (!apps.ContainsKey(path) && files.FindFile(path + "\\" + Manifest) is not null)
                {
                    var (name, version, _, _) = ReadManifest(path);
                    apps.Add(path, Describe(path, folder.Name, cancellationToken) with
                    {
                        Version = version,
                        DisplayName = NameOf(path, name ?? folder.Name.Split('_')[0]),
                        Applications = ApplicationsOf(path, folder.Name),
                    });
                }
            }
        }

        return [.. apps.Values.OrderBy(a => a.FolderName, StringComparer.OrdinalIgnoreCase)];
    }

    private ImageSystemAppInfo Describe(string? path, string folderName, CancellationToken cancellationToken)
    {
        var folder = path is null ? null : files.FindDirectory(path);
        return new ImageSystemAppInfo(folderName)
        {
            RelativePath = folder is null ? null : path,
            SizeBytes = folder is null ? null : files.Measure(folder, cancellationToken),
        };
    }

    private string? NameOf(string? path, string identity) =>
        KnownNames.GetValueOrDefault(identity) ?? ShellPart.Find(identity)?.Title ?? (path is null ? null : ReadManifest(path).DisplayName);

    private IReadOnlyList<string> ApplicationsOf(string? path, string family) =>
        path is null || ShellPart.Find(family) is null ? [] : ReadManifest(path).Applications;

    private (string? Name, string? Version, string? DisplayName, IReadOnlyList<string> Applications) ReadManifest(string folder)
    {
        if (files.TryRead(folder + "\\" + Manifest) is not { } content)
        {
            return (null, null, null, []);
        }

        try
        {
            using var reader = XmlReader.Create(new MemoryStream(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            var identity = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity");
            var name = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties")?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            var applications = root?.Elements().Where(e => e.Name.LocalName == "Applications").Elements().Where(e => e.Name.LocalName == "Application")
                .Select(a => TextOf((string?)a.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("DisplayName")) ?? (string?)a.Attribute("Id"))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return ((string?)identity?.Attribute("Name"), (string?)identity?.Attribute("Version"), TextOf(name), applications ?? []);
        }
        catch (XmlException)
        {
            return (null, null, null, []);
        }

        static string? TextOf(string? text) => string.IsNullOrWhiteSpace(text) || text.Trim().StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : text.Trim();
    }

    [GeneratedRegex("^(?<name>[^_]+)_(?<version>[0-9.]+)_(?<architecture>[^_]*)_(?<resource>[^_]*)_(?<publisher>[a-z0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageFullName();
}
