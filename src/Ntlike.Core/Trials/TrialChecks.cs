using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>
/// Contrôles d'un Windows essayé : ce que la machine dit, comparé à ce que le preset demande. Rien n'est contrôlé deux fois : le rapport de
/// l'ordinateur et la comparaison avec le preset sont ceux d'un vrai poste.
/// </summary>
internal static partial class TrialChecks
{
    public const string Image = "Image", Setup = "Installation", Identity = "Nom et domaine", Accounts = "Comptes", Region = "Région", Kept = "Fonctions gardées",
        SoftwareSection = "Logiciels", ServicesSection = "Services", Drivers = "Pilotes", Security = "Secrets", SystemSection = "Système", Disks = "Disques", MaintenanceSection = "Maintenance";

    private const string Isolated = "réseau isolé";

    /// <summary>Espace libre en dessous duquel les mises à jour manquent de place.</summary>
    private const long LowSpace = 5L << 30;

    /// <summary>Contrôles faits dans la machine.</summary>
    /// <param name="plan">Essai.</param>
    /// <param name="scenario">Scénario de cette machine.</param>
    /// <param name="facts">Ce que la machine a dit.</param>
    /// <param name="inputs">Fichiers du preset, pour savoir ce qui est attendu.</param>
    /// <param name="source">Ce que l'image d'origine avait des fonctions protégées (<see cref="SourceOf"/>).</param>
    public static IReadOnlyList<TrialCheck> Windows(TrialPlan plan, TrialScenario scenario, TrialFacts facts, IPlanInputs? inputs = null, ProtectedImageContent? source = null)
    {
        var checks = new List<TrialCheck>();
        var preset = plan.Request.Preset;
        var report = ComputerReport.Parse(facts.Report);
        checks.AddRange(ImageOf(plan, facts));
        checks.AddRange(EditionOf(plan, facts.Edition));
        checks.AddRange(SetupOf(plan, facts, report));
        checks.AddRange(IdentityOf(plan, facts, report));
        if (OwnAnswer(plan))
        {
            checks.AddRange(AccountsOf(preset, facts));
            checks.AddRange(RegionOf(preset.Unattend, facts));
        }

        checks.AddRange(ComparisonOf(plan, InstalledComparison.Parse(facts.Comparison), inputs));
        checks.AddRange(KeptOf(preset, facts, source));
        checks.AddRange(SoftwareOf(plan, report));
        checks.AddRange(ServicesOf(facts));
        checks.AddRange(DriversOf(report));
        checks.AddRange(SecretsOf(plan, facts, report));
        checks.AddRange(SystemOf(plan, scenario, facts));
        checks.AddRange(OthersOf(plan, report));
        return checks;
    }

    /// <summary>Contrôles faits sur le disque d'une machine éteinte.</summary>
    /// <param name="plan">Essai.</param>
    /// <param name="found">Ce que le disque dit : marque de la construction et édition.</param>
    /// <param name="comparison">Comparaison avec le preset ; null si le disque n'a pas pu être lu.</param>
    /// <param name="reason">Pourquoi la machine n'a pas été contrôlée en marche.</param>
    /// <param name="inputs">Fichiers du preset.</param>
    public static IReadOnlyList<TrialCheck> Offline(TrialPlan plan, TrialFacts found, InstalledComparison? comparison, string reason, IPlanInputs? inputs = null) =>
    [
        .. ImageOf(plan, found),
        .. EditionOf(plan, found.Edition),
        .. ComparisonOf(plan, comparison, inputs),
        .. new[] { Setup, Accounts, Kept, SoftwareSection, Drivers, Security, SystemSection }.Where(s => s != Kept || plan.Request.Preset.Components?.Protect is { Count: > 0 }).Select(s => new TrialCheck(s, "Contrôle en marche", TrialCheckState.Skipped) { Actual = reason }),
    ];

    /// <summary>Le disque de données est-il resté tel quel ?</summary>
    public static TrialCheck DataDisk(string before, string after) => before.Length > 0 && string.Equals(before, after, StringComparison.Ordinal)
        ? new TrialCheck(Disks, "Second disque intact", TrialCheckState.Right)
        : new TrialCheck(Disks, "Second disque intact", TrialCheckState.Failed) { Actual = before.Length == 0 ? "non lu avant l'installation" : "contenu changé", Detail = $"Avant :\n{before}\n\nAprès :\n{after}" };

