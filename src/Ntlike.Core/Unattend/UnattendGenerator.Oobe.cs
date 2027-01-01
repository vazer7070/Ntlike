using System.Xml.Linq;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Passe oobeSystem : comptes, connexion automatique, pages de l'OOBE, commandes de première ouverture de session.</summary>
public sealed partial class UnattendGenerator
{
    private const string WinlogonKey = "\"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon\"";

    /// <summary>
    /// Remet à zéro le compteur de connexions automatiques après la première ouverture de session, sauf si la post-installation le
    /// garde jusqu'à la fin de la phase FirstLogon : elle s'en charge alors (Restart.ps1).
    /// </summary>
    internal const string ResetAutoLogonCountCommand =
        $"cmd.exe /d /s /c \"reg query {WinlogonKey} /v {PostSetupPaths.AutoLogonValueName} & if errorlevel 1 reg add {WinlogonKey} /v AutoLogonCount /t REG_DWORD /d 0 /f\"";

    private sealed record ResolvedAccount(string Name, string? DisplayName, string? Description, bool IsAdministrator, string? Password);

    private static void AddOobeSystem(GenerationState s)
    {
        var options = s.Options;
        AddInternational(s, OobeSystemPass);

        var accounts = ResolveLocalAccounts(s);
        var (adminPassword, adminFailed) = s.Secret(options.AdministratorPassword, SecretPurposes.Administrator, "unattend.administratorPassword");
        if (options.EnableBuiltInAdministrator && adminPassword is null && !adminFailed)
        {
            s.Issues.Warn(
                UnattendIssueCodes.BuiltInAdministratorWithoutPassword,
                "Le compte Administrateur intégré est activé sans mot de passe.",
                "unattend.administratorPassword");
        }

        var usableAdministrator = adminPassword is not null && (s.IsServer || options.EnableBuiltInAdministrator);
        if (accounts.Count > 0 && !accounts.Any(a => a.IsAdministrator) && !s.JoinsDomainBeforeOobe && !usableAdministrator && !s.IsServer)
        {
            s.Issues.Warn(
                UnattendIssueCodes.NoAdministratorAccount,
                "Aucun des comptes locaux créés n'est administrateur.",
                "unattend.localAccounts");
        }

        var userAccounts = El("UserAccounts");
        if (adminPassword is not null)
        {
            userAccounts.Add(El("AdministratorPassword", PasswordContent(s, adminPassword, UnattendPasswordKind.AdministratorPassword, forcePlainText: false)));
        }

        userAccounts.Add(DomainAccounts(s));
        if (accounts.Count > 0)
        {
            userAccounts.Add(El(
                "LocalAccounts",
                accounts.Select(a => Add(
                    "LocalAccount",
                    null,
                    Text("Name", a.Name),
                    a.DisplayName is null ? null : Text("DisplayName", a.DisplayName),
                    a.Description is null ? null : Text("Description", a.Description),
                    Text("Group", a.IsAdministrator ? "Administrators" : "Users"),
                    El("Password", PasswordContent(s, a.Password ?? string.Empty, UnattendPasswordKind.Password, forcePlainText: false))))));
        }

        var shell = s.Component(OobeSystemPass, "Microsoft-Windows-Shell-Setup");
        shell.Add(userAccounts.HasElements ? userAccounts : null);

        var (autoLogon, autoLogonCount) = AutoLogon(s, accounts, adminPassword);
        shell.Add(autoLogon);

        var accountsProvided = accounts.Count > 0 || s.JoinsDomainBeforeOobe || usableAdministrator;
        var hideLocalAccountScreen = options.HideLocalAccountScreen && accountsProvided;
        if (options.HideLocalAccountScreen && !accountsProvided)
        {
            s.Issues.Info(
                UnattendIssueCodes.LocalAccountScreenShown,
                "Windows demandera de créer un compte : le fichier de réponses n'en crée aucun d'utilisable.",
                "unattend.hideLocalAccountScreen");
        }

        var protect = (int)options.ProtectYourPc;
        if (protect is < 1 or > 3)
        {
            s.Issues.Warn(
                UnattendIssueCodes.ProtectYourPcInvalid,
                $"Niveau de protection inconnu ({protect}) : 3 (désactivé) est utilisé.",
                "unattend.protectYourPc");
            protect = 3;
        }

        shell.Add(El(
            "OOBE",
            Bool("HideEULAPage", options.HideEulaPage),
            Bool("HideLocalAccountScreen", hideLocalAccountScreen),
            Bool("HideOEMRegistrationScreen", options.HideOemRegistration),
            Bool("HideOnlineAccountScreens", options.HideOnlineAccountScreens),
            Bool("HideWirelessSetupInOOBE", options.HideWirelessSetup ?? accountsProvided),
            Int("ProtectYourPC", protect)));

        var generated = new List<UnattendCommand>();
        if (autoLogonCount == 1)
        {
            generated.Add(new UnattendCommand
            {
                CommandLine = ResetAutoLogonCountCommand,
                Description = "Fin de la connexion automatique après la première ouverture de session",
            });
        }

        IReadOnlyList<UnattendCommand> user = options.FirstLogonCommands ?? [];
        if (s.Request.FirstLogonCommandsInImage)
        {
            _ = UnattendCommandList.Filter(s.Issues, CommandListKind.FirstLogon, user, UnattendCommandList.FirstLogonPath);
            user = [];
        }

        var commands = UnattendCommandList.Merge(
            s.Issues,
            CommandListKind.FirstLogon,
            generated,
            user,
            UnattendCommandList.FirstLogonPath,
            s.Request.ExtraFirstLogonCommands ?? [],
            "contributions.firstLogonCommands");
        if (commands.Count > 0)
        {
            shell.Add(El(
                "FirstLogonCommands",
                commands.Select(c => Add(
                    "SynchronousCommand",
                    null,
                    Int("Order", c.Order),
                    Text("CommandLine", c.CommandLine),
                    c.Description is null ? null : Text("Description", c.Description),
                    c.RequiresUserInput ? Bool("RequiresUserInput", true) : null))));
        }

        shell.Add(s.Locale.TimeZone is { } timeZone ? Text("TimeZone", timeZone) : null);
    }

