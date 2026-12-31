using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Languages;

/// <summary>Place des langues et des fonctionnalités dans un plan complet, comparée à l'ordre documenté par Microsoft.</summary>
public class LanguagePlanTests
{
    private const string Iso = @"D:\Langues\26100.1_LOF.iso";
    private const string Folder = @"D:\Langues\Dossier";
    private const string Cumulative = @"D:\MAJ\windows11.0-kb5072033-x64_a.msu";
    private const string DotNet = @"D:\MAJ\windows11.0-kb5049624-x64-ndp481_c.msu";
    private const string Rsat = "Rsat.Dns.Tools~~~~0.0.1.0";

    private static InMemoryPlanInputs Inputs(params string[] languages) => new InMemoryPlanInputs()
        .AddFile(TestContexts.IsoRequest().SourcePath, 5L << 30)
        .AddFile(Cumulative, 700L << 20)
        .AddFile(DotNet, 70L << 20)
        .AddImage(Iso, LanguageFiles.Media(languages.Length == 0 ? ["de-DE", "es-ES"] : languages));

    /// <summary>Support de Windows 11 25H2 avec son dossier <c>sources\sxs</c> réel.</summary>
    private static InMemoryPlanInputs WithMedia() => Inputs().AddImage(TestContexts.IsoRequest().SourcePath,
        [@"sources\install.wim", @"sources\sxs\Microsoft-Windows-NetFx3-OnDemand-Package" + LanguageFiles.Token, @"sources\sxs\Microsoft-Windows-InternetExplorer-Optional-Package" + LanguageFiles.Token]);

    private static Preset Preset(Action<Preset> edit)
    {
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Sources = [Iso];
        edit(preset);
        return preset;
    }

    private static BuildPlan Build(Action<Preset> edit, InMemoryPlanInputs? inputs = null, params WimImageInfo[] images)
    {
        var known = images.Length == 0 ? [TestContexts.Windows11Pro(1)] : images;
        var request = TestContexts.IsoRequest([.. known.Select(i => i.Index)]);
        request.KnownImages = [.. known];
        var plan = new PlanBuilder(inputs: inputs ?? Inputs()).Build(Preset(edit), request);
        PlanAssert.WellFormed(plan.Steps.ToList(), plan.Issues);
        foreach (var script in plan.Steps.ActionsOf<PowerShellAction>().Where(a => a.Script.Contains("NtlSources", StringComparison.Ordinal)))
        {
            ScriptChecks.AssertPowerShell51(script.Script);
        }

        return plan;
    }

    private static WimImageInfo Image(int index = 1, int build = 26200, Action<WimImageInfo>? edit = null)
    {
        var info = TestContexts.Windows11Pro(index, build);
        edit?.Invoke(info);
        return info;
    }

    /// <summary>Étapes d'une image, réduites à ce qui compte ici.</summary>
    private static List<string> Order(BuildPlan plan, string prefix) =>
    [
        .. plan.Steps.Where(s => s.Id.StartsWith(prefix, StringComparison.Ordinal)).Select(Kind).OfType<string>(),
    ];

    private static string? Kind(PlanStep step) =>
        step.Id.Split(':')[1] switch
        {
            var id when id.StartsWith("languages-add", StringComparison.Ordinal) => "langues",
            var id when id.StartsWith("languages-features", StringComparison.Ordinal) => "composants",
            var id when id.StartsWith("languages-remove", StringComparison.Ordinal) => "retrait",
            var id when id.StartsWith("languages.", StringComparison.Ordinal) => id,
            var id when id.StartsWith("capabilities-add", StringComparison.Ordinal) => "fonctionnalités",
            _ when step.Actions.Any(a => a.Guard is UpdatePackageGuard { IsPreparation: false }) => "mise à jour " + string.Join('+', step.Actions.Select(a => a.Guard).OfType<UpdatePackageGuard>().SelectMany(g => g.Calls).Select(c => c.File.KbNumber).Distinct()),
            _ when step.Actions.OfType<RunProcessAction>().Any(a => a.Arguments.Contains("StartComponentCleanup", StringComparison.Ordinal)) => "nettoyage",
            _ => null,
        };

    private static string Script(BuildPlan plan, string id) => plan.Steps.Where(s => s.Id.Contains(id, StringComparison.Ordinal)).ActionsOf<PowerShellAction>().First().Script;

