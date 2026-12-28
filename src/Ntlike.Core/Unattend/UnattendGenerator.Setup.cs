using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Files;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Passes windowsPE (installation depuis un support, client WDS), offlineServicing et generalize.</summary>
public sealed partial class UnattendGenerator
{
    private static void AddWindowsPE(GenerationState s)
    {
        var options = s.Options;
        AddInternationalWinPE(s);
        var driverPaths = AddDriverPaths(s);

        s.DiskLayout = UnattendDiskLayout.Resolve(options, s.Issues, s.TargetBuild);
        if (s.DiskLayout is not null && !options.TargetDisk.IsNumberOnly)
        {
            s.DiskLayout = null;
            s.SetupDisk = SetupDisk(s, driverPaths);
        }

        var generated = new List<UnattendCommand>();
        if (options.BypassHardwareRequirements)
        {
            generated.AddRange(RegistryPlanner.LabConfigValues.Select(v => new UnattendCommand
            {
                CommandLine = $"reg.exe add \"{RegistryPlanner.LabConfigKey}\" /v {v.Name} /t REG_DWORD /d 1 /f",
                Description = $"Contournement de la vérification {v.Check} (LabConfig)",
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

    /// <summary>Installation sur le disque choisi par la règle ; null si un fragment décrit déjà les partitions.</summary>
    private static SetupDiskSettings? SetupDisk(GenerationState s, IReadOnlyList<string> driverPaths)
    {
        var options = s.Options;
        if ((options.Fragments ?? []).Any(f => f is { Enabled: true, Pass: UnattendPass.WindowsPE, Xml: { } xml } && xml.Contains("DiskConfiguration", StringComparison.Ordinal)))
        {
            s.Issues.Warn(
                UnattendIssueCodes.DiskRuleReplacedByFragment,
                "Les partitions du réglage avancé remplacent la règle du disque.",
                "unattend.targetDisk");
            return null;
        }

        var edition = s.EditionSelection;
        var name = edition is { Key: "/IMAGE/NAME" } named ? named.Value : null;
        var hasIndex = edition is { Key: "/IMAGE/INDEX" };
        var editionIds = EditionIds(s);
        var asksEdition = !hasIndex && !SetupDiskScript.IsSafeName(name) && editionIds.Count == 0;
        s.Issues.Info(
            UnattendIssueCodes.DiskRuleScript,
            "Un script choisit le disque et installe Windows ; dans le doute, l'installation de Windows le demande.",
            "unattend.targetDisk",
            detail: "Disque : " + TargetDiskText.Describe(options.TargetDisk, options.DiskId) + "."
                + (asksEdition ? " Si l'image a plusieurs éditions, le poste demande laquelle." : string.Empty)
                + " Motif du choix : C:\\Windows\\Logs\\NTLike\\deploy.log.");
        if (TargetDiskText.WithoutStorage(options.TargetDisk) is { } storage)
        {
            s.Issues.Warn(UnattendIssueCodes.DiskRuleNeedsStorage, storage.Message, "unattend.targetDisk", detail: storage.Detail);
        }

        var recovery = options.DiskLayout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
        var first = options.DiskLayout is DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery ? options.EfiPartitionSizeMb : options.SystemPartitionSizeMb;
        return new SetupDiskSettings
        {
            Partitions = KitSettings.ForPartitions(options.DiskLayout, options.EfiPartitionSizeMb, options.RecoveryPartitionSizeMb, options.SystemPartitionSizeMb, options.DiskId, options.TargetDisk),
            RequiredGb = TargetDiskScript.RequiredGb(s.Request.TargetImage?.SizeBytes, first, recovery ? options.RecoveryPartitionSizeMb : 0),
            ImageIndex = hasIndex && int.TryParse(edition!.Value.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null,
            ImageName = name,
            EditionIds = editionIds,
            InputLocale = s.Locale.InputLocale,
            DriverPaths = driverPaths,
        };
    }

    /// <summary>Édition que l'installation de Windows déduirait de la clé, sinon celle de <c>ei.cfg</c>.</summary>
    private static IReadOnlyList<string> EditionIds(GenerationState s)
    {
        var ids = ProductKeyCatalog.FindByKey(s.UserProductKey ?? s.SetupProductKey)?.EditionIds ?? [];
        return ids.Count > 0 ? ids : s.Request.Media?.EditionConfig?.EditionId?.Trim() is { } id && SetupDiskScript.IsSafeId(id) ? [id] : [];
    }

    /// <summary>Commandes de la règle du disque, après celles du preset et des fragments : elles installent Windows et redémarrent.</summary>
    private static void AddDiskRuleCommands(GenerationState s)
    {
        if (s.SetupDisk is null)
        {
            return;
        }

        var setup = s.Component(WindowsPEPass, "Microsoft-Windows-Setup");
        var list = setup.Element(Ns + "RunSynchronous");
        if (list is null)
        {
            setup.AddFirst(list = El("RunSynchronous"));
        }

        var last = list.Elements().Select(c => int.TryParse((string?)c.Element(Ns + "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : 0).DefaultIfEmpty(0).Max();
        list.Add(RunSynchronous([.. SetupDiskScript.Commands.Select((c, i) => new NormalizedCommand(last + i + 1, c.CommandLine, c.Description, false, null))])!.Elements());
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
                "Windows 11 ignore le fichier de réponses du client WDS.",
                "deployment.wds",
                detail: "WDS refuse le boot.wim de Windows 11 et de Windows Server postérieur à 2022 : utilisez une autre image de démarrage.");
        }

        s.Issues.Warn(
            UnattendIssueCodes.WdsCredentials,
            "WDS ne transmet plus ce fichier aux postes depuis avril 2026 (CVE-2026-0386).",
            "deployment.wds.configureClientUnattend",
            detail: "Le mode « mains libres » le rétablit, mais tout poste du réseau peut alors lire le fichier et ses identifiants.");

        s.DiskLayout = UnattendDiskLayout.Resolve(options, s.Issues, s.TargetBuild);
        if (s.DiskLayout is not null && !options.TargetDisk.IsNumberOnly)
        {
            s.DiskLayout = null;
            s.Issues.Warn(
                UnattendIssueCodes.WdsDiskRule,
                "Le client WDS n'applique pas la règle du disque : il sera choisi sur le poste.",
                "unattend.targetDisk",
                detail: "Le client WDS ne connaît que des numéros de disque. Le kit réseau, lui, applique la règle.");
        }

        if (s.DiskLayout?.Partitions.Any(p => p.TypeId == UnattendDiskLayout.RecoveryGptTypeId) == true)
        {
            s.Issues.Info(
                UnattendIssueCodes.RecoveryAttributes,
                "La partition de récupération ne sera pas masquée : ce fichier ne peut pas le faire.",
                "unattend.diskLayout",
                detail: "Posez ses attributs (0x8000000000000001) depuis le fichier de réponses de l'image.");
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
                    $"Compte WDS {ShortText.Quote(username)} sans mot de passe : le client WDS demandera les identifiants.",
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
                "Les identifiants WDS sont en clair dans le fichier de réponses du client.",
                "deployment.wds.clientUsername",
                detail: "Utilisez un compte limité à la lecture des images.");
        }
        else
        {
            s.Issues.Info(
                UnattendIssueCodes.WdsCredentials,
                "Aucun identifiant WDS : le client WDS les demandera.",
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
                "Aucune image WDS indiquée : elle sera choisie sur le poste.",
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
                    "Garder les périphériques absents ne sert que si les pilotes installés sont aussi conservés.",
                    "unattend.doNotCleanUpNonPresentDevices",
                    detail: "DoNotCleanUpNonPresentDevices va avec PersistAllDeviceInstalls.");
            }
        }

        if (options.SkipRearm)
        {
            s.Component(GeneralizePass, "Microsoft-Windows-Security-SPP").Add(Int("SkipRearm", 1));
            s.Issues.Warn(
                UnattendIssueCodes.SkipRearm,
                "L'activation n'est pas réinitialisée (SkipRearm) : pour des essais, pas pour une image de production.",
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

    private static IReadOnlyList<string> AddDriverPaths(GenerationState s)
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
                    "Dossier de pilotes ignoré : son chemin est trop long ou contient un caractère de contrôle.",
                    issuePath,
                    detail: $"{UnattendValidation.MaxCommandPathLength} caractères au plus.");
                continue;
            }

            if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                paths.Add(path);
            }
        }

        if (paths.Count == 0)
        {
            return paths;
        }

        var driverPaths = El("DriverPaths");
        for (var i = 0; i < paths.Count; i++)
        {
            driverPaths.Add(Add("PathAndCredentials", (i + 1).ToString(CultureInfo.InvariantCulture), Text("Path", paths[i])));
        }

        s.Component(WindowsPEPass, "Microsoft-Windows-PnpCustomizationsWinPE").Add(driverPaths);
        return paths;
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
    /// Clé de la passe windowsPE : <see cref="GenerationState.MediaProductKey"/>, sinon clé vide (<c>&lt;Key /&gt;</c>), qui évite
    /// la page de saisie de la clé.
    /// </summary>
    private static XElement MediaProductKey(GenerationState s) =>
        s.MediaProductKey is { } key ? El("ProductKey", Text("Key", key), Text("WillShowUI", "OnError")) : El("ProductKey", El("Key"));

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
        "Contrôle de compte d'utilisateur désactivé : toutes les applications ont les droits d'administrateur.",
        "unattend.disableUac");
}
