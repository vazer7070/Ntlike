using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Downloads;

/// <summary>Onglet « Image à jour » : description, liste, mise à jour, annulation.</summary>
public sealed class ComposeViewModelTests : IDisposable
{
    private readonly TestHost _host = new();

    private ComposeViewModel Page => _host.Get<ComposeViewModel>();

    private DownloadViewModel Downloads => _host.Get<DownloadViewModel>();

    private FakeCompositions Kept => _host.Compositions;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_first_tab_describes_an_image_when_there_is_none()
    {
        await OpenAsync();

        Assert.Equal(DownloadViewModel.ComposeTab, Downloads.SelectedTab);
        Assert.True(Page.IsEditing);
        Assert.False(Page.IsListVisible);
        Assert.False(Page.CanClose);
        Assert.Equal(["La plus récente", "26H2", "25H2", "24H2", "22H2"], Page.Versions.Select(v => v.Label));
        Assert.Equal("La plus récente", Page.SelectedVersion?.Label);
        Assert.Equal("Toutes", Page.Editions);
        Assert.Equal("Windows 11 fr-FR", Page.SuggestedName);
        Assert.Empty(Kept.Requests);
    }

    /// <summary>Une définition abîmée reste visible : son image n'est plus tenue à jour.</summary>
    [Fact]
    public async Task A_definition_that_cannot_be_read_is_shown()
    {
        Kept.Unread.Add(new UnreadComposition("Parc", "$.trial : valeur inconnue"));
        await OpenAsync();
        Assert.Equal(("Illisible : Parc", "Parc : $.trial : valeur inconnue", true), (Page.Unreadable, Page.UnreadableDetail, Page.IsListVisible));

        Kept.Unread.Clear();
        await Page.RefreshAsync();
        Assert.Equal((null, null, false), (Page.Unreadable, Page.UnreadableDetail, Page.IsListVisible));
    }

    /// <summary>Une description gardée sous le nom d'une définition illisible remplacerait son fichier : elle est refusée, sous un autre nom non.</summary>
    [Fact]
    public async Task A_definition_that_cannot_be_read_is_never_replaced_by_a_new_one()
    {
        Kept.Unread.Add(new UnreadComposition("Mon-parc", "$.trial : valeur inconnue"));
        await OpenAsync();
        Page.Name = "mon parc";

        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Une définition illisible porte ce nom.", Page.Problem);
        Assert.Empty(Kept.Kept);

        Page.Name = "Autre parc";
        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Equal((null, "Autre parc"), (Page.Problem, Assert.Single(Kept.Kept).Composition.Name));
    }

    /// <summary>La langue proposée d'office n'est pas ajoutée à une image du disque, qui garde les siennes.</summary>
    [Fact]
    public async Task An_image_of_the_disk_keeps_its_languages_unless_one_is_chosen()
    {
        await OpenAsync();
        Page.Source = @"D:\ISO\Win11_English.iso";
        Assert.Equal((null, "Windows 11"), (Page.Language, Page.SuggestedName));

        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(Kept.Kept).Composition.Languages);