    private static List<ResolvedAccount> ResolveLocalAccounts(GenerationState s)
    {
        var result = new List<ResolvedAccount>();
        var configured = s.Options.LocalAccounts ?? [];
        for (var i = 0; i < configured.Count; i++)
        {
            var account = configured[i];
            if (account is null)
            {
                continue;
            }

            var path = $"unattend.localAccounts[{i}]";
            if (UnattendValidation.CheckAccountName(account.Name) is { } error)
            {
                s.Issues.Error(UnattendIssueCodes.AccountNameInvalid, $"Compte local ignoré : {error}.", path + ".name");
                continue;
            }

            var name = account.Name;
            if (result.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                s.Issues.Error(
                    UnattendIssueCodes.AccountDuplicate,
                    $"Compte local {ShortText.Quote(name)} défini plusieurs fois : la première définition est utilisée.",
                    path + ".name");
                continue;
            }

            if (s.FixedComputerName is { } computerName && string.Equals(computerName, name, StringComparison.OrdinalIgnoreCase))
            {
                s.Issues.Error(
                    UnattendIssueCodes.AccountNameInvalid,
                    $"Compte local {ShortText.Quote(name)} ignoré : il porte le nom de l'ordinateur, ce que Windows refuse.",
                    "unattend.computerName");
                continue;
            }

            var displayName = s.LimitedText(account.DisplayName, 256, path + ".displayName", $"Le nom complet du compte « {name} »");
            var description = s.LimitedText(account.Description, 256, path + ".description", $"La description du compte « {name} »");
            var (password, failed) = s.Secret(account.Password, SecretPurposes.LocalAccount(name), path + ".password");
            if (password is null && !failed)
            {
                s.Issues.Warn(
                    UnattendIssueCodes.AccountWithoutPassword,
                    $"Compte local {ShortText.Quote(name)} sans mot de passe.",
                    path + ".password");
            }

            result.Add(new ResolvedAccount(name, displayName, description, account.IsAdministrator, password));
        }

        return result;
    }

