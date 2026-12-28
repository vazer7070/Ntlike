using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Source;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.ViewModels.Downloads;

public class DownloadViewModelTests
{
    [Fact]
    public void Newest_available_version_and_system_language_are_chosen() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var choice = bench.Page.Choice;
        Assert.Equal(("Télécharger", false), (choice.ActionText, bench.Page.StartCommand.CanExecute(null)));
        await bench.Page.OnActivatedAsync();

        Assert.Equal(["26H2", "25H2 (indisponible)", "24H2", "22H2"], choice.Versions.Select(v => v.Label));
        Assert.Equal("26H2", choice.SelectedVersion!.Label);
        Assert.Equal(("fr-FR", ImageArchitecture.Amd64), (choice.SelectedLanguage!.Value, choice.SelectedArchitecture!.Value));
        Assert.Equal(["Famille, Professionnel, Éducation", "Entreprise, Professionnel, Éducation"], choice.Editions.Select(e => e.Label));
        Assert.Equal("6,6 Go", choice.SizeText);
        Assert.Equal("Catalogue du 01/12/2026", choice.DateText);
        Assert.Null(choice.Notice);
        Assert.True(choice.ShowsPageLink);
        Assert.False(bench.Page.IsBusy);
        Assert.True(bench.Page.StartCommand.CanExecute(null));