        // Choisie, elle est ajoutée ; sans image du disque, la langue proposée revient.
        Page.NewCommand.Execute(null);
        Page.Source = @"D:\ISO\Win11_English.iso";
        Page.Source = string.Empty;
        Assert.Equal("fr-FR", Page.Language);
        Page.Source = @"D:\ISO\Win11_English.iso";
        Page.Language = "fr-FR";
        Page.AddedLanguages = "de-DE";
        Assert.Equal("Windows 11 fr-FR de-DE", Page.SuggestedName);
    }

    [Fact]
    public async Task A_description_is_kept_then_its_needs_are_read()
    {
        await OpenAsync();
        Page.SelectedVersion = Page.Versions[1];
        Page.Editions = "Pro ; Éducation";
        Page.AddedLanguages = "en-US; de-DE";
        Page.Updates = CompositionUpdates.Build;
        Page.Build = " 26300.8246 ";
        Page.Trial = CompositionTrial.Required;
        Page.Preset = "\"D:\\Presets\\compta.json\"";
        Assert.Equal("Windows 11 26H2 fr-FR en-US de-DE 26300.8246", Page.SuggestedName);

        await Page.SaveCommand.ExecuteAsync(null);

        var composition = Assert.Single(Kept.Kept).Composition;
        Assert.Equal("Windows 11 26H2 fr-FR en-US de-DE 26300.8246", composition.Name);
        Assert.Equal(["Professional", "Education"], composition.Editions);
        Assert.Equal(["fr-FR", "en-US", "de-DE"], composition.Languages);
        Assert.Equal("26300.8246", composition.Build);
        Assert.Equal(@"D:\Presets\compta.json", composition.Preset);
        Assert.False(Page.IsEditing);
        var row = Assert.Single(Page.Rows);
        Assert.Equal("Construire", row.ActionText);
        Assert.Equal("Pas encore construite", row.Details);
        Assert.Equal("5,2 Go à télécharger, 61,5 Go de place, environ 1 h 40 min", row.Needs);
        Assert.Null(row.News);
        Assert.Equal(["lire " + composition.Name], Kept.Requests);
    }

    /// <summary>Le texte tapé reste tel quel pendant la frappe.</summary>
    [Fact]
    public async Task Typed_text_is_not_rewritten_while_typing()
    {
        await OpenAsync();

        Page.Editions = "Pro ; ";
        Assert.Equal("Pro ; ", Page.Editions);
        Page.AddedLanguages = "en-US ;";
        Assert.Equal("en-US ;", Page.AddedLanguages);
        Page.Name = "Poste ";
        Assert.Equal("Poste ", Page.Name);
        Page.Editions = "toutes";
        Page.Name = string.Empty;
        await Page.SaveCommand.ExecuteAsync(null);

        var composition = Assert.Single(Kept.Kept).Composition;
        Assert.Empty(composition.Editions);
        Assert.Equal("Windows 11 fr-FR en-US", composition.Name);
    }

    [Theory]
    [InlineData("Pro N°1", "Édition non reconnue : Pro N°1")]
    [InlineData("Professionnel", null)]
    [InlineData("education", null)]
    [InlineData("ProfessionalWorkstation ; 6", null)]
    public async Task An_edition_is_a_name_an_identifier_or_an_index(string typed, string? problem)
    {
        await OpenAsync();
        Page.Editions = typed;

        await Page.SaveCommand.ExecuteAsync(null);

        Assert.Equal(problem, Page.Problem);
        Assert.Equal(problem is null ? 1 : 0, Kept.Kept.Count);
    }

    [Fact]
    public async Task Two_images_never_share_a_name()
    {
        Kept.Add(new Composition { Name = "Poste", Languages = ["fr-FR"] });
        await OpenAsync();
        Page.NewCommand.Execute(null);
        Page.Name = "POSTE";

        await Page.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Une autre image porte ce nom.", Page.Problem);
        Page.Name = "Poste 2";
        Assert.Null(Page.Problem);
        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["Poste", "Poste 2"], Page.Rows.Select(r => r.Title));
    }

    [Fact]
    public async Task A_name_follows_the_description_until_it_is_typed()
    {
        Kept.Add(new Composition { Languages = ["fr-FR"], Version = "26H2" }, FakeCompositions.Image("26300.1234"));
        await OpenAsync();
        Page.EditCommand.Execute(Page.Rows[0]);
        Assert.Equal("Enregistrer", Page.SaveText);
        Page.Editions = "Pro";

        await Page.SaveCommand.ExecuteAsync(null);

        var kept = Assert.Single(Kept.Kept);
        Assert.Equal("Windows 11 Pro 26H2 fr-FR", kept.Composition.Name);
        Assert.Equal("26300.1234", kept.State.Version);
    }

    [Fact]
    public async Task Linux_offers_its_versions_and_editions()
    {
        await OpenAsync();
        Page.SelectedSystem = Page.Systems.Single(s => s.Label == "Ubuntu");

        Assert.True(Page.IsLinux);
        Assert.Equal(["La plus récente", "26.10", "26.04 LTS", "4.10"], Page.Versions.Select(v => v.Label));
        Assert.Contains("Serveur", Page.Variants);
        Page.SelectedVersion = Page.Versions[2];
        Page.Variant = "Serveur";
        await Page.SaveCommand.ExecuteAsync(null);

        var composition = Assert.Single(Kept.Kept).Composition;
        Assert.Equal((PresetSystem.Linux, "ubuntu", "26.04", "Serveur"), (composition.System, composition.Distribution, composition.Version, composition.Variant));
        Assert.Empty(composition.Validate());
    }

    [Fact]
    public async Task Without_an_answer_the_newest_version_stays_offered()
    {
        ((FakeLinuxCatalogs)_host.Get<ILinuxCatalogs>()).Before = _ => throw new DownloadException(DownloadErrorKind.NotFound, "releases.ubuntu.com ne répond pas.");
        await OpenAsync();
        Page.SelectedSystem = Page.Systems.Single(s => s.Label == "Ubuntu");

        Assert.Equal(["La plus récente"], Page.Versions.Select(v => v.Label));
        Assert.False(Page.IsLoadingVersions);
        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Single(Kept.Kept);
    }

    /// <summary>Une image publiée malgré une étape facultative en échec le dit sur sa ligne, avant comme après la lecture des publications.</summary>
    [Fact]
    public async Task The_warnings_kept_with_the_image_are_shown_on_its_row()
    {
        string[] kept = ["Étape en échec : Renommage des éditions.", "Étape en échec : Nettoyage."];
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }, FakeCompositions.Image("26300.7019") with { Warnings = kept }).Composition.Name;
        Kept.Add(new Composition { Name = "Sans avertissement", Languages = ["fr-FR"] }, FakeCompositions.Image("26300.7019"));
        Kept.Looks[name] = new CompositionLook();
        Kept.Looks["Sans avertissement"] = new CompositionLook();
        await OpenAsync();
        var row = Page.Rows.Single(r => r.Title == name);
        Assert.Equal((kept[0], string.Join('\n', kept)), (row.Warning, row.WarningDetail));

        await Page.CheckAllCommand.ExecuteAsync(null);
        row = Page.Rows.Single(r => r.Title == name);
        Assert.True(row.IsCurrent);
        Assert.Equal((kept[0], string.Join('\n', kept)), (row.Warning, row.WarningDetail));
        Assert.Equal((null, null), (Page.Rows.Single(r => r.Title == "Sans avertissement").Warning, Page.Rows.Single(r => r.Title == "Sans avertissement").WarningDetail));

        // Un avertissement de la lecture passe d'abord ; ceux de l'image restent dans l'info-bulle. Une erreur les remplace.
        var issue = new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.SharedOutput, "Même emplacement que « B ».");
        row.Look = new CompositionLook { Issues = [issue] };
        Assert.Equal((issue.Message, issue.Message + "\n" + string.Join('\n', kept)), (row.Warning, row.WarningDetail));
        row.Look = new CompositionLook { Issues = [new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.Unreachable, "Le catalogue ne répond pas.")] };
        Assert.Equal((null, null), (row.Warning, row.WarningDetail));
    }

    [Fact]
    public async Task What_microsoft_published_is_told_before_updating()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }, FakeCompositions.Image("26300.7019") with { Trial = TrialCheckState.Right }).Composition.Name;
        Kept.Looks[name] = FakeCompositions.Look(900_000_000, "Mise à jour cumulative KB5099999 publiée.");
        await OpenAsync();
        Assert.StartsWith("26300.7019 · ", Page.Rows[0].Details, StringComparison.Ordinal);
        Assert.EndsWith("essai réussi", Page.Rows[0].Details, StringComparison.Ordinal);

        await Page.CheckAllCommand.ExecuteAsync(null);

        var row = Page.Rows[0];
        Assert.Equal("Mettre à jour", row.ActionText);
        Assert.Equal("Mise à jour cumulative KB5099999 publiée.", row.News);
        await Page.UpdateCommand.ExecuteAsync(row);

        // Taille, place et durée étaient affichées : pas de question.
        Assert.Empty(_host.Dialogs.Messages);
        Assert.Equal([$"lire {name}", $"construire {name} si besoin"], Kept.Requests);
        Assert.True(Page.Rows[0].IsCurrent);
        Assert.Equal("Refaire", Page.Rows[0].ActionText);
        Assert.False(Page.Runner.IsRunning);
    }

    [Fact]
    public async Task Needs_never_shown_are_asked_first()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }).Composition.Name;
        await OpenAsync();
        _host.Dialogs.ConfirmAnswer = false;

        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);

        Assert.Equal(["lire " + name], Kept.Requests);
        Assert.Equal(("confirm", "Construire", $"{name}\n5,2 Go à télécharger, 61,5 Go de place, environ 1 h 40 min. Construire ?"), Assert.Single(_host.Dialogs.Messages));
    }

    [Fact]
    public async Task An_impossible_trial_is_skipped_only_when_asked()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"], Trial = CompositionTrial.Required }).Composition.Name;
        Kept.Looks[name] = FakeCompositions.Look() with
        {
            Issues = [new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.CannotTry, "Essai impossible sur cet ordinateur.") { Detail = "Hyper-V n'est pas activé." }],
        };
        await OpenAsync();
        await Page.CheckAllCommand.ExecuteAsync(null);
        Assert.Equal("Essai impossible sur cet ordinateur.", Page.Rows[0].Error);
        Assert.Null(Page.Rows[0].Needs);

        _host.Dialogs.ConfirmAnswer = false;
        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);
        Assert.DoesNotContain(Kept.Requests, r => r.StartsWith("construire", StringComparison.Ordinal));

        _host.Dialogs.ConfirmAnswer = true;
        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);
        Assert.Contains($"construire {name} si besoin sans essai", Kept.Requests);
    }

    [Fact]
    public async Task A_failure_keeps_the_previous_image_and_says_why()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }, FakeCompositions.Image("26300.7019")).Composition.Name;
        Kept.Build = (_, _, _) => Task.FromResult(new CompositionOutcome(CompositionOutcomeState.Failed) { Error = "Intégration de KB5099999 en échec.", Detail = "0x800f0922", Kept = Kept.Kept[0].State });
        await OpenAsync();
        await Page.CheckAllCommand.ExecuteAsync(null);

        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);

        var row = Page.Rows[0];
        Assert.Equal("Intégration de KB5099999 en échec.", row.Error);
        Assert.Equal("0x800f0922", row.ErrorDetail);
        Assert.True(row.HasImage);
        Assert.Contains(_host.Get<ActivityLog>().Entries, e => e.Message.Contains(name, StringComparison.Ordinal) && e.Message.Contains("KB5099999", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Everything_is_updated_in_one_request()
    {
        var first = Kept.Add(new Composition { Name = "A", Languages = ["fr-FR"] }).Composition.Name;
        var current = Kept.Add(new Composition { Name = "B", Languages = ["fr-FR"] }, FakeCompositions.Image("1")).Composition.Name;
        Kept.Looks[current] = new CompositionLook();
        Kept.Add(new Composition { Name = "C", Languages = ["fr-FR"] });
        await OpenAsync();

        await Page.UpdateAllCommand.ExecuteAsync(null);

        Assert.Equal(["lire A", "lire B", "lire C", "construire A si besoin", "construire C si besoin"], Kept.Requests);
        Assert.Contains("10,4 Go à télécharger, 61,5 Go de place, environ 3 h 20 min", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.NotEmpty(first);

        Kept.Looks["A"] = Kept.Looks["C"] = new CompositionLook();
        _host.Dialogs.Messages.Clear();
        await Page.UpdateAllCommand.ExecuteAsync(null);
        Assert.Equal("Toutes les images sont à jour.", Assert.Single(_host.Dialogs.Messages).Message);
    }

    [Fact]
    public async Task A_silent_publisher_is_told_on_its_line_and_the_others_are_read()
    {
        Kept.Add(new Composition { Name = "A", Languages = ["fr-FR"] });
        Kept.Add(new Composition { Name = "B", Languages = ["fr-FR"] });
        Kept.Before = (name, _) => name == "A" ? throw new DownloadException(DownloadErrorKind.NotFound, "Le catalogue ne répond pas.") : Task.CompletedTask;
        await OpenAsync();

        await Page.CheckAllCommand.ExecuteAsync(null);

        Assert.Equal("Le catalogue ne répond pas.", Page.Rows[0].Error);
        Assert.NotNull(Page.Rows[1].Needs);
        Assert.False(Page.IsLooking);
    }

    [Fact]
    public async Task A_check_can_be_stopped()
    {
        Kept.Add(new Composition { Languages = ["fr-FR"] });
        Kept.Before = (_, token) => Task.Delay(Timeout.Infinite, token);
        await OpenAsync();

        var check = Page.CheckAllCommand.ExecuteAsync(null);
        Assert.True(Page.IsLooking);
        Assert.False(Page.UpdateCommand.CanExecute(Page.Rows[0]));
        Page.CancelCheckCommand.Execute(null);
        await check;

        Assert.False(Page.IsLooking);
        Assert.False(Page.Rows[0].IsLooking);
        Assert.Null(Page.Rows[0].Error);
    }

    [Fact]
    public async Task The_built_image_opens_as_the_source_when_asked()
    {
        Kept.Add(new Composition { Languages = ["fr-FR"] });
        await OpenAsync();
        var opened = new List<string>();
        _host.Messenger.Register<OpenSourceRequest>(this, (_, request) => opened.Add(request.Path));

        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);
        Assert.Empty(opened);

        Page.OpenWhenDone = true;
        await Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);
        Assert.Equal([@"D:\NTLike\Output\image.iso"], opened);
        Assert.True(_host.Get<AppSettings>().OpenComposedImage);
    }

    [Fact]
    public async Task A_running_build_shows_one_progress_and_stops_when_asked()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }).Composition.Name;
        Kept.Build = async (_, options, token) =>
        {
            options.Progress!.Report(new CompositionProgress("Intégration des mises à jour", 41.9, "Étape 5 sur 12"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.Infinite, token));
            Kept.Kept[0] = Kept.Kept[0] with { State = new CompositionState { Pending = new PendingComposition("20261229-1", "x", "y", []) } };
            return new CompositionOutcome(CompositionOutcomeState.Cancelled) { Error = "Demande annulée." };
        };
        await OpenAsync();
        await Page.CheckAllCommand.ExecuteAsync(null);

        var build = Page.UpdateCommand.ExecuteAsync(Page.Rows[0]);

        Assert.True(Page.Runner.IsRunning);
        Assert.Equal((name, "Intégration des mises à jour", "41 %", "Étape 5 sur 12"), (Page.Runner.Name, Page.Runner.Text, Page.Runner.PercentText, Page.Runner.Detail));
        Assert.True(_host.Get<BusyService>().IsBusy);
        Assert.False(Page.UpdateAllCommand.CanExecute(null));
        Page.EditCommand.Execute(Page.Rows[0]);
        await Page.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Cette image est en construction.", Page.Problem);
        Page.CloseCommand.Execute(null);

        // Fermer demande d'abord ; un refus laisse la construction continuer.
        _host.Dialogs.ConfirmAnswer = false;
        Assert.False(_host.Get<AppLifetime>().CanClose());
        Assert.False(Page.Runner.IsCancelling);

        Page.CancelBuildCommand.Execute(null);
        await build;

        Assert.False(_host.Get<BusyService>().IsBusy);
        Assert.Equal("Reprendre", Page.Rows[0].ActionText);
        Assert.Null(Page.Rows[0].Error);
        Assert.True(_host.Get<AppLifetime>().CanClose());
    }

    [Fact]
    public async Task The_command_for_the_task_scheduler_is_copied()
    {
        var name = Kept.Add(new Composition { Languages = ["fr-FR"] }).Composition.Name;
        await OpenAsync();

        Page.CopyCommandCommand.Execute(Page.Rows[0]);
        Assert.Equal($"ntlike compose build \"{name}\" --if-newer", _host.Clipboard.Text);
    }

    [Fact]
    public async Task Removing_a_line_keeps_the_image()
    {
        Kept.Add(new Composition { Languages = ["fr-FR"] }, FakeCompositions.Image("26300.1"));
        await OpenAsync();

        await Page.RemoveCommand.ExecuteAsync(Page.Rows[0]);

        Assert.Empty(Kept.Kept);
        Assert.True(Page.IsEditing);
        Assert.Contains("Son image reste sur le disque.", _host.Dialogs.Messages[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_older_reading_never_replaces_the_last_one()
    {
        Kept.Add(new Composition { Languages = ["fr-FR"] });
        using var isSaved = new ManualResetEventSlim();
        var reads = 0;
        Kept.Listed = kept =>
        {
            // La première lecture est lente : la composition ajoutée pendant ce temps lui manque.
            if (Interlocked.Increment(ref reads) == 1)
            {
                isSaved.Wait(TimeSpan.FromSeconds(10));
            }

            return kept;
        };
        var first = Page.RefreshAsync();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reads) == 1, TimeSpan.FromSeconds(10)));
        Kept.Add(new Composition { Family = WindowsFamily.Server, Languages = ["fr-FR"] });
        var second = Page.RefreshAsync();

        // Sans l'ordre des lectures, la seconde finirait ici.
        await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(300)));
        isSaved.Set();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(["Windows 11 fr-FR", "Windows Server fr-FR"], Page.Rows.Select(r => r.Title));
    }

    private async Task OpenAsync()
    {
        Downloads.Choice.PreferredLanguage = Page.PreferredLanguage = "fr-FR";
        Page.CloseCommand.Execute(null);
        await Downloads.OnActivatedAsync();
    }
}
