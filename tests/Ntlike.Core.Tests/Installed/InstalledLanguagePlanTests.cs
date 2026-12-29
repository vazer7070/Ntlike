using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Languages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Languages;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Plan des langues et de l'édition d'un Windows installé, démarré ou éteint.</summary>
public sealed class InstalledLanguagePlanTests
{
    private const string Private = "ABCDE-FGHJK-MNPQR-TVWXY-23467";
    private const string Iso = @"D:\Langues.iso";

    private static readonly InstalledWindows Pc = InstalledPlanTests.Pc with { Languages = ["fr-FR"] };
    private static readonly InstalledWindows Off = Pc with { Root = @"E:\", Online = false };
    private static readonly InstalledWindows Server = Pc with { Computer = "SRV-1", EditionId = "ServerStandard", Release = "24H2", Build = 26100, InstallationType = "Server" };

    private static InMemoryPlanInputs Sources(params string[] tags) =>
        new InMemoryPlanInputs().AddFile(@"D:\MAJ\windows11.0-kb5079999-x64.msu", 1000).AddImage(Iso, [.. tags.SelectMany(t => new[] { LanguageFiles.Pack(t), LanguageFiles.Feature("Basic", t) }).Select(f => @"LanguagesAndOptionalFeatures\" + f)]);

    private static Preset German(bool source = false, bool cumulative = false)
    {
        var preset = new Preset { Name = "Langues" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Features = [LanguageFeature.Basic];
        if (source)
        {
            preset.Languages.Sources = [Iso];
        }

        if (cumulative)
        {
            preset.Updates.Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }];
        }

        return preset;
    }

    private static Preset Edition(string? edition, string? key = null) => new() { Name = "Édition", Settings = new SystemSettingsOptions { Edition = edition, ProductKey = key } };

    private static BuildPlan Build(Preset preset, InstalledWindows? windows = null, bool users = false, IPlanInputs? inputs = null)
    {
        var plan = InstalledPlanTests.Build(preset, windows ?? Pc, users: users, inputs: inputs);
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        Assert.All(plan.Issues, i => Assert.True(i.Message.Length <= 120, i.Message));
        return plan;
    }

    private static string[] Ids(BuildPlan plan) => [.. plan.Steps.Select(s => s.Id.Split(':')[1])];

    private static string[] Codes(BuildPlan plan) => [.. plan.Issues.Select(i => i.Code).Order(StringComparer.Ordinal)];

    [Fact]
    public void Started_TheScriptAddsTheLanguages_ThenTheCumulativeIsAddedAgain()
    {
        var plan = Build(German(source: true, cumulative: true), inputs: Sources("de-DE"));

        Assert.Equal(["prepare", "installed-languages", "updates-cu", "cleanup"], Ids(plan));
        var command = Assert.Single(plan.Steps.CommandLines(), c => c.Contains("-Section languages", StringComparison.Ordinal));
        var marker = command.Split("-Marker \"")[1].Split('"')[0];
        var update = plan.Steps.Single(s => s.Id.Contains("updates-cu", StringComparison.Ordinal));
        Assert.All(update.Actions.Where(a => a.Guard is UpdatePackageGuard), a => Assert.Equal(marker, ((UpdatePackageGuard)a.Guard!).AddedMarker));
        Assert.Contains(update.Actions, a => a.Guard is UpdatePackageGuard);
        Assert.All(new[] { plan.Steps[0], plan.Steps[^1] }, s => Assert.Contains(s.Actions.OfType<DeletePathAction>(), a => a.Path == marker));
        Assert.Empty(plan.Issues);
    }

    [Fact]
    public void Started_WhatComesFromAFileWithoutACumulative_IsTold()
    {
        var plan = Build(German(source: true), inputs: Sources("de-DE"));
        Assert.Equal([UpdateIssueCodes.CumulativeNeeded], Codes(plan));
        Assert.DoesNotContain(plan.Steps.CommandLines(), c => c.Contains("-Marker", StringComparison.Ordinal));
    }

    [Fact]
    public void Started_TheOriginOfEachLanguage_IsTold()
    {
        // Sans source : Windows Update.
        Assert.Equal("Prises dans Windows Update : de-DE.", Assert.Single(Build(German()).Issues).Message);

        // Réservé aux sources, qui ne l'ont pas.
        var preset = German(source: true);
        var lost = Assert.Single(Build(preset, inputs: Sources("it-IT")).Issues, i => i.Code == InstalledIssueCodes.LanguagesNotFound);
        Assert.Equal((IssueSeverity.Warning, "Aucune source pour de-DE."), (lost.Severity, lost.Message));
        Assert.Contains("features.limitAccess", lost.Detail, StringComparison.Ordinal);
        preset.Features.LimitAccess = false;
        Assert.Contains(InstalledIssueCodes.LanguagesFromUpdate, Codes(Build(preset, inputs: Sources("it-IT"))));

        // Windows Server n'a pas de langue dans Windows Update.
        Assert.Contains(InstalledIssueCodes.LanguagesNotFound, Codes(Build(German(), Server)));

        // Déjà là : rien à dire.
        Assert.Empty(Build(German(), Pc with { Languages = ["fr-FR", "de-DE"] }).Issues);
        Assert.Contains(LanguageIssueCodes.SingleLanguageEdition, Codes(Build(German(), Pc with { EditionId = "CoreSingleLanguage" })));
    }

    /// <summary>Une région n'a que des composants, que Windows Update donne aussi à un serveur.</summary>
    [Fact]
    public void Started_ARegionAlone_ComesFromWindowsUpdate()
    {
        var preset = new Preset { Name = "Région" };
        preset.Languages.Add = ["fr-BE"];
        preset.Languages.Features = [LanguageFeature.Basic];
        preset.Features.LimitAccess = false;
        foreach (var windows in new[] { Pc, Server })
        {
            var plan = Build(preset, windows);
            Assert.Equal(["prepare", "installed-languages", "cleanup"], Ids(plan));
            Assert.DoesNotContain(InstalledIssueCodes.LanguagesNotFound, Codes(plan));
        }
    }

    [Fact]
    public void Started_TheDefaultOfExistingAccounts_IsAChoice()
    {
        var preset = German();
        preset.Languages.Default = "de-DE";
        Assert.Contains(InstalledIssueCodes.LanguageOfAccounts, Codes(Build(preset)));
        var plan = Build(preset, users: true);
        Assert.DoesNotContain(InstalledIssueCodes.LanguageOfAccounts, Codes(plan));
        Assert.Contains(plan.Steps.CommandLines(), c => c.Contains("-Section languages", StringComparison.Ordinal) && c.Contains("-Users", StringComparison.Ordinal));

        preset.Languages.Add = [];
        Assert.Contains(LanguageIssueCodes.DefaultMissing, Codes(Build(preset)));
        preset.Languages.Default = null;
        preset.Languages.Remove = ["fr-FR"];
        Assert.Contains(LanguageIssueCodes.DefaultRemoved, Codes(Build(preset)));
    }

    [Fact]
    public void TurnedOff_TheStepsAreThoseOfAnImage()
    {
        var preset = German(source: true, cumulative: true);
        preset.Languages.Default = "de-DE";
        preset.Languages.Remove = ["es-*"];
        preset.Components.RemoveAppx = ["Clipchamp.Clipchamp"];

        var plan = Build(preset, Off, inputs: Sources("de-DE"));

        Assert.Equal(["prepare", "installed-apps", "updates-cu-ssu", "languages-add", "updates-cu", "installed-apps", "languages.verify", "cleanup"], Ids(plan));
        Assert.All(plan.Steps, s => Assert.Equal(Off.Label, s.TargetLabel));
        var script = Assert.Single(plan.Steps.ActionsOf<PowerShellAction>(), a => a.Script.Contains("/Set-AllIntl:de-DE", StringComparison.Ordinal)).Script;
        Assert.Contains("'E:\\", script, StringComparison.Ordinal);
        Assert.DoesNotContain(plan.Steps.CommandLines(), c => c.Contains("-Section languages", StringComparison.Ordinal) || c.Contains("/Online", StringComparison.Ordinal));
        Assert.DoesNotContain(InstalledIssueCodes.Ignored, Codes(plan));
    }

    [Fact]
    public void WhatOnlyAnImageHas_IsNamed()
    {
        var preset = German();
        (preset.Languages.Setup, preset.Languages.Recovery, preset.Languages.Layout) = (true, true, LanguageLayout.ImagePerLanguage);
        preset.Settings.TimeZone = "Romance Standard Time";
        preset.Settings.Edition = "Professional";

        var ignored = Build(preset).Issues.Single(i => i.Code == InstalledIssueCodes.Ignored);
        var text = ignored.Message + ignored.Detail;
        Assert.All(["langues du programme d'installation", "langues de WinRE", "une édition par langue", "réglages régionaux, fichiers et apparence"], part => Assert.Contains(part, text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AStartedClient_ChangesItsEditionLast_AndBothEditionsAreNamed()
    {
        var preset = Edition("Education");
        preset.Languages.Add = ["de-DE"];

        var plan = Build(preset);

        Assert.Equal(["prepare", "installed-languages", "installed-edition", "cleanup"], Ids(plan));
        var change = plan.Issues.Single(i => i.Code == InstalledIssueCodes.EditionChange);
        Assert.Equal((IssueSeverity.Warning, "PC-12 passe de Professional à Education, sans retour : Windows redémarre seul dans les deux heures."), (change.Severity, change.Message));
        Assert.Equal(change.Message, InstalledConfirmation.EditionChange(plan));
        Assert.Contains(InstalledIssueCodes.EditionPublicKey, Codes(plan));
        Assert.All(plan.Steps.CommandLines(), c => Assert.DoesNotContain(ProductKeyCatalog.FindGvlk("Education", 26200)!.Key, c, StringComparison.Ordinal));

        Assert.Null(InstalledConfirmation.EditionChange(Build(Edition("Professional"))));
        Assert.Equal([InstalledIssueCodes.NothingToDo], Codes(Build(Edition("Professional"))));
    }

    [Fact]
    public void APrivateKey_IsOnlyInTheSensitiveFileOfItsStep()
    {
        var preset = Edition("Education", Private);
        preset.Registry.Operations = [new() { Key = @"HKLM\SOFTWARE\Essai", Name = "Jeton", Type = RegistryValueType.String, Data = "MotDePasse!42", Sensitive = true }];

        var plan = Build(preset);

        Assert.DoesNotContain(Private, PlanTextRenderer.Render(plan), StringComparison.Ordinal);
        Assert.All(plan.Steps.CommandLines(), c => Assert.DoesNotContain(Private, c, StringComparison.Ordinal));
        var file = Assert.Single(plan.Steps.ActionsOf<WriteTextFileAction>(), a => a.Content.Contains(Private, StringComparison.Ordinal));
        Assert.True(file.Sensitive);
        Assert.Equal($"productKey={Private}\r\n", file.Content);
        var step = plan.Steps.Single(s => s.Actions.Contains(file));
        Assert.Contains("installed-edition", step.Id, StringComparison.Ordinal);
        Assert.Contains(step.Finally.OfType<DeletePathAction>(), a => a.Path == file.Path);
        Assert.DoesNotContain(InstalledIssueCodes.EditionPublicKey, Codes(plan));
    }

    [Fact]
    public void AStartedServer_IsLeftToTheAdministrator_WithTheCommand()
    {
        var plan = Build(Edition("ServerDatacenter", Private), Server);

        Assert.Empty(plan.Steps);
        var issue = plan.Issues.Single(i => i.Code == InstalledIssueCodes.EditionByHand);
        Assert.Contains("DISM /Online /Set-Edition:ServerDatacenter /ProductKey:XXXXX-XXXXX-XXXXX-XXXXX-XXXXX /AcceptEula", issue.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Private, issue.Detail, StringComparison.Ordinal);

        // La clé seule, elle, s'installe sans ligne de commande.
        Assert.Equal(["prepare", "installed-edition", "cleanup"], Ids(Build(Edition(null, Private), Server)));
    }

    [Fact]
    public void AKeyThatIsMissingOrOfAnotherEdition_IsTold()
    {
        var unknown = Build(Edition("ProfessionalSingleLanguage"));
        Assert.Contains(InstalledIssueCodes.EditionKeyMissing, Codes(unknown));
        Assert.Empty(unknown.Steps);

        var other = Build(Edition(null, ProductKeyCatalog.FindGvlk("Education", 26200)!.Key));
        Assert.Equal("La clé est celle de Education, pas de Professional.", other.Issues.Single(i => i.Code == InstalledIssueCodes.EditionOtherKey).Message);
        Assert.Contains("installed-edition", Ids(other));
    }

    [Fact]
    public void TurnedOff_DismChangesTheEdition_ExceptAnEvaluation()
    {
        var plan = Build(Edition("Education"), Off);
        Assert.Equal(["prepare", "edition", "cleanup"], Ids(plan));
        Assert.Contains(plan.Steps.ActionsOf<PowerShellAction>(), a => a.Script.Contains("'Education'", StringComparison.Ordinal) && a.Script.Contains("/Set-Edition", StringComparison.Ordinal));
        Assert.Contains(InstalledIssueCodes.EditionChange, Codes(plan));

        var evaluation = Build(Edition("ServerStandard"), Server with { Root = @"E:\", Online = false, EditionId = "ServerStandardEval" });
        Assert.Empty(evaluation.Steps);
        Assert.Equal([InstalledIssueCodes.NothingToDo, InstalledIssueCodes.EditionByHand], Codes(evaluation));
    }

    [Fact]
    public void AnInvalidKey_StopsThePlan()
    {
        var plan = InstalledPlanTests.Build(Edition("Education", "ABC"), Pc);
        Assert.True(plan.HasErrors);
    }
}
