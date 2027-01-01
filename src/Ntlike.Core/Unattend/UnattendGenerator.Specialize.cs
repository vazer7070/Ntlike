using System.Xml.Linq;
using Ntlike.Core.Additions;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Passe specialize : nom, propriétaire, fuseau, commandes, Bureau à distance, activation et jonction.</summary>
public sealed partial class UnattendGenerator
{
    /// <summary>
    /// Active le compte Administrateur intégré, quel que soit son nom localisé (RID 500). Par WMI : <c>Enable-LocalUser</c> n'existe pas avant
    /// PowerShell 5.1.
    /// </summary>
    internal const string EnableAdministratorCommand =
        "powershell.exe -NoProfile -NonInteractive -Command \"Get-WmiObject Win32_UserAccount -Filter 'LocalAccount=TRUE' | Where-Object { $_.SID -like 'S-1-5-21-*-500' } | ForEach-Object { $_.Disabled = $false; $_.Put() }\"";

    /// <summary>La même commande dans les fichiers de réponses écrits avant.</summary>
    internal const string FormerEnableAdministratorCommand =
        "powershell.exe -NoProfile -NonInteractive -Command \"Get-LocalUser | Where-Object { $_.SID.Value -like 'S-1-5-21-*-500' } | Enable-LocalUser\"";

    /// <summary>Autorise l'OOBE sans connexion réseau (BypassNRO, efficacité variable selon la build).</summary>
    internal const string BypassNroCommand =
        "reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\OOBE\" /v BypassNRO /t REG_DWORD /d 1 /f";

    /// <summary>Désactive le contrôle de compte d'utilisateur quand la passe offlineServicing n'est pas traitée.</summary>
    internal const string DisableLuaCommand =
        "reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\" /v EnableLUA /t REG_DWORD /d 0 /f";

    /// <summary>
    /// Script PowerShell qui pose les attributs GPT de la partition de récupération (0x8000000000000001 : requise par la
    /// plateforme, sans lettre de lecteur), que <c>DiskConfiguration</c> ne sait pas exprimer ; diskpart lit ses commandes
    /// sur l'entrée standard. Écriture compacte (alias <c>?</c> et <c>%</c>) : la commande complète doit tenir dans les 259
    /// caractères d'un élément <c>Path</c>.
    /// </summary>
    internal const string RecoveryAttributesScript =
        "Get-Partition|?{$_.GptType -eq '{" + UnattendDiskLayout.RecoveryGptTypeIdLower + "}'}|%{"
        + "('select disk '+$_.DiskNumber),('select partition '+$_.PartitionNumber),'gpt attributes=0x8000000000000001'|diskpart.exe}";

    /// <summary>Commande specialize qui exécute <see cref="RecoveryAttributesScript"/>.</summary>
    internal const string RecoveryAttributesCommand = "powershell.exe -NoProfile -NonInteractive -Command \"" + RecoveryAttributesScript + "\"";

    /// <summary>Le fichier crée une partition de récupération GPT : disposition automatique ou partitions d'un fragment.</summary>
    private static bool CreatesRecoveryPartition(GenerationState s) =>
        s.DiskLayout?.Partitions.Any(p => p.TypeId == UnattendDiskLayout.RecoveryGptTypeId) == true
        || (s.Options.Fragments ?? []).Any(f => f is { Enabled: true, Pass: UnattendPass.WindowsPE, Xml: { } xml }
            && xml.Contains(UnattendDiskLayout.RecoveryGptTypeId, StringComparison.OrdinalIgnoreCase));

