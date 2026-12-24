using Ntlike.Core.Files;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Boot;

/// <summary>Mot de passe et images du démarrage (<c>linux.boot</c>).</summary>
/// <remarks>Les autres réglages du menu sont dans le catalogue (catégorie « Démarrage »), les paramètres du noyau dans <c>linux.kernel</c>.</remarks>
public sealed class LinuxBootModule : LinuxModule
{
    private const string Root = "linux.boot.";
    private const string PasswordPath = Root + "password";
    private const string PasswordName = "Mot de passe du menu de démarrage";
    private static readonly string[] UnreadArchives = [".7z", ".rar", ".deb", ".rpm", ".exe"];

    public override string Section => "boot";

    /// <summary>Vrai si le preset change l'écran de démarrage, que l'initramfs contient.</summary>
    public static bool HasSplash(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !string.IsNullOrWhiteSpace(options.Boot.Logo) || !string.IsNullOrWhiteSpace(options.Boot.SplashTheme);
    }

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (HasPassword(options.Boot))
        {
            yield return "mot de passe du menu de démarrage";
        }

        if (HasMenu(options.Boot) || HasSplash(options))
        {
            yield return "images de démarrage";
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path) => path == PasswordPath ? PasswordName : null;

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var boot = context.Options.Boot;
        CheckPicture(context, boot.Background, "background");
        CheckPicture(context, boot.Logo, "logo");
        CheckTheme(context, boot.MenuTheme, "menuTheme");
        CheckTheme(context, boot.SplashTheme, "splashTheme");
        if (boot.Password is { IsEmpty: true })
        {
            context.Warn("NTL-LBOO-103", PasswordPath, "Mot de passe du menu vide : le menu reste ouvert.");
        }
        else if (HasPassword(boot) && context.Options.Identity.KeyboardLayout is { Length: > 0 } keyboard && !keyboard.Split(',')[0].Trim().Equals("us", StringComparison.OrdinalIgnoreCase))
        {
            context.Info("NTL-LBOO-104", PasswordPath, "Le menu lit le clavier en QWERTY : le mot de passe s'y tape ainsi.", "GRUB démarre avant le système et ne connaît pas sa disposition de clavier.");
        }

        if (!string.IsNullOrWhiteSpace(boot.Background) && !string.IsNullOrWhiteSpace(boot.MenuTheme))
        {
            context.Info("NTL-LBOO-105", Root + "background", "Fond sans effet : le thème a le sien.");
        }

        if (HasMenu(boot) && HidesMenu(context.Image) && !IsApplied(context.Options, "boot.show-menu"))
        {
            context.Info("NTL-LBOO-106", Root + (string.IsNullOrWhiteSpace(boot.MenuTheme) ? "background" : "menuTheme"), "Le menu reste caché s'il n'y a qu'un système.", "Le réglage « Toujours montrer le menu de démarrage » l'affiche.");
        }

