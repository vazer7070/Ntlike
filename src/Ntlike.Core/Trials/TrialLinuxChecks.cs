using System.Text;
using System.Text.Json;
using Ntlike.Core.Files;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Trials;

/// <summary>Contrôles d'un Linux essayé, lus sur son disque : personne n'a besoin d'y ouvrir de session.</summary>
internal static class TrialLinuxChecks
{
    private const string PackagesSection = "Paquets";

    /// <summary>Taille au-delà de laquelle un fichier n'est pas fouillé.</summary>
    private const long MaximumSearched = 8 << 20;

    /// <summary>Dossiers où un secret du preset n'a rien à faire une fois l'installation finie.</summary>
    private static readonly string[] SearchedFolders = ["/var/log", "/var/lib/cloud", "/var/lib/ntlike", "/root", "/tmp", "/var/tmp"];

    public static TrialDiskReading Read(TrialPlan plan, ILinuxRoot root, string system, IReadOnlyDictionary<string, string>? searched = null, CancellationToken cancellationToken = default)
    {
        var options = plan.Request.Preset.Linux ?? new LinuxOptions();
        var checks = new List<TrialCheck>();
        var identity = BuildIdentity.ReadLinux(root.ReadText(BuildIdentity.LinuxFile));
        if (plan.Image.BuildId.Length > 0)
        {
            var right = string.Equals(identity?.Id, plan.Image.BuildId, StringComparison.OrdinalIgnoreCase);
            checks.Add(!plan.Request.Preset.Build.ImageIdentity
                ? new TrialCheck(TrialChecks.Image, "Image de cette construction", TrialCheckState.Skipped) { Actual = "le preset ne marque pas l'image" }
                : new TrialCheck(TrialChecks.Image, "Image de cette construction", right ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = plan.Image.BuildId, Actual = identity?.Id ?? "image sans marque" });
        }

        checks.Add(new TrialCheck(TrialChecks.Setup, "Système installé", TrialCheckState.Right) { Actual = system });
        var unfinished = root.Find("/var/lib/ntlike/run.sh") is not null;
        if (unfinished)
        {
            checks.Add(new TrialCheck(TrialChecks.Setup, "Premier démarrage", TrialCheckState.Failed) { Actual = "pas fini" });
        }

        checks.AddRange(Steps(root, "/var/log/ntlike/install/results.json", "Installation"));
        checks.AddRange(Steps(root, "/var/log/ntlike/results.json", "Premier démarrage"));
        checks.AddRange(Identity(options, root));
        cancellationToken.ThrowIfCancellationRequested();
        checks.AddRange(Packages(options.Packages, root, cancellationToken));
        checks.AddRange(Services(options.Services, root, cancellationToken));
        checks.AddRange(Secrets(root, searched, cancellationToken));
        if (options.Domain.Enabled)
        {
            checks.Add(new TrialCheck(TrialChecks.Identity, "Domaine", TrialCheckState.Skipped) { Expected = options.Domain.Domain, Actual = plan.Isolated ? "réseau isolé" : "ne se lit pas sur un disque" });
        }

        return new TrialDiskReading(system, checks) { IsUnfinished = unfinished };
    }

    /// <summary>Étapes de NTLike, telles que <c>run.sh</c> les a notées.</summary>
    private static IEnumerable<TrialCheck> Steps(ILinuxRoot root, string file, string name)
    {
        if (root.ReadText(file) is not { } text)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var checks = new List<TrialCheck>();
            var (done, seconds) = (0, 0);
            foreach (var step in document.RootElement.GetProperty("steps").EnumerateArray())
            {
                var (title, result, message) = (Text(step, "title"), Text(step, "result"), Text(step, "message"));
                seconds += step.TryGetProperty("seconds", out var value) && value.TryGetInt32(out var number) ? number : 0;
                if (result == "failed")
                {
                    checks.Add(new TrialCheck(TrialChecks.Setup, title, TrialCheckState.Failed) { Actual = ShortText.Cut(message.Length > 0 ? message : "échec", 200), Detail = message });
                }
                else
                {
                    done++;
                }
            }

            if (checks.Count == 0)
            {
                checks.Add(new TrialCheck(TrialChecks.Setup, name, TrialCheckState.Right) { Actual = $"{done} étape{(done > 1 ? "s" : string.Empty)}, {TrialText.Duration(seconds)}" });
            }

            return checks;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [new TrialCheck(TrialChecks.Setup, name, TrialCheckState.Review) { Actual = "journal illisible", Detail = file + "\n" + ex.Message }];
        }

