using System.Text.RegularExpressions;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôts de paquets ajoutés, retirés, désactivés et remplacés par un miroir.</summary>
public sealed partial class LinuxRepositoryModule : LinuxModule
{
    /// <summary>Nom de fichier qu'apt, dnf et zypper acceptent tous.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"^(https?|ftp|file|cdrom|mirror(\+[a-z]+)?|s3|copr|dir)://?\S+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"^ppa:[a-z0-9][a-z0-9+.-]*(/[a-z0-9][a-z0-9+.-]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Ppa();

    /// <summary>Une empreinte, ou plusieurs séparées par « , » ou « ; ».</summary>
    [GeneratedRegex(@"^([0-9A-Fa-f]{40}|[0-9A-Fa-f]{64})([,;]([0-9A-Fa-f]{40}|[0-9A-Fa-f]{64}))*$", RegexOptions.CultureInvariant)]
    private static partial Regex Fingerprint();

    /// <summary>Suite ou section : un mot, avec « / » pour une suite qui est un chemin.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9./{][A-Za-z0-9+._:/{}-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    public override string Section => "repositories";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var repositories = options.Repositories;
        return
        [
            .. LinuxModules.Count(repositories.Add.Count, "dépôt ajouté", "dépôts ajoutés"),
            .. LinuxModules.Count(repositories.Remove.Count, "dépôt retiré", "dépôts retirés"),
            .. LinuxModules.Count(repositories.Disable.Count, "dépôt désactivé", "dépôts désactivés"),
            .. LinuxModules.Count(repositories.Enable.Count, "dépôt activé", "dépôts activés"),
            .. string.IsNullOrWhiteSpace(repositories.Mirror) && string.IsNullOrWhiteSpace(repositories.SecurityMirror) ? Array.Empty<string>() : ["miroir"],
        ];
    }

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Repositories;
        for (var i = 0; i < options.Add.Count; i++)
        {
            CheckRepository(context, options.Add[i], PresetPath.Index("linux.repositories.add", i), options.Add.Take(i).ToList());
        }

        CheckMirror(context, options.Mirror, "linux.repositories.mirror");
        CheckMirror(context, options.SecurityMirror, "linux.repositories.securityMirror");
        CheckWords(context, options.Suites, "linux.repositories.suites");
        CheckWords(context, options.Components, "linux.repositories.components");
        if (options.Components.Count > 0 && context.Family is { } family and not LinuxFamily.Debian)
        {
            context.Warn("NTL-LREP-111", "linux.repositories.components", "Les sections n'existent que dans les dépôts deb.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Repositories;
        if (options.Remove.Count + options.Disable.Count + options.Enable.Count > 0)
        {
            var body = new List<string>();
            Call(body, "ntl_repositories_change remove", options.Remove);
            Call(body, "ntl_repositories_change disable", options.Disable);
            Call(body, "ntl_repositories_change enable", options.Enable);
            yield return Step(
                "repositories-remove", "Dépôts retirés, désactivés ou activés", string.Join('\n', body),
                [.. options.Remove.Select(r => "Retirer " + r), .. options.Disable.Select(d => "Désactiver " + d), .. options.Enable.Select(e => "Activer " + e)]);
        }

        if (options.Suites.Count + options.Components.Count > 0)
        {
            var body = new List<string>();
            Call(body, "ntl_repositories_suites", options.Suites);
            Call(body, "ntl_repositories_components", options.Components);
            yield return Step("repositories-suites", "Suites et sections des dépôts", string.Join('\n', body), [.. options.Suites, .. options.Components]);
        }

        // Sans système racine, ces étapes tournent sur le poste : un miroir de construction n'y sert pas.
        var mirrors = (options.MirrorBuildOnly && !context.Image.HasRoot ? [] : new[] { options.Mirror, options.SecurityMirror }).Select(m => m?.Trim() ?? string.Empty).ToList();
        if (mirrors.Any(m => m.Length > 0))
        {
            var body = new List<string>();
            Call(body, "ntl_repositories_mirror", [.. mirrors, options.MirrorBuildOnly ? "no" : "yes"]);
            yield return Step("repositories-mirror", "Miroir de la distribution", body[0], [.. mirrors.Where(m => m.Length > 0)]);
        }

        foreach (var step in options.Add.Select((r, i) => Add(context, r, i + 1)))
        {
            yield return step;
        }

        if (options.Add.Any(IsBuildOnly) || (options.MirrorBuildOnly && mirrors.Any(m => m.Length > 0)))
        {
            yield return new LinuxStep
            {
                Name = "repositories-finish",
                Title = "Dépôts de construction retirés",
                Phase = PlanPhase.Cleanup,
                Stage = LinuxStage.LastRemovals,
                Body = "ntl_repositories_finish",
            };
        }
    }

    /// <summary>Le dépôt ne peut servir qu'à la construction : il est demandé ainsi, ou se trouve sur l'ordinateur.</summary>
    public static bool IsBuildOnly(LinuxRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return repository.BuildOnly || (LinuxArguments.IsHostPath(repository.Url.Trim()) && LinuxArguments.Extension(repository.Url.Trim()).Length == 0);
    }

    private static LinuxStep Step(string name, string title, string body, IReadOnlyList<string> lines) => new()
    {
        Name = name,
        Title = title,
        Phase = PlanPhase.Settings,
        Stage = LinuxStage.Repositories,
        Lines = lines,
        Body = body,
    };

    private static void Call(List<string> body, string function, List<string> values)
    {
        if (values.Count > 0)
        {
            body.Add($"{function} {string.Join(' ', values.Select(LinuxShell.Quote))}");
        }
    }

    private static LinuxStep Add(LinuxPlanContext context, LinuxRepository repository, int number)
    {
        var arguments = new List<string>();
        var inputs = new List<LinuxInput>();
        var url = repository.Url.Trim();
        LinuxArguments.Add(arguments, "name", repository.Name);
        if (LinuxArguments.IsHostPath(url))
        {
            // Un dossier est lu par les étapes qui posent des paquets : il leur reste visible, sous un nom qu'aucun autre dépôt n'emploie.
            var extension = LinuxArguments.Extension(url);
            var input = new LinuxInput($"depot-{number}{extension}", context.HostPath(url)) { Stays = extension.Length == 0 };
            inputs.Add(input);
            LinuxArguments.Add(arguments, "url", "input:" + input.Name);
        }
        else
        {
            LinuxArguments.Add(arguments, "url", url);
        }

        LinuxArguments.Add(arguments, "suite", repository.Suite);
        LinuxArguments.Add(arguments, "component", repository.Components);
        LinuxArguments.Add(arguments, "architecture", repository.Architectures);
        if (repository.Key?.Trim() is { Length: > 0 } key)
        {
            if (LinuxArguments.IsHostPath(key))
            {
                LinuxArguments.Add(arguments, "keyfile", LinuxArguments.Input(inputs, context, "cle", key));
            }
            else
            {
                LinuxArguments.Add(arguments, "key", key);
            }
        }

        LinuxArguments.Add(arguments, "fingerprint", Compact(repository.Fingerprint));
        LinuxArguments.Add(arguments, "signature", repository.Signature.ToString().ToLowerInvariant());
        LinuxArguments.Add(arguments, "priority", repository.Priority?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        LinuxArguments.Add(arguments, "enabled", repository.Enabled ? null : "no");
        LinuxArguments.Add(arguments, "build", IsBuildOnly(repository) ? "yes" : null);

        // Les paquets de certains éditeurs ajoutent eux-mêmes leur dépôt une seconde fois.
        if (LinuxPackageCatalog.Default.Repository(repository.Name)?.For(context.Image.Family) is { } vendor)
        {
            LinuxArguments.Add(arguments, "emptyfile", vendor.EmptyFile);
            LinuxArguments.Add(arguments, "debconf", vendor.Debconf);
        }

        return new LinuxStep
        {
            Name = "repositories-add",
            Title = $"Dépôt « {repository.Name} »",
            Phase = PlanPhase.Settings,
            Stage = LinuxStage.Repositories,
            Lines = [url],
            Body = "ntl_repository_add \"$@\"",
            Arguments = arguments,
            Inputs = inputs,
            NeedsNetwork = inputs.Count == 0,
        };
    }

    private static string Compact(string? fingerprint) => string.Concat((fingerprint ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != ':'));

    private static void CheckRepository(LinuxCheckContext context, LinuxRepository repository, string path, List<LinuxRepository> before)
    {
        var url = repository.Url?.Trim() ?? string.Empty;
        if (!RepositoryName().IsMatch(repository.Name ?? string.Empty))
        {
            context.Error("NTL-LREP-101", path + ".name", $"Nom de dépôt « {repository.Name} » impossible.", "Lettres, chiffres, point, tiret et souligné.");
        }
        else if (before.Any(r => r.Name == repository.Name))
        {
            context.Error("NTL-LREP-102", path + ".name", $"Deux dépôts nommés « {repository.Name} ».");
        }

        var isPpa = url.StartsWith("ppa:", StringComparison.Ordinal);
        var isPath = LinuxArguments.IsHostPath(url);
        if (isPpa ? !Ppa().IsMatch(url) : !isPath && !Address().IsMatch(url))
        {
            context.Error("NTL-LREP-103", path + ".url", url.Length == 0 ? $"Dépôt « {repository.Name} » sans adresse." : $"Adresse de dépôt « {url} » impossible.");
            return;
        }

        if (context.Family is { } family && Mismatch(family, url) is { } reason)
        {
            context.Error("NTL-LREP-104", path + ".url", $"Dépôt « {repository.Name} » : {reason}.");
        }
        else if (isPpa && context.Image?.Distribution == "debian")
        {
            context.Warn("NTL-LREP-105", path + ".url", $"« {url} » est fait pour Ubuntu, pas pour Debian.");
        }

        if (before.Any(r => r.Url?.Trim() == url && r.Suite == repository.Suite))
        {
            context.Warn("NTL-LREP-106", path + ".url", $"Adresse déjà ajoutée : {url}");
        }

        CheckKey(context, repository, path, url, isPpa);
        CheckWords(context, [.. repository.Components], path + ".components");
        CheckWords(context, [.. repository.Architectures], path + ".architectures");
        if (!string.IsNullOrWhiteSpace(repository.Suite) && !Word().IsMatch(repository.Suite.Trim()))
        {
            context.Error("NTL-LREP-110", path + ".suite", $"« {repository.Suite} » impossible dans un dépôt.");
        }
    }

    private static void CheckKey(LinuxCheckContext context, LinuxRepository repository, string path, string url, bool isPpa)
    {
        var fingerprint = Compact(repository.Fingerprint);
        if (fingerprint.Length > 0 && !Fingerprint().IsMatch(fingerprint))
        {
            context.Error("NTL-LREP-107", path + ".fingerprint", $"Empreinte de « {repository.Name} » impossible : 40 ou 64 chiffres hexadécimaux.");
        }

        // Un fichier .repo ou un paquet de dépôt apporte sa propre clé.
        var bringsKey = LinuxArguments.Extension(url).Length > 0;
        if (string.IsNullOrWhiteSpace(repository.Key))
        {
            if (!isPpa && !bringsKey && !(LinuxArguments.IsHostPath(url) || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
            {
                context.Warn("NTL-LREP-108", path + ".key", $"Dépôt « {repository.Name} » sans clé : ses paquets ne sont pas vérifiés.");
            }
            else if (bringsKey && fingerprint.Length == 0 && !LinuxArguments.IsHostPath(url))
            {
                context.Warn("NTL-LREP-109", path + ".fingerprint", $"Dépôt « {repository.Name} » : clé acceptée sans empreinte attendue.");
            }
        }
        else if (fingerprint.Length == 0)
        {
            context.Warn("NTL-LREP-109", path + ".fingerprint", $"Dépôt « {repository.Name} » : clé acceptée sans empreinte attendue.");
        }
    }

    /// <summary>Raison pour laquelle une famille ne sait pas lire ce dépôt.</summary>
    private static string? Mismatch(LinuxFamily family, string url)
    {
        var extension = LinuxArguments.Extension(url);
        return (family, extension) switch
        {
            (LinuxFamily.Debian, ".repo" or ".rpm") => "format rpm dans une image deb",
            (LinuxFamily.RedHat or LinuxFamily.Suse, ".deb") => "format deb dans une image rpm",
            (LinuxFamily.Arch, ".repo" or ".rpm" or ".deb") => "format inconnu de pacman",
            (not LinuxFamily.Debian, _) when url.StartsWith("ppa:", StringComparison.Ordinal) => "un PPA ne sert qu'à Ubuntu",
            _ => null,
        };
    }

    private static void CheckMirror(LinuxCheckContext context, string? mirror, string path)
    {
        if (!string.IsNullOrWhiteSpace(mirror) && !Address().IsMatch(mirror.Trim()))
        {
            context.Error("NTL-LREP-103", path, $"Adresse de miroir « {mirror} » impossible.");
        }
    }

    private static void CheckWords(LinuxCheckContext context, List<string> words, string path)
    {
        for (var i = 0; i < words.Count; i++)
        {
            if (!Word().IsMatch(words[i] ?? string.Empty))
            {
                context.Error("NTL-LREP-110", PresetPath.Index(path, i), $"« {words[i]} » impossible dans un dépôt.");
            }
        }
    }
}
