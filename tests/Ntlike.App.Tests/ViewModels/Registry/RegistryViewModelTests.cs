using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class RegistryViewModelTests
{
    private const string Header = "Windows Registry Editor Version 5.00\r\n\r\n";
    private const string ValidReg = Header + "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n\"Actif\"=dword:00000001\r\n\"Site\"=\"Lyon\"\r\n";

    private static TestHost CreateHost(IPlanInputs? inputs = null, IFileSystem? files = null) => new(s =>
    {
        s.AddSingleton<IPlanInputs>(inputs ?? new InMemoryPlanInputs());
        s.AddSingleton<IFileSystem>(files ?? new FakeFileSystem());
    });

    private static List<string> Files(TestHost host) => host.Session.Preset.Registry.RegFiles;

    private static List<RegistryOperation> Operations(TestHost host) => host.Session.Preset.Registry.Operations;

    private static void SetType(RegistryOperationViewModel operation, RegistryValueType type) =>
        operation.SelectedType = operation.TypeChoices.Single(t => t.Value == type);

    private static void SetKind(RegistryOperationViewModel operation, RegistryOperationKind kind) =>
        operation.SelectedKind = operation.KindChoices.Single(t => t.Value == kind);

    // ----- Fichiers .reg -----

    [Fact]
    public void AddedFilesAreCheckedWhileThePageIsShown() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs()
            .AddText(@"C:\Regles\bon.reg", ValidReg, Encoding.Unicode)
            .AddText(@"C:\Regles\mauvais.reg", Header + "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n\"Actif\"=dword:xyz\r\n"));
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        foreach (var name in new[] { "bon", "mauvais", "absent" })
        {
            host.Dialogs.FilesToOpen.Enqueue($@"C:\Regles\{name}.reg");
            page.BrowseRegFilesCommand.Execute(null);
        }

        await page.FilesCheck;

        Assert.Equal([@"C:\Regles\bon.reg", @"C:\Regles\mauvais.reg", @"C:\Regles\absent.reg"], Files(host));
        Assert.True(host.Session.IsDirty);
        Assert.Equal([LogLevel.Success, LogLevel.Error, LogLevel.Error], page.Files.Select(f => f.Status));
        Assert.Equal(["2 opérations dans l'image", "1 erreur à corriger", "Introuvable ou illisible"], page.Files.Select(f => f.Summary));
        Assert.Contains("Ligne 4", page.Files[1].Messages[0].Text);
        Assert.Equal("Fichiers .reg (3)", page.FilesHeader);
        Assert.Same(page.Files[2], page.SelectedFile);
        Assert.False(page.IsBusy);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void ACheckEndsWithTheOnesItReplaces() => UiThread.Run(async () =>
    {
        using var inputs = new HeldInputs(new InMemoryPlanInputs().AddText(@"C:\Regles\bon.reg", ValidReg));
        using var host = CreateHost(inputs);
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        host.Dialogs.FilesToOpen.Enqueue(@"C:\Regles\bon.reg");
        page.BrowseRegFilesCommand.Execute(null);
        await inputs.FirstReading;

        host.Dialogs.FilesToOpen.Enqueue(@"C:\Regles\absent.reg");
        page.BrowseRegFilesCommand.Execute(null);
        while (page.Files[1].Status != LogLevel.Error)
        {
            await Task.Delay(10);
        }

        Assert.Equal(LogLevel.Success, page.Files[0].Status);
        Assert.False(page.FilesCheck.IsCompleted);
        Assert.True(page.IsBusy);

        inputs.Release();
        await page.FilesCheck;
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void FilesAreReadOnlyWhenThePageIsShown() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"C:\Regles\bon.reg", ValidReg));
        var page = host.Get<RegistryViewModel>();
        var preset = new Preset();
        preset.Registry.RegFiles.Add(@"C:\Regles\bon.reg");
        host.Session.LoadPreset(preset, null);

        await page.FilesCheck;
        Assert.Equal("Vérification…", Assert.Single(page.Files).Summary);

        await page.OnActivatedAsync();
        Assert.Equal(LogLevel.Success, page.Files[0].Status);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void FilesAreReadAgainOnRequest() => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs();
        using var host = CreateHost(inputs);
        Files(host).Add(@"C:\Regles\bon.reg");
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        Assert.Equal(LogLevel.Error, page.Files[0].Status);

        inputs.AddText(@"C:\Regles\bon.reg", ValidReg);
        page.RefreshFilesCommand.Execute(null);
        await page.FilesCheck;
        Assert.Equal(LogLevel.Success, page.Files[0].Status);
    });

    [Fact]
    public void FilesNextToThePresetUseThePresetToken() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"D:\Presets\regles\bon.reg", ValidReg));
        host.Session.LoadPreset(new Preset(), @"D:\Presets\poste.ntlike.json");
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\regles\bon.reg");

        page.BrowseRegFilesCommand.Execute(null);
        await page.FilesCheck;

        Assert.Equal([@"{preset}\regles\bon.reg"], Files(host));
        Assert.Equal(LogLevel.Success, page.Files[0].Status);
    });

    [Fact]
    public void FilesCanBeTypedMovedAndRemoved() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        Assert.False(page.MoveFileUpCommand.CanExecute(null));
        Assert.False(page.RemoveFileCommand.CanExecute(null));

        page.RegFiles.NewItem = @"C:\a.reg; C:\b.txt";
        page.RegFiles.AddCommand.Execute(null);
        await page.FilesCheck;
        Assert.Equal([@"C:\a.reg", @"C:\b.txt"], Files(host));
        Assert.Contains(page.Files[1].Messages, m => m.Text.Contains("extension .reg attendue"));

        page.SelectedFile = page.Files[1];
        Assert.False(page.MoveFileDownCommand.CanExecute(null));
        page.MoveFileUpCommand.Execute(null);
        Assert.Equal([@"C:\b.txt", @"C:\a.reg"], Files(host));
        Assert.Equal(["b.txt", "a.reg"], page.Files.Select(f => f.FileName));
        Assert.Equal("b.txt", page.SelectedFile?.FileName);
        Assert.False(page.MoveFileUpCommand.CanExecute(null));
        Assert.True(page.MoveFileDownCommand.CanExecute(null));

        page.RemoveFileCommand.Execute(null);
        Assert.Equal([@"C:\a.reg"], Files(host));
        Assert.Equal("a.reg", page.SelectedFile?.FileName);
        page.RemoveFileCommand.Execute(null);
        Assert.Empty(Files(host));
        Assert.False(page.HasFiles);
        Assert.Null(page.SelectedFile);
    });

    [Fact]
    public void AFileIsConvertedWithoutItsRefusedKeys() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"C:\Regles\x.reg", Header + """
            [HKEY_LOCAL_MACHINE\SYSTEM\ControlSet001\Services\Contoso]
            "Start"=dword:00000004

            [HKEY_USERS\S-1-5-21-1-2-3-1001\Software\Contoso]
            "Site"="Lyon"
            "Etage"="2"

            [HKEY_CLASSES_ROOT\MIME\Database\Content Type\application/x-contoso]
            "Extension"=".cts"
            """));
        Files(host).Add(@"C:\Regles\x.reg");
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "Dernier", 1));
        var page = host.Get<RegistryViewModel>();
        Assert.False(page.ConvertFileCommand.CanExecute(null));
        await page.OnActivatedAsync();
        Assert.True(page.ConvertFileCommand.CanExecute(null));

        host.Dialogs.ConfirmAnswer = false;
        await page.ConvertFileCommand.ExecuteAsync(null);
        Assert.Single(Files(host));
        var question = Assert.Single(host.Dialogs.Messages);
        Assert.Contains("Non reprises (3)", question.Message);
        Assert.Contains("S-1-5-21-1-2-3-1001", question.Message);
        Assert.Contains("application/x-contoso", question.Message);

        host.Dialogs.ConfirmAnswer = true;
        await page.ConvertFileCommand.ExecuteAsync(null);
        Assert.Empty(Files(host));

        // Les fichiers passent avant les opérations : l'ordre d'application est conservé.
        Assert.Equal([@"HKLM\SYSTEM\CurrentControlSet\Services\Contoso", @"HKLM\SOFTWARE\Contoso"], Operations(host).Select(o => o.Key));
        Assert.All(page.Operations, o => Assert.True(o.IsValid, o.Problem));
        Assert.Equal(RegistryViewModel.OperationsTab, page.SelectedTab);
        Assert.Same(page.Operations[0], page.SelectedOperation);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Message.Contains("qui le suivent", StringComparison.Ordinal));
    });

    [Fact]
    public void AFileWhoseOperationsAreAllKeptIsConvertedWithoutAsking() => UiThread.Run(async () =>
    {
        var content = Header + """
            [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]
            "A"="1"
            """;
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"C:\a.reg", content).AddText(@"C:\b.reg", content));
        Files(host).AddRange([@"C:\a.reg", @"C:\b.reg"]);
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        Assert.Equal("a.reg", page.SelectedFile?.FileName);

        await page.ConvertFileCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal([@"C:\b.reg"], Files(host));
        Assert.Single(Operations(host));
    });

    // ----- Opérations personnalisées -----

    [Fact]
    public void AnOperationIsEditedInPlace()
    {
        using var host = CreateHost();
        var page = host.Get<RegistryViewModel>();
        page.AddOperationCommand.Execute(null);
        var operation = page.SelectedOperation!;
        Assert.False(operation.IsValid);
        Assert.NotNull(operation.KeyError);
        Assert.Contains("dont 1 à corriger", page.OperationsSummary);

        operation.Key = @"Ordinateur\HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Contoso\";
        operation.ValueName = "Actif";
        operation.Data = " 0x1f ";
        operation.Comment = " essai ";
        operation.OnlyIfKeyExists = true;

        var written = Assert.Single(Operations(host));
        Assert.Equal(@"HKLM\SOFTWARE\Policies\Contoso", written.Key);
        Assert.Equal(("Actif", RegistryValueType.DWord, "0x1f", "essai", true), (written.Name, written.Type, written.Data, written.Comment, written.OnlyIfKeyExists));
        Assert.True(operation.IsValid, operation.Problem);
        Assert.Equal("REG_DWORD = 31 (0x1f)", operation.Preview.Effect);
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\Policies\Contoso", operation.Preview.DestinationSummary);
        Assert.Equal("1 opération", page.OperationsSummary);
        Assert.True(host.Session.IsDirty);

        // Le texte saisi reste tel quel pendant la frappe, puis prend sa forme courte.
        Assert.StartsWith("Ordinateur", operation.Key);
        operation.NormalizeKey();
        Assert.Equal(@"HKLM\SOFTWARE\Policies\Contoso", operation.Key);

        operation.ValueName = string.Empty;
        operation.Comment = " ";
        Assert.Null(written.Name);
        Assert.Null(written.Comment);
        Assert.Equal(RegistryOperationPreview.DefaultValueName, operation.Preview.ValueName);
    }

    [Fact]
    public void ADataThatLooksSecretIsMaskedInTheListAndReported()
    {
        using var host = CreateHost();
        Operations(host).Add(RegistryOperation.SetString(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "DefaultPassword", "Azerty123"));
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "NotifyPasswordReuse", 1));
        var page = host.Get<RegistryViewModel>();

        var secret = page.Operations[0];
        Assert.DoesNotContain("Azerty123", secret.Preview.Effect);
        Assert.True(secret is { HidesInput: true, ShowsInput: false });
        Assert.Contains("en clair", secret.Remark);
        Assert.Equal(IssueSeverity.Warning, secret.Severity);
        Assert.True(secret.IsValid);
        Assert.Equal("Azerty123", secret.Data);

        // Une option numérique n'est pas un secret, même si son nom y ressemble.
        Assert.Equal("REG_DWORD = 1", page.Operations[1].Preview.Effect);
        Assert.True(page.Operations[1].ShowsInput);
        Assert.Null(page.Operations[1].Remark);

        // Marquée sensible, l'opération n'appelle plus de remarque ; le champ reste masqué quand il est vidé.
        secret.Sensitive = true;
        Assert.True(Operations(host)[0].Sensitive);
        Assert.NotEqual(IssueSeverity.Warning, secret.Severity);
        secret.Sensitive = false;
        secret.Data = string.Empty;
        Assert.Null(secret.Remark);
        Assert.True(secret.HidesInput);
        Assert.Equal(IssueSeverity.Info, secret.Severity);
    }

    [Fact]
    public void AnyValueCanBeMarkedSensitive()
    {
        using var host = CreateHost();
        Operations(host).Add(RegistryOperation.SetString(@"HKLM\SOFTWARE\Contoso", "Licence", "AB-12"));
        var operation = Assert.Single(host.Get<RegistryViewModel>().Operations);
        Assert.Contains("AB-12", operation.Preview.Effect);
        Assert.True(operation.ShowsInput);

        operation.Sensitive = true;

        Assert.DoesNotContain("AB-12", operation.Preview.Effect);
        Assert.True(operation is { HidesInput: true, ShowsInput: false, IsValid: true });
        Assert.True(Operations(host)[0].Sensitive);
        Assert.True(host.Session.IsDirty);

        SetKind(operation, RegistryOperationKind.DeleteValue);
        Assert.False(operation.HidesInput);
    }

    [Theory]
    [InlineData(RegistryValueType.DWord, "4294967295", "4294967295", true)]
    [InlineData(RegistryValueType.DWord, "4294967296", "4294967296", false)]
    [InlineData(RegistryValueType.DWord, "", null, false)]
    [InlineData(RegistryValueType.DWord, "-1", "-1", false)]
    [InlineData(RegistryValueType.DWord, "dword:0000000a", "0x0000000a", true)]
    [InlineData(RegistryValueType.QWord, "0xffffffffffffffff", "0xffffffffffffffff", true)]
    [InlineData(RegistryValueType.QWord, "abc", "abc", false)]
    [InlineData(RegistryValueType.String, " texte ", " texte ", true)]
    [InlineData(RegistryValueType.String, "", null, true)]
    [InlineData(RegistryValueType.ExpandString, @"%SystemRoot%\Web", @"%SystemRoot%\Web", true)]
    [InlineData(RegistryValueType.MultiString, "a\r\nb\r\n", "a\nb", true)]
    [InlineData(RegistryValueType.Binary, "hex:01,ff,\\\r\n  00", "01,ff,00", true)]
    [InlineData(RegistryValueType.Binary, "01 ff", "01ff", true)]
    [InlineData(RegistryValueType.Binary, "0g", "0g", false)]
    [InlineData(RegistryValueType.None, "", null, true)]
    public void DataIsValidatedForEachType(RegistryValueType type, string input, string? written, bool isValid)
    {
        using var host = CreateHost();
        var page = host.Get<RegistryViewModel>();
        page.AddOperationCommand.Execute(null);
        var operation = page.SelectedOperation!;
        operation.Key = @"HKLM\SOFTWARE\Contoso";
        operation.Data = input;
        SetType(operation, type);

        Assert.Equal(type, Operations(host)[0].Type);
        Assert.Equal(written, Operations(host)[0].Data);
        Assert.Equal(input, operation.Data);
        Assert.True(isValid == operation.IsValid, operation.Problem);
        Assert.Equal(isValid, operation.DataError is null);
        Assert.Null(operation.KeyError);
    }

    [Theory]
    [InlineData(@"HKLM\HARDWARE\Domains", "n'existe pas dans une image")]
    [InlineData(@"HKEY_USERS\S-1-5-21-1-2-3-1001\Software", "n'existe pas dans l'image")]
    [InlineData(@"HKXX\Software", "inconnue")]
    [InlineData("", "Clé à indiquer")]
    public void RefusedKeysAreExplainedNextToTheField(string key, string message)
    {
        using var host = CreateHost();
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "Actif", 1));
        var page = host.Get<RegistryViewModel>();
        var operation = Assert.Single(page.Operations);
        Assert.True(operation.IsValid);

        operation.Key = key;
        Assert.Contains(message, operation.KeyError);
        Assert.Null(operation.DataError);
        Assert.Equal(IssueSeverity.Error, operation.Severity);
        Assert.Equal(operation.KeyError, operation.Problem);
    }

    [Fact]
    public void AnExplicitControlSetIsAccepted()
    {
        using var host = CreateHost();
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SYSTEM\ControlSet001\Services\Contoso", "Start", 4));
        var operation = Assert.Single(host.Get<RegistryViewModel>().Operations);

        Assert.True(operation.IsValid);
        Assert.Null(operation.KeyError);
    }

    [Fact]
    public void FieldsFollowTheAction()
    {
        using var host = CreateHost();
        Operations(host).Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Microsoft", Name = "X", Data = "abc" });
        var page = host.Get<RegistryViewModel>();
        var operation = page.Operations[0];
        Assert.True(operation is { HasValueName: true, HasData: true });
        Assert.NotNull(operation.DataError);

        SetKind(operation, RegistryOperationKind.DeleteValue);
        Assert.True(operation is { HasValueName: true, HasData: false, IsValid: true });
        SetKind(operation, RegistryOperationKind.CreateKey);
        Assert.True(operation is { HasValueName: false, HasData: false, IsValid: true });
        SetKind(operation, RegistryOperationKind.DeleteKey);
        Assert.Contains("essentielle", operation.Problem);
        operation.Key = @"HKLM\SOFTWARE\Contoso";
        Assert.True(operation.IsValid);

        // Une liste déroulante recyclée envoie null : aucun effet.
        operation.SelectedKind = null;
        operation.SelectedType = null;
        Assert.Equal(RegistryOperationKind.DeleteKey, Operations(host)[0].Kind);
    }

    [Fact]
    public void OperationsAreAddedDuplicatedMovedAndRemoved()
    {
        using var host = CreateHost();
        var page = host.Get<RegistryViewModel>();
        Assert.False(page.DuplicateOperationCommand.CanExecute(null));
        Assert.False(page.ExportOperationsCommand.CanExecute(null));
        page.AddOperationCommand.Execute(null);
        page.SelectedOperation!.Key = @"HKCU\Software\Contoso";
        page.SelectedOperation.ValueName = "A";
        page.SelectedOperation.Data = "1";

        // La clé de l'opération sélectionnée est reprise : on définit souvent plusieurs valeurs d'une même clé.
        page.AddOperationCommand.Execute(null);
        Assert.Equal(@"HKCU\Software\Contoso", page.SelectedOperation.Key);
        page.SelectedOperation.ValueName = "B";
        page.SelectedOperation.Data = "2";

        page.SelectedOperation = page.Operations[0];
        page.DuplicateOperationCommand.Execute(null);
        Assert.Equal(["A", "A", "B"], Operations(host).Select(o => o.Name));
        page.SelectedOperation!.ValueName = "C";
        Assert.Equal(["A", "C", "B"], Operations(host).Select(o => o.Name));
        Assert.Equal("Opérations (3)", page.OperationsHeader);

        page.MoveOperationDownCommand.Execute(null);
        Assert.Equal(["A", "B", "C"], Operations(host).Select(o => o.Name));
        Assert.Equal(["A", "B", "C"], page.Operations.Select(o => o.ValueName));
        Assert.False(page.MoveOperationDownCommand.CanExecute(null));
        page.MoveOperationUpCommand.Execute(null);
        page.RemoveOperationCommand.Execute(null);
        Assert.Equal(["A", "B"], Operations(host).Select(o => o.Name));
        Assert.Equal("B", page.SelectedOperation?.ValueName);

        host.Dialogs.ConfirmAnswer = false;
        page.ClearOperationsCommand.Execute(null);
        Assert.Equal(2, page.Operations.Count);
        host.Dialogs.ConfirmAnswer = true;
        page.ClearOperationsCommand.Execute(null);
        Assert.Empty(Operations(host));
        Assert.Null(page.SelectedOperation);
        Assert.False(page.HasOperations);
    }

    [Fact]
    public void ThePageFollowsAReplacedPreset()
    {
        using var host = CreateHost();
        Files(host).Add(@"C:\a.reg");
        var page = host.Get<RegistryViewModel>();
        Assert.Single(page.Files);
        page.AddOperationCommand.Execute(null);

        var preset = new Preset();
        preset.Registry.Operations.Add(RegistryOperation.SetString(@"HKLM\SOFTWARE\Contoso", null, "x"));
        host.Session.LoadPreset(preset, null);
        Assert.Empty(page.Files);
        Assert.Equal("x", Assert.Single(page.Operations).Data);
        Assert.Same(page.Operations[0], page.SelectedOperation);
        Assert.False(host.Session.IsDirty);

        page.SelectedOperation!.Data = "y";
        Assert.Equal("y", preset.Registry.Operations[0].Data);
        Assert.True(host.Session.IsDirty);
    }

    // ----- Import et export -----

    [Fact]
    public void ExportThenImportGivesTheSameOperations() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-reg-");
        try
        {
            // Vrais fichiers : l'encodage écrit (UTF-16 avec BOM) est celui que relit l'importation.
            using var host = new TestHost(s =>
            {
                s.AddSingleton<IFileSystem, PhysicalFileSystem>();
                s.AddSingleton<IPlanInputs>(PhysicalPlanInputs.Instance);
            });
            RegistryOperation[] operations =
            [
                RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "Actif", 10),
                RegistryOperation.SetString(@"HKLM\SOFTWARE\Contoso", null, @"C:\Outils ""réseau"""),
                RegistryOperation.SetString(@"HKCU\Software\Contoso", "Dossier", "%TEMP%", RegistryValueType.ExpandString),
                new() { Key = @"HKCU\Software\Contoso", Name = "Sites", Type = RegistryValueType.MultiString, Data = "Lyon\nOrléans" },
                new() { Key = @"HKCU\Software\Contoso", Name = "Grand", Type = RegistryValueType.QWord, Data = "18446744073709551615" },
                new() { Key = @"HKCU\Software\Contoso", Name = "Octets", Type = RegistryValueType.Binary, Data = "01,ff" },
                RegistryOperation.DeleteValue(@"HKCU\Software\Contoso", "Ancien"),
                RegistryOperation.DeleteKey(@"HKLM\SOFTWARE\Contoso\Obsolete"),
                new() { Kind = RegistryOperationKind.CreateKey, Key = @"HKLM\SOFTWARE\Contoso\Vide" },
            ];
            Operations(host).AddRange(operations);
            var page = host.Get<RegistryViewModel>();
            Assert.All(page.Operations, o => Assert.True(o.IsValid, o.Problem));
            var path = Path.Combine(folder.FullName, "export.reg");
            host.Dialogs.FilesToSave.Enqueue(path);

            await page.ExportOperationsCommand.ExecuteAsync(null);

            Assert.Empty(host.Dialogs.Messages);
            Assert.Equal("9 opérations exportées.", page.StatusMessage);
            Assert.Equal([0xFF, 0xFE], File.ReadAllBytes(path)[..2]);

            var before = operations.Select(Describe).ToList();
            host.Session.LoadPreset(new Preset(), null);
            host.Dialogs.FilesToOpen.Enqueue(path);
            await page.ImportOperationsCommand.ExecuteAsync(null);
            Assert.Equal(before, Operations(host).Select(Describe));
            Assert.Empty(host.Dialogs.Messages);
            Assert.Contains("9 opérations importées de « export.reg »", page.StatusMessage);
            Assert.True(host.Session.IsDirty);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static string Describe(RegistryOperation o) => $"{o.Kind} {RegistryOperationPreview.Create(o).Key} {o.Name} {RegistryOperationPreview.Create(o).Effect}";
    });

    [Fact]
    public void APartialImportListsWhatWasLeftOut() => UiThread.Run(async () =>
    {
        using var host = CreateHost(new InMemoryPlanInputs().AddText(@"C:\x.reg", Header + """
            [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]
            "Actif"=dword:00000001
            "Lien"=hex(6):01,00

            [HKEY_LOCAL_MACHINE\HARDWARE\Contoso]
            "Non"="x"
            """));
        var page = host.Get<RegistryViewModel>();
        host.Dialogs.FilesToOpen.Enqueue(@"C:\x.reg");
        await page.ImportOperationsCommand.ExecuteAsync(null);

        Assert.Equal("Actif", Assert.Single(Operations(host)).Name);
        var message = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("warning", message.Kind);
        Assert.Contains("Non reprises (1)", message.Message);
        Assert.Contains("Ligne 5", message.Message);
    });

    [Theory]
    [InlineData("n'importe quoi", "Ligne 1")]
    [InlineData(Header + "[HKEY_LOCAL_MACHINE\\HARDWARE\\X]\r\n\"A\"=\"b\"\r\n", "aucune opération à reprendre")]
    [InlineData(null, "introuvable")]
    public void AnImpossibleImportIsExplained(string? content, string message) => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs();
        if (content is not null)
        {
            inputs.AddText(@"C:\x.reg", content);
        }

        using var host = CreateHost(inputs);
        var page = host.Get<RegistryViewModel>();
        host.Dialogs.FilesToOpen.Enqueue(@"C:\x.reg");
        await page.ImportOperationsCommand.ExecuteAsync(null);

        Assert.Empty(Operations(host));
        Assert.False(host.Session.IsDirty);
        var error = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("error", error.Kind);
        Assert.Contains(message, error.Message);
    });

    [Fact]
    public void CancelledDialogsChangeNothing() => UiThread.Run(async () =>
    {
        using var host = CreateHost();
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "Actif", 1));
        var page = host.Get<RegistryViewModel>();
        await page.ImportOperationsCommand.ExecuteAsync(null);
        await page.ExportOperationsCommand.ExecuteAsync(null);
        page.BrowseRegFilesCommand.Execute(null);

        Assert.Single(Operations(host));
        Assert.Empty(Files(host));
        Assert.False(host.Session.IsDirty);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void ExportWarnsAboutWhatTheFormatCannotExpress() => UiThread.Run(async () =>
    {
        var files = new FakeFileSystem();
        using var host = CreateHost(files: files);
        Operations(host).AddRange(
        [
            new RegistryOperation { Key = @"HKLM\SOFTWARE\Contoso", Name = "Actif", Data = "1", OnlyIfKeyExists = true },
            new RegistryOperation { Key = @"HKLM\SOFTWARE\Contoso", Name = "Faux", Data = "abc" },
        ]);
        var page = host.Get<RegistryViewModel>();
        host.Dialogs.FilesToSave.Enqueue(@"C:\export.reg");
        await page.ExportOperationsCommand.ExecuteAsync(null);

        Assert.Contains("\"Actif\"=dword:00000001", files.Files[@"C:\export.reg"]);
        Assert.DoesNotContain("Faux", files.Files[@"C:\export.reg"]);
        var warning = Assert.Single(host.Dialogs.Messages, m => m.Kind == "warning");
        Assert.Contains("en erreur : 1", warning.Message);
        Assert.Contains("si la clé existe", warning.Message);
    });

    [Fact]
    public void ExportSaysWhenASensitiveValueIsWrittenInClear() => UiThread.Run(async () =>
    {
        var files = new FakeFileSystem();
        using var host = CreateHost(files: files);
        Operations(host).Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Contoso", Name = "Licence", Type = RegistryValueType.String, Data = "AB-12", Sensitive = true });
        var page = host.Get<RegistryViewModel>();
        host.Dialogs.FilesToSave.Enqueue(@"C:\export.reg");
        await page.ExportOperationsCommand.ExecuteAsync(null);

        var warning = Assert.Single(host.Dialogs.Messages);
        Assert.Contains("en clair : 1", warning.Message);
        Assert.DoesNotContain("AB-12", warning.Message);
        Assert.DoesNotContain(host.Get<ActivityLog>().Entries, e => e.Message.Contains("AB-12", StringComparison.Ordinal));
    });

    [Fact]
    public void AFailedExportIsReported() => UiThread.Run(async () =>
    {
        using var host = CreateHost(files: new ReadOnlyFileSystem());
        Operations(host).Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Contoso", "Actif", 1));
        var page = host.Get<RegistryViewModel>();
        host.Dialogs.FilesToSave.Enqueue(@"C:\export.reg");
        await page.ExportOperationsCommand.ExecuteAsync(null);

        Assert.Contains("Accès refusé", Assert.Single(host.Dialogs.Messages, m => m.Kind == "error").Message);
        Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Accès refusé"));
        Assert.False(page.IsBusy);
        Assert.Null(page.StatusMessage);
    });

    /// <summary>Fichiers dont la première lecture attend <see cref="Release"/>.</summary>
    private sealed class HeldInputs(InMemoryPlanInputs files) : IPlanInputs, IDisposable
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();
        private int _readings;

        public Task FirstReading => _started.Task;

        public bool IsAvailable => true;

        public void Release() => _released.Set();

        public string? TryReadText(string path)
        {
            if (Interlocked.Increment(ref _readings) == 1)
            {
                _started.SetResult();
                _released.Wait(TimeSpan.FromMinutes(1));
            }

            return files.TryReadText(path);
        }

        public byte[]? TryReadBytes(string path) => files.TryReadBytes(path);

        public bool FileExists(string path) => files.FileExists(path);

        public bool DirectoryExists(string path) => files.DirectoryExists(path);

        public long? GetFileSize(string path) => files.GetFileSize(path);

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => files.EnumerateFiles(directory, searchPattern, recurse);

        public void Dispose() => _released.Dispose();
    }
}