    private static void AddSpecialize(GenerationState s)
    {
        var options = s.Options;
        var scenario = s.Request.Scenario;

        // Shell-Setup : nom, profil, clé, propriétaire, fuseau horaire.
        var shell = s.Component(SpecializePass, "Microsoft-Windows-Shell-Setup");
        shell.Add(s.ComputerName is { } computerName ? Text("ComputerName", computerName) : null);
        if (options.CopyProfile)
        {
            if (scenario == UnattendScenario.Sysprep)
            {
                shell.Add(Bool("CopyProfile", true));
            }
            else
            {
                s.Issues.Info(
                    UnattendIssueCodes.CopyProfileWithoutSysprep,
                    "Copie du profil ignorée : seul un fichier passé à « sysprep /generalize » l'applique.",
                    "unattend.copyProfile");
            }
        }

        // La règle du disque applique l'image sans l'installation de Windows : la passe windowsPE ne règle alors rien.
        var bySetup = scenario == UnattendScenario.MediaInstall && s.SetupDisk is null;
        if (!bySetup && (s.SetupDisk is null ? s.UserProductKey : s.MediaProductKey) is { } productKey)
        {
            shell.Add(Text("ProductKey", productKey));
        }

        shell.Add(
            OrganizationElement(s, "RegisteredOrganization"),
            OwnerElement(s, "RegisteredOwner"),
            s.Locale.TimeZone is { } timeZone ? Text("TimeZone", timeZone) : null);

        // Paramètres régionaux : la passe windowsPE les fixe déjà pour une installation depuis un support.
        if (!bySetup)
        {
            AddInternational(s, SpecializePass);
        }

        // Commandes système générées, puis commandes du preset, puis contributions des autres modules.
        var generated = new List<UnattendCommand>();
        if (options.ComputerNameMode == ComputerNameMode.Prompt)
        {
            // La première : les suivantes trouvent le nom saisi.
            generated.Add(new UnattendCommand { CommandLine = ComputerNamePrompt.Command, Description = ComputerNamePrompt.CommandDescription });
        }

        if (options.EnableBuiltInAdministrator)
        {
            generated.Add(new UnattendCommand
            {
                CommandLine = EnableAdministratorCommand,
                Description = "Activation du compte Administrateur intégré",
            });
        }

        if (options.BypassNetworkRequirement)
        {
            generated.Add(new UnattendCommand
            {
                CommandLine = BypassNroCommand,
                Description = "OOBE sans connexion réseau (BypassNRO)",
            });
            s.Issues.Warn(
                UnattendIssueCodes.BypassNetwork,
                "Installation sans réseau (BypassNRO) : sans effet garanti sur les versions récentes de Windows 11.",
                "unattend.bypassNetworkRequirement",
                detail: "Un compte local dans le fichier de réponses suffit à éviter le compte Microsoft.");
        }

        if (scenario == UnattendScenario.MediaInstall && CreatesRecoveryPartition(s))
        {
            generated.Add(new UnattendCommand
            {
                CommandLine = RecoveryAttributesCommand,
                Description = "Attributs GPT de la partition de récupération",
            });
            s.Issues.Info(
                UnattendIssueCodes.RecoveryAttributes,
                "Une commande diskpart masquera la partition de récupération : le fichier de réponses seul ne le peut pas.",
                "unattend.diskLayout");
        }

        if (options.DisableUac && scenario != UnattendScenario.MediaInstall)
        {
            generated.Add(new UnattendCommand
            {
                CommandLine = DisableLuaCommand,
                Description = "Désactivation du contrôle de compte d'utilisateur",
            });
            WarnUacDisabled(s);
        }

        var commands = UnattendCommandList.Merge(
            s.Issues,
            CommandListKind.Specialize,
            generated,
            options.SpecializeCommands ?? [],
            "unattend.specializeCommands",
            [.. s.Request.ExtraSpecializeCommands ?? [], .. AdapterCommands(s)],
            "contributions.specializeCommands");
        s.Component(SpecializePass, "Microsoft-Windows-Deployment").Add(RunSynchronous(commands));

        if (options.SkipAutoActivation)
        {
            s.Component(SpecializePass, "Microsoft-Windows-Security-SPP-UX").Add(Bool("SkipAutoActivation", true));
        }

        if (options.DisableCeip)
        {
            s.Component(SpecializePass, "Microsoft-Windows-SQMApi").Add(Int("CEIPEnabled", 0));
        }

        if (options.EnableRemoteDesktop)
        {
            s.Component(SpecializePass, "Microsoft-Windows-TerminalServices-LocalSessionManager").Add(Bool("fDenyTSConnections", false));
            s.Component(SpecializePass, "Microsoft-Windows-TerminalServices-RDP-WinStationExtensions")
                .Add(Int("UserAuthentication", options.RemoteDesktopRequireNla ? 1 : 0));
            s.Component(SpecializePass, "Networking-MPSSVC-Svc").Add(El(
                "FirewallGroups",
                Add("FirewallGroup", "RemoteDesktop", Bool("Active", true), Text("Group", "@FirewallAPI.dll,-28752"), Text("Profile", "all"))));
            if (!options.RemoteDesktopRequireNla)
            {
                s.Issues.Warn(
                    UnattendIssueCodes.RemoteDesktopWithoutNla,
                    "Bureau à distance sans NLA : l'écran de connexion est accessible sans authentification.",
                    "unattend.remoteDesktopRequireNla");
            }
        }

        AddNetworkAdapters(s);
        AddDomainJoin(s);
    }

    private static IEnumerable<NetworkAdapterAddition> Adapters(GenerationState s) =>
        (s.Request.NetworkAdapters ?? []).Where(a => a is { Enabled: true } && !AdditionChecks.HasError(AdditionChecks.Adapter(a, string.Empty)));

    /// <summary>Script des cartes réseau, après les pilotes déposés par FOG (-100).</summary>
    private static UnattendCommand[] AdapterCommands(GenerationState s) =>
        Adapters(s).Any() ? [new UnattendCommand { Order = -90, CommandLine = NetworkAdapters.Command, Description = "Cartes réseau" }] : [];

