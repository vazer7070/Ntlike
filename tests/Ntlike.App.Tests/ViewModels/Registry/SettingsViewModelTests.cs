using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class SettingsViewModelTests
{
    private const string PresetFolder = @"C:\Presets\Atelier";

    private static TestHost CreateHost(IPlanInputs? inputs = null, IDismService? dism = null) => new(s =>
    {
        s.AddSingleton<IPlanInputs>(inputs ?? new InMemoryPlanInputs());
        s.AddSingleton<IDismService>(dism ?? new FakeDismService());
    });

    /// <summary>Page affichée, avec un preset enregistré dans <see cref="PresetFolder"/> ; les contrôles partent sans délai.</summary>
    private static async Task<SettingsViewModel> ShowAsync(TestHost host, SystemSettingsOptions? settings = null)
    {
        var page = host.Get<SettingsViewModel>();
        page.CheckDelay = TimeSpan.Zero;
        host.Session.LoadPreset(new Preset { Settings = settings ?? new SystemSettingsOptions() }, PresetFolder + @"\atelier.ntlike.json");
        await page.OnActivatedAsync();
        return page;
    }

    private static SystemSettingsOptions Settings(TestHost host) => host.Session.Preset.Settings;

    private static byte[] Bitmap(int width, int height)
    {
        var bytes = new byte[54];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BitConverter.TryWriteBytes(bytes.AsSpan(14), 40);
        BitConverter.TryWriteBytes(bytes.AsSpan(18), width);
        BitConverter.TryWriteBytes(bytes.AsSpan(22), height);
        return bytes;
    }

    // ----- Chargement -----

    [Fact]
    public void ThePresetIsShownWithoutBeingModified() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            AllIntl = "fr-FR",
            UILanguage = "en-US",
            UserLocale = "fr-BE",
            SystemLocale = "fr-CA",
            InputLocale = "040c:0000040c",
            TimeZone = "Romance Standard Time",
            DefaultAppAssociations = "associations.xml",
            StartLayout = "LayoutModification.json",
            Edition = "Enterprise",
            ProductKey = "NPPR9-FWDCX-D2C8J-H872K-2YT43",
            Oem = new OemInformation
            {
                Manufacturer = "Contoso",
                Model = "Poste",
                SupportPhone = "01",
                SupportHours = "8 h",
                SupportUrl = "https://support.contoso.example",
                LogoPath = "logo.bmp",
            },
        });

        Assert.Equal(
            ["fr-FR", "en-US", "fr-BE", "fr-CA", "040c:0000040c", "Romance Standard Time", "Enterprise", "NPPR9-FWDCX-D2C8J-H872K-2YT43"],
            new[] { page.AllIntl, page.UILanguage, page.UserLocale, page.SystemLocale, page.InputLocale, page.TimeZone, page.Edition, page.ProductKey }.Select(f => f.Value));
        Assert.Equal(
            ["associations.xml", "LayoutModification.json", "logo.bmp"],
            new[] { page.DefaultAppAssociations, page.StartLayout, page.OemLogo }.Select(p => p.Path));
        Assert.Equal(
            ["Contoso", "Poste", "01", "8 h", "https://support.contoso.example"],
            [page.Manufacturer, page.Model, page.SupportPhone, page.SupportHours, page.SupportUrl]);
        Assert.False(host.Session.IsDirty);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void OpeningAnotherPresetReloadsEverything() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            AllIntl = "français",
            Oem = new OemInformation { Manufacturer = "Contoso" },
        });
        page.PowerPlan = PowerPlanKind.HighPerformance;
        page.Owner = "Contoso";
        Assert.NotNull(page.ProblemsText);

        host.Session.LoadPreset(new Preset(), null);

        Assert.Equal(string.Empty, page.AllIntl.Value);
        Assert.Equal(string.Empty, page.Manufacturer);
        Assert.Equal(PowerPlanKind.Keep, page.PowerPlan);
        Assert.Equal(string.Empty, page.Owner);
        Assert.Null(page.ProblemsText);
        Assert.False(host.Session.IsDirty);
        Assert.Null(host.Session.Preset.Settings.Oem);
    });

    // ----- Paramètres internationaux -----

    [Fact]
    public void InternationalValuesAreWrittenWithoutSpacesAndRemovedWhenBlank() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.AllIntl.Value = " fr-FR ";
        page.UILanguage.Value = "en-US";
        page.UserLocale.Value = "fr-CH";
        page.SystemLocale.Value = "fr-FR";
        page.InputLocale.Value = "040c:0000040c";
        page.TimeZone.Value = "Romance Standard Time";

        Assert.True(host.Session.IsDirty);
        Assert.Equal(" fr-FR ", page.AllIntl.Value);
        Assert.Equal("fr-FR", Settings(host).AllIntl);
        Assert.Equal("en-US", Settings(host).UILanguage);
        Assert.Equal("fr-CH", Settings(host).UserLocale);
        Assert.Equal("fr-FR", Settings(host).SystemLocale);
        Assert.Equal("040c:0000040c", Settings(host).InputLocale);
        Assert.Equal("Romance Standard Time", Settings(host).TimeZone);
        Assert.Null(page.ProblemsText);

        page.AllIntl.Value = "  ";
        page.TimeZone.Value = string.Empty;

        // Une chaîne vide serait une erreur de validation : le paramètre disparaît du preset.
        Assert.Null(Settings(host).AllIntl);
        Assert.Null(Settings(host).TimeZone);
        Assert.Empty(page.AllIntl.Messages);
    });

    [Theory]
    [InlineData("AllIntl", "français", "Tout en une fois")]
    [InlineData("UILanguage", "fr FR", "Langue d'interface")]
    [InlineData("UserLocale", "fr_FR", "Formats régionaux")]
    [InlineData("SystemLocale", "40c", "Programmes non Unicode")]
    [InlineData("InputLocale", "azerty", "Clavier")]
    [InlineData("TimeZone", "Europe/Paris", "Fuseau horaire")]
    public void InvalidInternationalValuesAreExplained(string field, string value, string label) => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        var target = (ChoiceFieldViewModel)typeof(SettingsViewModel).GetProperty(field)!.GetValue(page)!;

        target.Value = value;

        var message = Assert.Single(target.Messages);
        Assert.Equal(IssueSeverity.Error, message.Severity);
        Assert.Contains(value, message.Message);
        Assert.True(target.HasError);
        Assert.Equal($"À corriger : {label}", page.ProblemsText);
    });

    [Fact]
    public void ValuesOutsideTheCatalogAreAcceptedWithAWarning() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.UserLocale.Value = "fr-ZZ";
        page.TimeZone.Value = "Contoso Standard Time";

        Assert.Equal(IssueSeverity.Warning, Assert.Single(page.UserLocale.Messages).Severity);
        Assert.Equal(IssueSeverity.Warning, Assert.Single(page.TimeZone.Messages).Severity);
        Assert.Null(page.UserLocale.Description);
        Assert.Null(page.ProblemsText);
        Assert.Equal("fr-ZZ", Settings(host).UserLocale);
    });

    [Fact]
    public void TheInterfaceLanguageMustBeInTheImage() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions { AllIntl = "fr-BE", UILanguage = "de-DE", UserLocale = "de-DE" });
        Assert.Empty(page.UILanguage.Messages);
        Assert.Null(page.LanguagesText);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();

        Assert.Contains("n'est pas dans l'édition", Assert.Single(page.UILanguage.Messages).Message);
        Assert.Contains("fr-BE", Assert.Single(page.AllIntl.Messages).Message);
        Assert.Empty(page.UserLocale.Messages);
        Assert.Contains("fr-FR", page.LanguagesText);

        page.UILanguage.Value = "fr-FR";
        page.AllIntl.Value = "fr-FR";

        Assert.Empty(page.UILanguage.Messages);
        Assert.Empty(page.AllIntl.Messages);
    });

    [Fact]
    public void AFieldTranslatesItsValue() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.Null(page.InputLocale.Description);

        page.InputLocale.Value = "0409:0000040c";
        page.TimeZone.Value = "Romance Standard Time";
        page.AllIntl.Value = "fr-CA";

        Assert.Equal("Anglais (États-Unis), clavier Français (France)", page.InputLocale.Description);
        Assert.Contains("Paris", page.TimeZone.Description);
        Assert.Equal("Français (Canada)", page.AllIntl.Description);
    });

    [Fact]
    public void ACityIsTurnedIntoATimeZone() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.TimeZone.Value = "Paris";
        Assert.Equal("Romance Standard Time", page.TimeZone.Suggestion?.Value);
        Assert.Contains("Bruxelles", page.TimeZone.SuggestionText);

        page.TimeZone.UseSuggestionCommand.Execute(null);

        Assert.Equal("Romance Standard Time", page.TimeZone.Value);
        Assert.Equal("Romance Standard Time", Settings(host).TimeZone);
        Assert.Null(page.TimeZone.Suggestion);
        Assert.Null(page.TimeZone.SuggestionText);
        Assert.Empty(page.TimeZone.Messages);
    });

    [Fact]
    public void ValuesReplacedByTheAnswerFileAreReported() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions { TimeZone = "Romance Standard Time" });
        Assert.False(page.IsOverridden);

        // Activé depuis la page « Fichier de réponses », puis retour sur cette page.
        host.Session.Preset.Unattend.Enabled = true;
        await page.OnActivatedAsync();
        Assert.True(page.IsOverridden);

        string? destination = null;
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => destination = m.PageTypeName);
        page.GoToAnswerFileCommand.Execute(null);
        Assert.Equal("UnattendViewModel", destination);

        page.TimeZone.Value = string.Empty;
        Assert.False(page.IsOverridden);
    });

    // ----- Ordinateur -----

    [Fact]
    public void TheNameAskedDuringTheInstallationCanBeProposed() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.NameMode = ComputerNameMode.Prompt;
        page.ComputerName = "PC-";

        Assert.Equal((true, "Nom proposé"), (page.HasComputerName, page.ComputerNameLabel));
        Assert.Equal("PC-", host.Session.Preset.Unattend.ComputerName);
        page.NameMode = ComputerNameMode.Random;
        Assert.False(page.HasComputerName);
    });

    [Fact]
    public void TheComputerNameAndOwnerAreWrittenInTheAnswerFileSection() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.False(page.NeedsAnswerFile);
        Assert.False(page.HasComputerName);

        page.NameMode = ComputerNameMode.Pattern;
        page.ComputerName = " PC-{SERIAL:8} ";
        page.Owner = "Contoso ";
        page.Organization = "Atelier";

        var unattend = host.Session.Preset.Unattend;
        Assert.Equal((ComputerNameMode.Pattern, "PC-{SERIAL:8}", "Contoso", "Atelier"), (unattend.ComputerNameMode, unattend.ComputerName, unattend.RegisteredOwner, unattend.RegisteredOrganization));
        Assert.True(page.HasComputerName);
        Assert.True(host.Session.IsDirty);

        // Sans fichier de réponses, ces valeurs ne sont pas appliquées : un bouton l'active.
        Assert.True(page.NeedsAnswerFile);
        page.EnableAnswerFileCommand.Execute(null);
        Assert.True(unattend.Enabled);
        Assert.False(page.NeedsAnswerFile);
        Assert.Null(page.ProblemsText);

        page.NameMode = ComputerNameMode.Fixed;
        page.ComputerName = "nom beaucoup trop long";
        Assert.Equal(IssueSeverity.Error, page.ComputerNameIssue?.Severity);
        Assert.Contains("Nom de l'ordinateur", page.ProblemsText);

        page.Owner = "  ";
        Assert.Null(unattend.RegisteredOwner);
    });

    // ----- Édition -----

    [Fact]
    public void TheEditionAndItsGenericKeyAreProposed() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.Null(page.CurrentEdition);
        Assert.Contains(page.Edition.Choices, c => c.Value == "Enterprise");
        Assert.Contains(page.Edition.Choices, c => c.Value == "ServerDatacenter");

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        Assert.Contains("Professional", page.CurrentEdition);
        Assert.DoesNotContain(page.Edition.Choices, c => c.Value == "ServerDatacenter");

        page.Edition.Value = "Enterprise";
        Assert.Equal("Enterprise", Settings(host).Edition);
        Assert.Contains("Entreprise", page.Edition.Description);

        // La première clé proposée est celle de l'édition demandée.
        page.ProductKey.Value = page.ProductKey.Choices[0].Value;
        Assert.Equal("NPPR9-FWDCX-D2C8J-H872K-2YT43", Settings(host).ProductKey);
        Assert.NotNull(page.ProductKey.Description);
        Assert.Null(page.ProblemsText);

        page.ProductKey.Value = "NPPR9";
        Assert.True(page.ProductKey.HasError);
        page.Edition.Value = "Windows Entreprise";
        Assert.True(page.Edition.HasError);
        page.ProductKey.Value = string.Empty;
        page.Edition.Value = string.Empty;
        Assert.Null(Settings(host).ProductKey);
        Assert.Null(Settings(host).Edition);
        Assert.Null(page.ProblemsText);
    });

    [Fact]
    public void TheEditionsThatDismAcceptsAreProposedForTheMountedImage() => UiThread.Run(async () =>
    {
        var dism = new FakeDismService { RunOutput = "Target Edition : Enterprise\r\nTarget Edition : Education\r\n" };
        using var host = CreateHost(dism: dism);
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = await ShowAsync(host, new SystemSettingsOptions { Edition = "Core" });

        Assert.Equal(["Enterprise", "Education"], page.Edition.Choices.Select(c => c.Value));
        Assert.Equal("Core", page.Edition.Value);
        Assert.Equal(IssueSeverity.Warning, Assert.Single(page.Edition.Messages).Severity);
        Assert.False(host.Session.IsDirty);

        page.Edition.Value = "Education";
        Assert.Empty(page.Edition.Messages);

        // DISM n'est interrogé qu'une fois par image.
        await page.OnActivatedAsync();
        Assert.Single(dism.Calls, c => c.Contains("Get-TargetEditions", StringComparison.Ordinal));
    });

    [Fact]
    public void TheEditionsOfTheStartedWindowsAreReadOnline() => UiThread.Run(async () =>
    {
        var dism = new FakeDismService { RunOutput = "Target Edition : Enterprise\r\n" };
        using var host = CreateHost(dism: dism);
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro()) with { MountDirectory = @"C:\", Installed = new() { Root = @"C:\", Online = true } };
        var page = await ShowAsync(host, new SystemSettingsOptions());

        Assert.Equal(["Enterprise"], page.Edition.Choices.Select(c => c.Value));
        Assert.StartsWith("Run /Online ", Assert.Single(dism.Calls, c => c.Contains("Get-TargetEditions", StringComparison.Ordinal)), StringComparison.Ordinal);
    });

    [Fact]
    public void WithoutAnAnswerFromDismTheCatalogIsProposed() => UiThread.Run(async () =>
    {
        using var host = CreateHost(dism: new FakeDismService { FailNext = new DismException("Échec.", 50, "50", string.Empty) });
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = await ShowAsync(host, new SystemSettingsOptions { Edition = "Enterprise" });

        Assert.True(page.Edition.Choices.Count > 5);
        Assert.Empty(page.Edition.Messages);
        Assert.Empty(host.Dialogs.Messages);
    });

    // ----- Alimentation -----

    [Fact]
    public void ThePowerOptionsAreWritten() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(PresetFolder + @"\mode.pow", "x"));
        var page = await ShowAsync(host);
        var power = host.Session.Preset.Additions.Power;

        page.PowerPlan = PowerPlanKind.HighPerformance;
        page.DisplayTimeoutAc.Value = "15";
        page.DisplayTimeoutDc.Value = " 5 ";
        page.SleepTimeoutAc.Value = "0";
        page.SleepTimeoutDc.Value = "90";
        page.Hibernate = page.HibernateModes.Single(h => h.Value == false);
        page.PowerPlanFile.Path = @"{preset}\mode.pow";
        await page.Checks;

        Assert.Equal(PowerPlanKind.HighPerformance, power.Plan);
        Assert.Equal((15, 5, 0, 90), (power.DisplayTimeoutAc, power.DisplayTimeoutDc, power.SleepTimeoutAc, power.SleepTimeoutDc));
        Assert.False(power.Hibernate);
        Assert.Equal(@"{preset}\mode.pow", power.PlanFile);
        Assert.Equal(["15 min", "5 min", "Jamais", "1 h 30 min"], new[] { page.DisplayTimeoutAc, page.DisplayTimeoutDc, page.SleepTimeoutAc, page.SleepTimeoutDc }.Select(f => f.Description));
        Assert.Null(page.ProblemsText);

        host.Session.LoadPreset(host.Session.Preset, PresetFolder + @"\atelier.ntlike.json");
        Assert.Equal("90", page.SleepTimeoutDc.Value);
        Assert.Equal(false, page.Hibernate?.Value);
        Assert.False(host.Session.IsDirty);

        page.SleepTimeoutDc.Value = "jamais";
        Assert.True(page.SleepTimeoutDc.HasError);
        Assert.Contains("Veille", page.ProblemsText);
        page.SleepTimeoutDc.Value = string.Empty;
        Assert.Null(power.SleepTimeoutDc);
        Assert.Null(page.ProblemsText);

        page.PowerPlanFile.Path = @"C:\absent.pow";
        await page.Checks;
        Assert.Contains("introuvable", Assert.Single(page.PowerPlanFile.Messages).Message);
    });

    // ----- Applications par défaut et menu Démarrer -----

    [Fact]
    public void TheAssociationsFileIsChecked() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddText(PresetFolder + @"\associations.xml", """<DefaultAssociations><Association Identifier=".pdf" /><Association Identifier="https" /></DefaultAssociations>""")
            .AddText(@"C:\Partage\liste.xml", "<applications />"));
        var page = await ShowAsync(host);
        Assert.Null(page.DefaultAppAssociations.Effect);

        host.Dialogs.FilesToOpen.Enqueue(PresetFolder + @"\associations.xml");
        page.DefaultAppAssociations.BrowseCommand.Execute(null);
        await page.Checks;

        // Un fichier rangé à côté du preset est enregistré par rapport à lui.
        Assert.Equal(@"{preset}\associations.xml", Settings(host).DefaultAppAssociations);
        Assert.StartsWith("2 associations", page.DefaultAppAssociations.Effect);
        Assert.Equal(LogLevel.Success, page.DefaultAppAssociations.EffectStatus);
        Assert.Empty(page.DefaultAppAssociations.Messages);

        page.DefaultAppAssociations.Path = @"C:\Partage\liste.xml";
        await page.Checks;
        Assert.Equal(IssueSeverity.Warning, Assert.Single(page.DefaultAppAssociations.Messages).Severity);
        Assert.Null(page.DefaultAppAssociations.Effect);

        page.DefaultAppAssociations.Path = "\"C:\\Partage\\absent.xml\"";
        await page.Checks;
        Assert.Equal(@"C:\Partage\absent.xml", Settings(host).DefaultAppAssociations);
        Assert.Contains("introuvable", Assert.Single(page.DefaultAppAssociations.Messages).Message);
        Assert.Contains("Associations de fichiers", page.ProblemsText);

        page.DefaultAppAssociations.Path = string.Empty;
        await page.Checks;
        Assert.Null(Settings(host).DefaultAppAssociations);
        Assert.Empty(page.DefaultAppAssociations.Messages);
        Assert.Null(page.ProblemsText);
    });

    [Fact]
    public void TheStartLayoutMustMatchTheTargetEdition() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddText(@"C:\Modeles\menu.json", "{}")
            .AddText(@"C:\Modeles\menu.xml", "<LayoutModificationTemplate />")
            .AddText(@"C:\Modeles\menu.txt", "menu"));
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        var page = await ShowAsync(host, new SystemSettingsOptions { StartLayout = @"C:\Modeles\menu.json" });
        Assert.Empty(page.StartLayout.Messages);
        Assert.Equal("Copiée dans le profil par défaut sous le nom LayoutModification.json.", page.StartLayout.Effect);

        // La validation du preset et la planification appliquent la même règle : un seul message.
        page.StartLayout.Path = @"C:\Modeles\menu.xml";
        await page.Checks;
        Assert.Contains("Windows 11 ", Assert.Single(page.StartLayout.Messages).Message);

        // Pour la planification, une extension inconnue est une erreur, plus grave que l'avertissement de la validation.
        page.StartLayout.Path = @"C:\Modeles\menu.txt";
        await page.Checks;
        var issue = Assert.Single(page.StartLayout.Messages);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Null(page.StartLayout.Effect);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro(19045);
        page.StartLayout.Path = @"C:\Modeles\menu.xml";
        await page.Checks;
        Assert.Empty(page.StartLayout.Messages);
    });

    // ----- Informations du fabricant -----

    [Fact]
    public void OemInformationExistsOnlyWhenAFieldIsFilled() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.Manufacturer = "Contoso ";
        Assert.Equal("Contoso", Settings(host).Oem?.Manufacturer);
        Assert.Equal("Contoso ", page.Manufacturer);
        Assert.True(host.Session.IsDirty);

        page.Model = "Poste";
        page.SupportPhone = "01 23 45 67 89";
        page.SupportHours = "8 h à 18 h";
        page.SupportUrl = "support.contoso.example";
        Assert.Equal("Poste", Settings(host).Oem?.Model);
        Assert.Equal("01 23 45 67 89", Settings(host).Oem?.SupportPhone);
        Assert.Equal("8 h à 18 h", Settings(host).Oem?.SupportHours);
        Assert.Equal("support.contoso.example", Settings(host).Oem?.SupportUrl);
        Assert.Contains("http", page.SupportUrlProblem);

        page.SupportUrl = "https://support.contoso.example";
        Assert.Null(page.SupportUrlProblem);

        page.Manufacturer = string.Empty;
        page.Model = " ";
        page.SupportPhone = string.Empty;
        page.SupportHours = string.Empty;
        Assert.NotNull(Settings(host).Oem);
        page.SupportUrl = string.Empty;
        Assert.Null(Settings(host).Oem);
        page.SupportProvider = "Contoso Services ";
        page.SupportAppUrl = "contoso-support:";
        Assert.Equal(("Contoso Services", "contoso-support:"), (Settings(host).Oem?.SupportProvider, Settings(host).Oem?.SupportAppUrl));
        page.SupportProvider = page.SupportAppUrl = string.Empty;
        Assert.Null(Settings(host).Oem);
    });

    [Fact]
    public void StartFoldersAreCheckedOneByOne() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions { StartFolders = [StartFolder.Network] });
        Assert.Equal("Réseau", Assert.Single(page.StartFolders, f => f.IsChecked).Label);

        page.StartFolders[0].IsChecked = true;
        Assert.Equal([StartFolder.Settings, StartFolder.Network], Settings(host).StartFolders);
        Assert.True(host.Session.IsDirty);

        page.StartFolders.Single(f => f.Label == "Réseau").IsChecked = false;
        Assert.Equal([StartFolder.Settings], Settings(host).StartFolders);
    });

    [Theory]
    [InlineData("logo.bmp", null, null)]
    [InlineData("petit.bmp", IssueSeverity.Warning, "64×64")]
    [InlineData("logo.png", IssueSeverity.Warning, ".bmp")]
    [InlineData("absent.bmp", IssueSeverity.Error, "introuvable")]
    public void TheLogoIsChecked(string file, IssueSeverity? severity, string? text) => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddBytes(PresetFolder + @"\logo.bmp", Bitmap(120, 120))
            .AddBytes(PresetFolder + @"\petit.bmp", Bitmap(64, 64))
            .AddBytes(PresetFolder + @"\logo.png", [0x89, 0x50, 0x4E, 0x47]));
        var page = await ShowAsync(host);

        page.OemLogo.Path = @"{preset}\" + file;
        await page.Checks;

        Assert.Equal(@"{preset}\" + file, Settings(host).Oem?.LogoPath);
        if (severity is null)
        {
            Assert.Empty(page.OemLogo.Messages);
            Assert.Equal(LogLevel.Success, page.OemLogo.EffectStatus);
        }
        else
        {
            // Pas de coche verte à côté d'une remarque, même si le fichier est copié quand même.
            Assert.Equal(LogLevel.Info, page.OemLogo.EffectStatus);
            var message = Assert.Single(page.OemLogo.Messages);
            Assert.Equal(severity, message.Severity);
            Assert.Contains(text!, message.Message);
        }
    });

    // ----- Contrôles en arrière-plan -----

    [Fact]
    public void FilesAreReadOnlyWhileThePageIsShown() => UiThread.Run(async () =>
    {
        var inputs = new CountingInputs();
        using var host = CreateHost(inputs);
        var page = host.Get<SettingsViewModel>();
        host.Session.LoadPreset(new Preset { Settings = new SystemSettingsOptions { DefaultAppAssociations = @"C:\a.xml" } }, null);
        page.DefaultAppAssociations.Path = @"C:\b.xml";
        await page.Checks;
        Assert.Equal(0, inputs.Reads);

        await page.OnActivatedAsync();
        Assert.True(inputs.Reads > 0);

        page.OnDeactivated();
        var reads = inputs.Reads;
        page.DefaultAppAssociations.Path = @"C:\c.xml";
        await page.Checks;
        Assert.Equal(reads, inputs.Reads);
    });

    [Fact]
    public void OnlyTheLastValueIsChecked() => UiThread.Run(async () =>
    {
        var inputs = new CountingInputs();
        using var host = CreateHost(inputs);
        var page = await ShowAsync(host);

        // Saisie rapide : la pause n'est jamais écoulée, sauf après la dernière valeur.
        page.CheckDelay = TimeSpan.FromMinutes(5);
        foreach (var path in new[] { @"C:\a", @"C:\as" })
        {
            page.DefaultAppAssociations.Path = path;
            Assert.Equal("Vérification…", page.DefaultAppAssociations.Effect);
            Assert.Equal(LogLevel.Debug, page.DefaultAppAssociations.EffectStatus);
            Assert.True(page.IsBusy);
        }

        page.CheckDelay = TimeSpan.Zero;
        page.DefaultAppAssociations.Path = @"C:\associations.xml";
        await page.Checks;

        Assert.Equal([@"C:\associations.xml"], inputs.Paths.Distinct());
        Assert.Contains(@"C:\associations.xml", Assert.Single(page.DefaultAppAssociations.Messages).Message);
    });

    [Fact]
    public void LeavingThePageCancelsTheChecks() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        page.CheckDelay = TimeSpan.FromMinutes(5);
        page.StartLayout.Path = "menu.json";
        Assert.True(page.IsBusy);

        page.OnDeactivated();
        await page.Checks;

        Assert.False(page.IsBusy);
        Assert.Equal("menu.json", Settings(host).StartLayout);
    });

    [Fact]
    public void AnUnreadableFileIsReportedNextToItsField() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new CountingInputs { Failure = new UnauthorizedAccessException("Accès refusé.") });

        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            DefaultAppAssociations = @"\\srv\partage\associations.xml",
            StartLayout = @"\\srv\partage\menu.json",
        });

        Assert.Contains("Accès refusé", Assert.Single(page.DefaultAppAssociations.Messages).Message);
        Assert.Contains("Accès refusé", Assert.Single(page.StartLayout.Messages).Message);
        Assert.False(page.IsBusy);
        Assert.Empty(host.Dialogs.Messages);
    });

    /// <summary>Entrées qui notent les chemins consultés, et peuvent échouer.</summary>
    private sealed class CountingInputs : IPlanInputs
    {
        private readonly List<string> _paths = [];

        public Exception? Failure { get; init; }

        public int Reads
        {
            get
            {
                lock (_paths)
                {
                    return _paths.Count;
                }
            }
        }

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_paths)
                {
                    return _paths.ToList();
                }
            }
        }

        public bool IsAvailable => true;

        public bool FileExists(string path) => Note(path);

        public bool DirectoryExists(string path) => Note(path);

        public string? TryReadText(string path) => Note(path) ? string.Empty : null;

        public byte[]? TryReadBytes(string path) => Note(path) ? [] : null;

        public long? GetFileSize(string path) => Note(path) ? 0 : null;

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => Note(directory) ? [directory] : [];

        private bool Note(string path)
        {
            lock (_paths)
            {
                _paths.Add(path);
            }

            return Failure is null ? false : throw Failure;
        }
    }
}
