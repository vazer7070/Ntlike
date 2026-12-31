using Ntlike.Core.Compose;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>
/// Ce que la seconde relecture a trouvé : build choisi par son numéro KB, contrôle de la nouvelle image, image .wim du disque, emplacement
/// partagé, preset qui fige un build.
/// </summary>
public sealed class ComposerReviewTests : IAsyncLifetime
{
    private readonly ComposeWorld _world = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _world.DisposeAsync();

    /// <summary>
    /// Le build choisi vaut aussi par son numéro KB, même pour un fichier que NTLike ne reconnaît plus (recopié, daté autrement) : un support
    /// refait au-delà n'est pas une nouveauté, et une image déjà au-delà n'attend pas chaque nuit la mise à jour qu'elle contient.
    /// </summary>
    [Theory]
    [InlineData(ComposeWorld.Second)]
    [InlineData("KB5100001")]
    public async Task A_chosen_update_is_reached_whatever_the_date_of_the_kept_file(string build)
    {
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Updates = CompositionUpdates.Build, Build = build });
        AssertBuilt(await _world.BuildAsync(composition));
        var kept = _world.Output("Parc.iso");
        File.SetLastWriteTimeUtc(kept, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var before = File.ReadAllBytes(kept);

        _world.PublishMedia(ComposeWorld.Third);
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        for (var night = 1; night <= 2; night++)
        {
            var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
            Assert.True(outcome.State == CompositionOutcomeState.NothingToDo, $"nuit {night} : {outcome.State} {string.Join(" ; ", outcome.Look?.Reasons ?? [])}");
        }

        Assert.Equal(before, File.ReadAllBytes(kept));

        // Seul un support au-delà du build est publié et la bibliothèque est vide : l'image le dépasse, et rien n'est refait la nuit suivante.
        var late = composition with { Name = "Parc tardif" };
        Directory.Delete(Path.Combine(_world.Workspace, "Images"), recursive: true);
        AssertBuilt(await _world.BuildAsync(late));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc tardif.iso"))).ServicePackBuild);
        var next = await _world.BuildAsync(late, new ComposeOptions { IfNewer = true });
        Assert.True(next.State == CompositionOutcomeState.NothingToDo, string.Join(" ; ", next.Look?.Reasons ?? []));
    }

    /// <summary>
    /// Tenue à un build, une composition refaite pour une autre raison (son emplacement) repart du support encore dans la bibliothèque quand le
    /// catalogue n'en propose plus qu'un au-delà : elle reste à son build. Sans ce support, elle le dépasse, et le dit.
    /// </summary>
    [Theory]
    [InlineData(ComposeWorld.Second)]
    [InlineData("KB5100001")]
    public async Task A_composition_held_at_a_build_is_rebuilt_from_the_media_still_in_the_library(string build)
    {
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Updates = CompositionUpdates.Build, Build = build });
        AssertBuilt(await _world.BuildAsync(composition));
        _world.PublishMedia(ComposeWorld.Third);
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");

        var moved = composition with { Output = _world.At("partage") + Path.DirectorySeparatorChar };
        var outcome = await _world.BuildAsync(moved, new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);
        Assert.Contains(ComposeWorld.First, outcome.Look!.Base!.Name, StringComparison.Ordinal);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(Path.Combine(_world.At("partage"), "Parc.iso"))).ServicePackBuild);
        Assert.DoesNotContain(outcome.Issues, i => i.Code == UpdateIssueCodes.OnlineBuildPassed);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(moved, new ComposeOptions { IfNewer = true })).State);

        Directory.Delete(Path.Combine(_world.Workspace, "Images"), recursive: true);
        var again = composition with { Output = _world.At("ailleurs") + Path.DirectorySeparatorChar };
        outcome = await _world.BuildAsync(again, new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(Path.Combine(_world.At("ailleurs"), "Parc.iso"))).ServicePackBuild);
        Assert.Equal(build == ComposeWorld.Second, outcome.Issues.Any(i => i.Code == UpdateIssueCodes.OnlineBuildPassed && i.Severity == IssueSeverity.Warning));
    }

    /// <summary>
    /// Avec un preset qui ne cherche pas la mise à jour cumulative, le build que la composition demande est atteint quand même. Celui que le
    /// preset fige ne fait que dater ses autres mises à jour : l'image n'est pas refusée, une fois construite, pour être restée à celui du support.
    /// </summary>
    [Theory]
    [InlineData(ComposeWorld.Second, null, 8037)]
    [InlineData("KB5100001", null, 8037)]
    [InlineData(null, ComposeWorld.Second, 8000)]
    [InlineData(null, "KB5100001", 8000)]
    public async Task A_preset_without_the_cumulative_update_never_fails_a_build_that_is_chosen(string? chosen, string? frozen, int revision)
    {
        var file = _world.At("parc.json");
        var preset = new Preset { Name = "Parc" };
        (preset.Updates.Online.Kinds, preset.Updates.Online.Build) = ([UpdateKind.DotNet], frozen);
        PresetSerializer.SaveFile(file, preset);
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Preset = file, Updates = chosen is null ? CompositionUpdates.Latest : CompositionUpdates.Build, Build = chosen });

        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(revision, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.iso"))).ServicePackBuild);
        var next = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        Assert.True(next.State == CompositionOutcomeState.NothingToDo, string.Join(" ; ", next.Look?.Reasons ?? []));
    }

    /// <summary>
    /// Rien dans l'image ne dit quelle mise à jour du programme d'installation elle a reçue. Celle qu'aucune construction n'ajouterait (un fichier
    /// .wim n'a pas ce programme, ou le preset donne déjà la sienne) la ferait refaire chaque nuit ; une autre, publiée ensuite, est une nouveauté.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_setup_update_that_no_build_adds_is_never_news(bool isFile)
    {
        PublishSetup(60, 5100060, "11/10/2026");
        var preset = new Preset { Name = "Parc" };
        preset.Updates.Packages.Add(new UpdatePackage { Path = _world.At("windows11.0-kb5100060-x64.cab"), Kind = UpdateKind.SetupDynamicUpdate });
        await File.WriteAllBytesAsync(preset.Updates.Packages[0].Path, [1, 2, 3]);
        PresetSerializer.SaveFile(_world.At("parc.json"), preset);
        var composition = isFile
            ? ComposeWorld.Sample(c => c with
            {
                Name = "Parc", Version = null, Result = CompositionResult.Wim,
                Source = FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Core", "Professional").Save(_world.At("gardee/install.wim")),
            })
            : ComposeWorld.Sample(c => c with { Name = "Parc", Preset = _world.At("parc.json") });

        AssertBuilt(await _world.BuildAsync(composition));
        var next = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        Assert.True(next.State == CompositionOutcomeState.NothingToDo, string.Join(" ; ", next.Look?.Reasons ?? []));

        PublishSetup(61, 5100061, "12/8/2026");
        _world.Time.Advance(TimeSpan.FromDays(1));
        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.Equal(isFile ? string.Empty : "Mise à jour publiée : KB5100061 (mise à jour dynamique du programme d'installation).", string.Join(" ; ", look.Reasons));
    }

    /// <summary>Une mise à jour que le catalogue nomme sans en donner les fichiers ne peut pas être ajoutée, mais l'image n'est pas dite à jour.</summary>
    [Fact]
    public async Task An_update_without_its_files_is_still_news()
    {
        PublishSetup(60, 5100060, "11/10/2026");
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc" });
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Empty((await _world.CreateComposer().LookAsync(composition)).Reasons);

        PublishSetup(61, 5100061, "12/8/2026", isWhole: false);
        _world.Time.Advance(TimeSpan.FromDays(1));
        Assert.Contains("KB5100061", Assert.Single((await _world.CreateComposer().LookAsync(composition)).Reasons), StringComparison.Ordinal);
    }

    private void PublishSetup(int id, int kb, string date, bool isWhole = true) => _world.Site.Updates.Add(
        new Downloads.Updates.SiteUpdate(Downloads.Updates.CatalogSite.Id(id), $"2026-{date.Split('/')[0]} Setup Dynamic Update for Windows 11 Version 25H2 for x64-based Systems (KB{kb})", date)
        {
            Products = "Windows 11 and later Dynamic Update",
            Files = isWhole ? [($"windows11.0-kb{kb}-x64_{id:d40}.cab", [1, 2, 3])] : [],
        });

    /// <summary>
    /// Le contrôle attend le build de la mise à jour cumulative choisie, pas celui du support : une image restée en deçà, sans la langue
    /// demandée, ou qui ne se lit pas, ne remplace pas la précédente.
    /// </summary>
    [Theory]
    [InlineData(ComposeWorld.Second, "fr-FR", ComposeWorld.First, "Build de la nouvelle image : 26200.8000, en deçà de la mise à jour demandée (26200.8037).")]
    [InlineData("KB5100001", "fr-FR", ComposeWorld.First, "Build de la nouvelle image : 26200.8000, en deçà de la mise à jour demandée (26200.8037).")]
    [InlineData(ComposeWorld.Second, "de-DE", ComposeWorld.Second, "Langue demandée absente de la nouvelle image : fr-FR.")]
    [InlineData(ComposeWorld.Second, null, ComposeWorld.Second, "Nouvelle image illisible : ")]
    public async Task The_check_refuses_an_image_that_is_not_the_one_asked(string chosen, string? language, string build, string problem)
    {
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Updates = CompositionUpdates.Build, Build = chosen });
        AssertBuilt(await _world.BuildAsync(composition));
        var before = File.ReadAllBytes(_world.Output("Parc.iso"));

        // Une commande du preset, un autre programme : quelque chose remplace l'image juste avant l'ISO.
        _world.Tools.Before = c =>
        {
            if (c.Contains("création de l'ISO", StringComparison.Ordinal))
            {
                var image = Path.Combine(_world.Workspace, "Media", "sources", "install.wim");
                if (language is null)
                {
                    File.WriteAllText(image, "abîmée");
                }
                else
                {
                    FakeWindowsTools.Install(build, language, "Professional").Save(image);
                }
            }
        };

        var outcome = await _world.BuildAsync(composition);
        Assert.True(outcome.State == CompositionOutcomeState.Failed, $"{outcome.State} {outcome.Error}");
        Assert.Contains(problem, outcome.Error, StringComparison.Ordinal);
        Assert.Contains("L'image précédente reste en place.", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_world.Output("Parc.iso")));
    }

    /// <summary>
    /// Avec une édition par langue, chaque édition n'en porte qu'une : une langue demandée n'est absente que si aucune édition ne l'a, au
    /// contrôle comme la nuit suivante.
    /// </summary>
    [Fact]
    public async Task A_language_is_missing_only_when_no_edition_holds_it()
    {
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc" });
        var packages = FakeWindowsTools.Edition(FakeWindowsTools.Cumulative(ComposeWorld.Second));
        _world.Tools.Before = c =>
        {
            if (c.Contains("création de l'ISO", StringComparison.Ordinal))
            {
                new TestWim().Image("Professional", ComposeWorld.Second, "de-DE", packages).Image("Professional", ComposeWorld.Second, "fr-FR", packages)
                    .Save(Path.Combine(_world.Workspace, "Media", "sources", "install.wim"));
            }
        };

        var outcome = await _world.BuildAsync(composition);
        AssertBuilt(outcome);
        Assert.DoesNotContain(outcome.Result!.Warnings, w => w.Contains("absente", StringComparison.Ordinal));
        Assert.Equal(["de-DE", "fr-FR"], WindowsImageReader.ReadEditions(_world.Output("Parc.iso")).SelectMany(e => e.Languages));

        // Recopié, le fichier n'est plus reconnu à sa date : ses éditions et ses langues disent encore que c'est l'image demandée.
        _world.Tools.Before = null;
        File.SetLastWriteTimeUtc(_world.Output("Parc.iso"), new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.True(!look.IsNeeded, string.Join(" ; ", look.Reasons));

        IReadOnlyList<WimImageInfo> editions = [new() { Index = 1, Languages = ["de-DE"] }, new() { Index = 2, Languages = ["fr-FR"] }, new() { Index = 3 }];
        Assert.Equal((false, false, true), (CheckCompositionAction.LacksLanguage(editions, "fr-FR"), CheckCompositionAction.LacksLanguage(editions, "DE-de"), CheckCompositionAction.LacksLanguage(editions, "es-ES")));
        Assert.False(CheckCompositionAction.LacksLanguage([new() { Index = 1 }], "fr-FR"));
    }

    /// <summary>
    /// Deux compositions de la même édition au même emplacement : le fichier de l'autre a les éditions et les langues demandées, mais ce n'est
    /// pas l'image de celle-ci (preset, mises à jour). Celle dont c'est le fichier reste à jour.
    /// </summary>
    [Fact]
    public async Task The_image_of_another_composition_with_the_same_editions_is_not_this_one()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Output.Renames.Add(new EditionRename { Index = 2, Name = "Poste de bureau" });
        var file = _world.At("poste.json");
        PresetSerializer.SaveFile(file, preset);
        var a = ComposeWorld.Sample(c => c with { Name = "A", Preset = file, Output = "{output}/parc.iso" });
        var b = ComposeWorld.Sample(c => c with { Name = "B", Output = "{output}/parc.iso" });
        AssertBuilt(await _world.BuildAsync(a));

        // Construite une heure avant l'autre : taille et date à la seconde disent si un fichier est celui de NTLike.
        var store = _world.CreateComposer().Store;
        var state = store.Find("A")!.State;
        store.Save("A", state with { Stamp = state.Stamp! with { Modified = state.Stamp.Modified.AddHours(-1) } });
        File.SetLastWriteTimeUtc(_world.Output("parc.iso"), File.GetLastWriteTimeUtc(_world.Output("parc.iso")).AddHours(-1));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(a, new ComposeOptions { IfNewer = true })).State);
        AssertBuilt(await _world.BuildAsync(b));

        var look = await _world.CreateComposer().LookAsync(a);
        Assert.Equal(["L'image gardée a été modifiée."], look.Reasons);
        Assert.Contains(look.Issues, i => i.Code == ComposeIssueCodes.SharedOutput);
        look = await _world.CreateComposer().LookAsync(b);
        Assert.True(!look.IsNeeded, string.Join(" ; ", look.Reasons));
    }

    /// <summary>
    /// L'image .wim de départ n'est jamais la copie de travail, même rangée dans Output de l'espace de travail : elle garde ses éditions, la
    /// nuit suivante ne refait rien, et un autre fichier de Output du même nom n'est pas remplacé.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_wim_of_the_disk_is_copied_before_it_is_modified_wherever_it_is(bool inOutput)
    {
        var source = FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Core", "Professional").Save(inOutput ? _world.Output("install.wim") : _world.At("gardee/install.wim"));
        var other = _world.Output("install.wim");
        if (!inOutput)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllText(other, "le fichier de quelqu'un");
        }

        var (before, beside) = (File.ReadAllBytes(source), File.ReadAllBytes(other));
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Source = source, Version = null, Languages = [], Editions = ["Professional"], Result = CompositionResult.Wim });
        for (var night = 1; night <= 3; night++)
        {
            _world.Tools.Commands.Clear();
            var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
            Assert.True(outcome.State == (night == 1 ? CompositionOutcomeState.Built : CompositionOutcomeState.NothingToDo), $"nuit {night} : {outcome.State} {outcome.Error} {string.Join(" ; ", outcome.Look?.Reasons ?? [])}");
            Assert.Equal(night == 1, _world.Tools.Commands.Count > 0);
            Assert.DoesNotContain(outcome.Issues, i => i.Code == "NTL-DISM-006");
            Assert.Equal(before, File.ReadAllBytes(source));
            Assert.Equal(beside, File.ReadAllBytes(other));
        }

        Assert.Equal(["Core", "Professional"], WindowsImageReader.ReadEditions(source).Select(e => e.EditionId));
        var edition = Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.wim")));
        Assert.Equal(("Professional", 8037), (edition.EditionId, edition.ServicePackBuild!.Value));

        // Du nom de l'image de départ, le résultat ne gêne plus : la copie de travail est ailleurs. Seul le fichier de départ lui-même reste refusé.
        var named = composition with { Name = "install" };
        if (inOutput)
        {
            var look = await _world.CreateComposer().LookAsync(named);
            var refusal = Assert.Single(look.Issues, i => i.Severity == IssueSeverity.Error);
            Assert.Equal((ComposeIssueCodes.InvalidOutput, "output", true), (refusal.Code, refusal.Path, refusal.Message.Length <= 120));
            Assert.Equal(CompositionOutcomeState.Refused, (await _world.BuildAsync(named)).State);
        }
        else
        {
            AssertBuilt(await _world.BuildAsync(named));
            Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(other)).ServicePackBuild);
        }

        Assert.Equal(before, File.ReadAllBytes(source));
    }

    /// <summary>
    /// Une image seule n'a ni programme d'installation ni boot.wim : ni dossier ni ISO n'en sortent. Dit dès la lecture, pas par un dossier
    /// vide tenu pour construit.
    /// </summary>
    [Theory]
    [InlineData(CompositionResult.Folder)]
    [InlineData(CompositionResult.Iso)]
    public async Task A_lone_image_gives_neither_a_folder_nor_an_iso(CompositionResult result)
    {
        var source = FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Core", "Professional").Save(_world.At("gardee/install.wim"));
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Source = source, Version = null, Languages = [], Result = result });

        var look = await _world.CreateComposer().LookAsync(composition);
        var refusal = Assert.Single(look.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal((ComposeIssueCodes.InvalidOutput, "result", true), (refusal.Code, refusal.Path, refusal.Message.Length <= 120 && refusal.Message.Contains("install.wim", StringComparison.Ordinal)));
        var outcome = await _world.BuildAsync(composition);
        Assert.Equal((CompositionOutcomeState.Refused, refusal.Message), (outcome.State, outcome.Error));
        Assert.Empty(_world.Tools.Commands);
        Assert.False(Directory.Exists(_world.Output("Parc")) || File.Exists(_world.Output("Parc.iso")));

        Assert.DoesNotContain((await _world.CreateComposer().LookAsync(composition with { Result = CompositionResult.Wim })).Issues, i => i.Severity == IssueSeverity.Error);
    }

    /// <summary>
    /// Gardée par une version qui écartait le build du preset, une composition « dernières mises à jour » est ramenée à ce build : la raison
    /// le dit, au lieu d'un changement que personne n'a fait, et un avertissement prévient que l'image gardée est au-delà.
    /// </summary>
    [Fact]
    public async Task A_kept_image_beyond_the_build_frozen_in_the_preset_is_named_before_it_is_rebuilt()
    {
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        var file = _world.At("parc.json");
        var preset = new Preset { Name = "Parc" };
        PresetSerializer.SaveFile(file, preset);
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Preset = file });
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.iso"))).ServicePackBuild);

        // La version d'avant gardait l'empreinte de la composition et du preset tels qu'ils sont écrits.
        preset.Updates.Online.Build = ComposeWorld.Second;
        PresetSerializer.SaveFile(file, preset);
        var store = _world.CreateComposer().Store;
        store.Save("Parc", store.Find("Parc")!.State with { Fingerprint = composition.Fingerprint(File.ReadAllText(file)) });

        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.Equal(["Build figé par le preset : 26200.8037."], look.Reasons);
        var frozen = Assert.Single(look.Issues, i => i.Code == ComposeIssueCodes.PresetBuild);
        Assert.True(frozen.Severity == IssueSeverity.Warning && frozen.Message.Length <= 120 && frozen.Message.Contains(ComposeWorld.Second, StringComparison.Ordinal) && frozen.Message.Contains(ComposeWorld.Third, StringComparison.Ordinal), frozen.Message);

        // Aucun refus : l'image est refaite au build figé, et l'avertissement redevient une information.
        AssertBuilt(await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true }));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.iso"))).ServicePackBuild);
        look = await _world.CreateComposer().LookAsync(composition);
        Assert.True(!look.IsNeeded, string.Join(" ; ", look.Reasons));
        Assert.Equal(IssueSeverity.Info, Assert.Single(look.Issues, i => i.Code == ComposeIssueCodes.PresetBuild).Severity);

        // Un preset vraiment changé garde sa raison.
        preset.Output.Renames.Add(new EditionRename { Index = 2, Name = "Poste de bureau" });
        PresetSerializer.SaveFile(file, preset);
        Assert.Equal(["La composition ou son preset a changé."], (await _world.CreateComposer().LookAsync(composition)).Reasons);
    }

    private void AssertBuilt(CompositionOutcome outcome) =>
        Assert.True(outcome.State == CompositionOutcomeState.Built, $"{outcome.State} {outcome.Error}\n{outcome.Detail}\n{string.Join('\n', _world.Tools.Commands.TakeLast(6))}");
}
