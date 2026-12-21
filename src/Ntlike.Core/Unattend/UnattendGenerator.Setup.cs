using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Presets;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Passes windowsPE (installation depuis un support, client WDS), offlineServicing et generalize.</summary>
public sealed partial class UnattendGenerator
{
    /// <summary>Valeurs LabConfig écrites par le contournement des vérifications matérielles (source : docs/dev/research/unattend.md).</summary>
    private static readonly (string Value, string Label)[] LabConfigValues =
    [
        ("BypassTPMCheck", "du TPM"),
        ("BypassSecureBootCheck", "du démarrage sécurisé"),
        ("BypassRAMCheck", "de la mémoire vive"),
    ];

    private static void AddWindowsPE(GenerationState s)
    {
        var options = s.Options;
        AddInternationalWinPE(s);
        AddDriverPaths(s);

        s.DiskLayout = UnattendDiskLayout.Resolve(options, s.Issues, s.TargetBuild);
        var generated = new List<UnattendCommand>();
        if (options.BypassHardwareRequirements)
        {
            generated.AddRange(LabConfigValues.Select(v => new UnattendCommand
            {
                CommandLine = $"reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v {v.Value} /t REG_DWORD /d 1 /f",
                Description = $"Contournement de la vérification {v.Label} (LabConfig)",
            }));
        }

        var commands = UnattendCommandList.Merge(
            s.Issues,
            CommandListKind.WindowsPE,
            generated,
            options.WinPECommands ?? [],
            "unattend.winPECommands",
            s.Request.ExtraWinPECommands ?? [],
            "contributions.winPECommands");

        var setup = s.Component(WindowsPEPass, "Microsoft-Windows-Setup");
        setup.Add(RunSynchronous(commands));
        if (s.DiskLayout is not null)
        {
            setup.Add(UnattendDiskLayout.ToDiskConfiguration(s.DiskLayout, options));
        }

        if (options.DisableDynamicUpdate)
        {
            setup.Add(El("DynamicUpdate", Bool("Enable", false), Text("WillShowUI", "Never")));
        }

        setup.Add(ImageInstall(s));
        setup.Add(El(
            "UserData",
            Bool("AcceptEula", options.AcceptEula),
            OwnerElement(s, "FullName"),
            OrganizationElement(s, "Organization"),
            MediaProductKey(s)));
    }