    /// <summary>Connexion automatique et nombre de connexions retenu (0 si elle n'est pas écrite).</summary>
    private static (XElement? Element, int LogonCount) AutoLogon(GenerationState s, List<ResolvedAccount> accounts, string? adminPassword)
    {
        var autoLogon = s.Options.AutoLogon;
        if (autoLogon is null || !autoLogon.Enabled)
        {
            return (null, 0);
        }

        var username = autoLogon.Username?.Trim();
        if (string.IsNullOrEmpty(username))
        {
            s.Issues.Error(
                UnattendIssueCodes.AutoLogonUserMissing,
                "Connexion automatique ignorée : elle n'a pas de nom d'utilisateur.",
                "unattend.autoLogon.username");
            return (null, 0);
        }

        var count = autoLogon.LogonCount;
        if (count < 1)
        {
            s.Issues.Warn(
                UnattendIssueCodes.AutoLogonCount,
                $"Nombre de connexions automatiques invalide ({count}) : 1 est utilisé.",
                "unattend.autoLogon.logonCount");
            count = 1;
        }

        var domain = string.IsNullOrWhiteSpace(autoLogon.Domain) ? null : autoLogon.Domain.Trim();
        var account = accounts.FirstOrDefault(a => string.Equals(a.Name, username, StringComparison.OrdinalIgnoreCase));
        var isAdministrator = string.Equals(username, UnattendAccounts.BuiltInAdministrator, StringComparison.OrdinalIgnoreCase);
        if (domain is null && account is null && !isAdministrator)
        {
            s.Issues.Warn(
                UnattendIssueCodes.AutoLogonUserUnknown,
                $"Connexion automatique : le fichier de réponses ne crée pas le compte {ShortText.Quote(username)}.",
                "unattend.autoLogon.username",
                detail: "Il doit exister dans l'image, et son mot de passe être indiqué.");
        }

        var (password, failed) = s.Secret(autoLogon.Password, SecretPurposes.AutoLogon, "unattend.autoLogon.password");
        if (password is null && !failed && domain is null)
        {
            password = account?.Password ?? (isAdministrator ? adminPassword : null);
        }

        // Windows ajoute une ouverture à ce nombre (documentation de LogonCount) ; pour une seule, la première commande de
        // session remet le compteur à zéro.
        var element = El(
            "AutoLogon",
            Text("Username", username),
            domain is null ? null : Text("Domain", domain),
            Bool("Enabled", true),
            Int("LogonCount", Math.Max(1, count - 1)),
            El("Password", PasswordContent(s, password ?? string.Empty, UnattendPasswordKind.Password, forcePlainText: domain is not null)));
        return (element, count);
    }

    /// <summary>
    /// Comptes du domaine ajoutés aux administrateurs locaux pendant l'OOBE (jonction par le fichier de réponses ou par
    /// blob inséré dans le fichier) ; regroupés par domaine dans l'ordre de déclaration.
    /// </summary>
    private static XElement? DomainAccounts(GenerationState s)
    {
        var domain = s.Domain;
        var applies = domain.Mode == DomainJoinMode.Unattend
            || (domain.Mode == DomainJoinMode.OfflineBlob && domain.BlobMethod == OfflineBlobMethod.Unattend);
        if (!applies || domain.LocalAdministrators is not { Count: > 0 })
        {
            return null;
        }

        var defaultDomain = string.IsNullOrWhiteSpace(domain.Domain) ? null : domain.Domain.Trim();
        var groups = new List<(string Domain, List<string> Names)>();
        foreach (var entry in domain.LocalAdministrators)
        {
            if (DomainAccountName.TryParse(entry, defaultDomain) is not { } parsed)
            {
                continue;
            }

            var index = groups.FindIndex(g => string.Equals(g.Domain, parsed.Domain, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                groups.Add((parsed.Domain, [parsed.Name]));
            }
            else if (!groups[index].Names.Contains(parsed.Name, StringComparer.OrdinalIgnoreCase))
            {
                groups[index].Names.Add(parsed.Name);
            }
        }

        return groups.Count == 0
            ? null
            : El(
                "DomainAccounts",
                groups.Select(g => Add(
                    "DomainAccountList",
                    null,
                    g.Names.Select(n => Add("DomainAccount", null, Text("Name", n), Text("Group", "Administrators"))),
                    Text("Domain", g.Domain))));
    }

    /// <summary>
    /// Contenu d'un élément <c>Password</c> : valeur masquée (<c>PlainText=false</c>, base64 de l'UTF-16 LE suivi du nom de
    /// l'élément) ou en clair. Un mot de passe vide est aussi écrit (masqué), comme le fait Rufus.
    /// </summary>
    private static object[] PasswordContent(GenerationState s, string password, UnattendPasswordKind kind, bool forcePlainText)
    {
        var plainText = forcePlainText || !s.Options.HidePasswords;
        if (password.Length > 0)
        {
            s.MarkSecret();
        }

        if (!s.Options.HidePasswords)
        {
            s.Issues.Info(
                UnattendIssueCodes.PlainTextPasswords,
                "Les mots de passe sont écrits en clair dans le fichier de réponses.",
                "unattend.hidePasswords",
                detail: "Leur masquage n'est pas un chiffrement : un fichier masqué se lit aussi.");
        }

        return
        [
            Text("Value", plainText ? password : UnattendPassword.Encode(password, kind)),
            Bool("PlainText", plainText),
        ];
    }
}
