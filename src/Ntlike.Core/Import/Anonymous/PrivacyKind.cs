namespace Ntlike.Core.Import;

/// <summary>Ce qu'un texte du preset peut révéler, et donc ce qui le remplace dans un export anonyme.</summary>
internal enum PrivacyKind
{
    /// <summary>Nature inconnue : toujours remplacé. C'est le sort d'une propriété ajoutée au modèle et absente de <see cref="PrivacyMap"/>.</summary>
    Unknown,

    /// <summary>Nom fixé par Windows, une distribution ou un catalogue : gardé.</summary>
    Public,

    /// <summary>Texte libre dont le preset a besoin (script, commande, valeur de registre) : gardé, sans les noms et adresses reconnus.</summary>
    Free,

    /// <summary>Inutile à qui reçoit le preset : vidé.</summary>
    Drop,

    /// <summary>Fichier ou dossier de cet ordinateur.</summary>
    Path,

    /// <summary>Serveur, adresse IP, réseau ou URL ; plusieurs séparés par des virgules.</summary>
    Address,

    /// <summary>Fichier ou URL.</summary>
    Location,

    Computer,

    Account,

    Email,

    Domain,

    /// <summary>Unité d'organisation, base LDAP.</summary>
    Unit,

    Organization,

    Person,

    Group,

    /// <summary>Nom donné à une image, un menu, un partage.</summary>
    Name,

    Ssid,

    Mac,

    Serial,

    /// <summary>Disque ou partition de Linux, dont l'identifiant peut contenir le numéro de série : gardé sans lui.</summary>
    Disk,
}

