using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Source;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class PresetDocumentServiceTests : IDisposable
{
    private const string File1 = @"C:\Presets\poste.ntlike.json";

    private readonly FakePresetFileStore _files = new();
    private readonly SourceTestBench _bench;
    private readonly PresetDocumentService _presets;

    public PresetDocumentServiceTests()
    {
        _bench = new SourceTestBench(services => services.AddSingleton<IPresetFileStore>(_files));
        _presets = _bench.Host.Get<PresetDocumentService>();
    }

    private Preset Preset => _bench.Session.Preset;

    public void Dispose() => _bench.Dispose();

    private static LoadedPreset Loaded(string name = "Poste", int version = Ntlike.Core.Presets.Preset.CurrentSchemaVersion, bool migrated = false, params ValidationIssue[] issues) =>
        new(new Preset { Name = name }, issues, version, migrated);

    private static ValidationIssue Issue(string code, string message, string? path = null, IssueSeverity severity = IssueSeverity.Warning) =>
        new(severity, code, message) { Path = path };

    // ----- Ouverture -----

    [Fact]
    public void OpensAPresetAndRemembersIt()
    {
        _files.OnLoad = _ => Loaded("Poste allégé");
        var replaced = 0;
        _bench.Session.PresetReplaced += (_, _) => replaced++;

        Assert.True(_presets.Open(File1));

        Assert.Equal(("Poste allégé", File1, false), (Preset.Name, _bench.Session.PresetPath, _bench.Session.IsDirty));
        Assert.Equal(1, replaced);
        Assert.Equal([File1], _bench.Session.Settings.RecentPresets);
        Assert.Contains($"Preset ouvert : {File1}", _bench.LogText);
        Assert.NotNull(_presets.Health);
        Assert.Empty(_bench.Dialogs.Messages);
    }

    [Fact]
    public void TellsWhenAnOldFormatWasConverted()
    {
        _files.OnLoad = _ => Loaded(version: 0, migrated: true, issues: Issue(PresetIssueCodes.Migrated, "Champ « x » renommé.", severity: IssueSeverity.Info));

        Assert.True(_presets.Open(File1));

        // La conversion n'est pas écrite sans l'accord de l'utilisateur, mais elle ne doit pas être perdue en silence.
        Assert.True(_bench.Session.IsDirty);
        Assert.Empty(_files.Saved);
        Assert.Empty(_bench.Dialogs.Messages);
        Assert.Contains("du format 0 au format 1", _bench.LogText, StringComparison.Ordinal);
        Assert.Contains("NTL-PRESET-012 : Champ « x » renommé.", _bench.LogText);
    }

    [Fact]
    public void ShowsTheReadWarningsInTheLogAndInADialog()
    {
        var issues = Enumerable.Range(1, 8).Select(i => Issue(PresetIssueCodes.UnknownProperty, $"Propriété inconnue n° {i}.", $"p{i}")).ToArray();
        _files.OnLoad = _ => Loaded(issues: issues);

        Assert.True(_presets.Open(File1));

        var message = Assert.Single(_bench.Dialogs.Messages);
        Assert.Equal("warning", message.Kind);
        Assert.Contains("8 problèmes", message.Message, StringComparison.Ordinal);
        Assert.Contains("• Propriété inconnue n° 6.", message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("n° 7", message.Message, StringComparison.Ordinal);
        Assert.Contains("et 2 autre(s), dans le journal", message.Message, StringComparison.Ordinal);
        Assert.Contains("NTL-PRESET-010 : Propriété inconnue n° 8.", _bench.LogText);
        Assert.False(_bench.Session.IsDirty);
    }

    [Fact]
    public void AnUnreadableFileKeepsTheCurrentPreset()
    {
        Preset.Name = "En cours";
        _bench.Session.MarkDirty();
        _files.OnLoad = _ => throw new PresetFormatException(PresetIssueCodes.InvalidJson, "Ligne 3 : virgule attendue.");

        Assert.False(_presets.Open(File1));

        Assert.Equal(("En cours", true), (Preset.Name, _bench.Session.IsDirty));
        Assert.Null(_bench.Session.PresetPath);
        Assert.Empty(_bench.Session.Settings.RecentPresets);
        var message = Assert.Single(_bench.Dialogs.Messages);
        Assert.Equal("error", message.Kind);
        Assert.Contains("Ligne 3 : virgule attendue.", message.Message, StringComparison.Ordinal);
        Assert.Contains(File1, message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AsksForAFileInTheLastFolder()
    {
        _files.OnLoad = path => Loaded(Path.GetFileName(path.Replace('\\', '/')));
        _presets.Open();
        Assert.Null(_bench.Session.PresetPath);

        _bench.Dialogs.FilesToOpen.Enqueue(File1);
        _presets.Open();
        Assert.Equal(File1, _bench.Session.PresetPath);
    }

    [Fact]
    public void ChecksThePresetWithTheSelectedEdition()
    {
        var preset = new Preset { Name = "Incomplet" };
        preset.Unattend.Enabled = true;
        preset.Unattend.TimeZone = "Fuseau inexistant";
        _files.OnLoad = _ => new LoadedPreset(preset, [], 1, false);
        var changes = 0;
        _presets.HealthChanged += (_, _) => changes++;

        _presets.Open(File1);

        Assert.True(_presets.Health is { HasIssues: true });
        Assert.True(changes >= 1);
        Assert.Contains($"Preset : {_presets.Health!.Text}.", _bench.LogText);
    }

    [Theory]
    [InlineData(0, 0, "aucun problème")]
    [InlineData(1, 0, "1 erreur")]
    [InlineData(0, 1, "1 avertissement")]
    [InlineData(2, 3, "2 erreurs et 3 avertissements")]
    public void SummarisesTheCheck(int errors, int warnings, string expected)
    {
        var health = new PresetHealth(errors, warnings);

        Assert.Equal(expected, health.Text);
        Assert.Equal(errors + warnings > 0, health.HasIssues);
    }

    // ----- Nouveau et modèles -----

    [Fact]
    public void CreatesAnEmptyPreset()
    {
        _files.OnLoad = _ => Loaded();
        _presets.Open(File1);

        _presets.CreateEmpty();

        Assert.Equal((new Preset().Name, null, false), (Preset.Name, _bench.Session.PresetPath, _bench.Session.IsDirty));
        Assert.NotNull(Preset.CreatedAt);
        Assert.Null(_presets.Health);
    }

    [Fact]
    public void CreatesAPresetFromATemplate()
    {
        _bench.PresetDialogs.Template = new PresetTemplateChoice("windows11-pro-allege", "  Postes de l'accueil  ");

        _presets.CreateFromTemplate();

        Assert.Equal(PresetTemplates.List().Select(t => t.Id), _bench.PresetDialogs.OfferedTemplates.Select(t => t.Id));
        Assert.Equal("Postes de l'accueil", Preset.Name);
        Assert.Null(Preset.Author);
        Assert.NotEmpty(Preset.Components.RemoveAppx);
        Assert.Null(_bench.Session.PresetPath);
        Assert.False(_bench.Session.IsDirty);
        Assert.NotNull(_presets.Health);
        Assert.Contains("à partir du modèle « windows11-pro-allege »", _bench.LogText);
    }

    [Theory]
    [InlineData(PresetSystem.Windows, false, PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux, false, PresetSystem.Linux)]
    [InlineData(PresetSystem.Windows, true, PresetSystem.Linux)]
    public void OffersTheTemplatesOfTheOpenImageFirst(PresetSystem preset, bool linuxImage, PresetSystem expected)
    {
        _bench.Session.LoadPreset(new Preset { System = preset }, null);
        if (linuxImage)
        {
            _bench.Session.SourcePath = @"D:\ISO\ubuntu.iso";
            _bench.Session.LinuxImage = new() { Kind = Core.Linux.Images.LinuxImageKind.Casper };
        }

        _presets.CreateFromTemplate();

        var offered = _bench.PresetDialogs.OfferedTemplates;
        Assert.Equal(PresetTemplates.List().Count, offered.Count);
        Assert.Equal(expected, offered[0].System);
        Assert.All(offered.Take(5), t => Assert.Equal(expected, t.System));
    }

    [Fact]
    public void EveryTemplateCanBeUsed()
    {
        foreach (var template in PresetTemplates.List())
        {
            _bench.PresetDialogs.Template = new PresetTemplateChoice(template.Id, string.Empty);
            _presets.CreateFromTemplate();

            Assert.Equal(template.Name, Preset.Name);
            Assert.True(_presets.Health is { Errors: 0 }, $"{template.Id} : {_presets.Health?.Text}");
        }

        Assert.Empty(_bench.Dialogs.Messages);
    }

    [Fact]
    public void CancellingTheTemplateChoiceChangesNothing()
    {
        Preset.Name = "En cours";

        _presets.CreateFromTemplate();

        Assert.Equal("En cours", Preset.Name);
        Assert.Empty(_bench.Dialogs.Messages);
    }

    [Fact]
    public void AnUnknownTemplateIsReported()
    {
        _bench.PresetDialogs.Template = new PresetTemplateChoice("inexistant", "x");

        _presets.CreateFromTemplate();

        Assert.Equal(("error", "Nouveau preset"), (Assert.Single(_bench.Dialogs.Messages).Kind, _bench.Dialogs.Messages[0].Title));
    }

    [Fact]
    public void UnsavedChangesAreNeverDroppedWithoutConsent()
    {
        Preset.Name = "Modifié";
        _bench.Session.MarkDirty();
        _bench.Dialogs.ConfirmAnswer = false;
        _bench.Dialogs.FilesToOpen.Enqueue(File1);
        _bench.PresetDialogs.Template = new PresetTemplateChoice("windows11-pro-allege", "x");
        _files.OnLoad = _ => Loaded();

        _presets.CreateEmpty();
        _presets.CreateFromTemplate();
        _presets.Open();

        Assert.Equal("Modifié", Preset.Name);
        Assert.Equal(3, _bench.Dialogs.Messages.Count(m => m.Kind == "confirm"));
        Assert.Empty(_bench.PresetDialogs.OfferedTemplates);
    }

    // ----- Enregistrement -----

    [Fact]
    public void SavesInTheCurrentFileWithDates()
    {
        _files.OnLoad = _ => Loaded();
        _presets.Open(File1);
        _bench.Session.MarkDirty();

        Assert.True(_presets.Save());

        var saved = Assert.Single(_files.Saved);
        Assert.Equal(File1, saved.Path);
        Assert.Equal(Preset.ModifiedAt, saved.ModifiedAt);
        Assert.NotNull(saved.ModifiedAt);
        Assert.Equal(Preset.ModifiedAt, Preset.CreatedAt);
        Assert.False(_bench.Session.IsDirty);
        Assert.Empty(_bench.PresetDialogs.SaveWarnings);
    }

    [Fact]
    public void ANewPresetAsksForItsFile()
    {
        Assert.False(_presets.Save());
        Assert.Empty(_files.Saved);

        _bench.Dialogs.FilesToSave.Enqueue(File1);
        Assert.True(_presets.Save());
        Assert.Equal(File1, _bench.Session.PresetPath);
        Assert.Equal([File1], _bench.Session.Settings.RecentPresets);
    }

    [Fact]
    public void AFailedSaveKeepsThePresetDirty()
    {
        _files.OnLoad = _ => Loaded();
        _presets.Open(File1);
        _bench.Session.MarkDirty();
        _files.SaveFailure = new UnauthorizedAccessException("Accès refusé.");

        Assert.False(_presets.Save());

        Assert.True(_bench.Session.IsDirty);
        Assert.Null(Preset.ModifiedAt);
        Assert.Null(Preset.CreatedAt);
        Assert.Equal(("error", "Enregistrer le preset", "Accès refusé."), Assert.Single(_bench.Dialogs.Messages));
    }

    [Fact]
    public void WarnsBeforeLosingUnknownProperties()
    {
        _files.OnLoad = _ => Loaded(issues: Issue(PresetIssueCodes.UnknownProperty, "Propriété inconnue.", "components.futur"));
        _presets.Open(File1);
        _bench.Session.MarkDirty();
        _bench.PresetDialogs.SaveChoice = PresetSaveChoice.Cancel;

        Assert.False(_presets.Save());
        Assert.Empty(_files.Saved);
        Assert.True(_bench.Session.IsDirty);
        var warning = Assert.Single(_bench.PresetDialogs.SaveWarnings);
        Assert.Equal((File1, true), (warning.Path, warning.ReplacesFile));
        Assert.Contains("components.futur", Assert.Single(warning.Reasons), StringComparison.Ordinal);

        // Accepté une fois : le fichier ne contient plus ces propriétés, inutile de redemander.
        _bench.PresetDialogs.SaveChoice = PresetSaveChoice.Save;
        Assert.True(_presets.Save());
        Assert.True(_presets.Save());
        Assert.Equal(2, _bench.PresetDialogs.SaveWarnings.Count);
        Assert.Equal(2, _files.Saved.Count);
    }

    [Fact]
    public void AnotherFileKeepsTheOriginalIntact()
    {
        const string Copy = @"C:\Presets\copie.ntlike.json";
        _files.OnLoad = _ => Loaded(issues: Issue(PresetIssueCodes.UnknownProperty, "Propriété inconnue.", "components.futur"));
        _presets.Open(File1);
        _bench.PresetDialogs.SaveChoice = PresetSaveChoice.SaveAs;
        _bench.Dialogs.FilesToSave.Enqueue(Copy);

        Assert.True(_presets.Save());

        Assert.Equal([Copy], _files.Saved.Select(s => s.Path));
        Assert.Equal(Copy, _bench.Session.PresetPath);

        // Le fichier d'origine n'a pas été touché ; la copie n'a rien perdu.
        Assert.True(_presets.Save());
        Assert.Single(_bench.PresetDialogs.SaveWarnings);
    }

    [Fact]
    public void WarnsBeforeWritingPlainSecretsWithoutShowingThem()
    {
        Preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Technicien", Password = SecretValue.FromPlain("M0tDePasse!") });
        _bench.Dialogs.FilesToSave.Enqueue(File1);

        Assert.True(_presets.Save());

        var warning = Assert.Single(_bench.PresetDialogs.SaveWarnings);
        Assert.False(warning.ReplacesFile);
        Assert.Contains("en clair", Assert.Single(warning.Reasons), StringComparison.Ordinal);
        Assert.DoesNotContain("M0tDePasse!", warning.Reasons[0] + _bench.LogText, StringComparison.Ordinal);

        Assert.True(_presets.Save());
        Assert.Single(_bench.PresetDialogs.SaveWarnings);
    }

    [Fact]
    public void AProtectedOrRequestedSecretNeedsNoWarning()
    {
        Preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Technicien", Password = SecretValue.PromptAtBuild() });
        _bench.Dialogs.FilesToSave.Enqueue(File1);

        Assert.True(_presets.Save());

        Assert.Empty(_bench.PresetDialogs.SaveWarnings);
    }

    [Theory]
    [InlineData("Poste : accueil/étage 2", "Poste _ accueil_étage 2")]
    [InlineData("  .. ", "preset")]
    [InlineData("a\tb", "a_b")]
    public void SuggestsAValidFileName(string name, string expected) => Assert.Equal(expected, PresetDocumentService.MakeFileName(name));

    // ----- Propriétés -----

    [Fact]
    public void EditsTheProperties()
    {
        var changes = 0;
        _presets.PropertiesChanged += (_, _) => changes++;
        _bench.PresetDialogs.Properties = new PresetProperties(" Postes 2026 ", "  ", " Service informatique ");

        _presets.EditProperties();

        Assert.Equal(("Postes 2026", null, "Service informatique"), (Preset.Name, Preset.Description, Preset.Author));
        Assert.True(_bench.Session.IsDirty);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void ThePropertiesTellTheFileAndTheDates()
    {
        _presets.EditProperties();
        Assert.Equal("Non enregistré", _bench.PresetDialogs.EditedProperties[0].Details);

        var created = new DateTime(2026, 3, 4, 9, 5, 0, DateTimeKind.Local);
        _files.OnLoad = _ => new LoadedPreset(new Preset { Name = "Daté", CreatedAt = created, ModifiedAt = created.AddDays(1) }, [], 1, false);
        _presets.Open(File1);
        _presets.EditProperties();
        Assert.Equal($"{File1}\nCréé le 4 mars 2026, enregistré le 5 mars 2026 à 09:05", _bench.PresetDialogs.EditedProperties[1].Details);
    }

    [Fact]
    public void UnchangedOrCancelledPropertiesDoNotDirtyThePreset()
    {
        _presets.EditProperties();
        _bench.PresetDialogs.Properties = new PresetProperties(Preset.Name, null, null);
        _presets.EditProperties();
        _bench.PresetDialogs.Properties = new PresetProperties("   ", "x", "y");
        _presets.EditProperties();

        Assert.False(_bench.Session.IsDirty);
        Assert.Null(Preset.Description);
        Assert.Equal(3, _bench.PresetDialogs.EditedProperties.Count);
    }
}

/// <summary>Lecture et écriture réelles, sans doublure, dans un dossier temporaire.</summary>
public sealed class PresetFilesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-presets-").FullName;
    private readonly SourceTestBench _bench = new();

    public void Dispose()
    {
        _bench.Dispose();
        TestFolder.Delete(_directory);
    }

    [Fact]
    public void ATemplateSurvivesARoundTrip()
    {
        var presets = _bench.Host.Get<PresetDocumentService>();
        var path = Path.Combine(_directory, "poste.ntlike.json");
        _bench.PresetDialogs.Template = new PresetTemplateChoice("windows11-pro-allege", "Aller-retour é");
        presets.CreateFromTemplate();
        var removed = _bench.Session.Preset.Components.RemoveAppx.ToList();
        _bench.Dialogs.FilesToSave.Enqueue(path);

        Assert.True(presets.SaveAs());
        presets.CreateEmpty();
        Assert.True(presets.Open(path));

        Assert.Equal("Aller-retour é", _bench.Session.Preset.Name);
        Assert.Equal(removed, _bench.Session.Preset.Components.RemoveAppx);
        Assert.Empty(_bench.Dialogs.Messages);
    }

    [Fact]
    public void AFileFromALaterVersionIsRefused()
    {
        var presets = _bench.Host.Get<PresetDocumentService>();
        var path = Path.Combine(_directory, "futur.ntlike.json");
        File.WriteAllText(path, """{ "schemaVersion": 99, "name": "Futur" }""");

        Assert.False(presets.Open(path));

        Assert.Equal("error", Assert.Single(_bench.Dialogs.Messages).Kind);
        Assert.Contains("99", _bench.Dialogs.Messages[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownPropertiesAreReportedThenProtected()
    {
        var presets = _bench.Host.Get<PresetDocumentService>();
        var path = Path.Combine(_directory, "etendu.ntlike.json");
        File.WriteAllText(path, """{ "schemaVersion": 1, "name": "Étendu", "optionFuture": true }""");

        Assert.True(presets.Open(path));
        Assert.Contains("optionFuture", Assert.Single(_bench.Dialogs.Messages).Message, StringComparison.Ordinal);

        _bench.PresetDialogs.SaveChoice = PresetSaveChoice.Cancel;
        Assert.False(presets.Save());
        Assert.Contains("optionFuture", Assert.Single(_bench.PresetDialogs.SaveWarnings).Reasons[0], StringComparison.Ordinal);
        Assert.Contains("optionFuture", File.ReadAllText(path), StringComparison.Ordinal);
    }
}

/// <summary>Repli sans boîtes dédiées (hôte qui n'en fournit pas).</summary>
public sealed class BasicPresetDialogsTests
{
    private readonly Ntlike.App.Tests.Infrastructure.FakeDialogService _dialogs = new();

    [Fact]
    public void ChoosesATemplateByItsIdentifier()
    {
        var basic = new BasicPresetDialogs(_dialogs);
        _dialogs.TextAnswers.Enqueue(" WINDOWS11-pro-allege ");
        _dialogs.TextAnswers.Enqueue("inconnu");

        Assert.Equal("windows11-pro-allege", basic.ChooseTemplate(PresetTemplates.List())?.TemplateId);
        Assert.Null(basic.ChooseTemplate(PresetTemplates.List()));
        Assert.Null(basic.ChooseTemplate([]));
    }

    [Fact]
    public void EditsTheNameAndConfirmsTheSave()
    {
        var basic = new BasicPresetDialogs(_dialogs);
        _dialogs.TextAnswers.Enqueue(" Nouveau nom ");
        Assert.Equal(new PresetProperties("Nouveau nom", "d", "a"), basic.EditProperties(new PresetProperties("Ancien", "d", "a")));

        Assert.Equal(PresetSaveChoice.Save, basic.ConfirmSave(new PresetSaveWarning("x", ["Raison."], true)));
        _dialogs.ConfirmAnswer = false;
        Assert.Equal(PresetSaveChoice.Cancel, basic.ConfirmSave(new PresetSaveWarning("x", ["Raison."], true)));
        Assert.All(_dialogs.Messages, m => Assert.Contains("Raison.", m.Message, StringComparison.Ordinal));
    }
}
