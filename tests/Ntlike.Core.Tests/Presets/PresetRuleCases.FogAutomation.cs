using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Publication, inscription des postes et menu PXE de FOG (<c>NTL-FOG-2xx</c>).</summary>
internal sealed class FogAutomationRuleCases : IRuleCaseSource
{
    private const string Publish = "deployment.fog.publish.";
    private const string Registration = "deployment.fog.registration.";
    private const string Menu = "deployment.fog.menu.";

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["FOG-201 compression"] = Error("NTL-FOG-201", "deployment.fog.imageCompression", p => Fog(p).ImageCompression = 23),
        ["FOG-202 inscription sans publication"] = Warning("NTL-FOG-202", Publish + "enabled", p => Fog(p, publish: false).Registration.Enabled = true),
        ["FOG-202 menu sans publication"] = Warning("NTL-FOG-202", Publish + "enabled", p => Fog(p, publish: false).Menu.Enabled = true),
        ["FOG-203 publication sans jeton"] = Warning("NTL-FOG-203", "deployment.fog.apiToken", p => Fog(p).ApiToken = null),
        ["FOG-204 snapins sans logiciel"] = Warning("NTL-FOG-204", Publish + "uploadSnapins", p => Fog(p).Publish.UploadSnapins = true),
        ["FOG-204 logiciels réservés à l'image"] = Warning("NTL-FOG-204", Publish + "uploadSnapins", p =>
        {
            Fog(p).Publish.UploadSnapins = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Source = @"D:\outil.msi", Kind = SoftwareKind.Msi, Snapin = SoftwareSnapin.Never });
        }),
        ["FOG-205 WinPE sans kit"] = Warning("NTL-FOG-205", Publish + "uploadWinPE", p => Fog(p).Publish.UploadWinPE = true),
        ["FOG-206 WinPE sans compte"] = Warning("NTL-FOG-206", Publish + "userName", p => Fog(p).Publish.UploadWinPE = true),
        ["FOG-207 compte sans mot de passe"] = Warning("NTL-FOG-207", Publish + "password", p => Fog(p).Publish.UserName = "fog"),
        ["FOG-207 mot de passe sans compte"] = Warning("NTL-FOG-207", Publish + "userName", p => Fog(p).Publish.Password = SecretValue.FromEnvironment("FOG_WEB")),
        ["FOG-208 groupe vide"] = Error("NTL-FOG-208", Publish + "groups[1]", p => Fog(p).Publish.Groups.AddRange(["Salle 1", " "])),
        ["FOG-208 groupe d'inscription trop long"] = Error("NTL-FOG-208", Registration + "groups[0]", p => Register(p).Groups.Add(new string('g', 51))),
        ["FOG-209 Active Directory sans domaine"] = Warning("NTL-FOG-209", "domain.domain", p => Fog(p).Publish.ActiveDirectoryDefaults = true),
        ["FOG-210 réglages sans groupe"] = Warning("NTL-FOG-210", Publish + "groups", p => Fog(p).Publish.GroupKernelArguments = "loglevel=7"),
        ["FOG-211 identifiant de profil"] = Error("NTL-FOG-211", Registration + "slug", p => Register(p).Slug = "Salle A"),
        ["FOG-212 premier numéro"] = Error("NTL-FOG-212", Registration + "nextNumber", p => Register(p).NextNumber = -1),
        ["FOG-213 modèle vide"] = Error("NTL-FOG-213", Registration + "nameMask", p => Register(p).NameMask = " "),
        ["FOG-223 blocs disjoints"] = Error("NTL-FOG-223", Registration + "nameMask", p => Register(p).NameMask = "PC-**-**"),
        ["FOG-223 jeton Windows"] = Error("NTL-FOG-223", Registration + "nameMask", p => Register(p).NameMask = "UC{MAC:12}"),
        ["FOG-040 extension sans SSH"] = Warning("NTL-FOG-040", "deployment.fog.ssh.enabled", p => Plugin(p)),
        ["FOG-041 jetons mélangés"] = Error("NTL-FOG-041", Registration + "nameMask", p => { Plugin(p); p.Deployment.Fog.Registration.NameMask = "PC-{MAC:6}-**"; }),
        ["FOG-041 nom trop long"] = Error("NTL-FOG-041", Registration + "nameMask", p => { Plugin(p); p.Deployment.Fog.Registration.NameMask = "SALLE{MAC:12}"; }),
        ["FOG-042 noms différents"] = Warning("NTL-FOG-042", Registration + "nameMask", p =>
        {
            Plugin(p);
            (p.Unattend.Enabled, p.Unattend.ComputerNameMode, p.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "PC-{SERIAL:8}");
        }),
        ["FOG-042 noms différents sans extension"] = Warning("NTL-FOG-042", Registration + "nameMask", p =>
        {
            Register(p);
            (p.Unattend.Enabled, p.Unattend.ComputerNameMode, p.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        }),
        ["FOG-042 nom demandé"] = Warning("NTL-FOG-042", Registration + "nameMask", p =>
        {
            Register(p);
            (p.Unattend.Enabled, p.Unattend.ComputerNameMode) = (true, ComputerNameMode.Prompt);
        }),
        ["FOG-043 compte de FOG"] = Info("NTL-FOG-043", Publish + "activeDirectoryDefaults", p => { Plugin(p); FogJoin(p); }),
        ["FOG-044 disque"] = Warning("NTL-FOG-044", Registration + "plugin.primaryDisk", p => Plugin(p).PrimaryDisk = "nvme0n1"),
        ["FOG-045 dock partagé"] = Info("NTL-FOG-045", Registration + "smbiosIdentity", p => { Register(p); p.Unattend.ComputerNameIgnoredAddresses.Add("00:50:B6"); }),
        ["FOG-073 disque sans extension"] = Warning("NTL-FOG-073", Registration + "plugin.enabled", p =>
        {
            Register(p);
            p.Deployment.Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Only };
        }),
        ["DOM-140 inscription sans domaine"] = Warning("NTL-DOM-140", Registration + "plugin.enabled", p => { Register(p); FogJoin(p); }),
        ["DOM-140 extension sans domaine"] = Warning("NTL-DOM-140", Registration + "plugin.enabled", p => { Plugin(p).JoinDomain = false; FogJoin(p); }),
        ["DOM-141 sans déploiement"] = Warning("NTL-DOM-141", Registration + "deployImmediately", p => { Plugin(p); FogJoin(p); p.Deployment.Fog.Registration.DeployImmediately = false; }),
        ["DOM-142 compte vérifié pour rien"] = Info("NTL-DOM-142", "domain.checkExistingAccount", p => { FogJoin(p); p.Domain.CheckExistingAccount = true; }),
        ["UNATT-154 adresse ignorée"] = Error("NTL-UNATT-154", "unattend.computerNameIgnoredAddresses[1]", p => { p.Unattend.Enabled = true; p.Unattend.ComputerNameIgnoredAddresses.AddRange(["00-50-B6", "00:50"]); }),
        ["UNATT-155 adresse de FOG sans FOG"] = Warning("NTL-UNATT-155", "unattend.computerNameAddress", p => FogNamed(p)),
        ["UNATT-155 adresse de FOG sans SSH"] = Warning("NTL-UNATT-155", "unattend.computerNameAddress", p => { Fog(p); FogNamed(p); }),
        ["UNATT-156 sans modèle"] = Info("NTL-UNATT-156", "unattend.computerNameMode", p => { p.Unattend.Enabled = true; p.Unattend.ComputerNameFallback = ComputerNameFallback.None; }),
        ["FOG-214 caractère refusé"] = Warning("NTL-FOG-214", Registration + "nameMask", p => Register(p).NameMask = "PC_***"),
        ["FOG-214 nom trop long"] = Warning("NTL-FOG-214", Registration + "nameMask", p => Register(p).NameMask = "SALLE-INFORMATIQUE-**"),
        ["FOG-214 chiffres seuls"] = Warning("NTL-FOG-214", Registration + "nameMask", p => Register(p).NameMask = "2026***"),
        ["FOG-215 série et numéro"] = Warning("NTL-FOG-215", Registration + "nameMask", p => Register(p).NameMask = "{SYSSERIAL}-**"),
        ["FOG-215 nom fixe"] = Warning("NTL-FOG-215", Registration + "nameMask", p => Register(p).NameMask = "POSTE"),
        ["FOG-216 groupes sans compte"] = Warning("NTL-FOG-216", Registration + "groups", p =>
        {
            Register(p).NameMask = "PC-***";
            p.Deployment.Fog.Registration.Groups.Add("Salle 1");
        }),
        ["FOG-217 plusieurs groupes"] = Warning("NTL-FOG-217", Registration + "groups", p => Register(p).Groups.AddRange(["Salle 1", "Salle 2"])),
        ["FOG-218 clé de produit"] = Warning("NTL-FOG-218", Registration + "productKey", p => Register(p).ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T"),
        ["FOG-219 sans aucune touche"] = Warning("NTL-FOG-219", Registration + "defaultForUnknownHosts", p => Register(p).DefaultForUnknownHosts = true),
        ["FOG-219 inscription rapide par le menu"] = Warning("NTL-FOG-219", Menu + "defaultEntry", p =>
        {
            Register(p).NameMask = "MAC";
            PxeMenu(p).DefaultEntry = " NTLIKE.REG.NTLIKE ";
        }),
        ["FOG-219 profil par le menu"] = Warning("NTL-FOG-219", Menu + "defaultEntry", p =>
        {
            var registration = Register(p);
            registration.NameMask = "PC-***";
            registration.Slug = "salle";
            PxeMenu(p).DefaultEntry = "fog.reg.salle";
        }),
        ["FOG-220 durée du menu"] = Error("NTL-FOG-220", Menu + "timeoutSeconds", p => PxeMenu(p).TimeoutSeconds = -1),
        ["FOG-221 démarrage inconnu"] = Error("NTL-FOG-221", Menu + "efiExitType", p => PxeMenu(p).EfiExitType = "refind"),
        ["FOG-222 aucun menu"] = Warning("NTL-FOG-222", Menu + "noMenu", p =>
        {
            PxeMenu(p).NoMenu = true;
            p.Deployment.Fog.Publish.UploadWinPE = true;
        }),
        ["FOG-222 menu masqué"] = Warning("NTL-FOG-222", Menu + "hidden", p =>
        {
            Register(p).DefaultForUnknownHosts = true;
            PxeMenu(p).Hidden = true;
        }),
    };

    private static RuleCase Error(string code, string path, Action<Preset> arrange) => new(code, IssueSeverity.Error, arrange, path);

    private static RuleCase Info(string code, string path, Action<Preset> arrange) => new(code, IssueSeverity.Info, arrange, path);

    /// <summary>Inscription complétée par l'extension, avec un nom de Windows.</summary>
    private static FogRegistrationPluginOptions Plugin(Preset preset)
    {
        var registration = Register(preset);
        registration.NameMask = "UC{MAC:12}";
        registration.Plugin.Enabled = true;
        return registration.Plugin;
    }

    private static void FogJoin(Preset preset) => (preset.Domain.Mode, preset.Domain.Domain) = (DomainJoinMode.FogClient, "corp.contoso.local");

    private static void FogNamed(Preset preset)
    {
        (preset.Unattend.Enabled, preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        preset.Unattend.ComputerNameAddress = ComputerNameAddress.FogHost;
    }

    private static RuleCase Warning(string code, string path, Action<Preset> arrange) => new(code, IssueSeverity.Warning, arrange, path);

    private static FogOptions Fog(Preset preset, bool publish = true)
    {
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.contoso.local/fog";
        fog.ApiToken = SecretValue.FromEnvironment("FOG_API");
        fog.InstallClient = false;
        fog.Publish.Enabled = publish;
        return fog;
    }

    private static FogRegistrationOptions Register(Preset preset)
    {
        var registration = Fog(preset).Registration;
        registration.Enabled = true;
        return registration;
    }

    private static FogMenuOptions PxeMenu(Preset preset)
    {
        var menu = Fog(preset).Menu;
        menu.Enabled = true;
        return menu;
    }
}
