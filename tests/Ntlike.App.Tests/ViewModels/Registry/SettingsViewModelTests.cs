using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class SettingsViewModelTests
{
    private const string PresetFolder = @"C:\Presets\Atelier";

    private static TestHost CreateHost(IPlanInputs? inputs = null) =>
        new(s => s.AddSingleton<IPlanInputs>(inputs ?? new InMemoryPlanInputs()));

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
    public async Task ThePresetIsShownWithoutBeingModified()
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
            OemFolder = "$OEM$",
            Oem = new OemInformation
            {
                Manufacturer = "Contoso",
                Model = "Poste",
                SupportPhone = "01",
                SupportHours = "8 h",
                SupportUrl = "https://support.contoso.example",
                LogoPath = "logo.bmp",
            },
            Files = { new FileCopy { Source = "a.txt", Destination = @"ProgramData\" }, new FileCopy { Source = "b", Destination = "Outils", Enabled = false } },
        });

        Assert.Equal(
            ["fr-FR", "en-US", "fr-BE", "fr-CA", "040c:0000040c", "Romance Standard Time"],
            new[] { page.AllIntl, page.UILanguage, page.UserLocale, page.SystemLocale, page.InputLocale, page.TimeZone }.Select(f => f.Value));
        Assert.Equal(
            ["associations.xml", "LayoutModification.json", "$OEM$", "logo.bmp"],
            new[] { page.DefaultAppAssociations, page.StartLayout, page.OemFolder, page.OemLogo }.Select(p => p.Path));
        Assert.Equal(
            ["Contoso", "Poste", "01", "8 h", "https://support.contoso.example"],
            [page.Manufacturer, page.Model, page.SupportPhone, page.SupportHours, page.SupportUrl]);
        Assert.Equal([("a.txt", @"ProgramData\", true), ("b", "Outils", false)], page.Files.Select(f => (f.Source, f.Destination, f.IsEnabled)));
        Assert.False(host.Session.IsDirty);
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task OpeningAnotherPresetReloadsEverything()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            AllIntl = "français",
            Oem = new OemInformation { Manufacturer = "Contoso" },
            Files = { new FileCopy { Source = "a.txt" } },
        });
        Assert.NotNull(page.ProblemsText);

        host.Session.LoadPreset(new Preset(), null);

        Assert.Equal(string.Empty, page.AllIntl.Value);
        Assert.Equal(string.Empty, page.Manufacturer);
        Assert.Empty(page.Files);
        Assert.False(page.HasFiles);
        Assert.False(page.HasOemInformation);
        Assert.Null(page.ProblemsText);
        Assert.False(host.Session.IsDirty);
        Assert.Null(host.Session.Preset.Settings.Oem);
    }

    // ----- Paramètres internationaux -----

    [Fact]
    public async Task InternationalValuesAreWrittenWithoutSpacesAndRemovedWhenBlank()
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
    }

    [Theory]
    [InlineData("AllIntl", "français", "tout en une fois")]
    [InlineData("UILanguage", "fr FR", "langue d'interface")]
    [InlineData("UserLocale", "fr_FR", "formats régionaux")]
    [InlineData("SystemLocale", "40c", "programmes non Unicode")]
    [InlineData("InputLocale", "azerty", "clavier")]
    [InlineData("TimeZone", "Europe/Paris", "fuseau horaire")]
    public async Task InvalidInternationalValuesAreExplained(string field, string value, string label)
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        var target = (InternationalFieldViewModel)typeof(SettingsViewModel).GetProperty(field)!.GetValue(page)!;

        target.Value = value;

        var message = Assert.Single(target.Messages);
        Assert.Equal(IssueSeverity.Error, message.Severity);
        Assert.Contains(value, message.Message);
        Assert.True(target.HasError);
        Assert.Equal($"À corriger avant de construire l'image : {label}.", page.ProblemsText);
    }

    [Fact]
    public async Task ValuesOutsideTheCatalogAreAcceptedWithAWarning()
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
    }

    [Fact]
    public async Task TheInterfaceLanguageMustBeInTheImage()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions { AllIntl = "fr-BE", UILanguage = "de-DE", UserLocale = "de-DE" });
        Assert.Empty(page.UILanguage.Messages);
        Assert.Contains("Aucune édition choisie", page.LanguagesText);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();

        Assert.Contains("n'est pas dans l'édition", Assert.Single(page.UILanguage.Messages).Message);
        Assert.Contains("fr-BE", Assert.Single(page.AllIntl.Messages).Message);
        Assert.Empty(page.UserLocale.Messages);
        Assert.Equal("Langues présentes dans Windows 11 Professionnel, build 26100 : Français (France) [fr-FR].", page.LanguagesText);

        page.UILanguage.Value = "fr-FR";
        page.AllIntl.Value = "fr-FR";

        Assert.Empty(page.UILanguage.Messages);
        Assert.Empty(page.AllIntl.Messages);
    }

    [Fact]
    public async Task AFieldExplainsItsRoleThenTranslatesItsValue()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.Equal(page.InputLocale.Hint, page.InputLocale.Description);

        page.InputLocale.Value = "0409:0000040c";
        page.TimeZone.Value = "Romance Standard Time";
        page.AllIntl.Value = "fr-CA";

        Assert.Equal("Anglais (États-Unis), clavier Français (France)", page.InputLocale.Description);
        Assert.Contains("Paris", page.TimeZone.Description);
        Assert.Equal("Français (Canada)", page.AllIntl.Description);
    }

    [Fact]
    public async Task ACityIsTurnedIntoATimeZone()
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
    }

    [Fact]
    public async Task TheAnswerFileIsMentionedWhenThePresetProducesOne()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.False(page.HasAnswerFile);

        // Activé depuis la page « Fichier de réponses », puis retour sur cette page.
        host.Session.Preset.Unattend.Enabled = true;
        await page.OnActivatedAsync();
        Assert.True(page.HasAnswerFile);

        string? destination = null;
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => destination = m.PageTypeName);
        page.GoToAnswerFileCommand.Execute(null);
        Assert.Equal("UnattendViewModel", destination);
    }

    // ----- Applications par défaut et menu Démarrer -----

    [Fact]
    public async Task TheAssociationsFileIsChecked()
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
        Assert.Contains("associations d'applications par défaut", page.ProblemsText);

        page.DefaultAppAssociations.Path = string.Empty;
        await page.Checks;
        Assert.Null(Settings(host).DefaultAppAssociations);
        Assert.Empty(page.DefaultAppAssociations.Messages);
        Assert.Null(page.ProblemsText);
    }

    [Fact]
    public async Task TheStartLayoutMustMatchTheTargetEdition()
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
    }

    [Fact]
    public async Task TheExportCommandCanBeCopied()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);

        page.CopyExportCommandCommand.Execute(null);

        Assert.Equal(page.ExportCommandText, host.Clipboard.Text);
        Assert.StartsWith("dism /Online /Export-DefaultAppAssociations:", host.Clipboard.Text);
        Assert.Equal("Commande copiée.", page.StatusMessage);
        Assert.False(host.Session.IsDirty);

        page.Model = "Poste";
        Assert.Null(page.StatusMessage);
    }

    // ----- Informations du fabricant -----

    [Fact]
    public async Task OemInformationExistsOnlyWhenAFieldIsFilled()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host);
        Assert.False(page.ClearOemCommand.CanExecute(null));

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
        Assert.False(page.HasOemInformation);
    }

    [Fact]
    public async Task OemInformationCanBeCleared()
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddBytes(PresetFolder + @"\logo.bmp", Bitmap(120, 120)));
        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            Oem = new OemInformation { Manufacturer = "Contoso", LogoPath = "logo.bmp" },
        });
        Assert.Equal(@"Copié vers Windows\System32\oemlogo.bmp.", page.OemLogo.Effect);

        page.ClearOemCommand.Execute(null);
        await page.Checks;

        Assert.Null(Settings(host).Oem);
        Assert.Equal(string.Empty, page.Manufacturer);
        Assert.Equal(string.Empty, page.OemLogo.Path);
        Assert.Null(page.OemLogo.Effect);
        Assert.True(host.Session.IsDirty);
        Assert.False(page.ClearOemCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("logo.bmp", null, null)]
    [InlineData("petit.bmp", IssueSeverity.Warning, "64×64")]
    [InlineData("logo.png", IssueSeverity.Warning, ".bmp")]
    [InlineData("absent.bmp", IssueSeverity.Error, "introuvable")]
    public async Task TheLogoIsChecked(string file, IssueSeverity? severity, string? text)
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
    }

    // ----- Fichiers à copier -----

    [Fact]
    public async Task AddedFilesReuseTheLastDestinationFolder()
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddText(PresetFolder + @"\a.txt", "a")
            .AddText(@"D:\Outils\b.txt", "b")
            .AddText(@"D:\Outils\c.txt", "c"));
        var page = await ShowAsync(host);

        host.Dialogs.FilesToOpen.Enqueue(PresetFolder + @"\a.txt");
        page.AddFilesCommand.Execute(null);

        var first = Assert.Single(page.Files);
        Assert.Equal(@"{preset}\a.txt", first.Source);
        Assert.Contains("Destination vide", Assert.Single(first.Messages).Message);
        Assert.Equal("À corriger avant de construire l'image : copie de a.txt.", page.ProblemsText);

        first.Destination = @"ProgramData\Contoso\";
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Outils\b.txt");
        page.AddFilesCommand.Execute(null);
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Outils");
        page.AddFolderCommand.Execute(null);
        await page.Checks;

        Assert.Equal(
            [(@"{preset}\a.txt", @"ProgramData\Contoso\"), (@"D:\Outils\b.txt", @"ProgramData\Contoso\"), (@"D:\Outils", @"ProgramData\Contoso\")],
            Settings(host).Files.Select(f => (f.Source, f.Destination)));
        Assert.Equal(
            [@"Copié vers ProgramData\Contoso\a.txt.", @"Copié vers ProgramData\Contoso\b.txt.", @"Contenu copié dans le dossier ProgramData\Contoso\Outils."],
            page.Files.Select(f => f.Effect));
        Assert.Null(page.ProblemsText);
        Assert.True(host.Session.IsDirty);

        // Boîte de dialogue annulée : rien ne change.
        page.AddFilesCommand.Execute(null);
        page.AddFolderCommand.Execute(null);
        Assert.Equal(3, page.Files.Count);
    }

    [Theory]
    [InlineData(@"Windows\Web\Wallpaper\", null, @"Copié vers Windows\Web\Wallpaper\fond.jpg.")]
    [InlineData(@"Windows\Web\Wallpaper\accueil.jpg", null, @"Copié vers Windows\Web\Wallpaper\accueil.jpg.")]
    [InlineData(@"C:\NTLike\Mount\Browse\Contoso\", null, @"Copié vers Contoso\fond.jpg.")]
    [InlineData(@"Windows\System32\config\", IssueSeverity.Warning, @"Copié vers Windows\System32\config\fond.jpg.")]
    [InlineData(@"D:\Images", IssueSeverity.Error, null)]
    [InlineData(@"..\Images", IssueSeverity.Error, null)]
    [InlineData("", IssueSeverity.Error, null)]
    [InlineData(@"Windows\Setup\NTLike\fond.jpg", IssueSeverity.Warning, @"Copié vers Windows\Setup\NTLike\fond.jpg.")]
    public async Task TheRealDestinationIsShown(string destination, IssueSeverity? severity, string? effect)
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"D:\fond.jpg", "image"));
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = await ShowAsync(host, new SystemSettingsOptions { Files = { new FileCopy { Source = @"D:\fond.jpg", Destination = "x" } } });
        var file = Assert.Single(page.Files);

        file.Destination = destination;
        await page.Checks;

        Assert.Equal(destination, Assert.Single(Settings(host).Files).Destination);
        Assert.Equal(effect, file.Effect);

        // Un chemin absolu sous le dossier de montage est accepté par la planification, mais pas par la validation du preset.
        if (destination.StartsWith(@"C:\", StringComparison.Ordinal))
        {
            Assert.Equal("NTL-FILE-102", Assert.Single(file.Messages).Code);
        }
        else
        {
            Assert.Equal(severity, file.Messages.Count == 0 ? null : Assert.Single(file.Messages).Severity);
        }
    }

    [Fact]
    public async Task ADisabledCopyStaysInThePresetWithoutBeingChecked()
    {
        using var host = CreateHost();
        var page = await ShowAsync(host, new SystemSettingsOptions { Files = { new FileCopy { Source = @"D:\absent.txt", Destination = @"Outils\" } } });
        var file = Assert.Single(page.Files);
        Assert.Contains("introuvable", Assert.Single(file.Messages).Message);

        file.IsEnabled = false;
        await page.Checks;

        Assert.False(Assert.Single(Settings(host).Files).Enabled);
        Assert.Empty(file.Messages);
        Assert.Contains("ne sera pas faite", file.Effect);
        Assert.Equal(LogLevel.Info, file.EffectStatus);
        Assert.Null(page.ProblemsText);
        Assert.True(host.Session.IsDirty);
    }

    [Fact]
    public async Task ACopyCanBeRemovedAndItsSourceReplaced()
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(PresetFolder + @"\outils\a.txt", "a"));
        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            Files = { new FileCopy { Source = "un.txt", Destination = @"Outils\" }, new FileCopy { Source = "deux.txt", Destination = @"Outils\" } },
        });

        page.RemoveFileCommand.Execute(page.Files[0]);
        Assert.Equal("deux.txt", Assert.Single(Settings(host).Files).Source);

        var file = Assert.Single(page.Files);
        host.Dialogs.FoldersToOpen.Enqueue(PresetFolder + @"\outils");
        file.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"{preset}\outils", Settings(host).Files[0].Source);
        host.Dialogs.FilesToOpen.Enqueue(PresetFolder + @"\outils\a.txt");
        file.BrowseFileCommand.Execute(null);
        await page.Checks;

        Assert.Equal(@"{preset}\outils\a.txt", Settings(host).Files[0].Source);
        Assert.Equal(@"Copié vers Outils\a.txt.", file.Effect);
        Assert.Equal("copie de a.txt", file.Label);
    }

    [Fact]
    public async Task TheDestinationCanBeChosenInTheMountedImage()
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"D:\fond.jpg", "image"));
        var page = await ShowAsync(host, new SystemSettingsOptions { Files = { new FileCopy { Source = @"D:\fond.jpg" } } });
        var file = Assert.Single(page.Files);
        Assert.False(file.BrowseDestinationCommand.CanExecute(null));

        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        Assert.True(file.BrowseDestinationCommand.CanExecute(null));

        host.Dialogs.FoldersToOpen.Enqueue(@"C:\NTLike\Mount\Browse\Windows\Web\Wallpaper");
        file.BrowseDestinationCommand.Execute(null);
        await page.Checks;
        Assert.Equal(@"Windows\Web\Wallpaper\", Settings(host).Files[0].Destination);
        Assert.Empty(host.Dialogs.Messages);

        host.Dialogs.FoldersToOpen.Enqueue(@"C:\Windows\Web");
        file.BrowseDestinationCommand.Execute(null);
        Assert.Equal(@"Windows\Web\Wallpaper\", Settings(host).Files[0].Destination);
        Assert.Equal("warning", Assert.Single(host.Dialogs.Messages).Kind);
    }

    [Fact]
    public async Task TheOemFolderIsChecked()
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddText(PresetFolder + @"\complet\$OEM$\$$\Web\a.jpg", "a")
            .AddText(PresetFolder + @"\complet\$OEM$\$1\Contoso\b.txt", "b")
            .AddText(PresetFolder + @"\partiel\$1\b.txt", "b")
            .AddText(PresetFolder + @"\partiel\Autre\c.txt", "c"));
        var page = await ShowAsync(host);

        host.Dialogs.FoldersToOpen.Enqueue(PresetFolder + @"\complet");
        page.OemFolder.BrowseCommand.Execute(null);
        await page.Checks;
        Assert.Equal(@"{preset}\complet", Settings(host).OemFolder);
        Assert.Equal("Fusionné dans l'image : $$ dans le dossier Windows, $1 à la racine du lecteur système.", page.OemFolder.Effect);
        Assert.Empty(page.OemFolder.Messages);

        page.OemFolder.Path = @"{preset}\partiel";
        await page.Checks;
        Assert.Contains("Autre", Assert.Single(page.OemFolder.Messages).Message);
        Assert.Equal("Fusionné dans l'image : $1 à la racine du lecteur système.", page.OemFolder.Effect);

        page.OemFolder.Path = @"{preset}\absent";
        await page.Checks;
        Assert.Contains("introuvable", Assert.Single(page.OemFolder.Messages).Message);
        Assert.Contains("dossier $OEM$", page.ProblemsText);
    }

    // ----- Contrôles en arrière-plan -----

    [Fact]
    public async Task FilesAreReadOnlyWhileThePageIsShown()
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
    }

    [Fact]
    public async Task OnlyTheLastValueIsChecked()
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
    }

    [Fact]
    public async Task LeavingThePageCancelsTheChecks()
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
    }

    [Fact]
    public async Task AnUnreadableFileIsReportedNextToItsField()
    {
        using var host = CreateHost(new CountingInputs { Failure = new UnauthorizedAccessException("Accès refusé.") });

        var page = await ShowAsync(host, new SystemSettingsOptions
        {
            DefaultAppAssociations = @"\\srv\partage\associations.xml",
            Files = { new FileCopy { Source = @"\\srv\partage\a.txt", Destination = @"Outils\" } },
        });

        Assert.Contains("Accès refusé", Assert.Single(page.DefaultAppAssociations.Messages).Message);
        Assert.Contains("Accès refusé", Assert.Single(page.Files[0].Messages).Message);
        Assert.False(page.IsBusy);
        Assert.Empty(host.Dialogs.Messages);
    }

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