    private static void AddWdsWindowsPE(GenerationState s)
    {
        var options = s.Options;
        var wds = s.Request.Wds ?? new WdsClientSettings();
        AddInternationalWinPE(s);
        AddDriverPaths(s);

        if (s.TargetBuild >= 22000)
        {
            s.Issues.Warn(
                UnattendIssueCodes.WdsNotSupported,
                "Les paramètres WindowsDeploymentServices du fichier de réponses ne s'appliquent pas à Windows 11, et WDS bloque le boot.wim des supports "
                + "Windows 11 et Windows Server postérieurs à 2022 : utilisez une image de démarrage personnalisée.",
                "deployment.wds");
        }

        s.Issues.Warn(
            UnattendIssueCodes.WdsCredentials,
            "Depuis les mises à jour de sécurité du 14 avril 2026 (CVE-2026-0386), WDS ne transmet plus par défaut ce fichier aux clients "
            + "(déploiement « mains libres ») ; le réactiver expose le fichier et ses identifiants à tout client du réseau.",
            "deployment.wds.configureClientUnattend");

        s.DiskLayout = UnattendDiskLayout.Resolve(options, s.Issues, s.TargetBuild);
        if (s.DiskLayout?.Partitions.Any(p => p.TypeId == UnattendDiskLayout.RecoveryGptTypeId) == true)
        {
            s.Issues.Info(
                UnattendIssueCodes.RecoveryAttributes,
                "Les attributs GPT de la partition de récupération (0x8000000000000001) ne peuvent pas être définis par DiskConfiguration "
                + "et le fichier du client WDS ne contient que la passe windowsPE : posez-les depuis le fichier de réponses de l'image.",
                "unattend.diskLayout");
        }

        var commands = UnattendCommandList.Merge(
            s.Issues,
            CommandListKind.WindowsPE,
            [],
            options.WinPECommands ?? [],
            "unattend.winPECommands",
            s.Request.ExtraWinPECommands ?? [],
            "contributions.winPECommands");

        XElement? login = null;
        var username = wds.Username?.Trim();
        if (!string.IsNullOrEmpty(username))
        {
            var password = wds.Password;
            if (string.IsNullOrEmpty(password))
            {
                s.Issues.Warn(
                    UnattendIssueCodes.WdsCredentials,
                    $"Compte WDS « {username} » sans mot de passe : le client WDS demandera les identifiants.",
                    "deployment.wds.clientPassword");
            }
            else
            {
                s.MarkSecret();
            }

            login = El(
                "Login",
                Text("WillShowUI", "OnError"),
                El(
                    "Credentials",
                    Text("Username", username),
                    string.IsNullOrWhiteSpace(wds.Domain) ? null : Text("Domain", wds.Domain.Trim()),
                    string.IsNullOrEmpty(password) ? null : Text("Password", password)));
            s.Issues.Warn(
                UnattendIssueCodes.WdsCredentials,
                "Les identifiants WDS sont écrits en clair dans le fichier de réponses du client (ils ne peuvent pas être masqués) : "
                + "utilisez un compte limité à la lecture des images.",
                "deployment.wds.clientUsername");
        }
        else
        {
            s.Issues.Info(
                UnattendIssueCodes.WdsCredentials,
                "Aucun identifiant WDS dans le fichier de réponses : le client WDS les demandera.",
                "deployment.wds.clientUsername");
        }

        XElement? installImage = null;
        var imageName = wds.ImageName?.Trim();
        if (!string.IsNullOrEmpty(imageName))
        {
            installImage = El(
                "InstallImage",
                Text("ImageName", imageName),
                string.IsNullOrWhiteSpace(wds.ImageGroup) ? null : Text("ImageGroup", wds.ImageGroup.Trim()),
                string.IsNullOrWhiteSpace(wds.FileName) ? null : Text("Filename", wds.FileName.Trim()));
        }
        else
        {
            s.Issues.Warn(
                UnattendIssueCodes.WdsImage,
                "Aucune image WDS n'est indiquée : l'image d'installation sera choisie dans le client WDS.",
                "deployment.wds.installImageName");
        }

        var installTo = InstallTo(s);
        var imageSelection = installImage is null && installTo is null
            ? null
            : El("ImageSelection", Text("WillShowUI", "OnError"), installImage, installTo);

        var setup = s.Component(WindowsPEPass, "Microsoft-Windows-Setup");
        setup.Add(RunSynchronous(commands));
        if (s.DiskLayout is not null)
        {
            setup.Add(UnattendDiskLayout.ToDiskConfiguration(s.DiskLayout, options));
        }

        if (login is not null || imageSelection is not null)
        {
            setup.Add(El("WindowsDeploymentServices", login, imageSelection));
        }

        var userKey = s.UserProductKey;
        setup.Add(El(
            "UserData",
            Bool("AcceptEula", options.AcceptEula),
            OwnerElement(s, "FullName"),
            OrganizationElement(s, "Organization"),
            userKey is null ? null : El("ProductKey", Text("Key", userKey), Text("WillShowUI", "OnError"))));
    }

    private static void AddOfflineServicing(GenerationState s)
    {
        if (!s.Options.DisableUac)
        {
            return;
        }

        s.Component(OfflineServicingPass, "Microsoft-Windows-LUA-Settings").Add(Bool("EnableLUA", false));
        WarnUacDisabled(s);
    }

    private static void AddGeneralize(GenerationState s)
    {
        var options = s.Options;
        var pnp = s.Component(GeneralizePass, "Microsoft-Windows-PnpSysprep");
        pnp.Add(Bool("PersistAllDeviceInstalls", options.PersistAllDeviceInstalls));
        if (options.DoNotCleanUpNonPresentDevices)
        {
            pnp.Add(Bool("DoNotCleanUpNonPresentDevices", true));
            if (!options.PersistAllDeviceInstalls)
            {
                s.Issues.Warn(
                    UnattendIssueCodes.DeviceCleanupWithoutPersist,
                    "DoNotCleanUpNonPresentDevices sans PersistAllDeviceInstalls : ce réglage s'utilise avec PersistAllDeviceInstalls = true "
                    + "(périphériques installés conservés lors de la généralisation).",
                    "unattend.doNotCleanUpNonPresentDevices");
            }
        }

        if (options.SkipRearm)
        {
            s.Component(GeneralizePass, "Microsoft-Windows-Security-SPP").Add(Int("SkipRearm", 1));
            s.Issues.Warn(
                UnattendIssueCodes.SkipRearm,
                "SkipRearm : l'état d'activation n'est pas réinitialisé lors de la généralisation ; à réserver aux itérations de laboratoire, jamais aux images de production.",
                "unattend.skipRearm");
        }
    }

    private static void AddInternationalWinPE(GenerationState s)
    {
        var locale = s.Locale;
        s.Component(WindowsPEPass, "Microsoft-Windows-International-Core-WinPE").Add(
            locale.UILanguage is null ? null : El("SetupUILanguage", Text("UILanguage", locale.UILanguage)),
            locale.InputLocale is null ? null : Text("InputLocale", locale.InputLocale),
            locale.SystemLocale is null ? null : Text("SystemLocale", locale.SystemLocale),
            locale.UILanguage is null ? null : Text("UILanguage", locale.UILanguage),
            locale.UserLocale is null ? null : Text("UserLocale", locale.UserLocale));
    }

