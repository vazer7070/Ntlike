using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Shared;

public class StringListEditorTests
{
    [Fact]
    public void AddWritesToThePresetListAndMarksDirty()
    {
        var list = new List<string> { "Microsoft.BingNews*" };
        var changes = 0;
        var editor = new StringListEditorViewModel(() => list, () => changes++, StringListEditorViewModel.ValidatePattern);

        editor.NewItem = "  Microsoft.GetHelp ; microsoft.bingnews* ;Clipchamp.Clipchamp";
        editor.AddCommand.Execute(null);

        Assert.Equal(["Microsoft.BingNews*", "Microsoft.GetHelp", "Clipchamp.Clipchamp"], list);
        Assert.Equal(list, editor.Items);
        Assert.Equal(1, changes);
        Assert.Equal(string.Empty, editor.NewItem);
        Assert.Null(editor.Error);
    }

    [Fact]
    public void InvalidValuesAreRejectedAndKeptForCorrection()
    {
        var list = new List<string>();
        var editor = new StringListEditorViewModel(() => list, () => { }, StringListEditorViewModel.ValidatePattern);

        editor.NewItem = "Valide*;**";
        editor.AddCommand.Execute(null);

        Assert.Equal(["Valide*"], list);
        Assert.NotNull(editor.Error);
        Assert.Contains("**", editor.Error);
        Assert.Equal("**", editor.NewItem);
        Assert.False(editor.AddCommand.CanExecute(null) && string.IsNullOrWhiteSpace(editor.NewItem));
    }

    [Fact]
    public void RemoveClearAndReloadFollowThePreset()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx.AddRange(["A", "B", "C"]);
        var editor = new StringListEditorViewModel(() => preset.Components.RemoveAppx, () => { });

        editor.RemoveCommand.Execute("b");
        Assert.Equal(["A", "C"], preset.Components.RemoveAppx);

        preset = new Preset();
        preset.Components.RemoveAppx.Add("Z");
        editor.Reload();
        Assert.Equal(["Z"], editor.Items);

        editor.ClearCommand.Execute(null);
        Assert.Empty(preset.Components.RemoveAppx);
        Assert.Equal(0, editor.Count);
    }

    [Fact]
    public void AddCommandIsDisabledForBlankInput()
    {
        var editor = new StringListEditorViewModel(() => [], () => { });
        Assert.False(editor.AddCommand.CanExecute(null));
        editor.NewItem = "x";
        Assert.True(editor.AddCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("Microsoft.*", true)]
    [InlineData("*", false)]
    [InlineData("?*", false)]
    [InlineData("a\"b", false)]
    public void PatternValidation(string value, bool valid) =>
        Assert.Equal(valid, StringListEditorViewModel.ValidatePattern(value) is null);
}

public class PathListEditorTests
{
    [Fact]
    public void BrowseAddsFilesAndFoldersAndStripsQuotes()
    {
        var dialogs = new FakeDialogService();
        var list = new List<string>();
        var editor = new PathListEditorViewModel(() => list, () => { }, dialogs);

        dialogs.FilesToOpen.Enqueue(@"D:\Pilotes\net.inf");
        editor.BrowseFilesCommand.Execute(null);
        dialogs.FoldersToOpen.Enqueue(@"D:\Pilotes\Dell");
        editor.BrowseFolderCommand.Execute(null);
        editor.NewItem = "\"{preset}\\Pilotes\\HP\"";
        editor.AddCommand.Execute(null);
        editor.NewItem = @"C:\a|b";
        editor.AddCommand.Execute(null);

        Assert.Equal([@"D:\Pilotes\net.inf", @"D:\Pilotes\Dell", @"{preset}\Pilotes\HP"], list);
        Assert.NotNull(editor.Error);
    }

    [Fact]
    public void BrowseIsIgnoredWhenNotAllowed()
    {
        var dialogs = new FakeDialogService();
        var list = new List<string>();
        var editor = new PathListEditorViewModel(() => list, () => { }, dialogs) { AllowFolders = false };
        dialogs.FoldersToOpen.Enqueue(@"D:\x");
        editor.BrowseFolderCommand.Execute(null);
        Assert.Empty(list);
    }
}

public class ChecklistTests
{
    private static List<ChecklistItem> Items() =>
    [
        new("privacy.disable-telemetry", "Désactiver la télémétrie") { Category = "Confidentialité", Description = "Réduit les données envoyées." },
        new("shell.show-file-extensions", "Afficher les extensions") { Category = "Explorateur" },
        new("security.disable-uac", "Désactiver le contrôle de compte") { Category = "Sécurité", Risk = RiskLevel.Dangerous },
        new("ai.disable-recall", "Désactiver Recall") { Category = "IA", IsAvailable = false, StatusNote = "Build non concernée" },
    ];

    [Fact]
    public void FiltersBySearchIgnoringCaseAndAccentsAndByCategory()
    {
        var list = new ChecklistViewModel();
        list.SetItems(Items());

        Assert.Equal(4, list.VisibleCount);
        Assert.Equal(5, list.Categories.Count);
        Assert.True(list.HasCategories);

        list.SearchText = "TELEMETRIE";
        Assert.Equal(["privacy.disable-telemetry"], list.Items.Select(i => i.Id));

        list.SearchText = "désactiver contrôle";
        Assert.Equal(["security.disable-uac"], list.Items.Select(i => i.Id));

        list.SearchText = string.Empty;
        list.SelectedCategory = "Explorateur";
        Assert.Equal(["shell.show-file-extensions"], list.Items.Select(i => i.Id));

        list.ClearFiltersCommand.Execute(null);
        list.HideUnavailable = true;
        Assert.Equal(3, list.VisibleCount);
        Assert.Contains("affiché", list.Summary);
    }