    /// <summary>Mise à jour et capacité ajoutées.</summary>
    public static IEnumerable<TrialCheck> Maintenance(TrialMaintenance maintenance, string? versionAfterRestart)
    {
        foreach (var part in maintenance.Parts)
        {
            yield return new TrialCheck(MaintenanceSection, part.Name, part.Done ? TrialCheckState.Right : TrialCheckState.Failed)
            {
                Actual = part.Done ? "installé en " + TrialText.Duration(part.Seconds) : ShortText.Cut(part.Message, 200),
                Detail = part.Done ? string.Empty : part.Message,
            };
        }

        if (maintenance.Parts.Any(p => p is { Done: true, Restart: true }) && versionAfterRestart is null)
        {
            yield return new TrialCheck(MaintenanceSection, "Redémarrage après la maintenance", TrialCheckState.Failed) { Actual = "la machine n'a plus répondu" };
        }
        else if (versionAfterRestart is not null)
        {
            yield return new TrialCheck(MaintenanceSection, "Redémarrage après la maintenance", TrialCheckState.Right)
            {
                Actual = maintenance.Before.Length > 0 && versionAfterRestart != maintenance.Before ? $"{maintenance.Before} devient {versionAfterRestart}" : versionAfterRestart,
            };
        }
    }

    /// <summary>Écarte du résultat les contrôles que l'utilisateur ne veut pas compter ; ils restent montrés.</summary>
    public static IReadOnlyList<TrialCheck> Ignore(IEnumerable<TrialCheck> checks, IEnumerable<string?>? patterns)
    {
        var wanted = (patterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).Select(p => Wildcard.HasWildcards(p) ? p : $"*{p}*").ToList();
        return [.. checks.Select(c => c.State is TrialCheckState.Failed or TrialCheckState.Review && (Wildcard.IsMatchAny(c.Name, wanted) || Wildcard.IsMatchAny($"{c.Section} : {c.Name}", wanted))
            ? c with { State = TrialCheckState.Skipped, Ignored = true }
            : c)];
    }

