using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Languages.Planning;

/// <summary>
/// Langues d'install.wim, de WinRE, de boot.wim et du support, dans l'ordre de Microsoft : pile de maintenance, langues, leurs composants,
/// autres fonctionnalités, mise à jour cumulative, applications, puis réglages et <c>lang.ini</c>.
/// </summary>
/// <remarks>
/// Avec une mise à jour cumulative, <see cref="UpdateScheduler"/> place <see cref="Add"/> entre ses deux passes ; sans elle,
/// <see cref="Remaining"/> l'ajoute et <see cref="UpdatePlanner.RequestCumulative"/> dit ce qui n'est pas à jour.
/// </remarks>
internal static class LanguagePlanner
{
    /// <summary>Ce que l'image courante reçoit doit passer avant la mise à jour cumulative.</summary>
    public static bool AddsPackages(PlanContext context) => context.Target?.Kind switch
    {
        null => false,
        ImageTargetKind.Install => LanguageRequest.Of(context).AddsPackages,
        ImageTargetKind.WinRE => context.Preset.Languages?.Recovery == true && LanguageRequest.Of(context).Packages.Count > 0,
        ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup => context.Preset.Languages?.Setup == true && LanguageRequest.Of(context).Packages.Count > 0,
        _ => false,
    };

    /// <summary>L'édition change de langue par défaut ou en perd, sans rien recevoir.</summary>
    public static bool ChangesOnly(PlanContext context) =>
        context.Target is { Kind: ImageTargetKind.Install } && !AddsPackages(context)
        && LanguageRequest.Of(context) is var request && (request.Remove.Count > 0 || Settings(request, context.Preset.Languages).Count > 0);

    /// <summary>
    /// Changement de langue par défaut et retraits quand rien n'est ajouté : avant les mises à jour, qui n'ont alors plus à les traiter, sauf
    /// si l'une d'elles apporte la langue.
    /// </summary>
    public static IEnumerable<PlanStep> BeforeUpdates(PlanContext context)
    {
        if (context.Target is not { Kind: ImageTargetKind.Install })
        {
            return [];
        }

        Check(context);
        return AddsPackages(context) || UpdateScheduler.Compute(context).HandlesLanguages ? [] : Install(context, PlanPhase.RemoveComponents);
    }

    /// <summary>Ajouts à l'image courante, dans la phase des mises à jour.</summary>
    public static IEnumerable<PlanStep> Add(PlanContext context) =>
        !AddsPackages(context) && !ChangesOnly(context) ? [] : context.RequireTarget().Kind == ImageTargetKind.Install ? Install(context, PlanPhase.Updates) : WinPE(context);

    /// <summary>Ajouts que les mises à jour n'ont pas pris en charge.</summary>
    public static IEnumerable<PlanStep> Remaining(PlanContext context)
    {
        if (!AddsPackages(context) || UpdateScheduler.Compute(context).HandlesLanguages)
        {
            return [];
        }

        if (context.RequireTarget().Kind == ImageTargetKind.Install)
        {
            UpdatePlanner.RequestCumulative(context, "les langues");
        }

        return Add(context);
    }

