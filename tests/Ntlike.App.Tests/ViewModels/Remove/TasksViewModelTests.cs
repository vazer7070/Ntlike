using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Remove;

public class TasksViewModelTests
{
    private const string Experience = @"\Microsoft\Windows\Application Experience";

    private static RemoveTestImage CreateImage()
    {
        var image = new RemoveTestImage();
        image.Inventory.Tasks.AddRange(
        [
            new ImageTaskInfo(Experience + @"\MareBackup") { Action = "compattelrunner.exe" },
            new ImageTaskInfo(Experience + @"\StartupAppTask") { Description = "Analyse les entrées de démarrage" },
            new ImageTaskInfo(@"\Microsoft\Windows\Maps\MapsUpdateTask") { Enabled = false },
            new ImageTaskInfo(@"\Microsoft\XblGameSave\XblGameSaveTask"),
            new ImageTaskInfo(@"\Contoso"),
        ]);
        return image;
    }

    private static async Task<TasksViewModel> OpenAsync(RemoveTestImage image)
    {
        var page = image.Host.Get<TasksViewModel>();
        await page.OnActivatedAsync();
        return page;
    }

    private static TaskRow Row(TasksViewModel page, string path) => page.AllRows.Single(r => r.Path == path);

    [Fact]
    public void Les_taches_de_l_image_forment_une_arborescence() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.CollapseAllCommand.Execute(null);
        Assert.Equal(["Microsoft", "Contoso"], page.Rows.Select(r => r.Name));
        Assert.Equal(["Active"], page.Rows.Where(r => !r.IsFolder).Select(r => r.Status));