    /// <summary>L'installation a suivi le fichier de réponses du preset.</summary>
    private static bool OwnAnswer(TrialPlan plan) => plan.Answer != TrialAnswer.Minimal && plan.Request.Preset.Unattend is { Enabled: true } unattend && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);

    private static IEnumerable<TrialCheck> ImageOf(TrialPlan plan, TrialFacts facts)
    {
        var expected = plan.Image.BuildId;
        if (plan.Image.Kind == TrialMediaKind.Network)
        {
            // Le serveur a donné l'image qu'il a : rien ne dit qu'il a reçu la dernière.
            var last = plan.Request.Build?.Id ?? string.Empty;
            var given = facts.BuildId.Length == 0 ? "image sans marque" : facts.BuildId;
            yield return !plan.Request.Preset.Build.ImageIdentity || (last.Length == 0 && facts.BuildId.Length == 0) ? new TrialCheck(Image, "Image installée par le réseau", TrialCheckState.Skipped) { Actual = given }
                : new TrialCheck(Image, "Image installée par le réseau", Same(facts.BuildId, last) ? TrialCheckState.Right : TrialCheckState.Review) { Expected = last, Actual = given };
            yield break;
        }

        if (expected.Length == 0)
        {
            yield break;
        }

        if (!plan.Request.Preset.Build.ImageIdentity)
        {
            yield return new TrialCheck(Image, "Image de cette construction", TrialCheckState.Skipped) { Actual = "le preset ne marque pas l'image" };
        }
        else if (string.Equals(facts.BuildId, expected, StringComparison.OrdinalIgnoreCase))
        {
            yield return new TrialCheck(Image, "Image de cette construction", TrialCheckState.Right) { Actual = expected };
        }
        else
        {
            yield return new TrialCheck(Image, "Image de cette construction", TrialCheckState.Failed) { Expected = expected, Actual = facts.BuildId.Length == 0 ? "image sans marque" : facts.BuildId };
        }
    }

    /// <summary>L'édition installée est celle que l'essai a choisie, ou que le fichier de réponses du preset désigne.</summary>
    private static IEnumerable<TrialCheck> EditionOf(TrialPlan plan, string installed)
    {
        if (plan.Edition is not { EditionId: { Length: > 0 } expected } edition)
        {
            yield break;
        }

        // Une clé de produit peut faire passer Windows à une autre édition.
        var hasKey = plan.Answer != TrialAnswer.Minimal && !string.IsNullOrWhiteSpace(plan.Request.Preset.Unattend.ProductKey);
        yield return installed.Length == 0 ? new TrialCheck(Setup, "Édition", TrialCheckState.Review) { Expected = expected, Actual = "non lue" }
            : new TrialCheck(Setup, "Édition", Same(installed, expected) ? TrialCheckState.Right : hasKey ? TrialCheckState.Review : TrialCheckState.Failed)
            {
                Expected = $"{expected} ({edition.Name})",
                Actual = installed,
            };
    }

    private static IEnumerable<TrialCheck> SetupOf(TrialPlan plan, TrialFacts facts, ComputerReport? report)
    {
        yield return new TrialCheck(Setup, "Windows installé", TrialCheckState.Right) { Actual = $"{facts.System} {facts.Version}".Trim() };
        if (report is null || IsForeign(report))
        {
            yield break;
        }

        foreach (var phase in report.Phases.Where(p => !p.Reference && !p.Name.StartsWith("Snapin", StringComparison.Ordinal)))
        {
            yield return new TrialCheck(Setup, phase.Name switch { "PostSetup" => "Post-installation", "FirstLogon" => "Première session", var other => other }, phase.ExitCode == 3 ? TrialCheckState.Failed : TrialCheckState.Right)
            {
                Actual = phase.ExitCode == 3 ? "arrêtée par une erreur"
                    : TrialText.Duration(phase.Seconds) + (phase.Restarts > 0 ? $", {phase.Restarts} redémarrage{(phase.Restarts > 1 ? "s" : string.Empty)}" : string.Empty),
            };
        }

        foreach (var step in facts.Repeated)
        {
            yield return new TrialCheck(Setup, "Étape faite deux fois", TrialCheckState.Review) { Actual = step };
        }
    }

    private static IEnumerable<TrialCheck> IdentityOf(TrialPlan plan, TrialFacts facts, ComputerReport? report)
    {
        var preset = plan.Request.Preset;

        // Le nom fixe du preset essayé l'emporte : le rapport de la machine porte celui du preset dont son image est faite.
        if (plan.Answer == TrialAnswer.Minimal)
        {
            yield return new TrialCheck(Identity, "Nom", TrialCheckState.Skipped) { Actual = "installation sans le fichier de réponses du preset" };
        }
        else if ((ComputerReportScript.FixedName(preset) is { Length: > 0 } name ? name : report?.Name.Expected) is { Length: > 0 } expected)
        {
            var actual = report is { Name.Current.Length: > 0 } ? report.Name.Current : facts.Name;
            yield return new TrialCheck(Identity, "Nom", string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = expected, Actual = actual };
        }

        var join = DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain);
        if (join.Mode is DomainJoinMode.None or DomainJoinMode.Workgroup || string.IsNullOrWhiteSpace(join.Domain))
        {
            yield break;
        }

        var domain = join.Domain.Trim();
        if (report is { Domain.Joined: true })
        {
            var right = Same(report.Domain.Name, domain) || report.Domain.Name.StartsWith(domain + ".", StringComparison.OrdinalIgnoreCase);
            yield return new TrialCheck(Identity, "Domaine", right ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = domain, Actual = report.Domain.Name };
            if (right)
            {
                yield return new TrialCheck(Identity, "Canal sécurisé", report.Domain.Channel switch { true => TrialCheckState.Right, false => TrialCheckState.Failed, _ => TrialCheckState.Skipped })
                {
                    Actual = report.Domain.Channel switch { true => string.Empty, false => "non établi", _ => "non lu" },
                };
            }

            if (join.OrganizationalUnit?.Trim() is { Length: > 0 } unit && right)
            {
                yield return new TrialCheck(Identity, "Unité d'organisation", report.Domain.Unit.Length == 0 ? TrialCheckState.Skipped : Same(report.Domain.Unit.Replace(", ", ",", StringComparison.Ordinal), unit.Replace(", ", ",", StringComparison.Ordinal)) ? TrialCheckState.Right : TrialCheckState.Failed)
                {
                    Expected = unit,
                    Actual = report.Domain.Unit.Length == 0 ? "connue après la première stratégie de groupe" : report.Domain.Unit,
                };
            }
        }
        else
        {
            yield return plan.Isolated
                ? new TrialCheck(Identity, "Domaine", TrialCheckState.Skipped) { Expected = domain, Actual = Isolated }
                : new TrialCheck(Identity, "Domaine", report is null ? TrialCheckState.Skipped : TrialCheckState.Failed) { Expected = domain, Actual = report is null ? "non lu" : "non joint" };
        }
    }

    private static IEnumerable<TrialCheck> AccountsOf(Preset preset, TrialFacts facts)
    {
        foreach (var wanted in (preset.Unattend.LocalAccounts ?? []).Where(a => !string.IsNullOrWhiteSpace(a?.Name)))
        {
            var actual = facts.Accounts.FirstOrDefault(a => Same(a.Name, wanted.Name));
            var kind = wanted.IsAdministrator ? "administrateur" : "utilisateur";
            yield return new TrialCheck(Accounts, wanted.Name.Trim(), actual is { Enabled: true } && actual.Administrator == wanted.IsAdministrator ? TrialCheckState.Right : TrialCheckState.Failed)
            {
                Expected = kind,
                Actual = actual switch { null => "absent", { Enabled: false } => "désactivé", { Administrator: true } => "administrateur", _ => "utilisateur" },
            };
        }
    }

    private static IEnumerable<TrialCheck> RegionOf(UnattendOptions unattend, TrialFacts facts)
    {
        TrialCheck? Compare(string name, string? expected, string actual) => string.IsNullOrWhiteSpace(expected) || actual.Length == 0 ? null
            : new TrialCheck(Region, name, Same(expected, actual) ? TrialCheckState.Right : TrialCheckState.Failed) { Expected = expected.Trim(), Actual = actual };
        return new[]
        {
            Compare("Langue des programmes anciens", unattend.SystemLocale, facts.SystemLocale),
            Compare("Fuseau horaire", unattend.TimeZone, facts.TimeZone),
            string.IsNullOrWhiteSpace(unattend.UILanguage) || facts.Languages.Count == 0 ? null
                : new TrialCheck(Region, "Langue de Windows", facts.Languages.Contains(unattend.UILanguage.Trim(), StringComparer.OrdinalIgnoreCase) ? TrialCheckState.Right : TrialCheckState.Failed)
                {
                    Expected = unattend.UILanguage.Trim(),
                    Actual = string.Join(", ", facts.Languages),
                },
        }.OfType<TrialCheck>();
    }

    /// <summary>Chaque différence est un échec ; une section sans différence dit combien d'éléments elle a.</summary>
    private static IEnumerable<TrialCheck> ComparisonOf(TrialPlan plan, InstalledComparison? comparison, IPlanInputs? inputs)
    {
        var expected = Expected(plan.Request.Preset, inputs);
        if (comparison is null)
        {
            if (expected.Count > 0)
            {
                yield return new TrialCheck(SystemSection, "Comparaison avec le preset", TrialCheckState.Review) { Actual = "non faite" };
            }

            yield break;
        }

        foreach (var section in comparison.Sections())
        {
            foreach (var difference in section.Where(d => d.Section is not ReportSections.Software))
            {
                yield return new TrialCheck(section.Key, difference.Name, TrialCheckState.Failed) { Expected = difference.Expected, Actual = difference.State };
            }
        }

        var failed = comparison.Differences.Select(d => ReportSections.Title(d.Section)).ToHashSet(StringComparer.Ordinal);
        foreach (var (section, count) in expected.Where(e => !failed.Contains(ReportSections.Title(e.Key))).OrderBy(e => ReportSections.Order(e.Key)))
        {
            yield return new TrialCheck(ReportSections.Title(section), "Conforme au preset", comparison.Incomplete ? TrialCheckState.Review : TrialCheckState.Right)
            {
                Actual = (count == 1 ? "1 demande" : $"{count} demandes") + (comparison.Incomplete ? ", lecture incomplète" : string.Empty),
            };
        }

        foreach (var note in comparison.Notes)
        {
            yield return new TrialCheck(SystemSection, "Non comparé", TrialCheckState.Skipped) { Actual = note };
        }
    }

    /// <summary>Nombre de demandes du preset par section, celles que <c>Installed.ps1</c> compare.</summary>
    private static Dictionary<string, int> Expected(Preset preset, IPlanInputs? inputs)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string section, int count)
        {
            if (count > 0)
            {
                counts[section] = counts.GetValueOrDefault(section) + count;
            }
        }

        var reference = InstalledReference.Of(InstalledPlanBuilder.CreateContext(InstalledScript.PresetOfImage(preset), new BuildRequest(), null, SecretResolver.Basic, null, inputs));
        foreach (var (list, patterns) in reference.Remove)
        {
            Add(list switch { "features" => ReportSections.Features, "tasks" or "disabledTasks" => ReportSections.Tasks, "services" => ReportSections.Services, "drivers" => ReportSections.Drivers, _ => ReportSections.Components },
                patterns.Count(p => !p.StartsWith('!')));
        }

        Add(ReportSections.Components, reference.AddApps.Count);
        Add(ReportSections.Features, reference.AddCapabilities.Count + reference.EnableFeatures.Count + (reference.Sysmon is null ? 0 : 1));
        Add(ReportSections.Tasks, reference.EnableTasks.Count(p => !p.StartsWith('!')));
        Add(ReportSections.Services, reference.Services.Count + reference.ServiceDependencies.Count);
        Add(ReportSections.Updates, reference.Updates.Count);
        foreach (var section in reference.Registry.GroupBy(o => o.Section, StringComparer.Ordinal))
        {
            Add(section.Key, section.Select(o => o.Setting).Distinct(StringComparer.Ordinal).Count());
        }

        if (reference.Languages is { } languages)
        {
            Add(ReportSections.Features, languages.Add.Count + languages.Features.Count + languages.Remove.Count(p => !p.StartsWith('!')));
            Add(ReportSections.Settings, languages.Default is null ? 0 : 1);
        }

        Add(ReportSections.Settings, reference.Edition?.Id is null ? 0 : 1);
        return counts;
    }

    /// <summary>
    /// Une fonction protégée marche si rien de ce que l'image d'origine avait ne manque, et si ses services peuvent démarrer. Sans connaître
    /// l'image d'origine, ce qui n'est pas trouvé est à regarder : Windows n'a peut-être jamais eu cet élément.
    /// </summary>
    private static IEnumerable<TrialCheck> KeptOf(Preset preset, TrialFacts facts, ProtectedImageContent? source)
    {
        foreach (var function in ProtectionCatalog.Default.Resolve(preset.Components?.Protect))
        {
            var services = facts.Services.Where(s => Wildcard.IsMatchAny(s.Name, function.Services)).ToList();
            var applications = facts.Applications.Where(a => Wildcard.IsMatchAny(a, function.Appx)).ToList();
            if (function.Services.Count == 0 && function.Appx.Count == 0)
            {
                yield return new TrialCheck(Kept, function.Name, TrialCheckState.Skipped) { Actual = "aucun service ni application à contrôler" };
                continue;
            }

            var before = source?.Unread.Any(l => l is RemovalList.Appx or RemovalList.Services) == false && source.Functions.GetValueOrDefault(function.Id) is { } items
                ? items.Where(i => i.Active && i.List is RemovalList.Appx or RemovalList.Services).ToList() : null;
            if (before is { Count: 0 })
            {
                yield return new TrialCheck(Kept, function.Name, TrialCheckState.Skipped) { Actual = "absente de l'image d'origine" };
                continue;
            }

            var gone = (before ?? []).Where(i => i.List == RemovalList.Services
                    ? facts.ServiceNames.Count > 0 && !facts.ServiceNames.Contains(i.Name, StringComparer.OrdinalIgnoreCase)
                    : !facts.Applications.Contains(i.Name, StringComparer.OrdinalIgnoreCase))
                .Select(i => i.Name).ToList();
            var unknown = before is not null ? [] : NotFound(function, applications);
            if (before is null && services.Count == 0 && function.Services.Count > 0)
            {
                unknown.Add("ses services");
            }

            var disabled = services.Where(s => s.Start.Equals("Disabled", StringComparison.OrdinalIgnoreCase)).Select(s => s.Name).ToList();
            var stopped = services.Where(IsBroken).Select(s => s.Name).ToList();
            var problems = new[] { ("absent", gone), ("non trouvé", unknown), ("désactivé", disabled), ("arrêté", stopped) }.Where(p => p.Item2.Count > 0).Select(p => $"{p.Item1} : {string.Join(", ", p.Item2)}").ToList();
            yield return new TrialCheck(Kept, function.Name, gone.Count > 0 ? TrialCheckState.Failed : problems.Count > 0 ? TrialCheckState.Review : TrialCheckState.Right)
            {
                Actual = problems.Count > 0 ? string.Join(" ; ", problems)
                    : string.Join(", ", new[] { Count(services.Count, "service"), Count(applications.Count, "application") }.Where(t => t.Length > 0)),
            };
        }

        // Les composants communs à d'autres fonctions existent sous plusieurs noms : Windows ne les a jamais tous.
        static List<string> NotFound(ProtectedFunction function, List<string> applications)
        {
            var catalog = ProtectionCatalog.Default;
            var own = catalog.Find(function.Id)?.Appx ?? [];
            var missing = own.Where(p => !applications.Exists(a => Wildcard.IsMatch(a, p))).Select(p => p.TrimEnd('*', '.')).ToList();
            return missing.Count < own.Count && catalog.Entries.Any(f => f.Requires.Contains(function.Id, StringComparer.OrdinalIgnoreCase)) ? [] : missing;
        }

        static string Count(int count, string name) => count == 0 ? string.Empty : $"{count} {name}{(count > 1 ? "s" : string.Empty)}";
    }

    /// <summary>
    /// Contenu des fonctions protégées avant les retraits, que la construction a gardé ; null s'il n'y en a pas. De plusieurs éditions, seul ce
    /// qu'elles ont toutes compte : laquelle est installée ne se sait pas toujours.
    /// </summary>
    public static ProtectedImageContent? SourceOf(TrialPlan plan, Execution.IFileSystem files)
    {
        var folder = Execution.BuildJournals.FolderOf(plan.Request.Layout.Root, plan.Image.BuildId);
        if (plan.Image.BuildId.Length == 0 || !files.DirectoryExists(folder))
        {
            return null;
        }

        var contents = files.EnumerateFiles(folder, "protections-*.json", recurse: false).Select(f => ProtectionReport.ReadJson<ProtectedImageContent>(files, f)).OfType<ProtectedImageContent>().ToList();
        return contents.Count == 0 ? null : contents[0] with
        {
            Functions = contents[0].Functions.Where(f => contents.TrueForAll(c => c.Functions.ContainsKey(f.Key))).ToDictionary(
                f => f.Key,
                f => (IReadOnlyList<ProtectedItem>)[.. f.Value.Where(i => contents.TrueForAll(c => c.Functions[f.Key].Any(o => o.List == i.List && Same(o.Key, i.Key) && o.Active == i.Active)))],
                StringComparer.OrdinalIgnoreCase),
        };
    }

    private static IEnumerable<TrialCheck> SoftwareOf(TrialPlan plan, ComputerReport? report)
    {
        // Un logiciel téléchargé ne peut pas s'installer sans réseau.
        var online = plan.Isolated
            ? plan.Request.Preset.PostSetup.Software.Where(s => s is { Enabled: true, Kind: SoftwareKind.Winget or SoftwareKind.Chocolatey }).Select(s => s.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        foreach (var item in report?.Software ?? [])
        {
            if (item.State is not (ReportedSoftwareState.Succeeded or ReportedSoftwareState.Skipped) && online.Contains(item.Name))
            {
                yield return new TrialCheck(SoftwareSection, item.Name, TrialCheckState.Skipped) { Actual = Isolated };
                continue;
            }

            yield return new TrialCheck(SoftwareSection, item.Name, item.State switch
            {
                ReportedSoftwareState.Succeeded or ReportedSoftwareState.Skipped => TrialCheckState.Right,
                ReportedSoftwareState.Failed or ReportedSoftwareState.Missing => TrialCheckState.Failed,
                _ => TrialCheckState.Review,
            })
            {
                Actual = item.State switch
                {
                    ReportedSoftwareState.Succeeded => "installé" + (item.Seconds > 0 ? " en " + TrialText.Duration(item.Seconds) : string.Empty),
                    ReportedSoftwareState.Skipped => "passé" + (string.IsNullOrWhiteSpace(item.Message) ? string.Empty : " : " + item.Message),
                    ReportedSoftwareState.Failed => string.IsNullOrWhiteSpace(item.Message) ? "échec" : item.Message,
                    ReportedSoftwareState.Missing => "non installé",
                    ReportedSoftwareState.Deferred => "remis à plus tard",
                    _ => "attend une session",
                },
            };
        }
    }

    /// <summary>Code 1077 : jamais démarré. Le reste est un arrêt sur erreur.</summary>
    private static bool IsBroken(TrialServiceFact service) =>
        service is { Running: false, Waits: false } && service.Start.Equals("Auto", StringComparison.OrdinalIgnoreCase) && service.ExitCode is not (0 or 1077);

    private static IEnumerable<TrialCheck> ServicesOf(TrialFacts facts)
    {
        if (facts.Services.Count == 0)
        {
            yield break;
        }

        var broken = facts.Services.Where(IsBroken).ToList();
        if (broken.Count == 0)
        {
            yield return new TrialCheck(ServicesSection, "Services automatiques", TrialCheckState.Right) { Actual = $"{facts.Services.Count(s => s.Running)} en marche" };
        }

        foreach (var service in broken)
        {
            yield return new TrialCheck(ServicesSection, service.Name, TrialCheckState.Review) { Actual = string.Create(CultureInfo.InvariantCulture, $"arrêté, code {service.ExitCode}") };
        }
    }

    private static IEnumerable<TrialCheck> DriversOf(ComputerReport? report)
    {
        if (report is null)
        {
            yield break;
        }

        if (report.Devices.Count == 0)
        {
            yield return new TrialCheck(Drivers, "Périphériques", TrialCheckState.Right) { Actual = "aucun en erreur" };
        }

        foreach (var device in report.Devices)
        {
            yield return new TrialCheck(Drivers, device.Name.Length > 0 ? device.Name : device.Id, TrialCheckState.Review)
            {
                Actual = device.IsDriverMissing ? "sans pilote" : string.Create(CultureInfo.InvariantCulture, $"erreur {device.Code}"),
                Detail = device.Id,
            };
        }
    }

    private static IEnumerable<TrialCheck> SecretsOf(TrialPlan plan, TrialFacts facts, ComputerReport? report)
    {
        // La jonction qui attend un contrôleur garde son mot de passe, dans un dossier fermé, jusqu'à ce qu'elle ait lieu.
        foreach (var kept in facts.Secrets.Where(IsKeptByTheJoin).GroupBy(s => s.Secret, StringComparer.Ordinal))
        {
            yield return new TrialCheck(Security, kept.Key, plan.Isolated ? TrialCheckState.Skipped : TrialCheckState.Review)
            {
                Actual = plan.Isolated ? Isolated : "gardé jusqu'à la jonction",
                Detail = string.Join('\n', kept.Select(f => $"{f.Place} ({f.Form})")),
            };
        }

        foreach (var found in facts.Secrets.Where(s => !IsKeptByTheJoin(s)).GroupBy(s => s.Secret, StringComparer.Ordinal))
        {
            yield return new TrialCheck(Security, found.Key, TrialCheckState.Failed) { Actual = $"présent : {found.First().Place}", Detail = string.Join('\n', found.Select(f => $"{f.Place} ({f.Form})")) };
        }

        if (facts.SecretsSearched > 0 && facts.Secrets.Count == 0)
        {
            yield return new TrialCheck(Security, "Secrets du preset", TrialCheckState.Right) { Actual = $"{facts.SecretsSearched} cherché{(facts.SecretsSearched > 1 ? "s" : string.Empty)}, aucun trouvé" };
        }

        // Le fichier de réponses minimal et son ouverture de session viennent de l'essai, pas de l'image.
        var isOwn = plan.Answer == TrialAnswer.Minimal;
        if (facts.AutoLogonPassword && !isOwn)
        {
            yield return new TrialCheck(Security, "Mot de passe d'ouverture de session", TrialCheckState.Failed) { Actual = "encore dans le registre" };
        }

        foreach (var file in isOwn ? [] : facts.AnswerFiles)
        {
            yield return new TrialCheck(Security, "Fichier de réponses", TrialCheckState.Review) { Actual = "resté : " + file };
        }

        foreach (var place in (report?.Reasons ?? []).Select(r => SecretReason().Match(r)).Where(m => m.Success).Select(m => m.Groups[1].Value))
        {
            var isLogon = place.Contains("Winlogon", StringComparison.OrdinalIgnoreCase);
            if (!(isLogon && facts.AutoLogonPassword) && !(isOwn && (isLogon || Path.GetFileName(place.Replace('\\', '/')).StartsWith("unattend", StringComparison.OrdinalIgnoreCase))))
            {
                yield return new TrialCheck(Security, "Secret laissé", TrialCheckState.Failed) { Actual = place };
            }
        }
    }

    private static bool IsKeptByTheJoin(TrialSecretFact fact) =>
        fact.Place.EndsWith($@"\{DomainJoinWait.Folder}\{DomainJoinWait.JoinTask}.ps1{PostSetup.HookSecrets.FileSuffix}", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<TrialCheck> SystemOf(TrialPlan plan, TrialScenario scenario, TrialFacts facts)
    {
        if (facts.Size > 0)
        {
            yield return new TrialCheck(SystemSection, "Espace libre", facts.Free < LowSpace ? TrialCheckState.Review : TrialCheckState.Right) { Actual = $"{Gb(facts.Free)} sur {Gb(facts.Size)}" };
        }

        if (facts.License is { } license)
        {
            var hasKey = !string.IsNullOrWhiteSpace(plan.Request.Preset.Unattend.ProductKey);
            yield return license.Status == 1
                ? new TrialCheck(SystemSection, "Activation", TrialCheckState.Right)
                : new TrialCheck(SystemSection, "Activation", hasKey && !plan.Isolated ? TrialCheckState.Review : TrialCheckState.Skipped) { Actual = plan.Isolated ? Isolated : hasKey ? "Windows n'est pas activé" : "aucune clé dans le preset" };
        }

        foreach (var entry in facts.Events.Where(e => !IsExpected(e, scenario)))
        {
            yield return new TrialCheck(SystemSection, $"Erreur {entry.Source} {entry.Id}", TrialCheckState.Review) { Actual = ShortText.Cut(entry.Message, 160) + (entry.Count > 1 ? $" ({entry.Count} fois)" : string.Empty), Detail = entry.Message };
        }

        foreach (var error in facts.Errors)
        {
            yield return new TrialCheck(SystemSection, "Non lu", TrialCheckState.Review) { Actual = error };
        }
    }

    /// <summary>L'arrêt brutal que l'essai a lui-même provoqué.</summary>
    private static bool IsExpected(TrialEventFact entry, TrialScenario scenario) => scenario == TrialScenario.PowerCut && entry.Id is 41 or 6008;

    /// <summary>Raisons du rapport que les autres contrôles n'ont pas déjà dites.</summary>
    private static IEnumerable<TrialCheck> OthersOf(TrialPlan plan, ComputerReport? report)
    {
        if (report is null)
        {
            yield return new TrialCheck(SystemSection, "Rapport de l'ordinateur", TrialCheckState.Review) { Actual = "non fait" };
            yield break;
        }

        if (IsForeign(report))
        {
            yield break;
        }

        var software = report.Software.Select(s => s.Name + " : ").ToList();
        foreach (var reason in report.Reasons.Where(r => !SaidElsewhere().IsMatch(r) && !software.Exists(s => r.StartsWith(s, StringComparison.OrdinalIgnoreCase))))
        {
            yield return new TrialCheck(Setup, ShortText.Cut(reason, 100), reason.StartsWith("Client FOG arrêté", StringComparison.Ordinal) ? TrialCheckState.Review : TrialCheckState.Failed) { Detail = string.Join('\n', report.Journal) };
        }

        foreach (var waiting in report.Waiting.Where(w => !report.Software.Any(s => w.StartsWith(s.Name, StringComparison.OrdinalIgnoreCase))))
        {
            yield return plan.Isolated && NeedsNetwork().IsMatch(waiting)
                ? new TrialCheck(Setup, waiting, TrialCheckState.Skipped) { Actual = Isolated }
                : new TrialCheck(Setup, waiting, TrialCheckState.Review);
        }
    }

    private static bool IsForeign(ComputerReport report) => report.Reasons.Contains("Image faite sans NTLike", StringComparer.Ordinal);

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR")) + " Go";

    [GeneratedRegex(@"^Secret encore présent : (.+)$")]
    private static partial Regex SecretReason();

    [GeneratedRegex(@"^(\w+ arrêté par une erreur$|Nom .+ au lieu de |Domaine .+ au lieu de |Unité .+ au lieu de |Non joint au domaine |Canal sécurisé |\d+ pilotes? manquants? |\d+ périphériques? en erreur |Espace libre |Secret encore présent |\d+ différences? avec le preset|Comparaison avec le preset )")]
    private static partial Regex SaidElsewhere();

    [GeneratedRegex("FOG|domaine", RegexOptions.IgnoreCase)]
    private static partial Regex NeedsNetwork();
}
