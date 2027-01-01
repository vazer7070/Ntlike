using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Dism;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Installed;

/// <summary>Windows installé à modifier, et ce que l'utilisateur a choisi pour lui.</summary>
public sealed record InstalledRequest
{
    public required InstalledWindows Windows { get; init; }

    /// <summary>Les réglages personnels vont aussi aux comptes existants, pas seulement aux prochains.</summary>
    public bool Users { get; init; }

    /// <summary>Point de restauration avant la première modification.</summary>
    public bool RestorePoint { get; init; }

    /// <summary>Seulement les mises à jour du preset (<c>updates</c>), fichiers et catalogue compris.</summary>
    public bool UpdatesOnly { get; init; }
}

/// <summary>
/// Plan qui amène un Windows installé à ce que demande un preset : même modèle, même exécution, même journal et même rapport que la
/// construction d'une image. Seules les parties du preset qui ont un sens sur un Windows installé y sont.
/// </summary>
/// <remarks>
/// Un seul script, écrit au début, fait les retraits, les fonctionnalités, les services et le registre : c'est celui de la comparaison
/// (<see cref="InstalledScript"/>). Les ajouts qui lisent des fichiers (mises à jour, pilotes, applications, logiciels) reprennent les
/// étapes d'une image, avec <c>/Online</c> pour le Windows démarré. Langues et édition d'un Windows éteint : les étapes d'une image, car DISM
/// les règle ; d'un Windows démarré : le script (<see cref="InstalledLanguages"/>, <see cref="InstalledEdition"/>).
/// </remarks>
public static class InstalledPlanBuilder
{
    private const string ScriptName = "ntlike-installe.ps1";

    private const string SecretName = "ntlike-installe.secrets";

    private const string MarkerName = "ajouts-de-fichiers";

    /// <summary>pnputil : 259, aucun périphérique à mettre à jour ; le pilote est tout de même dans le magasin.</summary>
    private static readonly int[] PnpUtilSuccess = [0, 259, 3010];

    private static readonly string[] SpecializedPrefixes =
    [
        "unattend", "domain", "bootImage", "media", "output", "deployment", "additions", "commands", "build", "languages.layout", "languages.setup", "languages.recovery", "settings", "postSetup.scripts",
        "components.trimComponentStore", "components.cleanApps", "components.unhidePackages", "drivers.removeInboxDrivers",
        "updates.startComponentCleanup", "updates.resetBase", "updates.resetBaseAtFirstStart", "updates.defender", "updates.components",
    ];

    /// <summary>Options de <see cref="SpecializedPrefixes"/> qui valent pour un Windows installé.</summary>
    private static readonly string[] AppliedOptions = ["settings.oem", "settings.edition", "settings.productKey", "bootImage.serviceWinRE"];

