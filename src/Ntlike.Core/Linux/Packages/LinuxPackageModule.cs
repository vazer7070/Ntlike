using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets retirés, ajoutés, mis à jour, retenus et bloqués.</summary>
public sealed partial class LinuxPackageModule : LinuxModule
{
    /// <summary>Ligne de retrait : nom, motif, section, exception.</summary>
    [GeneratedRegex(@"^!?(section:)?[A-Za-z0-9*?\[{][A-Za-z0-9+._:~\[\]*?{}/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Paquet ajouté : nom, version, suite, tâche, groupe de dnf (qui peut contenir des espaces), motif de zypper.</summary>
    [GeneratedRegex(@"^(@[A-Za-z0-9][^\r\n]*|[A-Za-z0-9][A-Za-z0-9+._:~=/^*?\[\]-]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Addition();

    /// <summary>Paquet retenu : <c>nom</c> ou <c>nom=1.2*</c>.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+._:-]*(=[A-Za-z0-9+._:~*-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Held();

    /// <summary>Avertissements du catalogue, préparés une fois par distribution.</summary>
    private static readonly ConcurrentDictionary<(LinuxFamily, string?), List<(LinuxPackageWarning Warning, List<(string Name, LinuxPackagePattern Pattern)> Packages)>> KnownDangers = new();

    [GeneratedRegex(@"^[A-Za-z]{2,3}([_-][A-Za-z]{2,4})?(\.[A-Za-z0-9-]+)?(@[A-Za-z]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Language();

    public override string Section => "packages";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var packages = options.Packages;
        return
        [
            .. LinuxModules.Count(packages.RemoveGroups.Count, "groupe retiré", "groupes retirés"),
            .. LinuxModules.Count(packages.Remove.Count(l => l is not ['!', ..]) + packages.RemoveOnly.Count, "paquet retiré", "paquets retirés"),
            .. LinuxModules.Count(packages.InstallGroups.Count, "groupe ajouté", "groupes ajoutés"),
            .. LinuxModules.Count(packages.Install.Count + packages.Files.Count, "paquet ajouté", "paquets ajoutés"),
            .. LinuxModules.Count(packages.Hold.Count, "paquet retenu", "paquets retenus"),
            .. packages.Upgrade switch { LinuxUpgrade.All => ["paquets mis à jour"], LinuxUpgrade.Security => ["correctifs de sécurité"], _ => Array.Empty<string>() },
        ];
    }

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Packages;
        CheckLines(context, options.Remove, "linux.packages.remove", Pattern());
        CheckLines(context, options.RemoveOnly, "linux.packages.removeOnly", Pattern());
        CheckLines(context, options.Keep, "linux.packages.keep", Pattern());
        CheckLines(context, options.Block, "linux.packages.block", Pattern());
        CheckLines(context, options.Install, "linux.packages.install", Addition());
        CheckLines(context, options.Hold, "linux.packages.hold", Held());
        CheckGroups(context, options.RemoveGroups, "linux.packages.removeGroups", id => LinuxPackageCatalog.Default.RemovalGroup(id) is { } group
            ? (group, context.Family is not { } family || group.AppliesTo(family, context.Image?.Distribution, context.Image?.Architecture))
            : null);
        CheckGroups(context, options.InstallGroups, "linux.packages.installGroups", id => LinuxPackageCatalog.Default.InstallGroup(id) is ({ } group, _)
            ? (group, context.Family is not { } family || group.Packages.For(family, context.Image?.Distribution).Count > 0)
            : null);
        CheckConflicts(context);
        CheckKnown(context);
        CheckDangers(context, options.Remove, "linux.packages.remove");
        CheckDangers(context, options.RemoveOnly, "linux.packages.removeOnly");
        for (var i = 0; i < options.Files.Count; i++)
        {
            CheckFile(context, options.Files[i], PresetPath.Index("linux.packages.files", i));
        }

        for (var i = 0; i < options.ExcludeFiles.Count; i++)
        {
            if (LinuxPath.Problem((options.ExcludeFiles[i] ?? string.Empty).TrimStart('!').Trim()) is { } problem)
            {
                context.Error("NTL-LPKG-108", PresetPath.Index("linux.packages.excludeFiles", i), $"Chemin « {options.ExcludeFiles[i]} » : {problem}.");
            }
        }

        for (var i = 0; i < options.Languages.Count; i++)
        {
            if (!Language().IsMatch(options.Languages[i] ?? string.Empty))
            {
                context.Error("NTL-LPKG-109", PresetPath.Index("linux.packages.languages", i), $"Langue « {options.Languages[i]} » impossible.");
            }
        }

        if (LinuxRemovalRequest.KeptLanguages(context.Options).Count == 0
            && (options.RemoveGroups.Contains(LinuxRemovalRequest.LanguagesGroup) || options.Remove.Exists(l => l?.Contains("{l}", StringComparison.Ordinal) == true)))
        {
            context.Warn("NTL-LPKG-112", "linux.packages.languages", "Aucune langue choisie : seul l'anglais reste.");
        }

        if (context.Family == LinuxFamily.Arch && options.Upgrade == LinuxUpgrade.None && options.Install.Count + options.InstallGroups.Count > 0)
        {
            context.Warn("NTL-LPKG-110", "linux.packages.upgrade", "Arch : un ajout sans mise à jour complète peut casser d'autres paquets.");
        }

        var rolling = context.Family == LinuxFamily.Arch ? "Arch" : context.Image?.Distribution == "opensuse-tumbleweed" ? "Tumbleweed" : null;
        if (rolling is not null && (options.Upgrade == LinuxUpgrade.Security || options.AutomaticUpdates == LinuxAutomaticUpdates.Security))
        {
            context.Warn("NTL-LPKG-111", options.Upgrade == LinuxUpgrade.Security ? "linux.packages.upgrade" : "linux.packages.automaticUpdates", $"{rolling} ne distingue pas les correctifs de sécurité.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Packages;
        var (family, distribution) = (context.Image.Family, context.Image.Distribution);
        var removal = LinuxRemovalRequest.Of(context.Options, family, distribution, context.Image.Architecture);
        var groups = options.InstallGroups.Select(LinuxPackageCatalog.Default.InstallGroup).Where(g => g.Group is not null).ToList();

        var rules = new List<string>();
        LinuxArguments.Add(rules, "hold", options.Hold);
        LinuxArguments.Add(rules, "block", removal.Block);
        if (rules.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "packages-rules",
                Title = "Paquets retenus et bloqués",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Repositories,
                Lines = [.. options.Hold.Select(h => "Retenir " + h), .. removal.Block.Select(b => "Bloquer " + b)],
                Body = "ntl_packages_rules \"$@\"",
                Arguments = rules,
                NeedsNetwork = family == LinuxFamily.RedHat && options.Hold.Any(h => h.Contains('=', StringComparison.Ordinal)),
            };
        }

        if (removal.Exclude.Count > 0)
        {
            var arguments = new List<string>();
            LinuxArguments.Add(arguments, "exclude", removal.Exclude);
            LinuxArguments.Add(arguments, "include", removal.Include);
            LinuxArguments.Add(arguments, "language", removal.Languages);
            yield return new LinuxStep
            {
                Name = "packages-files-refused",
                Title = "Fichiers refusés",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Repositories,
                Lines = [.. removal.Exclude, .. removal.Include.Select(f => "Garder " + f)],
                Body = "ntl_files_exclude \"$@\"",
                Arguments = arguments,
            };
        }

        if (removal.HasPackages || removal.Files.Count > 0)
        {
            var count = removal.Lines.Count(l => l[0] != '!') + removal.Alone.Count;
            var body = removal.HasPackages ? "ntl_packages_remove \"$@\"\n" : string.Empty;
            yield return new LinuxStep
            {
                Name = "packages-remove",
                Title = count == 1 && removal.Groups.Count == 0 ? "Retrait d'un paquet" : "Retrait de paquets",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Remove,
                Lines =
                [
                    .. removal.Groups.Select(g => g.Name), .. removal.Lines, .. removal.Alone.Select(a => a + " (seul)"), .. removal.Keep.Select(k => "Garder " + k),
                ],
                Body = removal.Files.Count > 0 ? $"{body}ntl_paths_remove {string.Join(' ', removal.Files.Select(LinuxShell.Quote))}" : body,
                Arguments = removal.HasPackages ? removal.Arguments(options.KeepConfiguration) : [],
                IsLongRunning = true,
            };
        }

        var asked = new List<string>();
        LinuxArguments.Add(asked, options.Files.Count == 0 ? "package" : "optional", options.Install.Distinct(StringComparer.Ordinal));
        LinuxArguments.Add(asked, "optional", LinuxSoftwareModule.RepositoryPackages(context.Options).Except(options.Install, StringComparer.Ordinal));
        if (asked.Count > 0 && context.Image.HasRoot)
        {
            yield return new LinuxStep
            {
                Name = "packages-check",
                Title = "Contrôle des noms de paquets",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Repositories,
                Lines = [.. asked.Where((_, i) => i % 2 == 1)],
                Body = "ntl_packages_verify \"$@\"",
                Arguments = asked,
                NeedsNetwork = true,
            };
        }

        if (options.Upgrade != LinuxUpgrade.None)
        {
            yield return new LinuxStep
            {
                Name = "packages-upgrade",
                Title = options.Upgrade == LinuxUpgrade.Security ? "Correctifs de sécurité" : "Mise à jour des paquets",
                Phase = PlanPhase.Updates,
                Stage = LinuxStage.Upgrade,
                Body = "ntl_packages_upgrade \"$@\"",
                Arguments = [options.Upgrade == LinuxUpgrade.Security ? "security" : "all"],
                NeedsNetwork = true,
                IsLongRunning = true,
            };
        }

        foreach (var step in Additions(context, options, groups))
        {
            yield return step;
        }

        // L'installeur d'Ubuntu pose lui-même le noyau, avec ses en-têtes, ses microprogrammes et ses outils : retirés de l'image, ils reviendraient.
        var comesBack = removal.ReachesKernel && context is { Target.Kind: LinuxTargetKind.Installed, Image.Installer: LinuxInstaller.Subiquity or LinuxInstaller.DesktopProvision };
        if (removal.HasPackages)
        {
            yield return new LinuxStep
            {
                Name = "packages-remove-last",
                Title = "Derniers retraits",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.BasePackages,
                Body = comesBack ? "ntl_packages_remove_last\nntl_packages_remember" : "ntl_packages_remove_last",
                IsLongRunning = true,
            };
        }

        if (comesBack)
        {
            yield return new LinuxStep
            {
                Name = "packages-remove-again",
                Title = "Paquets remis par l'installeur",
                Phase = PlanPhase.RemoveComponents,
                Moment = LinuxMoment.Install,
                Stage = LinuxStage.Remove,
                Body = "ntl_packages_remove_again \"$@\"",
                NeedsInstaller = true,
                Arguments = removal.Arguments(options.KeepConfiguration),
                IsLongRunning = true,
            };
        }
    }

    /// <summary>Langues du système à traduire, sauf celles que la liste des paquets demande déjà.</summary>
    private static List<string> SystemLanguages(LinuxOptions options)
    {
        if (!options.Identity.LanguagePacks)
        {
            return [];
        }

        var known = options.Packages.Languages.Select(Code).Concat([string.Empty, "C", "POSIX"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. options.Identity.Locales.Prepend(options.Identity.Language ?? string.Empty).Where(l => known.Add(Code(l))).Select(l => l.Trim())];

        static string Code(string? language) => (language ?? string.Empty).Trim().Split('.', '@')[0].Replace('-', '_');
    }

    private static IEnumerable<LinuxStep> Additions(LinuxPlanContext context, LinuxPackageOptions options, IReadOnlyList<(LinuxInstallGroup? Group, bool IsFull)> groups)
    {
        var (family, distribution) = (context.Image.Family, context.Image.Distribution);
        var arguments = new List<string>();
        LinuxArguments.Add(arguments, "package", options.Install.Distinct(StringComparer.Ordinal));
        LinuxArguments.Add(arguments, "group", groups.SelectMany(g => Names(g.Group!, g.IsFull, family, distribution)).Except(options.Install, StringComparer.Ordinal).Distinct(StringComparer.Ordinal));
        if (arguments.Count > 0)
        {
            LinuxArguments.Add(arguments, "recommended", options.Recommended switch { true => "yes", false => "no", null => null });
            var units = groups.SelectMany(g => g.Group!.Services.For(family, distribution)).Distinct(StringComparer.Ordinal).ToList();
            if (groups.Any(g => g.Group!.IsDesktop))
            {
                units.Add("graphical");
            }

            yield return new LinuxStep
            {
                Name = "packages-install",
                Title = options.Install.Count == 1 && groups.Count == 0 ? "Ajout d'un paquet" : "Ajout de paquets",
                Phase = PlanPhase.Software,
                Stage = LinuxStage.Install,
                Lines = [.. groups.Select(g => g.IsFull ? g.Group!.Name + " (complet)" : g.Group!.Name), .. options.Install],
                Body = units.Count == 0 ? "ntl_packages_install \"$@\"" : $"ntl_packages_install \"$@\"\nntl_units_enable {string.Join(' ', units.Select(LinuxShell.Quote))}",
                Arguments = arguments,
                NeedsNetwork = true,
                IsLongRunning = true,
            };
        }

        if (options.Files.Count > 0)
        {
            var inputs = new List<LinuxInput>();
            var names = options.Files.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => LinuxArguments.Input(inputs, context, "paquet", f)).ToList();
            yield return new LinuxStep
            {
                Name = "packages-files",
                Title = names.Count == 1 ? "Ajout d'un paquet de l'ordinateur" : "Ajout de paquets de l'ordinateur",
                Phase = PlanPhase.Software,
                Stage = LinuxStage.Install,
                Lines = options.Files,
                Body = "ntl_packages_files \"$@\"",
                Arguments = names,
                Inputs = inputs,
                IsLongRunning = true,
            };
        }

        var systemLanguages = SystemLanguages(context.Options);
        if (options.Languages.Count + systemLanguages.Count > 0)
        {
            var languages = new List<string>();
            LinuxArguments.Add(languages, "full", options.Languages);
            LinuxArguments.Add(languages, "system", systemLanguages);
            yield return new LinuxStep
            {
                Name = "packages-languages",
                Title = "Traductions",
                Phase = PlanPhase.Software,
                Stage = LinuxStage.Install,
                Lines = [.. options.Languages, .. systemLanguages],
                Body = "ntl_languages_add \"$@\"",
                Arguments = languages,
                NeedsNetwork = true,
                IsLongRunning = true,
                // Celles du système sont ajoutées sans être demandées une à une : leur échec n'arrête pas la construction.
                ContinueOnError = options.Languages.Count == 0,
            };
        }

        var held = options.Hold.Where(h => !h.Contains('=', StringComparison.Ordinal)).ToList();
        if (held.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "packages-hold",
                Title = "Paquets retenus",
                Phase = PlanPhase.Software,
                Stage = LinuxStage.Software,
                Lines = held,
                Body = "ntl_packages_hold \"$@\"",
                Arguments = held,
            };
        }

        if (options.AutomaticUpdates != LinuxAutomaticUpdates.Unchanged)
        {
            yield return new LinuxStep
            {
                Name = "packages-automatic-updates",
                Title = "Mises à jour automatiques",
                Phase = PlanPhase.Settings,
                Stage = LinuxStage.Software,
                Lines = [options.AutomaticUpdates switch { LinuxAutomaticUpdates.None => "Aucune", LinuxAutomaticUpdates.Security => "Sécurité", _ => "Toutes" }],
                Body = "ntl_updates_automatic \"$@\"",
                Arguments = [options.AutomaticUpdates switch { LinuxAutomaticUpdates.None => "none", LinuxAutomaticUpdates.Security => "security", _ => "all" }],
                NeedsNetwork = options.AutomaticUpdates != LinuxAutomaticUpdates.None,
            };
        }
    }

    /// <summary>Paquets d'un groupe pour une image ; la version complète, à défaut l'autre.</summary>
    internal static IReadOnlyList<string> Names(LinuxInstallGroup group, bool isFull, LinuxFamily family, string? distribution) =>
        isFull && group.Full.For(family, distribution) is { Count: > 0 } full ? full : group.Packages.For(family, distribution);

    private static void CheckLines(LinuxCheckContext context, List<string> lines, string path, Regex expected)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (!expected.IsMatch(lines[i] ?? string.Empty))
            {
                context.Error("NTL-LPKG-101", PresetPath.Index(path, i), $"Nom de paquet « {lines[i]} » impossible.");
            }
        }
    }

    private static void CheckGroups(LinuxCheckContext context, List<string> ids, string path, Func<string, (CatalogEntry Group, bool Applies)?> find)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (find(ids[i] ?? string.Empty) is not { } found)
            {
                context.Error("NTL-LPKG-103", PresetPath.Index(path, i), $"Groupe « {ids[i]} » inconnu.");
            }
            else if (!found.Applies)
            {
                context.Warn("NTL-LPKG-104", PresetPath.Index(path, i), $"Groupe « {found.Group.Name} » sans contenu pour cette image.");
            }
        }
    }