        static string Text(JsonElement step, string property) => step.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
    }

    private static IEnumerable<TrialCheck> Identity(LinuxOptions options, ILinuxRoot root)
    {
        var identity = options.Identity;
        if (identity.HostName?.Trim() is { Length: > 0 } name && !name.Contains('{', StringComparison.Ordinal))
        {
            var actual = root.ReadText("/etc/hostname")?.Trim() ?? string.Empty;
            yield return new TrialCheck(TrialChecks.Identity, "Nom", string.Equals(actual, name, StringComparison.OrdinalIgnoreCase) || string.Equals(actual, name.Split('.')[0], StringComparison.OrdinalIgnoreCase) ? TrialCheckState.Right : TrialCheckState.Failed)
            {
                Expected = name,
                Actual = actual,
            };
        }

        if (identity.TimeZone?.Trim() is { Length: > 0 } zone)
        {
            var link = root.Find("/etc/localtime", follow: false)?.LinkTarget ?? string.Empty;
            var actual = link.Contains("zoneinfo/", StringComparison.Ordinal) ? link[(link.IndexOf("zoneinfo/", StringComparison.Ordinal) + 9)..] : root.ReadText("/etc/timezone")?.Trim() ?? string.Empty;
            yield return new TrialCheck(TrialChecks.Region, "Fuseau horaire", actual == zone ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = zone, Actual = actual };
        }

        if (identity.Language?.Trim() is { Length: > 0 } language)
        {
            var text = root.ReadText("/etc/locale.conf") ?? root.ReadText("/etc/default/locale") ?? string.Empty;
            var actual = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("LANG=", StringComparison.Ordinal))?[5..].Trim('"', '\'') ?? string.Empty;
            yield return new TrialCheck(TrialChecks.Region, "Langue", Normal(actual) == Normal(language) ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = language, Actual = actual };
        }

        var accounts = Lines(root, "/etc/passwd").Select(l => l.Split(':')).Where(f => f.Length > 2).Select(f => f[0]).ToHashSet(StringComparer.Ordinal);
        var administrators = Lines(root, "/etc/group").Select(l => l.Split(':')).Where(f => f.Length > 3 && f[0] is "sudo" or "wheel" or "admin").SelectMany(f => f[3].Split(',')).Select(m => m.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var account in identity.Accounts.Where(a => a.Name.Trim().Length > 0))
        {
            var user = account.Name.Trim();
            var exists = accounts.Contains(user);
            var isRight = exists && (!account.Administrator || administrators.Contains(user) || root.List("/etc/sudoers.d").Any(f => root.ReadText("/etc/sudoers.d/" + f.Name)?.Contains(user, StringComparison.Ordinal) == true));
            yield return new TrialCheck(TrialChecks.Accounts, user, isRight ? TrialCheckState.Right : TrialCheckState.Failed)
            {
                Expected = account.Administrator ? "administrateur" : "utilisateur",
                Actual = !exists ? "absent" : isRight && account.Administrator ? "administrateur" : "utilisateur",
            };
        }

        foreach (var user in identity.RemoveAccounts.Select(a => a.Trim()).Where(accounts.Contains))
        {
            yield return new TrialCheck(TrialChecks.Accounts, user, TrialCheckState.Failed) { Expected = "retiré", Actual = "présent" };
        }

        static string Normal(string value) => value.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
    }

    private static IEnumerable<TrialCheck> Packages(LinuxPackageOptions options, ILinuxRoot root, CancellationToken cancellationToken)
    {
        var added = options.Install.Select(Name).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var removed = options.Remove.Concat(options.RemoveOnly).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            yield break;
        }

        var inventory = LinuxPackageInventory.Read(root, cancellationToken: cancellationToken);
        if (!inventory.IsRead)
        {
            yield return new TrialCheck(PackagesSection, "Paquets", TrialCheckState.Review) { Actual = "liste illisible" };
            yield break;
        }

        var installed = inventory.Packages.Select(p => p.Name.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
        foreach (var name in added.Where(n => !installed.Contains(n)))
        {
            yield return new TrialCheck(PackagesSection, name, TrialCheckState.Failed) { Expected = "installé", Actual = "absent" };
        }

        // Une ligne « ! » sort du choix ce que les lignes précédentes y ont mis.
        var left = new HashSet<string>(StringComparer.Ordinal);
        var patterns = removed.Select(p => new LinuxPackagePattern(p, options.Languages)).ToList();
        foreach (var pattern in patterns)
        {
            foreach (var package in inventory.Packages.Where(pattern.Matches))
            {
                _ = pattern.IsExcluded ? left.Remove(package.Name) : left.Add(package.Name);
            }
        }

        foreach (var name in left.Order(StringComparer.Ordinal))
        {
            yield return new TrialCheck(PackagesSection, name, TrialCheckState.Failed) { Expected = "retiré", Actual = "présent" };
        }

        var present = added.Count(installed.Contains);
        var absent = patterns.Count(p => !p.IsExcluded && !inventory.Packages.Any(k => left.Contains(k.Name) && p.Matches(k)));
        if (present + absent > 0)
        {
            yield return new TrialCheck(PackagesSection, "Conforme au preset", TrialCheckState.Right) { Actual = string.Join(", ", new[] { Count(present, "ajouté"), Count(absent, "retiré") }.Where(t => t.Length > 0)) };
        }

        static string Count(int count, string word) => count == 0 ? string.Empty : $"{count} {word}{(count > 1 ? "s" : string.Empty)}";

        // Une version, une suite, un groupe ou une tâche n'est pas un nom de paquet.
        static string? Name(string text)
        {
            var name = text.Trim().Split('=', '/')[0].Trim();
            return name.Length == 0 || name.StartsWith('@') || name.EndsWith('^') || name.Contains(':', StringComparison.Ordinal) || LinuxPackagePattern.IsWildcard(name) ? null : name;
        }
    }

    private static IEnumerable<TrialCheck> Services(LinuxServiceOptions options, ILinuxRoot root, CancellationToken cancellationToken)
    {
        if (options.Enable.Count + options.Disable.Count + options.Mask.Count == 0)
        {
            yield break;
        }

        var inventory = LinuxServiceInventory.Read(root, cancellationToken);
        foreach (var (names, isRight, expected) in new (List<string>, Func<LinuxUnitState, bool>, string)[]
        {
            (options.Enable, s => s is LinuxUnitState.Enabled or LinuxUnitState.Static, "activée"),
            (options.Disable, s => s is not LinuxUnitState.Enabled, "désactivée"),
            (options.Mask, s => s == LinuxUnitState.Masked, "bloquée"),
        })
        {
            foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()))
            {
                var units = inventory.Match(name).ToList();
                var wrong = units.Where(u => !isRight(u.State)).ToList();
                yield return new TrialCheck(TrialChecks.ServicesSection, name, units.Count == 0 ? TrialCheckState.Review : wrong.Count == 0 ? TrialCheckState.Right : TrialCheckState.Failed)
                {
                    Expected = expected,
                    Actual = units.Count == 0 ? "absente" : wrong.Count == 0 ? expected
                        : string.Join(", ", wrong.Select(u => $"{u.Name} {u.State switch { LinuxUnitState.Enabled => "activée", LinuxUnitState.Masked => "bloquée", _ => "désactivée" }}")),
                };
            }
        }
    }

    private static IEnumerable<TrialCheck> Secrets(ILinuxRoot root, IReadOnlyDictionary<string, string>? searched, CancellationToken cancellationToken)
    {
        // Une empreinte ($6$…) est à sa place dans le système.
        var wanted = (searched ?? new Dictionary<string, string>()).Where(s => !s.Value.StartsWith('$')).Select(s => (s.Key, Value: Encoding.UTF8.GetBytes(s.Value))).ToList();
        if (wanted.Count == 0)
        {
            yield break;
        }

        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (path, entry) in SearchedFolders.SelectMany(root.Walk).Where(f => f.Entry is { Type: LinuxEntryType.File, Size: > 0 and <= MaximumSearched }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = root.OpenRead(path);
            using var content = new MemoryStream();
            stream.CopyTo(content);
            foreach (var (name, value) in wanted.Where(w => content.GetBuffer().AsSpan(0, (int)content.Length).IndexOf(w.Value) >= 0))
            {
                if (!found.TryGetValue(name, out var places))
                {
                    found[name] = places = [];
                }

                places.Add(path);
            }
        }

        foreach (var (name, places) in found)
        {
            yield return new TrialCheck(TrialChecks.Security, name, TrialCheckState.Failed) { Actual = "présent : " + places[0], Detail = string.Join('\n', places) };
        }

        if (found.Count == 0)
        {
            yield return new TrialCheck(TrialChecks.Security, "Secrets du preset", TrialCheckState.Right) { Actual = $"{wanted.Count} cherché{(wanted.Count > 1 ? "s" : string.Empty)} dans les journaux et les dossiers de NTLike, aucun trouvé" };
        }
    }

    private static string[] Lines(ILinuxRoot root, string path) => (root.ReadText(path) ?? string.Empty).Split('\n');
}
