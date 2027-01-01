using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Règles <c>NTL-POST-1xx</c> : logiciels, scripts et réglages de la post-installation.</summary>
    private sealed partial class Checker
    {
        private void CheckPostSetup()
        {
            if (P.PostSetup is not { } ps)
            {
                return;
            }

            var firstLogon = new List<string>();
            var restarts = new List<(PostSetupPhase Phase, string Path)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, software) in Items(ps.Software).Where(s => s.Item.Enabled))
            {
                CheckSoftware(ps, software, Index("postSetup.software", i), i, names, firstLogon, restarts);
            }

            if (Items(ps.Software).Any(s => s.Item is { Enabled: true, Kind: SoftwareKind.Chocolatey }) && PostSetupAnalyzer.ChocolateyAddressSeverity(ps.ChocolateyBootstrapUrl) is { } severity)
            {
                Report(
                    severity,
                    severity == IssueSeverity.Error ? "NTL-POST-125" : "NTL-POST-134",
                    "postSetup.chocolateyBootstrapUrl",
                    severity == IssueSeverity.Error ? "Script de Chocolatey : adresse https sans identifiants attendue." : "Script de Chocolatey : adresse http, le script peut être modifié en chemin.");
            }

            names.Clear();
            foreach (var (i, script) in Items(ps.Scripts).Where(s => s.Item.Enabled))
            {
                CheckScript(script, Index("postSetup.scripts", i), i, names, firstLogon, restarts);
            }

            CheckRestarts(ps, restarts);
            if (firstLogon.Count > 0 && !GeneratedAnswerFile)
            {
                Report(
                    IssueSeverity.Warning,
                    UsesCustomAnswerFile ? "NTL-POST-110" : "NTL-POST-109",
                    "postSetup",
                    (UsesCustomAnswerFile ? "Fichier de réponses personnalisé" : "Sans fichier de réponses") + ", « firstLogon » attend la session d'un administrateur.",
                    $"Éléments : {FormatList(firstLogon)}. Une valeur RunOnce lance le script ; choisissez « setupComplete » si une session n'est pas nécessaire"
                    + (UsesCustomAnswerFile ? "." : ", ou activez « unattend »."));
            }

            if (ps.WaitForNetwork && ps.NetworkTimeoutSeconds < 1)
            {
                Report(IssueSeverity.Error, "NTL-POST-118", "postSetup.networkTimeoutSeconds", "Attente du réseau : au moins 1 seconde.");
            }

            if (PostSetupAnalyzer.NormalizeLogDirectory(ps.LogDirectory) is null)
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-POST-119",
                    "postSetup.logDirectory",
                    "Journaux : chemin local sans accent attendu, le dossier par défaut sera utilisé.",
                    $"Refusé : {Show(ps.LogDirectory)}. Attendu : un chemin absolu, sans « & | < > ^ \" ! ». Par défaut : {PostSetupPaths.DefaultLogDirectory}.");
            }

            CheckComputerReport(ps.Report);
        }

        private void CheckComputerReport(ComputerReportOptions report)
        {
            if (!report.Enabled)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(report.Folder))
            {
                if (P.System == PresetSystem.Linux)
                {
                    Info("NTL-RAP-105", "postSetup.report.folder", "Dossier des rapports : sans effet sur une image Linux.", "Les ordinateurs Linux rendent leur rapport par FOG.");
                }
                else if (ComputerReportScript.NormalizeFolder(report.Folder) is null)
                {
                    Report(IssueSeverity.Warning, "NTL-RAP-101", "postSetup.report.folder", "Dossier des rapports : chemin réseau attendu, il sera ignoré.", $"Refusé : {Show(report.Folder)}. Attendu : \\\\serveur\\partage\\dossier.");
                }
                else if (P.Domain.Mode is DomainJoinMode.None or DomainJoinMode.Workgroup && P.Deployment.Fog is not { Enabled: true, Publish.ActiveDirectoryDefaults: true })
                {
                    Report(IssueSeverity.Warning, "NTL-RAP-102", "postSetup.report.folder", "Dossier des rapports : sans domaine, le partage doit accepter les anonymes.", "Le rapport est déposé avec le compte de l'ordinateur, que seul un membre du domaine peut reconnaître.");
                }
            }

            if (report.SendToFog && P.Deployment.Fog is { Enabled: true } fog)
            {
                if (!fog.GenerateSnapins && !fog.Publish.Enabled)
                {
                    Report(IssueSeverity.Warning, "NTL-RAP-103", "postSetup.report.sendToFog", "Rapports vers FOG : leur snapin n'est ni produit ni publié.", "Demandez les snapins ou la publication sur le serveur dans l'intégration FOG.");
                }

                if (!fog.InstallClient)
                {
                    Report(IssueSeverity.Info, "NTL-RAP-104", "postSetup.report.sendToFog", "Rapports vers FOG : le client FOG n'est pas dans l'image.", "C'est lui qui lance le snapin du rapport.");
                }
            }
        }

        private void CheckSoftware(PostSetupOptions ps, SoftwareItem software, string path, int index, HashSet<string> names, List<string> firstLogon, List<(PostSetupPhase Phase, string Path)> restarts)
        {
            var label = Has(software.Name) ? Brief(software.Name) : $"Logiciel n° {Number(index + 1)}";
            void Item(IssueSeverity severity, string code, string property, string message, string? detail = null) =>
                Report(severity, code, property.Length == 0 ? path : path + "." + property, $"{label} : {message}", detail);
            if (!Has(software.Name))
            {
                Item(IssueSeverity.Warning, "NTL-POST-101", "name", "sans nom.", "Les journaux lui donneront un nom générique.");
            }
            else if (!names.Add(software.Name.Trim()))
            {
                Item(IssueSeverity.Warning, "NTL-POST-102", "name", "nom déjà utilisé.");
            }

            var source = software.Source?.Trim();
            var isUrl = Has(source) && source.Contains("://", StringComparison.Ordinal);
            var isPackage = software.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey;
            switch (software.Kind)
            {
                case SoftwareKind.Msi or SoftwareKind.Exe or SoftwareKind.Msix or SoftwareKind.PowerShell or SoftwareKind.Registry when !Has(source):
                    Item(IssueSeverity.Error, "NTL-POST-103", "source", "fichier à indiquer.");
                    break;
                case SoftwareKind.Command when !Has(software.Arguments) && !Has(source):
                    Item(IssueSeverity.Error, "NTL-POST-103", "arguments", "fichier ou commande à indiquer.");
                    break;
                case SoftwareKind.Winget or SoftwareKind.Chocolatey when !Has(software.PackageId):
                    Item(IssueSeverity.Error, "NTL-POST-104", "packageId", "identifiant du paquet à indiquer.");
                    break;
                case SoftwareKind.Winget or SoftwareKind.Chocolatey when !PostSetupAnalyzer.IsPackageId(software.PackageId!):
                    Item(IssueSeverity.Error, "NTL-POST-123", "packageId", "identifiant invalide (lettres, chiffres et . _ + -).", $"Refusé : {Show(software.PackageId)}.");
                    break;
                case SoftwareKind.Winget or SoftwareKind.Chocolatey when Has(software.Version) && !PostSetupAnalyzer.IsPackageVersion(software.Version):
                    Item(IssueSeverity.Error, "NTL-POST-123", "version", "version invalide (lettres, chiffres et . _ + -).", $"Refusée : {Show(software.Version)}.");
                    break;
            }

            if (Has(software.Sha256) && !PostSetupAnalyzer.IsSha256(software.Sha256))
            {
                Item(IssueSeverity.Error, "NTL-POST-122", "sha256", "empreinte de 64 caractères hexadécimaux attendue.");
            }

            if (isUrl && !isPackage)
            {
                CheckSoftwareAddress(software, source!, Item);
            }
            else if (Has(source) && !isPackage && software.CopyWholeFolder && WinPath.IsRooted(source) && PostSetupAnalyzer.IsRootFolder(WinPath.GetDirectoryName(WinPath.Normalize(source))))
            {
                Item(IssueSeverity.Error, "NTL-POST-124", "copyWholeFolder", "toute la racine du lecteur ou du partage serait copiée.", "Placez l'installateur dans son propre dossier.");
            }
            else if (Has(source) && !isPackage && PostSetupAnalyzer.ExpectedExtensions(software.Kind) is { Length: > 0 } extensions
                && !extensions.Contains(WinPath.GetExtension(source), StringComparer.OrdinalIgnoreCase))
            {
                Item(IssueSeverity.Warning, "NTL-POST-107", "source", $"extension {FormatList(extensions)} attendue.");
            }

            var embedded = software.Embed && (software.Kind == SoftwareKind.Winget || (isUrl && !isPackage));
            if (software.Embed && !embedded)
            {
                Item(
                    IssueSeverity.Warning,
                    "NTL-POST-128",
                    "embed",
                    software.Kind == SoftwareKind.Chocolatey ? "un paquet Chocolatey est toujours récupéré par le poste." : "rien à récupérer à la construction.",
                    software.Kind == SoftwareKind.Chocolatey ? "Chocolatey n'a pas de téléchargement complet hors de son édition payante." : "Un fichier local est toujours copié dans l'image.");
            }

            var snapinOnly = software.Snapin == SoftwareSnapin.Only;
            if (snapinOnly && !MakesSnapins)
            {
                Item(IssueSeverity.Warning, "NTL-POST-135", "snapin", "snapin seulement, mais aucun snapin n'est demandé.", "Le logiciel ne serait installé nulle part : demandez les snapins dans l'intégration FOG.");
            }

            if (!snapinOnly && (isPackage || isUrl) && !embedded && !ps.WaitForNetwork)
            {
                Item(IssueSeverity.Warning, "NTL-POST-108", string.Empty, "réseau nécessaire, mais son attente est désactivée.");
            }

            var isPerUser = PostSetupAnalyzer.IsPerUserMsi(software);
            if (!snapinOnly && isPerUser && software.Phase == PostSetupPhase.SetupComplete)
            {
                Item(IssueSeverity.Warning, "NTL-POST-137", "phase", "installé pour un seul utilisateur, avant toute session.", "Choisissez la première session de chaque utilisateur.");
            }

            // Un .msi peut être fait pour un seul utilisateur : seule la lecture du paquet le dit (NTL-POST-037).
            if (!snapinOnly && software.Phase == PostSetupPhase.EveryUserFirstLogon && software.Kind is SoftwareKind.Exe or SoftwareKind.Msix or SoftwareKind.Chocolatey)
            {
                Item(IssueSeverity.Warning, "NTL-POST-111", "phase", "sans élévation, une installation pour la machine échouera.", "« everyUserFirstLogon » s'exécute avec les droits de chaque utilisateur ; utilisez « setupComplete ».");
            }

            if (software.SuccessExitCodes is not { Count: > 0 })
            {
                Item(IssueSeverity.Warning, "NTL-POST-113", "successExitCodes", "seul le code 0 sera accepté.", "Par défaut : 0, 3010 et 1641.");
            }

            if (software.Detection is { } detection && PostSetupAnalyzer.DetectionProblem(detection) is { } problem)
            {
                Item(IssueSeverity.Error, "NTL-POST-126", "detection." + problem.Property, problem.Message);
            }

            CheckExecution(
                software.TimeoutMinutes,
                software.WorkingDirectory,
                software.Arguments,
                IsSet(software.SecretArguments),
                software.Kind is not (SoftwareKind.Msix or SoftwareKind.Registry),
                software.Conditions,
                snapinOnly ? RestartBehavior.AtEnd : software.RestartAfter,
                software.Phase,
                path,
                Item,
                restarts);
            if (software.Phase == PostSetupPhase.FirstLogon && !snapinOnly)
            {
                firstLogon.Add(label);
            }
        }

        private static void CheckSoftwareAddress(SoftwareItem software, string source, Action<IssueSeverity, string, string, string, string?> report)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                report(IssueSeverity.Error, "NTL-POST-106", "source", "adresse https ou fichier local attendu.", $"Refusée : {Show(source)}.");
            }
            else if (uri.UserInfo.Length > 0)
            {
                report(IssueSeverity.Error, "NTL-POST-121", "source", "identifiants dans l'adresse, lisibles dans l'image et sans effet.", "Utilisez un fichier local ou une adresse sans identifiants.");
            }
            else if (uri.Scheme == Uri.UriSchemeHttp && !Has(software.Sha256))
            {
                report(IssueSeverity.Warning, "NTL-POST-105", "source", "adresse http sans empreinte, le fichier peut être modifié en chemin.", null);
            }

            if (software.CopyWholeFolder)
            {
                report(IssueSeverity.Warning, "NTL-POST-120", "copyWholeFolder", "copie du dossier sans effet pour une adresse.", null);
            }
        }

        private void CheckScript(ScriptItem script, string path, int index, HashSet<string> names, List<string> firstLogon, List<(PostSetupPhase Phase, string Path)> restarts)
        {
            var label = Has(script.Name) ? Brief(script.Name) : $"Script n° {Number(index + 1)}";
            void Item(IssueSeverity severity, string code, string property, string message, string? detail = null) =>
                Report(severity, code, property.Length == 0 ? path : path + "." + property, $"{label} : {message}", detail);
            if (!Has(script.Name))
            {
                Item(IssueSeverity.Warning, "NTL-POST-114", "name", "sans nom.", "Les journaux lui donneront un nom générique.");
            }
            else if (!names.Add(script.Name.Trim()))
            {
                Item(IssueSeverity.Warning, "NTL-POST-102", "name", "nom déjà utilisé.");
            }

            if (!Has(script.Path) && !Has(script.Content))
            {
                Item(IssueSeverity.Error, "NTL-POST-115", string.Empty, "script vide.");
            }
            else if (Has(script.Path) && Has(script.Content))
            {
                Item(IssueSeverity.Warning, "NTL-POST-116", "path", "fichier ignoré, le texte est utilisé.");
            }
            else if (Has(script.Path))
            {
                string[] extensions = script.Kind switch
                {
                    ScriptKind.PowerShell => [".ps1"],
                    ScriptKind.Registry => [".reg"],
                    _ => [".cmd", ".bat"],
                };
                if (!extensions.Contains(WinPath.GetExtension(script.Path.Trim()), StringComparer.OrdinalIgnoreCase))
                {
                    Item(IssueSeverity.Warning, "NTL-POST-117", "path", $"extension {FormatList(extensions)} attendue.");
                }
            }

            CheckExecution(script.TimeoutMinutes, script.WorkingDirectory, script.Arguments, IsSet(script.SecretArguments), script.Kind != ScriptKind.Registry, script.Conditions, script.RestartAfter, script.Phase, path, Item, restarts);
            if (script.Phase == PostSetupPhase.FirstLogon)
            {
                firstLogon.Add(label);
            }
        }

        /// <summary>Réglages communs aux logiciels et aux scripts.</summary>
        private static void CheckExecution(
            int timeout,
            string? workingDirectory,
            string? arguments,
            bool hasSecret,
            bool takesArguments,
            DeploymentConditions? conditions,
            RestartBehavior restart,
            PostSetupPhase phase,
            string path,
            Action<IssueSeverity, string, string, string, string?> report,
            List<(PostSetupPhase Phase, string Path)> restarts)
        {
            if (timeout < 1)
            {
                report(IssueSeverity.Warning, "NTL-POST-112", "timeoutMinutes", "délai illimité.", "Une fenêtre invisible en attente arrêterait toute la post-installation.");
            }

            if (Has(workingDirectory) && !PostSetupAnalyzer.IsWorkingDirectory(workingDirectory))
            {
                report(IssueSeverity.Error, "NTL-POST-132", "workingDirectory", "dossier de travail invalide.", "Attendu : un chemin du poste, comme %ProgramFiles%\\Outil, ou un sous-dossier du dossier du fichier.");
            }

            var hasPlace = arguments?.Contains(PostSetupPaths.SecretPlaceholder, StringComparison.Ordinal) == true;
            if (hasSecret && !takesArguments)
            {
                report(IssueSeverity.Warning, "NTL-POST-127", "secretArguments", "arguments secrets sans effet pour ce type.", null);
            }
            else if (hasPlace && !hasSecret && takesArguments)
            {
                report(IssueSeverity.Warning, "NTL-POST-127", "arguments", $"{PostSetupPaths.SecretPlaceholder} sans arguments secrets.", "Le texte est transmis tel quel.");
            }

            if (conditions is { MinimumBuild: { } minimum, MaximumBuild: { } maximum } && minimum > maximum)
            {
                report(IssueSeverity.Warning, "NTL-POST-129", "conditions.minimumBuild", "aucune version de Windows ne remplit ces conditions.", null);
            }

            if (restart == RestartBehavior.AtEnd)
            {
                return;
            }

            if (phase == PostSetupPhase.EveryUserFirstLogon)
            {
                report(IssueSeverity.Warning, "NTL-POST-130", "restartAfter", "redémarrage sans effet dans la session de chaque utilisateur.", null);
            }
            else
            {
                restarts.Add((phase, path));
            }
        }

        private void CheckRestarts(PostSetupOptions ps, List<(PostSetupPhase Phase, string Path)> restarts)
        {
            if (restarts.Count == 0)
            {
                return;
            }

            if (ps.MaximumRestarts < 1)
            {
                Report(IssueSeverity.Warning, "NTL-POST-133", "postSetup.maximumRestarts", "Aucun redémarrage permis : ceux demandés par les logiciels et les scripts n'auront pas lieu.");
                return;
            }

            // Un redémarrage pendant la passe specialize ou l'OOBE arrête l'installation de Windows.
            if (ps.Launch == PostSetupLaunch.BeforeOobe && restarts.Any(r => r.Phase == PostSetupPhase.SetupComplete))
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-POST-136",
                    "postSetup.launch",
                    "Avant l'OOBE, un redémarrage et les éléments qui le suivent attendent la fin de l'installation.",
                    "Un redémarrage pendant l'installation de Windows l'interromprait.");
            }

            // Après un redémarrage, FirstLogon.ps1 reprend à l'ouverture de session du même utilisateur. Pour un administrateur, la
            // post-installation garde elle-même l'ouverture automatique (Protect-NtlikeAutoLogon).
            var logons = restarts.Count(r => r.Phase == PostSetupPhase.FirstLogon);
            if (logons > 0 && GeneratedAnswerFile && P.Unattend?.AutoLogon is { Enabled: true } autoLogon && UnattendAccounts.AutomaticAdministrator(P.Unattend) is null
                && autoLogon.LogonCount > 0 && autoLogon.LogonCount <= Math.Min(logons, ps.MaximumRestarts))
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-POST-131",
                    "unattend.autoLogon.logonCount",
                    "Ouvertures automatiques trop peu nombreuses pour les redémarrages de la première session.",
                    $"Pour un compte qui n'est pas administrateur, chaque redémarrage en consomme une : {Number(Math.Min(logons, ps.MaximumRestarts) + 1)} pour tout enchaîner sans personne.");
            }
        }
    }
}
