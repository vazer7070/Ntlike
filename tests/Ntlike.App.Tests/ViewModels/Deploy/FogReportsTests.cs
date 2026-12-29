using System.Text.Json.Nodes;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using static Ntlike.Tests.Shared.ComputerReportSamples;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Onglet « Rapports » : ordinateurs lus dans FOG ou dans un dossier, filtre, détails, exports et demandes.</summary>
public class FogReportsTests
{
    [Fact]
    public void Tab_ReadsFog_WhenItIsOpened() => UiThread.Run(async () =>
    {
        using var host = Create();
        var page = await host.ConnectAsync();
        await page.OnActivatedAsync();
        Assert.DoesNotContain("snapintask", host.Site.Reads);
        page.SelectedTab = page.Sections.ToList().IndexOf(page.Reports);
        await FogHost.WaitAsync(() => page.Reports.IsLoaded);

        var reports = page.Reports;
        Assert.Equal(["PC-02", "PC-03", "PC-01"], reports.Rows.Select(r => r.Name));
        Assert.Equal(["Échec", "Sans rapport", "Conforme"], reports.Rows.Select(r => r.VerdictText));
        Assert.StartsWith("Aucun rapport depuis le déploiement du ", reports.Rows[1].Reasons, StringComparison.Ordinal);
        Assert.Equal("1 conforme, 1 en échec, 1 sans rapport", reports.TargetText);
        Assert.Equal("3 ordinateurs", reports.CountText);

        reports.OnlyProblems = true;
        Assert.Equal(["PC-02", "PC-03"], reports.Rows.Select(r => r.Name));
        reports.Search = "7-zip";
        Assert.Equal("PC-02", Assert.Single(reports.Rows).Name);
        Assert.Equal("1 sur 3 ordinateurs", reports.CountText);

        // Le rapport de PC-02 n'attend rien : un nouveau dirait la même chose.
        reports.OnlyWaiting = true;
        Assert.Empty(reports.Rows);
        reports.OnlyWaiting = false;

        // La liste garde la sélection et les cases ; une connexion fermée la vide.
        reports.Search = string.Empty;
        reports.Rows[1].IsChecked = true;
        reports.Selected = reports.Rows[0];
        await reports.RefreshAsync();
        Assert.Equal(("PC-02", true), (reports.Selected?.Name, reports.Rows[1].IsChecked));
        page.Server.ServerUrl = "https://autre.exemple.fr/fog";
        Assert.Empty(reports.Rows);
        Assert.False(reports.RefreshCommand.CanExecute(null));
    });

    [Fact]
    public void Details_ShowTheReport_AndOpenTheOneOfTheImage() => UiThread.Run(async () =>
    {
        using var host = Create();
        var page = await host.ConnectAsync();
        var reports = page.Reports;
        await reports.RefreshAsync();
        var folder = WinPath.Combine(host.Host.Get<BuildService>().Layout.Root, "Constructions", "20261228-090000-AB12CD", "rapport.html");
        host.Files.AddFile(folder, "<html>");

        reports.Selected = reports.Rows.First(r => r.Name == "PC-02");
        reports.OpenCommand.Execute(null);
        var detail = reports.Panel!;
        await detail.Loading;

        Assert.False(reports.IsListVisible);
        Assert.Equal(["7-Zip : échec"], detail.Reasons);
        Assert.Contains(detail.Sections, s => s.Title == "Logiciels" && s.Lines.Any(l => l is { Label: "7-Zip", IsProblem: true }));
        detail.OpenImageReportCommand.Execute(null);
        Assert.Equal(["ouvrir " + folder], host.Shell.Opened);

        host.Dialogs.FilesToSave.Enqueue(@"C:\Rapports\PC-02.json");
        await detail.SaveCommand.ExecuteAsync(null);
        Assert.Equal("PC-02", ComputerReport.Parse(host.Files.Files[@"C:\Rapports\PC-02.json"])!.Name.Current);
        host.Dialogs.FilesToSave.Enqueue(@"C:\Rapports\PC-02.html");
        await detail.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("<!DOCTYPE html>", host.Files.Files[@"C:\Rapports\PC-02.html"], StringComparison.OrdinalIgnoreCase);

        reports.ClosePanelCommand.Execute(null);
        Assert.True(reports.IsListVisible);

        // Un ordinateur sans rapport s'ouvre aussi ; il n'a pas de rapport d'image.
        reports.Selected = reports.Rows.First(r => r.Name == "PC-03");
        reports.OpenCommand.Execute(null);
        await reports.Panel!.Loading;
        Assert.False(reports.Panel.HasImageReport);
    });