/// <summary>
/// Nature des textes d'un preset, par chemin sans indice. Le chemin le plus précis l'emporte ; une propriété absente est
/// <see cref="PrivacyKind.Unknown"/>. Les secrets n'ont pas à figurer ici : ils se reconnaissent à leur type.
/// </summary>
internal static class PrivacyMap
{
    private static readonly Dictionary<string, PrivacyKind> Kinds = Build(
        (PrivacyKind.Public, """
            components.removeBundles components.removeAppx components.removeCapabilities components.disableFeatures components.removePackages
            components.removeSystemApps components.removeTasks components.disableTasks components.enableTasks components.protect features.enableFeatures
            features.addCapabilities features.addAppx.regions languages.add languages.remove languages.default languages.fallback updates.packages.editions updates.online.build drivers.packs.manufacturer drivers.packs.model
            drivers.packs.identifiers drivers.packs.osVersion drivers.packs.sha256 drivers.removeDrivers drivers.removeInboxDrivers registry.tweaks
            services.changes.name services.remove services.removeDependencies.name services.removeDependencies.dependencies settings.allIntl settings.inputLocale settings.systemLocale settings.userLocale settings.uiLanguage
            settings.timeZone settings.edition additions.networkDrives.letter additions.firewallRules.localPorts additions.firewallRules.remotePorts
            additions.firewallRules.service additions.environmentVariables.name additions.tasks.time additions.printers.driverName unattend.uiLanguage
            unattend.inputLocale unattend.systemLocale unattend.userLocale unattend.timeZone unattend.editionName unattend.targetDisk.models
            unattend.winPECommands.willReboot unattend.specializeCommands.willReboot unattend.firstLogonCommands.willReboot
            postSetup.software.packageId postSetup.software.version postSetup.software.catalogId postSetup.software.sha256
            postSetup.software.conditions.editions postSetup.software.conditions.manufacturers postSetup.software.conditions.models
            postSetup.scripts.conditions.editions postSetup.scripts.conditions.manufacturers postSetup.scripts.conditions.models
            trial.capability postSetup.report.ignoredDevices media.editionConfig.editionId deployment.fog.oAuthScope deployment.fog.clientMsiSha256
            deployment.fog.publish.targetDisk.models deployment.fog.registration.plugin.primaryDisk deployment.fog.menu.biosExitType
            deployment.fog.menu.efiExitType deployment.fog.menu.defaultEntry deployment.fog.capture.variant deployment.fog.capture.fileSystem
            deployment.fog.modelDrivers.models.model deployment.fog.modelDrivers.models.pack.manufacturer
            deployment.fog.modelDrivers.models.pack.model deployment.fog.modelDrivers.models.pack.identifiers
            deployment.fog.modelDrivers.models.pack.osVersion deployment.fog.modelDrivers.models.pack.sha256 deployment.network.targetDisk.models
            deployment.network.keyboardLayout deployment.network.winPEOptionalComponents deployment.pxe.subnetMask deployment.pxe.biosBootFile
            deployment.pxe.uefiX64BootFile deployment.pxe.uefiX86BootFile deployment.pxe.uefiArm64BootFile deployment.pxe.ipxeBootFile
            deployment.pxe.linux.removeKernelParameters linux.image.variants linux.image.languages linux.repositories.add.name
            linux.repositories.add.suite linux.repositories.add.components linux.repositories.add.architectures linux.repositories.add.fingerprint
            linux.repositories.remove linux.repositories.disable linux.repositories.enable linux.repositories.suites linux.repositories.components
            linux.registration.enable linux.registration.disable linux.packages.removeGroups linux.packages.remove linux.packages.removeOnly
            linux.packages.keep linux.packages.block linux.packages.installGroups linux.packages.install linux.packages.languages linux.packages.hold
            linux.snaps.remove linux.snaps.install.name linux.snaps.install.channel linux.flatpaks.remove linux.flatpaks.install
            linux.flatpaks.remotes.name linux.kernel.install linux.kernel.remove linux.kernel.loadModules linux.kernel.blockModules
            linux.kernel.moduleOptions.module linux.kernel.drivers.package linux.kernel.initramfsModules linux.identity.language
            linux.identity.locales linux.identity.keyboardLayout linux.identity.keyboardVariant linux.identity.keyboardOptions linux.identity.timeZone
            linux.settings.apply linux.settings.sysctl.name linux.settings.sysctl.value linux.services.enable linux.services.disable
            linux.services.mask linux.services.unmask linux.services.defaultTarget linux.security.firewall.rules.port
            linux.security.firewall.rules.protocol linux.boot.splashTheme linux.desktop.environment linux.desktop.removeEnvironments
            linux.desktop.session linux.desktop.theme linux.desktop.iconTheme linux.desktop.favorites linux.desktop.defaultApplications.type
            linux.desktop.defaultApplications.application linux.desktop.removeAutostart linux.domain.shell linux.printers.model
            linux.printers.packages linux.printers.paperSize linux.printers.options linux.shares.version linux.software.items.catalogId
            linux.software.items.sha256 linux.software.items.conditions.editions linux.software.items.conditions.manufacturers
            linux.software.items.conditions.models linux.scripts.items.conditions.editions linux.scripts.items.conditions.manufacturers
            linux.scripts.items.conditions.models linux.install.variant linux.install.fileSystem
            linux.install.partitions.mount linux.install.partitions.fileSystem linux.install.partitions.options linux.install.removeFromMedia
            linux.install.profiles.variant linux.install.profiles.fileSystem linux.install.profiles.partitions.mount
            linux.install.profiles.partitions.fileSystem linux.install.profiles.partitions.name
            linux.install.profiles.partitions.label linux.install.profiles.partitions.options linux.media.removeKernelParameters
            linux.media.removeEntries linux.media.remove linux.media.packages linux.output.variants linux.output.disk.fileSystem
            """),
        (PrivacyKind.Free, """
            trial.ignoredChecks components.removePaths drivers.sources.label registry.operations settings.oem.model settings.files.destination additions.networkAdapters.match
            additions.networkAdapters.newName additions.networkDrives.label additions.firewallRules.name additions.firewallRules.program
            additions.environmentVariables.value additions.services additions.tasks additions.shortcuts commands
            unattend.winPECommands unattend.specializeCommands unattend.firstLogonCommands unattend.fragments postSetup.software postSetup.scripts
            postSetup.logDirectory media.files.destination media.removePaths output.renames output.isoLabel deployment.fog.ipxeMenuDescription
            deployment.fog.publish.groupKernelArguments deployment.fog.capture.virtualSwitch deployment.fog.modelDrivers.serverDirectory
            deployment.wds.installImageDescription deployment.upgrade.arguments deployment.network.imageFileName deployment.pxe.linux.serverFolder deployment.pxe.linux.folder
            deployment.pxe.linux.entry deployment.pxe.linux.kernelParameters deployment.pxe.linux.machines.entry deployment.pxe.linux.machines.kernelParameters
            linux.kernel.parameters linux.kernel.removeParameters linux.kernel.moduleOptions.options linux.identity.accounts.shell linux.identity.accounts.home
            linux.identity.sudoRules linux.settings linux.services.add linux.services.override linux.services.tasks linux.network.interfaces.match
            linux.network.hosts linux.desktop.shortcuts linux.desktop.dconf linux.files linux.domain.ldap.accessFilter linux.domain.homeFolder
            linux.domain.automountLocation linux.domain.extraLines linux.domain.joinArguments linux.shares.folder linux.shares.options
            linux.software.items linux.scripts.items linux.install linux.media linux.output linux.packages.excludeFiles
            """),
        (PrivacyKind.Drop, """
            description author registry.operations.comment settings.productKey settings.oem.supportPhone settings.oem.supportHours unattend.productKey
            unattend.localAccounts.description media.setupProductKey deployment.fog.oAuthClientId deployment.fog.caFingerprint deployment.fog.registration.productKey
            deployment.fog.capture.ssh.hostKeyFingerprint deployment.fog.ssh.hostKeyFingerprint linux.registration.organization linux.identity.accounts.sshKeys
            linux.identity.rootSshKeys linux.printers.location linux.printers.description
            """),
        (PrivacyKind.Path, """
            features.featureSource features.capabilitySource features.netFx3Installer features.sysmonConfiguration features.addAppx languages.sources updates.packages.path updates.online.folder updates.defender drivers.sources.path
            drivers.hardware deployment.upgrade.media trial.update trial.capabilitySource
            registry.regFiles settings.defaultAppAssociations settings.startLayout settings.oem.logoPath settings.appearance settings.files.source settings.oemFolder
            additions.certificates.path additions.wifiProfiles.profileFile additions.networkDrives.path additions.tasks.xmlFile additions.fonts additions.printers.driverInf
            additions.policies additions.power commands.path unattend.winPEDriverPaths unattend.customAnswerFile domain.offlineBlobFile postSetup.scripts.path
            postSetup.report.folder media.files.source output.isoPath output.virtualDisk.path deployment.fog.caCertificatePath deployment.fog.clientMsiPath
            deployment.fog.capture.ssh.keyFile deployment.fog.modelDrivers.models.path deployment.fog.ssh.keyFile deployment.wds.stagingPath deployment.wds.bootImagePath
            deployment.network.sharePath deployment.pxe.wds deployment.pxe.linux.bootFiles linux.registration.serverCertificate linux.packages.files linux.snaps.install.file
            linux.snaps.install.assertion linux.flatpaks.files linux.kernel.drivers.path linux.kernel.firmware linux.kernel.signing linux.identity.accounts.picture
            linux.network.wifi.authorityFile linux.network.wifi.certificateFile linux.network.connections linux.security.authorities linux.boot.background
            linux.boot.menuTheme linux.boot.logo linux.desktop.wallpaper linux.desktop.lockScreen linux.desktop.loginScreen linux.desktop.userPicture linux.desktop.fonts
            linux.files.copy.source linux.domain.keytabFile linux.domain.certificateAuthority linux.printers.ppdFile linux.shares.source linux.scripts.items.path
            linux.install.answerFile linux.install.profiles.answerFile linux.media.copy.source linux.media.initrdFiles.source linux.output.iso.path linux.output.disk.path
            linux.output.archive.path linux.output.archive.wsl.icon linux.output.content.path linux.desktop.shortcuts.icon
            """),
        (PrivacyKind.Address, """
            drivers.packs.address settings.oem.supportUrl settings.oem.supportAppUrl additions.networkAdapters.addresses additions.networkAdapters.gateways additions.networkAdapters.dnsServers
            additions.proxy additions.hosts additions.firewallRules.remoteAddresses additions.printers.host postSetup.chocolateyBootstrapUrl deployment.fog.serverUrl
            deployment.fog.clientDownloadUrl deployment.fog.clientServerAddress deployment.fog.ipxeFilesBaseUrl deployment.fog.capture.ssh.host
            deployment.fog.modelDrivers.models.pack.address deployment.fog.ssh.host deployment.wds.server deployment.pxe linux.repositories.add.url linux.repositories.mirror
            linux.repositories.securityMirror linux.registration.server linux.flatpaks.remotes.url linux.identity.timeServers linux.network.interfaces.addresses
            linux.network.interfaces.gateways linux.network.interfaces.dnsServers linux.network.dnsServers linux.network.proxy linux.security.firewall.rules.source
            linux.security.firewall.rules.destination linux.domain.server linux.domain.ldap.servers linux.domain.ldap.kerberosServer linux.domain.dnsServers
            linux.printers.address linux.install.mirror linux.install.proxy
            """),
        (PrivacyKind.Location, "postSetup.software.source linux.repositories.add.key linux.software.items.source"),
        (PrivacyKind.Computer, """
            additions.networkAdapters.computers unattend.computerName postSetup.software.conditions.computerNames postSetup.scripts.conditions.computerNames
            deployment.fog.registration.name deployment.fog.registration.nameMask deployment.fog.capture.hostName deployment.pxe.linux.machines.name linux.identity.hostName
            linux.software.items.conditions.computerNames linux.scripts.items.conditions.computerNames linux.install.profiles.hostName
            """),
        (PrivacyKind.Account, """
            additions.networkDrives.account unattend.localAccounts.name unattend.autoLogon.username domain.username domain.localAdministrators deployment.fog.publish.userName
            deployment.fog.capture.ssh.userName deployment.fog.ssh.userName deployment.wds.clientUsername deployment.network.shareUser linux.registration.account
            linux.identity.accounts.name linux.identity.removeAccounts linux.identity.groups.members linux.services.tasks.user linux.network.wifi.identity linux.security.ssh.allow
            linux.desktop.autoLogin linux.domain.account linux.domain.allow linux.domain.administrators linux.printers.allow linux.printers.deny linux.printers.account
            linux.shares.account linux.output.archive.wsl.user
            """),
        (PrivacyKind.Email, "linux.registration.email"),
        (PrivacyKind.Domain, """
            additions.networkAdapters.dnsSuffix unattend.autoLogon.domain domain.workgroup domain.domain domain.credentialDomain deployment.wds.clientDomain
            linux.network.interfaces.searchDomains linux.network.searchDomains linux.domain.domain linux.domain.netbiosDomain linux.domain.realm
            """),
        (PrivacyKind.Unit, "domain.organizationalUnit linux.domain.organizationalUnit linux.domain.ldap.searchBase"),
        (PrivacyKind.Organization, "settings.oem.manufacturer settings.oem.supportProvider unattend.registeredOrganization linux.media.whitelabel"),
        (PrivacyKind.Person, "unattend.registeredOwner unattend.localAccounts.displayName linux.identity.accounts.fullName"),
        (PrivacyKind.Group, """
            deployment.fog.publish.groups deployment.fog.registration.groups deployment.fog.registration.plugin.groups deployment.wds.imageGroup linux.identity.accounts.groups
            linux.identity.groups.name linux.identity.removeGroups linux.shares.group
            """),
        (PrivacyKind.Name, """
            name trial.switch deployment.fog.imageName deployment.fog.imagePath deployment.fog.ipxeMenuEntryName deployment.fog.registration.slug deployment.fog.registration.plugin.images
            deployment.wds.installImageName deployment.wds.bootImageName linux.shares.name additions.printers.name linux.printers.name linux.output.archive.wsl.name
            """),
        (PrivacyKind.Ssid, "additions.wifiProfiles.ssid linux.network.wifi.ssid"),
        (PrivacyKind.Mac, "unattend.computerNameIgnoredAddresses deployment.pxe.linux.machines.mac"),
        (PrivacyKind.Serial, "unattend.targetDisk.serialNumbers deployment.fog.publish.targetDisk.serialNumbers deployment.network.targetDisk.serialNumbers"),
        (PrivacyKind.Disk, """
            linux.install.disk linux.install.moreDisks linux.install.bootloader linux.install.partitions.device linux.install.profiles.disk
            linux.install.profiles.partitions.device
            """));