    /// <summary>« Update Windows installation media with Dynamic Update » : 9 pile de maintenance, 10 langue, 11 fonctionnalités, 13 cumulative, 14 nettoyage, 15 .NET.</summary>
    [Fact]
    public void Install_FollowsTheOrderOfMicrosoft_AndAppliesTheCumulativeAgainOnce()
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Features.AddCapabilities = [Rsat];
            p.Updates.StartComponentCleanup = true;
            p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative }, new() { Path = DotNet, Kind = UpdateKind.DotNet }];
        });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        var order = Order(plan, "install#1");
        Assert.Equal(2, order.Count(k => k.StartsWith("mise à jour 5072033", StringComparison.Ordinal)));
        Assert.Equal("mise à jour 5072033", order[0]);
        Assert.True(order.IndexOf("langues") < order.IndexOf("composants") && order.IndexOf("composants") < order.IndexOf("fonctionnalités"), string.Join(", ", order));
        Assert.True(order.IndexOf("fonctionnalités") < order.LastIndexOf("mise à jour 5072033"), string.Join(", ", order));
        Assert.True(order.IndexOf("langues") > 0);
        Assert.True(order.LastIndexOf("mise à jour 5072033") < order.IndexOf("languages.verify"), string.Join(", ", order));
        Assert.True(order.IndexOf("nettoyage") > order.LastIndexOf("mise à jour 5072033"), string.Join(", ", order));
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.CumulativeNeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenNothingIsAdded_TheCumulativeIsAppliedOnce(bool changesOnly)
    {
        var plan = Build(p =>
        {
            if (changesOnly)
            {
                p.Languages.Default = "fr-FR";
                p.Languages.Remove = ["en-*"];
            }

            p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative }];
        });

        var order = Order(plan, "install#1").Where(k => k != "languages.verify" && k != "languages.media");
        Assert.Equal(changesOnly ? ["langues", "retrait", "mise à jour 5072033"] : ["mise à jour 5072033"], order);
    }

    /// <summary>Une langue déjà dans l'image, avec des composants demandés : la mise à jour ne repasse que pour ce qui est ajouté.</summary>
    [Fact]
    public void ALanguageThatIsAlreadyThere_AddsNothing()
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["fr-FR"];
            p.Languages.Features = [];
            p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative }];
        });

        Assert.Single(Order(plan, "install#1"), k => k == "mise à jour 5072033");
    }

    [Theory]
    [InlineData(false, "après les langues.")]
    [InlineData(true, "après les langues, les capacités.")]
    public void WithoutACumulative_AnUpdatedImageIsToldOnce(bool withCapability, string expected)
    {
        var plan = Build(
            p =>
            {
                p.Languages.Add = ["de-DE"];
                p.Features.AddCapabilities = withCapability ? [Rsat] : [];
            },
            images: Image(edit: i => i.ServicePackBuild = 6584));

        Assert.Contains("langues", Order(plan, "install#1"));
        Assert.Contains(expected, Assert.Single(plan.Issues, i => i.Code == UpdateIssueCodes.CumulativeNeeded).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_AddThePackAndItsSettings_ThenItsFeatures()
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-de"];
            p.Languages.Default = "de-DE";
            p.Languages.Fallback = "en-US";
            p.Languages.RetailDefaults = true;
            p.Languages.Remove = ["fr-FR"];
        });

        // Un composant refusé ou une langue que DISM garde n'arrête pas la construction, à la différence d'une langue de l'édition qui manque.
        Assert.Equal(FailurePolicy.Abort, plan.Steps.Single(s => s.Id.Contains("languages-add", StringComparison.Ordinal)).OnFailure);
        Assert.Equal(FailurePolicy.Continue, plan.Steps.Single(s => s.Id.Contains("languages-remove", StringComparison.Ordinal)).OnFailure);
        Assert.Equal(FailurePolicy.Continue, plan.Steps.Single(s => s.Id.Contains("languages-features", StringComparison.Ordinal)).OnFailure);
        Assert.True(plan.Steps.FindIndex(s => s.Id.Contains("languages-features", StringComparison.Ordinal)) < plan.Steps.FindIndex(s => s.Id.Contains("languages-remove", StringComparison.Ordinal)));
        var script = Script(plan, "languages-features");
        string[] expected = ["Language.Basic~~~de-DE~0.0.1.0", "Language.OCR~~~de-DE~0.0.1.0", "Language.Handwriting~~~de-DE~0.0.1.0", "Language.TextToSpeech~~~de-DE~0.0.1.0", "Language.Speech~~~de-DE~0.0.1.0"];
        Assert.Equal(expected, expected.OrderBy(e => script.IndexOf(e, StringComparison.Ordinal)));
        Assert.Contains(Iso, script, StringComparison.Ordinal);
        script = Script(plan, "languages-add");
        Assert.DoesNotContain("Language.Basic~", script, StringComparison.Ordinal);
        Assert.Contains(Iso, script, StringComparison.Ordinal);
        Assert.Contains("'/Set-SKUIntlDefaults:de-DE', '/Set-UILangFallback:en-US'", script.ReplaceLineEndings(" "), StringComparison.Ordinal);
        Assert.Contains("/Gen-LangINI", Script(plan, "languages.media"), StringComparison.Ordinal);
    }

    [Fact]
    public void RecoveryAndSetup_ReceiveTheLanguagesInTheirImage()
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Default = "de-DE";
            p.Languages.Recovery = p.Languages.Setup = true;
            p.BootImage.Enabled = p.BootImage.ProcessSetup = p.BootImage.ServiceWinRE = true;
            p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative, Targets = ImageTargets.All }];
        });

        Assert.Contains("langues", Order(plan, "winre"));
        var setup = Order(plan, "boot#2");
        Assert.True(setup.IndexOf("langues") >= 0 && setup.IndexOf("langues") < setup.LastIndexOf("mise à jour 5072033"), string.Join(", ", setup));
        Assert.Equal(2, setup.Count(k => k == "mise à jour 5072033"));
        Assert.Contains("languages.setup", setup);
        Assert.Equal(["mise à jour 5072033", "langues", "mise à jour 5072033"], Order(plan, "boot#1"));
        Assert.Contains("/Set-AllIntl:de-DE", Script(plan, "boot#2:languages-add"), StringComparison.Ordinal);
        Assert.Contains("Tag = 'es-ES'", Script(plan, "languages.setup"), StringComparison.Ordinal);

        // Une langue de Windows PE ou du programme d'installation n'arrête jamais la construction.
        Assert.All(
            plan.Steps.Where(s => !s.Id.StartsWith("install", StringComparison.Ordinal) && s.Id.Contains(":languages", StringComparison.Ordinal)),
            s => Assert.Equal(FailurePolicy.Continue, s.OnFailure));
    }

    /// <summary>Une simple région n'est pas une langue de Windows PE : DISM la refuserait.</summary>
    [Fact]
    public void ARegion_IsNotTheLanguageOfWindowsPE()
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Default = "fr-BE";
            p.Languages.Setup = p.BootImage.Enabled = p.BootImage.ProcessSetup = true;
        });

        Assert.DoesNotContain("fr-BE", Script(plan, "boot#2:languages-add"), StringComparison.Ordinal);
        Assert.DoesNotContain("fr-BE", Script(plan, "languages.setup"), StringComparison.Ordinal);
    }

    /// <summary>Le plan ne promet pas des textes qu'aucune source n'a : ni WinPE-Setup, ni support traduit.</summary>
    [Theory]
    [InlineData(null, "de-DE", true, true)]
    [InlineData(null, "fr-FR", true, false)]
    [InlineData(@"x64\WinPE_OCs\de-de\WinPE-Setup-Client_de-de.cab", "de-DE", false, false)]
    [InlineData(@"arm64\WinPE_OCs\de-de\WinPE-Setup_de-de.cab", "de-DE", true, true)]
    [InlineData(@"sources\de-de\setup.exe.mui", "de-DE", false, false)]
    public void SetupTextsThatNoSourceHolds_AreTold(string? file, string main, bool isTold, bool isDefault)
    {
        BuildPlan Plan(bool setup) => Build(
            p =>
            {
                p.Languages.Add = ["de-DE"];
                p.Languages.Default = main;
                p.Languages.Setup = p.BootImage.Enabled = p.BootImage.ProcessSetup = setup;
            },
            Inputs().AddImage(Iso, [.. LanguageFiles.Media("de-DE"), .. file is null ? [] : (string[])[file]]));

        var issues = Plan(true).Issues.Where(i => i.Code == "NTL-LANG-019").ToList();
        Assert.Equal(isTold ? 1 : 0, issues.Count);
        Assert.All(issues, i => Assert.Equal((IssueSeverity.Warning, "Textes du programme d'installation absents des sources : de-DE.", "languages.setup"), (i.Severity, i.Message, i.Path)));
        Assert.All(issues, i => Assert.Equal(isDefault, i.Detail!.Contains("de-DE reste la langue par défaut demandée", StringComparison.Ordinal)));
        Assert.DoesNotContain(Plan(false).Issues, i => i.Code == "NTL-LANG-019");
    }

    /// <summary>Un support qui a déjà les textes n'en attend pas d'une source ; des fichiers WinPE-Setup, que rien n'y prend, ne comptent pas.</summary>
    [Theory]
    [InlineData(@"sources\de-de\setup.exe.mui", false)]
    [InlineData(@"sources\es-es\setup.exe.mui", true)]
    [InlineData(@"x64\WinPE_OCs\de-de\WinPE-Setup_de-de.cab", true)]
    public void SetupTextsOfTheMediaItself_AreNotMissing(string file, bool isTold)
    {
        var plan = Build(
            p =>
            {
                p.Languages.Add = ["de-DE"];
                p.Languages.Setup = p.BootImage.Enabled = p.BootImage.ProcessSetup = true;
            },
            Inputs().AddImage(TestContexts.IsoRequest().SourcePath, [@"sources\install.wim", file]));

        Assert.Equal(isTold, plan.Issues.Any(i => i.Code == "NTL-LANG-019"));
    }

    /// <summary>Avec une édition par langue, chacune a la sienne par défaut : seule celle que le preset nomme est dite demandée.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("es-es")]
    public void OneEditionPerLanguage_OnlyTheLanguageOfThePreset_IsSaidAsked(string? main)
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            p.Languages.Default = main;
            p.Languages.Setup = p.BootImage.Enabled = p.BootImage.ProcessSetup = true;
        });

        var issues = plan.Issues.Where(i => i.Code == "NTL-LANG-019").ToList();
        Assert.Equal(2, issues.Count);
        Assert.Equal(main is null ? [] : ["es-ES reste la langue par défaut demandée."], issues.SelectMany(i => i.Detail!.Split('\n')).Where(l => l.Contains("reste", StringComparison.Ordinal)));
    }

    [Fact]
    public void OneEditionPerLanguage_DuplicatesTheEditions_AndEachGetsItsLanguage()
    {
        var plan = Build(
            p =>
            {
                p.Languages.Add = ["de-DE", "es-ES"];
                p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            },
            null,
            Image(1),
            Image(2, edit: i => { i.Name = "Windows 11 Entreprise"; i.EditionId = "Enterprise"; }));

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        var exports = plan.Steps.Single(s => s.Id.Contains("install.languages", StringComparison.Ordinal)).Actions.OfType<RunProcessAction>().Select(a => a.Arguments).Where(c => c.Contains("/Export-Image", StringComparison.Ordinal)).ToList();
        Assert.Equal(["1", "2", "1", "1", "2", "2"], exports.Select(c => c.Split("/SourceIndex:")[1].Split(' ')[0]));
        Assert.Contains("/DestinationName:\"Windows 11 Entreprise (es-ES)\"", exports[5], StringComparison.Ordinal);
        Assert.DoesNotContain(plan.Steps, s => s.Title.Contains("retrait de", StringComparison.Ordinal) && s.Id.StartsWith("install#1:", StringComparison.Ordinal));
        var german = Script(plan, "install#3:languages-add");
        Assert.Contains("'/Set-AllIntl:de-DE'", german, StringComparison.Ordinal);
        Assert.Contains("'fr-FR'", Script(plan, "install#3:languages-remove"), StringComparison.Ordinal);
        Assert.DoesNotContain("es-ES", german, StringComparison.Ordinal);
        Assert.Contains(plan.Issues, i => i.Code == LanguageIssueCodes.LayoutEditions && i.Message.Contains("6 éditions", StringComparison.Ordinal));

        // Une construction arrêtée se rouvre avec les éditions de la source, pas avec leurs copies.
        Assert.DoesNotContain(plan.Contents!.Indexes, i => i > 2);
    }

    [Theory]
    [InlineData(null, "Windows 11 Pro (fr-FR)", "Windows 11 Pro (de-DE)", "Windows 11 Pro (es-ES)")]
    [InlineData("Poste", "Poste", "Poste (de-DE)", "Poste (es-ES)")]
    public void Copies_AreNamedAfterTheirEdition(string? rename, params string[] expected)
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            p.Unattend.Enabled = true;
            p.Unattend.EditionName = "Windows 11 Pro";
            if (rename is not null)
            {
                p.Output.Renames = [new EditionRename { Index = 1, Name = rename }];
            }
        });

        var names = plan.Steps.CommandLines().Concat(plan.Steps.ActionsOf<PowerShellAction>().Select(a => a.Script)).ToList();
        Assert.All(expected, n => Assert.Contains(names, c => c.Contains(n, StringComparison.Ordinal)));
        Assert.DoesNotContain(names, c => c.Contains("(fr-FR) (", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == Ntlike.Core.Unattend.UnattendIssueCodes.EditionUnknown);
    }

    /// <summary>Une mise à jour limitée à une édition va aussi dans ses copies.</summary>
    [Fact]
    public void AnUpdateOfAnEdition_GoesInItsCopies()
    {
        var plan = Build(
            p =>
            {
                p.Languages.Add = ["de-DE"];
                p.Languages.Layout = LanguageLayout.ImagePerLanguage;
                p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative, Editions = ["1"] }];
            },
            null,
            Image(1),
            Image(2, edit: i => { i.Name = "Windows 11 Entreprise"; i.EditionId = "Enterprise"; }));

        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.UnknownEdition);
        Assert.Contains("mise à jour 5072033", Order(plan, "install#1:"));
        Assert.Contains("mise à jour 5072033", Order(plan, "install#3:"));
        Assert.DoesNotContain("mise à jour 5072033", Order(plan, "install#2:"));
        Assert.DoesNotContain("mise à jour 5072033", Order(plan, "install#4:"));
    }

    /// <summary>Une source absente, illisible ou d'une autre version de Windows ne donne rien : le reste s'obtient comme sans elle.</summary>
    [Theory]
    [InlineData(@"D:\Langues\absent.iso", LanguageIssueCodes.SourceUnusable)]
    [InlineData(@"D:\Langues\Absent", LanguageIssueCodes.SourceUnusable)]
    [InlineData(@"D:\Langues\22621.1.220506-1250.ni_release_amd64fre_CLIENT_LOF_PACKAGES_OEM.iso", LanguageIssueCodes.SourceVersion)]
    public void AnUnusableSource_DoesNotHideWhatIsMissing(string source, string code)
    {
        var inputs = Inputs();
        if (code == LanguageIssueCodes.SourceVersion)
        {
            inputs.AddImage(source, LanguageFiles.Media("de-DE"));
        }

        BuildPlan Plan(bool download) => Build(p =>
        {
            p.Languages.Sources = [source];
            p.Languages.Add = ["de-DE"];
            p.Languages.Download = download;
        }, inputs);

        var asked = Plan(false);
        Assert.False(asked.HasErrors, string.Join('\n', asked.Issues.Select(i => i.Message)));
        Assert.Contains(asked.Issues, i => i.Code == code && i.Severity == IssueSeverity.Warning);
        Assert.Contains(asked.Issues, i => i.Code == LanguageIssueCodes.NoSource);

        var allowed = Plan(true);
        Assert.False(allowed.HasErrors, string.Join('\n', allowed.Issues.Select(i => i.Message)));
        Assert.Contains(allowed.Issues, i => i.Code == LanguageIssueCodes.ToDownload);
        var script = Script(allowed, "languages-add");
        var downloaded = script.IndexOf(@"C:\NTLike\Updates\Langues\", StringComparison.Ordinal);
        Assert.True(downloaded > 0);
        Assert.True(code != LanguageIssueCodes.SourceVersion || downloaded < script.IndexOf(source, StringComparison.Ordinal), "Le support de la bonne version passe avant.");
    }

    /// <summary>lang.ini nomme toutes les langues du support, écrit une seule fois : aucune édition ne les connaît toutes.</summary>
    [Theory]
    [InlineData(false, "languages.media")]
    [InlineData(true, "languages.setup")]
    public void OneEditionPerLanguage_WritesTheLanguagesOfTheMediaOnce(bool setup, string step)
    {
        var plan = Build(p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            p.Languages.Setup = p.BootImage.Enabled = p.BootImage.ProcessSetup = setup;
        });

        var writers = plan.Steps.Where(s => s.Id.Contains("languages.media", StringComparison.Ordinal) || s.Id.Contains("languages.setup", StringComparison.Ordinal)).ToList();
        Assert.Contains(step, Assert.Single(writers).Id, StringComparison.Ordinal);
        var script = Script(plan, step);
        Assert.Contains("/Gen-LangINI", script, StringComparison.Ordinal);
        Assert.Contains("'es-ES'", script, StringComparison.Ordinal);
    }

    /// <summary>Un module linguistique donné par <c>updates.packages</c> : la langue par défaut et le retrait de l'ancienne viennent après lui, avant la dernière passe.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ADefaultLanguage_WaitsForItsPack(bool autoOrder, bool cumulative)
    {
        const string pack = @"D:\MAJ\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab";
        var plan = Build(p =>
        {
            p.Languages.Default = "de-DE";
            p.Languages.Remove = ["fr-FR"];
            p.Updates.AutoOrder = autoOrder;
            p.Updates.Packages = [new() { Path = pack, Kind = UpdateKind.LanguagePack }, .. cumulative ? [new UpdatePackage { Path = Cumulative, Kind = UpdateKind.Cumulative }] : (UpdatePackage[])[]];
        }, Inputs().AddFile(pack, 1 << 20));

        var ids = plan.Steps.Where(s => s.Id.StartsWith("install#1", StringComparison.Ordinal)).ToList();
        var change = Assert.Single(Enumerable.Range(0, ids.Count), i => ids[i].Id.Contains("languages-add", StringComparison.Ordinal));
        var added = ids.FindIndex(s => new[] { s }.CommandLines().Any(c => c.Contains("Language-Pack_x64_de-de", StringComparison.Ordinal)));
        Assert.InRange(added, 0, change - 1);
        if (cumulative)
        {
            Assert.InRange(ids.FindLastIndex(s => new[] { s }.CommandLines().Any(c => c.Contains("kb5072033", StringComparison.Ordinal))), change + 1, ids.Count);
        }
    }

    [Fact]
    public void KeptEditions_ComeBackAfterTheCopies()
    {
        static void Configure(Preset preset)
        {
            preset.Languages.Add = ["de-DE"];
            preset.Languages.Layout = LanguageLayout.ImagePerLanguage;
            preset.Updates.KeepServicedImage = true;
        }

        var inputs = Inputs("de-DE").AddFile(TestContexts.IsoRequest().SourcePath, 5L << 30);
        var first = Build(Configure, inputs, Image());
        var kept = first.Steps.Where(s => s.Id.Contains("serviced-image.keep", StringComparison.Ordinal)).Select(s => s.Actions.OfType<PowerShellAction>()
            .Select(a => System.Text.RegularExpressions.Regex.Match(a.Script, "poste-[0-9]+-[0-9a-f]{32}")).First(m => m.Success).Value).ToList();
        Assert.Equal(2, kept.Count);
        foreach (var file in kept)
        {
            inputs.AddFile($@"C:\NTLike\Images\Gardees\{file}.wim", 4L << 30);
        }

        var second = Build(Configure, inputs, Image());

        var ids = second.Steps.Select(s => s.Id).ToList();
        Assert.True(ids.FindIndex(i => i.Contains("install.languages", StringComparison.Ordinal)) is >= 0 and var copies && copies < ids.FindIndex(i => i.Contains("install.serviced", StringComparison.Ordinal)));
        Assert.DoesNotContain(ids, i => i.Contains("languages-add", StringComparison.Ordinal));
    }

    [Fact]
    public void AnInterfacePack_BringsItsBaseLanguage()
    {
        var plan = Build(p => p.Languages.Add = ["ca-ES"], images: Image(edit: i => { i.Languages = ["it-IT"]; i.DefaultLanguage = "it-IT"; }), inputs: Inputs("es-ES").AddImage(Iso, [.. LanguageFiles.Media("es-ES"), @"LanguagesAndOptionalFeatures\" + LanguageFiles.Pack("ca-ES", "Lip")]));

        var script = Script(plan, "languages-add");
        Assert.True(script.IndexOf("Tag = 'es-ES'", StringComparison.Ordinal) is > 0 and var first && first < script.IndexOf("Tag = 'ca-ES'", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == LanguageIssueCodes.BaseAdded);
    }

    /// <summary>Windows 10 : les modules d'interface sont des applications, provisionnées après la mise à jour cumulative.</summary>
    [Fact]
    public void Windows10_InterfacePacksAreAppsAfterTheUpdate()
    {
        const string lcu = @"D:\MAJ\windows10.0-kb5072653-x64_a.msu";
        var plan = Build(
            p =>
            {
                p.Languages.Add = ["ca-ES"];
                p.Languages.Default = "ca-ES";
                p.Updates.Packages = [new() { Path = lcu, Kind = UpdateKind.Cumulative }];
            },
            new InMemoryPlanInputs().AddFile(TestContexts.IsoRequest().SourcePath, 5L << 30).AddFile(lcu, 700L << 20)
                .AddImage(Iso, [@"LocalExperiencePack\ca-es\LanguageExperiencePack.ca-ES.Neutral.appx", @"LocalExperiencePack\ca-es\License.xml", .. LanguageFiles.Media("ca-ES", "es-ES")]),
            Image(build: 19045, edit: i => { i.Languages = ["es-ES"]; i.DefaultLanguage = "es-ES"; }));

        var order = Order(plan, "install#1");
        Assert.True(order.IndexOf("languages.apps") > order.LastIndexOf("mise à jour 5072653"), string.Join(", ", order));
        var script = Script(plan, "languages-add");
        Assert.Contains("'/Set-UILang:es-ES'", script, StringComparison.Ordinal);
        Assert.Contains("'/Set-UserLocale:ca-ES'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_TakesItsOwnPacks_AndRefusesThoseOfTheClient()
    {
        static void Server(WimImageInfo i)
        {
            i.InstallationType = "Server Core";
            i.ProductType = "ServerNT";
            i.EditionId = "ServerStandardCore";
        }

        var refused = Build(p => p.Languages.Add = ["de-DE"], images: Image(build: 26100, edit: Server));
        var issue = Assert.Single(refused.Issues, i => i.Code == LanguageIssueCodes.LanguageNotFound);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Contains("client", issue.Detail, StringComparison.Ordinal);

        var inputs = Inputs().AddImage(Iso, [@"LanguagesAndOptionalFeatures\" + LanguageFiles.Pack("de-DE", "Server"), @"LanguagesAndOptionalFeatures\" + LanguageFiles.Feature("Basic", "de-DE")]);
        var accepted = Build(p => p.Languages.Add = ["de-DE"], inputs, Image(build: 26100, edit: Server));
        Assert.False(accepted.HasErrors, string.Join('\n', accepted.Issues.Select(i => i.Message)));
        Assert.Contains("$NtlServer = $true", Script(accepted, "languages-add"), StringComparison.Ordinal);
    }

    /// <summary>Avant Windows 10, une langue n'a pas de composants : rien n'est demandé à DISM, qui ne les connaît pas, ni cherché dans les sources.</summary>
    [Theory]
    [InlineData(9600, false)]
    [InlineData(14393, true)]
    public void BeforeWindows10_ALanguageHasNoFeatures(int build, bool hasFeatures)
    {
        var plan = Build(
            p => (p.Languages.Add, p.Languages.Remove) = (["de-DE"], ["fr-FR"]),
            Inputs().AddImage(Iso, [LanguageFiles.Pack("de-DE", "Server")]),
            Image(build: build, edit: i => (i.InstallationType, i.ProductType, i.EditionId, i.Languages) = ("Server", "ServerNT", "ServerStandard", ["en-US", "fr-FR"])));

        Assert.Equal(hasFeatures, plan.Steps.Exists(s => s.Id.Contains(":languages-features:", StringComparison.Ordinal)));
        Assert.Equal(hasFeatures, plan.Issues.Exists(i => i.Code == LanguageIssueCodes.FeatureNotFound));
        Assert.Contains("$NtlHasCapabilities = $" + (hasFeatures ? "true" : "false"), Script(plan, "languages-remove"), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingFiles_AreDownloadedFromMicrosoft_OrAsked()
    {
        void Wanted(Preset p)
        {
            p.Languages.Sources = [];
            p.Languages.Add = ["de-DE"];
        }

        var asked = Build(Wanted);
        Assert.Contains("software-static.download.prss.microsoft.com", Assert.Single(asked.Issues, i => i.Code == LanguageIssueCodes.NoSource).Detail, StringComparison.Ordinal);

        var allowed = Build(p =>
        {
            Wanted(p);
            p.Languages.Download = true;
        });
        Assert.False(allowed.HasErrors);
        Assert.Contains(@"C:\NTLike\Updates\Langues\", Script(allowed, "languages-add"), StringComparison.Ordinal);
        Assert.Contains(allowed.Issues, i => i.Code == LanguageIssueCodes.ToDownload);

        var unknown = Build(p =>
        {
            Wanted(p);
            p.Languages.Download = true;
        }, images: Image(build: 28000));
        Assert.StartsWith("Fichiers à fournir : modules linguistiques", Assert.Single(unknown.Issues, i => i.Code == LanguageIssueCodes.NoPublicMedia).Message, StringComparison.Ordinal);
    }

    /// <summary>À partir de Windows 11 26H1, l'image ne peut plus recevoir .NET 3.5 : le programme de Microsoft passe au premier démarrage.</summary>
    [Fact]
    public void NetFx3_IsInstalledAtFirstStart_FromBuild28000()
    {
        var plan = Build(p =>
        {
            p.Features.EnableFeatures = ["NetFx3"];
            p.Features.NetFx3Installer = @"D:\Logiciels\ndp35-x64.exe";
        }, Inputs().AddFile(@"D:\Logiciels\ndp35-x64.exe", 1 << 20), Image(build: 28000));

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        Assert.DoesNotContain(plan.Steps.CommandLines(), c => c.Contains("NetFx3", StringComparison.OrdinalIgnoreCase) && c.Contains("/Enable-Feature", StringComparison.Ordinal));
        Assert.Contains(plan.Steps.ActionsOf<CopyAction>(), a => a.Source == @"D:\Logiciels\ndp35-x64.exe");
        Assert.Contains(plan.Steps.ActionsOf<WriteTextFileAction>(), a => a.Content.Contains("ndp35-x64.exe", StringComparison.Ordinal) && a.Content.Contains("/quiet", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == LanguageIssueCodes.NetFx3AtFirstStart);
    }

    [Fact]
    public void UnusedLanguages_CanBeKept()
    {
        var plan = Build(p => p.Languages.KeepUnused = true);

        var values = plan.Steps.ActionsOf<ApplyRegistryAction>().SelectMany(a => a.Operations).ToList();
        Assert.Contains(values, v => v.Name == "BlockCleanupOfUnusedPreinstalledLangPacks" && v.Data == "1");
        Assert.Contains(values, v => v.Name == "AllowLanguageFeaturesUninstall" && v.Data == "0");
        ScriptChecks.AssertPowerShell51(plan.Steps.ActionsOf<WriteTextFileAction>().First(a => a.Content.Contains("LPRemove", StringComparison.Ordinal)).Content);
    }

    [Fact]
    public void AKeptImage_ChangesWithItsLanguagesAndTheirSource()
    {
        static void Edit(Preset p, string tag)
        {
            p.Updates.KeepServicedImage = true;
            p.Languages.Add = [tag];
            p.Updates.Packages = [new() { Path = Cumulative, Kind = UpdateKind.Cumulative }];
        }

        static string Kept(BuildPlan plan) => plan.Steps.Single(s => s.Id.Contains("serviced-image.keep", StringComparison.Ordinal))
            .Actions.OfType<PowerShellAction>().Select(a => System.Text.RegularExpressions.Regex.Match(a.Script, "poste-1-[0-9a-f]{32}")).First(m => m.Success).Value;

        var first = Kept(Build(p => Edit(p, "de-DE")));
        Assert.Equal(first, Kept(Build(p => Edit(p, "de-DE"))));

        // Une langue refusée n'arrête pas la construction : l'image incomplète n'est pas gardée pour la suivante.
        var plan = Build(p => { Edit(p, "de-DE"); p.Languages.Remove = ["en-*"]; });
        var since = plan.Steps.Single(s => s.Id.Contains("serviced-image.keep", StringComparison.Ordinal)).CleanSince;
        Assert.InRange(plan.Steps.FindIndex(s => s.Id == since), 0, plan.Steps.FindIndex(s => s.Id.Contains("languages-remove", StringComparison.Ordinal)));
        Assert.NotEqual(first, Kept(Build(p => Edit(p, "es-ES"))));
        Assert.NotEqual(first, Kept(Build(p => Edit(p, "de-DE"), Inputs().AddFile(Iso, 1L << 30))));
    }

    /// <summary>Une fonctionnalité prise dans un simple dossier garde une commande DISM lisible, sans script.</summary>
    [Fact]
    public void ACapabilityFromAFolder_StaysACommand()
    {
        var inputs = Inputs();
        inputs.AddFile(Folder + @"\Microsoft-Windows-DNS-Tools-FoD-Package" + LanguageFiles.Token, 10);
        var plan = Build(p =>
        {
            p.Languages.Sources = [];
            p.Features.CapabilitySource = Folder;
            p.Features.AddCapabilities = [Rsat];
        }, inputs);

        Assert.Contains(plan.Steps.CommandLines(), c => c.Contains("/Add-Capability /CapabilityName:\"" + Rsat, StringComparison.Ordinal) && c.Contains(Folder, StringComparison.Ordinal));
        Assert.False(plan.HasErrors);
    }

    /// <summary>Le rapport ne montre que ce nom : « Serveur DNS » seul y dirait qu'un serveur a été ajouté à l'image.</summary>
    [Fact]
    public void ARemoteAdministrationTool_IsNamedWithItsCategory()
    {
        var script = Script(Build(p => p.Features.AddCapabilities = [Rsat, "OpenSSH.Server~~~~0.0.1.0"]), "capabilities-add");

        Assert.Contains("Name = 'Outils RSAT : Serveur DNS'", script, StringComparison.Ordinal);
        Assert.Contains("Name = 'Serveur OpenSSH'", script, StringComparison.Ordinal);
    }

    /// <summary>Tout support de Windows a <c>sources\sxs</c> (.NET Framework 3.5 et Internet Explorer) : il ne dit rien d'OpenSSH ni de RSAT.</summary>
    [Theory]
    [InlineData("OpenSSH.Server~~~~0.0.1.0", true)]
    [InlineData(Rsat, true)]
    [InlineData("Microsoft.Windows.Console.Legacy~~~~0.0.1.0", true)]
    [InlineData("NetFX3~~~~", false)]
    [InlineData("App.Support.QuickAssist~~~~0.0.1.0", false)]
    public void TheMedia_GivesOnlyTheFeaturesItHolds(string identity, bool isMissing)
    {
        void Wanted(Preset p)
        {
            p.Languages.Sources = [];
            p.Features.AddCapabilities = [identity];
        }

        var asked = Build(Wanted, WithMedia());
        Assert.Equal(isMissing, asked.Issues.Any(i => i.Code == LanguageIssueCodes.NoSource));

        var allowed = Build(p =>
        {
            Wanted(p);
            p.Languages.Download = true;
        }, WithMedia());
        Assert.Equal(isMissing, allowed.Issues.Any(i => i.Code == LanguageIssueCodes.ToDownload));
    }

    /// <summary>Le nom du paquet décide : une source qui a RSAT n'a pas pour autant OpenSSH.</summary>
    [Fact]
    public void ASourceWithoutTheRequestedFeature_IsTold()
    {
        var inputs = WithMedia().AddFile(Folder + @"\Microsoft-Windows-DNS-Tools-FoD-Package" + LanguageFiles.Token, 10);
        BuildPlan Plan(params string[] identities) => Build(p =>
        {
            p.Languages.Sources = [];
            p.Features.CapabilitySource = Folder;
            p.Features.AddCapabilities = [.. identities];
        }, inputs);

        Assert.DoesNotContain(Plan(Rsat).Issues, i => i.Code == LanguageIssueCodes.NoSource);
        Assert.Contains(Plan(Rsat, "OpenSSH.Server~~~~0.0.1.0").Issues, i => i.Code == LanguageIssueCodes.NoSource);
    }

    [Theory]
    [InlineData(@"D:\Absent", true)]
    [InlineData(@"D:\Absent.iso", true)]
    [InlineData(Iso, false)]
    public void AnAbsentCapabilitySource_IsToldWithARealMedia(string source, bool expected)
    {
        var plan = Build(p =>
        {
            p.Languages.Sources = [];
            p.Features.CapabilitySource = source;
            p.Features.AddCapabilities = [Rsat];
        }, WithMedia());

        Assert.Equal(expected, plan.Issues.Any(i => i.Code == ComponentIssueCodes.SourceNotFound && i.Severity == IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("Core", "NTL-DISM-", false)]
    [InlineData("CoreSingleLanguage", LanguageIssueCodes.SingleLanguageEdition, true)]
    public void ASingleLanguageEdition_IsWarned(string edition, string code, bool expected)
    {
        var plan = Build(p => p.Languages.Add = ["de-DE"], images: Image(edit: i => i.EditionId = edition));

        Assert.Equal(expected, plan.Issues.Any(i => i.Code == code && i.Severity == IssueSeverity.Warning));
    }
}