        if (HasSplash(context.Options) && IsApplied(context.Options, "boot.no-splash"))
        {
            context.Warn("NTL-LBOO-107", Root + (string.IsNullOrWhiteSpace(boot.Logo) ? "splashTheme" : "logo"), "Écran de démarrage retiré par le réglage « Pas d'image de démarrage ».");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var boot = context.Options.Boot;

        // La session live démarre avec le menu du support et son propre initramfs.
        if (context.Target.Kind == LinuxTargetKind.Live)
        {
            yield break;
        }

        if (HasPassword(boot))
        {
            yield return new LinuxStep
            {
                Name = "boot-password",
                Title = PasswordName,
                Stage = LinuxStage.Settings,
                Body = "ntl_boot_password",
                Lines = ["Demandé pour modifier une entrée ou ouvrir la console"],
                Secrets = new Dictionary<string, string> { ["BOOT_PASSWORD"] = context.Secret(boot.Password, PasswordName, PasswordPath) ?? string.Empty },
            };

            // Chargeur posé par l'installeur de ces distributions : son fichier n'existe pas avant.
            if (context.Image is { HasRoot: true, Family: LinuxFamily.Arch or LinuxFamily.Unknown } or { HasRoot: true, Distribution: "pop" })
            {
                yield return new LinuxStep
                {
                    Name = "boot-editor",
                    Title = "Modification des entrées de systemd-boot",
                    Moment = LinuxMoment.Install,
                    Stage = LinuxStage.Settings,
                    Body = "ntl_boot_editor",
                    NeedsInstaller = true,
                };
            }
        }

        if (HasMenu(boot))
        {
            var isTheme = !string.IsNullOrWhiteSpace(boot.MenuTheme);
            var inputs = new List<LinuxInput>();
            var source = isTheme
                ? Theme(context, inputs, "boot-menu", boot.MenuTheme!, "menuTheme", "theme.txt")
                : Picture(context, inputs, "boot-background", boot.Background!, "background", (1920, 1200), onlyPng: false);
            yield return new LinuxStep
            {
                Name = "boot-menu",
                Title = "Images du menu de démarrage",
                Stage = LinuxStage.Settings,
                Body = $"ntl_boot_menu {(isTheme ? "theme" : "fond")} {LinuxShell.Quote(source)}",
                Lines = [isTheme ? "Thème : " + boot.MenuTheme : "Fond : " + boot.Background],
                Inputs = inputs,
            };
        }

        if (HasSplash(context.Options))
        {
            var inputs = new List<LinuxInput>();
            var arguments = new List<string>();
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(boot.SplashTheme))
            {
                arguments.Add("theme=" + Theme(context, inputs, "boot-splash", boot.SplashTheme, "splashTheme", ".plymouth"));
                lines.Add("Thème : " + boot.SplashTheme);
            }

            if (!string.IsNullOrWhiteSpace(boot.Logo))
            {
                arguments.Add("logo=" + Picture(context, inputs, "boot-logo", boot.Logo, "logo", (640, 360), onlyPng: true));
                lines.Add("Logo : " + boot.Logo);
            }

            if (IsApplied(context.Options, "boot.no-splash"))
            {
                arguments.Add("caché");
            }

            yield return new LinuxStep
            {
                Name = "boot-splash",
                Title = "Écran de démarrage",
                Stage = LinuxStage.Desktop,
                Body = "ntl_boot_splash " + string.Join(' ', arguments.Select(LinuxShell.Quote)),
                Lines = lines,
                Inputs = inputs,
            };
        }
    }

    private static bool HasPassword(LinuxBootOptions boot) => boot.Password is { IsEmpty: false };

    private static bool HasMenu(LinuxBootOptions boot) => !string.IsNullOrWhiteSpace(boot.Background) || !string.IsNullOrWhiteSpace(boot.MenuTheme);

    /// <summary>Distributions dont le menu ne s'affiche pas quand il n'y a qu'un système.</summary>
    private static bool HidesMenu(LinuxImageInfo? image) => image is { Family: LinuxFamily.Debian, Distribution: not "debian" } or { Distribution: "fedora" };

    private static bool IsApplied(LinuxOptions options, string id) => options.Settings.Apply.Any(a => a.Split('=')[0].Trim().Equals(id, StringComparison.OrdinalIgnoreCase));

    private static void CheckPicture(LinuxCheckContext context, string? value, string property)
    {
        if (!string.IsNullOrWhiteSpace(value) && !LinuxDesktopModule.IsInImage(value.Trim())
            && !LinuxPicture.Extensions.Contains(WinPath.GetExtension(value.Trim()), StringComparer.OrdinalIgnoreCase))
        {
            context.Error("NTL-LBOO-101", Root + property, $"Format d'image non lu : {WinPath.GetFileName(value.Trim())}", "PNG, JPEG, BMP, TGA, GIF ou PSD.");
        }
    }

    private static void CheckTheme(LinuxCheckContext context, string? value, string property)
    {
        if (!string.IsNullOrWhiteSpace(value) && UnreadArchives.Contains(WinPath.GetExtension(value.Trim()), StringComparer.OrdinalIgnoreCase))
        {
            context.Error("NTL-LBOO-102", Root + property, $"Archive non lue : {WinPath.GetFileName(value.Trim())}", "Un dossier, ou une archive .zip, .tar, .tar.gz, .tar.xz, .tar.bz2 ou .tar.zst.");
        }
    }

    /// <summary>Image à lire : nom de l'entrée, ou chemin de l'image Linux.</summary>
    private static string Picture(LinuxPlanContext context, List<LinuxInput> inputs, string name, string value, string property, (int Width, int Height) size, bool onlyPng)
    {
        var path = value.Trim();
        if (LinuxDesktopModule.IsInImage(path))
        {
            return path;
        }

        inputs.Add(new LinuxInput(name, context.Pictures.Add(name, Source(context, path, property), size.Width, size.Height, onlyPng)));
        return name;
    }

    /// <summary>Thème à lire ; le fichier qui le décrit désigne son dossier.</summary>
    private static string Theme(LinuxPlanContext context, List<LinuxInput> inputs, string name, string value, string property, string file)
    {
        var path = value.Trim();
        var isInImage = LinuxDesktopModule.IsInImage(path);
        if (path.EndsWith(file, StringComparison.OrdinalIgnoreCase))
        {
            path = path[..Math.Max(0, path.LastIndexOfAny(['/', '\\']))];
        }

        if (isInImage)
        {
            return path;
        }

        inputs.Add(new LinuxInput(name, Source(context, path, property)));
        return name;
    }

    private static string Source(LinuxPlanContext context, string path, string property)
    {
        var source = context.HostPath(path);
        if (context.IsFirstTarget && HostInputs.IsMissing(context.Common, source))
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LBOO-001", $"Introuvable : {source}", Root + property);
        }

        return source;
    }
}