    /// <summary>Interfaces livrées en application (<c>LanguageExperiencePack</c>), avec les autres applications.</summary>
    public static IEnumerable<PlanStep> Apps(PlanContext context)
    {
        if (context.Target is not { Kind: ImageTargetKind.Install } target || LanguageRequest.Of(context) is not { Apps.Count: > 0 } request)
        {
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId("languages.apps"),
                Title = $"Modules d'interface : {string.Join(", ", request.Apps)}",
                Phase = PlanPhase.EnableFeatures,
                TargetLabel = target.Label,
                IsLongRunning = true,
                Actions =
                [
                    LanguageScripts.Create(
                        context, "Apps.ps1", "Provisionne " + string.Join(", ", request.Apps.Select(LanguageCatalog.NameOf)), context.LanguageNeeds.Paths, ("NtlAdd", Languages(request.Apps, request.Build))),
                ],
            },
        ];
    }

    /// <summary>Fonctionnalités à la demande prises dans un ISO ou dans plusieurs sources.</summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="identities">Identités, dans l'ordre d'ajout.</param>
    /// <param name="phase">Phase de l'étape.</param>
    public static PlanStep Capabilities(PlanContext context, IReadOnlyList<string> identities, PlanPhase phase)
    {
        Report(context);
        return new PlanStep
        {
            Id = context.StepId("capabilities-add"),
            Title = $"Ajout de capacités ({(identities.Count > 1 ? $"{identities.Count} capacités" : "1 capacité")})",
            Phase = phase,
            TargetLabel = context.RequireTarget().Label,
            IsLongRunning = true,
            Actions =
            [
                LanguageScripts.Create(
                    context,
                    "Install.ps1",
                    "Ajoute " + string.Join(", ", identities),
                    context.LanguageNeeds.Paths,
                    Variables(new LanguageRequest(), context, capabilities: identities)),
            ],
        };
    }

    /// <summary>Les capacités demandent un script : leur source est un ISO ou un support entier, ou il y en a plusieurs.</summary>
    public static bool NeedsScript(PlanContext context) =>
        context.LanguageNeeds.Sources is { Count: > 0 } sources
        && (sources.Count > 1 || sources[0].Option != "features.capabilitySource" || LanguageSource.IsImagePath(sources[0].Path) || sources[0].Content?.HasNestedFeatures == true);

    /// <summary>Une fois l'image servie : <c>lang.ini</c>, langues inutilisées à garder, .NET Framework 3.5 et relecture.</summary>
    public static IEnumerable<PlanStep> Finish(PlanContext context)
    {
        if (context.Target is not { Kind: ImageTargetKind.Install } target)
        {
            yield break;
        }

        var request = LanguageRequest.Of(context);
        if (request.ChangesLanguages && context is { IsFirstEdition: true, MediaRoot: { } media } && !(context.EditionLanguages.Count > 0 && WritesSetup(context.Preset)))
        {
            yield return new PlanStep
            {
                Id = context.StepId("languages.media"),
                Title = "Langues du support (lang.ini)",
                Phase = PlanPhase.Settings,
                TargetLabel = "Support d'installation",
                Actions =
                [
                    // Avec une édition par langue, aucune ne connaît toutes les langues du support ; une nouvelle langue par défaut peut y être sans textes.
                    context.EditionLanguages.Count > 0 || (request.Default is not null && !WritesSetup(context.Preset))
                        ? LanguageScripts.Create(
                            context, "LangIni.ps1", "Écrit sources\\lang.ini d'après les langues des éditions", [], ("NtlMedia", media), ("NtlLanguages", context.EditionLanguages.Count > 0 ? MediaLanguages(context) : []))
                        : DismCommand.Create(context, DismArgs.GenLangIni(DismImageRef.Offline(target.MountDirectory), media), "Écrit sources\\lang.ini d'après les langues de l'édition", servicing: true),
                ],
            };
        }

        if (context.Preset.Languages?.KeepUnused == true)
        {
            yield return KeepUnused(context, target);
        }

        foreach (var step in NetFx3(context, target))
        {
            yield return step;
        }

        if (request.Add.Count + request.Features.Count + request.Remove.Count > 0)
        {
            yield return new PlanStep
            {
                Id = context.StepId("languages.verify"),
                Title = "Contrôle des langues",
                Phase = PlanPhase.Settings,
                TargetLabel = target.Label,
                OnFailure = FailurePolicy.Continue,
                Actions = [new VerifyLanguagesAction(target.Label, target.MountDirectory, request.Packages, request.Remove, request.Keep)],
            };
        }
    }

    /// <summary>Textes du programme d'installation et <c>lang.ini</c> du support, avec l'index 2 de boot.wim.</summary>
    public static IEnumerable<PlanStep> Setup(PlanContext context)
    {
        if (context is not { Target: { Kind: ImageTargetKind.BootSetup } target, MediaRoot: { } media, Preset.Languages: { Setup: true } options }
            || LanguageRequest.Of(context) is not { } request
            || (request.Packages.Count == 0 && request.Default is null && context.EditionLanguages.Count == 0))
        {
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId("languages.setup"),
                Title = "Langues du programme d'installation",
                Phase = PlanPhase.Media,
                TargetLabel = target.Label,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    LanguageScripts.Create(
                        context,
                        "Setup.ps1",
                        "Copie les textes traduits dans sources et écrit lang.ini",
                        context.LanguageNeeds.Paths,
                        ("NtlAdd", Languages(request.Packages, request.Build)),
                        ("NtlMedia", media),
                        ("NtlSetupLanguage", SetupLanguage(request)),
                        ("NtlSetupAsked", AsksSetupLanguage(request)),
                        ("NtlLangIniFromImage", context.EditionLanguages.Count > 0)),
                ],
            },
        ];
    }

    /// <summary>L'index 2 de boot.wim reçoit toutes les langues, et écrit <c>lang.ini</c>.</summary>
    private static bool WritesSetup(Preset preset) => preset is { Languages.Setup: true, BootImage: { Enabled: true, ProcessSetup: true } };

    private static List<string> MediaLanguages(PlanContext context) =>
        [.. context.EditionLanguages.OrderBy(l => l.Key).Select(l => l.Value).Concat(context.Request.KnownImages.Where(i => !context.EditionLanguages.ContainsKey(i.Index)).SelectMany(i => i.Languages)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Langue de Windows PE et du programme d'installation ; null pour une simple région (<c>fr-BE</c>), que DISM y refuse.</summary>
    private static string? SetupLanguage(LanguageRequest request) =>
        request.Default is not { } tag || LanguageCatalog.Find(tag)?.Kind == LanguageKind.Region ? null : LanguageRequest.BaseOf(tag, request.Installed) ?? tag;

    /// <summary>Le preset nomme cette langue ; faux pour la langue de base d'un module d'interface.</summary>
    private static bool AsksSetupLanguage(LanguageRequest request) => request.Default is { } tag && tag.Equals(SetupLanguage(request), StringComparison.OrdinalIgnoreCase);

    private static List<PlanStep> Install(PlanContext context, PlanPhase phase)
    {
        var request = LanguageRequest.Of(context);
        var settings = Settings(request, context.Preset.Languages);
        var parts = new List<string>();
        void Part(string verb, IReadOnlyList<string> items)
        {
            if (items.Count > 0)
            {
                parts.Add($"{verb} {PlanningSupport.FormatList(items, 4)}");
            }
        }

        var addsPacks = request.Packages.Any(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase));
        Part("ajout de", addsPacks ? request.Packages : []);
        Part("par défaut", request.Default is { } tag ? [tag] : []);
        var steps = new List<PlanStep>();
        if (addsPacks || settings.Count > 0)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("languages-add"),
                Title = "Langues : " + string.Join(" ; ", parts),
                Phase = phase,
                TargetLabel = context.RequireTarget().Label,
                IsLongRunning = true,
                Actions =
                [
                    LanguageScripts.Create(
                        context,
                        "Install.ps1",
                        "Langues et réglages internationaux",
                        addsPacks ? context.LanguageNeeds.Paths : [],
                        Variables(request with { Features = [] }, context, settings: settings)),
                ],
            });
        }

        if (request.Features.Count > 0)
        {
            // Un composant que DISM refuse n'arrête pas la construction : elle se termine avec des erreurs.
            steps.Add(new PlanStep
            {
                Id = context.StepId("languages-features"),
                Title = $"Composants de langue : {PlanningSupport.FormatList([.. request.Features.Select(f => f.Tag).Distinct()], 4)}",
                Phase = phase,
                TargetLabel = context.RequireTarget().Label,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    LanguageScripts.Create(
                        context,
                        "Install.ps1",
                        "Composants de langue",
                        context.LanguageNeeds.Paths,
                        Variables(request with { Add = [] }, context)),
                ],
            });
        }

        if (request.Remove.Count > 0)
        {
            // Une langue que DISM garde n'arrête pas la construction : elle se termine avec des erreurs.
            steps.Add(new PlanStep
            {
                Id = context.StepId("languages-remove"),
                Title = $"Langues : retrait de {PlanningSupport.FormatList(request.Remove, 4)}",
                Phase = phase,
                TargetLabel = context.RequireTarget().Label,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    LanguageScripts.Create(
                        context,
                        "Remove.ps1",
                        "Langues retirées, avec leurs composants et les textes des fonctionnalités",
                        [],
                        ("NtlRemove", request.Remove),
                        ("NtlKeep", request.Keep),
                        ("NtlHasCapabilities", PlanningSupport.HasCapabilities(context)),
                        ("NtlHasApps", PlanningSupport.HasApps(context)),
                        ("NtlWanted", settings.Select(SystemLanguage).FirstOrDefault(l => l is not null) ?? string.Empty)),
                ],
            });
        }

        return steps;
    }

    /// <summary>Langue du système que règle cette option de DISM, ou null.</summary>
    private static string? SystemLanguage(string setting) =>
        setting.Split(':') is [("/Set-AllIntl" or "/Set-SKUIntlDefaults" or "/Set-UILang"), var tag] ? tag : null;

    private static List<PlanStep> WinPE(PlanContext context)
    {
        var target = context.RequireTarget();
        var request = LanguageRequest.Of(context);
        var main = SetupLanguage(request);
        return
        [
            new PlanStep
            {
                Id = context.StepId("languages-add"),
                Title = $"Langues : ajout de {PlanningSupport.FormatList(request.Packages, 4)}",
                Phase = PlanPhase.Updates,
                TargetLabel = target.Label,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    LanguageScripts.Create(
                        context,
                        "WinPE.ps1",
                        "Langues de Windows PE et de ses composants",
                        context.LanguageNeeds.Paths,
                        ("NtlAdd", Languages(request.Packages, request.Build)),
                        ("NtlSettings", main is null ? Array.Empty<string>() : (string[])[$"/Set-AllIntl:{main}"])),
                ],
            },
        ];
    }

    private static (string Name, object? Value)[] Variables(LanguageRequest request, PlanContext context, IReadOnlyList<string>? capabilities = null, IReadOnlyList<string>? settings = null) =>
    [
        ("NtlAdd", Languages(request.Packages, request.Build)),
        ("NtlServer", LanguageRequest.Of(context).IsServer),
        ("NtlFeatures", request.Features.Select(LanguageScripts.Feature).ToList()),
        ("NtlCapabilities", (capabilities ?? []).Select(LanguageScripts.Capability).ToList()),
        ("NtlLimitAccess", context.Preset.Features?.LimitAccess ?? true),
        ("NtlSettings", settings ?? []),
    ];

    private static List<PsObject> Languages(IEnumerable<string> tags, int? build) => [.. tags.Select(t => LanguageScripts.Language(t, build))];

    /// <summary>Réglages internationaux de l'édition. Ceux de la section « réglages » sont appliqués plus tard et l'emportent.</summary>
    internal static IReadOnlyList<string> Settings(LanguageRequest request, LanguageOptions? options)
    {
        var settings = new List<string>();
        if (request.Default is { } tag)
        {
            var language = LanguageCatalog.Find(tag);
            if (language?.IsApp(request.Build) == true || language?.Kind == LanguageKind.Region)
            {
                // Une application ou une simple région ne peut pas être la langue du système : la langue de base l'est.
                if (LanguageRequest.BaseOf(tag, [.. request.Installed, .. request.Add]) is { } main)
                {
                    settings.Add($"/Set-UILang:{main}");
                }

                settings.Add($"/Set-UserLocale:{tag}");
                settings.Add($"/Set-InputLocale:{tag}");
                if (!IsUnicodeOnly(tag))
                {
                    settings.Add($"/Set-SysLocale:{tag}");
                }
            }
            else
            {
                settings.Add($"/Set-{(options?.RetailDefaults == true ? "SKUIntlDefaults" : "AllIntl")}:{tag}");
            }
        }

        if (!string.IsNullOrWhiteSpace(options?.Fallback))
        {
            settings.Add($"/Set-UILangFallback:{LanguageCatalog.Normalize(options.Fallback)}");
        }

        return settings;
    }

    /// <summary>Windows refuse cette langue pour les programmes non Unicode.</summary>
    internal static bool IsUnicodeOnly(string tag) => UnicodeOnly.Contains(tag.Split('-')[0]);

    /// <summary>Langues sans page de codes : <c>/Set-SysLocale</c> les refuse.</summary>
    private static readonly HashSet<string> UnicodeOnly = new(
        ["am", "hy", "as", "bn", "dv", "ka", "gu", "hi", "kn", "kk", "km", "kok", "lo", "ml", "mt", "mi", "mr", "ne", "or", "ps", "pa", "si", "syr", "ta", "te", "bo", "ii"],
        StringComparer.OrdinalIgnoreCase);

    private static PlanStep KeepUnused(PlanContext context, ImageTarget target)
    {
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Langues inutilisées conservées",
            Order = 5,
            PowerShell = PlanningSupport.Script(
            [
                "foreach ($ntlTask in @('AppxDeploymentClient\\Pre-staged app cleanup', 'MUI\\LPRemove', 'LanguageComponentsInstaller\\Uninstallation')) {",
                "    $ntlPath = '\\Microsoft\\Windows\\' + (Split-Path -Parent $ntlTask) + '\\'",
                "    if (Get-ScheduledTask -TaskPath $ntlPath -TaskName (Split-Path -Leaf $ntlTask) -ErrorAction SilentlyContinue) {",
                "        $null = Disable-ScheduledTask -TaskPath $ntlPath -TaskName (Split-Path -Leaf $ntlTask)",
                "    }",
                "}",
            ]),
        });
        var translation = OfflineRegistryTranslator.Translate(
            [
                Value(@"HKLM\SOFTWARE\Policies\Microsoft\Control Panel\International", "BlockCleanupOfUnusedPreinstalledLangPacks", "1"),
                Value(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\TextInput", "AllowLanguageFeaturesUninstall", "0"),
            ],
            null);
        return RegistryPlanner.BuildHiveStep(
            context,
            target,
            "languages.keep",
            "Langues inutilisées : conservées après l'installation",
            PlanPhase.Registry,
            translation.Hives,
            [new ApplyRegistryAction(translation.OfflineOperations) { Description = "Empêche Windows de retirer les langues que personne n'utilise" }],
            scope: null);

        static RegistryOperation Value(string key, string name, string data) => new() { Key = key, Name = name, Type = RegistryValueType.DWord, Data = data };
    }

    /// <summary>.NET Framework 3.5 à partir de Windows 11 26H1 : programme de Microsoft, lancé sur le poste (l'image ne peut pas le recevoir).</summary>
    private static IEnumerable<PlanStep> NetFx3(PlanContext context, ImageTarget target)
    {
        if (NetFx3Installer(context) is not { } installer)
        {
            yield break;
        }

        var name = WinPath.GetFileName(installer);
        var relative = WinPath.Combine(PayloadConventions.SoftwareFolder, "NetFx3", name);
        PlanningSupport.AddIssueOnce(
            context, IssueSeverity.Info, LanguageIssueCodes.NetFx3AtFirstStart, ".NET Framework 3.5 est installé au premier démarrage du poste.", "features.enableFeatures",
            $"Windows ne l'a plus parmi ses fonctionnalités depuis la build 28000. Programme : {installer}");
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = ".NET Framework 3.5",
            Stage = PostSetupHookStage.Final,
            Order = 6,
            PowerShell = PlanningSupport.Script(
            [
                $"$ntlFile = Join-Path $NtlikeRoot {PlanningSupport.PowerShellLiteral(relative)}",
                WinPath.GetExtension(name).Equals(".msi", StringComparison.OrdinalIgnoreCase)
                    ? "$null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\\msiexec.exe') -ArgumentList ('/i \"' + $ntlFile + '\" /qn /norestart') -TimeoutMinutes 60"
                    : "$null = Invoke-NtlikeProcess -FilePath $ntlFile -ArgumentList '/quiet' -TimeoutMinutes 60",
            ]),
        });
        yield return new PlanStep
        {
            Id = context.StepId("netfx3.copy"),
            Title = ".NET Framework 3.5 : programme copié dans l'image",
            Phase = PlanPhase.Files,
            TargetLabel = target.Label,
            Actions = [new CopyAction(installer, context.InImage(PayloadConventions.InImage(relative))) { Recurse = false, Description = $"Copie {name}" }],
        };
    }

    /// <summary>Programme d'installation de .NET Framework 3.5 pour cette image, ou null si elle l'a parmi ses fonctionnalités.</summary>
    internal static string? NetFx3Installer(PlanContext context) =>
        PlanningSupport.ResolveBuild(context) > ComponentPlanner.NetFx3LastFeatureBuild && ComponentPlanner.EnablesNetFx3(context.Preset)
            ? PlanningSupport.ExpandPath(context, context.Preset.Features?.NetFx3Installer, out _) ?? context.LanguageNeeds.NetFx3Installer
            : null;

    internal static void Report(PlanContext context) => PlanningSupport.AddIssuesOnce(context, context.LanguageNeeds.Issues.Select(ShortText.Fit));

    /// <summary>Remarques sur les langues demandées pour cette édition.</summary>
    private static void Check(PlanContext context)
    {
        if (context.Preset.Languages is not { } options)
        {
            return;
        }

        var request = LanguageRequest.Of(context);
        if (!request.ChangesLanguages && request.Features.Count == 0)
        {
            return;
        }

        void Add(IssueSeverity severity, string code, string message, string path, string? detail = null) =>
            PlanningSupport.AddIssueOnce(context, severity, code, message, path, detail);

        Report(context);
        var target = context.RequireTarget();
        foreach (var (main, tag) in request.Bases)
        {
            Add(IssueSeverity.Info, LanguageIssueCodes.BaseAdded, $"{main} est ajouté : le module d'interface {tag} en dépend.", "languages.add");
        }

        foreach (var tag in request.Add)
        {
            var language = LanguageCatalog.Find(tag);
            if (request.IsServer && language?.Kind == LanguageKind.Interface)
            {
                Add(IssueSeverity.Warning, LanguageIssueCodes.NotAvailable, $"{LanguageCatalog.NameOf(tag)} n'existe pas pour Windows Server.", "languages.add", "Les modules d'interface sont réservés à Windows client.");
            }
            else if (language?.MaxBuild is { } last && request.Build > last)
            {
                Add(IssueSeverity.Warning, LanguageIssueCodes.NotAvailable, $"{LanguageCatalog.NameOf(tag)} n'est plus livré pour la build {request.Build}.", "languages.add");
            }
        }

        if (request.Packages.Any(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase)) && target.Info?.EditionId is { } edition
            && (edition.Contains("SingleLanguage", StringComparison.OrdinalIgnoreCase) || edition.Contains("CountrySpecific", StringComparison.OrdinalIgnoreCase)))
        {
            Add(IssueSeverity.Warning, LanguageIssueCodes.SingleLanguageEdition, $"{target.Name ?? edition} n'accepte pas d'autre langue d'affichage.", "languages.add", "La licence de cette édition est limitée à sa langue d'origine.");
        }

        if (request.Default is { } main_ && request.Installed.Count > 0 && LanguageCatalog.Find(main_)?.Kind != LanguageKind.Region
            && !request.Final.Contains(main_, StringComparer.OrdinalIgnoreCase) && !HasLanguagePackUpdate(context) && !request.IsRemoved(main_))
        {
            Add(IssueSeverity.Warning, LanguageIssueCodes.DefaultMissing, $"La langue par défaut {main_} n'est pas dans l'image : ajoutez-la.", "languages.default", $"Langues de l'image : {string.Join(", ", request.Installed)}.");
        }

        var current = request.Default ?? target.Info?.DefaultLanguage;
        if (current is not null && request.IsRemoved(LanguageCatalog.Normalize(current)) && !request.Remove.Where(r => Wildcard.IsMatch(current, r)).All(Wildcard.HasWildcards))
        {
            Add(IssueSeverity.Warning, LanguageIssueCodes.DefaultRemoved, $"{current} est retiré alors que c'est la langue par défaut.", "languages.remove", "Choisissez une autre langue par défaut, sinon DISM refuse le retrait.");
        }

        CheckFiles(context, request, options, Add);
    }

    private static bool HasLanguagePackUpdate(PlanContext context) =>
        (context.Preset.Updates?.Packages ?? []).Exists(p => p is { Enabled: true, Kind: UpdateKind.LanguagePack });

    private static void CheckFiles(PlanContext context, LanguageRequest request, LanguageOptions options, Action<IssueSeverity, string, string, string, string?> add)
    {
        var needs = context.LanguageNeeds;
        if (!needs.IsCertain || needs.Sources.Count == 0)
        {
            return;
        }

        var sources = needs.Sources.Select(s => s.Content!).ToList();
        var architecture = PlanningSupport.KnownArchitecture(context);
        var missing = request.Packages
            .Where(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase)
                && !sources.Exists(s => s.FindPack(LanguageCatalog.Find(t) ?? new LanguageInfo { Tag = t }, request.IsServer, architecture) is not null))
            .Concat(request.Apps.Where(t => !sources.Exists(s => s.FindApp(t) is not null)))
            .ToList();
        if (missing.Count > 0)
        {
            var other = request.IsServer ? sources.Exists(s => s.ClientPacks.Count > 0) : sources.Exists(s => s.ServerPacks.Count > 0);
            add(IssueSeverity.Error, LanguageIssueCodes.LanguageNotFound, $"Langue absente des sources : {PlanningSupport.FormatList(missing, 4)}.", "languages.add",
                (other ? "Les sources contiennent les langues de Windows " + (request.IsServer ? "client" : "Server") + ", qui ne vont pas dans cette image.\n" : string.Empty)
                + "Langues des sources : " + string.Join(", ", sources.SelectMany(s => s.Languages).Distinct(StringComparer.OrdinalIgnoreCase).DefaultIfEmpty("aucune")) + ".");
        }

        var absent = request.Features.Where(c => !sources.Exists(s => s.Find(c, architecture) is not null)).ToList();
        if (absent.Count > 0)
        {
            add(IssueSeverity.Info, LanguageIssueCodes.FeatureNotFound, $"Composants de langue absents des sources : {absent.Count}.", "languages.features", string.Join('\n', absent.Select(c => c.Identity)));
        }

        if (options.Setup)
        {
            var withoutTexts = request.Packages.Where(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase) && !sources.Exists(s => s.FindSetup(t, architecture) is not null)).ToList();
            if (withoutTexts.Count > 0 && context is { MediaRoot: not null, Inputs.IsAvailable: true, Request.SourcePath: { Length: > 0 } path } && LanguageSource.Read(context.Inputs, WinPath.Normalize(path)) is { } media)
            {
                withoutTexts.RemoveAll(media.HasSetupTexts);
            }

            if (withoutTexts.Count > 0)
            {
                add(IssueSeverity.Warning, LanguageIssueCodes.SetupTextsNotFound, $"Textes du programme d'installation absents des sources : {PlanningSupport.FormatList(withoutTexts, 4)}.", "languages.setup",
                    "Ils viennent d'un support de Windows dans cette langue, ou des fichiers WinPE-Setup du dossier WinPE_OCs."
                    + (AsksSetupLanguage(request) && request.Default!.Equals(LanguageCatalog.Normalize(options.Default ?? string.Empty), StringComparison.OrdinalIgnoreCase) && withoutTexts.Contains(request.Default, StringComparer.OrdinalIgnoreCase)
                        ? $"\n{request.Default} reste la langue par défaut demandée." : string.Empty));
            }
        }

        if (options.Recovery || options.Setup)
        {
            var withoutWinPE = request.Packages.Where(t => !sources.Exists(s => s.FindWinPE(t, architecture) is not null)).ToList();
            if (withoutWinPE.Count > 0)
            {
                add(IssueSeverity.Warning, LanguageIssueCodes.WinPELanguageNotFound, $"Langue de Windows PE absente des sources : {PlanningSupport.FormatList(withoutWinPE, 4)}.", options.Setup ? "languages.setup" : "languages.recovery",
                    "Elle vient de l'ISO « Languages and Optional Features » de la version, ou du dossier WinPE_OCs de l'ADK.");
            }
        }
    }
}