        page.ExpandAllCommand.Execute(null);
        Assert.Equal(
            ["Microsoft", "Windows", "Application Experience", "MareBackup", "StartupAppTask", "Maps", "MapsUpdateTask", "XblGameSave", "XblGameSaveTask", "Contoso"],
            page.Rows.Select(r => r.Name));
        Assert.Equal([0, 1, 2, 3, 3, 2, 3, 1, 2, 0], page.Rows.Select(r => r.Level));
        Assert.Equal("Désactivée", Row(page, @"\Microsoft\Windows\Maps\MapsUpdateTask").Status);
    });

    [Fact]
    public void Un_dossier_qui_n_en_contient_qu_un_autre_est_reuni_avec_lui()
    {
        using var image = new RemoveTestImage(mounted: false);
        var page = image.Host.Get<TasksViewModel>();
        Assert.Contains(page.AllRows, r => r is { IsFolder: true, Name: @"Feedback\Siuf", Path: @"\Microsoft\Windows\Feedback\Siuf" });
        Assert.All(page.AllRows, r => Assert.Null(r.Status));
    }

    [Fact]
    public void Retirer_un_dossier_puis_garder_une_tache() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var components = image.Session.Preset.Components;
        var folder = Row(page, Experience);
        var task = Row(page, Experience + @"\StartupAppTask");

        task.IsRemoved = true;
        Assert.Equal([task.Path], components.RemoveTasks);
        Assert.Null(folder.IsRemoved);
        folder.IsRemoved = true;
        Assert.Equal([Experience + @"\*"], components.RemoveTasks);
        Assert.True(task.IsRemoved);
        Assert.Equal(Experience + @"\*", task.Choice);
        Assert.Equal("2 tâches retirées, 0 désactivée", page.Summary);

        task.IsRemoved = false;
        Assert.Equal([Experience + @"\*", "!" + task.Path], components.RemoveTasks);
        Assert.Equal("Conservée", task.Choice);
        Assert.True(image.Session.IsDirty);

        page.Selection = [folder, task];
        page.RestoreCommand.Execute(null);
        Assert.Empty(components.RemoveTasks);
    });

    [Fact]
    public void Desactiver_et_conserver_ecrivent_dans_leurs_listes() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var components = image.Session.Preset.Components;
        var backup = Row(page, Experience + @"\MareBackup");
        var contoso = Row(page, @"\Contoso");
        page.Selection = [backup, contoso];
        page.DisableCommand.Execute(null);
        Assert.Equal([backup.Path, contoso.Path], components.DisableTasks);
        Assert.True(backup.IsDisabled);
        Assert.Equal("0 tâche retirée, 2 désactivées", page.Summary);

        components.DisableTasks.Clear();
        components.DisableTasks.Add("*");
        await page.OnActivatedAsync();
        page.Selection = [contoso];
        page.KeepCommand.Execute(null);
        Assert.Equal(["*", @"!\Contoso"], components.DisableTasks);
        Assert.Equal([@"!\Contoso"], components.RemoveTasks);
        Assert.True(contoso.IsKept);

        page.RestoreCommand.Execute(null);
        Assert.Empty(components.RemoveTasks);
    });

    [Fact]
    public void Activer_leve_ce_qui_retire_ou_desactive() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var components = image.Session.Preset.Components;
        components.DisableTasks.Add("*");
        var maps = Row(page, @"\Microsoft\Windows\Maps\MapsUpdateTask");
        maps.IsRemoved = true;
        page.Selection = [maps];
        page.EnableCommand.Execute(null);
        Assert.Equal([maps.Path], components.EnableTasks);
        Assert.Empty(components.RemoveTasks);
        Assert.Equal("Activée", maps.Choice);
        Assert.False(maps.IsDisabled);
        Assert.Equal("0 tâche retirée, 4 désactivées, 1 activée", page.Summary);
        page.Filter = TaskFilter.Different;
        Assert.Contains(maps, page.Rows);

        page.DisableCommand.Execute(null);
        Assert.Empty(components.EnableTasks);
        Assert.True(maps.IsDisabled);

        page.EnableCommand.Execute(null);
        page.RestoreCommand.Execute(null);
        Assert.Empty(components.EnableTasks);
    });

    [Fact]
    public void Un_ensemble_retire_ses_taches() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Session.Preset.Components.RemoveBundles.Add("xbox");
        var page = await OpenAsync(image);
        var row = Row(page, @"\Microsoft\XblGameSave\XblGameSaveTask");
        Assert.Equal("Xbox et jeux", row.Choice);
        page.Selection = [row];
        page.ToggleSelectionCommand.Execute(null);
        Assert.Equal(["!" + row.Path], image.Session.Preset.Components.RemoveTasks);
    });

    [Fact]
    public void La_recherche_et_les_filtres_gardent_les_dossiers_utiles() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.CollapseAllCommand.Execute(null);
        page.SearchText = "DEMARRAGE";
        Assert.Equal(["Microsoft", "Windows", "Application Experience", "StartupAppTask"], page.Rows.Select(r => r.Name));

        page.SearchText = string.Empty;
        page.Filter = TaskFilter.Active;
        Assert.DoesNotContain(page.Rows, r => r.Name is "MapsUpdateTask" or "Maps");
        page.Filter = TaskFilter.Removed;
        Assert.Empty(page.Rows);

        // MapsUpdateTask est déjà désactivée dans l'image.
        Row(page, @"\Microsoft\Windows\Maps\MapsUpdateTask").IsDisabled = true;
        page.Filter = TaskFilter.Modified;
        Assert.Contains(page.Rows, r => r.Name == "MapsUpdateTask");
        page.Filter = TaskFilter.Different;
        Assert.Empty(page.Rows);
        Row(page, @"\Microsoft\Windows\Maps\MapsUpdateTask").IsRemoved = true;
        page.Filter = TaskFilter.All;
        page.Filter = TaskFilter.Different;
        Assert.Contains(page.Rows, r => r.Name == "MapsUpdateTask");
    });

    [Fact]
    public void Les_motifs_libres_sont_comptes() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.SelectedTab = 1;
        page.Patterns.Source = page.Patterns.Sources[1];
        page.Patterns.Text = @"\Microsoft\*";
        page.Patterns.AddCommand.Execute(null);
        await page.Patterns.Completion;
        Assert.Equal([@"\Microsoft\*"], image.Session.Preset.Components.DisableTasks);
        Assert.Equal(4, Assert.Single(page.Patterns.Rows).Count);
        Assert.True(Row(page, @"\Microsoft").IsDisabled);
    });

    [Fact]
    public void Une_lecture_impossible_est_signalee_sur_la_page() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Inventory.FailNext = new IOException("Accès refusé.");
        var page = await OpenAsync(image);
        Assert.Equal("Accès refusé.", page.Error);
        Assert.NotEmpty(page.Rows);
        Assert.False(page.IsBusy);
        await page.ReloadCommand.ExecuteAsync(null);
        Assert.Null(page.Error);
        Assert.Contains(page.AllRows, r => r.Path == @"\Contoso");
    });

    [Fact]
    public void Quitter_la_page_annule_la_lecture() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Inventory.Delay = TimeSpan.FromMinutes(5);
        var page = image.Host.Get<TasksViewModel>();
        var opening = page.OnActivatedAsync();
        Assert.True(page.IsBusy);
        page.OnDeactivated();
        await opening;
        Assert.False(page.IsBusy);
        image.Inventory.Delay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        Assert.Contains(page.AllRows, r => r.Path == @"\Contoso");
    });

    [Fact]
    public void Les_taches_a_creer_sont_ecrites_dans_le_preset()
    {
        using var image = new RemoveTestImage(mounted: false);
        var page = image.Host.Get<TasksViewModel>();
        Assert.False(page.RemoveAdditionCommand.CanExecute(null));
        page.AddTaskCommand.Execute(null);
        var row = page.SelectedAddition!;
        Assert.Equal("Programme manquant", row.Problem);

        row.Name = @"\Contoso\Inventaire";
        row.Program = "\"C:\\Contoso\\inventaire.exe\"";
        row.Arguments = "/silencieux";
        row.Trigger = TaskTriggerKind.Weekly;
        row.Time = "7h";
        Assert.Equal("Heure attendue : HH:mm", row.Problem);
        row.Time = "07:30";
        row.RunAs = TaskPrincipalKind.InteractiveUser;
        row.HighestPrivileges = false;
        row.IsEnabled = false;
        Assert.Null(row.Problem);
        Assert.Equal("Tous les lundis à 07:30", row.When);
        Assert.Equal(@"C:\Contoso\inventaire.exe /silencieux", row.Command);

        var task = Assert.Single(image.Session.Preset.Additions.Tasks);
        Assert.Equal(
            (@"\Contoso\Inventaire", @"C:\Contoso\inventaire.exe", "/silencieux", TaskTriggerKind.Weekly, "07:30", TaskPrincipalKind.InteractiveUser, false, false),
            (task.Name, task.Program, task.Arguments, task.Trigger, task.Time, task.RunAs, task.HighestPrivileges, task.Enabled));
        Assert.True(image.Session.IsDirty);

        page.DuplicateAdditionCommand.Execute(null);
        Assert.Equal(@"\Contoso\Inventaire 2", image.Session.Preset.Additions.Tasks[1].Name);
        page.RemoveAdditionCommand.Execute(null);
        page.RemoveAdditionCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Additions.Tasks);
        Assert.Null(page.SelectedAddition);
    }

    [Fact]
    public void Un_fichier_xml_remplace_la_description()
    {
        using var image = new RemoveTestImage(mounted: false);
        image.Session.LoadPreset(new Preset(), @"C:\Presets\a.ntlike.json");
        var page = image.Host.Get<TasksViewModel>();
        image.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\taches\Sauvegarde.xml");
        page.ImportTasksCommand.Execute(null);
        var row = Assert.Single(page.Additions);
        Assert.Equal((@"\Sauvegarde", @"{preset}\taches\Sauvegarde.xml", true, "Fichier XML"), (row.Name, row.XmlFile, row.UsesXml, row.When));
        Assert.Null(row.Problem);

        row.UsesXml = false;
        Assert.Null(row.Task.XmlFile);
        row.UsesXml = true;
        Assert.Equal(@"{preset}\taches\Sauvegarde.xml", row.Task.XmlFile);
        row.XmlFile = " ";
        Assert.Equal("Fichier XML manquant", row.Problem);
        image.Host.Dialogs.FilesToOpen.Enqueue(@"D:\autre.xml");
        row.BrowseXmlCommand.Execute(null);
        Assert.Equal(@"D:\autre.xml", row.XmlFile);
    }

    [Fact]
    public void Un_nouveau_preset_remplace_les_choix() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Row(page, @"\Contoso").IsRemoved = true;
        page.AddTaskCommand.Execute(null);
        image.Session.LoadPreset(new Preset { Components = { DisableTasks = { @"\Contoso" } }, Additions = { Tasks = { new ScheduledTaskAddition { Name = "A" } } } }, null);
        Assert.False(Row(page, @"\Contoso").IsRemoved);
        Assert.True(Row(page, @"\Contoso").IsDisabled);
        Assert.Equal("A", Assert.Single(page.Additions).Name);
        Assert.False(image.Session.IsDirty);
    });
}
