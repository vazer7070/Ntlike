using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using CommunityToolkit.Mvvm.Messaging;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class OutputViewModelTests
{
    [Fact]
    public void Page_HasItsPlaceInTheNavigation()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();

        Assert.Equal(("Sortie", NavGroup.Finish, 30), (page.Title, page.Group, page.Order));
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void EveryOption_IsWrittenToThePreset()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        var output = host.Session.Preset.Output;

        Check(() => page.RebuildImage = false, () => !output.RebuildImage);
        Check(() => page.Compression = CompressionKind.Fast, () => output.Compression == CompressionKind.Fast);
        Check(() => page.RemoveOtherEditions = true, () => output.RemoveOtherEditions);
        Check(() => page.SplitImage = true, () => output.SplitImage);
        Check(() => page.SplitSizeText = "2000", () => output.SplitSizeMb == 2000);
        Check(() => page.CreateIso = true, () => output.CreateIso);
        Check(() => page.IsoPath = @"{output}\poste.iso", () => output.IsoPath == @"{output}\poste.iso");
        Check(() => page.IsoLabel = "POSTE", () => output.IsoLabel == "POSTE");
        Check(() => page.IsoBootMode = IsoBootMode.UefiOnly, () => output.IsoBootMode == IsoBootMode.UefiOnly);
        Check(() => page.IsoBootCertificate = IsoBootCertificate.Pca2011, () => output.IsoBootCertificate == IsoBootCertificate.Pca2011);
        Check(() => page.IsoNoPrompt = true, () => output.IsoNoPrompt);
        Check(() => page.CreateDisk = true, () => output.VirtualDisk.Enabled);
        Check(() => page.DiskPath = @"D:\VM\poste.vhdx", () => output.VirtualDisk.Path == @"D:\VM\poste.vhdx");
        Check(() => page.DiskSizeText = "127", () => output.VirtualDisk.SizeGb == 127);
        Check(() => page.IsDiskFixedSize = true, () => output.VirtualDisk.FixedSize);
        Check(() => page.DiskEditionText = "3", () => output.VirtualDisk.EditionIndex == 3);
        Check(() => page.DiskRecoveryPartition = false, () => !output.VirtualDisk.RecoveryPartition);

        // Effacer le chemin rend le chemin par défaut.
        page.IsoPath = "  ";
        Assert.Null(output.IsoPath);
        page.DiskPath = "";
        Assert.Null(output.VirtualDisk.Path);

        void Check(Action change, Func<bool> written)
        {
            host.Session.IsDirty = false;
            change();
            Assert.True(written());
            Assert.True(host.Session.IsDirty);

            // La même valeur ne modifie rien.
            host.Session.IsDirty = false;
            change();
            Assert.False(host.Session.IsDirty);
        }
    }

    [Fact]
    public void Typing_DoesNotRaiseTheFieldsThatAreBeingEdited()
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();
        var raised = new List<string?>();
        page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var row = page.Editions[0];

        page.IsoLabel = "POSTE";
        row.NewName = "Poste ";

        // Une notification globale réécrirait chaque champ et déplacerait le curseur ; les lignes sont conservées.
        Assert.DoesNotContain(string.Empty, raised);
        Assert.DoesNotContain(nameof(page.IsoPath), raised);
        Assert.Same(row, page.Editions[0]);
        Assert.Equal("Poste ", row.NewName);
    }

    [Fact]
    public void PresetReplaced_ReloadsEverything()
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();
        page.Editions[1].NewName = "Ancien nom";

        var preset = new Preset { Name = "Atelier" };
        preset.Output.Renames.Add(new EditionRename { Index = 2, Name = "Poste atelier" });
        preset.Output.SplitSizeMb = 1200;
        preset.Output.Compression = CompressionKind.Fast;
        preset.Output.CreateIso = true;
        host.Session.LoadPreset(preset, null);

        Assert.Equal("Poste atelier", page.Editions[1].NewName);
        Assert.Equal("1200", page.SplitSizeText);
        Assert.Equal(CompressionKind.Fast, page.Compression);
        Assert.Equal(@"{output}\Atelier.iso", page.DefaultIsoPath);
        Assert.EndsWith("Atelier.iso", page.ResolvedIsoPath, StringComparison.Ordinal);
        Assert.False(host.Session.IsDirty);

        page.IsoLabel = "ATELIER";
        Assert.Equal("ATELIER", preset.Output.IsoLabel);
    }

    [Fact]
    public void Editions_ComeFromTheSource_AndAreRenamed()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        Assert.Empty(page.Editions);
        Assert.False(page.HasSourceEditions);

        host.OpenSource(selected: 2);

        Assert.True(page.HasSourceEditions);
        Assert.Equal([1, 2, 3], page.Editions.Select(e => e.Index));
        Assert.All(page.Editions, e => Assert.False(e.CanRemove));

        var row = page.Editions[1];
        Assert.Equal("Windows 11 Professionnel", row.CurrentName);
        Assert.Null(row.CurrentDescription);
        row.NewName = "Poste standard";
        row.NewDescription = "Service informatique";

        var rename = Assert.Single(host.Session.Preset.Output.Renames);
        Assert.Equal((2, "Poste standard", "Service informatique"), (rename.Index, rename.Name, rename.Description));
        Assert.True(host.Session.IsDirty);

        // Sans nom ni description, le renommage disparaît du preset.
        row.NewName = "";
        Assert.Equal((null, "Service informatique"), (rename.Name, rename.Description));
        row.NewDescription = " ";
        Assert.Empty(host.Session.Preset.Output.Renames);
    }

    [Fact]
    public void DuplicateRename_IsReported_ThenFixedByTheFirstEdit()
    {
        using var host = new FinishHost();
        host.Session.Preset.Output.Renames.AddRange(
        [
            new EditionRename { Index = 2, Name = "Premier" },
            new EditionRename { Index = 2, Name = "Second" },
        ]);
        host.OpenSource();
        var page = host.Get<OutputViewModel>();

        Assert.Contains(page.EditionIssues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal("Second", page.Editions[1].NewName);

        page.Editions[1].NewName = "Troisième";

        Assert.Equal("Troisième", Assert.Single(host.Session.Preset.Output.Renames).Name);
        Assert.Empty(page.EditionIssues);
    }

    [Fact]
    public void RenameOfAMissingEdition_IsShown_AndCanBeRemoved()
    {
        using var host = new FinishHost();
        host.Session.Preset.Output.Renames.Add(new EditionRename { Index = 9, Name = "Fantôme" });
        host.OpenSource();
        var page = host.Get<OutputViewModel>();

        var row = page.Editions[^1];
        Assert.True(row.IsMissing);
        Assert.True(row.CanRemove);
        Assert.Equal("Absente de la source", row.ResultText);
        Assert.Contains(page.EditionIssues, i => i.Message.Contains('9'));

        page.RemoveRenameCommand.Execute(row);

        Assert.Empty(host.Session.Preset.Output.Renames);
        Assert.DoesNotContain(row, page.Editions);
        Assert.Empty(page.EditionIssues);
    }

    [Fact]
    public void WithoutSource_AnEditionIsRenamedByItsNumber()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        Assert.False(page.AddRenameCommand.CanExecute(null));

        page.NewRenameIndex = "0";
        Assert.False(page.AddRenameCommand.CanExecute(null));
        page.NewRenameIndex = "6";
        page.AddRenameCommand.Execute(null);
        page.NewRenameIndex = "6";
        Assert.False(page.AddRenameCommand.CanExecute(null));
        page.NewRenameIndex = "1";
        page.AddRenameCommand.Execute(null);

        Assert.Equal([1, 6], page.Editions.Select(e => e.Index));
        Assert.Empty(host.Session.Preset.Output.Renames);
        page.Editions[1].NewName = "Poste";
        Assert.Equal(6, Assert.Single(host.Session.Preset.Output.Renames).Index);
        Assert.False(page.Editions[1].IsMissing);
    }

    [Fact]
    public void RemovingEditions_ShowsTheNewNumbers()
    {
        using var host = new FinishHost();
        host.OpenSource(selected: [2, 3]);
        var page = host.Get<OutputViewModel>();
        Assert.Equal(["N° 1", "N° 2", "N° 3"], page.Editions.Select(e => e.ResultText));

        page.RemoveOtherEditions = true;

        Assert.Equal(["Supprimée", "N° 1", "N° 2"], page.Editions.Select(e => e.ResultText));
        Assert.Equal([true, false, false], page.Editions.Select(e => e.IsRemoved));

        // Le choix des éditions traitées (page « Source ») met la page à jour.
        host.Session.SelectedIndexes.Add(1);
        Assert.All(page.Editions, e => Assert.False(e.IsRemoved));
    }

    [Fact]
    public void ImpossibleCombinations_AreReportedWhileEditing()
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();
        Assert.Empty(page.ImageIssues);

        page.Compression = CompressionKind.Recovery;
        Assert.Empty(page.ImageIssues);
        Assert.EndsWith("install.esd", page.FinalImagePath, StringComparison.Ordinal);

        page.SplitImage = true;
        Assert.Equal(IssueSeverity.Error, Assert.Single(page.ImageIssues).Severity);

        page.Compression = CompressionKind.Maximum;
        Assert.Empty(page.ImageIssues);
        Assert.EndsWith("install.swm", page.FinalImagePath, StringComparison.Ordinal);

        // Trop gros pour FAT32, mais accepté : le support peut être NTFS ou réseau.
        page.SplitSizeText = "5000";
        Assert.Equal(IssueSeverity.Warning, Assert.Single(page.ImageIssues).Severity);

        // WDS n'importe pas les fichiers .esd : l'édition est exportée à part, rien à corriger ici.
        page.SplitImage = false;
        host.Session.Preset.Deployment.Wds.Enabled = true;
        page.Compression = CompressionKind.Recovery;
        Assert.Empty(page.ImageIssues);
    }

    [Theory]
    [InlineData("")]
    [InlineData("grand")]
    [InlineData("-5")]
    [InlineData("38,5")]
    public void InvalidSplitSize_IsNotWritten(string text)
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        page.SplitImage = true;

        page.SplitSizeText = text;
        Assert.True(page.HasInvalidSplitSize);
        Assert.Equal(text, page.SplitSizeText);
        Assert.Equal(3800, host.Session.Preset.Output.SplitSizeMb);

        page.SplitSizeText = " 3500 ";
        Assert.False(page.HasInvalidSplitSize);
        Assert.Equal(3500, host.Session.Preset.Output.SplitSizeMb);
    }

    [Fact]
    public void ImageFileSource_IsModifiedInPlace_AndCannotBecomeAnIso()
    {
        using var host = new FinishHost();
        host.OpenSource(@"D:\Images\install.wim");
        var page = host.Get<OutputViewModel>();
        page.CreateIso = true;

        Assert.Contains(page.IsoIssues, i => i.Severity == IssueSeverity.Warning && i.Path == "output.createIso");
        Assert.True(page.ReplacesSource);
    }

    [Fact]
    public void Label_IsCheckedNearItsField()
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();

        // L'exécution ne crée pas d'ISO : l'étiquette sert encore à l'ISO créée à partir d'un dossier.
        page.IsoLabel = new string('A', 33);
        Assert.NotNull(page.IsoLabelError);
        Assert.Empty(page.IsoLabelIssues);

        page.CreateIso = true;
        Assert.Null(page.IsoLabelError);
        Assert.Contains(page.IsoLabelIssues, i => i.Code == "NTL-ISO-102");

        // Sans l'ADK, Windows (IMAPI2) limite l'étiquette à 15 caractères.
        page.IsoLabel = "POSTE_STANDARD_2026";
        Assert.Equal("POSTE_STANDARD", page.EffectiveIsoLabel);
        page.IsoLabel = "POSTE";
        Assert.Null(page.EffectiveIsoLabel);
        Assert.Empty(page.IsoLabelIssues);
    }

    [Fact]
    public void IsoPath_ShowsTheFile_OrTheReason()
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();
        page.CreateIso = true;
        Assert.Equal(host.Get<BuildService>().Layout.OutputDirectory + @"\Nouveau preset.iso", page.ResolvedIsoPath);
        Assert.Null(page.IsoPathError);

        page.IsoPath = @"{mount}\poste.iso";
        Assert.Null(page.ResolvedIsoPath);
        Assert.True(page.IsoPathError is not null || page.IsoPathIssues.Any(i => i.Severity == IssueSeverity.Error));
        Assert.False(page.IsoPathError is not null && page.IsoPathIssues.Any(i => i.Severity == IssueSeverity.Error));

        page.IsoPath = "poste.iso";
        Assert.True(page.IsoPathError is not null || page.IsoPathIssues.Count > 0);
    }

    [Fact]
    public void Browse_KeepsThePresetPortable()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        page.CreateIso = true;

        host.Dialogs.FilesToSave.Enqueue(page.OutputDirectory + @"\Atelier\poste.iso");
        page.BrowseIsoPathCommand.Execute(null);
        Assert.Equal(@"{output}\Atelier\poste.iso", page.IsoPath);

        host.Dialogs.FilesToSave.Enqueue(@"E:\ISO\poste.iso");
        page.BrowseIsoPathCommand.Execute(null);
        Assert.Equal(@"E:\ISO\poste.iso", page.IsoPath);

        // Annuler ne change rien.
        page.BrowseIsoPathCommand.Execute(null);
        Assert.Equal(@"E:\ISO\poste.iso", page.IsoPath);

        host.Dialogs.FilesToSave.Enqueue(page.OutputDirectory + @"\poste.vhdx");
        page.BrowseDiskPathCommand.Execute(null);
        Assert.Equal(@"{output}\poste.vhdx", page.DiskPath);
    }

    [Fact]
    public void OutputDirectory_IsCreatedAndOpened()
    {
        using var host = new FinishHost();
        host.Space.FreeBytes = 50L * 1024 * 1024 * 1024;
        var page = host.Get<OutputViewModel>();
        Assert.Equal(host.Get<BuildService>().Layout.OutputDirectory, page.OutputDirectory);
        Assert.Equal("50,0 Go libres", page.FreeSpaceText);

        // Créé s'il n'existe pas encore.
        page.OpenOutputDirectoryCommand.Execute(null);
        Assert.True(host.Files.DirectoryExists(page.OutputDirectory));
        Assert.Equal(["dossier " + page.OutputDirectory], host.Shell.Opened);

        host.Shell.Error = "Accès refusé.";
        page.OpenOutputDirectoryCommand.Execute(null);
        Assert.Equal(("error", "Accès refusé."), (host.Dialogs.Messages[^1].Kind, host.Dialogs.Messages[^1].Message));
    }

    [Fact]
    public void IsoFromAFolder_IsBuiltAndFollowedOnTheApplyPage() => UiThread.Run(async () =>
    {
        using var host = new FinishHost();
        host.Files.Directories.Add(@"D:\Support");
        var page = host.Get<OutputViewModel>();
        var pages = new List<string>();
        host.Host.Messenger.Register<List<string>, NavigateToPageNamedRequest>(pages, static (list, m) => list.Add(m.PageTypeName));
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Support");
        host.Dialogs.FilesToSave.Enqueue(@"E:\ISO\support.iso");
        host.Dialogs.ConfirmAnswer = true;

        await page.CreateIsoFromFolderCommand.ExecuteAsync(null);

        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.Equal(["ApplyViewModel"], pages);
        var run = host.Get<PlanRunService>().Current!;
        Assert.Equal(@"E:\ISO\support.iso", Assert.Single(run.Options.Artifacts).Path);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void IsoFromAFolder_StopsWithoutRights_WithoutAnswer_OrWithAnError() => UiThread.Run(async () =>
    {
        using var host = new FinishHost();
        host.Environment.IsElevated = false;
        var page = host.Get<OutputViewModel>();
        await page.CreateIsoFromFolderCommand.ExecuteAsync(null);
        Assert.Equal("warning", Assert.Single(host.Dialogs.Messages).Kind);

        // Dossier non choisi, puis fichier non choisi.
        host.Environment.IsElevated = true;
        host.Dialogs.Messages.Clear();
        await page.CreateIsoFromFolderCommand.ExecuteAsync(null);
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Support");
        await page.CreateIsoFromFolderCommand.ExecuteAsync(null);
        Assert.Empty(host.Dialogs.Messages);

        // L'ISO serait écrite dans le dossier qu'elle contient.
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Support");
        host.Dialogs.FilesToSave.Enqueue(@"D:\Support\support.iso");
        host.Dialogs.ConfirmAnswer = false;
        await page.CreateIsoFromFolderCommand.ExecuteAsync(null);
        Assert.Equal("confirm", Assert.Single(host.Dialogs.Messages).Kind);

        Assert.Null(host.Get<PlanRunService>().Current);
        Assert.Empty(host.Runner.Commands);
    });

    [Fact]
    public void Activation_FollowsChangesMadeOnOtherPages() => UiThread.Run(async () =>
    {
        using var host = new FinishHost();
        host.OpenSource();
        var page = host.Get<OutputViewModel>();
        host.Session.Preset.Name = "Salle 12";
        host.Session.Settings.WorkspaceRoot = @"E:\Atelier";

        await page.OnActivatedAsync();

        Assert.Equal(@"{output}\Salle 12.iso", page.DefaultIsoPath);
        Assert.Equal(@"E:\Atelier\Output", page.OutputDirectory);
    });

    [Fact]
    public void VirtualDisk_ProposesTheEditionsOfTheFinalImage()
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();
        Assert.Equal(["Première"], page.DiskEditions);
        Assert.Equal("Première", page.DiskEditionText);
        Assert.Equal(@"{output}\Nouveau preset.vhdx", page.DefaultDiskPath);

        // Sans source, un numéro suffit.
        page.DiskEditionText = "2";
        Assert.Equal(2, host.Session.Preset.Output.VirtualDisk.EditionIndex);

        host.OpenSource(selected: [2, 3]);
        page.RemoveOtherEditions = true;
        page.Editions[1].NewName = "Poste";
        Assert.Equal(["Première", "1 · Poste", "2 · Windows 11 Éducation"], page.DiskEditions);

        page.DiskEditionText = page.DiskEditions[1];
        Assert.Equal(1, host.Session.Preset.Output.VirtualDisk.EditionIndex);
        page.DiskEditionText = "Première";
        Assert.Null(host.Session.Preset.Output.VirtualDisk.EditionIndex);
        page.DiskEditionText = "Pro";
        Assert.True(page.HasInvalidDiskEdition);
        Assert.Null(host.Session.Preset.Output.VirtualDisk.EditionIndex);

        host.Session.LoadPreset(new Preset { Output = { VirtualDisk = { EditionIndex = 2, SizeGb = 30 } } }, null);
        Assert.StartsWith("2 · ", page.DiskEditionText, StringComparison.Ordinal);
        Assert.Equal("30", page.DiskSizeText);
        Assert.False(host.Session.IsDirty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("grand")]
    [InlineData("65537")]
    public void InvalidDiskSize_IsNotWritten(string text)
    {
        using var host = new FinishHost();
        var page = host.Get<OutputViewModel>();

        page.DiskSizeText = text;

        Assert.True(page.HasInvalidDiskSize);
        Assert.Equal(64, host.Session.Preset.Output.VirtualDisk.SizeGb);
    }
}