    private static void AddDriverPaths(GenerationState s)
    {
        var paths = new List<string>();
        var configured = s.Options.WinPEDriverPaths ?? [];
        for (var i = 0; i < configured.Count; i++)
        {
            var path = configured[i]?.Trim();
            var issuePath = $"unattend.winPEDriverPaths[{i}]";
            if (string.IsNullOrEmpty(path))
            {
                s.Issues.Warn(UnattendIssueCodes.DriverPathInvalid, "Dossier de pilotes vide : il est ignoré.", issuePath);
                continue;
            }

            if (path.Length > UnattendValidation.MaxCommandPathLength || path.Any(char.IsControl))
            {
                s.Issues.Warn(
                    UnattendIssueCodes.DriverPathInvalid,
                    $"Dossier de pilotes invalide (caractère de contrôle ou plus de {UnattendValidation.MaxCommandPathLength} caractères) : il est ignoré.",
                    issuePath);
                continue;
            }

            if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                paths.Add(path);
            }
        }

        if (paths.Count == 0)
        {
            return;
        }

        var driverPaths = El("DriverPaths");
        for (var i = 0; i < paths.Count; i++)
        {
            driverPaths.Add(Add("PathAndCredentials", (i + 1).ToString(CultureInfo.InvariantCulture), Text("Path", paths[i])));
        }

        s.Component(WindowsPEPass, "Microsoft-Windows-PnpCustomizationsWinPE").Add(driverPaths);
    }

    private static XElement? ImageInstall(GenerationState s)
    {
        var selection = s.EditionSelection;
        var installFrom = selection is { } edition
            ? El("InstallFrom", Add("MetaData", null, Text("Key", edition.Key), Text("Value", edition.Value)))
            : null;
        var installTo = InstallTo(s);
        if (installFrom is null && installTo is null)
        {
            return null;
        }

        return El("ImageInstall", El("OSImage", installFrom, installTo, Text("WillShowUI", "OnError")));
    }

    private static XElement? InstallTo(GenerationState s) => s.DiskLayout is null
        ? null
        : El("InstallTo", Int("DiskID", s.Options.DiskId), Int("PartitionID", s.DiskLayout.WindowsPartitionId));

    /// <summary>
    /// Clé de la passe windowsPE : clé fournie ; sinon clé KMS publiée (GVLK) d'une édition serveur sélectionnée ;
    /// sinon clé vide (<c>&lt;Key /&gt;</c>), qui évite la page de saisie de la clé.
    /// </summary>
    private static XElement MediaProductKey(GenerationState s)
    {
        if (s.UserProductKey is { } key)
        {
            return El("ProductKey", Text("Key", key), Text("WillShowUI", "OnError"));
        }

        if (s.Options.AutoProductKey && s.EditionSelection is not null && s.IsServer
            && ProductKeyCatalog.FindGvlk(s.EditionId, s.TargetBuild) is { } gvlk)
        {
            s.Issues.Info(
                UnattendIssueCodes.GenericKeyInserted,
                $"Clé client KMS (GVLK) publiée par Microsoft insérée pour « {gvlk.Name} » : l'activation nécessite un serveur KMS ou une clé saisie ultérieurement.",
                "unattend.productKey");
            return El("ProductKey", Text("Key", gvlk.Key), Text("WillShowUI", "OnError"));
        }

        return El("ProductKey", El("Key"));
    }

    private static XElement? OwnerElement(GenerationState s, string name) =>
        s.LimitedText(s.Options.RegisteredOwner, 256, "unattend.registeredOwner", "Le propriétaire enregistré") is { } owner
            ? Text(name, owner)
            : null;

    private static XElement? OrganizationElement(GenerationState s, string name) =>
        s.LimitedText(s.Options.RegisteredOrganization, 256, "unattend.registeredOrganization", "L'organisation enregistrée") is { } organization
            ? Text(name, organization)
            : null;

    /// <summary>Liste <c>RunSynchronous</c> (windowsPE, specialize), ou null si elle est vide.</summary>
    private static XElement? RunSynchronous(IReadOnlyList<NormalizedCommand> commands) => commands.Count == 0
        ? null
        : El(
            "RunSynchronous",
            commands.Select(c => Add(
                "RunSynchronousCommand",
                null,
                Int("Order", c.Order),
                Text("Path", c.CommandLine),
                c.Description is null ? null : Text("Description", c.Description),
                c.WillReboot is null ? null : Text("WillReboot", c.WillReboot))));

    private static void WarnUacDisabled(GenerationState s) => s.Issues.Warn(
        UnattendIssueCodes.UacDisabled,
        "Contrôle de compte d'utilisateur désactivé : toutes les applications s'exécutent avec les droits d'administrateur (déconseillé).",
        "unattend.disableUac");
}
