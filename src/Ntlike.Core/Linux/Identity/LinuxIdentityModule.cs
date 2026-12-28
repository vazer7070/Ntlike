using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Identity;

/// <summary>Nom, langue, clavier, heure et comptes (<c>linux.identity</c>).</summary>
/// <remarks>
/// L'installeur réécrit le nom, la langue, le clavier et l'heure : quand l'image contient aussi le système, ces étapes sont prévues une
/// seconde fois à la fin de l'installation.
/// </remarks>
public sealed partial class LinuxIdentityModule : LinuxModule
{
    private const string Root = "linux.identity";

    [GeneratedRegex(@"^(C|POSIX|[a-z]{2,3}(_[A-Z]{2})?)(\.[A-Za-z0-9-]+)?(@[A-Za-z]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Locale();

    [GeneratedRegex(@"^[A-Za-z0-9_,:+().-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Keyboard();

    [GeneratedRegex(@"^[A-Za-z0-9_+-]+(/[A-Za-z0-9_+-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Zone();

    [GeneratedRegex(@"^[A-Za-z0-9.:_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Server();

    /// <summary>Nom que shadow-utils peut écrire dans <c>/etc/passwd</c>.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,30}[A-Za-z0-9_.$-]?$", RegexOptions.CultureInvariant)]
    private static partial Regex AccountName();

    /// <summary>Nom accepté partout sans condition.</summary>
    [GeneratedRegex(@"^[a-z_][a-z0-9_-]*\$?$", RegexOptions.CultureInvariant)]
    private static partial Regex PortableName();

    [GeneratedRegex(@"(^|\s)(ssh-(rsa|ed25519|dss)|ecdsa-sha2-nistp\d+|sk-(ssh-ed25519|ecdsa-sha2-nistp256)@openssh\.com)(-cert-v01@openssh\.com)? [A-Za-z0-9+/]{20,}={0,2}(\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SshKey();

    [GeneratedRegex(@"^linux\.identity\.accounts\[(?<index>\d+)\]\.password$", RegexOptions.CultureInvariant)]
    private static partial Regex AccountPassword();

    public override string Section => "identity";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var identity = options.Identity;
        if (identity.HostName is { Length: > 0 } name)
        {
            yield return "nom " + name;
        }

        if (identity.Language is { Length: > 0 } language)
        {
            yield return "langue " + language;
        }

        foreach (var text in (IEnumerable<string>)[
            .. LinuxModules.Count(identity.Accounts.Count, "compte", "comptes"),
            .. LinuxModules.Count(identity.RemoveAccounts.Count, "compte retiré", "comptes retirés")])
        {
            yield return text;
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        if (string.Equals(path, Root + ".rootPassword", StringComparison.OrdinalIgnoreCase))
        {
            return LinuxAccounts.Purpose("root");
        }

        return AccountPassword().Match(path) is { Success: true } match
            && int.TryParse(match.Groups["index"].Value, CultureInfo.InvariantCulture, out var index) && index < options.Identity.Accounts.Count
            ? LinuxAccounts.Purpose(options.Identity.Accounts[index].Name)
            : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        var identity = context.Options.Identity;
        if (identity.HostName is { Length: > 0 } && LinuxHostName.Problem(identity.HostName) is { } problem)
        {
            context.Error("NTL-LSYS-101", Root + ".hostName", $"Nom « {identity.HostName} » impossible : {problem}.");
        }

        CheckText(context, identity.Language, Root + ".language", Locale(), "NTL-LSYS-102", "Langue");
        CheckTexts(context, identity.Locales, Root + ".locales", Locale(), "NTL-LSYS-102", "Langue");
        CheckText(context, identity.KeyboardLayout, Root + ".keyboardLayout", Keyboard(), "NTL-LSYS-103", "Clavier");
        CheckText(context, identity.KeyboardVariant, Root + ".keyboardVariant", Keyboard(), "NTL-LSYS-103", "Variante de clavier");
        CheckText(context, identity.KeyboardOptions, Root + ".keyboardOptions", Keyboard(), "NTL-LSYS-103", "Option de clavier");
        if (identity.KeyboardVariant is { Length: > 0 } && identity.KeyboardLayout is null or "")
        {
            context.Warn("NTL-LSYS-104", Root + ".keyboardVariant", "Variante sans effet : aucun clavier n'est choisi.");
        }

        CheckText(context, identity.TimeZone, Root + ".timeZone", Zone(), "NTL-LSYS-105", "Fuseau horaire");
        if (identity.TimeZone?.Trim() is { Length: > 0 } zone && Zone().IsMatch(zone) && !LinuxTimeZoneNames.IsKnown(zone))
        {
            context.Warn("NTL-LSYS-125", Root + ".timeZone", $"Fuseau horaire « {ShortText.Cut(zone, 40)} » inconnu : le poste resterait à l'heure UTC.");
        }

        CheckTexts(context, identity.TimeServers, Root + ".timeServers", Server(), "NTL-LSYS-106", "Serveur de temps");
        CheckAccounts(context, identity);
        CheckGroups(context, identity);
        CheckKeys(context, identity.RootSshKeys, Root + ".rootSshKeys");
        for (var i = 0; i < identity.RemoveAccounts.Count; i++)
        {
            if (identity.RemoveAccounts[i] == "root")
            {
                context.Warn("NTL-LSYS-118", PresetPath.Index(Root + ".removeAccounts", i), "Sans le compte root, le système ne démarre plus.");
            }
        }

        if (identity.Accounts.Count > 0 && !HasAdministrator(context, identity))
        {
            context.Warn("NTL-LSYS-119", Root + (identity.LockRoot == true ? ".lockRoot" : ".accounts"), "Root verrouillé et aucun compte administrateur : personne n'administrera le poste.");
        }

        if (identity.LockRoot == false && (identity.RootPassword is null || identity.RootPassword.IsEmpty))
        {
            context.Warn("NTL-LSYS-120", Root + ".lockRoot", "Root ouvert sans mot de passe donné : sans effet si l'image n'en a pas.");
        }

        for (var i = 0; i < identity.SudoRules.Count; i++)
        {
            // Directives, commentaires et suites de ligne mis à part, une règle ou un alias contient toujours « = » ; visudo juge du reste.
            var rule = identity.SudoRules[i].Trim();
            if (rule.Length > 0 && rule[0] is not ('#' or '@') && !rule.StartsWith("Defaults", StringComparison.Ordinal) && !rule.Contains('=', StringComparison.Ordinal)
                && (i == 0 || !identity.SudoRules[i - 1].EndsWith('\\')))
            {
                context.Warn("NTL-LSYS-121", PresetPath.Index(Root + ".sudoRules", i), $"Règle sudo « {rule} » : visudo la refusera (exemple : %support ALL=(ALL) ALL).");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var identity = context.Options.Identity;
        List<string> languages = [.. new[] { identity.Language }.Concat(identity.Locales).OfType<string>().Where(l => l.Length > 0).Distinct(StringComparer.Ordinal)];
        if (languages.Count > 0 && identity.LanguagePacks)
        {
            yield return new LinuxStep
            {
                Name = "language-packs",
                Title = "Traductions",
                Phase = PlanPhase.EnableFeatures,
                Stage = LinuxStage.Install,
                Lines = languages,
                Body = "ntl_identity_language_packs \"$@\"",
                Arguments = languages,
                NeedsNetwork = true,
                ContinueOnError = true,
            };
        }

        foreach (var step in Region(context, identity, languages).Concat(Accounts(context, identity)))
        {
            yield return step;
        }
    }

    /// <summary>L'installeur de l'image réécrit le nom, la langue, le clavier et l'heure du système copié.</summary>
    internal static bool IsRewritten(LinuxPlanContext context) =>
        context.Image.HasRoot && context.Image.Installer != LinuxInstaller.None && context.Target.Kind == LinuxTargetKind.Installed;

    /// <summary>Moments où refaire ce que l'installeur réécrit.</summary>
    /// <remarks>Sans les réponses de NTLike, cloud-init pose encore au premier démarrage la langue et l'heure choisies dans l'installeur.</remarks>
    internal static IEnumerable<LinuxMoment> Moments(LinuxPlanContext context) => !IsRewritten(context)
        ? [LinuxMoment.Image]
        : Install.LinuxAnswers.AreAllWritten(context.Image, context.Options)
            ? [LinuxMoment.Image, LinuxMoment.Install]
            : [LinuxMoment.Image, LinuxMoment.Install, LinuxMoment.FirstBoot];

    private static IEnumerable<LinuxStep> Region(LinuxPlanContext context, LinuxIdentityOptions identity, List<string> languages)
    {
        var body = new List<string>();
        var lines = new List<string>();
        var name = identity.HostName?.Trim();

        // Une installation du menu peut avoir son propre nom : l'étape le choisit alors sur le poste.
        var hasOwn = context.Options.Install.Enabled && context.Options.Install.Profiles.Any(p => !string.IsNullOrWhiteSpace(p.HostName));
        if (name is { Length: > 0 } && !LinuxAccounts.HasToken(name))
        {
            body.Add((hasOwn || Deployment.Network.LinuxNetworkModule.GivesName(context) ? "ntl_identity_host_token " : "ntl_identity_host ") + LinuxShell.Quote(name));
            lines.Add("Nom : " + name);
        }

        if (languages.Count > 0)
        {
            // Sans langue du système, la première place reste vide : les langues sont seulement ajoutées.
            body.Add("ntl_identity_language " + Join(identity.Language is { Length: > 0 } ? languages : ["", .. languages]));
            lines.Add((languages.Count == 1 ? "Langue : " : "Langues : ") + string.Join(", ", languages));
        }

        if (identity.KeyboardLayout is { Length: > 0 } || identity.KeyboardOptions is { Length: > 0 })
        {
            body.Add($"ntl_identity_keyboard {LinuxShell.Quote(identity.KeyboardLayout)} {LinuxShell.Quote(identity.KeyboardVariant)} {LinuxShell.Quote(identity.KeyboardOptions)}");
            lines.Add("Clavier : " + string.Join(' ', new[] { identity.KeyboardLayout, identity.KeyboardVariant, identity.KeyboardOptions }.Where(t => !string.IsNullOrEmpty(t))));
        }

        if (identity.TimeZone is { Length: > 0 } zone)
        {
            body.Add("ntl_identity_time_zone " + Join(LinuxTimeZoneNames.NamesOf(zone)));
            lines.Add("Fuseau horaire : " + zone);
        }

        if (identity.TimeServers.Count > 0)
        {
            body.Add("ntl_identity_time_servers " + Join(identity.TimeServers));
            lines.Add("Serveurs de temps : " + string.Join(", ", identity.TimeServers));
        }

        var isOwnOnly = hasOwn && (string.IsNullOrEmpty(name) || LinuxAccounts.HasToken(name));
        foreach (var moment in Moments(context))
        {
            // Rien à choisir dans une image qui n'est pas encore installée.
            List<string> all = [.. body];
            if (isOwnOnly && (moment != LinuxMoment.Image || !context.Image.HasRoot))
            {
                all.Insert(0, "ntl_identity_host_token ''");
            }

            if (all.Count > 0)
            {
                yield return Step("region", "Nom, langue et heure", moment, moment == LinuxMoment.FirstBoot ? ["ntl_identity_after_cloud_init", .. all] : all, lines);
            }
        }

        if (LinuxAccounts.HasToken(name))
        {
            yield return new LinuxStep
            {
                Name = "host-name",
                Title = "Nom de l'ordinateur",
                Phase = PlanPhase.PostSetup,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Start,
                Lines = [name!],
                Body = "ntl_identity_host_token " + LinuxShell.Quote(name),
            };
        }
    }

    private static IEnumerable<LinuxStep> Accounts(LinuxPlanContext context, LinuxIdentityOptions identity)
    {
        // Le compte de l'installeur n'existe qu'à la fin de l'installation ; les autres sont dans l'image, où les fichiers ajoutés
        // peuvent déjà leur appartenir.
        var installer = context.Image.HasRoot && context.Target.Kind == LinuxTargetKind.Installed
            ? LinuxAccounts.OfInstaller(context.Image, context.Options)
            : null;
        var body = new List<string>();
        var lines = new List<string>();
        var secrets = new Dictionary<string, string>();
        if (identity.RemoveAccounts.Count > 0)
        {
            body.Add("ntl_identity_remove " + Join(identity.RemoveAccounts));
            lines.AddRange(identity.RemoveAccounts.Select(n => "Retirer " + n));
        }

        if (identity.RemoveGroups.Count > 0)
        {
            body.Add("ntl_identity_remove_groups " + Join(identity.RemoveGroups));
            lines.AddRange(identity.RemoveGroups.Select(n => "Retirer le groupe " + n));
        }

        foreach (var group in identity.Groups)
        {
            body.Add($"ntl_identity_group {LinuxShell.Quote(group.Name)} {LinuxShell.Quote(Number(group.Gid))}");
            lines.Add("Groupe " + group.Name);
        }

        AddAccounts(identity.Accounts.Where(a => !ReferenceEquals(a, installer)));
        foreach (var group in identity.Groups)
        {
            if (group.Members.Where(m => m != installer?.Name).ToList() is { Count: > 0 } members)
            {
                body.Add($"ntl_identity_members {LinuxShell.Quote(group.Name)} {Join(members)}");
            }
        }

        if (LinuxAccounts.PasswordHash(context, identity.RootPassword, LinuxAccounts.Purpose("root"), Root + ".rootPassword") is { } root)
        {
            secrets["ROOT"] = root;
            body.Add("ntl_identity_password root \"$ROOT\"");
            lines.Add("Mot de passe de root");
        }

        if (identity.RootSshKeys.Count > 0)
        {
            body.Add("ntl_identity_keys root " + Join(identity.RootSshKeys));
            lines.Add("Clés SSH de root");
        }

        if (identity.LockRoot is { } locked)
        {
            body.Add("ntl_identity_root " + (locked ? "lock" : "unlock"));
            lines.Add(locked ? "Root verrouillé" : "Root ouvert");
        }

        if (identity.SudoRules.Count > 0)
        {
            body.Add("ntl_identity_sudo ntlike-2-rules " + LinuxShell.Quote(string.Concat(identity.SudoRules.Select(r => r.ReplaceLineEndings("\n") + "\n"))));
            lines.AddRange(identity.SudoRules.Select(r => "sudo : " + r));
        }

        List<string> variables = [.. Variables(context, identity)];
        if (body.Count > 0)
        {
            yield return Step("accounts", "Comptes", LinuxMoment.Image, [.. variables, .. body], lines, secrets);
        }

        if (identity.Accounts.Where(a => !a.System && !ReferenceEquals(a, installer) && a.Name.Length > 0).Select(a => a.Name).ToList() is { Count: > 0 } created)
        {
            yield return new LinuxStep
            {
                Name = "accounts-files",
                Title = "Dossiers personnels",
                Stage = LinuxStage.Deployment,
                Lines = created,
                Body = "ntl_identity_skeleton \"$@\"",
                Arguments = created,
            };
        }

        if (Pictures(context, identity.Accounts.Where(a => !ReferenceEquals(a, installer)), LinuxMoment.Image) is { } pictures)
        {
            yield return pictures;
        }

        if (installer is not null)
        {
            (body, lines, secrets) = ([.. variables], [], []);
            AddAccounts([installer]);
            if (!installer.Administrator && !installer.PasswordlessSudo)
            {
                body.Add($"ntl_identity_plain {LinuxShell.Quote(installer.Name)} {Join(installer.Groups)}".TrimEnd());
            }

            foreach (var group in identity.Groups.Where(g => g.Members.Contains(installer.Name, StringComparer.Ordinal)))
            {
                body.Add($"ntl_identity_members {LinuxShell.Quote(group.Name)} {LinuxShell.Quote(installer.Name)}");
            }

            yield return Step("accounts", "Compte de l'installation", LinuxMoment.Install, body, lines, secrets);
            if (Pictures(context, [installer], LinuxMoment.Install) is { } picture)
            {
                yield return picture;
            }
        }

        void AddAccounts(IEnumerable<LinuxAccount> accounts)
        {
            foreach (var account in accounts)
            {
                var index = identity.Accounts.IndexOf(account);
                var name = LinuxShell.Quote(account.Name);
                body.Add($"ntl_identity_account {name} {LinuxShell.Quote(Number(account.Uid))} {LinuxShell.Quote(account.Home)} {LinuxShell.Quote(account.Shell)} {LinuxShell.Quote(account.FullName)}" + (account.System ? " system" : string.Empty));
                lines.Add((account.System ? "Compte de service " : account.Administrator || account.PasswordlessSudo ? "Administrateur " : "Compte ") + account.Name);
                if (LinuxAccounts.PasswordHash(context, account.Password, LinuxAccounts.Purpose(account.Name), PresetPath.Index(Root + ".accounts", index) + ".password") is { } hash)
                {
                    var variable = "PASSWORD_" + Number(index);
                    secrets[variable] = hash;
                    body.Add($"ntl_identity_password {name} \"${variable}\"");
                }

                if (account.Administrator || account.PasswordlessSudo)
                {
                    body.Add("ntl_identity_admin " + name);
                }

                if (account.PasswordlessSudo)
                {
                    body.Add("ntl_identity_passwordless " + name);
                }

                if (account.Groups.Count > 0)
                {
                    body.Add($"ntl_identity_member {name} {Join(account.Groups)}");
                }

                if (account.SshKeys.Count > 0)
                {
                    body.Add($"ntl_identity_keys {name} {Join(account.SshKeys)}");
                }

                if (account.ChangePassword)
                {
                    body.Add("chage -d 0 -- " + name);
                }
            }
        }
    }

    /// <summary>Images propres à ces comptes, après les dossiers personnels ; null s'ils n'en ont pas.</summary>
    private static LinuxStep? Pictures(LinuxPlanContext context, IEnumerable<LinuxAccount> accounts, LinuxMoment moment)
    {
        var body = new List<string>();
        var lines = new List<string>();
        var inputs = new List<LinuxInput>();
        foreach (var account in accounts.Where(a => a.Name.Length > 0))
        {
            var index = context.Options.Identity.Accounts.IndexOf(account);
            if (!string.IsNullOrWhiteSpace(account.Picture))
            {
                var picture = LinuxDesktopModule.UserPicture(context, account.Picture, "face-" + Number(index + 1), PresetPath.Index(Root + ".accounts", index) + ".picture", inputs);
                body.Add($"if ntl_desktop_face {LinuxShell.Quote(picture)} \"$folder/face\"; then ntl_desktop_face_user \"$folder/face\" {LinuxShell.Quote(account.Name)}; fi");
                lines.Add($"{account.Name} : {account.Picture}");
            }
            else if (moment == LinuxMoment.Install && !string.IsNullOrWhiteSpace(context.Options.Desktop.UserPicture))
            {
                // Un installeur peut avoir déjà écrit les réglages de son compte.
                body.Add($"if [ -f \"$NTL_FACE\" ]; then ntl_desktop_face_user \"$NTL_FACE\" {LinuxShell.Quote(account.Name)}; fi");
                lines.Add($"{account.Name} : image commune");
            }
        }

        return body.Count == 0
            ? null
            : new LinuxStep
            {
                Name = "accounts-pictures",
                Title = "Images des comptes",
                Phase = moment == LinuxMoment.Image ? PlanPhase.Settings : PlanPhase.PostSetup,
                Moment = moment,
                Stage = LinuxStage.Deployment,
                Lines = lines,
                Inputs = inputs,
                Body = string.Join('\n', ["folder=$(mktemp -d)", .. body, "rm -rf -- \"$folder\""]),
            };
    }

    /// <summary>Ce que les fonctions des comptes doivent savoir du preset : numéros qu'il donne, sudo qu'il retire.</summary>
    private static IEnumerable<string> Variables(LinuxPlanContext context, LinuxIdentityOptions identity)
    {
        if (identity.Accounts.Any(a => a is { Uid: null, System: false }) && identity.Accounts.Select(a => a.Uid).OfType<int>().ToList() is { Count: > 0 } numbers)
        {
            yield return "NTL_IDENTITY_NUMBERS=" + LinuxShell.Quote(string.Join(' ', numbers.Select(n => Number(n))));
        }

        if (LinuxRemovalRequest.Of(context.Options, context.Image.Family, context.Image.Distribution, context.Image.Architecture).Names("sudo"))
        {
            yield return "NTL_IDENTITY_SUDO=1";
        }
    }

    private static LinuxStep Step(string name, string title, LinuxMoment moment, List<string> body, List<string> lines, Dictionary<string, string>? secrets = null) => new()
    {
        Name = name,
        Title = title,
        Phase = moment == LinuxMoment.Image ? PlanPhase.Settings : PlanPhase.PostSetup,
        Moment = moment,
        Stage = LinuxStage.Identity,
        Lines = lines,
        Body = string.Join('\n', body),
        Secrets = secrets ?? [],
    };

    private static string Join(IEnumerable<string> values) => string.Join(' ', values.Select(LinuxShell.Quote));

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>
    /// Quelqu'un pourra administrer le poste. Sans réponse sur root, seules les installations dont NTLike écrit les réponses le verrouillent.
    /// </summary>
    private static bool HasAdministrator(LinuxCheckContext context, LinuxIdentityOptions identity)
    {
        var install = context.Options.Install;
        var isRootClosed = identity.LockRoot == true
            || (identity.LockRoot is null && identity.RootPassword is null or { IsEmpty: true } && context.Image is { } image && LinuxAnswers.AreWritten(image, context.Options)
                && !LinuxAnswers.IsAskedLater(image, install) && !LinuxAnswers.IsAccountAsked(install));
        return !isRootClosed || identity.RootSshKeys.Count > 0 || identity.SudoRules.Any(r => r.Contains('=', StringComparison.Ordinal))
            || identity.Accounts.Any(a => LinuxAccounts.IsAdministrator(a) || LinuxAccounts.IsNamedAdministrator(a, context.Image))
            || identity.Groups.Any(g => LinuxAccounts.IsAdministratorGroup(g.Name) && g.Members.Count > 0)
            || (context.Options.Domain.Enabled && context.Options.Domain.Administrators.Count > 0);
    }

    private static void CheckAccounts(LinuxCheckContext context, LinuxIdentityOptions identity)
    {
        var installer = context.Image is { } image ? LinuxAccounts.OfInstaller(image, context.Options) : null;
        for (var i = 0; i < identity.Accounts.Count; i++)
        {
            var account = identity.Accounts[i];
            var path = PresetPath.Index(Root + ".accounts", i);
            CheckName(context, account.Name, path + ".name", "Compte");
            if (identity.Accounts.Take(i).Any(a => a.Name == account.Name))
            {
                context.Warn("NTL-LSYS-109", path + ".name", $"Compte « {account.Name} » en double : le second complète le premier.");
            }

            CheckNumber(context, account.Uid, path + ".uid");
            if (account.Uid is { } uid && identity.Accounts.Take(i).Any(a => a.Uid == uid))
            {
                context.Error("NTL-LSYS-111", path + ".uid", $"Numéro {uid} donné à deux comptes.");
            }

            foreach (var (value, name) in new[] { (account.Shell, "shell"), (account.Home, "home") })
            {
                if (value is { Length: > 0 } && (LinuxPath.Problem(value) is not null || value.Contains(':', StringComparison.Ordinal)))
                {
                    context.Error("NTL-LSYS-112", $"{path}.{name}", $"Chemin « {value} » impossible.");
                }
            }

            if (account.FullName?.AsSpan().IndexOfAny(":\n\r") >= 0)
            {
                context.Error("NTL-LSYS-113", path + ".fullName", "Nom affiché impossible : ni « : » ni retour à la ligne.");
            }

            LinuxDesktopModule.CheckUserPicture(context, account.Picture, path + ".picture", "NTL-LSYS-123");
            if (account is { System: true, Picture.Length: > 0 })
            {
                context.Warn("NTL-LSYS-124", path + ".picture", $"« {account.Name} » est un compte de service : aucun écran ne montrera son image.");
            }

            var empty = account.Password is null || account.Password.IsEmpty;
            if (empty && account.ChangePassword)
            {
                context.Warn("NTL-LSYS-115", path + ".changePassword", $"« {account.Name} » n'a pas de mot de passe à changer.");
            }
            else if (empty && ReferenceEquals(account, installer))
            {
                context.Warn("NTL-LSYS-114", path + ".password", $"« {account.Name} » sans mot de passe : l'installeur peut le refuser.");
            }
            else if (empty && account is { System: false, SshKeys.Count: 0 } && account.Name != "root")
            {
                context.Warn("NTL-LSYS-114", path + ".password", $"« {account.Name} » n'a ni mot de passe ni clé SSH : il n'ouvrira aucune session.");
            }

            if (LinuxAccounts.IsNamedAdministrator(account, context.Image) && !LinuxAccounts.IsAdministrator(account))
            {
                context.Warn("NTL-LSYS-122", path + ".name", $"« {account.Name} » est aussi un groupe d'administrateurs : ce compte en aura les droits.");
            }

            for (var g = 0; g < account.Groups.Count; g++)
            {
                CheckName(context, account.Groups[g], PresetPath.Index(path + ".groups", g), "Groupe");
            }

            CheckKeys(context, account.SshKeys, path + ".sshKeys");
        }
    }

    private static void CheckGroups(LinuxCheckContext context, LinuxIdentityOptions identity)
    {
        for (var i = 0; i < identity.Groups.Count; i++)
        {
            var path = PresetPath.Index(Root + ".groups", i);
            CheckName(context, identity.Groups[i].Name, path + ".name", "Groupe");
            CheckNumber(context, identity.Groups[i].Gid, path + ".gid");
        }

        foreach (var (names, property) in new[] { (identity.RemoveAccounts, "removeAccounts"), (identity.RemoveGroups, "removeGroups") })
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (!AccountName().IsMatch(names[i] ?? string.Empty))
                {
                    context.Error("NTL-LSYS-107", PresetPath.Index($"{Root}.{property}", i), $"Nom « {names[i]} » impossible.");
                }
            }
        }
    }

    private static void CheckName(LinuxCheckContext context, string? name, string path, string kind)
    {
        if (!AccountName().IsMatch(name ?? string.Empty))
        {
            context.Error("NTL-LSYS-107", path, string.IsNullOrEmpty(name) ? $"{kind} sans nom." : $"{kind} « {name} » : nom impossible.");
        }
        else if (!PortableName().IsMatch(name!))
        {
            context.Warn("NTL-LSYS-108", path, $"{kind} « {name} » : certaines distributions n'acceptent que des minuscules.");
        }
    }

    private static void CheckNumber(LinuxCheckContext context, int? value, string path)
    {
        if (value is < 0)
        {
            context.Error("NTL-LSYS-110", path, $"Numéro {value} impossible.");
        }
    }

    private static void CheckKeys(LinuxCheckContext context, List<string> keys, string path)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i] ?? string.Empty;
            if (key.Contains('\n', StringComparison.Ordinal) || key.Contains("PRIVATE KEY", StringComparison.Ordinal))
            {
                context.Error("NTL-LSYS-116", PresetPath.Index(path, i), key.Contains("PRIVATE KEY", StringComparison.Ordinal) ? "Clé privée : donner la clé publique (fichier .pub)." : "Une clé SSH tient sur une seule ligne.");
            }
            else if (!SshKey().IsMatch(key))
            {
                context.Warn("NTL-LSYS-117", PresetPath.Index(path, i), "Clé SSH d'une forme inconnue.");
            }
        }
    }

    private static void CheckTexts(LinuxCheckContext context, List<string> values, string path, Regex pattern, string code, string kind)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (!pattern.IsMatch(values[i] ?? string.Empty))
            {
                context.Error(code, PresetPath.Index(path, i), $"{kind} « {values[i]} » impossible.");
            }
        }
    }

    private static void CheckText(LinuxCheckContext context, string? value, string path, Regex pattern, string code, string kind)
    {
        if (value is { Length: > 0 } && !pattern.IsMatch(value))
        {
            context.Error(code, path, $"{kind} « {value} » impossible.");
        }
    }
}
