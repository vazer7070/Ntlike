using System.Xml.Linq;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Passe specialize : nom, propriétaire, fuseau, commandes, Bureau à distance, activation et jonction.</summary>
public sealed partial class UnattendGenerator
{
    /// <summary>Active le compte Administrateur intégré, quel que soit son nom localisé (RID 500).</summary>
    internal const string EnableAdministratorCommand =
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
                    "CopyProfile n'est appliqué que par le fichier de réponses passé à sysprep /generalize (scénario sysprep) : il est ignoré dans ce fichier.",
                    "unattend.copyProfile");
            }
        }

        if (scenario != UnattendScenario.MediaInstall && s.UserProductKey is { } productKey)
        {
            shell.Add(Text("ProductKey", productKey));
        }

        shell.Add(
            OrganizationElement(s, "RegisteredOrganization"),
            OwnerElement(s, "RegisteredOwner"),
            s.Locale.TimeZone is { } timeZone ? Text("TimeZone", timeZone) : null);

        // Paramètres régionaux : la passe windowsPE les fixe déjà pour une installation depuis un support.
        if (scenario != UnattendScenario.MediaInstall)
        {
            AddInternational(s, SpecializePass);
        }

        // Commandes système générées, puis commandes du preset, puis contributions des autres modules.
        var generated = new List<UnattendCommand>();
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
                "BypassNRO n'est pas documenté par Microsoft et son effet varie selon la build (peu fiable sur Windows 11 25H2) : "
                + "un compte local défini dans le fichier de réponses (LocalAccounts) évite à lui seul l'exigence d'un compte Microsoft ; "
                + "prévoyez une connexion réseau si l'OOBE l'exige malgré tout.",
                "unattend.bypassNetworkRequirement");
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
                "Les attributs GPT de la partition de récupération (0x8000000000000001) ne peuvent pas être définis par DiskConfiguration : "
                + "une commande de la passe specialize les pose avec diskpart.",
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
            s.Request.ExtraSpecializeCommands ?? [],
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
                    "Bureau à distance sans authentification au niveau du réseau (NLA) : l'écran de connexion est exposé avant toute authentification.",
                    "unattend.remoteDesktopRequireNla");
            }
        }

        AddDomainJoin(s);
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
                "Jonction hors ligne par le fichier de réponses : le contenu du blob djoin n'est pas disponible (fichier introuvable, illisible ou invalide).",
                "domain.offlineBlobFile");
            return null;
        }

        s.MarkSecret();
        return El("Identification", El("Provisioning", Text("AccountData", blob)));
    }
}
