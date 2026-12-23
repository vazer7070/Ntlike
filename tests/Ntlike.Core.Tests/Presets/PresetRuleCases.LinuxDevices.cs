using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles des imprimantes et des partages.</summary>
internal sealed class LinuxDeviceRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LDEV-101 sans nom"] = LinuxRuleCase.Of("NTL-LDEV-101", Error, "printers[0].name", l => Printer(l, "")),
        ["LDEV-101 espace"] = LinuxRuleCase.Of("NTL-LDEV-101", Error, "printers[0].name", l => Printer(l, "Mon imprimante")),
        ["LDEV-102 deux fois"] = LinuxRuleCase.Of("NTL-LDEV-102", Error, "printers[1].name", l => { Printer(l, "Hall"); Printer(l, "hall"); }),
        ["LDEV-103 sans adresse"] = LinuxRuleCase.Of("NTL-LDEV-103", Error, "printers[0].address", l => Printer(l, "Hall").Address = ""),
        ["LDEV-103 serveur seul"] = LinuxRuleCase.Of("NTL-LDEV-103", Error, "printers[0].address", l => Printer(l, "Hall", "raw").Address = @"\\serveur"),
        ["LDEV-104 mot de passe"] = LinuxRuleCase.Of("NTL-LDEV-104", Error, "printers[0].address", l => Printer(l, "Hall", "raw").Address = "smb://a:b@serveur/hall"),
        ["LDEV-105 protocole"] = LinuxRuleCase.Of("NTL-LDEV-105", Warning, "printers[0].address", l => Printer(l, "Hall", "raw").Address = "papercut://serveur/hall"),
        ["LDEV-106 deux pilotes"] = LinuxRuleCase.Of("NTL-LDEV-106", Warning, "printers[0].model", l => Printer(l, "Hall", "raw").PpdFile = "hall.ppd"),
        ["LDEV-107 option"] = LinuxRuleCase.Of("NTL-LDEV-107", Error, "printers[0].options[0]", l => Printer(l, "Hall").Options.Add("InputSlot Tray2")),
        ["LDEV-108 utilisateur"] = LinuxRuleCase.Of("NTL-LDEV-108", Error, "printers[0].allow[0]", l => Printer(l, "Hall").Allow.Add("alice,bob")),
        ["LDEV-109 refus"] = LinuxRuleCase.Of("NTL-LDEV-109", Warning, "printers[0].deny", l => { var p = Printer(l, "Hall"); p.Allow.Add("alice"); p.Deny.Add("bob"); }),
        ["LDEV-110 automatique"] = LinuxRuleCase.Of("NTL-LDEV-110", Error, "printers[0].address", l => Printer(l, "Hall").Address = "socket://192.0.2.20"),
        ["LDEV-111 compte"] = LinuxRuleCase.Of("NTL-LDEV-111", Error, "printers[0].account", l => Printer(l, "Hall").SignIn = LinuxPrinterSignIn.Account),
        ["LDEV-112 compte inutile"] = LinuxRuleCase.Of("NTL-LDEV-112", Warning, "printers[0].signIn", l => { var p = Printer(l, "Hall", "raw"); p.SignIn = LinuxPrinterSignIn.Account; p.Account = "a"; }),
        ["LDEV-113 domaine"] = LinuxRuleCase.Of("NTL-LDEV-113", Warning, "printers[0].signIn", l => Printer(l, "Hall").SignIn = LinuxPrinterSignIn.Kerberos),
        ["LDEV-114 par défaut"] = LinuxRuleCase.Of("NTL-LDEV-114", Warning, "printers[1].isDefault", l => { Printer(l, "A").IsDefault = true; Printer(l, "B").IsDefault = true; }),
        ["LDEV-115 réglage"] = LinuxRuleCase.Of("NTL-LDEV-115", Warning, "printers", l => { Printer(l, "Hall"); l.Settings.Apply.Add("devices.no-printing"); }),
        ["LDEV-116 pare-feu"] = LinuxRuleCase.Of("NTL-LDEV-116", Warning, "printers[0].shared", l => { Printer(l, "Hall").Shared = true; l.Security.Firewall.Enabled = true; l.Security.Firewall.Rules.Add(new LinuxFirewallRule { Port = "ssh" }); }),
        ["LDEV-116 pare-feu de la distribution"] = LinuxRuleCase.Of("NTL-LDEV-116", Warning, "printers[0].shared", l => Printer(l, "Hall").Shared = true, LinuxSamples.FedoraLive()),
        ["LDEV-121 sans adresse"] = LinuxRuleCase.Of("NTL-LDEV-121", Error, "shares[0].source", l => Share(l, "")),
        ["LDEV-121 sftp monté"] = LinuxRuleCase.Of("NTL-LDEV-121", Error, "shares[0].source", l => Share(l, "sftp://serveur/docs")),
        ["LDEV-122 dossier"] = LinuxRuleCase.Of("NTL-LDEV-122", Error, "shares[0].folder", l => Share(l, "//serveur/docs").Folder = "mnt/docs"),
        ["LDEV-123 système"] = LinuxRuleCase.Of("NTL-LDEV-123", Warning, "shares[0].folder", l => Share(l, "//serveur/docs").Folder = "/etc"),
        ["LDEV-124 deux fois"] = LinuxRuleCase.Of("NTL-LDEV-124", Error, "shares[1].folder", l => { Share(l, "//serveur/docs"); Share(l, "nas:/export/docs"); }),
        ["LDEV-125 NFS"] = LinuxRuleCase.Of("NTL-LDEV-125", Warning, "shares[0].signIn", l => Share(l, "nas:/export").SignIn = LinuxShareSignIn.Account),
        ["LDEV-125 compte de l'adresse"] = LinuxRuleCase.Of("NTL-LDEV-125", Warning, "shares[0].source", l => { l.Domain.Enabled = true; Share(l, "smb://a@serveur/docs").SignIn = LinuxShareSignIn.Kerberos; }),
        ["LDEV-126 options"] = LinuxRuleCase.Of("NTL-LDEV-126", Error, "shares[0].options", l => Share(l, "//serveur/docs").Options = "soft\nhard"),
        ["LDEV-127 groupe"] = LinuxRuleCase.Of("NTL-LDEV-127", Error, "shares[0].group", l => Share(l, "//serveur/docs").Group = "a,b"),
        ["LDEV-128 version"] = LinuxRuleCase.Of("NTL-LDEV-128", Error, "shares[0].version", l => Share(l, "//serveur/docs").Version = "SMB3"),
        ["LDEV-129 sans bureau"] = LinuxRuleCase.Of("NTL-LDEV-129", Warning, "shares[0].opening", l => Share(l, "//serveur/docs").Opening = LinuxShareOpening.Bookmark, LinuxSamples.UbuntuServer()),
        ["LDEV-130 compte"] = LinuxRuleCase.Of("NTL-LDEV-130", Error, "shares[0].account", l => Share(l, "//serveur/docs").SignIn = LinuxShareSignIn.Account),
        ["LDEV-131 domaine"] = LinuxRuleCase.Of("NTL-LDEV-131", Warning, "shares[0].signIn", l => Share(l, "//serveur/docs").SignIn = LinuxShareSignIn.Kerberos),
        ["LDEV-132 mot de passe"] = LinuxRuleCase.Of("NTL-LDEV-132", Error, "shares[0].source", l => Share(l, "//a:b@serveur/docs")),
        ["LDEV-132 signet"] = LinuxRuleCase.Of("NTL-LDEV-132", Error, "shares[0].source", l => Share(l, "sftp://a:b@serveur/docs").Opening = LinuxShareOpening.Bookmark),
        ["LDEV-133 deux comptes"] = LinuxRuleCase.Of("NTL-LDEV-133", Error, "shares[0].source", l => { var s = Share(l, "smb://a@serveur/docs"); s.SignIn = LinuxShareSignIn.Account; s.Account = "b"; }),
        ["LDEV-134 NFS"] = LinuxRuleCase.Of("NTL-LDEV-134", Warning, "shares[0].group", l => Share(l, "nas:/export").Group = "compta"),
        ["LDEV-134 Kerberos"] = LinuxRuleCase.Of("NTL-LDEV-134", Warning, "shares[0].group", l => { l.Domain.Enabled = true; var s = Share(l, "//serveur/docs"); s.SignIn = LinuxShareSignIn.Kerberos; s.Group = "compta"; }),
        ["LDEV-135 options"] = LinuxRuleCase.Of("NTL-LDEV-135", Warning, "shares[0].options", l => Share(l, "//serveur/docs").Options = "username=a,password=b"),
    };

    private static LinuxPrinterOptions Printer(LinuxOptions options, string name, string? model = null)
    {
        var printer = new LinuxPrinterOptions { Name = name, Address = "192.0.2.20", Model = model };
        options.Printers.Add(printer);
        return printer;
    }

    private static LinuxShareOptions Share(LinuxOptions options, string source)
    {
        var share = new LinuxShareOptions { Source = source };
        options.Shares.Add(share);
        return share;
    }
}
