using System.Runtime.CompilerServices;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Devices;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux.Devices;

public sealed class LinuxDevicesViewModelTests
{
    private static void Check(LinuxBench bench, Action edit, Func<LinuxOptions, bool> written, [CallerArgumentExpression(nameof(edit))] string? what = null)
    {
        bench.TakeDirty();
        edit();
        Assert.True(written(bench.Linux), what);
        Assert.True(bench.TakeDirty(), what + " : preset non marqué");
    }

    private static T Add<T>(AdditionListViewModel list)
        where T : AdditionRowViewModel
    {
        list.Actions[0].Command.Execute(null);
        return Assert.IsType<T>(list.Selected);
    }

    [Fact]
    public void Every_property_of_a_printer_is_written() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        var row = Add<LinuxPrinterViewModel>(page.Printers);
        LinuxPrinterOptions Printer(LinuxOptions l) => l.Printers[0];

        await page.Inspection;
        Assert.Equal(IssueSeverity.Error, row.PrinterName.Issue?.Severity);
        Check(bench, () => row.PrinterName.Text = "Accueil", l => Printer(l).Name == "Accueil");
        Assert.Equal("Accueil", row.Description.Placeholder);
        Check(bench, () => row.Address.Text = "192.168.1.20", l => Printer(l).Address == "192.168.1.20");
        Assert.Equal(("Accueil", "192.168.1.20", "Automatique"), (row.Name, row.Kind, row.Extra));
        Check(bench, () => row.Driver.Field.Text = "HP LaserJet 4250", l => Printer(l).Model == "HP LaserJet 4250");
        Check(bench, () => row.Packages.Add(["hplip"]), l => Printer(l).Packages is ["hplip"]);
        Check(bench, () => row.Location.Text = "Hall, étage 2", l => Printer(l).Location == "Hall, étage 2");
        Check(bench, () => row.Description.Text = "Imprimante de l'accueil", l => Printer(l).Description == "Imprimante de l'accueil");
        Check(bench, () => row.PaperSize.Field.Text = "A4", l => Printer(l).PaperSize == "A4");
        Check(bench, () => row.TwoSided = LinuxPrinterSides.LongEdge, l => Printer(l).TwoSided == LinuxPrinterSides.LongEdge);
        Check(bench, () => row.Color = row.Colors.Single(c => c.Value == false), l => Printer(l).Color == false);
        Check(bench, () => row.Color = row.Colors.Single(c => c.Value is null), l => Printer(l).Color is null);
        Check(bench, () => row.Options.Text = "InputSlot=Tray2 ; job-sheets-default=none,none", l => Printer(l).Options is ["InputSlot=Tray2", "job-sheets-default=none,none"]);
        Check(bench, () => row.IsDefault = true, l => Printer(l).IsDefault);
        Check(bench, () => row.Shared = true, l => Printer(l).Shared);
        Check(bench, () => row.Deny.Text = "stagiaire", l => Printer(l).Deny is ["stagiaire"]);
        Check(bench, () => row.Deny.Text = string.Empty, l => Printer(l).Deny.Count == 0);
        Check(bench, () => row.Allow.Text = "alice, @utilisateurs du domaine", l => Printer(l).Allow is ["alice", "@utilisateurs du domaine"]);
        Assert.False(row.Deny.IsVisible);
        Assert.False(row.Account.IsVisible);
        Check(bench, () => row.SignIn = LinuxPrinterSignIn.Account, l => Printer(l).SignIn == LinuxPrinterSignIn.Account);
        Assert.True(row.Account.IsVisible);
        Check(bench, () => row.Account.Text = @"EXEMPLE\impression", l => Printer(l).Account == @"EXEMPLE\impression");
        Check(bench, () => row.Password.Text = "tres-secret", l => Printer(l).Password is { Storage: SecretStorage.Protected });
        Assert.DoesNotContain("tres-secret", PresetSerializer.Save(bench.Session.Preset), StringComparison.Ordinal);

