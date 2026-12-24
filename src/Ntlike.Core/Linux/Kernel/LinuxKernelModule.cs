using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Kernel;

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed partial class LinuxKernelModule : LinuxModule
{
    private const string SigningPath = "linux.kernel.signing";

    public override string Section => "kernel";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleName();

    [GeneratedRegex("^[A-Za-z0-9@][A-Za-z0-9.+:_~=()/@-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^[^\s'\\]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var kernel = options.Kernel;
        return
        [
            .. LinuxModules.Count(kernel.Install.Count, "noyau ajouté", "noyaux ajoutés"),
            .. LinuxModules.Count(kernel.Remove.Count, "noyau retiré", "noyaux retirés"),
            .. LinuxModules.Count(kernel.Drivers.Count, "pilote ajouté", "pilotes ajoutés"),
            .. LinuxModules.Count(kernel.Firmware.Count, "microprogramme", "microprogrammes"),
            .. LinuxModules.Count(kernel.LoadModules.Count + kernel.BlockModules.Count + kernel.ModuleOptions.Count + kernel.InitramfsModules.Count, "réglage de module", "réglages de modules"),
            .. LinuxModules.Count(Words(kernel.Parameters).Count + Words(kernel.RemoveParameters).Count, "paramètre du noyau", "paramètres du noyau"),
            .. kernel.RecommendedDrivers ? new[] { "pilotes recommandés" } : [],
        ];
    }

    public override string? DescribeSecret(LinuxOptions options, string path) =>
        path == SigningPath + ".enrollmentPassword" ? "Mot de passe d'inscription du certificat des pilotes" : null;

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Kernel;
        for (var i = 0; i < options.Install.Count; i++)
        {
            CheckPackage(context, options.Install[i], PresetPath.Index("linux.kernel.install", i), "NTL-LKRN-101");
        }

        for (var i = 0; i < options.Remove.Count; i++)
        {
            if (!Pattern().IsMatch(options.Remove[i]))
            {
                context.Error("NTL-LKRN-101", PresetPath.Index("linux.kernel.remove", i), $"Noyau « {options.Remove[i]} » impossible.", "Version, paquet ou motif, sans espace.");
            }
            else if (options.Install.Count == 0 && options.Remove[i].All(c => c is '*' or '?'))
            {
                context.Warn("NTL-LKRN-102", PresetPath.Index("linux.kernel.remove", i), "Tous les noyaux sont retirés.", "Le système ne démarrera que si l'installeur en pose un.");
            }
        }

        CheckParameters(context, options);
        CheckNames(context, options.LoadModules, "linux.kernel.loadModules");
        CheckNames(context, options.BlockModules, "linux.kernel.blockModules");
        CheckNames(context, options.InitramfsModules, "linux.kernel.initramfsModules");
        for (var i = 0; i < options.BlockModules.Count; i++)
        {
            if (options.LoadModules.Concat(options.InitramfsModules).Any(m => Same(m, options.BlockModules[i])))
            {
                context.Warn("NTL-LKRN-106", PresetPath.Index("linux.kernel.blockModules", i), $"Module « {options.BlockModules[i]} » à la fois chargé et bloqué.");
            }
        }

        for (var i = 0; i < options.ModuleOptions.Count; i++)
        {
            var path = PresetPath.Index("linux.kernel.moduleOptions", i);
            CheckNames(context, [options.ModuleOptions[i].Module], path + ".module", index: false);
            if (string.IsNullOrWhiteSpace(options.ModuleOptions[i].Options) || options.ModuleOptions[i].Options.AsSpan().ContainsAny('\n', '\r'))
            {
                context.Error("NTL-LKRN-107", path + ".options", $"Options du module « {options.ModuleOptions[i].Module} » incorrectes.", "Une ligne, séparées par des espaces (power_save=0).");
            }
        }

        for (var i = 0; i < options.Drivers.Count; i++)
        {
            CheckDriver(context, options.Drivers[i], PresetPath.Index("linux.kernel.drivers", i));
        }

        for (var i = 0; i < options.Firmware.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(options.Firmware[i]))
            {
                context.Error("NTL-LKRN-112", PresetPath.Index("linux.kernel.firmware", i), "Microprogramme non indiqué.");
            }
        }

        if (options.RecommendedDrivers && (context.Family is { } family and not LinuxFamily.Debian || context.Image?.Distribution == "debian"))
        {
            context.Warn("NTL-LKRN-110", "linux.kernel.recommendedDrivers", "Pilotes recommandés : Ubuntu et ses dérivées seulement.");
        }

        CheckSigning(context, options);
    }

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        var options = context.Options.Kernel;
        content.InstalledKernelParameters.AddRange(Words(options.Parameters));
        content.RemovedInstalledKernelParameters.AddRange(Words(options.RemoveParameters));
        if (context.Image.Kind == LinuxImageKind.Casper)
        {
            content.InstalledKernel ??= options.Install.Select(KernelPackage).FirstOrDefault(n => n is not null);
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Kernel;
        var isLive = context.Target.Kind == LinuxTargetKind.Live;
        if (!isLive && Kernels(context, options) is { } kernels)
        {
            yield return kernels;
        }

        var drivers = Drivers(context, options, isLive);
        if (drivers is not null)
        {
            yield return drivers;
        }

        // Fedora live, Arch… : c'est l'installeur qui écrit le chargeur de démarrage, après avoir copié l'image.
        var isLate = context.Image is { Kind: LinuxImageKind.LiveOs or LinuxImageKind.Archiso };
        var parameters = isLive ? null : Parameters(options);
        if (Settings(options, isLate ? null : parameters) is { } settings)
        {
            yield return settings;
        }

        // Des paquets ajoutés ou mis à jour changent un noyau ou ses modules, et la construction ne refait pas l'initramfs à chacun d'eux.
        var packages = context.Options.Packages;
        var arePackagesAdded = packages.Install.Count + packages.Files.Count > 0 || packages.Upgrade != LinuxUpgrade.None || context.Options.Desktop.Environment is not null;
        if (options.Install.Count + options.Remove.Count + options.Firmware.Count + options.Drivers.Count + options.InitramfsModules.Count + options.BlockModules.Count + options.ModuleOptions.Count > 0
            || (arePackagesAdded && context.Image.HasRoot) || LinuxBootModule.HasSplash(context.Options))
        {
            yield return new LinuxStep
            {
                Name = "kernel-initramfs",
                Title = "Modules et initramfs",
                Phase = PlanPhase.Cleanup,
                Stage = LinuxStage.Finish,
                Body = "ntl_kernel_finish",
                IsLongRunning = true,
            };
        }

        if (isLive)
        {
            yield break;
        }

        if (isLate && parameters is not null)
        {
            yield return new LinuxStep
            {
                Name = "kernel-parameters",
                Title = "Paramètres du noyau",
                Phase = PlanPhase.Settings,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Kernel,
                Body = parameters + "\nntl_kernel_restart",
                Lines = ParameterLines(options),
            };
        }

        if (options.RecommendedDrivers)
        {
            yield return new LinuxStep
            {
                Name = "kernel-recommended",
                Title = "Pilotes recommandés",
                Phase = PlanPhase.Drivers,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Kernel,
                Body = "ntl_kernel_recommended",
                NeedsNetwork = true,
                ContinueOnError = true,
                IsLongRunning = true,
            };
        }

        if (options.Signing is { CertificateFile: { Length: > 0 } certificate, EnrollmentPassword: { IsEmpty: false } password })
        {
            yield return new LinuxStep
            {
                Name = "kernel-certificate-file",
                Title = "Certificat des pilotes",
                Phase = PlanPhase.Drivers,
                Stage = LinuxStage.Kernel,
                Body = "ntl_kernel_certificate_store",
                Lines = [certificate],
                Inputs = [Input(context, "kernel-certificate", certificate, SigningPath + ".certificateFile")],
                NeedsNetwork = true,
            };
            yield return new LinuxStep
            {
                Name = "kernel-certificate",
                Title = "Inscription du certificat des pilotes",
                Phase = PlanPhase.Drivers,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Kernel,
                Body = "ntl_kernel_certificate_enroll",
                Secrets = new Dictionary<string, string>
                {
                    ["MOK_PASSWORD"] = context.Secret(password, "Mot de passe d'inscription du certificat des pilotes", SigningPath + ".enrollmentPassword") ?? string.Empty,
                },
                ContinueOnError = true,
            };
        }
    }

    /// <summary>Paquet ou module que l'extension du fichier annonce ; null = dossier ou fichier inconnu.</summary>
    public static LinuxDriverKind? KindOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = FileName(path).ToLowerInvariant();
        return name switch
        {
            _ when name.EndsWith(".deb", StringComparison.Ordinal) => LinuxDriverKind.Deb,
            _ when name.EndsWith(".rpm", StringComparison.Ordinal) => LinuxDriverKind.Rpm,
            _ when name.Contains(".pkg.tar.", StringComparison.Ordinal) => LinuxDriverKind.Pacman,
            _ when Extension(name, ".ko", ".ko.xz", ".ko.zst", ".ko.gz") is not null => LinuxDriverKind.Module,
            _ when Extension(name, ".tar", ".tar.gz", ".tgz", ".tar.xz", ".txz", ".tar.bz2", ".tbz2", ".tar.zst", ".zip") is not null => LinuxDriverKind.Archive,
            _ => null,
        };
    }

    /// <summary>Paramètres séparés ; une espace entre guillemets n'en sépare pas deux.</summary>
    public static IReadOnlyList<string> Words(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var words = new List<string>();
        foreach (var line in lines)
        {
            var (start, isQuoted) = (0, false);
            for (var i = 0; i <= line.Length; i++)
            {
                if (i == line.Length || (char.IsWhiteSpace(line[i]) && !isQuoted))
                {
                    if (i > start)
                    {
                        words.Add(line[start..i]);
                    }

                    start = i + 1;
                }
                else if (line[i] == '"')
                {
                    isQuoted = !isQuoted;
                }
            }
        }

        return words;
    }

    /// <summary>Noyaux ajoutés et retirés ; le support d'installation peut les recevoir aussi.</summary>
    internal static LinuxStep? Kernels(LinuxPlanContext context, LinuxKernelOptions options)
    {
        if (options.Install.Count + options.Remove.Count == 0 && !options.Headers)
        {
            return null;
        }

        var inputs = new List<LinuxInput>();
        var names = new List<string>();
        for (var i = 0; i < options.Install.Count; i++)
        {
            if (KindOf(options.Install[i]) is null)
            {
                names.Add(LinuxShell.Quote(options.Install[i]));
                continue;
            }

            var input = Input(context, Name("kernel-package", i, options.Install[i]), options.Install[i], PresetPath.Index("linux.kernel.install", i));
            inputs.Add(input);
            names.Add($"\"$NTL_DIR/inputs/{input.Name}\"");
        }

        // Un seul script : ce que l'ajout pose est ce que le retrait garde.
        var body = new List<string>();
        if (names.Count > 0)
        {
            body.Add("ntl_kernel_install " + string.Join(' ', names));
        }

        if (options.Remove.Count > 0)
        {
            body.Add("ntl_kernel_remove " + string.Join(' ', options.Remove.Select(LinuxShell.Quote)));
        }

        if (options.Headers)
        {
            body.Add("ntl_kernel_headers_all");
        }

        return new LinuxStep
        {
            Name = "kernels",
            Title = "Noyaux",
            Phase = PlanPhase.Drivers,
            Stage = LinuxStage.Kernel,
            Body = string.Join('\n', body),
            Lines = [.. options.Install.Select(n => "Ajouter " + n), .. options.Remove.Select(n => "Retirer " + n), .. options.Headers ? new[] { "Ajouter les en-têtes" } : []],
            Inputs = inputs,
            NeedsNetwork = names.Count > 0 || options.Headers,
            IsLongRunning = true,
        };
    }

    private static LinuxStep? Drivers(LinuxPlanContext context, LinuxKernelOptions options, bool isLive)
    {
        if (options.Drivers.Count + options.Firmware.Count == 0)
        {
            return null;
        }

        var body = new List<string>();
        var inputs = new List<LinuxInput>();
        for (var i = 0; i < options.Firmware.Count; i++)
        {
            var input = Input(context, Name("kernel-firmware", i, null), options.Firmware[i], PresetPath.Index("linux.kernel.firmware", i));
            inputs.Add(input);
            body.Add($"ntl_kernel_firmware {input.Name} {LinuxShell.Quote(FileName(options.Firmware[i]))}");
        }

        var drivers = new List<string>();
        for (var i = 0; i < options.Drivers.Count; i++)
        {
            var driver = options.Drivers[i];
            if (string.IsNullOrWhiteSpace(driver.Path))
            {
                drivers.Add(LinuxShell.Quote("paquet:" + driver.Package));
            }
            else
            {
                var input = Input(context, Name("kernel-driver", i, driver.Path), driver.Path, PresetPath.Index("linux.kernel.drivers", i) + ".path");
                inputs.Add(input);
                drivers.Add(input.Name);
            }

            drivers.Add(driver.InInitramfs ? "initramfs" : "-");
        }

        if (drivers.Count > 0)
        {
            body.Add("ntl_kernel_drivers " + string.Join(' ', drivers));
            // La clé privée n'est jamais jointe à un support.
            if (context.Image.HasRoot && options.Signing is { KeyFile: { Length: > 0 } key, CertificateFile: { Length: > 0 } certificate })
            {
                inputs.Add(Input(context, "kernel-key", key, SigningPath + ".keyFile"));
                inputs.Add(Input(context, "kernel-certificate", certificate, SigningPath + ".certificateFile"));
            }
        }

        return new LinuxStep
        {
            Name = "kernel-drivers",
            Title = drivers.Count == 0 ? "Microprogrammes" : "Pilotes",
            Phase = PlanPhase.Drivers,
            Stage = LinuxStage.Kernel,
            Body = string.Join('\n', body),
            Lines = [.. options.Firmware, .. options.Drivers.Select(d => string.IsNullOrWhiteSpace(d.Path) ? d.Package ?? string.Empty : d.Path)],
            Inputs = inputs,
            NeedsNetwork = drivers.Count > 0,
            IsLongRunning = !isLive || drivers.Count > 0,
        };
    }

    private static LinuxStep? Settings(LinuxKernelOptions options, string? parameters)
    {
        var body = new List<string>();
        if (options.LoadModules.Count > 0)
        {
            body.Add("ntl_kernel_modules load " + Quote(options.LoadModules));
        }

        if (options.BlockModules.Count > 0)
        {
            body.Add("ntl_kernel_modules block " + Quote(options.BlockModules));
        }

        if (options.ModuleOptions.Count > 0)
        {
            body.Add("ntl_kernel_modules options " + Quote(options.ModuleOptions.SelectMany(o => new[] { o.Module, o.Options })));
        }

        if (options.InitramfsModules.Count > 0)
        {
            body.Add("ntl_kernel_initramfs " + Quote(options.InitramfsModules));
        }

        if (parameters is not null)
        {
            body.Add(parameters);
        }

        return body.Count == 0
            ? null
            : new LinuxStep
            {
                Name = "kernel-settings",
                Title = "Réglages du noyau",
                Phase = PlanPhase.Settings,
                Stage = LinuxStage.Kernel,
                Body = string.Join('\n', body),
                Lines =
                [
                    .. options.LoadModules.Select(m => "Charger " + m),
                    .. options.BlockModules.Select(m => "Bloquer " + m),
                    .. options.ModuleOptions.Select(o => $"Options de {o.Module} : {o.Options}"),
                    .. options.InitramfsModules.Select(m => $"Charger {m} dès l'initramfs"),
                    .. parameters is null ? [] : ParameterLines(options),
                ],
            };
    }

    private static string? Parameters(LinuxKernelOptions options)
    {
        var (added, removed) = (Words(options.Parameters), Words(options.RemoveParameters));
        return added.Count + removed.Count == 0 ? null : $"ntl_kernel_parameters {LinuxShell.Quote(string.Join('\n', added))} {LinuxShell.Quote(string.Join('\n', removed))}";
    }

    private static IReadOnlyList<string> ParameterLines(LinuxKernelOptions options) =>
        [.. Words(options.Parameters).Select(p => "Ajouter " + p), .. Words(options.RemoveParameters).Select(p => "Retirer " + p)];

    /// <summary>Vrai si un noyau à ajouter est un fichier de l'ordinateur, et non un paquet des dépôts.</summary>
    public static bool IsFile(string entry) => KindOf(entry) is not null;

    /// <summary>Paquet qu'un installeur d'Ubuntu doit nommer pour garder le noyau ajouté ; null pour des modules, des en-têtes, des outils.</summary>
    private static string? KernelPackage(string entry)
    {
        var name = KindOf(entry) is null ? entry.Split('=', '/')[0] : FileName(entry).Split('_')[0];
        return name.StartsWith("linux-", StringComparison.Ordinal)
            && !new[] { "linux-headers-", "linux-modules-", "linux-main-modules-", "linux-tools-", "linux-firmware", "linux-libc-" }.Any(p => name.StartsWith(p, StringComparison.Ordinal))
            ? name
            : null;
    }

    private static LinuxInput Input(LinuxPlanContext context, string name, string path, string property)
    {
        var source = context.HostPath(path);
        if (context.IsFirstTarget && HostInputs.IsMissing(context.Common, source))
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LKRN-001", $"Introuvable : {source}", property);
        }

        return new LinuxInput(name, source);
    }

    /// <summary>Nom sous lequel le fichier est montré à l'étape ; l'extension dit ce qu'il est.</summary>
    private static string Name(string prefix, int index, string? path) => string.Create(CultureInfo.InvariantCulture, $"{prefix}-{index + 1}") + (path is null
        ? string.Empty
        : Extension(FileName(path).ToLowerInvariant(), ".deb", ".rpm", ".ko.xz", ".ko.zst", ".ko.gz", ".ko", ".zip")
            ?? (KindOf(path) == LinuxDriverKind.Pacman ? ".pkg.tar" + FileName(path)[FileName(path).LastIndexOf('.')..] : string.Empty));

    private static string? Extension(string name, params string[] extensions) => extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.Ordinal));

    private static string FileName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    private static string Quote(IEnumerable<string> values) => string.Join(' ', values.Select(LinuxShell.Quote));

    /// <summary>Pour le noyau, « - » et « _ » sont le même caractère dans un nom de module.</summary>
    private static bool Same(string left, string right) => left.Replace('-', '_') == right.Replace('-', '_');

    private static void CheckPackage(LinuxCheckContext context, string? value, string path, string code)
    {
        var kind = value is null ? null : KindOf(value);
        if (kind is LinuxDriverKind.Deb or LinuxDriverKind.Rpm or LinuxDriverKind.Pacman)
        {
            CheckFormat(context, value!, kind.Value, path);
        }
        else if (value is null || !PackageName().IsMatch(value))
        {
            context.Error(code, path, $"Paquet « {value} » impossible.", "Nom d'un paquet des dépôts, ou fichier .deb, .rpm, .pkg.tar.zst.");
        }
    }

    private static void CheckFormat(LinuxCheckContext context, string value, LinuxDriverKind kind, string path)
    {
        var isRight = context.Family switch
        {
            null => true,
            LinuxFamily.Debian => kind == LinuxDriverKind.Deb,
            LinuxFamily.Arch => kind == LinuxDriverKind.Pacman,
            _ => kind == LinuxDriverKind.Rpm,
        };
        if (!isRight)
        {
            context.Warn("NTL-LKRN-109", path, $"« {FileName(value)} » n'est pas un paquet de cette distribution.");
        }
    }

    private static void CheckParameters(LinuxCheckContext context, LinuxKernelOptions options)
    {
        foreach (var (lines, name) in new[] { (options.Parameters, "parameters"), (options.RemoveParameters, "removeParameters") })
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]) || lines[i].Count(c => c == '"') % 2 != 0 || lines[i].AsSpan().ContainsAny('\n', '\r', '\0'))
                {
                    context.Error("NTL-LKRN-103", PresetPath.Index("linux.kernel." + name, i), $"Paramètre du noyau « {lines[i]} » incorrect.", "Une ligne ; une valeur avec des espaces s'écrit entre guillemets doubles.");
                }
            }
        }

        var added = Words(options.Parameters);
        for (var i = 0; i < options.RemoveParameters.Count; i++)
        {
            if (Words([options.RemoveParameters[i]]).FirstOrDefault(p => added.Contains(p, StringComparer.Ordinal)) is { } both)
            {
                context.Warn("NTL-LKRN-104", PresetPath.Index("linux.kernel.removeParameters", i), $"Paramètre « {both} » ajouté et retiré : il reste.");
            }
        }
    }

    private static void CheckNames(LinuxCheckContext context, List<string> names, string path, bool index = true)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (!ModuleName().IsMatch(names[i]))
            {
                context.Error("NTL-LKRN-105", index ? PresetPath.Index(path, i) : path, $"Module « {names[i]} » impossible.", "Nom sans extension ni dossier (nvme_core).");
            }
        }
    }

    private static void CheckDriver(LinuxCheckContext context, LinuxDriver driver, string path)
    {
        if (string.IsNullOrWhiteSpace(driver.Path))
        {
            if (string.IsNullOrWhiteSpace(driver.Package))
            {
                context.Error("NTL-LKRN-108", path + ".path", "Pilote non indiqué.");
            }
            else
            {
                CheckPackage(context, driver.Package, path + ".package", "NTL-LKRN-108");
            }
        }
        else if (KindOf(driver.Path) is LinuxDriverKind.Deb or LinuxDriverKind.Rpm or LinuxDriverKind.Pacman)
        {
            CheckFormat(context, driver.Path, KindOf(driver.Path)!.Value, path + ".path");
        }
        else if (Extension(FileName(driver.Path).ToLowerInvariant(), ".run", ".sh", ".bin", ".exe", ".inf", ".cab", ".msi") is { } extension)
        {
            context.Warn("NTL-LKRN-113", path + ".path", $"« {FileName(driver.Path)} » : un fichier {extension} n'est pas un pilote Linux.", "Un programme d'installation se lance par un script du preset.");
        }
    }

    private static void CheckSigning(LinuxCheckContext context, LinuxKernelOptions options)
    {
        var signing = options.Signing;
        var (hasKey, hasCertificate, hasPassword) = (!string.IsNullOrWhiteSpace(signing.KeyFile), !string.IsNullOrWhiteSpace(signing.CertificateFile), signing.EnrollmentPassword is { IsEmpty: false });
        if (!hasCertificate && (hasKey || hasPassword))
        {
            context.Error("NTL-LKRN-111", SigningPath + ".certificateFile", "Certificat de la clé non indiqué.");
        }

        if (hasKey && context.Image is { HasRoot: false })
        {
            context.Warn("NTL-LKRN-114", SigningPath + ".keyFile", "Pilotes non signés : la clé privée n'est jamais jointe au support.", "Cette image n'a pas de système racine : les pilotes sont posés pendant l'installation.");
        }
        else if (hasKey && options.Drivers.Count == 0)
        {
            context.Info("NTL-LKRN-115", SigningPath + ".keyFile", "Aucun pilote à signer.");
        }
    }
}

/// <summary>Contenu d'un pilote, d'après l'extension de son fichier.</summary>
public enum LinuxDriverKind
{
    Deb,

    Rpm,

    Pacman,

    /// <summary>Module compilé (<c>.ko</c>).</summary>
    Module,

    /// <summary>Archive de sources DKMS, de modules ou de paquets.</summary>
    Archive,
}
