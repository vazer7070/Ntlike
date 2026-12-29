using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Integrate;

/// <summary>Page « Langues » : choix écrits dans le preset, langues de l'image, fichiers à fournir.</summary>
public class LanguagesViewModelTests
{
    private const string GermanPack = @"E:\LOF\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab";

    private static LanguagesViewModel Open(IntegrateHost host, Action<LanguageOptions>? configure = null)
    {
        var page = host.Page<LanguagesViewModel>();
        page.AnalysisDelay = TimeSpan.Zero;
        var preset = new Preset();
        configure?.Invoke(preset.Languages);
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        return page;
    }

    private static WimImageInfo Edition(int build = 26100, string type = "Client", params string[] languages) => new()
    {
        Index = 6, Name = "Windows 11 Professionnel", Architecture = ImageArchitecture.Amd64, Build = build, InstallationType = type, Languages = [.. languages], DefaultLanguage = languages.FirstOrDefault(),
    };

    private static IntegrateHost HostWith(WimImageInfo edition)
    {
        var host = new IntegrateHost();
        host.Session.SourcePath = IntegrateHost.MediaRoot;
        host.Session.MediaRoot = IntegrateHost.MediaRoot;
        host.Session.InstallImagePath = IntegrateHost.MediaRoot + @"\sources\install.wim";
        host.Session.Editions.Add(edition);
        host.Session.SelectedEdition = edition;
        return host;
    }

    private static ImageCbsPackageInfo Package(string identity) => new(identity) { State = 112 };