    /// <summary>Contexte d'un Windows installé ; <paramref name="windows"/> null : un ordinateur dont on ne sait rien (tâche, snapin).</summary>
    internal static PlanContext CreateContext(Preset preset, BuildRequest request, InstalledWindows? windows, ISecretResolver secrets, IToolLocator? tools, IPlanInputs? inputs)
    {
        var context = new PlanContext(EffectiveRemovals.Of(preset).Preset, request, new WorkspaceLayout(request.WorkspaceRoot), secrets, tools, inputs);
        context.MediaRoot = null;
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = windows?.Root ?? @"C:\",
            Index = 1,
            Name = windows?.Computer,
            Info = windows?.ToImageInfo(),
            Architecture = windows?.Architecture ?? ImageArchitecture.Amd64,
            Build = windows?.Build,
            MountDirectory = windows?.Root ?? @"C:\",
            AlreadyMounted = true,
        });
        return context;
    }

    public static BuildPlan Build(Preset preset, BuildRequest request, ISecretResolver secrets, IToolLocator tools, IPlanInputs inputs, PresetValidationContext? validationContext = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        var options = request.Installed ?? throw new ArgumentException("Aucun Windows installé dans la demande.", nameof(request));
        var windows = options.Windows;
        var whole = preset;
        if (options.UpdatesOnly)
        {
            preset = new Preset { Name = "Mises à jour", Updates = preset.Updates, BootImage = new BootImageOptions { ServiceWinRE = preset.BootImage is { ServiceWinRE: true } }, Build = preset.Build };
        }

        var context = CreateContext(preset, request, windows, secrets, tools, inputs);
        var plan = NewPlan(context, windows, preset.Name);

        // Ce qui n'a pas d'effet ici ne peut pas arrêter la correction.
        plan.Issues.AddRange(PresetValidator.Validate(preset, validationContext).Where(i => !IsIgnored(i.Path)));
        AddIgnored(context, preset, windows);

        var reference = InstalledReference.Of(context);
        var steps = new List<PlanStep>();
        if (options.RestorePoint)
        {
            AddRestorePoint(context, windows, steps);
        }

        var changesEdition = reference.Edition is { } wanted && (windows.Online ? InstalledEdition.Check(context, windows, wanted) : InstalledEdition.CheckOffline(context, windows, wanted));
        if (changesEdition && !windows.Online)
        {
            steps.AddRange(ImagePlanner.SetEdition(context).Select(s => ToInstalled(s, windows)));
        }

        AddRemovals(context, reference, steps);
        if (reference.AddCapabilities.Count > 0)
        {
            PlanningSupport.AddIssuesOnce(context, context.LanguageNeeds.Issues.Where(i => i.Code is LanguageIssueCodes.SourceUnusable or LanguageIssueCodes.SourceVersion).Select(ShortText.Fit));
        }

        var fromFiles = windows.Online && reference.Languages is not null && InstalledLanguages.Check(context, options);

        // Avant les mises à jour, qui mettent ces fichiers à jour.
        if (Has(reference, "capabilities"))
        {
            steps.Add(SectionStep(context, options, "Capacités", "capabilities", PlanPhase.EnableFeatures));
        }

        steps.AddRange(NetFx3(context, windows));
        if (Has(reference, "features"))
        {
            steps.Add(SectionStep(context, options, "Fonctionnalités", "features", PlanPhase.EnableFeatures));
        }

        if (windows.Online && reference.Languages is not null)
        {
            steps.Add(SectionStep(context, options, "Langues", "languages", PlanPhase.EnableFeatures));
        }

        var updates = Updates(context, whole, windows, fromFiles, out var verification);
        steps.AddRange(updates);
        if (updates.Count > 0)
        {
            // Une mise à jour remet des applications, des capacités et des paquets.
            foreach (var (section, title, removes) in new[]
            {
                ("apps", "Applications revenues", Has(reference, "apps")),
                ("packages", "Paquets revenus", Has(reference, "packages")),
                ("capabilities", "Capacités revenues", reference.Remove.ContainsKey("capabilities")),
            })
            {
                if (removes)
                {
                    steps.Add(SectionStep(context, options, title, section, PlanPhase.RemoveComponents));
                }
            }
        }

        steps.AddRange(Drivers(context, windows));
        steps.AddRange(InstalledRecovery.Steps(context, whole, windows));
        foreach (var (section, title) in new[] { ("paths", "Fichiers retirés"), ("tasks", "Tâches planifiées"), ("services", "Services") })
        {
            if (Has(reference, section))
            {
                steps.Add(SectionStep(context, options, title, section, section == "services" ? PlanPhase.Registry : PlanPhase.RemoveComponents));
            }
        }

        steps.AddRange(ComponentPlanner.ProvisionApps(context).Select(s => ToInstalled(s, windows)));
        steps.AddRange(FilesPlanner.OemLogo(context).Select(s => ToInstalled(s, windows)));
        if (reference.Registry.Count > 0)
        {
            steps.Add(SectionStep(context, options, "Réglages", "registry", PlanPhase.Registry, Pick(reference.Secrets, id => id != InstalledEdition.SecretId)));
        }

        if (windows.Online)
        {
            steps.AddRange(OnlineSettings(context));
            steps.AddRange(Software(context));
            SecureBootPreparation.Warn(context);
            steps.AddRange(SecureBootPreparation.OnlineSteps(context));
            if (changesEdition)
            {
                // En dernier : Windows redémarre ensuite de lui-même.
                steps.Add(SectionStep(context, options, "Édition et clé de produit", "edition", PlanPhase.Settings, Pick(reference.Secrets, id => id == InstalledEdition.SecretId)));
            }
        }

        steps.AddRange(verification);

        if (steps.Count == 0)
        {
            context.AddIssue(IssueSeverity.Info, InstalledIssueCodes.NothingToDo, options.UpdatesOnly ? "Ce preset n'ajoute aucune mise à jour." : "Ce preset ne demande rien à un Windows installé.");
        }

        Complete(context, plan, windows, steps, ScriptPath(context), "Écrit le script de correction du preset", InstalledScript.Generate(context, reference));
        if (steps.Exists(HasMarker))
        {
            // Une exécution interrompue l'a peut-être laissé.
            steps[0].Actions.Add(new DeletePathAction(MarkerPath(context)) { IgnoreMissing = true, Description = "Oublie les ajouts précédents" });
            steps[^1].Actions.Add(new DeletePathAction(MarkerPath(context)) { IgnoreMissing = true, Description = "Oublie les ajouts" });
        }

        plan.Contents = plan.Contents! with { WritesReport = preset.Build.Report };
        return plan;
    }

    /// <summary>Plan sur un Windows installé ; <see cref="Complete"/> lui donne ses étapes.</summary>
    internal static BuildPlan NewPlan(PlanContext context, InstalledWindows windows, string subject) => new()
    {
        Title = $"{Name(windows)} — {subject}",
        PresetName = context.Preset.Name,
        PresetFile = context.Request.PresetFile,
        Layout = context.Layout,
        CreatedAt = context.Timestamp,
        Identity = context.Identity,
        GivenSecrets = SecretMasker.GivenIn(context.Preset),
    };

    /// <summary>
    /// Ajoute les étapes au plan, avec l'écriture du script qu'elles lancent (<paramref name="script"/>, null = aucun) et sa suppression.
    /// </summary>
    internal static void Complete(PlanContext context, BuildPlan plan, InstalledWindows windows, List<PlanStep> steps, string? script, string description, string? content)
    {
        if (steps.Count > 0)
        {
            var actions = new List<PlanAction> { new CreateDirectoryAction(context.Layout.ScratchDirectory), new CreateDirectoryAction(context.Layout.LogDirectory) };
            if (script is not null)
            {
                actions.Add(new WriteTextFileAction(script, content!) { Description = description, Encoding = TextFileEncoding.Utf8Bom });
                steps.Add(new PlanStep
                {
                    Id = context.StepId("cleanup"),
                    Title = "Nettoyage",
                    Phase = PlanPhase.Cleanup,
                    Actions = [new DeletePathAction(script) { IgnoreMissing = true, Description = "Supprime le script" }],
                    OnFailure = FailurePolicy.Continue,
                });
            }

            steps.Insert(0, new PlanStep { Id = context.StepId("prepare"), Title = $"Préparation de {Name(windows)}", Phase = PlanPhase.Prepare, Actions = actions });
        }

        foreach (var step in steps)
        {
            step.TargetLabel = windows.Label;
        }

        plan.Steps.AddRange(steps);
        plan.Contents = new BuildContents
        {
            SourcePath = windows.Label,
            Editions = [windows.Label],
            Indexes = [1],
            Installed = true,
            WritesReport = true,
        };
        plan.PlanningIssues = context.Issues.ToList();
        var merged = ValidationIssues.Merge(plan.Issues, context.Issues);
        plan.Issues.Clear();
        plan.Issues.AddRange(merged);
        PlanBuilder.EnsureUniqueIds(plan);
    }

    /// <summary>Retraits qui passent avant les mises à jour, comme dans une image.</summary>
    private static void AddRemovals(PlanContext context, InstalledReference reference, List<PlanStep> steps)
    {
        var options = context.Request.Installed!;
        foreach (var (section, title) in new[] { ("apps", "Applications"), ("packages", "Paquets"), ("drivers", "Pilotes retirés") })
        {
            if (Has(reference, section))
            {
                steps.Add(SectionStep(context, options, title, section, section == "drivers" ? PlanPhase.Drivers : PlanPhase.RemoveComponents));
            }
        }

        var gone = reference.Remove.Where(r => r.Key is "paths" or "services" or "tasks" or "packages" or "systemApps").Sum(r => RemovalPatterns.Parse(r.Value).Remove.Count);
        if (gone > 0 && options.Windows.Online)
        {
            context.AddIssue(
                IssueSeverity.Warning,
                InstalledIssueCodes.Irreversible,
                $"{options.Windows.Computer} : {gone} retrait{(gone > 1 ? "s" : string.Empty)} que Windows ne sait pas défaire.",
                "components",
                "Fichiers, services, tâches, paquets et applications système : une réparation sur place les remet, un point de restauration n'en remet qu'une partie.");
        }
    }

    private static bool Has(InstalledReference reference, string section) => section switch
    {
        "apps" => reference.Remove.ContainsKey("appx") || reference.Remove.ContainsKey("systemApps"),
        "capabilities" => reference.Remove.ContainsKey("capabilities") || reference.AddCapabilities.Count > 0,
        "features" => reference.Remove.ContainsKey("features") || reference.EnableFeatures.Count > 0 || reference.Sysmon is not null,
        "tasks" => reference.Remove.ContainsKey("tasks") || reference.Remove.ContainsKey("disabledTasks") || reference.EnableTasks.Count > 0,
        "services" => reference.Remove.ContainsKey("services") || reference.Services.Count > 0 || reference.ServiceDependencies.Count > 0,
        _ => reference.Remove.ContainsKey(section),
    };

    private static Dictionary<string, string> Pick(IReadOnlyDictionary<string, string> secrets, Func<string, bool> filter) => secrets.Where(s => filter(s.Key)).ToDictionary(s => s.Key, s => s.Value);

    private static bool HasMarker(PlanStep step) => step.Actions.Exists(a => a is RunProcessAction { Arguments: { } arguments } && arguments.Contains(" -Marker ", StringComparison.Ordinal));

    /// <summary>Écrit par le script si une langue ou une capacité vient d'un fichier : la mise à jour cumulative est alors ajoutée de nouveau.</summary>
    private static string MarkerPath(PlanContext context) => WinPath.Combine(context.Layout.TempDirectory, "Installed", MarkerName);

    private static string ScriptPath(PlanContext context) => WinPath.Combine(context.Layout.TempDirectory, "Installed", ScriptName);

    private static string SecretPath(PlanContext context) => WinPath.Combine(context.Layout.TempDirectory, "Installed", SecretName);

    /// <summary>Une section du script ; il refuse un ordinateur qui n'est pas celui de l'aperçu.</summary>
    private static PlanStep SectionStep(PlanContext context, InstalledRequest options, string title, string section, PlanPhase phase, IReadOnlyDictionary<string, string>? secrets = null)
    {
        var windows = options.Windows;
        var secret = secrets is { Count: > 0 };
        var arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(ScriptPath(context))
            + " -Action Apply -Section " + section
            + (windows.Computer.Length == 0 ? string.Empty : " -Computer " + CommandLine.QuoteAlways(windows.Computer))
            + (windows.Online ? string.Empty : " -Mount " + CommandLine.QuoteAlways(windows.Root))
            + (options.Users && windows.Online ? " -Users" : string.Empty)
            + (secret ? " -SecretFile " + CommandLine.QuoteAlways(SecretPath(context)) : string.Empty)
            + (windows.Online && section is "capabilities" or "languages" && context.Preset.Updates.Packages.Exists(p => p is { Enabled: true }) ? " -Marker " + CommandLine.QuoteAlways(MarkerPath(context)) : string.Empty)
            + " -Report";
        var step = new PlanStep
        {
            Id = context.StepId("installed-" + section),
            Title = title,
            Phase = phase,
            IsLongRunning = section is "apps" or "packages" or "capabilities" or "features" or "languages" or "edition",
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                new RunProcessAction(context.Tools.PowerShellPath, arguments)
                {
                    Description = $"{title} : corrige {Name(windows)}",
                    SuccessExitCodes = [0, 3010],
                },
            ],
        };
        if (secret)
        {
            step.Actions.Insert(0, new WriteTextFileAction(SecretPath(context), string.Concat(secrets!.Select(s => $"{s.Key}={s.Value}\r\n")))
            {
                Description = section == "edition" ? "Clé de produit" : "Valeurs secrètes du registre",
                Encoding = TextFileEncoding.Utf8,
                Sensitive = true,
            });
            step.Finally.Add(new DeletePathAction(SecretPath(context)) { IgnoreMissing = true, Description = section == "edition" ? "Supprime la clé" : "Supprime les valeurs secrètes" });
        }

        return step;
    }

    private static void AddRestorePoint(PlanContext context, InstalledWindows windows, List<PlanStep> steps)
    {
        if (!windows.Online || windows.IsServer)
        {
            context.AddIssue(IssueSeverity.Warning, InstalledIssueCodes.NoRestorePoint, "Pas de point de restauration : Windows n'en fait pas ici.", detail: "Windows Server et un Windows éteint n'ont pas la restauration du système.");
            return;
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("restore-point"),
            Title = "Point de restauration",
            Phase = PlanPhase.Prepare,
            Actions = [new PowerShellAction(InstalledScript.Template("RestorePoint").TrimStart('\uFEFF')) { Description = $"Crée un point de restauration sur {Name(windows)}" }],
            IsLongRunning = true,
        });
    }

    internal static string Name(InstalledWindows windows) => windows.Computer.Length == 0 ? windows.Root : windows.Computer;

    /// <summary>
    /// Étape d'une image pour un Windows installé : un échec n'arrête pas la correction. Pour un Windows démarré, <c>/Image:"C:\"</c> devient
    /// <c>/Online</c>, y compris dans ce que le contrôle de présence réécrit.
    /// </summary>
    internal static PlanStep ToInstalled(PlanStep step, InstalledWindows windows) =>
        With(step, windows.Online ? [.. step.Actions.Select(a => ToOnline(a, DismArgs.Target(DismImageRef.Offline(windows.Root))))] : step.Actions, step.Report);

    private static PlanStep With(PlanStep step, List<PlanAction> actions, IReadOnlyList<ReportEntry> report) => new()
    {
        Id = step.Id,
        Title = step.Title,
        Phase = step.Phase,
        Actions = actions,
        Finally = step.Finally,
        OnFailure = FailurePolicy.Continue,
        IsLongRunning = step.IsLongRunning,
        DiskSpace = step.DiskSpace,
        Report = report,
    };

    /// <summary>.NET Framework 3.5 à partir de Windows 11 26H1 : le programme de Microsoft, comme au premier démarrage d'une image.</summary>
    private static List<PlanStep> NetFx3(PlanContext context, InstalledWindows windows)
    {
        if (windows.Build <= ComponentPlanner.NetFx3LastFeatureBuild || !ComponentPlanner.EnablesNetFx3(context.Preset))
        {
            return [];
        }

        var installer = PlanningSupport.ExpandPath(context, context.Preset.Features?.NetFx3Installer, out _);
        if (installer is null || !windows.Online)
        {
            context.AddIssue(
                IssueSeverity.Warning,
                ComponentIssueCodes.NetFx3NotAFeature,
                $".NET Framework 3.5 n'est plus une fonctionnalité de la build {windows.Build}.",
                installer is null ? "features.enableFeatures" : "features.netFx3Installer",
                installer is null ? "Un programme de Microsoft l'installe : indiquez-le (features.netFx3Installer)." : "Son programme ne s'installe que sur un Windows démarré.");
            return [];
        }

        if (PlanningSupport.CanVerify(context, installer) && !context.Inputs.FileExists(installer))
        {
            context.AddIssue(IssueSeverity.Warning, ComponentIssueCodes.SourceNotFound, $"Programme .NET Framework 3.5 introuvable : {PlanningSupport.QuotePath(installer)}.", "features.netFx3Installer");
        }

        var isMsi = WinPath.GetExtension(installer).Equals(".msi", StringComparison.OrdinalIgnoreCase);
        return
        [
            new PlanStep
            {
                Id = context.StepId("installed-netfx3"),
                Title = ".NET Framework 3.5",
                Phase = PlanPhase.EnableFeatures,
                OnFailure = FailurePolicy.Continue,
                IsLongRunning = true,
                Report = [new ReportEntry(ReportSections.Features, ReportStatus.Added, ".NET Framework 3.5") { Detail = installer }],
                Actions =
                [
                    new RunProcessAction(isMsi ? HostTools.Find("msiexec.exe") : installer, isMsi ? $"/i {CommandLine.QuoteAlways(installer)} /qn /norestart" : "/quiet")
                    {
                        Description = "Installe .NET Framework 3.5",
                        SuccessExitCodes = [0, 1641, 3010],
                    },
                ],
            },
        ];
    }

    private static PlanAction ToOnline(PlanAction action, string image)
    {
        string Online(string text) => text.Replace(image, "/Online" + (text.Contains("/Add-Package", StringComparison.Ordinal) ? " /NoRestart" : string.Empty), StringComparison.Ordinal);
        var guard = action.Guard is UpdatePackageGuard package
            ? package with { Calls = [.. package.Calls.Select(c => c with { Arguments = Online(c.Arguments) })] }
            : action.Guard;
        return action switch
        {
            RunProcessAction run when run.Arguments?.Contains(image, StringComparison.Ordinal) == true => run with
            {
                Arguments = Online(run.Arguments),
                SuccessExitCodes = [.. run.SuccessExitCodes.Union(DismErrors.OnlineSuccessExitCodes)],
                Guard = guard,
            },
            PowerShellAction when guard is UpdatePackageGuard { DismPath: { } dism } calls => ((PowerShellAction)action) with { Script = UpdatePlanner.ApplicableScript(dism, calls.Calls), Guard = guard },
            _ => action,
        };
    }

    /// <summary>
    /// Fichiers de mises à jour. Le script ajoute les capacités et les fonctionnalités avant eux, et le nettoyage du magasin attend un
    /// redémarrage : le calendrier d'une image n'en sait rien. Un Windows éteint reçoit ses langues entre ces fichiers, comme une image.
    /// </summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="whole">Preset complet, même quand seules ses mises à jour sont demandées.</param>
    /// <param name="windows">Windows à modifier.</param>
    /// <param name="addsFiles">Le script ajoute des langues prises dans un support, sans les derniers correctifs.</param>
    /// <param name="verification">Relecture des langues, à faire à la fin.</param>
    private static List<PlanStep> Updates(PlanContext context, Preset whole, InstalledWindows windows, bool addsFiles, out List<PlanStep> verification)
    {
        var updates = context.Preset.Updates;
        var preset = new Preset { Name = context.Preset.Name, Updates = new UpdateOptions { Packages = updates.Packages, AutoOrder = updates.AutoOrder } };
        var addsLanguages = !windows.Online && context.Preset.Languages is not null;
        if (addsLanguages)
        {
            preset.Languages = InstalledLanguages.ForOffline(context.Preset.Languages!);
            preset.Features = new FeatureOptions { CapabilitySource = context.Preset.Features?.CapabilitySource, LimitAccess = context.Preset.Features?.LimitAccess != false };
        }

        var copy = CreateContext(preset, context.Request, windows, context.Secrets, context.Tools, context.Inputs);
        var steps = new List<PlanStep>();
        verification = [];
        if (addsLanguages)
        {
            steps.AddRange(LanguagePlanner.BeforeUpdates(copy));
        }

        steps.AddRange(UpdatePlanner.IntegrateUpdates(copy));
        if (addsLanguages)
        {
            steps.AddRange(LanguagePlanner.Remaining(copy));
            steps.AddRange(UpdatePlanner.ReapplyCumulative(copy));
            steps.AddRange(LanguagePlanner.Apps(copy));
            verification.AddRange(LanguagePlanner.Finish(copy).Select(s => ToInstalled(s, windows)));
        }
        else if (addsFiles && UpdateScheduler.Reapplication(copy, "les langues") is null)
        {
            PlanningSupport.AddIssuesOnce(copy, UpdateScheduler.MissingCumulative(copy, "les langues") is { } issue ? [issue] : []);
        }

        steps.AddRange(UpdatePlanner.ReleaseCopies(copy));
        PlanningSupport.AddIssuesOnce(context, copy.Issues);
        var repair = InstalledRepair.ForUpdates(context, whole, windows);
        return [.. steps.Select(s => Guarded(ToInstalled(s, windows), MarkerPath(context), repair))];
    }

    /// <summary>
    /// Les étapes d'un Windows démarré ajoutent de nouveau une mise à jour cumulative après une langue ou une capacité prise dans un support ; un magasin de
    /// composants endommagé est réparé, puis la mise à jour est ajoutée de nouveau.
    /// </summary>
    private static PlanStep Guarded(PlanStep step, string marker, PlanAction? repair) =>
        With(step, [.. step.Actions.Select(a => a.Guard is UpdatePackageGuard guard ? a with { Guard = guard with { AddedMarker = marker, StoreRepair = repair } } : a)], step.Report);

    /// <summary>
    /// Pilotes, choisis comme pour une image. DISM n'en ajoute pas à un Windows démarré : pnputil les installe sur les périphériques présents.
    /// </summary>
    private static List<PlanStep> Drivers(PlanContext context, InstalledWindows windows)
    {
        var drivers = context.Preset.Drivers ?? new DriverOptions();
        var copy = CreateContext(
            new Preset
            {
                Name = context.Preset.Name,
                Drivers = new DriverOptions
                {
                    Sources = drivers.Sources,
                    Hardware = drivers.Hardware,
                    SkipDuplicates = drivers.SkipDuplicates,
                    ForceUnsigned = drivers.ForceUnsigned && !windows.Online,
                    SkipArchitectureMismatch = drivers.SkipArchitectureMismatch,
                },
            },
            context.Request,
            windows,
            context.Secrets,
            context.Tools,
            context.Inputs);
        var steps = DriverPlanner.AddDrivers(copy, windows.Online ? PnpUtil : null).Select(s => windows.Online ? ToPnpUtil(s, windows.Build, context.Inputs) : ToInstalled(s, windows)).ToList();
        if (windows.Online && drivers.ForceUnsigned && steps.Count > 0)
        {
            context.AddIssue(IssueSeverity.Warning, DriverIssueCodes.ForceUnsignedIgnored, "Un Windows démarré n'installe que des pilotes signés.", "drivers.forceUnsigned");
        }

        context.Issues.AddRange(copy.Issues);
        return steps;
    }

    private static RunProcessAction PnpUtil(string path, bool recurse)
    {
        var isInf = WinPath.GetExtension(path).Equals(".inf", StringComparison.OrdinalIgnoreCase);
        return new RunProcessAction(
            HostTools.Find("pnputil.exe"),
            "/add-driver " + CommandLine.QuoteAlways(isInf ? path : WinPath.Combine(path, "*.inf")) + (recurse && !isInf ? " /subdirs" : string.Empty) + " /install")
        {
            Description = isInf ? $"Installe le pilote {WinPath.GetFileName(path)}" : $"Installe les pilotes de {path}",
            SuccessExitCodes = [.. PnpUtilSuccess],
        };
    }

    /// <summary>Chemin donné à pnputil par <see cref="PnpUtil"/>.</summary>
    private static string PathOf(RunProcessAction call) => call.Arguments.Split('"')[1];

    /// <summary>Avant Windows 10 1607 et Server 2016, pnputil n'a que ses anciennes options : un pilote par appel, sans sous-dossiers.</summary>
    private static IEnumerable<RunProcessAction> WithFormerOptions(RunProcessAction call, IPlanInputs inputs)
    {
        var path = PathOf(call);
        IReadOnlyList<string> found = path.EndsWith(@"\*.inf", StringComparison.Ordinal)
            ? inputs.EnumerateFiles(WinPath.GetDirectoryName(path)!, "*.inf", call.Arguments.Contains(" /subdirs", StringComparison.Ordinal))
            : [path];
        return (found.Count > 0 ? found : [path]).Select(f => call with
        {
            Arguments = "-i -a " + CommandLine.QuoteAlways(f),
            Description = f == path ? call.Description : $"Installe le pilote {WinPath.GetFileName(f)}",
        });
    }

    /// <summary>Une source dont une partie est écartée demande plusieurs appels : un refus n'empêche pas les suivants, et chacun a sa ligne.</summary>
    private static PlanStep ToPnpUtil(PlanStep step, int build, IPlanInputs inputs)
    {
        var calls = step.Actions.OfType<RunProcessAction>().SelectMany(c => build < 14393 ? WithFormerOptions(c, inputs) : [c]).ToList();
        if (calls.Count <= 1)
        {
            return calls.Count == 0
                ? With(step, step.Actions, step.Report)
                : With(step, [.. step.Actions.Where(a => a is not RunProcessAction), .. calls], [.. step.Report, new ReportEntry(ReportSections.Drivers, ReportStatus.Added, step.Title[DriverPlanner.TitlePrefix.Length..])]);
        }

        static string Line(ReportStatus status, RunProcessAction call)
        {
            var path = PathOf(call);
            var name = path.EndsWith(@"\*.inf", StringComparison.Ordinal) ? WinPath.GetDirectoryName(path)! : WinPath.GetFileName(path);
            return new ReportEntry(ReportSections.Drivers, status, name) { Detail = status == ReportStatus.Refused ? "@CODE@" : null }.ToLine();
        }

        var script = PlanningSupport.Script(
        [
            "$ErrorActionPreference = 'Stop'",
            "$failed = 0",
            "$restart = $false",
            "$calls = @(",
            .. calls.Select((c, i) => $"    @{{ Arguments = {PlanningSupport.PowerShellLiteral(c.Arguments)}; Added = {PlanningSupport.PowerShellLiteral(Line(ReportStatus.Added, c))}; Refused = {PlanningSupport.PowerShellLiteral(Line(ReportStatus.Refused, c))} }}{(i < calls.Count - 1 ? "," : string.Empty)}"),
            ")",
            "foreach ($call in $calls) {",
            "    Write-Host ('> pnputil.exe ' + $call.Arguments)",
            "    $start = New-Object System.Diagnostics.ProcessStartInfo",
            $"    $start.FileName = {PlanningSupport.PowerShellLiteral(calls[0].FileName)}",
            "    $start.Arguments = $call.Arguments",
            "    $start.UseShellExecute = $false",
            "    $process = [System.Diagnostics.Process]::Start($start)",
            "    $process.WaitForExit()",
            "    $code = $process.ExitCode",
            "    $process.Dispose()",
            "    if ($code -eq 3010) { $restart = $true }",
            $"    if (@({string.Join(", ", PnpUtilSuccess)}) -contains $code) {{ Write-Host $call.Added }}",
            "    else { $failed++; Write-Host $call.Refused.Replace('@CODE@', 'pnputil : code ' + $code) }",
            "}",
            "if ($failed -gt 0) { [Console]::Error.WriteLine('pnputil : ' + $failed + ' refus sur ' + $calls.Count); exit 1 }",
            "if ($restart) { exit 3010 }",
        ]);
        return With(step, [new PowerShellAction(script) { Description = $"Installe les pilotes retenus ({calls.Count} appels de pnputil)" }], step.Report);
    }

    /// <summary>Ce que quelques réglages font par une commande plutôt que par le registre.</summary>
    private static IEnumerable<PlanStep> OnlineSettings(PlanContext context)
    {
        var library = InstalledScript.Template("Hooks").TrimStart('\uFEFF');
        foreach (var hook in context.Contributions.SetupCompleteHooks.Where(h => !h.ContainsSecret).OrderBy(h => h.Order).ToList())
        {
            yield return new PlanStep
            {
                Id = context.StepId("installed-setting"),
                Title = hook.Label,
                Phase = PlanPhase.Registry,
                OnFailure = FailurePolicy.Continue,
                Actions = [new PowerShellAction(library + "\r\n" + hook.PowerShell) { Description = hook.Label }],
            };
        }
    }

    /// <summary>Logiciels, chacun par le moteur de la post-installation : conditions, détection, arguments secrets, codes de retour.</summary>
    private static List<PlanStep> Software(PlanContext context)
    {
        var steps = new List<PlanStep>();
        var software = context.Preset.PostSetup?.Software ?? [];
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < software.Count; i++)
        {
            if (software[i] is not { Enabled: true } item)
            {
                continue;
            }

            var copy = item.Copy();
            copy.Embed = false;
            if (copy.RestartAfter == RestartBehavior.Always)
            {
                // Le redémarrage est demandé à la fin, pas au milieu de la correction.
                copy.RestartAfter = RestartBehavior.WhenRequested;
            }

            var name = SafeFileName.From(string.IsNullOrWhiteSpace(item.Name) ? "logiciel" : item.Name, "logiciel").ToLowerInvariant();
            var key = name;
            for (var n = 2; !keys.Add(key); n++)
            {
                key = $"{name}-{n}";
            }

            var issues = new List<ValidationIssue>();
            var model = PostSetupAnalyzer.AnalyzeStandalone(context, copy, i, key, issues);
            context.Issues.AddRange(issues);
            if (model is null)
            {
                continue;
            }

            var planned = model.Software[0];
            var folder = WinPath.Combine(context.Layout.TempDirectory, "Installed", key);
            var script = WinPath.Combine(folder, "installer.ps1");
            var actions = new List<PlanAction>
            {
                new WriteTextFileAction(script, PostSetupScriptGenerator.StandaloneScript(model, report: true)) { Description = "Script d'installation", Encoding = TextFileEncoding.Utf8Bom },
            };
            if (planned.LocalSource is { } source)
            {
                var files = WinPath.Combine(folder, PostSetupPaths.StandaloneFilesFolder);
                actions.Add(planned.CopyFolder
                    ? new CopyAction(WinPath.GetDirectoryName(source) ?? source, files) { Recurse = true, Description = $"Copie le dossier de {planned.DisplayName}" }
                    : new CopyAction(source, WinPath.Combine(files, planned.FileName ?? WinPath.GetFileName(source))) { Description = $"Copie {WinPath.GetFileName(source)}" });
            }

            if (planned.Execution.SecretFile is { } secretFile)
            {
                actions.Add(new WriteTextFileAction(WinPath.Combine(folder, secretFile), planned.Execution.SecretText ?? string.Empty) { Description = "Arguments secrets", Encoding = TextFileEncoding.Utf8Bom, Sensitive = true });
            }

            actions.Add(new RunProcessAction(context.Tools.PowerShellPath, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(script))
            {
                Description = $"Installe {planned.DisplayName}",
                SuccessExitCodes = [0, 3010],
            });

            // Le script dit lui-même s'il a installé le logiciel : il peut être déjà là, ou ne pas concerner cet ordinateur.
            steps.Add(new PlanStep
            {
                Id = context.StepId("software"),
                Title = $"Logiciel : {planned.DisplayName}",
                Phase = PlanPhase.Software,
                OnFailure = item.ContinueOnError ? FailurePolicy.Continue : FailurePolicy.Abort,
                IsLongRunning = true,
                Actions = actions,
                Finally = [new DeletePathAction(folder) { Recurse = true, IgnoreMissing = true, Description = "Supprime les fichiers d'installation" }],
            });
        }

        return steps;
    }

    private static bool IsIgnored(string? path) => path is not null && !AppliedOptions.Any(p => IsUnder(path, p)) && SpecializedPrefixes.Any(p => IsUnder(path, p));

    private static bool IsUnder(string path, string option) =>
        path.StartsWith(option, StringComparison.OrdinalIgnoreCase) && (path.Length == option.Length || path[option.Length] is '.' or '[');

    /// <summary>Ce que le preset demande et qu'un Windows installé ne reçoit pas, dit une seule fois.</summary>
    private static void AddIgnored(PlanContext context, Preset preset, InstalledWindows windows)
    {
        var ignored = IgnoredParts(preset, windows.Online).ToList();
        if (HasPacks(preset, context.Request.WorkspaceRoot))
        {
            ignored.Add("packs de pilotes");
        }

        if (UpdateScheduler.Compute(context).Installers.Count > 0)
        {
            ignored.Add("mise à jour de Sécurité Windows");
        }

        if (ignored.Count > 0)
        {
            var (message, detail) = ShortText.Fit($"Sans effet sur un Windows installé : {string.Join(", ", ignored)}.");
            context.AddIssue(IssueSeverity.Info, InstalledIssueCodes.Ignored, message, detail: detail);
        }

        if (!windows.Online)
        {
            var online = new List<string>();
            if ((preset.PostSetup?.Software ?? []).Any(s => s is { Enabled: true }))
            {
                online.Add("logiciels");
            }

            if (SecureBootPreparation.Steps(preset).Count > 0)
            {
                online.Add("Secure Boot");
            }

            if (preset.BootImage is { ServiceWinRE: true })
            {
                online.Add("WinRE");
            }

            if (preset.Components?.DisableTasks is { Count: > 0 })
            {
                online.Add("tâches désactivées");
            }

            if (preset.Components?.EnableTasks is { Count: > 0 })
            {
                online.Add("tâches activées");
            }
            if (preset.Features?.StartSysmon == true)
            {
                online.Add("Sysmon");
            }

            if (preset.Languages?.KeepUnused == true)
            {
                online.Add("tâches qui retirent les langues inutilisées");
            }

            if (online.Count > 0)
            {
                context.AddIssue(IssueSeverity.Warning, InstalledIssueCodes.OnlineOnly, $"Seulement sur un Windows démarré : {string.Join(", ", online)}.");
            }
        }
    }

    /// <summary>Noms des parties remplies du preset qui ne concernent qu'une image.</summary>
    internal static IReadOnlyList<string> IgnoredParts(Preset preset, bool online)
    {
        var blank = new Preset();
        bool Filled(Func<Preset, object?> part) => !Serialization.NtlikeJson.Serialize(part(preset), indented: false).Equals(Serialization.NtlikeJson.Serialize(part(blank), indented: false), StringComparison.Ordinal);
        var parts = new List<string>();
        void Add(string name, Func<Preset, object?> part)
        {
            if (Filled(part))
            {
                parts.Add(name);
            }
        }

        Add("ajouts", p => p.Additions);
        parts.AddRange(InstalledLanguages.IgnoredParts(preset.Languages, online));
        Add("commandes de construction", p => p.Commands);
        Add("fichier de réponses", p => p.Unattend);
        Add("domaine", p => p.Domain);
        Add("scripts de post-installation", p => p.PostSetup.Scripts);
        Add("images de démarrage", p =>
        {
            // WinRE est traité (InstalledRecovery).
            var boot = Serialization.NtlikeJson.Clone(p.BootImage);
            boot.ServiceWinRE = false;
            return boot;
        });
        Add("support et image produits", p => new object[] { p.Media, p.Output });
        Add("déploiement", p => p.Deployment);
        Add("réglages régionaux, fichiers et apparence", p =>
        {
            var settings = Serialization.NtlikeJson.Clone(p.Settings);
            (settings.Oem, settings.Edition, settings.ProductKey) = (null, null, null);
            return settings;
        });
        Add("pilotes fournis avec Windows", p => p.Drivers.RemoveInboxDrivers);
        Add("nettoyage du magasin de composants", p => new[] { p.Components.TrimComponentStore, p.Updates.StartComponentCleanup, p.Updates.ResetBase, p.Updates.ResetBaseAtFirstStart });
        Add("anciennes versions d'applications", p => p.Components.CleanApps);
        Add("paquets masqués", p => p.Components.UnhidePackages);
        Add("Microsoft Defender à jour", p => p.Updates.Defender);
        Add("composants de Windows à jour", p => p.Updates.Components);
        return parts;
    }

    /// <summary>Des packs de constructeurs sont demandés, et leurs dossiers ne sont pas dans les sources (<see cref="Downloads.Drivers.DriverPackResolver"/>).</summary>
    private static bool HasPacks(Preset preset, string workspace)
    {
        var root = Downloads.Drivers.DriverPackStore.DefaultRoot(workspace);
        return (preset.Drivers?.Packs ?? []).Any(p => p is { Enabled: true } && p.Targets.HasFlag(ImageTargets.Install))
            && !preset.Drivers!.Sources.Any(s => s is not null && WinPath.IsUnder(s.Path, root));
    }
}