        await bench.Page.OnActivatedAsync();
        Assert.Equal(["Windows11"], bench.Catalogs.Reads);
    });

    [Theory]
    [InlineData("fr-CA", "fr-CA")]
    [InlineData("fr-BE", "fr-FR")]
    [InlineData("en-GB", "en-US")]
    [InlineData("ja-JP", "fr-FR")]
    [InlineData("", "fr-FR")]
    public void Nearest_language_is_proposed(string system, string expected) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Page.Choice.PreferredLanguage = system;
        await bench.Page.OnActivatedAsync();
        Assert.Equal(expected, bench.Page.Choice.SelectedLanguage!.Value);
    });

    [Fact]
    public void Lists_depend_on_each_other_and_keep_the_choices() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedLanguage = choice.Languages.Single(l => l.Value == "de-DE");
        choice.SelectedEdition = choice.Editions[1];
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == "24H2");
        Assert.Equal("24H2-26100.4349-de-DE-Amd64-Business", choice.Image!.Id);

        choice.SelectedArchitecture = choice.Architectures.Single(a => a.Value == ImageArchitecture.Arm64);
        Assert.Equal("24H2-26100.4349-de-DE-Arm64-Consumer", choice.Image!.Id);

        // La version 22H2 n'existe qu'en anglais : le choix initial revient avec la version suivante.
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == "22H2");
        Assert.Equal("en-US", choice.SelectedLanguage!.Value);
        Assert.Equal("Fichier chiffré par Microsoft : inutilisable.", choice.Notice);
        Assert.False(choice.CanDownload);
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == "26H2");
        Assert.Equal("26H2-26300.1234-de-DE-Arm64-Consumer", choice.Image!.Id);
    });

    [Fact]
    public void Emptied_drop_down_does_not_change_the_choice() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;

        // Comme une liste déroulante WPF : la sélection est remise à null quand la liste est remplacée.
        choice.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(choice.Versions): choice.SelectedVersion = null; break;
                case nameof(choice.Languages): choice.SelectedLanguage = null; break;
                case nameof(choice.Architectures): choice.SelectedArchitecture = null; break;
                case nameof(choice.Editions): choice.SelectedEdition = null; break;
            }
        };
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == "24H2");
        Assert.Equal("24H2-26100.4349-fr-FR-Amd64-Consumer", choice.Image!.Id);
    });

    [Fact]
    public void Repeated_editions_show_their_build() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Images.Add(FakeDownloadCatalogs.Image("26H2", "26300.1000", "fr-FR", DownloadEditionFamily.Consumer));
        await bench.Page.OnActivatedAsync();
        Assert.Equal(
            ["Famille, Professionnel, Éducation · 26300.1234", "Famille, Professionnel, Éducation · 26300.1000", "Entreprise, Professionnel, Éducation"],
            bench.Page.Choice.Editions.Select(e => e.Label));
    });

    [Fact]
    public void Other_system_reads_its_own_catalogue() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedFamily = choice.Families[1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal("win10", choice.Image!.Id);
        choice.SelectedFamily = choice.Families[0];
        Assert.Equal("26H2", choice.SelectedVersion!.Label);
        await choice.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Windows11", "Windows10", "Windows11+"], bench.Catalogs.Reads);
    });

    [Fact]
    public void Late_answer_does_not_replace_the_current_system() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var first = true;
        bench.Catalogs.Before = token =>
        {
            var wait = first ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
            first = false;
            return wait;
        };
        var activation = bench.Page.OnActivatedAsync();
        await UiLoop.UntilAsync(() => bench.Page.IsBusy);
        bench.Page.Choice.SelectedFamily = bench.Page.Choice.Families[1];
        await activation;
        await UiLoop.UntilAsync(() => !bench.Page.IsBusy);
        Assert.Equal("win10", bench.Page.Choice.Image!.Id);
    });

    [Fact]
    public void Unreachable_catalogue_is_explained_and_read_again() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Before = static _ => throw new DownloadException(DownloadErrorKind.Network, "Microsoft ne répond pas.");
        await bench.Page.OnActivatedAsync();
        Assert.Equal("Microsoft ne répond pas.", bench.Page.Choice.Notice);

        bench.Catalogs.Before = static _ => Task.CompletedTask;
        await bench.Page.OnActivatedAsync();
        Assert.Null(bench.Page.Choice.Notice);
        Assert.NotNull(bench.Page.Choice.Image);
    });

    [Fact]
    public void Image_without_address_opens_the_page() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == "25H2");
        Assert.Equal("Catalogue à récupérer sur la page Microsoft, puis à importer.", choice.Notice);
        Assert.Equal(("Ouvrir la page Microsoft", false), (choice.ActionText, choice.ShowsPageLink));
        bench.Page.StartCommand.Execute(null);

        choice.SelectedFamily = choice.Families[2];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal("Standard, Datacenter (180 jours)", choice.SelectedEdition!.Label);
        bench.Page.StartCommand.Execute(null);

        choice.SelectedFamily = choice.Families[0];
        bench.Page.OpenPageCommand.Execute(null);
        Assert.Equal(
            ["adresse " + FakeDownloadCatalogs.Page25H2, "adresse " + FakeDownloadCatalogs.EvaluationPage, "adresse " + FakeDownloadCatalogs.Page11],
            bench.Source.Shell.Calls);
        Assert.Empty(bench.Queue.Items);
    });

    [Fact]
    public void Missing_catalogue_is_told_beside_an_evaluation_image() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Images.Add(FakeDownloadCatalogs.Image("25H2", "26200.6584", "fr-FR", DownloadEditionFamily.Enterprise) with
        {
            Format = DownloadFormat.Iso,
            EvaluationDays = 90,
            PageAddress = FakeDownloadCatalogs.EvaluationPage,
        });
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "25H2");
        Assert.True(choice.CanDownload);
        Assert.StartsWith("Autres éditions : Catalogue à récupérer", choice.Notice);
        Assert.Equal(FakeDownloadCatalogs.Page25H2, choice.PageAddress);

        bench.Page.Address = @"C:\products.cab";
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.Null(choice.Notice);
        Assert.Equal(2, choice.Editions.Count);
    });

    [Fact]
    public void Missing_rights_are_told_before_an_esd() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.Machine.IsElevated = false;
        await bench.Page.OnActivatedAsync();
        Assert.Equal("La préparation demande de relancer NTLike en administrateur.", bench.Page.Choice.Notice);
        Assert.True(bench.Page.StartCommand.CanExecute(null));
    });

    [Fact]
    public void Chosen_image_is_downloaded_and_appears_once() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.ServeEsd();
        await bench.Page.OnActivatedAsync();
        Assert.True(bench.Page.HasNoImages);
        bench.Page.StartCommand.Execute(null);
        Assert.Single(bench.Page.Downloads);
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => bench.Page.Images.Count == 1);

        var row = bench.Page.Images[0];
        Assert.Equal(("Windows 11 26H2", true, true, "Prête"), (row.Title, row.IsReady, row.CanCreateIso, row.StateText));
        Assert.StartsWith("Famille, Professionnel, Éducation · Français (France) · x64 · 26300.1234 · ", row.Details);

        bench.Page.StartCommand.Execute(null);
        Assert.Contains(bench.Source.Dialogs.Messages, m => m.Message == "Cette image est déjà dans la liste.");
        Assert.Empty(bench.Page.Downloads);
    });

    [Fact]
    public void Address_is_downloaded() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        Assert.False(bench.Page.AddAddressCommand.CanExecute(null));
        bench.Page.Address = bench.Serve("perso.iso");
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.Equal((string.Empty, string.Empty), (bench.Page.Address, bench.Page.Sha256));
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => bench.Page.Images.Count == 1);
        Assert.Equal("perso.iso", bench.Page.Images[0].Title);
        Assert.Empty(bench.Source.Dialogs.Messages);
    });

    [Fact]
    public void Http_without_checksum_is_confirmed() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.Dialogs.ConfirmAnswer = false;
        bench.Page.Address = "http://dl.example/x.iso";
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.Empty(bench.Queue.Items);
        Assert.Equal("http://dl.example/x.iso", bench.Page.Address);

        bench.Source.Dialogs.ConfirmAnswer = true;
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.Single(bench.Queue.Items);
        Assert.Equal(2, bench.Source.Dialogs.Messages.Count);
        await bench.Queue.WhenIdleAsync();
    });

    [Fact]
    public void A_file_without_a_version_offers_the_checksum_field_then_is_replaced() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop, retryDelays: [TimeSpan.Zero, TimeSpan.Zero]);
        var address = bench.Serve("perso.iso");
        (bench.Server.Version, bench.Server.Cuts) = (null, true);
        bench.Page.Address = address;
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        await bench.Queue.WhenIdleAsync();

        Assert.Equal("Le serveur n'identifie pas la version du fichier : indiquez son empreinte SHA-256 pour permettre la reprise.", Assert.Single(bench.Queue.Items).Message);
        Assert.Equal(address, bench.Page.Address);

        // Une empreinte illisible ne retire rien.
        bench.Page.Sha256 = "1234";
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(bench.Queue.Items).HasFailed);

        bench.Page.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(DownloadBench.Iso()));
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        await bench.Queue.WhenIdleAsync();

        Assert.Empty(bench.Queue.Items);
        Assert.Contains(address + " @100000", bench.Server.Requests);
        Assert.Equal(["perso.image.json", "perso.iso"], bench.FileNames);
        Assert.Equal(DownloadBench.Iso(), await File.ReadAllBytesAsync(bench.At("perso.iso")));
    });

    [Fact]
    public void A_typed_address_is_not_replaced_by_the_failed_one() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop, retryDelays: [TimeSpan.Zero, TimeSpan.Zero]);
        (bench.Server.Version, bench.Server.Cuts) = (null, true);
        bench.Queue.Add(bench.Serve("perso.iso"), null, allowInsecure: false);
        bench.Page.Address = "https://dl.example/autre.iso";
        await bench.Queue.WhenIdleAsync();

        Assert.True(Assert.Single(bench.Queue.Items).HasFailed);
        Assert.Equal("https://dl.example/autre.iso", bench.Page.Address);
    });

    [Theory]
    [InlineData("pas une adresse", "")]
    [InlineData("https://dl.example/x.iso", "1234")]
    public void Wrong_address_or_checksum_is_refused_in_one_sentence(string address, string hash) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Page.Address = address;
        bench.Page.Sha256 = hash;
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        var message = Assert.Single(bench.Source.Dialogs.Messages);
        Assert.Equal("warning", message.Kind);
        Assert.InRange(message.Message.Length, 10, 120);
        Assert.Empty(bench.Queue.Items);
        Assert.Equal(address, bench.Page.Address);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Imported_catalogue_makes_its_version_available(bool fromFile) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await bench.Page.OnActivatedAsync();
        if (fromFile)
        {
            bench.Source.Dialogs.FilesToOpen.Enqueue(@"C:\products.cab");
            await bench.Page.ImportCatalogCommand.ExecuteAsync(null);
        }
        else
        {
            bench.Page.Address = @"C:\products.cab";
            await bench.Page.AddAddressCommand.ExecuteAsync(null);
        }

        Assert.Equal([@"C:\products.cab"], bench.Catalogs.Imports);
        Assert.Equal("25H2", bench.Page.Choice.SelectedVersion!.Label);
        Assert.Equal("25H2", bench.Page.Choice.Image!.Version);
        Assert.Empty(bench.Page.Address);
    });

    [Fact]
    public void Refused_catalogue_is_told() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Before = static _ => throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Catalogue illisible.");
        bench.Page.Address = @"C:\products.xml";
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        Assert.Contains(bench.Source.Dialogs.Messages, m => m is { Kind: "error", Message: "Catalogue illisible." });
        Assert.Equal(@"C:\products.xml", bench.Page.Address);
    });

    [Fact]
    public void Buttons_drive_the_download() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        bench.Page.Address = bench.Serve("a.iso");
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        var item = bench.Page.Downloads[0];
        await UiLoop.UntilAsync(() => item.Percent >= 50);
        bench.Page.PauseCommand.Execute(item);
        await bench.Queue.WhenIdleAsync();
        Assert.Equal(DownloadItemState.Paused, item.State);
        bench.Page.ResumeCommand.Execute(item);
        Assert.True(item.IsRunning);
        bench.Page.CancelDownloadCommand.Execute(item);
        await bench.Queue.WhenIdleAsync();
        Assert.Empty(bench.Page.Downloads);
        Assert.Empty(bench.FileNames);
    });

    [Fact]
    public void Use_hands_the_image_to_the_source_page() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.AddMedia();
        var main = bench.Source.Host.Main;
        bench.Page.UseCommand.Execute(Row(SourceTestBench.MediaFolder));
        var source = Assert.IsType<SourceViewModel>(main.SelectedPage);
        await source.OpenPathCommand.ExecutionTask!;
        Assert.Equal(SourceTestBench.MediaFolder, bench.Source.Session.SourcePath);
        Assert.Equal(3, bench.Source.Session.Editions.Count);
        Assert.Empty(bench.Source.Dialogs.Messages);
    });

    // ----- Versions anciennes et évaluations -----

    [Fact]
    public void Older_versions_are_read_on_demand() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Older.AddRange(["23H2", "21H2"]);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        Assert.Equal(["26H2", "25H2 (indisponible)", "24H2", "22H2", "Versions plus anciennes…"], choice.Versions.Select(v => v.Label));
        Assert.Equal("26H2", choice.SelectedVersion!.Label);

        // La liste s'enrichit et se rouvre ; le choix ne change pas, et l'image choisie reste téléchargeable pendant la lecture.
        var release = new TaskCompletionSource();
        bench.Catalogs.Before = _ => release.Task;
        choice.SelectedVersion = choice.Versions[^1];
        Assert.Equal((true, true, false, "26H2"), (choice.IsLoadingVersions, bench.Page.StartCommand.CanExecute(null), choice.IsVersionListOpen, choice.SelectedVersion.Label));
        release.SetResult();
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal(["26H2", "25H2 (indisponible)", "24H2", "23H2", "22H2", "21H2"], choice.Versions.Select(v => v.Label));
        Assert.Equal(("26H2", true), (choice.SelectedVersion.Label, choice.IsVersionListOpen));

        // Le catalogue d'une version n'est lu que lorsqu'elle est choisie.
        release = new TaskCompletionSource();
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "23H2");
        Assert.Equal((null, "Télécharger", false), (choice.Image, choice.ActionText, bench.Page.StartCommand.CanExecute(null)));
        release.SetResult();
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal(("23H2", "23H2-22631.2861-fr-FR-Amd64-Consumer"), (choice.SelectedVersion.Label, choice.Image!.Id));
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "26H2");
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "23H2");
        Assert.Equal(["Windows11", "Windows11 anciennes", "Windows11 23H2"], bench.Catalogs.Reads);
    });

    [Fact]
    public void Older_version_without_file_keeps_its_line_and_its_page() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Older.Add("21H2");
        bench.Catalogs.Missing.Add("21H2");
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedVersion = choice.Versions[^1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "21H2");
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal(("21H2 (indisponible)", "Ouvrir la page Microsoft"), (choice.SelectedVersion.Label, choice.ActionText));
        Assert.Equal("Microsoft ne propose plus le catalogue de cette version.", choice.Notice);
        bench.Page.StartCommand.Execute(null);
        Assert.Equal(["adresse " + FakeDownloadCatalogs.Page11], bench.Source.Shell.Calls);
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "26H2");
        Assert.Null(choice.Notice);
    });

    [Fact]
    public void Unreachable_index_is_told_and_can_be_asked_again() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Older.Add("21H2");
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        bench.Catalogs.Before = static _ => throw new DownloadException(DownloadErrorKind.Network, "Serveur injoignable.");
        choice.SelectedVersion = choice.Versions[^1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal(("Serveur injoignable.", false, "26H2"), (choice.Notice, choice.IsVersionListOpen, choice.SelectedVersion.Label));
        Assert.True(bench.Page.StartCommand.CanExecute(null));
        Assert.Equal("Versions plus anciennes…", choice.Versions[^1].Label);

        bench.Catalogs.Before = static _ => Task.CompletedTask;
        choice.SelectedVersion = choice.Versions[^1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Null(choice.Notice);
        Assert.Equal("21H2", choice.Versions[^1].Label);
    });

    [Fact]
    public void Another_choice_replaces_a_slow_reading() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Older.AddRange(["23H2", "21H2"]);
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedVersion = choice.Versions[^1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        var isCancelled = false;
        bench.Catalogs.Before = async token =>
        {
            bench.Catalogs.Before = static _ => Task.CompletedTask;
            using (token.Register(() => isCancelled = true))
            {
                await Task.Delay(Timeout.Infinite, token);
            }
        };
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "23H2");
        choice.SelectedVersion = choice.Versions.Single(v => v.Label == "21H2");
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.True(isCancelled);
        Assert.Equal(("21H2", "21H2"), (choice.SelectedVersion.Label, choice.Image!.Version));
        Assert.Null(choice.Notice);
    });

    [Fact]
    public void Server_version_reads_its_evaluation_page() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.UnreadEvaluations.Add("2025");
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedFamily = choice.Families[2];
        await UiLoop.UntilAsync(() => !choice.IsLoading && choice.Image?.Address is not null);
        Assert.Equal(["de-DE", "en-US", "fr-FR"], choice.Languages.Select(l => l.Value).Order(StringComparer.Ordinal));
        Assert.Equal(("fr-FR", "Télécharger"), (choice.SelectedLanguage!.Value, choice.ActionText));
        await choice.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Windows11", "Server", "Server 2025 évaluations", "Server+", "Server 2025 évaluations+"], bench.Catalogs.Reads);
    });

    [Theory]
    [InlineData(null, "2012", "Télécharger", null)]
    [InlineData("Fichier introuvable sur le serveur (404).", "2012 (indisponible)", "Ouvrir la page Microsoft", "Fichier introuvable sur le serveur (404).")]
    public void Version_known_by_its_evaluation_page_only_can_be_chosen(string? error, string label, string action, string? notice) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.Evaluated.Add((WindowsFamily.Server, "2012"));
        bench.Catalogs.UnreadEvaluations.Add("2012");
        bench.Catalogs.EvaluationError = error;
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedFamily = choice.Families[2];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal(["2025", "2012"], choice.Versions.Select(v => v.Label));
        choice.SelectedVersion = choice.Versions[1];
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal((label, action, notice), (choice.SelectedVersion.Label, choice.ActionText, choice.Notice));
        Assert.Equal(FakeDownloadCatalogs.EvaluationPage, choice.PageAddress);
        Assert.Equal("Server 2012 évaluations", bench.Catalogs.Reads[^1]);
    });

    [Fact]
    public void Unreadable_server_page_is_told_beside_the_known_languages() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.UnreadEvaluations.Add("2025");
        bench.Catalogs.EvaluationError = "Fichier introuvable sur le serveur (404).";
        bench.Catalogs.Images.RemoveAll(i => i.Id == "server");
        bench.Catalogs.Images.Add(FakeDownloadCatalogs.Image("2025", "26100.32230", "en-US", DownloadEditionFamily.Server) with { Family = WindowsFamily.Server, Format = DownloadFormat.Iso });
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        choice.SelectedFamily = choice.Families[2];
        await UiLoop.UntilAsync(() => !choice.IsLoading && choice.Image is not null);
        Assert.Equal("Autres langues : Fichier introuvable sur le serveur (404).", choice.Notice);
        Assert.True(bench.Page.StartCommand.CanExecute(null));
    });

    [Theory]
    [InlineData("fr-FR", null, "Entreprise (90 jours)", null)]
    [InlineData("fr-CA", null, "Famille, Professionnel, Éducation", "Aucune évaluation dans cette langue.")]
    [InlineData("fr-FR", "La page Microsoft ne répond pas.", "Famille, Professionnel, Éducation", "La page Microsoft ne répond pas.")]
    public void Client_evaluations_are_read_on_demand(string language, string? error, string edition, string? notice) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Catalogs.UnreadEvaluations.Add("26H2");
        bench.Catalogs.EvaluationError = error;
        bench.Page.Choice.PreferredLanguage = language;
        await bench.Page.OnActivatedAsync();
        var choice = bench.Page.Choice;
        Assert.Equal("Évaluations…", choice.Editions[^1].Label);
        Assert.Equal("Famille, Professionnel, Éducation", choice.SelectedEdition!.Label);
        var release = new TaskCompletionSource();
        bench.Catalogs.Before = _ => release.Task;
        choice.SelectedEdition = choice.Editions[^1];
        Assert.Equal((true, false, "Famille, Professionnel, Éducation"), (choice.IsLoadingEvaluations, choice.IsLoadingVersions, choice.SelectedEdition.Label));
        release.SetResult();
        await UiLoop.UntilAsync(() => !choice.IsLoading);
        Assert.Equal((edition, notice), (choice.SelectedEdition.Label, choice.Notice));
        Assert.DoesNotContain(choice.Editions, e => e.Label == "Évaluations…");
        choice.SelectedEdition = choice.Editions[1];
        Assert.Null(choice.Notice);
    });

    [Fact]
    public void Library_is_found_again_shown_and_deleted() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await File.WriteAllBytesAsync(bench.At("manuel.iso"), DownloadBench.Iso());
        await bench.Page.OnActivatedAsync();
        var row = Assert.Single(bench.Page.Images);
        Assert.Equal(("manuel.iso", false), (row.Title, row.CanCreateIso));

        bench.Page.ShowCommand.Execute(row);
        bench.Page.OpenLibraryFolderCommand.Execute(null);
        Assert.Equal(["fichier " + row.Path, "dossier " + bench.Folder], bench.Source.Shell.Calls);

        bench.Source.Dialogs.ConfirmAnswer = false;
        await bench.Page.DeleteCommand.ExecuteAsync(row);
        Assert.True(File.Exists(row.Path));
        bench.Source.Dialogs.ConfirmAnswer = true;
        await bench.Page.DeleteCommand.ExecuteAsync(row);
        Assert.False(File.Exists(row.Path));
        Assert.True(bench.Page.HasNoImages);
        Assert.Equal(2, bench.Source.Dialogs.Messages.Count);
    });

    [Fact]
    public void Received_esd_is_prepared_later() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.Machine.IsElevated = false;
        bench.ServeEsd();
        await bench.Page.OnActivatedAsync();
        bench.Page.StartCommand.Execute(null);
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => bench.Page.Images.Count == 1);
        var row = bench.Page.Images[0];
        Assert.Equal((true, "À préparer"), (row.NeedsPreparation, row.StateText));
        bench.Page.PrepareCommand.Execute(row);
        Assert.Equal("warning", Assert.Single(bench.Source.Dialogs.Messages).Kind);

        bench.Source.Machine.IsElevated = true;
        bench.Page.PrepareCommand.Execute(row);
        Assert.Empty(bench.Page.Images);
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => bench.Page.Images.Count == 1);
        Assert.True(bench.Page.Images[0].IsReady);
    });

    [Fact]
    public void Folder_and_esd_choices_are_saved() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var other = Directory.CreateDirectory(bench.At("Autre")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(other, "x.iso"), DownloadBench.Iso());
        bench.Source.Dialogs.FoldersToOpen.Enqueue(other);
        await bench.Page.ChangeFolderCommand.ExecuteAsync(null);
        bench.Page.KeepEsd = true;
        Assert.Equal(other, bench.Page.Folder);
        Assert.Single(bench.Page.Images);
        var saved = bench.Source.Host.Get<Ntlike.App.Services.IAppSettingsStore>().Load();
        Assert.Equal((other, true), (saved.ImagesFolder, saved.KeepDownloadedEsd));
    });

    [Fact]
    public void Media_folder_becomes_an_iso() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.AddMedia();
        var main = bench.Source.Host.Main;
        await bench.Page.CreateIsoCommand.ExecuteAsync(Row(SourceTestBench.MediaFolder));
        Assert.Null(bench.Source.Host.Get<PlanRunService>().Current);

        bench.Source.Dialogs.FilesToSave.Enqueue(@"D:\ISO\win.iso");
        await bench.Page.CreateIsoCommand.ExecuteAsync(Row(SourceTestBench.MediaFolder));
        var run = bench.Source.Host.Get<PlanRunService>().Current;
        Assert.True(run is not null, string.Join(" / ", bench.Source.Dialogs.Messages));
        Assert.IsType<ApplyViewModel>(main.SelectedPage);
        Assert.Contains(run.Options.Artifacts, a => a.Path == @"D:\ISO\win.iso");
    });

    private static LibraryRowViewModel Row(string path) =>
        new(new LibraryItem("Win11", path, LibraryState.Ready, 5, DateTimeOffset.UnixEpoch, null));
}
