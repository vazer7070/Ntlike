using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Desktop;

/// <summary>Bureau (<c>linux.desktop</c>).</summary>
public sealed partial class LinuxDesktopModule : LinuxModule
{
    private static readonly string[] ImageFolders = ["usr", "opt", "srv", "var", "etc"];

    /// <summary>Environnements dont NTLike connaît les paquets, les sessions et les réglages.</summary>
    public static IReadOnlyList<(string Id, string Name)> Environments { get; } =
        [("gnome", "GNOME"), ("kde", "KDE Plasma"), ("xfce", "Xfce"), ("cinnamon", "Cinnamon"), ("mate", "MATE"), ("lxqt", "LXQt"), ("budgie", "Budgie")];

    public override string Section => "desktop";

    [GeneratedRegex("^@?[A-Za-z0-9][A-Za-z0-9.+_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    [GeneratedRegex(@"^[a-z_][a-z0-9_.-]*\$?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Account();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+-]*(\\.desktop)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Application();

    [GeneratedRegex("^[A-Za-z0-9*!#$&^_.+-]+/[A-Za-z0-9*!#$&^_.+-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex MimeType();

    [GeneratedRegex("^(/[^/\\p{C}\\[\\]]+)*/(?! )[^/\\p{C}=\\[\\]]+(?<! )$", RegexOptions.CultureInvariant)]
    private static partial Regex DconfKey();

    /// <summary>Chemin d'un élément de l'image, et non d'un fichier de l'ordinateur.</summary>
    public static bool IsInImage(string? path) => path is ['/', ..] && ImageFolders.Contains(path.Split('/')[1], StringComparer.Ordinal);

    /// <summary>Extension d'une image de fond, diaporama <c>.xml</c> de GNOME compris.</summary>
    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".svg" or ".jxl" or ".avif" or ".bmp" or ".xml";

    /// <summary>Nom complet d'une application : <c>firefox</c> et <c>firefox.desktop</c> sont la même.</summary>
    public static string ApplicationId(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.EndsWith(".desktop", StringComparison.Ordinal) ? name : name + ".desktop";
    }

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var desktop = options.Desktop;
        var hasLook = desktop.Wallpaper ?? desktop.LockScreen ?? desktop.LoginScreen ?? desktop.UserPicture ?? desktop.Theme ?? desktop.IconTheme ?? desktop.Dark?.ToString();
        return
        [
            .. desktop.Environment is { Length: > 0 } environment ? new[] { "bureau " + DisplayName(environment) } : [],
            .. LinuxModules.Count(desktop.RemoveEnvironments.Count, "bureau retiré", "bureaux retirés"),
            .. desktop.AutoLogin is { Length: > 0 } ? new[] { "session automatique" } : [],
            .. string.IsNullOrEmpty(hasLook) ? [] : new[] { "apparence" },
            .. desktop.Favorites is { } favorites ? LinuxModules.Count(favorites.Count, "application épinglée", "applications épinglées") : [],
            .. LinuxModules.Count(desktop.DefaultApplications.Count, "application par défaut", "applications par défaut"),
            .. LinuxModules.Count(desktop.Shortcuts.Count, "raccourci", "raccourcis"),
            .. LinuxModules.Count(desktop.RemoveAutostart.Count, "programme de session arrêté", "programmes de session arrêtés"),
            .. LinuxModules.Count(desktop.Fonts.Count, "police", "polices"),
            .. LinuxModules.Count(desktop.Dconf.Count, "clé dconf", "clés dconf"),
        ];
    }

    /// <summary>Nom affiché d'un environnement ; un paquet garde le sien.</summary>
    public static string DisplayName(string environment) => Environments.FirstOrDefault(e => e.Id == environment).Name ?? environment;

    public override void Check(LinuxCheckContext context)
    {
        const string root = "linux.desktop.";
        var options = context.Options.Desktop;
        if (options.Environment is { } environment && !environment.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(n => Name().IsMatch(n)))
        {
            context.Error("NTL-LDSK-101", root + "environment", $"Environnement « {environment} » impossible.", "Un environnement connu ou un paquet des dépôts.");
        }

        for (var i = 0; i < options.RemoveEnvironments.Count; i++)
        {
            var path = PresetPath.Index(root + "removeEnvironments", i);
            if (!Name().IsMatch(options.RemoveEnvironments[i]))
            {
                context.Error("NTL-LDSK-101", path, $"Environnement « {options.RemoveEnvironments[i]} » impossible.");
            }
            else if (options.RemoveEnvironments[i] == options.Environment)
            {
                context.Warn("NTL-LDSK-102", path, $"{DisplayName(options.Environment)} est installé et retiré : il reste.");
            }
        }

        if (options.Session is { } session && !Name().IsMatch(session))
        {
            context.Error("NTL-LDSK-103", root + "session", $"Session « {session} » impossible.", "Nom d'un fichier de /usr/share/wayland-sessions ou xsessions, sans extension.");
        }

        if (options.AutoLogin is { } account)
        {
            if (!Account().IsMatch(account))
            {
                context.Error("NTL-LDSK-104", root + "autoLogin", $"Compte « {account} » impossible.");
            }
            else if (context.Options.Identity.RemoveAccounts.Contains(account, StringComparer.Ordinal))
            {
                context.Warn("NTL-LDSK-105", root + "autoLogin", $"Le compte « {account} » est retiré par le preset.");
            }
        }

        CheckImage(context, options.Wallpaper, root + "wallpaper");
        CheckImage(context, options.LockScreen, root + "lockScreen");
        CheckImage(context, options.LoginScreen, root + "loginScreen");
        CheckUserPicture(context, options.UserPicture, root + "userPicture", "NTL-LDSK-117");
        foreach (var (theme, property) in new[] { (options.Theme, "theme"), (options.IconTheme, "iconTheme") })
        {
            if (theme is not null && (string.IsNullOrWhiteSpace(theme) || theme.AsSpan().ContainsAny("/\\\"'\n\r")))
            {
                context.Error("NTL-LDSK-107", root + property, $"Thème « {theme} » impossible.", "Nom de son dossier (Yaru-dark, Papirus).");
            }
        }

        for (var i = 0; i < (options.Favorites?.Count ?? 0); i++)
        {
            CheckApplication(context, options.Favorites![i], PresetPath.Index(root + "favorites", i));
        }

        for (var i = 0; i < options.DefaultApplications.Count; i++)
        {
            var path = PresetPath.Index(root + "defaultApplications", i);
            if (!MimeType().IsMatch(options.DefaultApplications[i].Type))
            {
                context.Error("NTL-LDSK-109", path + ".type", $"Type « {options.DefaultApplications[i].Type} » incorrect.", "application/pdf, image/png, x-scheme-handler/https…");
            }

            CheckApplication(context, options.DefaultApplications[i].Application, path + ".application");
        }

        CheckShortcuts(context, options);
        CheckAutostart(context, options);
        for (var i = 0; i < options.Fonts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(options.Fonts[i]))
            {
                context.Error("NTL-LDSK-112", PresetPath.Index(root + "fonts", i), "Police non indiquée.");
            }
        }

        CheckDconf(context, options);
        if (options.Environment is null && context.Image?.Edition == "server" && HasSettings(options))
        {
            context.Warn("NTL-LDSK-116", root + "environment", "Cette image n'a pas de bureau.", "Les réglages du bureau attendent un environnement : choisissez celui à installer.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Desktop;
        var isLive = context.Target.Kind == LinuxTargetKind.Live;
        // La session live garde son environnement et son compte : le programme d'installation en dépend.
        if (!isLive && Environment(options) is { } environment)
        {
            yield return environment;
        }

        var inputs = new List<LinuxInput>();
        var body = new List<string>();
        var lines = new List<string>();
        Look(context, options, body, inputs, lines);
        if (options.Favorites is { } favorites)
        {
            body.Add(Call("ntl_desktop_favorites", favorites.Select(ApplicationId)));
            lines.Add(favorites.Count == 0 ? "Aucune application épinglée" : "Épingler " + string.Join(", ", favorites));
        }

        if (options.DefaultApplications.Count > 0)
        {
            body.Add(Call("ntl_desktop_defaults", options.DefaultApplications.SelectMany(a => new[] { a.Type, ApplicationId(a.Application) })));
            lines.AddRange(options.DefaultApplications.Select(a => $"Ouvrir {a.Type} avec {a.Application}"));
        }

        if (options.Fonts.Count > 0)
        {
            var fonts = options.Fonts.Select((f, i) => (Input: Input(context, Number("desktop-font", i), f, PresetPath.Index("linux.desktop.fonts", i)), File: f)).ToList();
            inputs.AddRange(fonts.Select(f => f.Input));
            body.Add(Call("ntl_desktop_fonts", fonts.SelectMany(f => new[] { f.Input.Name, FileName(f.File) })));
            lines.AddRange(options.Fonts.Select(f => "Police " + f));
        }

        if (!isLive)
        {
            Login(context, options, body, lines);
        }

        if (options.SkipWelcome)
        {
            // Sans compte créé d'avance, l'assistant de GDM est ce qui crée le premier.
            var hasAccount = context.Options.Identity.Accounts.Any(a => !a.System) || context.Options.Install is { Enabled: true, Unattended: true };
            body.Add("ntl_desktop_welcome" + (hasAccount ? " comptes" : string.Empty));
            lines.Add("Passer l'assistant de première session");
        }

        // En dernier : une clé donnée par l'utilisateur l'emporte sur celles que les autres réglages posent.
        body.AddRange(options.Dconf.Select(d => Call(d.LoginScreen ? "ntl_desktop_greeter_set" : "ntl_desktop_dconf_set", [d.Key, d.Value.Trim(), .. d.Locked ? new[] { "verrou" } : []])));
        lines.AddRange(options.Dconf.Select(d => $"{d.Key} = {d.Value}{(d.Locked ? " (verrouillée)" : string.Empty)}"));
        if (body.Count > 0)
        {
            body.Add("ntl_desktop_finish");
            yield return new LinuxStep
            {
                Name = "desktop",
                Title = "Bureau",
                Phase = PlanPhase.Settings,
                Stage = LinuxStage.Desktop,
                Body = string.Join('\n', body),
                Lines = lines,
                Inputs = inputs,
            };
        }

        if (options.RemoveAutostart.Count > 0)
        {
            // Après les logiciels et les scripts, qui en ajoutent.
            yield return new LinuxStep
            {
                Name = "desktop-autostart",
                Title = "Programmes de session",
                Phase = PlanPhase.Settings,
                Stage = LinuxStage.Deployment,
                Body = "ntl_desktop_autostart_stop \"$@\"",
                Arguments = options.RemoveAutostart.Select(ApplicationId).ToList(),
                Lines = options.RemoveAutostart.Select(n => "Ne plus lancer " + n).ToList(),
            };
        }

        if (options.Shortcuts.Count > 0)
        {
            yield return Shortcuts(context, options);
        }
    }

    private static LinuxStep? Environment(LinuxDesktopOptions options)
    {
        var removed = options.RemoveEnvironments.Where(e => e != options.Environment).ToList();
        var body = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.Environment))
        {
            body.Add(Call("ntl_desktop_install", [options.Environment]));
        }

        if (removed.Count > 0)
        {
            body.Add(Call("ntl_desktop_remove", removed));
        }

        return body.Count == 0
            ? null
            : new LinuxStep
            {
                Name = "desktop-environment",
                Title = "Environnement de bureau",
                Phase = PlanPhase.EnableFeatures,
                Stage = LinuxStage.Install,
                Body = string.Join('\n', body),
                Lines = [.. string.IsNullOrWhiteSpace(options.Environment) ? [] : new[] { "Installer " + DisplayName(options.Environment) }, .. removed.Select(e => "Retirer " + DisplayName(e))],
                NeedsNetwork = !string.IsNullOrWhiteSpace(options.Environment),
                IsLongRunning = true,
            };
    }

    private static void Look(LinuxPlanContext context, LinuxDesktopOptions options, List<string> body, List<LinuxInput> inputs, List<string> lines)
    {
        foreach (var (image, function, name, property, label) in new[]
        {
            (options.Wallpaper, "ntl_desktop_wallpaper", "desktop-wallpaper", "wallpaper", "Fond d'écran"),
            (options.LockScreen, "ntl_desktop_lock", "desktop-lock", "lockScreen", "Écran de verrouillage"),
            (options.LoginScreen, "ntl_desktop_login", "desktop-login", "loginScreen", "Écran de connexion"),
        })
        {
            if (string.IsNullOrWhiteSpace(image))
            {
                continue;
            }

            if (IsInImage(image))
            {
                body.Add($"ntl_desktop_image {LinuxShell.Quote(image)}");
            }
            else
            {
                inputs.Add(Input(context, name, image, "linux.desktop." + property));
                body.Add($"ntl_desktop_image {name} {LinuxShell.Quote(property + "-" + FileName(image))}");
            }

            body.Add(function + " \"$NTL_IMAGE\"");
            lines.Add($"{label} : {image}");
        }

        if (!string.IsNullOrWhiteSpace(options.UserPicture))
        {
            body.Add("ntl_desktop_face_all " + LinuxShell.Quote(UserPicture(context, options.UserPicture, "desktop-face", "linux.desktop.userPicture", inputs)));
            lines.Add("Image des comptes : " + options.UserPicture);
        }

        if (options.Dark is not null || !string.IsNullOrWhiteSpace(options.Theme) || !string.IsNullOrWhiteSpace(options.IconTheme))
        {
            body.Add(Call("ntl_desktop_look", [options.Dark switch { true => "sombre", false => "clair", _ => "-" }, OrDash(options.Theme), OrDash(options.IconTheme)]));
            lines.AddRange(options.Dark is { } dark ? [dark ? "Apparence sombre" : "Apparence claire"] : []);
            lines.AddRange(string.IsNullOrWhiteSpace(options.Theme) ? [] : ["Thème : " + options.Theme]);
            lines.AddRange(string.IsNullOrWhiteSpace(options.IconTheme) ? [] : ["Icônes : " + options.IconTheme]);
        }
    }

    /// <summary>Image d'un compte, vue par les étapes : chemin dans le système, ou entrée ajoutée à <paramref name="inputs"/>.</summary>
    internal static string UserPicture(LinuxPlanContext context, string picture, string name, string property, List<LinuxInput> inputs)
    {
        if (IsInImage(picture))
        {
            return picture;
        }

        // L'extension aide les outils qui réduisent l'image.
        var input = Input(context, name + Path.GetExtension(FileName(picture)).ToLowerInvariant(), picture, property);
        inputs.Add(input);
        return input.Name;
    }

    /// <summary>Raccourcis, après les fichiers, les logiciels et les scripts : leur commande dépend de ce qu'est la cible.</summary>
    private static LinuxStep Shortcuts(LinuxPlanContext context, LinuxDesktopOptions options)
    {
        var body = new List<string>();
        var inputs = new List<LinuxInput>();
        var lines = new List<string>();
        // Noms que NTLike prend lui-même dans /etc/xdg/autostart.
        var known = new HashSet<string>(StringComparer.Ordinal) { "ntlike-desktop", "ntlike-first-login" };
        for (var i = 0; i < options.Shortcuts.Count; i++)
        {
            var shortcut = options.Shortcuts[i];
            var icon = shortcut.Icon ?? string.Empty;
            if (IsHostFile(icon))
            {
                var input = Input(context, Number("desktop-icon", i) + Path.GetExtension(FileName(icon)).ToLowerInvariant(), icon, PresetPath.Index("linux.desktop.shortcuts", i) + ".icon");
                inputs.Add(input);
                icon = "entrée:" + input.Name;
            }

            var file = Slug(shortcut.Name);
            for (var n = 2; !known.Add(file); n++)
            {
                file = string.Create(CultureInfo.InvariantCulture, $"{Slug(shortcut.Name)}-{n}");
            }

            body.Add(Call("ntl_desktop_shortcut", [file, shortcut.Name, shortcut.Target.Trim(), icon, shortcut.Terminal ? "true" : "false", shortcut.InMenu ? "1" : string.Empty, shortcut.OnDesktop ? "1" : string.Empty, .. shortcut.AtLogin ? new[] { "1" } : []]));
            lines.Add($"{shortcut.Name} : {shortcut.Target}{(shortcut.AtLogin ? " (à chaque session)" : string.Empty)}");
        }

        body.AddRange(["ntl_desktop_shortcuts_end", "ntl_desktop_finish"]);
        return new LinuxStep
        {
            Name = "desktop-shortcuts",
            Title = "Raccourcis",
            Phase = PlanPhase.Settings,
            Stage = LinuxStage.Deployment,
            Body = string.Join('\n', body),
            Lines = lines,
            Inputs = inputs,
        };
    }

    private static void Login(LinuxPlanContext context, LinuxDesktopOptions options, List<string> body, List<string> lines)
    {
        var environment = Environments.Any(e => e.Id == options.Environment) ? options.Environment : null;
        var session = string.IsNullOrWhiteSpace(options.Session) ? environment : options.Session;
        if (session is not null)
        {
            body.Add(Call("ntl_desktop_session", [session]));
            lines.Add("Session " + DisplayName(session));
        }

        if (!string.IsNullOrWhiteSpace(options.AutoLogin))
        {
            body.Add(Call("ntl_desktop_autologin", [options.AutoLogin, .. session is null ? [] : new[] { session }]));
            lines.Add("Ouvrir la session de " + options.AutoLogin);
        }
    }

    /// <summary>Vrai si une icône est un fichier de l'ordinateur, et non un nom de thème ou un chemin de l'image.</summary>
    public static bool IsHostFile(string icon) => icon.AsSpan().ContainsAny('/', '\\') && !IsInImage(icon);

    private static bool HasSettings(LinuxDesktopOptions options) =>
        options is { Wallpaper: not null } or { LockScreen: not null } or { LoginScreen: not null } or { UserPicture: not null } or { Dark: not null } or { Theme: not null } or { IconTheme: not null } or { Favorites: not null } or { AutoLogin: not null } or { Session: not null };

    private static LinuxInput Input(LinuxPlanContext context, string name, string path, string property)
    {
        var source = context.HostPath(path);
        if (context.IsFirstTarget && HostInputs.IsMissing(context.Common, source))
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDSK-001", $"Introuvable : {source}", property);
        }

        return new LinuxInput(name, source);
    }