    [Fact]
    public void Export_WritesTheShownComputers() => UiThread.Run(async () =>
    {
        using var host = Create();
        var reports = (await host.ConnectAsync()).Reports;
        Assert.False(reports.ExportCommand.CanExecute(null));
        await reports.RefreshAsync();
        reports.OnlyProblems = true;

        host.Dialogs.FilesToSave.Enqueue(@"C:\Rapports\postes.csv");
        await reports.ExportCommand.ExecuteAsync(null);
        host.Dialogs.FilesToSave.Enqueue(@"C:\Rapports\postes.html");
        await reports.ExportCommand.ExecuteAsync(null);

        foreach (var file in new[] { @"C:\Rapports\postes.csv", @"C:\Rapports\postes.html" })
        {
            Assert.Contains("PC-02", host.Files.Files[file], StringComparison.Ordinal);
            Assert.DoesNotContain("PC-01", host.Files.Files[file], StringComparison.Ordinal);
        }
    });

    [Fact]
    public void Ask_StartsTheReportSnapinOfTheChosenHosts() => UiThread.Run(async () =>
    {
        using var host = Create();
        var reports = (await host.ConnectAsync()).Reports;
        await reports.RefreshAsync();
        Assert.False(reports.AskCommand.CanExecute(null));
        reports.AllChecked = true;
        Assert.Equal("3 ordinateurs choisis", reports.TargetText);
        reports.Rows.First(r => r.Name == "PC-01").IsChecked = false;

        await reports.AskCommand.ExecuteAsync(null);

        Assert.Equal("Rapport demandé à 2 ordinateurs.", reports.Operation.Result);
        Assert.Equal(2, host.Site.Writes.Count(w => w.Contains("/task ", StringComparison.Ordinal) && w.Contains("deploySnapins", StringComparison.Ordinal)));

        // Les tâches sont en attente : FOG n'en accepte pas d'autre.
        await reports.AskCommand.ExecuteAsync(null);
        Assert.Equal("Demande refusée pour 2 ordinateurs.", reports.Operation.Error);
    });

    [Fact]
    public void Folder_IsReadWithoutServer() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var folder = Directory.CreateTempSubdirectory("ntlike-rapports-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "PC-05.json"), Report("PC-05").ToJson());
            File.WriteAllText(Path.Combine(folder.FullName, "autre.json"), "{");
            host.Host.Session.Preset.PostSetup.Report.Folder = folder.FullName;
            var reports = host.Page.Reports;
            Assert.Equal((FogReportOrigin.Folder, folder.FullName), (reports.Origin, reports.Folder));
            Assert.False(reports.IsOffline);

            await reports.RefreshAsync();

            Assert.Equal("PC-05", Assert.Single(reports.Rows).Name);
            Assert.Equal("1 fichier illisible", reports.Operation.Error);
            Assert.False(reports.CanAsk);
            Assert.Empty(host.Site.Reads);

            reports.Origin = FogReportOrigin.Fog;
            Assert.Empty(reports.Rows);
            Assert.True(reports.IsOffline);

            host.Dialogs.FoldersToOpen.Enqueue(@"\\serveur\rapports");
            reports.BrowseFolderCommand.Execute(null);
            Assert.Equal(@"\\serveur\rapports", reports.Folder);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void Report_IsRequestedFromTheTab_InThePreset()
    {
        using var host = new FogHost();
        host.Page.Reports.IsRequested = true;
        Assert.True(host.Host.Session.Preset.PostSetup.Report.Enabled);
        Assert.True(host.Host.Session.IsDirty);
    }

    private static FogHost Create()
    {
        var host = new FogHost();
        host.Host.Session.Preset.Name = "Postes";
        var site = host.Site;
        var image = site.AddImage("Postes");
        var snapin = site.AddSnapin("NTLike - Rapport - Postes");
        Host("PC-01", Report("PC-01"));
        Host("PC-02", Report("PC-02", ComputerVerdict.Failed) with { Reasons = ["7-Zip : échec"], Software = [new() { Name = "7-Zip", State = ReportedSoftwareState.Failed }] });
        Host("PC-03", null);
        return host;

        void Host(string name, ComputerReport? report)
        {
            var id = site.AddHost(name, "0a:1b:2c:00:00:" + name[^2..], "Latitude 5450", image);
            site.Named("host", name)["deployed"] = "2026-12-28 08:00:00";
            if (report is not null)
            {
                site.Add("snapintask", new JsonObject { ["hostID"] = id, ["snapinID"] = snapin, ["stateID"] = 4, ["checkin"] = "2026-12-28 10:00:00", ["complete"] = "2026-12-28 10:00:05", ["details"] = Output(report) });
            }
        }
    }
}
