using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Une règle de validation par cas : le preset par défaut ne la déclenche pas, la modification indiquée oui.</summary>
public class PresetValidatorRuleTests
{
    private static readonly PresetValidationContext Build26200 = new() { TargetBuild = 26200 };
    private static readonly PresetValidationContext Build26100 = new() { TargetBuild = 26100 };

    private static readonly Dictionary<string, RuleCase> Cases = RuleCaseSources.With(new Dictionary<string, RuleCase>(StringComparer.Ordinal)
    {
        // Général.
        ["PRESET-020 nom vide"] = new("NTL-PRESET-020", Warning, p => p.Name = " ", "name"),
        ["PRESET-021 version en mémoire"] = new("NTL-PRESET-021", Warning, p => p.SchemaVersion = 0, "schemaVersion"),
        ["PRESET-022 énumération non définie"] = new("NTL-PRESET-022", Error, p => p.Unattend.ProtectYourPc = (ProtectYourPcLevel)99, "unattend.protectYourPc"),
        ["PRESET-022 combinaison non définie"] = new("NTL-PRESET-022", Error, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Targets = (ImageTargets)64 }), "updates.packages[0].targets"),
        ["PRESET-023 section null"] = new("NTL-PRESET-023", Error, p => p.Components = null!, "components"),
        ["PRESET-023 élément null"] = new("NTL-PRESET-023", Error, p => p.Registry.Tweaks.Add(null!), "registry.tweaks[0]"),
        ["PRESET-024 secret en clair"] = new("NTL-PRESET-024", Warning, p => p.Unattend.AdministratorPassword = SecretValue.FromPlain("x"), "unattend.administratorPassword"),
        ["PRESET-025 variable absente"] = new("NTL-PRESET-025", Error, p => p.Domain.Password = SecretValue.FromEnvironment(" "), "domain.password"),
        ["PRESET-025 variable invalide"] = new("NTL-PRESET-025", Error, p => p.Domain.Password = SecretValue.FromEnvironment("MOT=PASSE"), "domain.password"),
        ["PRESET-025 chiffrement incomplet"] = new("NTL-PRESET-025", Error, p => p.Deployment.Fog.ApiToken = new SecretValue { Storage = SecretStorage.Protected, Data = "AQAA" }, "deployment.fog.apiToken"),
        ["PRESET-026 chemin vide"] = new("NTL-PRESET-026", Error, p => p.Drivers.Sources.Add(new DriverSource { Path = "" }), "drivers.sources[0].path"),
        ["PRESET-026 pilote WinPE vide"] = new("NTL-PRESET-026", Error, p => { Unattended(p); p.Unattend.WinPEDriverPaths.Add(" "); }, "unattend.winPEDriverPaths[0]"),
        ["PRESET-027 jeton inconnu"] = new("NTL-PRESET-027", Warning, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"{source}\kb.msu" }), "updates.packages[0].path"),
        ["PRESET-028 chemin relatif"] = new("NTL-PRESET-028", Warning, p => p.Registry.RegFiles.Add("reglages.reg"), "registry.regFiles[0]"),
        ["PRESET-028 ISO relative"] = new("NTL-PRESET-028", Warning, p => { p.Output.CreateIso = true; p.Output.IsoPath = @"Sortie\windows.iso"; }, "output.isoPath"),
        ["PRESET-026 autorité Linux vide"] = LinuxRuleCase.Of("NTL-PRESET-026", Error, "security.authorities[0]", l => l.Security.Authorities.Add(" ")),
        ["PRESET-027 sortie Linux"] = LinuxRuleCase.Of("NTL-PRESET-027", Warning, "output.archive.path", l => (l.Output.Archive.Enabled, l.Output.Archive.Path) = (true, "{sortie}/x")),
        ["PRESET-028 fichier Linux"] = LinuxRuleCase.Of("NTL-PRESET-028", Warning, "files.copy[0].source", l => l.Files.Copy.Add(new() { Source = "sous/a.txt", Path = "/etc/a.txt" })),
        ["PRESET-028 sortie Linux"] = LinuxRuleCase.Of("NTL-PRESET-028", Warning, "output.archive.path", l => (l.Output.Archive.Enabled, l.Output.Archive.Path) = (true, "out/x")),
        ["PRESET-029 variable inhabituelle"] = new("NTL-PRESET-029", Warning, p => p.Domain.Password = SecretValue.FromEnvironment("MA VARIABLE"), "domain.password"),
        ["PRESET-029 variable accentuée"] = new("NTL-PRESET-029", Warning, p => p.Deployment.Network.SharePassword = SecretValue.FromEnvironment("MOT_DE_PASSE_PARTAGÉ"), "deployment.network.sharePassword"),
        ["PRESET-030 secret DPAPI"] = new("NTL-PRESET-030", Info, p => p.Deployment.Fog.ApiToken = SecretValue.FromProtected("dpapi-user", "AQAAANCMnd8BFdERjHoAwE"), "deployment.fog.apiToken"),
        ["PRESET-031 section de l'autre système"] = new("NTL-PRESET-031", Info, p => { p.System = PresetSystem.Linux; p.Components.RemoveAppx.Add("Microsoft.BingNews*"); }, "components"),

        // Composants, fonctionnalités, mises à jour, pilotes.
        ["COMP-101 motif vide"] = new("NTL-COMP-101", Error, p => p.Components.RemoveAppx.Add(""), "components.removeAppx[0]"),
        ["COMP-102 motif trop large"] = new("NTL-COMP-102", Warning, p => p.Components.RemoveCapabilities.Add("*"), "components.removeCapabilities[0]"),
        ["COMP-103 doublon"] = new("NTL-COMP-103", Warning, p => p.Components.RemoveAppx.AddRange(["Microsoft.BingWeather*", "microsoft.bingweather*"]), "components.removeAppx[1]"),
        ["COMP-104 framework protégé"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.VCLibs*"), "components.removeAppx[0]"),
        ["COMP-104 nom complet protégé"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.SecHealthUI_1000.26100.1.0_x64__8wekyb3d8bbwe"), "components.removeAppx[0]"),
        ["COMP-104 famille de frameworks"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.UI.Xaml.2.7"), "components.removeAppx[0]"),
        ["COMP-104 nom complet de framework"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.VCLibs.120.00_12.0.21005.1_x64__8wekyb3d8bbwe"), "components.removeAppx[0]"),
        ["COMP-104 motif englobant"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.Windows.*"), "components.removeAppx[0]"),
        ["COMP-104 Store"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.Add("Microsoft.WindowsStore*"), "components.removeAppx[0]"),
        ["COMP-104 App Installer"] = new("NTL-COMP-104", Warning, p => p.Components.RemoveAppx.AddRange(["Microsoft.BingWeather*", "Microsoft.DesktopAppInstaller"]), "components.removeAppx[1]"),
        ["COMP-104 pile de maintenance"] = new("NTL-COMP-104", Warning, p => p.Components.RemovePackages.Add("Package_for_ServicingStack*"), "components.removePackages[0]"),
        ["COMP-105 Edge"] = new("NTL-COMP-105", Warning, p => p.Components.RemoveAppx.Add("Microsoft.MicrosoftEdge.Stable*"), "components.removeAppx[0]"),
        ["COMP-105 mise à jour cumulative"] = new("NTL-COMP-105", Warning, p => p.Components.RemovePackages.Add("Package_for_RollupFix*"), "components.removePackages[0]"),
        ["COMP-105 fonctionnalité"] = new("NTL-COMP-105", Warning, p => p.Components.DisableFeatures.Add("NetFx4-AdvSrvs"), "components.disableFeatures[0]"),
        ["COMP-106 winget sans sa source"] = new("NTL-COMP-106", Warning, p =>
        {
            p.Components.RemoveAppx.Add("Microsoft.Winget.Platform.Source*");
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip" });
        }, "components.removeAppx[0]"),
        ["COMP-106 winget sans App Installer"] = new("NTL-COMP-106", Warning, p =>
        {
            p.Components.RemoveAppx.Add("Microsoft.DesktopAppInstaller*");
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Firefox", Kind = SoftwareKind.Winget, PackageId = "Mozilla.Firefox" });
        }, "components.removeAppx[0]"),
        ["COMP-107 paquets"] = new("NTL-COMP-107", Warning, p => p.Components.RemovePackages.Add("Microsoft-Windows-Hello-Face-Package*"), "components.removePackages"),
        ["COMP-107 paquets masqués"] = new("NTL-COMP-107", Warning, p => p.Components.UnhidePackages = true, "components.unhidePackages"),
        ["COMP-108 fichiers"] = new("NTL-COMP-108", Warning, p => p.Components.RemovePaths.Add(@"Windows\Web\Wallpaper\Theme1"), "components.removePaths"),
        ["COMP-115 lecteur"] = new("NTL-COMP-115", Error, p => p.Components.RemovePaths.Add(@"C:\Windows\Temp"), "components.removePaths[0]"),
        ["COMP-115 sortie de l'image"] = new("NTL-COMP-115", Error, p => p.Components.RemovePaths.Add(@"Windows\..\..\Donnees"), "components.removePaths[0]"),
        ["COMP-109 dossier système"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add(@"\Windows\System32\"), "components.removePaths[0]"),
        ["COMP-109 joker dans un dossier système"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add(@"Windows\System32\*.dll"), "components.removePaths[0]"),
        ["COMP-109 joker dans les profils"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add(@"Users\*"), "components.removePaths[0]"),
        ["COMP-109 motif englobant un dossier système"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add("Win*"), "components.removePaths[0]"),
        ["COMP-109 arborescence protégée"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add(@"Windows\WinSxS\Backup"), "components.removePaths[0]"),
        ["COMP-109 fichier indispensable"] = new("NTL-COMP-109", Warning, p => p.Components.RemovePaths.Add(@"Windows\System32\cmd.exe"), "components.removePaths[0]"),
        ["COMP-110 activée et désactivée"] = new("NTL-COMP-110", Warning, p =>
        {
            p.Features.EnableFeatures.Add("SMB1Protocol");
            p.Components.DisableFeatures.Add("SMB1Protocol*");
        }, "features.enableFeatures[0]"),
        ["COMP-111 ajoutée et supprimée"] = new("NTL-COMP-111", Warning, p =>
        {
            p.Features.AddCapabilities.Add("Media.WindowsMediaPlayer~~~~0.0.12.0");
            p.Components.RemoveCapabilities.Add("Media.WindowsMediaPlayer*");
        }, "features.addCapabilities[0]"),
        ["COMP-110 désactivée par un ensemble"] = new("NTL-COMP-110", Warning, p =>
        {
            p.Features.EnableFeatures.Add("Microsoft-Hyper-V-All");
            p.Components.RemoveBundles.Add("hyper-v");
        }, "features.enableFeatures[0]"),
        ["COMP-123 fonctionnalité d'un ensemble"] = new("NTL-COMP-123", Warning, p =>
        {
            p.Features.EnableFeatures.Add("Microsoft-Windows-Subsystem-Linux");
            p.Components.RemoveBundles.Add("wsl");
        }, "features.enableFeatures[0]"),
        ["COMP-123 capacité d'un ensemble"] = new("NTL-COMP-123", Warning, p =>
        {
            p.Features.AddCapabilities.Add("Language.Fonts.Jpan~~~und-JPAN~0.0.1.0");
            p.Components.RemoveBundles.Add("input-asia");
        }, "features.addCapabilities[0]"),
        ["COMP-112 NetFx3 sans source"] = new("NTL-COMP-112", Error, p => { p.Features.EnableFeatures.Add("NetFx3"); p.Features.FeatureSource = null; }, "features.featureSource"),
        ["COMP-113 suppression des fichiers"] = new("NTL-COMP-113", Warning, p => { p.Components.DisableFeatures.Add("SMB1Protocol"); p.Components.RemoveFeaturePayload = true; }, "components.removeFeaturePayload"),
        ["COMP-124 conservé pour une fonction protégée"] = new("NTL-COMP-124", Info, p =>
        {
            p.Components.Protect.Add("printing");
            p.Services.Remove.Add("Spooler");
        }, "components.protect[0]"),
        ["COMP-125 retrait au-delà du niveau"] = new("NTL-COMP-125", Warning, p =>
        {
            p.Components.Level = RemovalLevel.Native;
            p.Components.RemovePackages.Add("Contoso~*");
        }, "components.level"),
        ["COMP-126 fonction inconnue"] = new("NTL-COMP-126", Warning, p => p.Components.Protect.Add("fonction-absente"), "components.protect[0]"),
        ["COMP-127 service nécessaire désactivé"] = new("NTL-COMP-127", Warning, p =>
        {
            p.Components.Protect.Add("printing");
            p.Services.Changes.Add(new ServiceChange { Name = "Spooler", StartMode = ServiceStartMode.Disabled });
        }, "services.changes[0]"),
        ["COMP-128 Sysmon sans sa fonctionnalité"] = new("NTL-COMP-128", Warning, p => p.Features.StartSysmon = true, "features.startSysmon"),
        ["COMP-129 deux Sysmon"] = new("NTL-COMP-129", Warning, p =>
        {
            p.Features.EnableFeatures.Add("Sysmon");
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Sysmon", Kind = SoftwareKind.Winget, PackageId = "Microsoft.Sysinternals.Sysmon" });
        }, "postSetup.software[0]"),
        ["COMP-131 retour d'aucune application connue"] = new("NTL-COMP-131", Warning, p =>
        {
            p.Components.BlockAppsReturn = true;
            p.Components.RemoveAppx.Add("Microsoft.BingSearch*");
        }, "components.blockAppsReturn"),
        ["COMP-130 tâche activée et supprimée"] = new("NTL-COMP-130", Warning, p =>
        {
            p.Components.RemoveTasks.Add(@"\Microsoft\Windows\Maps\*");
            p.Components.EnableTasks.Add(@"\Microsoft\Windows\Maps\MapsUpdateTask");
        }, "components.enableTasks[0]"),
        ["COMP-114 WebView2"] = new("NTL-COMP-114", Warning, p => p.Components.RemovePackages.Add("*WebView2*"), "components.removePackages[0]"),
        ["COMP-115 lien de compatibilité"] = new("NTL-COMP-115", Error, p => p.Components.RemovePaths.Add(@"Documents and Settings\Contoso"), "components.removePaths[0]"),
        ["COMP-116 ensemble inconnu"] = new("NTL-COMP-116", Warning, p => p.Components.RemoveBundles.Add("tout"), "components.removeBundles[0]"),
        ["COMP-117 ensemble risqué"] = new("NTL-COMP-117", Warning, p => p.Components.RemoveBundles.Add("windows-update"), "components.removeBundles[0]"),
        ["COMP-118 application système"] = new("NTL-COMP-118", Error, p => p.Components.RemoveSystemApps.Add(@"Windows\SystemApps\Contoso"), "components.removeSystemApps[0]"),
        ["COMP-118 tâche"] = new("NTL-COMP-118", Error, p => p.Components.RemoveTasks.Add("/Microsoft/Windows/Maps/*"), "components.removeTasks[0]"),
        ["COMP-118 service"] = new("NTL-COMP-118", Error, p => p.Services.Remove.Add("!"), "services.remove[0]"),
        ["COMP-118 pilote de Windows"] = new("NTL-COMP-118", Error, p => p.Drivers.RemoveInboxDrivers.Add(@"C:\Windows\INF\usb.inf"), "drivers.removeInboxDrivers[0]"),
        ["COMP-119 magasin de composants"] = new("NTL-COMP-119", Warning, p => p.Components.TrimComponentStore = true, "components.trimComponentStore"),
        ["COMP-120 application système utile"] = new("NTL-COMP-120", Warning, p => p.Components.RemoveSystemApps.Add("Microsoft.Windows.StartMenuExperienceHost*"), "components.removeSystemApps[0]"),
        ["COMP-121 service utile"] = new("NTL-COMP-121", Warning, p => p.Services.Remove.AddRange(["DiagTrack", "RpcSs"]), "services.remove[1]"),
        ["COMP-122 ajout après la réduction"] = new("NTL-COMP-122", Warning, p =>
        {
            p.Components.TrimComponentStore = true;
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "NetFx3", Content = "dism.exe /Online /Enable-Feature /FeatureName:NetFx3" });
        }, "postSetup.scripts[0]"),
        ["DRV-106 pilote utile"] = new("NTL-DRV-106", Warning, p => p.Drivers.RemoveInboxDrivers.Add("disk.inf"), "drivers.removeInboxDrivers[0]"),
        ["UPD-020 en ligne sans type"] = new("NTL-UPD-020", Warning, p => p.Updates.Online = new OnlineUpdateOptions { Enabled = true, Kinds = [] }, "updates.online.kinds"),
        ["UPD-021 type non cherché"] = new("NTL-UPD-021", Warning, p => p.Updates.Online = new OnlineUpdateOptions { Enabled = true, Kinds = [UpdateKind.Cumulative, UpdateKind.LanguagePack] }, "updates.online.kinds[1]"),
        ["UPD-022 dossier incorrect"] = new("NTL-UPD-022", Error, p => p.Updates.Online = new OnlineUpdateOptions { Enabled = true, Folder = @"D:\MAJ?" }, "updates.online.folder"),
        ["UPD-040 build illisible"] = new("NTL-UPD-040", Error, p => p.Updates.Online = new OnlineUpdateOptions { Enabled = true, Build = "24H2" }, "updates.online.build"),
        ["UPD-101 aucune cible"] = new("NTL-UPD-101", Error, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Targets = ImageTargets.None }), "updates.packages[0].targets"),
        ["UPD-102 cible non traitée"] = new("NTL-UPD-102", Warning, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Targets = ImageTargets.Install | ImageTargets.WinRE }), "updates.packages[0].targets"),
        ["UPD-103 resetBase seul"] = new("NTL-UPD-103", Warning, p => p.Updates.ResetBase = true, "updates.resetBase"),
        ["UPD-104 extension"] = new("NTL-UPD-104", Warning, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.zip" }), "updates.packages[0].path"),
        ["UPD-105 doublon"] = new("NTL-UPD-105", Warning, p => p.Updates.Packages.AddRange([new UpdatePackage { Path = @"C:\MAJ\kb.msu" }, new UpdatePackage { Path = @"c:/maj/KB.msu" }]), "updates.packages[1].path"),
        ["UPD-106 édition"] = new("NTL-UPD-106", Error, p => p.Updates.Packages.Add(new UpdatePackage { Path = @"C:\MAJ\kb.msu", Editions = ["6", "0"] }), "updates.packages[0].editions[1]"),
        ["UPD-107 nettoyé deux fois"] = new("NTL-UPD-107", Warning, p => { p.Updates.StartComponentCleanup = true; p.Updates.ResetBase = true; p.Updates.ResetBaseAtFirstStart = true; }, "updates.resetBaseAtFirstStart"),
        ["UPD-108 kit de Defender"] = new("NTL-UPD-108", Error, p => p.Updates.Defender = new DefenderUpdateOptions { InImage = true, Kit = @"C:\MAJ\kit.exe" }, "updates.defender.kit"),
        ["UPD-109 définitions de Defender"] = new("NTL-UPD-109", Error, p => p.Updates.Defender = new DefenderUpdateOptions { AtFirstStart = true, Installer = @"C:\MAJ\mpam.zip" }, "updates.defender.installer"),
        ["DRV-101 aucune cible"] = new("NTL-DRV-101", Error, p => p.Drivers.Sources.Add(new DriverSource { Path = @"C:\Pilotes", Targets = ImageTargets.None }), "drivers.sources[0].targets"),
        ["DRV-102 cible non traitée"] = new("NTL-DRV-102", Warning, p => p.Drivers.Sources.Add(new DriverSource { Path = @"C:\Pilotes", Targets = ImageTargets.BootWinPE }), "drivers.sources[0].targets"),
        ["DRV-107 source"] = new("NTL-DRV-107", Warning, p => p.Drivers.Sources.Add(new DriverSource { Path = @"D:\pilotes", OnlyForHardware = true }), "drivers.sources[0].onlyForHardware"),
        ["DRV-107 pack"] = new("NTL-DRV-107", Warning, p => p.Drivers.Packs.Add(new DriverPackReference { Model = "Latitude 5450", OnlyForHardware = true }), "drivers.packs[0].onlyForHardware"),
        ["DRV-103 non signés"] = new("NTL-DRV-103", Warning, p => p.Drivers.ForceUnsigned = true, "drivers.forceUnsigned"),
        ["DRV-104 motif vide"] = new("NTL-DRV-104", Error, p => p.Drivers.RemoveDrivers.Add(""), "drivers.removeDrivers[0]"),
        ["DRV-105 motif trop large"] = new("NTL-DRV-105", Warning, p => p.Drivers.RemoveDrivers.Add("*.inf"), "drivers.removeDrivers[0]"),

        // Registre, services, paramètres.
        ["REG-101 réglage vide"] = new("NTL-REG-101", Error, p => p.Registry.Tweaks.Add(" "), "registry.tweaks[0]"),
        ["REG-102 réglage inconnu"] = new("NTL-REG-102", Error, p => p.Registry.Tweaks.Add("privacy.disable-everything"), "registry.tweaks[0]", new PresetValidationContext { IsKnownTweak = PresetSampleTests.CanonicalTweaks.Contains }),
        ["REG-103 format"] = new("NTL-REG-103", Warning, p => p.Registry.Tweaks.Add("Privacy_Telemetry"), "registry.tweaks[0]"),
        ["REG-104 doublon"] = new("NTL-REG-104", Warning, p => p.Registry.Tweaks.AddRange(["shell.disable-widgets", "shell.disable-widgets"]), "registry.tweaks[1]"),
        ["REG-105 extension"] = new("NTL-REG-105", Warning, p => p.Registry.RegFiles.Add(@"C:\Reglages\conf.txt"), "registry.regFiles[0]"),
        ["REG-106 clé vide"] = new("NTL-REG-106", Error, p => p.Registry.Operations.Add(new RegistryOperation { Key = "" }), "registry.operations[0].key"),
        ["REG-107 ruche indisponible"] = new("NTL-REG-107", Error, p => p.Registry.Operations.Add(RegistryOperation.DeleteKey(@"HKLM\HARDWARE\Domains")), "registry.operations[0].key"),
        ["REG-107 profil inconnu"] = new("NTL-REG-107", Error, p => p.Registry.Operations.Add(RegistryOperation.DeleteKey(@"HKU\S-1-5-21-1-2-3-1001\Software")), "registry.operations[0].key"),
        ["REG-107 racine inconnue"] = new("NTL-REG-107", Error, p => p.Registry.Operations.Add(RegistryOperation.DeleteKey(@"HKXX\Software")), "registry.operations[0].key"),
        ["REG-108 jeu de contrôle en dur"] = new("NTL-REG-108", Warning, p => p.Registry.Operations.Add(RegistryOperation.SetDword(@"HKLM\SYSTEM\ControlSet001\Services\DiagTrack", "Start", 4)), "registry.operations[0].key"),
        ["REG-109 DWORD texte"] = new("NTL-REG-109", Error, p => p.Registry.Operations.Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Test", Name = "A", Data = "abc" }), "registry.operations[0].data"),
        ["REG-109 DWORD trop grand"] = new("NTL-REG-109", Error, p => p.Registry.Operations.Add(new RegistryOperation { Key = @"HKCU\Software\Test", Name = "A", Data = "0x1FFFFFFFF" }), "registry.operations[0].data"),
        ["REG-109 binaire"] = new("NTL-REG-109", Error, p => p.Registry.Operations.Add(new RegistryOperation { Key = @"HKCU\Software\Test", Name = "A", Type = RegistryValueType.Binary, Data = "0g,12" }), "registry.operations[0].data"),
        ["REG-110 réglage risqué"] = new("NTL-REG-110", Warning, p => p.Registry.Tweaks.Add("security.disable-uac"), "registry.tweaks[0]"),
        ["REG-111 BypassNRO récent"] = new("NTL-REG-111", Warning, p => p.Registry.Tweaks.Add("oobe.bypass-nro"), "registry.tweaks[0]", Build26200),
        ["SVC-101 nom vide"] = new("NTL-SVC-101", Error, p => p.Services.Changes.Add(new ServiceChange { Name = "" }), "services.changes[0].name"),
        ["SVC-102 nom invalide"] = new("NTL-SVC-102", Error, p => p.Services.Changes.Add(new ServiceChange { Name = @"Services\DiagTrack" }), "services.changes[0].name"),
        ["SVC-101 dépendance retirée sans service"] = new("NTL-SVC-101", Error, p => p.Services.RemoveDependencies.Add(new ServiceDependencyRemoval { Dependencies = ["Spooler"] }), "services.removeDependencies[0].name"),
        ["SVC-102 dépendance invalide"] = new("NTL-SVC-102", Error, p => p.Services.RemoveDependencies.Add(new ServiceDependencyRemoval { Name = "Fax", Dependencies = [@"a\b"] }), "services.removeDependencies[0].dependencies[0]"),
        ["SVC-103 doublon"] = new("NTL-SVC-103", Warning, p => p.Services.Changes.AddRange([new ServiceChange { Name = "DiagTrack" }, new ServiceChange { Name = "diagtrack", StartMode = ServiceStartMode.Manual }]), "services.changes[1].name"),
        ["SVC-104 service critique"] = new("NTL-SVC-104", Warning, p => p.Services.Changes.Add(new ServiceChange { Name = "wuauserv" }), "services.changes[0].startMode"),
        ["SVC-105 démarrage pilote"] = new("NTL-SVC-105", Warning, p => p.Services.Changes.Add(new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Boot }), "services.changes[0].startMode"),
        ["SVC-106 Bureau à distance"] = new("NTL-SVC-106", Warning, p =>
        {
            p.Registry.Tweaks.Add("remote.enable-rdp");
            p.Services.Changes.Add(new ServiceChange { Name = "TermService" });
        }, "services.changes[0].startMode"),
        ["DISM-101 langue"] = new("NTL-DISM-101", Error, p => p.Settings.SystemLocale = "francais", "settings.systemLocale"),
        ["DISM-101 langue vide"] = new("NTL-DISM-101", Error, p => p.Settings.UILanguage = "", "settings.uiLanguage"),
        ["DISM-102 clavier"] = new("NTL-DISM-102", Error, p => p.Settings.InputLocale = "AZERTY", "settings.inputLocale"),
        ["DISM-103 fuseau IANA"] = new("NTL-DISM-103", Error, p => p.Settings.TimeZone = "Europe/Paris", "settings.timeZone"),
        ["DISM-103 fuseau invalide"] = new("NTL-DISM-103", Error, p => p.Settings.TimeZone = "Heure : Paris", "settings.timeZone"),
        ["DISM-104 associations"] = new("NTL-DISM-104", Warning, p => p.Settings.DefaultAppAssociations = @"C:\Assoc\apps.json", "settings.defaultAppAssociations"),
        ["DISM-105 langue inconnue"] = new("NTL-DISM-105", Warning, p => p.Settings.SystemLocale = "de-DE", "settings.systemLocale", new PresetValidationContext { IsKnownLocale = l => l == "fr-FR" }),
        ["DISM-106 fuseau inconnu"] = new("NTL-DISM-106", Warning, p => p.Settings.TimeZone = "Mars Standard Time", "settings.timeZone", new PresetValidationContext { IsKnownTimeZone = z => z == "Romance Standard Time" }),
        ["FILE-102 destination vide"] = new("NTL-FILE-102", Error, p => p.Settings.Files.Add(new FileCopy { Source = @"C:\Fonds", Destination = " " }), "settings.files[0].destination"),
        ["FILE-102 destination hôte"] = new("NTL-FILE-102", Error, p => p.Settings.Files.Add(new FileCopy { Source = @"C:\Fonds", Destination = @"C:\Windows\Web" }), "settings.files[0].destination"),
        ["FILE-103 menu Démarrer"] = new("NTL-FILE-103", Warning, p => p.Settings.StartLayout = @"C:\Start\LayoutModification.xml", "settings.startLayout", Build26100),
        ["FILE-104 URL du support"] = new("NTL-FILE-104", Warning, p => p.Settings.Oem = new OemInformation { SupportUrl = "support.contoso" }, "settings.oem.supportUrl"),
        ["FILE-105 logo"] = new("NTL-FILE-105", Warning, p => p.Settings.Oem = new OemInformation { LogoPath = @"C:\OEM\logo.png" }, "settings.oem.logoPath"),

        // Fichier de réponses.
        ["UNATT-101 écrit nulle part"] = new("NTL-UNATT-101", Warning, p => { Unattended(p); p.Unattend.WriteToMedia = false; }, "unattend"),
        ["UNATT-102 désactivé mais configuré"] = new("NTL-UNATT-102", Info, p => p.Unattend.LocalAccounts.Add(Account("Support")), "unattend.enabled"),
        ["UNATT-103 fichier personnalisé"] = new("NTL-UNATT-103", Info, p => { Unattended(p); p.Unattend.CustomAnswerFile = @"C:\Reponses\autounattend.xml"; }, "unattend.customAnswerFile"),
        ["UNATT-104 langue"] = new("NTL-UNATT-104", Error, p => { Unattended(p); p.Unattend.UILanguage = "français"; }, "unattend.uiLanguage"),
        ["UNATT-105 clavier"] = new("NTL-UNATT-105", Error, p => { Unattended(p); p.Unattend.InputLocale = "040c"; }, "unattend.inputLocale"),
        ["UNATT-106 fuseau"] = new("NTL-UNATT-106", Error, p => { Unattended(p); p.Unattend.TimeZone = "Europe/Paris"; }, "unattend.timeZone"),
        ["UNATT-107 clé de produit"] = new("NTL-UNATT-107", Error, p => { Unattended(p); p.Unattend.ProductKey = "ABCDE-12345"; }, "unattend.productKey"),
        ["UNATT-108 index et nom"] = new("NTL-UNATT-108", Warning, p => { Unattended(p); p.Unattend.EditionIndex = 6; p.Unattend.EditionName = "Windows 11 Pro"; }, "unattend.editionName"),
        ["UNATT-109 index"] = new("NTL-UNATT-109", Error, p => { Unattended(p); p.Unattend.EditionIndex = 0; }, "unattend.editionIndex"),
        ["UNATT-110 sans effacement"] = new("NTL-UNATT-110", Warning, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.UefiGpt; p.Unattend.WipeDisk = false; }, "unattend.wipeDisk"),
        ["UNATT-111 disque effacé"] = new("NTL-UNATT-111", Info, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.BiosMbr; }, "unattend.wipeDisk"),
        ["UNATT-112 partition EFI"] = new("NTL-UNATT-112", Error, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.UefiGpt; p.Unattend.EfiPartitionSizeMb = 50; }, "unattend.efiPartitionSizeMb"),
        ["UNATT-112 partition système"] = new("NTL-UNATT-112", Error, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.BiosMbr; p.Unattend.SystemPartitionSizeMb = 50; }, "unattend.systemPartitionSizeMb"),
        ["UNATT-112 partition de récupération"] = new("NTL-UNATT-112", Error, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.BiosMbrWithRecovery; p.Unattend.RecoveryPartitionSizeMb = 0; }, "unattend.recoveryPartitionSizeMb"),
        ["UNATT-112 disque"] = new("NTL-UNATT-112", Error, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.UefiGpt; p.Unattend.DiskId = -1; }, "unattend.diskId"),
        ["UNATT-148 récupération BIOS"] = new("NTL-UNATT-148", Warning, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.BiosMbrWithRecovery; p.Unattend.RecoveryPartitionSizeMb = 300; }, "unattend.recoveryPartitionSizeMb"),
        ["UNATT-148 récupération"] = new("NTL-UNATT-148", Warning, p => { Unattended(p); p.Unattend.DiskLayout = DiskLayoutKind.UefiGptWithRecovery; p.Unattend.RecoveryPartitionSizeMb = 300; }, "unattend.recoveryPartitionSizeMb"),
        ["UNATT-113 nom manquant"] = new("NTL-UNATT-113", Error, p => Named(p, ComputerNameMode.Fixed, null), "unattend.computerName"),
        ["UNATT-113 modèle manquant"] = new("NTL-UNATT-113", Error, p => Named(p, ComputerNameMode.Pattern, " "), "unattend.computerName"),
        ["UNATT-114 nom trop long"] = new("NTL-UNATT-114", Error, p => Named(p, ComputerNameMode.Fixed, "POSTE-COMPTABILITE"), "unattend.computerName"),
        ["UNATT-114 modèle trop long"] = new("NTL-UNATT-114", Error, p => Named(p, ComputerNameMode.Pattern, "COMPTA-{SERIAL:10}"), "unattend.computerName"),
        ["UNATT-115 espace"] = new("NTL-UNATT-115", Error, p => Named(p, ComputerNameMode.Fixed, "PC 01"), "unattend.computerName"),
        ["UNATT-115 point"] = new("NTL-UNATT-115", Error, p => Named(p, ComputerNameMode.Fixed, "PC.01"), "unattend.computerName"),
        ["UNATT-116 chiffres"] = new("NTL-UNATT-116", Error, p => Named(p, ComputerNameMode.Fixed, "123456"), "unattend.computerName"),
        ["UNATT-117 astérisque"] = new("NTL-UNATT-117", Error, p => Named(p, ComputerNameMode.Fixed, "*"), "unattend.computerName"),
        ["UNATT-117 astérisque en modèle"] = new("NTL-UNATT-117", Error, p => Named(p, ComputerNameMode.Pattern, " * "), "unattend.computerName"),
        ["UNATT-118 non DNS"] = new("NTL-UNATT-118", Error, p => Named(p, ComputerNameMode.Fixed, "PC_01"), "unattend.computerName"),
        ["UNATT-118 tiret final"] = new("NTL-UNATT-118", Error, p => Named(p, ComputerNameMode.Fixed, "PC-"), "unattend.computerName"),
        ["UNATT-118 modèle accentué"] = new("NTL-UNATT-118", Error, p => Named(p, ComputerNameMode.Pattern, "École-{MAC:4}"), "unattend.computerName"),
        ["UNATT-119 nom ignoré"] = new("NTL-UNATT-119", Warning, p => Named(p, ComputerNameMode.Random, "PC-01"), "unattend.computerName"),
        ["UNATT-119 astérisque en saisie"] = new("NTL-UNATT-119", Warning, p => Named(p, ComputerNameMode.Prompt, "*"), "unattend.computerName"),
        ["UNATT-119 nom proposé trop long"] = new("NTL-UNATT-119", Warning, p => Named(p, ComputerNameMode.Prompt, "POSTE-COMPTABILITE"), "unattend.computerName"),
        ["UNATT-119 caractère refusé du nom proposé"] = new("NTL-UNATT-119", Warning, p => Named(p, ComputerNameMode.Prompt, "PC 01"), "unattend.computerName"),
        ["UNATT-119 jeton proposé inconnu"] = new("NTL-UNATT-119", Warning, p => Named(p, ComputerNameMode.Prompt, "PC-{MODEL:4}"), "unattend.computerName"),
        ["UNATT-120 jeton inconnu"] = new("NTL-UNATT-120", Error, p => Named(p, ComputerNameMode.Pattern, "PC-{MODEL:4}"), "unattend.computerName"),
        ["UNATT-120 espaces dans un jeton"] = new("NTL-UNATT-120", Error, p => Named(p, ComputerNameMode.Pattern, "PC-{ SERIAL:4 }"), "unattend.computerName"),
        ["UNATT-120 longueur de jeton"] = new("NTL-UNATT-120", Error, p => Named(p, ComputerNameMode.Pattern, "PC-{RANDOM:0}"), "unattend.computerName"),
        ["UNATT-121 modèle sans jeton"] = new("NTL-UNATT-121", Error, p => Named(p, ComputerNameMode.Pattern, "PC-FIXE"), "unattend.computerName"),
        ["UNATT-122 nom de compte"] = new("NTL-UNATT-122", Error, p => { Named(p, ComputerNameMode.Fixed, "Support"); p.Unattend.LocalAccounts.Add(Account("support")); }, "unattend.computerName"),
        ["UNATT-123 compte vide"] = new("NTL-UNATT-123", Error, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account(" ")); }, "unattend.localAccounts[0].name"),
        ["UNATT-123 compte trop long"] = new("NTL-UNATT-123", Error, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Compte-de-support-informatique")); }, "unattend.localAccounts[0].name"),
        ["UNATT-123 caractères"] = new("NTL-UNATT-123", Error, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("sup@port")); }, "unattend.localAccounts[0].name"),
        ["UNATT-124 nom réservé"] = new("NTL-UNATT-124", Error, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Administrateur")); }, "unattend.localAccounts[0].name"),
        ["UNATT-125 compte en double"] = new("NTL-UNATT-125", Error, p => { Unattended(p); p.Unattend.LocalAccounts.AddRange([Account("Support"), Account("SUPPORT")]); }, "unattend.localAccounts[1].name"),
        ["UNATT-126 sans mot de passe"] = new("NTL-UNATT-126", Warning, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Eleve", password: false)); }, "unattend.localAccounts[0].password"),
        ["UNATT-127 aucun administrateur"] = new("NTL-UNATT-127", Warning, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Eleve", admin: false)); }, "unattend.localAccounts"),
        ["UNATT-128 aucun compte"] = new("NTL-UNATT-128", Info, p => Unattended(p), "unattend.localAccounts"),
        ["UNATT-129 administrateur intégré"] = new("NTL-UNATT-129", Warning, p => { Unattended(p); p.Unattend.EnableBuiltInAdministrator = true; }, "unattend.administratorPassword"),
        ["UNATT-130 autologon sans compte"] = new("NTL-UNATT-130", Error, p => { Unattended(p); p.Unattend.AutoLogon.Enabled = true; }, "unattend.autoLogon.username"),
        ["UNATT-131 autologon sans mot de passe"] = new("NTL-UNATT-131", Warning, p => AutoLogon(p, "Support", password: false), "unattend.autoLogon.password"),
        ["UNATT-132 nombre d'ouvertures"] = new("NTL-UNATT-132", Error, p => { AutoLogon(p, "Support"); p.Unattend.AutoLogon.LogonCount = 0; }, "unattend.autoLogon.logonCount"),
        ["UNATT-133 autologon compte inconnu"] = new("NTL-UNATT-133", Warning, p => AutoLogon(p, "Inconnu"), "unattend.autoLogon.username"),
        ["UNATT-134 BypassNRO récent"] = new("NTL-UNATT-134", Warning, p => { Unattended(p); p.Unattend.BypassNetworkRequirement = true; }, "unattend.bypassNetworkRequirement", Build26200),
        ["UNATT-135 mots de passe masqués"] = new("NTL-UNATT-135", Info, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Support")); }, "unattend.hidePasswords"),
        ["UNATT-136 mots de passe en clair"] = new("NTL-UNATT-136", Warning, p => { Unattended(p); p.Unattend.HidePasswords = false; p.Unattend.LocalAccounts.Add(Account("Support")); }, "unattend.hidePasswords"),
        ["UNATT-137 pas de nettoyage"] = new("NTL-UNATT-137", Warning, p => { Unattended(p); p.Unattend.LocalAccounts.Add(Account("Support")); p.PostSetup.CleanupAnswerFiles = false; }, "postSetup.cleanupAnswerFiles"),
        ["UNATT-138 commande vide"] = new("NTL-UNATT-138", Error, p => { Unattended(p); p.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = " " }); }, "unattend.firstLogonCommands[0].commandLine"),
        ["UNATT-139 redémarrage"] = new("NTL-UNATT-139", Error, p => { Unattended(p); p.Unattend.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd /c echo", WillReboot = "Parfois" }); }, "unattend.specializeCommands[0].willReboot"),
        ["UNATT-140 UAC"] = new("NTL-UNATT-140", Warning, p => { Unattended(p); p.Unattend.DisableUac = true; }, "unattend.disableUac"),
        ["UNATT-141 nom complet"] = new("NTL-UNATT-141", Error, p => { Unattended(p); p.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Support", DisplayName = new string('x', 257), Password = SecretValue.PromptAtBuild() }); }, "unattend.localAccounts[0].displayName"),
        ["UNATT-142 réglages Windows PE"] = new("NTL-UNATT-142", Warning, p =>
        {
            Unattended(p);
            p.Unattend.WriteToMedia = false;
            p.Unattend.EmbedInImage = true;
            p.Unattend.BypassHardwareRequirements = true;
        }, "unattend.writeToMedia"),
        ["UNATT-143 CopyProfile"] = new("NTL-UNATT-143", Info, p => { Unattended(p); p.Unattend.CopyProfile = true; }, "unattend.copyProfile"),
        ["UNATT-144 serveur"] = new("NTL-UNATT-144", Warning, p => Unattended(p), "unattend.administratorPassword", new PresetValidationContext { TargetIsServer = true }),
        ["UNATT-145 extension"] = new("NTL-UNATT-145", Warning, p => { Unattended(p); p.Unattend.CustomAnswerFile = @"C:\Reponses\reponses.txt"; }, "unattend.customAnswerFile"),
        ["UNATT-146 langue inconnue"] = new("NTL-UNATT-146", Warning, p => { Unattended(p); p.Unattend.UserLocale = "de-DE"; }, "unattend.userLocale", new PresetValidationContext { IsKnownLocale = l => l == "fr-FR" }),
        ["UNATT-147 fuseau inconnu"] = new("NTL-UNATT-147", Warning, p => Unattended(p), "unattend.timeZone", new PresetValidationContext { IsKnownTimeZone = _ => false }),
        ["UNATT-149 nom fixe avec WDS"] = new("NTL-UNATT-149", Warning, p => { Named(p, ComputerNameMode.Fixed, "PC-01"); Wds(p); }, "unattend.computerName"),
        ["UNATT-149 nom fixe avec le kit réseau"] = new("NTL-UNATT-149", Warning, p => { Named(p, ComputerNameMode.Fixed, "PC-01"); Kit(p); }, "unattend.computerName"),
        ["UNATT-149 nom fixe avec une image FOG"] = new("NTL-UNATT-149", Warning, p => { Named(p, ComputerNameMode.Fixed, "PC-01"); Fog(p); }, "unattend.computerName"),
        ["UNATT-150 un seul caractère"] = new("NTL-UNATT-150", Error, p => Named(p, ComputerNameMode.Fixed, "A"), "unattend.computerName"),
        ["UNATT-151 chaîne SID"] = new("NTL-UNATT-151", Error, p => Named(p, ComputerNameMode.Fixed, "ba"), "unattend.computerName"),
        ["UNATT-151 mot réservé"] = new("NTL-UNATT-151", Error, p => Named(p, ComputerNameMode.Fixed, "SERVER"), "unattend.computerName"),
        ["UNATT-151 RFC 952"] = new("NTL-UNATT-151", Error, p => Named(p, ComputerNameMode.Fixed, "Gateway"), "unattend.computerName"),

        // Domaine.
        ["DOM-101 groupe de travail vide"] = new("NTL-DOM-101", Error, p => { p.Domain.Mode = DomainJoinMode.Workgroup; p.Domain.Workgroup = ""; }, "domain.workgroup"),
        ["DOM-101 groupe de travail trop long"] = new("NTL-DOM-101", Error, p => { p.Domain.Mode = DomainJoinMode.Workgroup; p.Domain.Workgroup = "GROUPE-DE-TRAVAIL-LONG"; }, "domain.workgroup"),
        ["DOM-102 domaine"] = new("NTL-DOM-102", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Domain = null; }, "domain.domain"),
        ["DOM-103 compte"] = new("NTL-DOM-103", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Username = null; }, "domain.username"),
        ["DOM-104 mot de passe"] = new("NTL-DOM-104", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Password = null; }, "domain.password"),
        ["DOM-105 DOMAINE\\compte"] = new("NTL-DOM-105", Error, p => { Join(p, DomainJoinMode.Unattend); p.Domain.Username = @"CORP\svc-join"; }, "domain.username"),
        ["DOM-105 DOMAINE\\compte après installation"] = new("NTL-DOM-105", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Username = @"CORP\svc-join"; }, "domain.username"),
        ["DOM-106 nom de domaine"] = new("NTL-DOM-106", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Domain = "corp_contoso!"; }, "domain.domain"),
        ["DOM-107 domaine à un niveau"] = new("NTL-DOM-107", Warning, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.Domain = "CORP"; }, "domain.domain"),
        ["DOM-108 unité d'organisation"] = new("NTL-DOM-108", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.OrganizationalUnit = "Postes"; }, "domain.organizationalUnit"),
        ["DOM-108 unité sans domaine"] = new("NTL-DOM-108", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.OrganizationalUnit = "OU=Postes,OU=Paris"; }, "domain.organizationalUnit"),
        ["DOM-109 sans fichier de réponses"] = new("NTL-DOM-109", Error, p => Join(p, DomainJoinMode.Unattend), "domain.mode"),
        ["DOM-109 blob sans fichier de réponses"] = new("NTL-DOM-109", Error, p => { p.Domain.Mode = DomainJoinMode.OfflineBlob; p.Domain.OfflineBlobFile = @"C:\Blobs\PC-01.txt"; }, "domain.mode"),
        ["DOM-110 mot de passe en clair"] = new("NTL-DOM-110", Warning, p => { Unattended(p); Join(p, DomainJoinMode.Unattend); }, "domain.password"),
        ["DOM-110 mot de passe du compte ordinateur"] = new("NTL-DOM-110", Warning, p =>
        {
            Unattended(p);
            Join(p, DomainJoinMode.Unattend);
            p.Domain.UnsecureJoin = true;
            p.Domain.MachinePassword = SecretValue.FromEnvironment("NTLIKE_MACHINE_PASSWORD");
        }, "domain.machinePassword"),
        ["DOM-111 blob manquant"] = new("NTL-DOM-111", Error, p => { p.Domain.Mode = DomainJoinMode.OfflineBlob; p.Domain.BlobMethod = OfflineBlobMethod.RequestOdj; }, "domain.offlineBlobFile"),
        ["DOM-112 un blob par poste"] = new("NTL-DOM-112", Info, p => { p.Domain.Mode = DomainJoinMode.OfflineBlob; p.Domain.OfflineBlobFile = @"C:\Blobs\PC-01.txt"; }, "domain.offlineBlobFile"),
        ["DOM-113 sans attente du réseau"] = new("NTL-DOM-113", Warning, p => { Join(p, DomainJoinMode.PostSetup); p.PostSetup.WaitForNetwork = false; }, "postSetup.waitForNetwork"),
        ["DOM-114 tentatives"] = new("NTL-DOM-114", Warning, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.RetryCount = 0; }, "domain.retryCount"),
        ["DOM-114 délai"] = new("NTL-DOM-114", Warning, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.RetryDelaySeconds = 3601; }, "domain.retryDelaySeconds"),
        ["DOM-115 FOG désactivé"] = new("NTL-DOM-115", Warning, p => p.Domain.Mode = DomainJoinMode.FogClient, "domain.mode"),
        ["DOM-116 client FOG absent"] = new("NTL-DOM-116", Warning, p => { p.Domain.Mode = DomainJoinMode.FogClient; Fog(p); p.Deployment.Fog.InstallClient = false; }, "deployment.fog.installClient"),
        ["DOM-117 approbation FOG"] = new("NTL-DOM-117", Info, p => { p.Domain.Mode = DomainJoinMode.FogClient; Fog(p); }, "domain.mode"),
        ["DOM-118 administrateurs sans jonction"] = new("NTL-DOM-118", Warning, p => p.Domain.LocalAdministrators.Add(@"CORP\Support-Postes"), "domain.localAdministrators"),
        ["DOM-118 administrateurs avec le client FOG"] = new("NTL-DOM-118", Warning, p => { p.Domain.Mode = DomainJoinMode.FogClient; Fog(p); p.Domain.LocalAdministrators.Add(@"CORP\Support-Postes"); }, "domain.localAdministrators"),
        ["DOM-119 format d'administrateur"] = new("NTL-DOM-119", Warning, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.LocalAdministrators.Add(@"CORP\Support\Postes"); }, "domain.localAdministrators[0]"),
        ["DOM-119 nom seul sans domaine"] = new("NTL-DOM-119", Warning, p => { OfflineBlob(p); p.Domain.LocalAdministrators.Add("Support-Postes"); }, "domain.localAdministrators[0]"),
        ["DOM-120 administrateur vide"] = new("NTL-DOM-120", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.LocalAdministrators.Add(""); }, "domain.localAdministrators[0]"),
        ["DOM-121 paramètres ignorés"] = new("NTL-DOM-121", Info, p => p.Domain.Domain = "corp.contoso.local", "domain.mode"),
        ["DOM-122 mot de passe dans l'image"] = new("NTL-DOM-122", Warning, p => Join(p, DomainJoinMode.PostSetup), "domain.password"),
        ["DOM-123 blob et WDS"] = new("NTL-DOM-123", Warning, p => { OfflineBlob(p); Wds(p); }, "domain.mode"),
        ["DOM-123 blob et kit réseau"] = new("NTL-DOM-123", Warning, p => { OfflineBlob(p); Kit(p); }, "domain.mode"),
        ["DOM-123 blob et FOG"] = new("NTL-DOM-123", Warning, p => { OfflineBlob(p); Fog(p); }, "domain.mode"),
        ["DOM-124 nom différent du blob"] = new("NTL-DOM-124", Info, p => { Unattended(p); OfflineBlob(p); }, "unattend.computerNameMode"),
        ["DOM-125 domaine du compte"] = new("NTL-DOM-125", Error, p => { Join(p, DomainJoinMode.PostSetup); p.Domain.CredentialDomain = @"CORP\svc"; }, "domain.credentialDomain"),

        // Post-installation.
        ["POST-101 sans nom"] = new("NTL-POST-101", Warning, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "", Kind = SoftwareKind.Msi, Source = @"C:\Logiciels\a.msi" }), "postSetup.software[0].name"),
        ["POST-102 doublon"] = new("NTL-POST-102", Warning, p => p.PostSetup.Software.AddRange([Msi("7-Zip"), Msi("7-zip")]), "postSetup.software[1].name"),
        ["POST-103 source manquante"] = new("NTL-POST-103", Error, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Lecteur", Kind = SoftwareKind.Msi }), "postSetup.software[0].source"),
        ["POST-103 commande manquante"] = new("NTL-POST-103", Error, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command }), "postSetup.software[0].arguments"),
        ["POST-104 identifiant manquant"] = new("NTL-POST-104", Error, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Firefox", Kind = SoftwareKind.Winget }), "postSetup.software[0].packageId"),
        ["POST-105 http"] = new("NTL-POST-105", Warning, p => p.PostSetup.Software.Add(Msi("Lecteur", "http://exemple.invalid/lecteur.msi")), "postSetup.software[0].source"),
        ["POST-106 schéma d'URL"] = new("NTL-POST-106", Error, p => p.PostSetup.Software.Add(Msi("Lecteur", "ftp://exemple.invalid/lecteur.msi")), "postSetup.software[0].source"),
        ["POST-107 extension"] = new("NTL-POST-107", Warning, p => p.PostSetup.Software.Add(Msi("Lecteur", @"C:\Logiciels\lecteur.exe")), "postSetup.software[0].source"),
        ["POST-108 réseau"] = new("NTL-POST-108", Warning, p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Firefox", Kind = SoftwareKind.Winget, PackageId = "Mozilla.Firefox" });
        }, "postSetup.software[0]"),
        ["POST-109 firstLogon sans fichier de réponses"] = new("NTL-POST-109", Warning, p => p.PostSetup.Software.Add(Msi("Lecteur", phase: PostSetupPhase.FirstLogon)), "postSetup"),
        ["POST-109 script firstLogon"] = new("NTL-POST-109", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Bureau", Content = "Write-Output 1", Phase = PostSetupPhase.FirstLogon }), "postSetup"),
        ["POST-110 firstLogon et fichier personnalisé"] = new("NTL-POST-110", Warning, p =>
        {
            Unattended(p);
            p.Unattend.CustomAnswerFile = @"C:\Reponses\autounattend.xml";
            p.PostSetup.Software.Add(Msi("Lecteur", phase: PostSetupPhase.FirstLogon));
        }, "postSetup"),
        ["POST-137 paquet par utilisateur avant toute session"] = new("NTL-POST-137", Warning, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Notes", Kind = SoftwareKind.Msi, Source = @"D:\notes.msi", Arguments = "MSIINSTALLPERUSER=1" }), "postSetup.software[0].phase"),
        ["POST-111 installateur par utilisateur"] = new("NTL-POST-111", Warning, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Lecteur", Kind = SoftwareKind.Exe, Source = @"C:\Logiciels\lecteur.exe", Arguments = "/S", Phase = PostSetupPhase.EveryUserFirstLogon }), "postSetup.software[0].phase"),
        ["POST-112 délai illimité"] = new("NTL-POST-112", Warning, p => { var s = Msi("Lecteur"); s.TimeoutMinutes = 0; p.PostSetup.Software.Add(s); }, "postSetup.software[0].timeoutMinutes"),
        ["POST-112 délai illimité d'un script"] = new("NTL-POST-112", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Long", Content = "Write-Output 1", TimeoutMinutes = 0 }), "postSetup.scripts[0].timeoutMinutes"),
        ["POST-113 codes de sortie"] = new("NTL-POST-113", Warning, p => { var s = Msi("Lecteur"); s.SuccessExitCodes.Clear(); p.PostSetup.Software.Add(s); }, "postSetup.software[0].successExitCodes"),
        ["POST-114 script sans nom"] = new("NTL-POST-114", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = " ", Content = "Write-Output 1" }), "postSetup.scripts[0].name"),
        ["POST-115 script vide"] = new("NTL-POST-115", Error, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Vide" }), "postSetup.scripts[0]"),
        ["POST-116 fichier et contenu"] = new("NTL-POST-116", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Double", Path = @"C:\Scripts\a.ps1", Content = "Write-Output 1" }), "postSetup.scripts[0].path"),
        ["POST-117 extension de script"] = new("NTL-POST-117", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Path = @"C:\Scripts\a.cmd" }), "postSetup.scripts[0].path"),
        ["POST-118 délai réseau"] = new("NTL-POST-118", Error, p => p.PostSetup.NetworkTimeoutSeconds = 0, "postSetup.networkTimeoutSeconds"),
        ["POST-119 journaux"] = new("NTL-POST-119", Warning, p => p.PostSetup.LogDirectory = "Journaux", "postSetup.logDirectory"),
        ["POST-119 journaux avec accent"] = new("NTL-POST-119", Warning, p => p.PostSetup.LogDirectory = @"D:\Déploiement", "postSetup.logDirectory"),
        ["POST-120 dossier et URL"] = new("NTL-POST-120", Warning, p => { var s = Msi("Lecteur", "https://exemple.invalid/lecteur.msi"); s.CopyWholeFolder = true; p.PostSetup.Software.Add(s); }, "postSetup.software[0].copyWholeFolder"),
        ["POST-121 identifiants dans l'URL"] = new("NTL-POST-121", Error, p => p.PostSetup.Software.Add(Msi("Lecteur", "https://compte:secret@exemple.invalid/lecteur.msi")), "postSetup.software[0].source"),
        ["POST-122 empreinte"] = new("NTL-POST-122", Error, p => { var s = Msi("Lecteur"); s.Sha256 = "abc123"; p.PostSetup.Software.Add(s); }, "postSetup.software[0].sha256"),
        ["POST-123 identifiant de paquet"] = new("NTL-POST-123", Error, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Firefox", Kind = SoftwareKind.Winget, PackageId = "Mozilla Firefox" }), "postSetup.software[0].packageId"),
        ["POST-123 version de paquet"] = new("NTL-POST-123", Error, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Chocolatey, PackageId = "7zip", Version = "24.9 & calc" }), "postSetup.software[0].version"),
        ["POST-124 racine du lecteur"] = new("NTL-POST-124", Error, p => { var s = Msi("Lecteur", @"D:\lecteur.msi"); s.CopyWholeFolder = true; p.PostSetup.Software.Add(s); }, "postSetup.software[0].copyWholeFolder"),
        ["POST-125 script de Chocolatey inutilisable"] = new("NTL-POST-125", Error, p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Chocolatey, PackageId = "7zip" });
            p.PostSetup.ChocolateyBootstrapUrl = "install.ps1";
        }, "postSetup.chocolateyBootstrapUrl"),
        ["POST-126 détection incomplète"] = new("NTL-POST-126", Error, p => { var s = Msi("Lecteur"); s.Detection = new SoftwareDetection { Kind = DetectionKind.File }; p.PostSetup.Software.Add(s); }, "postSetup.software[0].detection.path"),
        ["POST-127 {secret} sans secret"] = new("NTL-POST-127", Warning, p => { var s = Msi("Lecteur"); s.Arguments = "CLE={secret}"; p.PostSetup.Software.Add(s); }, "postSetup.software[0].arguments"),
        ["POST-127 secret d'un .reg"] = new("NTL-POST-127", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Clés", Kind = ScriptKind.Registry, Content = "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]", SecretArguments = SecretValue.FromPlain("x") }), "postSetup.scripts[0].secretArguments"),
        ["POST-128 fichier local déjà copié"] = new("NTL-POST-128", Warning, p => { var s = Msi("Lecteur"); s.Embed = true; p.PostSetup.Software.Add(s); }, "postSetup.software[0].embed"),
        ["POST-128 Chocolatey à la construction"] = new("NTL-POST-128", Warning, p => p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Chocolatey, PackageId = "7zip", Embed = true }), "postSetup.software[0].embed"),
        ["POST-129 builds inversées"] = new("NTL-POST-129", Warning, p => { var s = Msi("Lecteur"); s.Conditions = new DeploymentConditions { MinimumBuild = 26100, MaximumBuild = 19045 }; p.PostSetup.Software.Add(s); }, "postSetup.software[0].conditions.minimumBuild"),
        ["POST-130 redémarrage par utilisateur"] = new("NTL-POST-130", Warning, p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Profil", Content = "Write-Output 1", Phase = PostSetupPhase.EveryUserFirstLogon, RestartAfter = RestartBehavior.Always }), "postSetup.scripts[0].restartAfter"),
        ["POST-131 ouvertures automatiques"] = new("NTL-POST-131", Warning, p =>
        {
            AutoLogon(p, "Accueil");
            p.Unattend.LocalAccounts.Add(Account("Accueil", admin: false));
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 1", Phase = PostSetupPhase.FirstLogon, RestartAfter = RestartBehavior.Always });
        }, "unattend.autoLogon.logonCount"),
        ["POST-132 dossier de travail"] = new("NTL-POST-132", Error, p => { var s = Msi("Lecteur"); s.WorkingDirectory = "C:\\Outils?"; p.PostSetup.Software.Add(s); }, "postSetup.software[0].workingDirectory"),
        ["POST-133 aucun redémarrage"] = new("NTL-POST-133", Warning, p => { var s = Msi("Lecteur"); s.RestartAfter = RestartBehavior.Always; p.PostSetup.Software.Add(s); p.PostSetup.MaximumRestarts = 0; }, "postSetup.maximumRestarts"),
        ["POST-135 snapin seulement, sans FOG"] = new("NTL-POST-135", Warning, p => { var s = Msi("Lecteur"); s.Snapin = SoftwareSnapin.Only; p.PostSetup.Software.Add(s); }, "postSetup.software[0].snapin"),
        ["POST-136 redémarrage avant l'OOBE"] = new("NTL-POST-136", Warning, p => { var s = Msi("Lecteur"); s.RestartAfter = RestartBehavior.Always; p.PostSetup.Software.Add(s); p.PostSetup.Launch = PostSetupLaunch.BeforeOobe; }, "postSetup.launch"),
        ["HOST-101 rien à refaire"] = new("NTL-HOST-101", Info, p => p.Components.RemoveAgain = true, "components.removeAgain"),
        ["SB-101 ISO de 2011"] = new("NTL-SB-101", Warning, p => { p.SecureBoot.Deploy2023 = p.SecureBoot.Revoke2011 = p.Output.CreateIso = true; p.Output.IsoBootCertificate = IsoBootCertificate.Pca2011; }, "output.isoBootCertificate"),
        ["SB-102 PC du kit"] = new("NTL-SB-102", Warning, p => { p.SecureBoot.Deploy2023 = p.SecureBoot.Revoke2011 = p.Deployment.Network.Enabled = true; }, "deployment.network.useBootEx"),
        ["SB-102 support du kit"] = new("NTL-SB-102", Warning, p => { p.SecureBoot.Deploy2023 = p.SecureBoot.Revoke2011 = p.Deployment.Network.Enabled = p.Deployment.Network.UseBootEx = true; p.Deployment.Network.BootCertificate = IsoBootCertificate.Pca2011; }, "deployment.network.bootCertificate"),
        ["SB-102 chargeur d'origine du kit"] = new("NTL-SB-102", Warning, p => p.SecureBoot.Deploy2023 = p.SecureBoot.Revoke2011 = p.Deployment.Network.Enabled = p.Deployment.Network.UseBootEx = true, "deployment.network.bootCertificate"),
        ["SB-103 PXE non signé"] = new("NTL-SB-103", Warning, p => { p.Deployment.Pxe.Enabled = true; p.Deployment.Pxe.UefiX64BootFile = "ipxe.efi"; }, "deployment.pxe.uefiX64BootFile"),
        ["SB-104 révocation seule"] = new("NTL-SB-104", Warning, p => p.SecureBoot.Revoke2011 = true, "secureBoot.revoke2011"),
        ["SB-104 SVN seul"] = new("NTL-SB-104", Warning, p => p.SecureBoot.ApplySvn = true, "secureBoot.applySvn"),
        ["HOST-102 mise à niveau sans support"] = new("NTL-HOST-102", Warning, p => p.Deployment.Upgrade.Enabled = true, "deployment.upgrade.media"),
        ["HOST-103 support sur un lecteur local"] = new("NTL-HOST-103", Warning, p => { p.Deployment.Upgrade.Enabled = true; p.Deployment.Upgrade.Media = @"D:\Win11.iso"; }, "deployment.upgrade.media"),
        ["HOST-104 argument réservé"] = new("NTL-HOST-104", Error, p => { p.Deployment.Upgrade.Enabled = true; p.Deployment.Upgrade.Media = @"\\nas\win11"; p.Deployment.Upgrade.Arguments = "/auto clean"; }, "deployment.upgrade.arguments"),
        ["HOST-105 mise à niveau sans FOG"] = new("NTL-HOST-105", Info, p => { p.Deployment.Upgrade.Enabled = true; p.Deployment.Upgrade.Media = @"\\nas\win11"; }, "deployment.upgrade.enabled"),
        ["RAP-101 dossier des rapports local"] = new("NTL-RAP-101", Warning, p => { p.PostSetup.Report.Enabled = true; p.PostSetup.Report.Folder = @"C:\Rapports"; }, "postSetup.report.folder"),
        ["RAP-102 dossier des rapports sans domaine"] = new("NTL-RAP-102", Warning, p => { p.PostSetup.Report.Enabled = true; p.PostSetup.Report.Folder = @"\\serveur\rapports"; }, "postSetup.report.folder"),
        ["RAP-103 snapin du rapport absent"] = new("NTL-RAP-103", Warning, p => { p.PostSetup.Report.Enabled = true; p.Deployment.Fog.Enabled = true; }, "postSetup.report.sendToFog"),
        ["RAP-105 dossier sous Linux"] = new("NTL-RAP-105", Info, p => { p.System = PresetSystem.Linux; p.PostSetup.Report.Enabled = true; p.PostSetup.Report.Folder = @"\\serveur\rapports"; }, "postSetup.report.folder"),
        ["RAP-104 client FOG absent"] = new("NTL-RAP-104", Info, p => { p.PostSetup.Report.Enabled = true; p.Deployment.Fog.Enabled = true; p.Deployment.Fog.InstallClient = false; }, "postSetup.report.sendToFog"),
        ["POST-134 script de Chocolatey en http"] = new("NTL-POST-134", Warning, p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Chocolatey, PackageId = "7zip" });
            p.PostSetup.ChocolateyBootstrapUrl = "http://exemple.invalid/install.ps1";
        }, "postSetup.chocolateyBootstrapUrl"),

        // Sortie, images de démarrage, ISO.
        ["MEDIA-101 découpage ESD"] = new("NTL-MEDIA-101", Error, p => { p.Output.SplitImage = true; p.Output.Compression = CompressionKind.Recovery; }, "output.splitImage"),
        ["MEDIA-102 taille de découpage"] = new("NTL-MEDIA-102", Error, p => { p.Output.SplitImage = true; p.Output.SplitSizeMb = 0; }, "output.splitSizeMb"),
        ["MEDIA-103 renommage en double"] = new("NTL-MEDIA-103", Error, p => p.Output.Renames.AddRange([new EditionRename { Index = 6, Name = "A" }, new EditionRename { Index = 6, Name = "B" }]), "output.renames[1].index"),
        ["MEDIA-104 index de renommage"] = new("NTL-MEDIA-104", Error, p => p.Output.Renames.Add(new EditionRename { Index = 0, Name = "A" }), "output.renames[0].index"),
        ["MEDIA-105 renommage vide"] = new("NTL-MEDIA-105", Warning, p => p.Output.Renames.Add(new EditionRename { Index = 1 }), "output.renames[0]"),
        ["MEDIA-107 rien à traiter"] = new("NTL-MEDIA-107", Warning, p => { p.BootImage.Enabled = true; p.BootImage.ProcessWinPE = false; p.BootImage.ProcessSetup = false; }, "bootImage"),
        ["MEDIA-107 WinRE seul"] = new("NTL-MEDIA-107", Warning, p => p.BootImage = new BootImageOptions { Enabled = true, ProcessWinPE = false, ProcessSetup = false, ServiceWinRE = true }, "bootImage"),
        ["MEDIA-108 contournement ignoré"] = new("NTL-MEDIA-108", Warning, p => p.BootImage.BypassHardwareRequirements = true, "bootImage.bypassHardwareRequirements"),
        ["MEDIA-109 fichiers trop grands pour FAT32"] = new("NTL-MEDIA-109", Warning, p => { p.Output.SplitImage = true; p.Output.SplitSizeMb = 4096; }, "output.splitSizeMb"),
        ["ISO-101 étiquette vide"] = new("NTL-ISO-101", Error, p => { p.Output.CreateIso = true; p.Output.IsoLabel = " "; }, "output.isoLabel"),
        ["ISO-102 étiquette trop longue"] = new("NTL-ISO-102", Error, p => { p.Output.CreateIso = true; p.Output.IsoLabel = new string('A', 33); }, "output.isoLabel"),
        ["ISO-103 caractères interdits"] = new("NTL-ISO-103", Error, p => { p.Output.CreateIso = true; p.Output.IsoLabel = "W11:PRO"; }, "output.isoLabel"),
        ["ISO-104 caractères non portables"] = new("NTL-ISO-104", Warning, p => { p.Output.CreateIso = true; p.Output.IsoLabel = "w11 pro"; }, "output.isoLabel"),
        ["ISO-105 extension"] = new("NTL-ISO-105", Warning, p => { p.Output.CreateIso = true; p.Output.IsoPath = @"C:\Sortie\w11.img"; }, "output.isoPath"),
        ["ISO-106 jeton mount"] = new("NTL-ISO-106", Error, p => { p.Output.CreateIso = true; p.Output.IsoPath = @"{mount}\w11.iso"; }, "output.isoPath"),
        ["ISO-107 chemin ignoré"] = new("NTL-ISO-107", Info, p => p.Output.IsoPath = @"{output}\w11.iso", "output.isoPath"),

        // FOG.
        ["FOG-101 URL invalide"] = new("NTL-FOG-101", Error, p => { Fog(p); p.Deployment.Fog.ServerUrl = "ftp://fog.contoso.local/fog"; }, "deployment.fog.serverUrl"),
        ["FOG-102 jetons en http"] = new("NTL-FOG-102", Warning, p => { Fog(p); p.Deployment.Fog.ServerUrl = "http://fog.contoso.local/fog"; p.Deployment.Fog.ApiToken = SecretValue.FromEnvironment("FOG_API"); }, "deployment.fog.serverUrl"),
        ["FOG-102 secret OAuth en http"] = new("NTL-FOG-102", Warning, p =>
        {
            Fog(p);
            p.Deployment.Fog.ServerUrl = "http://fog.contoso.local/fog";
            p.Deployment.Fog.OAuthClientId = "ntlike";
            p.Deployment.Fog.OAuthClientSecret = SecretValue.FromEnvironment("FOG_OAUTH");
        }, "deployment.fog.serverUrl"),
        ["FOG-103 serveur par défaut"] = new("NTL-FOG-103", Warning, p => { Fog(p); p.Deployment.Fog.ServerUrl = "http://fog-server/fog"; }, "deployment.fog.serverUrl"),
        ["FOG-104 certificats ignorés"] = new("NTL-FOG-104", Warning, p => { Fog(p); p.Deployment.Fog.IgnoreCertificateErrors = true; }, "deployment.fog.ignoreCertificateErrors"),
        ["FOG-105 format de jeton"] = new("NTL-FOG-105", Warning, p => { Fog(p); p.Deployment.Fog.ApiToken = SecretValue.FromPlain("pas un jeton !"); }, "deployment.fog.apiToken"),
        ["FOG-106 jeton historique seul"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.ApiToken = SecretValue.FromPlain("ZmFrZS1sZWdhY3ktYXBpLXRva2Vu"); }, "deployment.fog.userToken"),
        ["FOG-106 jeton utilisateur seul"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.UserToken = SecretValue.FromEnvironment("FOG_USER_TOKEN"); }, "deployment.fog.apiToken"),
        ["FOG-106 porteur sans jeton"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.AuthMode = FogAuthMode.BearerToken; }, "deployment.fog.apiToken"),
        ["FOG-106 OAuth sans secret"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.AuthMode = FogAuthMode.OAuthClientCredentials; p.Deployment.Fog.OAuthClientId = "ntlike"; }, "deployment.fog.oAuthClientSecret"),
        ["FOG-106 client OAuth incomplet"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.OAuthClientSecret = SecretValue.FromEnvironment("FOG_OAUTH"); }, "deployment.fog.oAuthClientId"),
        ["FOG-106 paire historique incomplète"] = new("NTL-FOG-106", Warning, p => { Fog(p); p.Deployment.Fog.AuthMode = FogAuthMode.LegacyTokens; p.Deployment.Fog.ApiToken = SecretValue.FromEnvironment("FOG_API"); }, "deployment.fog.userToken"),
        ["FOG-107 adresse du client"] = new("NTL-FOG-107", Error, p => { Fog(p); p.Deployment.Fog.ClientServerAddress = "https://fog.contoso.local"; }, "deployment.fog.clientServerAddress"),
        ["FOG-108 MSI du client"] = new("NTL-FOG-108", Error, p => { Fog(p); p.Deployment.Fog.ClientMsiPath = @"C:\FOG\client.exe"; }, "deployment.fog.clientMsiPath"),
        ["FOG-110 nom d'image"] = new("NTL-FOG-110", Error, p => { Fog(p); p.Deployment.Fog.ImageName = new string('W', 41); }, "deployment.fog.imageName"),
        ["FOG-111 dossier réservé"] = new("NTL-FOG-111", Error, p => { Fog(p); p.Deployment.Fog.ImagePath = "dev"; }, "deployment.fog.imagePath"),
        ["FOG-111 dossier imbriqué"] = new("NTL-FOG-111", Error, p => { Fog(p); p.Deployment.Fog.ImagePath = "images/w11"; }, "deployment.fog.imagePath"),
        ["FOG-112 dossier non portable"] = new("NTL-FOG-112", Warning, p => { Fog(p); p.Deployment.Fog.ImagePath = "Image Windows"; }, "deployment.fog.imagePath"),
        ["FOG-113 système inconnu"] = new("NTL-FOG-113", Error, p => { Fog(p); p.Deployment.Fog.OsId = 12; }, "deployment.fog.osId"),
        ["FOG-114 type d'image"] = new("NTL-FOG-114", Error, p => { Fog(p); p.Deployment.Fog.ImageTypeId = 5; }, "deployment.fog.imageTypeId"),
        ["FOG-114 type de partition"] = new("NTL-FOG-114", Error, p => { Fog(p); p.Deployment.Fog.PartitionTypeId = 13; }, "deployment.fog.partitionTypeId"),
        ["FOG-115 groupe de stockage"] = new("NTL-FOG-115", Error, p => { Fog(p); p.Deployment.Fog.StorageGroupId = 0; }, "deployment.fog.storageGroupId"),
        ["FOG-116 iPXE sans kit"] = new("NTL-FOG-116", Warning, p => { Fog(p); p.Deployment.Fog.GenerateIpxeMenu = true; }, "deployment.fog.generateIpxeMenu"),
        ["FOG-117 snapins sans logiciel"] = new("NTL-FOG-117", Warning, p => { Fog(p); p.Deployment.Fog.GenerateSnapins = true; }, "deployment.fog.generateSnapins"),
        ["FOG-118 rien à produire"] = new("NTL-FOG-118", Warning, p => { Fog(p); p.Deployment.Fog.InstallClient = false; p.Deployment.Fog.GenerateCaptureKit = false; }, "deployment.fog"),
        ["FOG-120 chiffrement automatique"] = new("NTL-FOG-120", Info, p => Fog(p), "registry.tweaks"),
        ["FOG-121 système non Windows"] = new("NTL-FOG-121", Warning, p => { Fog(p); p.Deployment.Fog.OsId = 50; }, "deployment.fog.osId"),
        ["FOG-122 système Other"] = new("NTL-FOG-122", Warning, p => { Fog(p); p.Deployment.Fog.OsId = 99; }, "deployment.fog.osId"),
        ["FOG-123 jonction de la seule machine de référence"] = new("NTL-FOG-123", Warning, p => { Fog(p); Join(p, DomainJoinMode.PostSetup); }, "domain.mode"),
        ["FOG-124 modèle de nom de la seule machine de référence"] = new("NTL-FOG-124", Warning, p => { Fog(p); Named(p, ComputerNameMode.Pattern, "PC-{SERIAL:8}"); }, "unattend.computerNameMode"),
        ["FOG-125 client sans paquet"] = new("NTL-FOG-125", Error, p => { Fog(p); p.Deployment.Fog.ClientMsiPath = null; }, "deployment.fog.clientMsiPath"),
        ["FOG-126 adresse du paquet"] = new("NTL-FOG-126", Error, p => Download(p, @"\\srv01\fog\fog-agent.msi"), "deployment.fog.clientDownloadUrl"),
        ["FOG-126 http sans empreinte"] = new("NTL-FOG-126", Error, p => Download(p, "http://fog.contoso.local/fog-agent.msi"), "deployment.fog.clientDownloadUrl"),
        ["FOG-127 empreinte du paquet"] = new("NTL-FOG-127", Error, p => { Fog(p); p.Deployment.Fog.ClientMsiSha256 = "1234"; }, "deployment.fog.clientMsiSha256"),
        ["FOG-127 empreinte de l'autorité"] = new("NTL-FOG-127", Error, p => { Fog(p); p.Deployment.Fog.CaFingerprint = "AB:CD"; }, "deployment.fog.caFingerprint"),
        ["FOG-128 adresse du kit iPXE"] = new("NTL-FOG-128", Error, p => { Fog(p); p.Deployment.Fog.GenerateIpxeMenu = true; p.Deployment.Fog.IpxeFilesBaseUrl = @"\\srv01\kit"; }, "deployment.fog.ipxeFilesBaseUrl"),
        ["FOG-128 entrée du menu iPXE"] = new("NTL-FOG-128", Error, p => { Fog(p); p.Deployment.Fog.GenerateIpxeMenu = true; p.Deployment.Fog.IpxeMenuEntryName = "Kit NTLike"; }, "deployment.fog.ipxeMenuEntryName"),

        // WDS.
        ["WDS-101 groupe vide"] = new("NTL-WDS-101", Error, p => { Wds(p); p.Deployment.Wds.ImageGroup = ""; }, "deployment.wds.imageGroup"),
        ["WDS-101 groupe invalide"] = new("NTL-WDS-101", Error, p => { Wds(p); p.Deployment.Wds.ImageGroup = "Postes/Paris"; }, "deployment.wds.imageGroup"),
        ["WDS-102 mains libres"] = new("NTL-WDS-102", Warning, p => { Wds(p); p.Deployment.Wds.ConfigureClientUnattend = true; }, "deployment.wds.configureClientUnattend"),
        ["WDS-103 réactivation"] = new("NTL-WDS-103", Warning, p => { Wds(p); p.Deployment.Wds.ConfigureClientUnattend = true; p.Deployment.Wds.AllowHandsFreeOverride = true; }, "deployment.wds.allowHandsFreeOverride"),
        ["WDS-104 réactivation inutile"] = new("NTL-WDS-104", Warning, p => { Wds(p); p.Deployment.Wds.AllowHandsFreeOverride = true; }, "deployment.wds.allowHandsFreeOverride"),
        ["WDS-105 identifiants ignorés"] = new("NTL-WDS-105", Warning, p =>
        {
            Wds(p);
            p.Deployment.Wds.ConfigureClientUnattend = true;
            p.Deployment.Wds.ClientUsername = "svc-wds";
            p.Deployment.Wds.ClientPassword = SecretValue.PromptAtBuild();
        }, "deployment.wds.clientPassword"),
        ["WDS-107 pas de fichier de réponses"] = new("NTL-WDS-107", Warning, p => Wds(p), "deployment.wds.attachUnattend"),
        ["WDS-108 jonction dans ImageUnattend"] = new("NTL-WDS-108", Warning, p => { Wds(p); Unattended(p); Join(p, DomainJoinMode.Unattend); }, "domain.mode"),
        ["WDS-109 mots de passe non associés"] = new("NTL-WDS-109", Warning, p => { Wds(p); Unattended(p); p.Unattend.LocalAccounts.Add(Account("Support")); }, "deployment.wds.attachUnattendSecrets"),
        ["WDS-108 jonction sur REMINST"] = new("NTL-WDS-108", Warning, p => { Wds(p); p.Deployment.Wds.AttachUnattendSecrets = true; Unattended(p); Join(p, DomainJoinMode.Unattend); }, "domain.mode"),
        ["WDS-109 mots de passe sur REMINST"] = new("NTL-WDS-109", Warning, p => { Wds(p); p.Deployment.Wds.AttachUnattendSecrets = true; Unattended(p); p.Unattend.LocalAccounts.Add(Account("Support")); }, "deployment.wds.attachUnattendSecrets"),
        ["WDS-110 secrets dans l'image"] = new("NTL-WDS-110", Warning, p => { Wds(p); Join(p, DomainJoinMode.PostSetup); }, "deployment.wds"),
        ["WDS-111 boot.wim de Windows 11"] = new("NTL-WDS-111", Warning, p => { Wds(p); p.Deployment.Wds.ImportBootImage = true; }, "deployment.wds.importBootImage"),
        ["WDS-112 ESD"] = new("NTL-WDS-112", Info, p => { Wds(p); p.Output.Compression = CompressionKind.Recovery; }, "output.compression"),
        ["WDS-112 images découpées"] = new("NTL-WDS-112", Info, p => { Wds(p); p.Output.SplitImage = true; }, "output.splitImage"),
        ["WDS-113 distant sans serveur"] = new("NTL-WDS-113", Warning, p => { Wds(p); p.Deployment.Wds.Server = null; p.Deployment.Wds.UseRemoting = true; }, "deployment.wds.server"),
        ["WDS-114 import distant"] = new("NTL-WDS-114", Warning, p => { Wds(p); p.Deployment.Wds.RunImport = true; }, "deployment.wds.useRemoting"),
        ["WDS-115 serveur"] = new("NTL-WDS-115", Error, p => { Wds(p); p.Deployment.Wds.Server = @"\\wds01"; }, "deployment.wds.server"),
        ["WDS-115 dossier de transit"] = new("NTL-WDS-115", Error, p => { Wds(p); p.Deployment.Wds.StagingPath = @"\\wds01\transit"; }, "deployment.wds.stagingPath"),
        ["WDS-115 index"] = new("NTL-WDS-115", Error, p => { Wds(p); p.Deployment.Wds.InstallImageIndex = 0; }, "deployment.wds.installImageIndex"),
        ["WDS-115 nom d'image"] = new("NTL-WDS-115", Error, p => { Wds(p); p.Deployment.Wds.InstallImageName = new string('W', 129); }, "deployment.wds.installImageName"),
        ["WDS-115 image de démarrage"] = new("NTL-WDS-115", Error, p => { Wds(p); p.Deployment.Wds.ImportBootImage = true; p.Deployment.Wds.BootImagePath = @"C:\Kit\boot.iso"; }, "deployment.wds.bootImagePath"),

        // Kit de déploiement réseau.
        ["NET-101 chemin non UNC"] = new("NTL-NET-101", Error, p => { Kit(p); p.Deployment.Network.SharePath = @"D:\Deploiement"; }, "deployment.network.sharePath"),
        ["NET-102 partage par défaut"] = new("NTL-NET-102", Warning, p => { Kit(p); p.Deployment.Network.SharePath = @"\\serveur\NTLikeDeploy$"; }, "deployment.network.sharePath"),
        ["NET-103 sans compte"] = new("NTL-NET-103", Warning, p => { Kit(p); p.Deployment.Network.ShareUser = null; }, "deployment.network.shareUser"),
        ["NET-104 mot de passe absent"] = new("NTL-NET-104", Warning, p => { Kit(p); p.Deployment.Network.EmbedSharePassword = true; p.Deployment.Network.SharePassword = null; }, "deployment.network.sharePassword"),
        ["NET-104 compte absent"] = new("NTL-NET-104", Warning, p => { Kit(p); p.Deployment.Network.EmbedSharePassword = true; p.Deployment.Network.ShareUser = null; }, "deployment.network.shareUser"),
        ["NET-105 mot de passe dans le kit"] = new("NTL-NET-105", Warning, p => { Kit(p); p.Deployment.Network.EmbedSharePassword = true; }, "deployment.network.sharePassword"),
        ["NET-106 format du compte"] = new("NTL-NET-106", Warning, p => { Kit(p); p.Deployment.Network.ShareUser = "svc-deploy"; }, "deployment.network.shareUser"),
        ["NET-107 sans disposition"] = new("NTL-NET-107", Error, p => { Kit(p); p.Deployment.Network.DiskLayout = DiskLayoutKind.None; }, "deployment.network.diskLayout"),
        ["NET-108 index d'image"] = new("NTL-NET-108", Error, p => { Kit(p); p.Deployment.Network.ImageIndex = 0; }, "deployment.network.imageIndex"),
        ["NET-109 fichier image absolu"] = new("NTL-NET-109", Error, p => { Kit(p); p.Deployment.Network.ImageFileName = @"C:\Images\install.wim"; }, "deployment.network.imageFileName"),
        ["NET-110 extension"] = new("NTL-NET-110", Error, p => { Kit(p); p.Deployment.Network.ImageFileName = @"Images\install.vhdx"; }, "deployment.network.imageFileName"),
        ["NET-111 sans fichier de réponses"] = new("NTL-NET-111", Info, p => Kit(p), "unattend.enabled"),
        ["NET-112 disque effacé"] = new("NTL-NET-112", Info, p => Kit(p), "deployment.network.diskLayout"),
        ["NET-113 compte"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.ShareUser = @"CONTOSO\déploiement"; }, "deployment.network.shareUser"),
        ["NET-113 clavier"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.KeyboardLayout = "fr-FR"; }, "deployment.network.keyboardLayout"),
        ["NET-113 composant WinPE"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.WinPEOptionalComponents.Add("PowerShell"); }, "deployment.network.winPEOptionalComponents[0]"),
        ["NET-113 partition EFI"] = new("NTL-NET-113", Error, p => { Kit(p); p.Unattend.EfiPartitionSizeMb = 50; }, "unattend.efiPartitionSizeMb"),
        ["NET-113 partition système"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.DiskLayout = DiskLayoutKind.BiosMbr; p.Unattend.SystemPartitionSizeMb = 50; }, "unattend.systemPartitionSizeMb"),
        ["NET-113 partition de récupération BIOS"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.DiskLayout = DiskLayoutKind.BiosMbrWithRecovery; p.Unattend.RecoveryPartitionSizeMb = 4; }, "unattend.recoveryPartitionSizeMb"),
        ["NET-113 partition de récupération"] = new("NTL-NET-113", Error, p => { Kit(p); p.Deployment.Network.DiskLayout = DiskLayoutKind.UefiGptWithRecovery; p.Unattend.RecoveryPartitionSizeMb = 4; }, "unattend.recoveryPartitionSizeMb"),
    });

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    /// <summary>Cas de règles, par nom (utilisés aussi par les tests de la documentation).</summary>
    internal static IReadOnlyDictionary<string, RuleCase> RuleCases => Cases;

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Rule_IsReportedOnlyWhenTriggered(string name)
    {
        var rule = Cases[name];
        var baseline = PresetValidator.Validate(new Preset(), rule.Context);
        Assert.DoesNotContain(baseline, i => i.Code == rule.Code);

        var preset = new Preset();
        rule.Arrange(preset);
        var issues = PresetValidator.Validate(preset, rule.Context);

        var matching = issues.Where(i => i.Code == rule.Code && i.Path == rule.Path).ToList();
        Assert.True(
            matching.Count > 0,
            $"{rule.Code} attendu sur « {rule.Path} ». Problèmes obtenus :\n" + string.Join("\n", issues));
        Assert.All(matching, issue =>
        {
            Assert.Equal(rule.Severity, issue.Severity);
            Assert.False(string.IsNullOrWhiteSpace(issue.Message));
        });
        PlanAssert.ShortMessages(issues);
    }

    /// <summary>Le programme de l'application Sécurité Windows est une mise à jour comme une autre ; un autre programme, non.</summary>
    [Theory]
    [InlineData(@"D:\MAJ\SecurityHealthSetup_ee65.exe ", UpdateKind.Auto, false)]
    [InlineData(@"D:\MAJ\securite.exe", UpdateKind.WindowsSecurity, false)]
    [InlineData(@"D:\MAJ\securite.exe", UpdateKind.Auto, true)]
    [InlineData(@"D:\MAJ\kb5043080.MSU", UpdateKind.Auto, false)]
    public void TheWindowsSecurityInstaller_IsAnUpdateFile(string path, UpdateKind kind, bool isReported)
    {
        var preset = new Preset { Updates = { Packages = [new UpdatePackage { Path = path, Kind = kind }] } };

        Assert.Equal(isReported, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-UPD-104"));
    }

    [Fact]
    public void Cases_CoverEveryDocumentedValidatorCode()
    {
        var documented = PresetDocumentationTests.DocumentedCodes()
            .Where(code => !code.StartsWith("NTL-PRESET-0", StringComparison.Ordinal) || string.CompareOrdinal(code, "NTL-PRESET-020") >= 0)
            .Where(code => !code.StartsWith("NTL-IMP-", StringComparison.Ordinal) && !code.StartsWith("NTL-IMG-", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var tested = Cases.Values.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(documented.Except(tested).Order(StringComparer.Ordinal));
    }

    internal static void Unattended(Preset p) => p.Unattend.Enabled = true;

    private static void Named(Preset p, ComputerNameMode mode, string? name)
    {
        Unattended(p);
        p.Unattend.ComputerNameMode = mode;
        p.Unattend.ComputerName = name;
    }

    private static LocalAccount Account(string name, bool password = true, bool admin = true) =>
        new() { Name = name, IsAdministrator = admin, Password = password ? SecretValue.PromptAtBuild("Mot de passe") : null };

    private static void AutoLogon(Preset p, string user, bool password = true)
    {
        Unattended(p);
        p.Unattend.LocalAccounts.Add(Account("Support"));
        p.Unattend.AutoLogon.Enabled = true;
        p.Unattend.AutoLogon.Username = user;
        p.Unattend.AutoLogon.Password = password ? SecretValue.PromptAtBuild() : null;
    }

    private static void Join(Preset p, DomainJoinMode mode)
    {
        p.Domain.Mode = mode;
        p.Domain.Domain = "corp.contoso.local";
        p.Domain.Username = "svc-join";
        p.Domain.Password = SecretValue.FromEnvironment("NTLIKE_JOIN_PASSWORD");
    }

    private static void OfflineBlob(Preset p)
    {
        p.Domain.Mode = DomainJoinMode.OfflineBlob;
        p.Domain.OfflineBlobFile = @"{preset}\Domaine\PC-0042.txt";
    }

    private static void Fog(Preset p)
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.ServerUrl = "https://fog.contoso.local/fog";
        p.Deployment.Fog.ClientMsiPath = @"C:\FOG\fog-agent.msi";
    }

    private static void Download(Preset p, string url)
    {
        Fog(p);
        p.Deployment.Fog.ClientMsiPath = null;
        p.Deployment.Fog.ClientDownloadUrl = url;
    }

    private static void Wds(Preset p)
    {
        p.Deployment.Wds.Enabled = true;
        p.Deployment.Wds.Server = "wds01.contoso.local";
    }

    private static void Kit(Preset p)
    {
        var network = p.Deployment.Network;
        network.Enabled = true;
        network.SharePath = @"\\srv01.contoso.local\NTLikeDeploy$";
        network.ShareUser = @"CONTOSO\svc-deploy";
        network.SharePassword = SecretValue.PromptAtBuild();
    }

    private static SoftwareItem Msi(string name, string source = @"C:\Logiciels\logiciel.msi", PostSetupPhase phase = PostSetupPhase.SetupComplete) =>
        new() { Name = name, Kind = SoftwareKind.Msi, Source = source, Phase = phase };
}