    [Fact]
    public void TheListShowsTheEditionThenEveryLanguage() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host);
        await page.OnActivatedAsync();

        var french = page.List.AllRows[0];
        Assert.Equal(("fr-FR", "Installée", true), (french.Id, french.State, french.IsDefault));
        Assert.Null(french.Origin);
        Assert.Equal("À télécharger", page.List.Find("de-DE")!.Origin);
        Assert.Equal(88, page.List.AllRows.Count);
        Assert.Equal("1 installée", page.Summary);
        Assert.Null(page.Files.Missing);
        Assert.False(host.Session.IsDirty);
        page.OnDeactivated();
    });

    /// <summary>Une langue à retirer n'a pas de fichiers à obtenir, qu'elle soit dans l'image ou non.</summary>
    [Fact]
    public void ALanguageToRemoveNeedsNoFile() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host, o => o.Remove.Add("de-DE"));
        await page.OnActivatedAsync();

        var german = page.List.Find("de-DE")!;
        Assert.Equal((RowChoice.Removed, null), (german.Choice, german.Origin));
        Assert.Equal("À télécharger", page.List.Find("es-ES")!.Origin);
        page.OnDeactivated();
    });

    [Fact]
    public void WithoutAnImage_NothingIsSaidAboutTheFiles() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        await page.OnActivatedAsync();

        Assert.Null(page.List.Find("de-DE")!.Origin);
        Assert.Null(page.Files.Missing);
        Assert.Empty(page.Summary);
        page.OnDeactivated();
    });

    [Fact]
    public void AddingRemovingAndDefaultAreWritten() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR", "en-US"]));
        var page = Open(host);
        await page.OnActivatedAsync();
        var options = host.Session.Preset.Languages;

        page.List.Find("de-DE")!.IsAdded = true;
        page.List.Find("en-US")!.IsRemoved = true;
        Assert.Equal(["de-DE"], options.Add);
        Assert.Equal(["en-US"], options.Remove);

        // Une langue par défaut absente est aussi ajoutée ; celle de l'image s'écrit en n'écrivant rien.
        page.List.Find("ja-JP")!.IsDefault = true;
        Assert.Equal("ja-JP", options.Default);
        Assert.Equal(["de-DE", "ja-JP"], options.Add);
        Assert.True(page.List.Find("ja-JP")!.IsDefault);
        Assert.False(page.List.Find("fr-FR")!.IsDefault);
        page.List.Find("fr-FR")!.IsDefault = true;
        Assert.Null(options.Default);
        Assert.Equal("2 installées, 2 à ajouter, 1 à retirer", page.Summary);

        page.List.Find("de-DE")!.IsAdded = false;
        page.List.Find("en-US")!.IsRemoved = false;
        Assert.Equal(["ja-JP"], options.Add);
        Assert.Empty(options.Remove);
        Assert.True(host.Session.IsDirty);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void APatternRemovesInstalledLanguagesOnly() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR", "en-US"]));
        var page = Open(host, o => o.Remove.AddRange(["*", "!fr-FR"]));
        await page.OnActivatedAsync();

        Assert.True(page.List.Find("en-US")!.IsRemoved);
        Assert.False(page.List.Find("fr-FR")!.IsRemoved);
        Assert.False(page.List.Find("de-DE")!.IsRemoved);

        page.List.Find("en-US")!.IsRemoved = false;
        Assert.Equal(["*", "!fr-FR", "!en-US"], host.Session.Preset.Languages.Remove);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void RemovingTheDefaultLanguageIsAllowedAndReported() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR", "en-US"]));
        var page = Open(host);
        await page.OnActivatedAsync();

        page.List.Find("fr-FR")!.IsRemoved = true;

        Assert.Equal(["fr-FR"], host.Session.Preset.Languages.Remove);
        Assert.Contains("choisissez-en une autre", page.List.Find("fr-FR")!.Warning);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void AMountedImageShowsItsLanguagesAndTheirParts() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        host.Inventory.Packages.AddRange(
        [
            Package("Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1"),
            Package("Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~10.0.26100.1"),
            Package("Microsoft-Windows-LanguageFeatures-Basic-en-us-Package~31bf3856ad364e35~amd64~~10.0.26100.1"),
        ]);
        host.WithMountedImage();
        var page = Open(host);
        await page.OnActivatedAsync();

        Assert.True(page.Image.HasImage);
        Assert.Equal("Installée", page.List.Find("fr-FR")!.State);
        Assert.Contains("saisie et orthographe", page.List.Find("fr-FR")!.ToolTip);
        Assert.Equal("Sans interface", page.List.Find("en-US")!.State);
        page.OnDeactivated();
    });

    [Fact]
    public void MissingFilesAreNamedUntilASourceHasThem() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        host.WithFiles(GermanPack);
        var page = Open(host, o =>
        {
            o.Add.Add("de-DE");
            o.Features.Clear();
        });
        await page.OnActivatedAsync();
        Assert.StartsWith("Fichiers à fournir : ", page.Files.Missing);
        Assert.True(page.Files.CanDownload);
        Assert.Contains("https://", page.Files.MissingDetail);

        host.Dialogs.FoldersToOpen.Enqueue(@"E:\LOF");
        page.Files.ChooseFolderCommand.Execute(null);
        await page.Analysis;

        Assert.Equal([@"E:\LOF"], host.Session.Preset.Languages.Sources);
        Assert.Null(page.Files.Missing);
        Assert.Equal("LOF", page.List.Find("de-DE")!.Origin);
        Assert.True(host.Host.Get<LanguageSourceMemory>().Forget(@"E:\LOF"));
        page.OnDeactivated();
    });

    [Fact]
    public void WithoutPublicAddressTheUserProvidesTheFiles() => UiThread.Run(async () =>
    {
        // Windows 11 21H2 : Microsoft ne publie pas l'adresse de son ISO.
        using var host = HostWith(Edition(build: 22000, languages: ["fr-FR"]));
        var page = Open(host, o => o.Add.Add("de-DE"));
        await page.OnActivatedAsync();

        Assert.Contains("modules linguistiques", page.Files.Missing);
        Assert.False(page.Files.CanDownload);
        Assert.Equal("À fournir", page.List.Find("de-DE")!.Origin);

        // Le téléchargement à la construction n'y change rien.
        page.Files.Download = true;
        await page.Analysis;
        Assert.Contains("modules linguistiques", page.Files.Missing);
        page.OnDeactivated();
    });

    [Fact]
    public void DownloadingAtBuildTimeNeedsNoFile() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host, o => o.Add.Add("de-DE"));
        await page.OnActivatedAsync();

        page.Files.Download = true;
        await page.Analysis;

        Assert.True(host.Session.Preset.Languages.Download);
        Assert.Null(page.Files.Missing);
        page.OnDeactivated();
    });

    [Fact]
    public void ADownloadedMediumBecomesASource() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var gate = new TaskCompletionSource();
        host.Host.UpdateCatalog.BeforeTransfer = _ => gate.Task;
        var page = Open(host, o => o.Add.Add("de-DE"));
        await page.OnActivatedAsync();

        page.Files.DownloadMissingCommand.Execute(null);

        var item = Assert.Single(page.Files.Downloads);
        var job = Assert.IsType<LanguageFileDownload>(item.Job);
        Assert.Contains(LanguageMediaContent.Languages, job.Media.Content);
        Assert.False(page.Files.CanDownload);

        // Une page ouverte ensuite montre le même téléchargement et n'en lance pas un second.
        await page.Analysis;
        page.List.Find("es-ES")!.IsAdded = true;
        await page.Analysis;
        Assert.False(page.Files.CanDownload);

        job.Complete();
        Assert.EndsWith(".iso", Assert.Single(host.Session.Preset.Languages.Sources));
        page.Files.CancelDownloadCommand.Execute(item);
        gate.SetResult();
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void AFileThatIsNotSignedNeverEntersThePreset() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host, o => o.Add.Add("de-DE"));
        await page.OnActivatedAsync();

        page.Files.DownloadMissingCommand.Execute(null);
        var item = Assert.Single(page.Files.Downloads);
        await host.Host.Get<DownloadQueue>().WhenIdleAsync();

        Assert.True(item.HasFailed);
        Assert.Empty(host.Session.Preset.Languages.Sources);
        page.OnDeactivated();
    });

    [Fact]
    public void AServerHasItsOwnLanguages() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(type: "Server Core", languages: ["en-US"]));
        var page = Open(host, o => o.Add.Add("fr-FR"));
        await page.OnActivatedAsync();

        Assert.Equal(18, page.List.AllRows.Count);
        Assert.Contains("Server", page.Files.Missing);
        page.OnDeactivated();
    });

    [Fact]
    public void EveryOptionIsWrittenAndReadBack() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR", "en-US"]));
        var page = Open(host);
        await page.OnActivatedAsync();

        page.Layout = LanguageLayout.ImagePerLanguage;
        page.Fallback = "en-US";
        page.RetailDefaults = true;
        page.Recovery = true;
        page.Setup = true;
        page.KeepUnused = true;
        page.Features[0].IsChecked = false;

        var options = host.Session.Preset.Languages;
        Assert.Equal(
            (LanguageLayout.ImagePerLanguage, "en-US", true, true, true, true),
            (options.Layout, options.Fallback, options.RetailDefaults, options.Recovery, options.Setup, options.KeepUnused));
        Assert.DoesNotContain(LanguageFeature.Basic, options.Features);
        Assert.Equal(5, options.Features.Count);
        await page.Analysis;

        host.Session.LoadPreset(new Preset(), IntegrateHost.PresetPath);
        Assert.Equal((LanguageLayout.Multilingual, string.Empty, false), (page.Layout, page.Fallback, page.RetailDefaults));
        Assert.True(page.Features[0].IsChecked);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void AnyCodeIsAccepted_ARegionBecomesTheDefault() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host);
        await page.OnActivatedAsync();

        page.Other = "fr BE";
        Assert.False(page.AddOtherCommand.CanExecute(null));
        page.Other = "fr-BE";
        page.AddOtherCommand.Execute(null);
        Assert.Equal("fr-BE", host.Session.Preset.Languages.Default);
        Assert.Empty(host.Session.Preset.Languages.Add);
        Assert.True(page.List.Find("fr-BE")!.IsDefault);

        page.Other = "xx-YY";
        page.AddOtherCommand.Execute(null);
        Assert.Equal(["xx-YY"], host.Session.Preset.Languages.Add);
        Assert.Empty(page.Other);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void AnInvalidOrUnknownLanguageKeepsItsLine() => UiThread.Run(async () =>
    {
        using var host = HostWith(Edition(languages: ["fr-FR"]));
        var page = Open(host, o => o.Add.Add("xx-YY"));
        await page.OnActivatedAsync();

        var row = page.List.Find("xx-YY")!;
        Assert.True(row.IsAdded);
        Assert.Contains("inconnue du catalogue", row.Warning);
        Assert.Equal("À fournir", row.Origin);

        // Le filtre voit les choix du preset dès son ouverture.
        page.List.Filter = ContentFilter.Changed;
        host.Session.LoadPreset(host.Session.Preset, IntegrateHost.PresetPath);
        Assert.Equal(["xx-YY"], page.List.Rows.Select(r => r.Id));
        await page.Analysis;
        page.OnDeactivated();
    });
}