        // Un protocole sans mot de passe : la remarque est à côté du choix.
        await page.Inspection;
        Assert.Equal(IssueSeverity.Warning, row.SignInIssue.Issue?.Severity);
        Check(bench, () => row.Address.Text = @"\\serveur\accueil", l => Printer(l).Address == @"\\serveur\accueil");
        await page.Inspection;
        Assert.Null(row.Attention);

        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\pilote.ppd");
        Check(bench, () => row.PpdFile.ActionCommand!.Execute(null), l => Printer(l).PpdFile == @"{preset}\pilote.ppd");
        Assert.Equal("pilote.ppd", row.Extra);
        await page.Inspection;
        Assert.NotNull(row.FactIssue);
    });

    [Fact]
    public void The_models_of_the_image_are_proposed() => UiThread.Run(async () =>
    {
        var preset = Ntlike.Tests.Shared.LinuxSystemSample.Preset();
        preset.Linux.Printers.Add(new LinuxPrinterOptions { Name = "Hall", Address = "192.168.1.20" });
        using var bench = new LinuxBench(preset);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        var row = Assert.IsType<LinuxPrinterViewModel>(page.Printers.Rows[0]);

        Assert.Equal(["raw", "Generic PostScript Printer", "Generic PCL Laser Printer", "HP LaserJet 4250"], row.Driver.Choices.Select(c => c.Value));
        Assert.Contains(row.Packages.Choices, c => c.Value == "hplip");
        Assert.Contains(Add<LinuxPrinterViewModel>(page.Printers).Driver.Choices, c => c.Value == "HP LaserJet 4250");
    });

    [Fact]
    public void A_duplicate_name_leaves_both_printers_when_it_is_corrected() => UiThread.Run(async () =>
    {
        var preset = Ntlike.Tests.Shared.LinuxSystemSample.Preset();
        preset.Linux.Printers.AddRange([new() { Name = "Hall", Address = "10.0.0.1", SignIn = LinuxPrinterSignIn.Kerberos }, new() { Name = "hall", Address = "10.0.0.2" }]);
        using var bench = new LinuxBench(preset);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        await page.Inspection;
        var (first, second) = ((LinuxPrinterViewModel)page.Printers.Rows[0], (LinuxPrinterViewModel)page.Printers.Rows[1]);
        Assert.Equal(IssueSeverity.Error, second.PrinterName.Issue?.Severity);
        Assert.NotNull(first.SignInIssue.Issue);

        bench.Linux.Domain.Enabled = true;
        first.PrinterName.Text = "Accueil";
        await page.Inspection;
        Assert.Null(second.Attention);
        Assert.Null(first.Attention);
    });

    [Fact]
    public void Every_property_of_a_share_is_written() => UiThread.Run(async () =>
    {
        var preset = Ntlike.Tests.Shared.LinuxSystemSample.Preset();
        preset.Linux.Identity.Groups.Add(new LinuxGroup { Name = "compta" });
        using var bench = new LinuxBench(preset);
        var page = await bench.OpenAsync<LinuxNetworkViewModel>();
        var row = Add<LinuxShareViewModel>(page.Shares);
        LinuxShareOptions Share(LinuxOptions l) => l.Shares[0];

        Check(bench, () => row.Source.Text = @"\\srv\Données", l => Share(l).Source == @"\\srv\Données");
        Assert.Equal(("/mnt/Données", "SMB", "/mnt/Données", "Données"), (row.Kind, row.Extra, row.Folder.Placeholder, row.ShareName.Placeholder));
        Check(bench, () => row.Folder.Text = "/srv/donnees", l => Share(l).Folder == "/srv/donnees");
        Check(bench, () => row.ShareName.Text = "Données communes", l => Share(l).Name == "Données communes");
        Assert.False(row.Account.IsVisible);
        Check(bench, () => row.SignIn = LinuxShareSignIn.Account, l => Share(l).SignIn == LinuxShareSignIn.Account);
        Check(bench, () => row.Account.Text = @"EXEMPLE\partages", l => Share(l).Account == @"EXEMPLE\partages");
        Check(bench, () => row.Password.Text = "tres-secret", l => Share(l).Password is { Storage: SecretStorage.Protected });
        Assert.DoesNotContain("tres-secret", PresetSerializer.Save(bench.Session.Preset), StringComparison.Ordinal);
        Assert.Equal(["compta"], row.Group.Choices.Select(c => c.Value));
        Check(bench, () => row.Group.Field.Text = "compta", l => Share(l).Group == "compta");
        Check(bench, () => row.Version.Field.Text = "3.0", l => Share(l).Version == "3.0");
        Check(bench, () => row.Options.Text = "soft", l => Share(l).Options == "soft");
        Check(bench, () => row.ReadOnly = true, l => Share(l).ReadOnly);
        Check(bench, () => row.OnDemand = false, l => !Share(l).OnDemand);
        await page.Inspection;
        Assert.Null(row.Attention);

        // NFS ignore le compte : la remarque suit, et les versions proposées changent.
        row.Source.Text = "srv:/export/home";
        await page.Inspection;
        Assert.NotNull(row.SignInIssue.Issue);
        Assert.Contains(row.Version.Choices, c => c.Value == "4.2");
        Assert.True(row.HasGroup);
        row.Group.Field.Text = string.Empty;
        Assert.False(row.HasGroup);
    });

    [Fact]
    public void A_bookmark_hides_what_it_does_not_use_but_not_what_is_filled() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxNetworkViewModel>();
        var row = Add<LinuxShareViewModel>(page.Shares);
        row.Source.Text = "//srv/commun";
        row.Options.Text = "soft";
        Check(bench, () => row.Opening = LinuxShareOpening.Bookmark, l => l.Shares[0].Opening == LinuxShareOpening.Bookmark);

        Assert.Equal("Signet", row.Kind);
        Assert.False(row.Folder.IsVisible || row.HasSignIn || row.HasVersion || row.HasGroup || row.IsMounted);
        Assert.True(row.Options.IsVisible);
        Assert.True(row.ShareName.IsVisible);
    });

    [Fact]
    public void The_address_of_a_share_may_name_the_account() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        bench.Linux.Domain.Enabled = true;
        var page = await bench.OpenAsync<LinuxNetworkViewModel>();
        var row = Add<LinuxShareViewModel>(page.Shares);
        row.Source.Text = "smb://alice@srv:4450/commun";
        Assert.Equal((true, true, "alice"), (row.Account.IsVisible, row.Password.IsVisible, row.Account.Placeholder));
        await page.Inspection;
        Assert.Null(row.Attention);

        row.Source.Text = "smb://alice:tres-secret@srv/commun";
        await page.Inspection;
        Assert.Equal(IssueSeverity.Error, row.Source.Issue?.Severity);

        // Avec un ticket, le serveur décide : le groupe n'a pas d'objet.
        row.Source.Text = "//srv/commun";
        Assert.True(row.HasGroup);
        row.SignIn = LinuxShareSignIn.Kerberos;
        Assert.False(row.HasGroup);
        bench.Linux.Shares[0].Group = "compta";
        Assert.True(row.HasGroup);
    });

    [Fact]
    public void Templates_wait_for_the_address() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var desktop = await bench.OpenAsync<LinuxDesktopViewModel>();
        foreach (var template in desktop.Printers.Templates)
        {
            desktop.Printers.AddTemplateCommand.Execute(template);
        }

        var network = await bench.OpenAsync<LinuxNetworkViewModel>();
        foreach (var template in network.Shares.Templates)
        {
            network.Shares.AddTemplateCommand.Execute(template);
        }

        await Task.WhenAll(desktop.Inspection, network.Inspection);
        Assert.All(desktop.Printers.Rows.Cast<LinuxPrinterViewModel>(), r => Assert.Equal(IssueSeverity.Error, r.Address.Issue?.Severity));
        Assert.All(network.Shares.Rows.Cast<LinuxShareViewModel>(), r => Assert.Equal(IssueSeverity.Error, r.Source.Issue?.Severity));
        Assert.Equal((4, 5), (bench.Linux.Printers.Count, bench.Linux.Shares.Count));
    });

    [Fact]
    public void An_issue_leads_to_the_page_of_its_list()
    {
        Assert.Equal(nameof(LinuxDesktopViewModel), LinuxPages.FromPath("linux.printers[1].address")?.PageTypeName);
        Assert.Equal(nameof(LinuxNetworkViewModel), LinuxPages.FromPath("linux.shares[0].source")?.PageTypeName);
        Assert.Equal(nameof(LinuxDesktopViewModel), LinuxPages.FromPath("linux.boot.logo")?.PageTypeName);
        Assert.Equal(nameof(LinuxNetworkViewModel), LinuxPages.FromPath("linux.boot.password")?.PageTypeName);
    }
}