    [Fact]
    public void SetCheckedRaisesNoEventButUserChangesDo()
    {
        var list = new ChecklistViewModel();
        list.SetItems(Items());
        var events = new List<(string, bool)>();
        list.ItemChanged += (_, e) => events.Add((e.Item.Id, e.IsChecked));

        list.SetChecked(i => i.Id == "shell.show-file-extensions");
        Assert.Empty(events);
        Assert.Equal(1, list.CheckedCount);

        list.Find("PRIVACY.DISABLE-TELEMETRY")!.IsChecked = true;
        Assert.Equal([("privacy.disable-telemetry", true)], events);

        list.ShowCheckedOnly = true;
        Assert.Equal(2, list.VisibleCount);
    }

    [Fact]
    public void RiskyItemsNeedConfirmation()
    {
        var answers = new Queue<bool>([false, true]);
        var asked = new List<int>();
        var list = new ChecklistViewModel(items =>
        {
            asked.Add(items.Count);
            return answers.Dequeue();
        });
        list.SetItems(Items());
        var events = 0;
        list.ItemChanged += (_, _) => events++;

        var uac = list.Find("security.disable-uac")!;
        uac.IsChecked = true;
        Assert.False(uac.IsChecked);
        Assert.Equal(0, events);

        uac.IsChecked = true;
        Assert.True(uac.IsChecked);
        Assert.Equal(1, events);
        Assert.Equal([1, 1], asked);
    }

    [Fact]
    public void CheckVisibleSkipsUnavailableAndDeclinedRiskyItems()
    {
        var list = new ChecklistViewModel(_ => false);
        list.SetItems(Items());
        var changed = new List<string>();
        list.ItemChanged += (_, e) => changed.Add(e.Item.Id);

        list.CheckVisibleCommand.Execute(null);

        Assert.Equal(["privacy.disable-telemetry", "shell.show-file-extensions"], changed);
        Assert.False(list.Find("security.disable-uac")!.IsChecked);
        Assert.False(list.Find("ai.disable-recall")!.IsChecked);

        list.UncheckVisibleCommand.Execute(null);
        Assert.Equal(0, list.CheckedCount);
    }

    [Fact]
    public void SetItemsKeepsAValidCategorySelection()
    {
        var list = new ChecklistViewModel();
        list.SetItems(Items());
        list.SelectedCategory = "IA";
        list.SetItems(Items().Take(2));
        Assert.Equal(ChecklistViewModel.AllCategories, list.SelectedCategory);
        Assert.Equal(2, list.VisibleCount);
    }

    [Theory]
    [InlineData("Paramètres Œuvre", "parametres oeuvre")]
    [InlineData("ÉLÉMENT\tçà", "element ca")]
    public void FoldRemovesCaseAndAccents(string input, string expected) =>
        Assert.Equal(expected, ChecklistViewModel.Fold(input));
}

public class ImageTargetsTests
{
    [Fact]
    public void TogglesFlagsOnTheUnderlyingItem()
    {
        var update = new UpdatePackage { Path = "kb.msu", Targets = ImageTargets.Install };
        var dirty = 0;
        var targets = new ImageTargetsViewModel(() => update.Targets, v => update.Targets = v, () => dirty++);

        targets.WinRE = true;
        targets.BootSetup = true;
        targets.Install = false;
        targets.Install = false;

        Assert.Equal(ImageTargets.WinRE | ImageTargets.BootSetup, update.Targets);
        Assert.Equal(3, dirty);
        Assert.Equal("WinRE, Installation de Windows (boot.wim 2)", targets.Summary);

        targets.WinRE = false;
        targets.BootSetup = false;
        Assert.True(targets.IsEmpty);
        Assert.Equal("Aucune image", targets.Summary);
    }
}

public class ChoicesTests
{
    [Fact]
    public void ForEnumUsesLabelsAndExclusions()
    {
        var choices = Choices.ForEnum<ImageTargets>(v => v == ImageTargets.Install ? "Installation" : null, ImageTargets.None, ImageTargets.All, ImageTargets.Boot);
        Assert.Equal(4, choices.Count);
        Assert.Equal("Installation", choices[0].Label);
        Assert.Equal("WinRE", choices[1].Label);
        Assert.Equal("Installation", choices[0].ToString());
    }
}

public class ImageStatusTests
{
    [Fact]
    public void DescribesMountStateAndNavigatesToSourceByName()
    {
        using var host = new TestHost();
        var session = host.Session;
        var status = new ImageStatusViewModel(session, host.Messenger) { NotMountedText = "Rien de monté." };
        var raised = new List<string?>();
        status.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.False(status.IsMounted);
        Assert.Equal("Rien de monté.", status.Description);
        Assert.Equal("Aucune image montée", new ImageStatusViewModel(session, host.Messenger).Description);

        session.Mounted = new MountedImageState(@"C:\NTLike\Media\sources\install.wim", 6, @"C:\NTLike\Mount\Install", true,
            new Ntlike.Core.Imaging.WimImageInfo { Index = 6, Name = "Windows 11 Pro", Build = 26100 });

        Assert.True(status.IsMounted);
        Assert.Equal(@"Édition montée : Windows 11 Pro, build 26100 (C:\NTLike\Mount\Install) — lecture seule", status.Description);
        Assert.Contains(nameof(ImageStatusViewModel.Description), raised);

        NavigateToPageNamedRequest? received = null;
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => received = m);
        status.GoToSourceCommand.Execute(null);
        Assert.Equal(ImageStatusViewModel.SourcePageTypeName, received?.PageTypeName);
    }
}