    /// <summary>
    /// Adresses et serveurs DNS nécessaires à une jonction faite par ce fichier : Windows joint le domaine avant de lancer la première
    /// commande. Dans les autres cas, le script suffit.
    /// </summary>
    private static void AddNetworkAdapters(GenerationState s)
    {
        if (!NetworkAdapters.JoinsBeforeScripts(s.Domain))
        {
            return;
        }

        var cards = Adapters(s).Select(a => (Item: a, Identifier: NetworkAdapters.Identifier(a))).Where(c => c.Identifier is not null).DistinctBy(c => c.Identifier, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (component, interfaces) in new[]
        {
            (NetworkAdapters.TcpIpComponent, cards.Select(c => NetworkAdapters.TcpIpInterface(c.Item, c.Identifier!)).OfType<XElement>().ToList()),
            (NetworkAdapters.DnsComponent, cards.Select(c => NetworkAdapters.DnsInterface(c.Item, c.Identifier!)).OfType<XElement>().ToList()),
        })
        {
            if (interfaces.Count > 0)
            {
                s.Component(SpecializePass, component).Add(El("Interfaces", interfaces));
            }
        }
    }

    /// <summary>Composant International-Core (specialize ou oobeSystem).</summary>
    private static void AddInternational(GenerationState s, string pass)
    {
        var locale = s.Locale;
        s.Component(pass, "Microsoft-Windows-International-Core").Add(
            locale.InputLocale is null ? null : Text("InputLocale", locale.InputLocale),
            locale.SystemLocale is null ? null : Text("SystemLocale", locale.SystemLocale),
            locale.UILanguage is null ? null : Text("UILanguage", locale.UILanguage),
            locale.UserLocale is null ? null : Text("UserLocale", locale.UserLocale));
    }

    /// <summary>
    /// <c>Microsoft-Windows-UnattendedJoin</c> : groupe de travail, jonction avec identifiants (en clair : le programme
    /// d'installation ne sait pas lire une valeur masquée), compte pré-créé (UnsecureJoin) ou blob de jonction hors ligne.
    /// </summary>
    private static void AddDomainJoin(GenerationState s)
    {
        var domain = s.Domain;
        if (s.Request.Domain is { } asked && DomainPlanner.IsMovedToPostSetup(s.Options, asked))
        {
            s.Issues.Add(DomainPlanner.JoinMovedIssue(s.Options));
        }

        if (domain.Mode is DomainJoinMode.Workgroup or DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob)
        {
            s.Issues.AddRange(DomainJoinValidator.Validate(domain, s.Options));
        }

        var identification = domain.Mode switch
        {
            DomainJoinMode.Workgroup => WorkgroupIdentification(domain),
            DomainJoinMode.Unattend => DomainIdentification(s, domain),
            DomainJoinMode.OfflineBlob when domain.BlobMethod == OfflineBlobMethod.Unattend => BlobIdentification(s),
            _ => null,
        };

        if (identification is not null)
        {
            s.Component(SpecializePass, "Microsoft-Windows-UnattendedJoin").Add(identification);
        }
    }

    private static XElement? WorkgroupIdentification(DomainJoinOptions domain)
    {
        var workgroup = domain.Workgroup?.Trim();
        return workgroup is { Length: > 0 } && UnattendValidation.CheckWorkgroupName(workgroup) is null
            ? El("Identification", Text("JoinWorkgroup", workgroup))
            : null;
    }

    private static XElement? DomainIdentification(GenerationState s, DomainJoinOptions domain)
    {
        var domainName = domain.Domain?.Trim();
        if (domainName is not { Length: > 0 } || UnattendValidation.CheckDomainName(domainName) is not null)
        {
            return null;
        }

        var identification = El("Identification");
        if (!domain.UnsecureJoin)
        {
            var username = domain.Username;
            var (password, _) = s.Secret(domain.Password, SecretPurposes.DomainJoin, "domain.password");
            if (username is not null && UnattendValidation.CheckJoinUsername(username) is null && password is not null)
            {
                var credentialDomain = DomainJoinValidator.CredentialDomain(domain);
                s.MarkSecret();
                identification.Add(El(
                    "Credentials",
                    UnattendValidation.IsUserPrincipalName(username) || credentialDomain is null ? null : Text("Domain", credentialDomain),
                    Text("Password", password),
                    Text("Username", username)));
            }
        }

        identification.Add(Text("JoinDomain", domainName));
        var ou = domain.OrganizationalUnit?.Trim();
        if (ou is { Length: > 0 } && UnattendValidation.CheckOrganizationalUnit(ou) is null)
        {
            identification.Add(Text("MachineObjectOU", ou));
        }

        if (domain.UnsecureJoin)
        {
            var (machinePassword, _) = s.Secret(domain.MachinePassword, SecretPurposes.MachinePassword, "domain.machinePassword");
            if (machinePassword is not null)
            {
                s.MarkSecret();
                identification.Add(Text("MachinePassword", machinePassword));
            }

            identification.Add(Bool("UnsecureJoin", true));
        }

        return identification;
    }

    private static XElement? BlobIdentification(GenerationState s)
    {
        var blob = OfflineDomainBlob.Normalize(s.Request.OfflineDomainBlob);
        if (blob is null)
        {
            s.Issues.Error(
                DomainIssueCodes.BlobNotProvided,
                "Jonction hors ligne impossible : le fichier de jonction est introuvable, illisible ou invalide.",
                "domain.offlineBlobFile");
            return null;
        }

        s.MarkSecret();
        return El("Identification", El("Provisioning", Text("AccountData", blob)));
    }
}