    private static void CheckConflicts(LinuxCheckContext context)
    {
        var options = context.Options.Packages;
        var removal = LinuxRemovalRequest.Of(context.Options, context.Family ?? LinuxFamily.Unknown, context.Image?.Distribution, context.Image?.Architecture);
        var blocked = removal.Block.Where(b => Pattern().IsMatch(b)).Select(b => new LinuxPackagePattern(b)).ToList();
        for (var i = 0; i < options.Install.Count; i++)
        {
            var name = (options.Install[i] ?? string.Empty).Split('=', '/')[0];
            if (options.Remove.Concat(options.RemoveOnly).Contains(name, StringComparer.Ordinal))
            {
                context.Warn("NTL-LPKG-102", PresetPath.Index("linux.packages.install", i), $"Paquet « {name} » retiré et ajouté.");
            }

            if (blocked.Any(b => b.Matches(name)))
            {
                context.Warn("NTL-LPKG-105", PresetPath.Index("linux.packages.install", i), $"Paquet « {name} » bloqué et ajouté.");
            }
        }
    }

    /// <summary>Noms que les dépôts lus n'ont pas ; un fichier ajouté peut porter le nom demandé.</summary>
    private static void CheckKnown(LinuxCheckContext context)
    {
        var options = context.Options.Packages;
        for (var i = 0; i < options.Install.Count; i++)
        {
            if (Addition().IsMatch(options.Install[i] ?? string.Empty) && !options.Files.Exists(f => IsFileOf(f, options.Install[i])))
            {
                CheckKnown(context, options.Install[i], PresetPath.Index("linux.packages.install", i), "NTL-LPKG-113");
            }
        }

        static bool IsFileOf(string? file, string name) => file is not null && WinPath.GetFileName(file).StartsWith(name.Split('=', ':')[0], StringComparison.Ordinal);
    }

