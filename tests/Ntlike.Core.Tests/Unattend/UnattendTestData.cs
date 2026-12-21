using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Configurations de référence et aides de lecture des fichiers de réponses générés.</summary>
internal static class UnattendTestData
{
    public static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    public static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>Configuration riche : UEFI avec récupération, contournements, nom fixe, Bureau à distance, compte local, connexion automatique.</summary>
    public static UnattendOptions ReferenceOptions() => new()
    {
        Enabled = true,
        DiskLayout = DiskLayoutKind.UefiGptWithRecovery,
        BypassHardwareRequirements = true,
        ComputerNameMode = ComputerNameMode.Fixed,
        ComputerName = "PC-0001",
        RegisteredOwner = "IT",
        RegisteredOrganization = "Contoso Équipe",
        EnableRemoteDesktop = true,
        LocalAccounts = { new LocalAccount { Name = "itadmin", DisplayName = "IT Admin", Password = SecretValue.FromPlain("P@ss") } },
        AutoLogon = new AutoLogonOptions { Enabled = true, Username = "itadmin" },
        FirstLogonCommands = { new UnattendCommand { CommandLine = "cmd.exe /c echo hello", Description = "Test" } },
        WinPEDriverPaths = { @"D:\Drivers" },
        EditionIndex = 6,
    };

    /// <summary>Jonction par le fichier de réponses avec unité d'organisation et administrateur local du domaine.</summary>
    public static DomainJoinOptions ReferenceDomain() => new()
    {
        Mode = DomainJoinMode.Unattend,
        Domain = "corp.contoso.local",
        Username = "svc-join",
        Password = SecretValue.FromPlain("J0in!"),
        OrganizationalUnit = "OU=Postes,DC=corp,DC=contoso,DC=local",
        LocalAdministrators = { @"CORP\Support" },
    };

    /// <summary>Options minimales (valeurs par défaut, fichier activé).</summary>
    public static UnattendOptions Minimal() => new() { Enabled = true };

    public static UnattendDocument Generate(
        UnattendScenario scenario,
        UnattendOptions? options = null,
        DomainJoinOptions? domain = null,
        WimImageInfo? image = null,
        int? build = null,
        ImageArchitecture architecture = ImageArchitecture.Amd64,
        WdsClientSettings? wds = null,
        string? blob = null,
        ISecretResolver? secrets = null,
        IReadOnlyList<UnattendCommand>? extraWinPE = null,
        IReadOnlyList<UnattendCommand>? extraSpecialize = null,
        IReadOnlyList<UnattendCommand>? extraFirstLogon = null) =>
        new UnattendGenerator().GenerateDocument(new UnattendRequest
        {
            Scenario = scenario,
            Options = options ?? Minimal(),
            Domain = domain ?? new DomainJoinOptions(),
            TargetImage = image,
            Build = build,
            Architecture = architecture,
            Wds = wds,
            OfflineDomainBlob = blob,
            Secrets = secrets ?? SecretResolver.Basic,
            ExtraWinPECommands = extraWinPE ?? [],
            ExtraSpecializeCommands = extraSpecialize ?? [],
            ExtraFirstLogonCommands = extraFirstLogon ?? [],
        });

    /// <summary>Composant d'une passe, ou null.</summary>
    public static XElement? Component(this UnattendDocument document, string pass, string name) =>
        document.ToXDocument().Root!
            .Elements(Ns + "settings").Where(s => (string?)s.Attribute("pass") == pass)
            .Elements(Ns + "component").SingleOrDefault(c => (string?)c.Attribute("name") == name);

    /// <summary>Composant d'une passe (doit exister).</summary>
    public static XElement RequiredComponent(this UnattendDocument document, string pass, string name) =>
        document.Component(pass, name) ?? throw new Xunit.Sdk.XunitException($"Composant {name} absent de la passe {pass}.");

    /// <summary>Valeur d'un élément désigné par un chemin de noms locaux (ex. <c>OOBE/HideEULAPage</c>), ou null.</summary>
    public static string? Value(this XElement element, string path)
    {
        XElement? current = element;
        foreach (var part in path.Split('/'))
        {
            current = current?.Element(Ns + part);
        }

        return current?.Value;
    }

    /// <summary>Noms locaux des enfants directs, dans l'ordre.</summary>
    public static IReadOnlyList<string> ChildNames(this XElement element) => element.Elements().Select(e => e.Name.LocalName).ToList();

    /// <summary>Codes des problèmes d'une sévérité donnée.</summary>
    public static IReadOnlyList<string> Codes(this IEnumerable<ValidationIssue> issues, IssueSeverity? severity = null) =>
        issues.Where(i => severity is null || i.Severity == severity).Select(i => i.Code).ToList();

    /// <summary>Commandes (Path ou CommandLine) d'une liste RunSynchronous / FirstLogonCommands du document.</summary>
    public static IReadOnlyList<string> Commands(this UnattendDocument document, string pass) =>
        document.ToXDocument().Root!
            .Elements(Ns + "settings").Where(s => (string?)s.Attribute("pass") == pass)
            .Descendants().Where(e => e.Name == Ns + "Path" && e.Parent?.Name == Ns + "RunSynchronousCommand"
                || e.Name == Ns + "CommandLine" && e.Parent?.Name == Ns + "SynchronousCommand")
            .Select(e => e.Value)
            .ToList();
}
