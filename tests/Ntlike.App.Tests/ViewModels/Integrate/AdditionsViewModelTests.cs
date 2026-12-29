using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class AdditionsViewModelTests
{
    private const string Folder = @"D:\Applications\Contoso";
    private const string App = Folder + @"\Contoso.App_2.5.0.0_x64.msixbundle";
    private const string VcLibs = Folder + @"\Microsoft.VCLibs.x64.14.00.Desktop.appx";
    private const string UiXaml = Folder + @"\Microsoft.UI.Xaml.2.8_8.2310.30001.0_x64__8wekyb3d8bbwe.Appx";
    private const string License = Folder + @"\Contoso.App_License1.xml";
    private const string OpenSshServer = "OpenSSH.Server~~~~0.0.1.0";
    private const string Dns = "Rsat.Dns.Tools~~~~0.0.1.0";

    private static AdditionsViewModel Page(IntegrateHost host)
    {
        var page = host.Page<AdditionsViewModel>();
        page.AnalysisDelay = TimeSpan.Zero;
        return page;
    }

    private static AdditionsViewModel Open(IntegrateHost host, Action<FeatureOptions>? configure = null)
    {
        var preset = new Preset();
        configure?.Invoke(preset.Features);
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        return Page(host);
    }

    private static Action<FeatureOptions> Requesting(params string[] capabilities) => features => features.AddCapabilities.AddRange(capabilities);

    private static Action<FeatureOptions> Provisioning(params AppxProvisioning[] apps) => features => features.AddAppx.AddRange(apps);

    private static void AddImageCapabilities(IntegrateHost host) => host.Dism.Capabilities.AddRange(
    [
        new() { Name = "OpenSSH.Client~~~~0.0.1.0", State = InstallState.Installed },
        new() { Name = OpenSshServer, State = InstallState.NotPresent },
        new() { Name = Dns, State = InstallState.NotPresent },
        new() { Name = "Language.Basic~~~fr-FR~0.0.1.0", State = InstallState.Installed },
        new() { Name = "Language.OCR~~~fr-FR~0.0.1.0", State = InstallState.NotPresent },
        new() { Name = "Language.Basic~~~de-DE~0.0.1.0", State = InstallState.NotPresent },
        new() { Name = "Language.TextToSpeech~~~de-DE~0.0.1.0", State = InstallState.NotPresent },
        new() { Name = "Language.Speech~~~de-DE~0.0.1.0", State = InstallState.NotPresent },
        new() { Name = "Language.Fonts.Jpan~~~und-JPAN~0.0.1.0", State = InstallState.NotPresent },
        new() { Name = " ", State = InstallState.NotPresent },
    ]);

    // ----- Capacités -----

    [Fact]
    public void WithoutImageTheUsualCapabilitiesAreSuggested() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, Requesting("OpenSSH.Server", "Contoso.Outil~~~~1.0.0.0"));

        await page.OnActivatedAsync();

        var list = page.Capabilities.List;
        Assert.False(page.Capabilities.Image.HasImage);
        Assert.Empty(host.Dism.Calls);
        Assert.True(list.Find(OpenSshServer)!.IsAdded);
        Assert.Equal("Serveur OpenSSH", list.Find(OpenSshServer)!.Name);
        var dns = list.Find(Dns)!;
        Assert.False(dns.IsAdded);
        Assert.Equal("Serveur DNS", dns.Name);
        Assert.Equal(CapabilityNames.RemoteAdministration, dns.Group);
        Assert.Equal("Composants de base (fr-FR)", list.Find("Language.Basic~~~fr-FR~0.0.1.0")!.Name);
        var unknown = list.Find("Contoso.Outil~~~~1.0.0.0")!;
        Assert.True(unknown.IsAdded);
        Assert.Equal("Contoso.Outil", unknown.Name);
        Assert.Equal(CapabilityNames.Other, unknown.Group);
        Assert.Equal(["OpenSSH.Server", "Contoso.Outil~~~~1.0.0.0"], page.Capabilities.Identities.Items);
        Assert.False(host.Session.IsDirty);
    });

    [Theory]
    [InlineData(null)]
    [InlineData("Client")]
    [InlineData("Server")]
    public void SuggestionsAreCompleteAndUnique(string? installationType)
    {
        var edition = installationType is null ? null : new WimImageInfo { Index = 1, Name = "Windows", Build = 26100, InstallationType = installationType };

        var suggestions = CapabilityNames.Suggest(edition, "fr-FR");

        Assert.NotEmpty(suggestions);
        Assert.Equal(suggestions.Count, suggestions.Select(s => s.Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(suggestions, s =>
        {
            Assert.Null(CapabilityNames.Validate(s.Identity));
            Assert.Equal(s.Identity, CapabilityNames.Complete(s.Identity));
            Assert.Equal(5, s.Identity.Split('~').Length);
            Assert.False(string.IsNullOrWhiteSpace(s.Description.Name));
            Assert.False(string.IsNullOrWhiteSpace(s.Description.Description));
            Assert.DoesNotContain("par langue", s.Description.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("Réf.", s.Description.Notes ?? string.Empty, StringComparison.Ordinal);
        });
        Assert.Equal(installationType != "Server", suggestions.Any(s => CapabilityNames.IsRemoteAdministration(s.Identity)));
        Assert.Equal(installationType != "Client", suggestions.Any(s => s.Identity.StartsWith("ServerCore.", StringComparison.Ordinal)));
    }

    [Fact]
    public void CheckingACapabilityWritesItsFullIdentity() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, Requesting("openssh.server"));
        var requested = host.Session.Preset.Features.AddCapabilities;
        var list = page.Capabilities.List;

        list.Find(Dns)!.IsAdded = true;
        Assert.Equal(["openssh.server", Dns], requested);
        Assert.Equal(requested, page.Capabilities.Identities.Items);
        Assert.True(host.Session.IsDirty);

        // Un nom court désigne la même capacité que son identité complète.
        list.Find(OpenSshServer)!.IsAdded = false;
        Assert.Equal([Dns], requested);
        Assert.Equal([Dns], page.Capabilities.Identities.Items);
        await page.Analysis;
    });

    [Fact]
    public void TheLanguageFiltersTheLanguageComponents() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var preset = new Preset();
        preset.Unattend.UILanguage = "nl-NL";
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        var capabilities = Page(host).Capabilities;
        Assert.Equal("nl-NL", capabilities.Language);
        Assert.NotNull(capabilities.List.Find("Language.OCR~~~nl-NL~0.0.1.0"));

        capabilities.Language = "de-DE";
        Assert.NotNull(capabilities.List.Find("Language.OCR~~~de-DE~0.0.1.0"));
        Assert.Null(capabilities.List.Find("Language.OCR~~~nl-NL~0.0.1.0"));
        Assert.Contains(capabilities.Languages, l => l.Value == "fr-FR" && l.Label.StartsWith("Français", StringComparison.Ordinal));
        Assert.Equal(capabilities.Languages.Count, capabilities.Languages.DistinctBy(l => l.Value).Count());

        // Une liste déroulante propose null quand ses éléments sont remplacés.
        capabilities.Language = null!;
        Assert.Equal("de-DE", capabilities.Language);
        Assert.False(host.Session.IsDirty);

        // Sans langue choisie, toutes sont proposées.
        capabilities.Language = string.Empty;
        Assert.NotNull(capabilities.List.Find("Language.OCR~~~nl-NL~0.0.1.0"));
        Assert.NotNull(capabilities.List.Find("Language.OCR~~~fr-FR~0.0.1.0"));
        Assert.Equal("Toutes les langues", capabilities.Languages[0].Label);
        capabilities.Language = "de-DE";

        // Une langue demandée reste visible quelle que soit la langue affichée.
        capabilities.List.Find("Language.OCR~~~de-DE~0.0.1.0")!.IsAdded = true;
        capabilities.Language = "fr-FR";
        Assert.True(capabilities.List.Find("Language.OCR~~~de-DE~0.0.1.0")!.IsAdded);
    });

    [Theory]
    [InlineData(OpenSshServer, null)]
    [InlineData("OpenSSH.Server", null)]
    [InlineData("Rsat*", "joker")]
    [InlineData("Rsat.Dns.Tools", "identité complète")]
    [InlineData("Open SSH", "espace")]
    public void IdentitiesAreCheckedLikeThePlannerDoes(string identity, string? expectedError) => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.Capabilities.Identities.NewItem = identity;
        page.Capabilities.Identities.AddCommand.Execute(null);

        var requested = host.Session.Preset.Features.AddCapabilities;
        if (expectedError is null)
        {
            Assert.Null(page.Capabilities.Identities.Error);
            Assert.Equal([identity], requested);
            Assert.True(page.Capabilities.List.Find(OpenSshServer)!.IsAdded);
        }
        else
        {
            Assert.Contains(expectedError, page.Capabilities.Identities.Error, StringComparison.Ordinal);
            Assert.Empty(requested);
            Assert.False(host.Session.IsDirty);
        }

        // Le moteur refuse les mêmes entrées quand elles viennent d'un fichier preset.
        requested.Clear();
        requested.Add(identity);
        var analysis = AdditionsAnalyzer.Analyze(AdditionsAnalyzer.CreateRequest(host.Session), host.Inputs);
        Assert.Equal(expectedError is not null, analysis.Capabilities[0].Any(i => i.Severity >= IssueSeverity.Warning));
        await page.Analysis;
    });

    [Fact]
    public void AMountedImageShowsWhatItCanReceive() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageCapabilities(host);
        host.WithMountedImage();
        var page = Open(host, Requesting("OpenSSH.Client", "Contoso.Outil~~~~1.0.0.0"));

        await page.OnActivatedAsync();

        var capabilities = page.Capabilities;
        Assert.True(capabilities.Image.HasImage);
        Assert.Equal(
            ["Contoso.Outil~~~~1.0.0.0", "Language.Basic~~~fr-FR~0.0.1.0", "Language.Fonts.Jpan~~~und-JPAN~0.0.1.0", "Language.OCR~~~fr-FR~0.0.1.0", "OpenSSH.Client~~~~0.0.1.0", OpenSshServer, Dns],
            capabilities.List.AllRows.Select(i => i.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["de-DE", "fr-FR"], capabilities.Languages.Skip(1).Select(l => l.Value).Order(StringComparer.Ordinal));
        Assert.Equal("Présente", capabilities.List.Find("OpenSSH.Client~~~~0.0.1.0")!.State);
        Assert.Equal("Absente", capabilities.List.Find(OpenSshServer)!.State);
        Assert.Null(capabilities.List.Find(OpenSshServer)!.Warning);
        Assert.Equal("Inconnue", capabilities.List.Find("Contoso.Outil~~~~1.0.0.0")!.State);
        Assert.Contains("Inconnue de l'image", capabilities.List.Find("Contoso.Outil~~~~1.0.0.0")!.Warning, StringComparison.Ordinal);
        Assert.Equal("7 capacités, 2 à ajouter", capabilities.Summary);
        Assert.False(host.Session.IsDirty);

        host.Session.Mounted = null;
        await capabilities.Image.Completion;
        Assert.NotNull(capabilities.List.Find("Rsat.WSUS.Tools~~~~0.0.1.0"));
        Assert.Equal("Contoso.Outil", capabilities.List.Find("Contoso.Outil~~~~1.0.0.0")!.Name);
        page.OnDeactivated();
    });

    [Fact]
    public void MissingLanguageComponentsAreNamed() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageCapabilities(host);
        host.WithMountedImage();
        var page = Open(host);
        await page.OnActivatedAsync();
        var capabilities = page.Capabilities;
        capabilities.Language = "de-DE";

        capabilities.List.Find("Language.Speech~~~de-DE~0.0.1.0")!.IsAdded = true;
        var speech = capabilities.List.Find("Language.Speech~~~de-DE~0.0.1.0")!;

        // La construction ajoute ce qui manque : la ligne le dit, sans avertissement, et le preset reste tel quel.
        Assert.Contains("Dépend de « Composants de base (de-DE) » et « Synthèse vocale (de-DE) ».", speech.Description, StringComparison.Ordinal);
        Assert.Null(speech.Warning);
        Assert.Equal(["Language.Speech~~~de-DE~0.0.1.0"], host.Session.Preset.Features.AddCapabilities);
        Assert.DoesNotContain("Dépend de", capabilities.List.Find("Language.Basic~~~de-DE~0.0.1.0")!.Description, StringComparison.Ordinal);
        await page.Analysis;
        page.OnDeactivated();
    });

    [Fact]
    public void EveryRemoteAdministrationToolIsAddedInOneClick() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageCapabilities(host);
        var page = Open(host);
        var capabilities = page.Capabilities;
        var tools = capabilities.List.AllRows.Where(r => r.Id.StartsWith("Rsat.", StringComparison.Ordinal)).ToList();
        Assert.True(tools.Count >= 19);
        Assert.All(tools, t => Assert.True(t.SizeBytes > 0, t.Id));

        capabilities.AddRemoteAdministrationCommand.Execute(null);

        Assert.All(tools, t => Assert.True(t.IsAdded, t.Id));
        Assert.Equal(tools.Count, host.Session.Preset.Features.AddCapabilities.Count);
        Assert.False(capabilities.CanAddRemoteAdministration);
        await page.Analysis;
    });

    [Fact]
    public void AnIsoIsAcceptedAsASource() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        const string iso = @"D:\ISO\LOF.iso";
        host.Inputs.AddImage(iso, @"LanguagesAndOptionalFeatures\OpenSSH-Server-Package~31bf3856ad364e35~amd64~~.cab");
        var page = Open(host, Requesting(OpenSshServer));
        host.WithEdition();

        page.Capabilities.Files.Sources.AddRange([iso]);
        await page.Analysis;

        Assert.Equal([iso], host.Session.Preset.Languages.Sources);
        Assert.Empty(page.Capabilities.SourceIssues.Items);
        Assert.Equal("LOF.iso", page.Capabilities.List.Find(OpenSshServer)!.Origin);

        // Cet ISO n'a pas les outils DNS.
        Assert.Equal("À télécharger", page.Capabilities.List.Find(Dns)!.Origin);
    });

    /// <summary>Un seul champ pour les sources : celle que le preset porte dans <c>features</c> y est aussi, et garde sa place tant qu'on ne la retire pas.</summary>
    [Fact]
    public void TheSourceOfThePresetIsInTheListOfSources() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, features => features.CapabilitySource = @"E:\Capacites");
        var preset = host.Session.Preset;
        var sources = page.Capabilities.Files.Sources;
        Assert.Equal([@"E:\Capacites"], sources.Items);

        sources.AddRange([@"D:\ISO\LOF.iso", @"E:\CAPACITES"]);
        Assert.Equal((@"E:\Capacites", @"D:\ISO\LOF.iso"), (preset.Features.CapabilitySource, Assert.Single(preset.Languages.Sources)));

        sources.RemoveValue(@"E:\Capacites");
        Assert.Null(preset.Features.CapabilitySource);
        Assert.Equal([@"D:\ISO\LOF.iso"], preset.Languages.Sources);
        await page.Analysis;
    });

    [Fact]
    public void ACapabilityAlsoRemovedByThePresetIsReported() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var preset = new Preset();
        preset.Features.AddCapabilities.Add("OpenSSH.Server");
        preset.Components.RemoveCapabilities.Add("OpenSSH.*");
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        var page = Page(host);

        await page.OnActivatedAsync();

        var server = page.Capabilities.List.Find(OpenSshServer)!;
        Assert.Equal((RowChoice.Conflict, "Ajoutée et retirée"), (server.Choice, server.ChoiceText));
        Assert.Contains("OpenSSH.*", server.Warning, StringComparison.Ordinal);

        server.IsAdded = false;
        Assert.Empty(preset.Features.AddCapabilities);
        Assert.Equal((RowChoice.Removed, null), (server.Choice, server.Warning));

        // L'ajouter de nouveau l'excepte du retrait.
        server.IsAdded = true;
        Assert.Equal(RowChoice.Added, server.Choice);
        Assert.Equal([OpenSshServer], preset.Features.AddCapabilities);
        Assert.Equal("OpenSSH.*", preset.Components.RemoveCapabilities[0]);
        Assert.Equal(2, preset.Components.RemoveCapabilities.Count);
        await page.Analysis;
    });

    [Fact]
    public void RemoteAdministrationToolsNeedAProfessionalEdition() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.WithEdition();
        var page = Open(host, Requesting(Dns));
        Assert.Null(page.Capabilities.List.Find(Dns)!.Warning);

        var home = new WimImageInfo { Index = 1, Name = "Windows 11 Famille", Architecture = ImageArchitecture.Amd64, Build = 26100, EditionId = "Core" };
        host.Session.Editions.Add(home);
        host.Session.SelectedEdition = home;

        Assert.Equal("N'existe pas pour Windows 11 Famille.", page.Capabilities.List.Find(Dns)!.Warning);
        await page.Analysis;
    });

    [Theory]
    [InlineData(null, "0x800F081F", IssueSeverity.Warning)]
    [InlineData(@"E:\Absent", "introuvable", IssueSeverity.Warning)]
    [InlineData(@"E:\Vide", "Aucun paquet", IssueSeverity.Warning)]
    [InlineData(@"{media}\FoD", null, null)]
    [InlineData(@"E:\LanguagesAndOptionalFeatures", null, null)]
    public void TheSourceFolderIsChecked(string? source, string? expected, IssueSeverity? severity) => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.WithFiles(@"E:\LanguagesAndOptionalFeatures\OpenSSH-Server-Package~31bf3856ad364e35~amd64~~.cab", @"E:\Vide\lisezmoi.txt");
        var page = Open(host, features =>
        {
            features.AddCapabilities.Add(OpenSshServer);
            features.CapabilitySource = source;
        });

        await page.OnActivatedAsync();

        Assert.Equal(severity, page.Capabilities.SourceIssues.Highest);
        if (expected is not null)
        {
            Assert.Contains(expected, page.Capabilities.SourceIssues.Text, StringComparison.Ordinal);
        }

        Assert.Null(page.Capabilities.SuggestedSource);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void AnImageFileHasNoMediaFolder() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.SourcePath = @"D:\Images\install.wim";
        var page = Open(host, features => features.CapabilitySource = @"{media}\FoD");

        await page.OnActivatedAsync();

        Assert.Contains("support complet", page.Capabilities.SourceIssues.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void NoSourceIsNeededWithoutCapabilities() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        await page.OnActivatedAsync();
        Assert.Equal(0, page.Capabilities.SourceIssues.Count);

        page.Capabilities.List.Find(Dns)!.IsAdded = true;
        await page.Analysis;
        Assert.Contains("0x800F081F", page.Capabilities.SourceIssues.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void TheRootOfTheMediaIsReplacedByItsPackageFolder() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.WithFiles(@"E:\LanguagesAndOptionalFeatures\OpenSSH-Server-Package~31bf3856ad364e35~amd64~~.cab");
        var page = Open(host, features =>
        {
            features.AddCapabilities.Add(OpenSshServer);
            features.CapabilitySource = @"E:\";
        });

        await page.OnActivatedAsync();
        Assert.Equal(@"E:\LanguagesAndOptionalFeatures", page.Capabilities.SuggestedSource);
        Assert.Contains("Les paquets sont dans le dossier", page.Capabilities.SourceIssues.Text, StringComparison.Ordinal);

        page.Capabilities.UseSuggestedSourceCommand.Execute(null);
        await page.Analysis;
        Assert.Equal(@"E:\LanguagesAndOptionalFeatures", host.Session.Preset.Features.CapabilitySource);
        Assert.Equal([@"E:\LanguagesAndOptionalFeatures"], page.Capabilities.Files.Sources.Items);
        Assert.Null(page.Capabilities.SuggestedSource);
        Assert.Equal(0, page.Capabilities.SourceIssues.Count);
        Assert.True(host.Session.IsDirty);
    });

    [Fact]
    public void LimitAccessIsSharedWithTheFeatures() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        Assert.True(page.Capabilities.LimitAccess);

        page.Capabilities.LimitAccess = false;

        Assert.False(host.Session.Preset.Features.LimitAccess);
        Assert.True(host.Session.IsDirty);
        Assert.False(host.Page<FeaturesViewModel>().LimitAccess);
        await page.Analysis;
    });

    [Fact]
    public void AnUnreadableImageLeavesTheSuggestions() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageCapabilities(host);
        host.Dism.FailNext = new DismException("Échec de DISM", 1, "0x800f0830", string.Empty, "L'image doit être démontée puis remontée.");
        host.WithMountedImage();
        var page = Page(host);

        await page.OnActivatedAsync();
        Assert.False(page.Capabilities.Image.HasImage);
        Assert.Contains("démontée puis remontée", page.Capabilities.Image.Error, StringComparison.Ordinal);
        Assert.NotNull(page.Capabilities.List.Find("Rsat.WSUS.Tools~~~~0.0.1.0"));

        host.Host.Messenger.Send(new ImageContentsChanged());
        await page.Capabilities.Image.Completion;
        Assert.Null(page.Capabilities.Image.Error);
        Assert.Null(page.Capabilities.List.Find("Rsat.WSUS.Tools~~~~0.0.1.0"));
        page.OnDeactivated();
    });

    [Fact]
    public void LeavingThePageCancelsTheReading() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageCapabilities(host);
        host.WithMountedImage();
        host.Dism.Delay = TimeSpan.FromSeconds(30);
        var page = Page(host);

        var activation = page.OnActivatedAsync();
        Assert.True(page.Capabilities.Image.IsLoading);
        page.OnDeactivated();
        await activation;

        Assert.False(page.Capabilities.Image.IsLoading);
        Assert.False(page.Capabilities.Image.HasImage);
        Assert.False(page.IsBusy);
        Assert.Null(page.Capabilities.Image.Error);
    });

    // ----- Applications -----

    [Fact]
    public void LoadsTheApplicationsWithoutMarkingThePresetDirty() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App, VcLibs, License);
        var page = Open(host, Provisioning(
            new AppxProvisioning { PackagePath = App, DependencyPackagePaths = [VcLibs], LicensePath = License, Regions = "FR;BE" },
            new AppxProvisioning { PackagePath = Folder + @"\Contoso.Stock_1.0.0.0_neutral.msix", Regions = "ALL", Enabled = false }));

        await page.OnActivatedAsync();

        Assert.Equal(2, page.Apps.Count);
        var app = page.Apps[0];
        Assert.Same(app, page.SelectedApp);
        Assert.Equal("Contoso.App_2.5.0.0_x64.msixbundle", app.Name);
        Assert.Equal(Folder, app.Location);
        Assert.Equal("1 paquet", app.DependenciesText);
        Assert.True(app.UsesLicense);
        Assert.Equal("Contoso.App_License1.xml", app.LicenseText);
        Assert.Equal(AppRegionMode.List, app.RegionMode);
        Assert.Equal("FR;BE", app.RegionsText);
        Assert.False(app.NeedsAttention);
        var stock = page.Apps[1];
        Assert.False(stock.Enabled);
        Assert.True(stock.SkipLicense);
        Assert.Equal("Ignorée", stock.LicenseText);
        Assert.Equal("Aucune", stock.DependenciesText);
        Assert.Equal("Toutes", stock.RegionsText);

        // Une application désactivée ne sera pas ajoutée : son fichier absent n'est pas signalé.
        Assert.False(stock.NeedsAttention);
        Assert.Equal("2 applications, 1 désactivée", page.Summary);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void FilesDeliveredTogetherAreAttachedToTheApplication() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App, VcLibs, UiXaml, License);
        var page = Open(host);

        Assert.Equal(1, page.AddPaths([VcLibs, $"\"{App}\"", License, UiXaml]));

        var model = Assert.Single(host.Session.Preset.Features.AddAppx);
        Assert.Equal(App, model.PackagePath);
        Assert.Equal([VcLibs, UiXaml], model.DependencyPackagePaths);
        Assert.Equal(License, model.LicensePath);
        Assert.Equal("all", model.Regions);
        Assert.True(model.Enabled);
        Assert.True(host.Session.IsDirty);
        Assert.Equal("Rattaché à Contoso.App_2.5.0.0_x64.msixbundle : 2 dépendances et licence.", page.Notice);
        Assert.Equal("2 paquets", page.SelectedApp!.DependenciesText);
        Assert.True(page.SelectedApp.UsesLicense);
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
        Assert.False(page.SelectedApp.NeedsAttention);
    });

    [Theory]
    [InlineData(ImageArchitecture.Amd64, "x64")]
    [InlineData(ImageArchitecture.Arm64, "ARM64")]
    public void AFolderIsReplacedByItsFiles(ImageArchitecture architecture, string dependencies) => UiThread.Run(async () =>
    {
        const string test = @"D:\Applications\Contoso.Notes_1.2.0.0_Test";
        const string bundle = test + @"\Contoso.Notes_1.2.0.0_x64_arm64.msixbundle";
        using var host = new IntegrateHost().WithFiles(
            bundle,
            test + @"\Add-AppDevPackage.ps1",
            test + @"\Contoso.Notes_1.2.0.0_x64_arm64.cer",
            test + @"\Dependencies\Contoso.Commun_1.0.0.0_neutral.msix",
            test + @"\Dependencies\x64\Microsoft.VCLibs.x64.14.00.appx",
            test + @"\Dependencies\ARM64\Microsoft.VCLibs.ARM64.14.00.appx",
            test + @"\Dependencies\x86\Microsoft.VCLibs.x86.14.00.appx",
            test + @"\Symboles\Contoso.Autre_1.0.0.0_x64.msix");
        host.WithEdition(architecture);
        var page = Open(host);

        Assert.Equal(1, page.AddPaths([test]));

        var model = Assert.Single(host.Session.Preset.Features.AddAppx);
        Assert.Equal(bundle, model.PackagePath);
        Assert.Equal(
            [test + @"\Dependencies\Contoso.Commun_1.0.0.0_neutral.msix", $@"{test}\Dependencies\{dependencies}\Microsoft.VCLibs.{dependencies}.14.00.appx"],
            model.DependencyPackagePaths);
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
        Assert.False(page.SelectedApp!.NeedsAttention);
    });

    [Fact]
    public void SeveralApplicationsDoNotShareTheirFiles() => UiThread.Run(async () =>
    {
        const string stock = Folder + @"\Contoso.Stock_1.0.0.0_x64.msix";
        using var host = new IntegrateHost().WithFiles(App, stock, VcLibs, License);
        var page = Open(host);

        Assert.Equal(2, page.AddPaths([App, VcLibs, stock, License, @"D:\setup.exe"]));

        var models = host.Session.Preset.Features.AddAppx;
        Assert.Equal([App, stock], models.Select(m => m.PackagePath));
        Assert.All(models, m => Assert.Empty(m.DependencyPackagePaths));
        Assert.All(models, m => Assert.Null(m.LicensePath));
        Assert.Null(page.Notice);
        var (kind, _, message) = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("warning", kind);
        Assert.Contains("setup.exe", message, StringComparison.Ordinal);
        Assert.Contains("Microsoft.VCLibs.x64.14.00.Desktop.appx", message, StringComparison.Ordinal);
        Assert.Contains("Contoso.App_License1.xml", message, StringComparison.Ordinal);
        await page.Analysis;
    });

    [Fact]
    public void OtherFilesAreRefused() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(@"D:\Vide\lisezmoi.txt");
        var page = Open(host);

        Assert.Equal(0, page.AddPaths([@"D:\setup.msi", @"D:\Vide", License, "  "]));

        Assert.Empty(page.Apps);
        Assert.False(host.Session.IsDirty);
        var (_, _, message) = Assert.Single(host.Dialogs.Messages);
        Assert.Contains("setup.msi, Vide, Contoso.App_License1.xml", message, StringComparison.Ordinal);
        await page.Analysis;
    });

    [Fact]
    public void AnUnreadableFolderIsRefusedWithoutAnException() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost(new FaultyPlanInputs { OnAccess = () => throw new IOException("Le chemin réseau n'a pas été trouvé.") });
        var page = Open(host);

        Assert.Equal(0, page.AddPaths([@"\\serveur\applications"]));

        Assert.Contains("applications", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);
        await page.OnActivatedAsync();
        page.Capabilities.Files.Sources.AddRange([@"\\serveur\fod"]);
        await page.Analysis;
        Assert.Contains("Vérification impossible : Le chemin réseau", page.StatusMessage, StringComparison.Ordinal);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void AnyPathCanBeTyped() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.NewApp.Text = @"{preset}\Pas encore là\app.msix";
        page.NewApp.AddCommand.Execute(null);

        Assert.Equal(@"{preset}\Pas encore là\app.msix", Assert.Single(host.Session.Preset.Features.AddAppx).PackagePath);
        Assert.Empty(page.NewApp.Text);
        Assert.True(host.Session.IsDirty);
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
    });

    [Fact]
    public void AFolderIsChosenFromTheToolbar() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App, VcLibs);
        var page = Open(host);
        page.AddFolderCommand.Execute(null);
        Assert.Empty(page.Apps);

        host.Dialogs.FoldersToOpen.Enqueue(Folder);
        page.AddFolderCommand.Execute(null);

        var model = Assert.Single(host.Session.Preset.Features.AddAppx);
        Assert.Equal((App, 1), (model.PackagePath, model.DependencyPackagePaths.Count));
        await page.Analysis;
    });

    [Fact]
    public void AnApplicationIsListedOnce() => UiThread.Run(async () =>
    {
        const string stock = Folder + @"\Contoso.Stock_1.0.0.0_x64.msix";
        using var host = new IntegrateHost().WithFiles(App, stock, VcLibs, License);
        var page = Open(host, Provisioning(new AppxProvisioning { PackagePath = App }, new AppxProvisioning { PackagePath = stock }));
        page.SelectedApp = page.Apps[1];

        Assert.Equal(0, page.AddPaths([App.ToUpperInvariant()]));
        Assert.Equal(2, page.Apps.Count);
        Assert.Same(page.Apps[0], page.SelectedApp);
        Assert.False(host.Session.IsDirty);

        // Les fichiers ajoutés avec une application déjà présente lui sont rattachés.
        page.SelectedApp = page.Apps[1];
        Assert.Equal(0, page.AddPaths([App, VcLibs]));
        Assert.Equal([VcLibs], page.Apps[0].Model.DependencyPackagePaths);
        Assert.Empty(page.Apps[1].Model.DependencyPackagePaths);
        Assert.True(host.Session.IsDirty);

        // Une licence seule va à l'application sélectionnée.
        page.SelectedApp = page.Apps[1];
        page.AddPaths([License]);
        Assert.Equal(License, page.Apps[1].Model.LicensePath);
        Assert.Contains("Contoso.Stock_1.0.0.0_x64.msix : licence", page.Notice, StringComparison.Ordinal);
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
    });

    [Fact]
    public void LibrariesAloneAreProvisionedForThemselves() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(VcLibs, UiXaml);
        var page = Open(host);

        Assert.Equal(2, page.AddPaths([VcLibs, UiXaml]));

        Assert.Equal([VcLibs, UiXaml], page.Apps.Select(a => a.Model.PackagePath));
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
    });

    [Fact]
    public void CommandsFollowTheSelection() => UiThread.Run(async () =>
    {
        const string stock = Folder + @"\Contoso.Stock_1.0.0.0_x64.msix";
        using var host = new IntegrateHost().WithFiles(App, stock);
        var page = Open(host);
        Assert.False(page.RemoveCommand.CanExecute(null));

        page.AddFilesCommand.Execute(null);
        Assert.Empty(page.Apps);
        Assert.False(host.Session.IsDirty);

        host.Dialogs.FilesToOpen.Enqueue(App);
        page.AddFilesCommand.Execute(null);
        host.Dialogs.FilesToOpen.Enqueue(stock);
        page.AddFilesCommand.Execute(null);
        Assert.Equal(2, page.Apps.Count);
        Assert.True(page.RemoveCommand.CanExecute(null));

        page.SelectedApp = page.Apps[0];
        page.RemoveCommand.Execute(null);
        Assert.Equal(stock, Assert.Single(host.Session.Preset.Features.AddAppx).PackagePath);
        Assert.Same(page.Apps[0], page.SelectedApp);
        page.RemoveCommand.Execute(null);
        Assert.Empty(host.Session.Preset.Features.AddAppx);
        Assert.Null(page.SelectedApp);
        Assert.False(page.RemoveCommand.CanExecute(null));
        Assert.Equal(string.Empty, page.Summary);
        await page.Analysis;
    });

    [Fact]
    public void TheLicenseIsIgnoredOrGivenByAFile() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App, License);
        var page = Open(host, Provisioning(new AppxProvisioning { PackagePath = App }));
        var app = page.Apps[0];
        Assert.True(app.SkipLicense);

        app.UsesLicense = true;
        Assert.False(app.SkipLicense);
        Assert.Equal("À indiquer", app.LicenseText);
        Assert.Contains("Fichier de licence", app.License.Error, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Error, app.AttentionSeverity);

        host.Dialogs.FilesToOpen.Enqueue(License);
        app.License.BrowseFileCommand.Execute(null);
        Assert.Equal(License, app.Model.LicensePath);
        Assert.Null(app.License.Error);
        Assert.Equal("Contoso.App_License1.xml", app.LicenseText);
        Assert.True(host.Session.IsDirty);

        // Le chemin est retrouvé si l'on change d'avis.
        app.SkipLicense = true;
        Assert.Null(app.Model.LicensePath);
        Assert.Equal("Ignorée", app.LicenseText);
        Assert.Null(app.License.Error);
        app.SkipLicense = false;
        Assert.Equal(License, app.Model.LicensePath);
        Assert.Equal(License, app.License.Text);
        await page.Analysis;
        Assert.False(app.NeedsAttention);
    });

    [Theory]
    [InlineData("FR", "FR", true)]
    [InlineData(" FR; BE ;CHE; ", "FR;BE;CHE", true)]
    [InlineData("France", "France", false)]
    [InlineData("FR,BE", "FR,BE", false)]
    [InlineData(" ", null, false)]
    public void RegionsAreCheckedAndWrittenWithoutSpaces(string typed, string? written, bool isValid) => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App);
        var page = Open(host, Provisioning(new AppxProvisioning { PackagePath = App, Regions = "all" }));
        var app = page.Apps[0];

        app.RegionMode = AppRegionMode.List;
        Assert.True(app.IsRegionList);
        Assert.NotNull(app.RegionError);
        app.RegionList = typed;

        Assert.Equal(typed, app.RegionList);
        Assert.Equal(written, app.Model.Regions);
        Assert.Equal(isValid, app.RegionError is null);
        Assert.Equal(!isValid, app.NeedsAttention);
        Assert.True(host.Session.IsDirty);

        app.RegionMode = AppRegionMode.Unspecified;
        Assert.Null(app.Model.Regions);
        Assert.Null(app.RegionError);
        Assert.False(app.NeedsAttention);
        Assert.Equal("Non précisées", app.RegionsText);
        app.RegionMode = AppRegionMode.All;
        Assert.Equal("all", app.Model.Regions);
        await page.Analysis;
    });

    [Fact]
    public void DependenciesAcceptAnyPath() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App, VcLibs);
        var page = Open(host, Provisioning(new AppxProvisioning { PackagePath = App }));
        var app = page.Apps[0];

        app.Dependencies.NewItem = @"D:\lisezmoi.txt";
        app.Dependencies.AddCommand.Execute(null);
        Assert.Null(app.Dependencies.Error);
        Assert.Equal([@"D:\lisezmoi.txt"], app.Model.DependencyPackagePaths);
        app.Model.DependencyPackagePaths.Clear();
        app.Dependencies.Reload();

        host.Dialogs.FilesToOpen.Enqueue(VcLibs);
        app.Dependencies.BrowseFilesCommand.Execute(null);
        Assert.Equal([VcLibs], app.Model.DependencyPackagePaths);
        Assert.Equal("1 paquet", app.DependenciesText);
        Assert.True(host.Session.IsDirty);
        await page.Analysis;
    });

    [Fact]
    public void ProblemsOfThePackageAreShownOnItsRow() => UiThread.Run(async () =>
    {
        const string arm = Folder + @"\Contoso.Mobile_1.0.0.0_arm64.msix";
        const string archive = Folder + @"\Contoso.Inventaire.zip";
        using var host = new IntegrateHost().WithFiles(arm, archive, VcLibs);
        host.WithEdition();
        var page = Open(host, Provisioning(
            new AppxProvisioning { PackagePath = App, DependencyPackagePaths = [VcLibs] },
            new AppxProvisioning { PackagePath = arm, DependencyPackagePaths = [VcLibs] },
            new AppxProvisioning { PackagePath = archive },
            new AppxProvisioning()));

        await page.OnActivatedAsync();

        Assert.Equal(IssueSeverity.Error, page.Apps[0].AttentionSeverity);
        Assert.Contains("introuvable", page.Apps[0].AttentionText, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Warning, page.Apps[1].AttentionSeverity);
        Assert.Contains("est ARM64", page.Apps[1].AttentionText, StringComparison.Ordinal);
        Assert.Contains("Contoso.Inventaire.zip", page.Apps[2].AttentionText, StringComparison.Ordinal);
        Assert.Contains(page.Apps[2].Issues.Items, i => i.Severity == IssueSeverity.Info && i.Message.Contains("dépendance", StringComparison.Ordinal));

        // Un paquet à indiquer est signalé une seule fois, par le champ lui-même.
        Assert.Equal("(sans chemin)", page.Apps[3].Name);
        Assert.StartsWith("Paquet .msix, .msixbundle, .appx ou .appxbundle", page.Apps[3].AttentionText, StringComparison.Ordinal);

        // Le fichier copié entre-temps est retrouvé par le bouton d'actualisation.
        host.WithFiles(App);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.False(page.Apps[0].NeedsAttention);

        page.Apps[1].Enabled = false;
        await page.Analysis;
        Assert.False(page.Apps[1].NeedsAttention);
        Assert.False(host.Session.Preset.Features.AddAppx[1].Enabled);
        Assert.True(host.Session.IsDirty);
    });

    [Theory]
    [InlineData(@"C:\a\Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe.Appx", AppFileRole.Framework, ImageArchitecture.Amd64)]
    [InlineData(@"C:\a\Microsoft.WindowsAppRuntime.1.6.msix", AppFileRole.Framework, ImageArchitecture.Unknown)]
    [InlineData(@"C:\a\Dependencies\Contoso.Commun_1.0_x86.msix", AppFileRole.Framework, ImageArchitecture.X86)]
    [InlineData(@"C:\a\dependencies\arm64\Contoso.Commun.appx", AppFileRole.Framework, ImageArchitecture.Unknown)]
    [InlineData(@"C:\Dependencies\a\b\Contoso.App-arm64.MSIX", AppFileRole.Package, ImageArchitecture.Arm64)]
    [InlineData(@"C:\a\Contoso.App_1.0_x86_x64.msixbundle", AppFileRole.Package, ImageArchitecture.Unknown)]
    [InlineData(@"C:\a\Contoso.App_License1.XML", AppFileRole.License, ImageArchitecture.Unknown)]
    [InlineData(@"C:\a\setup.exe", AppFileRole.Other, ImageArchitecture.Unknown)]
    [InlineData("Contoso.App.appxbundle", AppFileRole.Package, ImageArchitecture.Unknown)]
    public void FilesAreRecognizedByTheirName(string path, AppFileRole role, ImageArchitecture architecture)
    {
        Assert.Equal(role, AppPackageFiles.RoleOf(path));
        Assert.Equal(architecture, AppPackageFiles.ArchitectureOf(path));
    }

    [Fact]
    public void ReplacingThePresetReloadsEverything() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(App);
        var page = Open(host, features =>
        {
            features.AddCapabilities.Add(Dns);
            features.CapabilitySource = @"E:\Ancien";
            features.LimitAccess = false;
            features.AddAppx.Add(new AppxProvisioning { PackagePath = Folder + @"\Ancien.msix" });
        });
        await page.OnActivatedAsync();
        var notified = new List<string?>();
        page.Capabilities.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        var old = host.Session.Preset;
        var oldApp = page.Apps[0];

        var preset = new Preset();
        preset.Features.AddCapabilities.Add(OpenSshServer);
        preset.Features.AddAppx.Add(new AppxProvisioning { PackagePath = App });
        host.Session.LoadPreset(preset, @"E:\Autres\nouveau.ntlike.json");
        await page.Analysis;

        Assert.Equal([OpenSshServer], page.Capabilities.Identities.Items);
        Assert.True(page.Capabilities.List.Find(OpenSshServer)!.IsAdded);
        Assert.False(page.Capabilities.List.Find(Dns)!.IsAdded);
        Assert.Empty(page.Capabilities.Files.Sources.Items);
        Assert.True(page.Capabilities.LimitAccess);
        Assert.Contains(nameof(CapabilityAdditionsViewModel.LimitAccess), notified);
        Assert.Equal(App, Assert.Single(page.Apps).Model.PackagePath);
        Assert.False(host.Session.IsDirty);

        // Les modifications vont au nouveau preset, jamais à l'ancien.
        page.Capabilities.List.Find(Dns)!.IsAdded = true;
        await page.Analysis;
        Assert.Equal([OpenSshServer, Dns], preset.Features.AddCapabilities);
        Assert.Equal([Dns], old.Features.AddCapabilities);
        Assert.DoesNotContain(oldApp, page.Apps);
        page.OnDeactivated();
    });
}