    /// <summary>Avertit si les dépôts lus n'ont pas ce paquet, avec les noms proches.</summary>
    internal static void CheckKnown(LinuxCheckContext context, string name, string path, string code)
    {
        if (context.Packages is { } index && !index.Knows(name))
        {
            context.Warn(code, path, $"Introuvable dans les dépôts : {name}", index.Nearest(name) is { Count: > 0 } nearest ? $"Noms proches : {string.Join(", ", nearest)}." : null);
        }
    }

    /// <summary>Retrait qui casse quelque chose : il est fait, et l'administrateur sait quoi.</summary>
    private static void CheckDangers(LinuxCheckContext context, List<string> lines, string path)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (!Pattern().IsMatch(lines[i] ?? string.Empty) || lines[i][0] == '!')
            {
                continue;
            }

            foreach (var warning in Dangers(lines[i], context.Family ?? LinuxFamily.Debian, context.Image?.Distribution))
            {
                context.Warn("NTL-LPKG-106", PresetPath.Index(path, i), $"« {lines[i]} » : {warning.Notes}", warning.Name);
            }
        }
    }

    /// <summary>Conséquences graves ou gênantes du retrait d'un paquet, d'après le catalogue.</summary>
    public static IEnumerable<LinuxPackageWarning> Dangers(string line, LinuxFamily family, string? distribution)
    {
        ArgumentNullException.ThrowIfNull(line);
        var asked = new LinuxPackagePattern(line);
        var isWildcard = LinuxPackagePattern.IsWildcard(line);
        return asked.IsSection ? [] : KnownDangers.GetOrAdd((family, distribution), Compile)
            .Where(w => w.Packages.Any(p => p.Pattern.Matches(line) || (isWildcard && asked.Matches(p.Name)))).Select(w => w.Warning);

        static List<(LinuxPackageWarning, List<(string, LinuxPackagePattern)>)> Compile((LinuxFamily Family, string? Distribution) image) => LinuxPackageCatalog.Default.Warnings
            .Where(w => w.Risk is RiskLevel.Dangerous or RiskLevel.Risky && !string.IsNullOrEmpty(w.Notes))
            .Select(w => (w, w.Packages.For(image.Family, image.Distribution).Select(p => (p, new LinuxPackagePattern(p))).ToList())).ToList();
    }

    private static void CheckFile(LinuxCheckContext context, string? file, string path)
    {
        var expected = context.Family switch { LinuxFamily.Debian => ".deb", LinuxFamily.RedHat or LinuxFamily.Suse => ".rpm", LinuxFamily.Arch => ".pkg.tar", _ => null };
        var extension = LinuxArguments.Extension(file ?? string.Empty);
        if (string.IsNullOrWhiteSpace(file) || extension.Length > 0 && (expected is null ? !IsPackage(extension) : !extension.StartsWith(expected, StringComparison.OrdinalIgnoreCase)))
        {
            context.Error("NTL-LPKG-107", path, $"« {file} » n'est pas un paquet de cette distribution.");
        }

        static bool IsPackage(string extension) => extension is ".deb" or ".rpm" || extension.StartsWith(".pkg.tar", StringComparison.Ordinal);
    }
}