    /// <summary>Tous les chemins nommés ici (un test vérifie qu'ils existent).</summary>
    public static IEnumerable<string> Paths => Kinds.Keys;

    /// <summary>Nature d'un texte.</summary>
    /// <param name="path">Chemin, avec ou sans indices.</param>
    public static PrivacyKind Of(string path)
    {
        var name = WithoutIndexes(path);
        while (true)
        {
            if (Kinds.TryGetValue(name, out var kind))
            {
                return kind;
            }

            // Un réglage public est nommé en entier : une propriété ajoutée à côté ne l'est pas d'office.
            var dot = name.LastIndexOf('.');
            if (dot < 0)
            {
                return PrivacyKind.Unknown;
            }

            name = name[..dot];
            if (Kinds.GetValueOrDefault(name) == PrivacyKind.Public)
            {
                return PrivacyKind.Unknown;
            }
        }
    }

    public static string WithoutIndexes(string path) => IndexPattern.Replace(path, string.Empty);

    private static readonly System.Text.RegularExpressions.Regex IndexPattern = new(@"\[\d*\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static Dictionary<string, PrivacyKind> Build(params (PrivacyKind Kind, string Paths)[] lists) =>
        lists.SelectMany(l => l.Paths.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(p => (Path: p, l.Kind))).ToDictionary(p => p.Path, p => p.Kind, StringComparer.Ordinal);
}