    private static string Number(string prefix, int index) => string.Create(CultureInfo.InvariantCulture, $"{prefix}-{index + 1}");

    private static string OrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    private static string FileName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    private static string Slug(string name)
    {
        var slug = string.Concat(name.Normalize(System.Text.NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-')).Trim('-');
        return "ntlike-" + (slug.Length == 0 ? "raccourci" : Regex.Replace(slug, "-+", "-"));
    }

    private static string Call(string function, IEnumerable<string> arguments) => function + string.Concat(arguments.Select(a => " " + LinuxShell.Quote(a)));

    private static void CheckImage(LinuxCheckContext context, string? value, string path)
    {
        if (value is { Length: > 0 } && !IsPicture(FileName(value)))
        {
            context.Warn("NTL-LDSK-106", path, $"« {FileName(value)} » n'a pas l'extension d'une image.", ".jpg, .png, .webp, .svg ou .jxl.");
        }
    }

    /// <summary>Image d'un compte : les écrans de connexion n'ont ni diaporama ni format rare.</summary>
    internal static void CheckUserPicture(LinuxCheckContext context, string? value, string path, string code)
    {
        if (value is { Length: > 0 } && (!IsPicture(FileName(value)) || Path.GetExtension(value).Equals(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            context.Warn(code, path, $"« {FileName(value)} » n'a pas l'extension d'une image.", ".jpg, .png, .webp ou .svg.");
        }
    }

    private static void CheckAutostart(LinuxCheckContext context, LinuxDesktopOptions options)
    {
        for (var i = 0; i < options.RemoveAutostart.Count; i++)
        {
            var path = PresetPath.Index("linux.desktop.removeAutostart", i);
            if (string.IsNullOrWhiteSpace(options.RemoveAutostart[i]) || options.RemoveAutostart[i].AsSpan().ContainsAny("/\\\n\r"))
            {
                context.Error("NTL-LDSK-118", path, $"Programme de session « {options.RemoveAutostart[i]} » impossible.", "Nom de son fichier dans /etc/xdg/autostart (update-notifier.desktop).");
            }
        }
    }

    private static void CheckApplication(LinuxCheckContext context, string value, string path)
    {
        if (!Application().IsMatch(value))
        {
            context.Error("NTL-LDSK-108", path, $"Application « {value} » impossible.", "Nom de son fichier .desktop (org.gnome.Nautilus.desktop).");
        }
    }

    private static void CheckShortcuts(LinuxCheckContext context, LinuxDesktopOptions options)
    {
        for (var i = 0; i < options.Shortcuts.Count; i++)
        {
            var (shortcut, path) = (options.Shortcuts[i], PresetPath.Index("linux.desktop.shortcuts", i));
            if (string.IsNullOrWhiteSpace(shortcut.Name) || shortcut.Name.AsSpan().ContainsAny('\n', '\r'))
            {
                context.Error("NTL-LDSK-110", path + ".name", "Raccourci sans nom.");
            }

            if (string.IsNullOrWhiteSpace(shortcut.Target) || shortcut.Target.Trim().AsSpan().ContainsAny('\n', '\r'))
            {
                context.Error("NTL-LDSK-110", path + ".target", $"Raccourci « {shortcut.Name} » : cible incorrecte.", "Une commande, un dossier ou une adresse, sur une ligne.");
            }

            if (shortcut is { OnDesktop: false, InMenu: false, AtLogin: false })
            {
                context.Warn("NTL-LDSK-111", path, $"Raccourci « {shortcut.Name} » : ni dans le menu, ni sur le bureau, ni à l'ouverture de session.");
            }
        }
    }

    private static void CheckDconf(LinuxCheckContext context, LinuxDesktopOptions options)
    {
        var known = new HashSet<(string, bool)>();
        for (var i = 0; i < options.Dconf.Count; i++)
        {
            var (item, path) = (options.Dconf[i], PresetPath.Index("linux.desktop.dconf", i));
            if (!DconfKey().IsMatch(item.Key))
            {
                context.Error("NTL-LDSK-113", path + ".key", $"Clé dconf « {item.Key} » incorrecte.", "Chemin complet : /org/gnome/desktop/interface/clock-show-seconds");
            }
            else if (!known.Add((item.Key, item.LoginScreen)))
            {
                context.Warn("NTL-LDSK-115", path + ".key", $"Clé dconf « {item.Key} » donnée plusieurs fois : la dernière l'emporte.");
            }

            if (LinuxDconfText.Problem(item.Value) is { } problem)
            {
                context.Error("NTL-LDSK-114", path + ".value", $"Valeur de « {item.Key} » : {problem}.", "Format GVariant : true, 5, 'texte', ['a', 'b'], uint32 5.");
            }
        }
    }
}
