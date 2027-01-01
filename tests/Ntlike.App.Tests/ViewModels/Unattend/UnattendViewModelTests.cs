using System.Security;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Unattend;

public class UnattendViewModelTests
{
    private const string Component = "<component name=\"Microsoft-Windows-Shell-Setup\"><TimeZone>UTC</TimeZone></component>";

    [Fact]
    public async Task Chaque_case_ecrit_le_preset_et_le_marque_modifie()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        (Func<bool> Read, Action<bool> Write, Func<bool> Preset)[] boxes =
        [
            (() => page.IsEnabled, v => page.IsEnabled = v, () => host.Unattend.Enabled),
            (() => page.WriteToMedia, v => page.WriteToMedia = v, () => host.Unattend.WriteToMedia),
            (() => page.EmbedInImage, v => page.EmbedInImage = v, () => host.Unattend.EmbedInImage),
            (() => page.RemoveExisting, v => page.RemoveExisting = v, () => host.Unattend.RemoveExisting),
            (() => page.General.AutoProductKey, v => page.General.AutoProductKey = v, () => host.Unattend.AutoProductKey),
            (() => page.General.AcceptEula, v => page.General.AcceptEula = v, () => host.Unattend.AcceptEula),
            (() => page.General.BypassHardwareRequirements, v => page.General.BypassHardwareRequirements = v, () => host.Unattend.BypassHardwareRequirements),
            (() => page.General.DisableDynamicUpdate, v => page.General.DisableDynamicUpdate = v, () => host.Unattend.DisableDynamicUpdate),
            (() => page.Disk.WipeDisk, v => page.Disk.WipeDisk = v, () => host.Unattend.WipeDisk),
            (() => page.Accounts.EnableBuiltInAdministrator, v => page.Accounts.EnableBuiltInAdministrator = v, () => host.Unattend.EnableBuiltInAdministrator),
            (() => page.Accounts.AutoLogon, v => page.Accounts.AutoLogon = v, () => host.Unattend.AutoLogon.Enabled),
            (() => page.Accounts.HidePasswords, v => page.Accounts.HidePasswords = v, () => host.Unattend.HidePasswords),
            (() => page.Windows.HideEulaPage, v => page.Windows.HideEulaPage = v, () => host.Unattend.HideEulaPage),
            (() => page.Windows.HideOemRegistration, v => page.Windows.HideOemRegistration = v, () => host.Unattend.HideOemRegistration),
            (() => page.Windows.HideOnlineAccountScreens, v => page.Windows.HideOnlineAccountScreens = v, () => host.Unattend.HideOnlineAccountScreens),
            (() => page.Windows.HideWirelessSetup, v => page.Windows.HideWirelessSetup = v, () => host.Unattend.HideWirelessSetup == true),
            (() => page.Windows.HideLocalAccountScreen, v => page.Windows.HideLocalAccountScreen = v, () => host.Unattend.HideLocalAccountScreen),
            (() => page.Windows.BypassNetworkRequirement, v => page.Windows.BypassNetworkRequirement = v, () => host.Unattend.BypassNetworkRequirement),
            (() => page.Windows.EnableRemoteDesktop, v => page.Windows.EnableRemoteDesktop = v, () => host.Unattend.EnableRemoteDesktop),
            (() => page.Windows.RemoteDesktopRequireNla, v => page.Windows.RemoteDesktopRequireNla = v, () => host.Unattend.RemoteDesktopRequireNla),
            (() => page.Windows.DisableUac, v => page.Windows.DisableUac = v, () => host.Unattend.DisableUac),
            (() => page.Windows.SkipAutoActivation, v => page.Windows.SkipAutoActivation = v, () => host.Unattend.SkipAutoActivation),
            (() => page.Windows.DisableCeip, v => page.Windows.DisableCeip = v, () => host.Unattend.DisableCeip),
            (() => page.Windows.CopyProfile, v => page.Windows.CopyProfile = v, () => host.Unattend.CopyProfile),
            (() => page.Windows.PersistAllDeviceInstalls, v => page.Windows.PersistAllDeviceInstalls = v, () => host.Unattend.PersistAllDeviceInstalls),
            (() => page.Windows.DoNotCleanUpNonPresentDevices, v => page.Windows.DoNotCleanUpNonPresentDevices = v, () => host.Unattend.DoNotCleanUpNonPresentDevices),
            (() => page.Windows.SkipRearm, v => page.Windows.SkipRearm = v, () => host.Unattend.SkipRearm),
        ];
        foreach (var (read, write, preset) in boxes)
        {
            var expected = !read();
            host.AssertDirty(() => write(expected));
            Assert.Equal(expected, preset());
            Assert.Equal(expected, read());
        }
    }

    /// <summary>Le fichier d'une image capturée est nommé ; « Reprendre » ouvre celui que Windows lirait en premier.</summary>
    [Fact]
    public async Task Le_fichier_de_reponses_de_l_image_est_annonce()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        Assert.Null(page.ImageFilesText);

        host.Inputs.AddText(@"C:\Montage\Windows\Panther\unattend.xml", "<unattend/>");
        host.Inputs.AddText(@"C:\Montage\Windows\System32\Sysprep\unattend.xml", "<unattend/>");
        host.Session.Mounted = new MountedImageState(@"D:\capture.wim", 1, @"C:\Montage", ReadOnly: true, null);

        Assert.Equal(@"Déjà dans l'image : Windows\Panther\unattend.xml, Windows\System32\Sysprep\unattend.xml", page.ImageFilesText);
        await page.Reading;
        Assert.False(page.IsSMode);
        await page.ImportFromImageCommand.ExecuteAsync(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Message.Contains(@"C:\Montage\Windows\Panther\unattend.xml", StringComparison.Ordinal));
    }

    /// <summary>Le mode S se voit dans le fichier de réponses de l'image comme dans son registre.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Le_mode_S_de_l_image_est_annonce(bool fromFile)
    {
        var inventory = new FakeImageInventory();
        if (!fromFile)
        {
            inventory.AddKey(SMode.PolicyKey, new OfflineRegistryValue(SMode.Setting, RegistryValueType.DWord, "1"));
        }

        using var host = new UnattendHost(inventory: inventory);
        var page = await host.OpenUnattendAsync();
        if (fromFile)
        {
            host.Inputs.AddText(
                @"C:\Montage\Windows\Panther\unattend.xml",
                "<unattend><settings><component name=\"Microsoft-Windows-CodeIntegrity\"><SkuPolicyRequired>1</SkuPolicyRequired></component></settings></unattend>");
        }

        host.Session.Mounted = new MountedImageState(@"D:\capture.wim", 1, @"C:\Montage", ReadOnly: true, null);
        await page.Reading;
        Assert.True(page.IsSMode);

        host.Session.Mounted = null;
        await page.Reading;
        Assert.False(page.IsSMode);
    }

    /// <summary>La page « Connexion à un réseau » est passée dès qu'un compte est fourni, sauf choix contraire.</summary>
    [Fact]
    public async Task La_page_reseau_suit_les_comptes()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        var shown = page.Windows.HideWirelessSetup;
        page.Windows.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.Windows.HideWirelessSetup))
            {
                shown = page.Windows.HideWirelessSetup;
            }
        };
        Assert.False(shown);

        page.Accounts.AddAccountCommand.Execute(null);
        Assert.True(shown);
        Assert.Null(host.Unattend.HideWirelessSetup);

        page.Windows.HideWirelessSetup = false;
        Assert.False(page.Windows.HideWirelessSetup);
        Assert.False(host.Unattend.HideWirelessSetup);
    }

    [Fact]
    public async Task Les_champs_ecrivent_le_preset()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();

        page.General.Languages.Single(l => l.Field.Label == "Langue d'affichage").Field.Text = "de-DE";
        page.General.Languages.Single(l => l.Field.Label == "Clavier").Field.Text = "0407:00000407";
        page.General.Languages.Single(l => l.Field.Label == "Formats régionaux").Field.Text = "de-AT";
        page.General.Languages.Single(l => l.Field.Label == "Programmes non Unicode").Field.Text = "de-CH";
        page.General.Languages.Single(l => l.Field.Label == "Fuseau horaire").Field.Text = "";
        page.General.ProductKey.Field.Text = "abcde-fghij-klmno-pqrst-uvwxy";
        page.General.Architecture = ImageArchitecture.Arm64;
        page.Windows.Owner.Text = "Atelier";
        page.Windows.Organization.Text = "Contoso";
        page.Windows.ProtectYourPc = ProtectYourPcLevel.Recommended;
        page.Disk.EfiSize.Text = "500";
        page.Disk.SystemSize.Text = "600";
        page.Disk.RecoverySize.Text = "700";
        page.Accounts.AutoLogonUser.Text = "Operateur";
        page.Accounts.AutoLogonDomain.Text = "CORP";
        page.Accounts.AutoLogonCount.Text = "3";

        var options = host.Unattend;
        Assert.Equal(("de-DE", "0407:00000407", "de-AT", "de-CH", ""), (options.UILanguage, options.InputLocale, options.UserLocale, options.SystemLocale, options.TimeZone));
        Assert.Equal("ABCDE-FGHIJ-KLMNO-PQRST-UVWXY", options.ProductKey);
        Assert.Equal(ImageArchitecture.Arm64, options.Architecture);
        Assert.Equal(("Atelier", "Contoso", ProtectYourPcLevel.Recommended), (options.RegisteredOwner, options.RegisteredOrganization, options.ProtectYourPc));
        Assert.Equal((500, 600, 700), (options.EfiPartitionSizeMb, options.SystemPartitionSizeMb, options.RecoveryPartitionSizeMb));
        Assert.Equal(("Operateur", "CORP", 3), (options.AutoLogon.Username, options.AutoLogon.Domain, options.AutoLogon.LogonCount));
    }

    [Fact]
    public async Task Un_autre_preset_recharge_la_page()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.UILanguage = "nl-BE";
        preset.Unattend.DiskLayout = DiskLayoutKind.BiosMbr;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Atelier" });
        preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "calc" });
        preset.Unattend.Fragments.Add(new UnattendFragment { Name = "Essai", Xml = Component });
        preset.Unattend.WinPEDriverPaths.Add(@"D:\Pilotes");

        host.Session.LoadPreset(preset, null);
        await page.Check;

        Assert.True(page.IsEnabled);
        Assert.Equal("nl-BE", page.General.Languages[0].Field.Text);
        Assert.Equal(DiskLayoutChoice.BiosMbr, page.Disk.Layout);
        Assert.True(page.Disk.SystemSize.IsVisible);
        Assert.False(page.Disk.EfiSize.IsVisible);
        Assert.Equal("Atelier", Assert.Single(page.Accounts.Accounts).Name.Text);
        Assert.Equal("calc", Assert.Single(page.Commands.Items).Name);
        Assert.Equal("Essai", Assert.Single(page.Fragments.Items).Name);
        Assert.False(host.Session.IsDirty);

        // Les modifications vont au nouveau preset.
        page.Accounts.Accounts[0].Name.Text = "Bureau";
        Assert.Equal("Bureau", preset.Unattend.LocalAccounts[0].Name);
    }

    [Fact]
    public async Task L_edition_se_choisit_dans_la_source_par_index_ou_par_nom()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        host.Session.Editions.Add(new WimImageInfo { Index = 6, Name = "Windows 11 Professionnel" });
        Assert.Contains(page.General.Editions, e => e.Label == "6. Windows 11 Professionnel");

        page.General.Edition = "#6";
        Assert.Equal(6, host.Unattend.EditionIndex);
        Assert.False(page.General.EditionIndex.IsVisible);

        page.General.Edition = "name";
        Assert.True(page.General.EditionName.IsVisible);
        Assert.Equal(6, host.Unattend.EditionIndex);

        page.General.Edition = "index";
        page.General.EditionIndex.Text = "0";
        Assert.NotNull(page.General.EditionIndex.Issue);
        Assert.Equal(6, host.Unattend.EditionIndex);
        page.General.EditionIndex.Text = "9";
        Assert.Equal(9, host.Unattend.EditionIndex);

        page.General.Edition = string.Empty;
        Assert.Null(host.Unattend.EditionIndex);
        Assert.Null(host.Unattend.EditionName);
    }

    [Fact]
    public async Task Saisir_un_nom_d_edition_remplace_l_index()
    {
        var preset = new Preset();
        preset.Unattend.EditionIndex = 3;
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        Assert.Equal("index", page.General.Edition);

        page.General.Edition = "name";
        page.General.EditionName.Text = "Windows 11 Entreprise";

        Assert.Equal((null, "Windows 11 Entreprise"), (host.Unattend.EditionIndex, host.Unattend.EditionName));
        Assert.Equal("name", page.General.Edition);
    }

    [Fact]
    public async Task Les_jetons_completent_le_modele_de_nom()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        var name = page.General.ComputerName;
        Assert.False(name.Name.IsVisible);

        name.Mode = ComputerNameMode.Pattern;
        name.Name.Text = "PC-";
        name.AddTokenCommand.Execute("{SERIAL:8}");

        Assert.True(name.Name.IsVisible);
        Assert.Equal((ComputerNameMode.Pattern, "PC-{SERIAL:8}"), (host.Unattend.ComputerNameMode, host.Unattend.ComputerName));
    }

    [Fact]
    public async Task Un_nom_demande_a_l_installation_peut_etre_propose()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        var name = page.General.ComputerName;
        name.Mode = ComputerNameMode.Fixed;
        Assert.Equal(("Nom", false), (name.Name.Label, name.HasTokens));

        name.Mode = ComputerNameMode.Prompt;
        Assert.Equal((true, "Nom proposé", true, false), (name.Name.IsVisible, name.Name.Label, name.HasTokens, name.IsComputed));

        // La carte de référence ne sert qu'à un nom calculé.
        var changes = 0;
        name.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(name.IsComputed) ? 1 : 0;
        name.Name.Text = "PC-";
        Assert.False(name.IsComputed);
        name.AddTokenCommand.Execute("{SERIAL:8}");
        Assert.True(name.IsComputed);
        Assert.Equal(2, changes);
        Assert.Equal((ComputerNameMode.Prompt, "PC-{SERIAL:8}"), (host.Unattend.ComputerNameMode, host.Unattend.ComputerName));
    }

    [Fact]
    public async Task Carte_de_reference_adresses_ignorees_et_nom_de_repli_s_ecrivent()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        var name = page.General.ComputerName;
        name.Mode = ComputerNameMode.Pattern;
        name.Name.Text = "UC{MAC:12}";

        host.AssertDirty(() => name.Address = ComputerNameAddress.BuiltInWiredOnly);
        host.AssertDirty(() => name.Fallback = ComputerNameFallback.None);
        name.IgnoredAddresses.Text = "00:50:B6 ; 00:50";
        Assert.Equal((ComputerNameAddress.BuiltInWiredOnly, ComputerNameFallback.None), (host.Unattend.ComputerNameAddress, host.Unattend.ComputerNameFallback));
        Assert.Equal(["00:50:B6", "00:50"], host.Unattend.ComputerNameIgnoredAddresses);

        await page.Check;
        Assert.NotNull(name.IgnoredAddresses.Issue);
        name.IgnoredAddresses.Text = "00:50:B6";
        await page.Check;
        Assert.Null(name.IgnoredAddresses.Issue);
    }

    [Fact]
    public async Task La_regle_du_disque_ne_concerne_que_les_dispositions_automatiques()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        Assert.False(page.Disk.HasRule);

        page.Disk.Layout = DiskLayoutChoice.UefiGpt;
        Assert.Equal((true, true, true), (page.Disk.HasRule, page.Disk.HasWipe, page.Disk.DiskId.IsVisible));

        page.Disk.TargetDisk.Choice = TargetDiskChoice.NvmeThenSsd;
        page.Disk.TargetDisk.Models.Text = "Samsung*";
        page.Disk.TargetDisk.UsedDisk = UsedDiskAction.Ask;
        Assert.Equal((false, false), (page.Disk.HasWipe, page.Disk.DiskId.IsVisible));
        Assert.Equal((TargetDiskChoice.NvmeThenSsd, UsedDiskAction.Ask), (host.Unattend.TargetDisk.Choice, host.Unattend.TargetDisk.UsedDisk));
        Assert.Equal(["Samsung*"], host.Unattend.TargetDisk.Models);

        page.Disk.Layout = DiskLayoutChoice.Manual;
        Assert.Equal((false, true, true), (page.Disk.HasRule, page.Disk.HasWipe, page.Disk.DiskId.IsVisible));
    }

    [Fact]
    public async Task Une_plage_de_taille_vide_est_signalee_sous_la_taille_minimale()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.TargetDisk = new TargetDiskOptions { Choice = TargetDiskChoice.Only, MinSizeGb = 900, MaxSizeGb = 500, AllowUsb = true };
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();

        Assert.Contains("plage vide", page.Disk.TargetDisk.MinSizeGb.Issue?.Message, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Warning, page.Disk.RuleIssue.Issue?.Severity);
        Assert.True(page.Disk.TargetDisk.IsExpanded);
    }

    [Fact]
    public async Task Les_partitions_manuelles_partent_de_la_disposition_et_deviennent_un_fragment()
    {
        var preset = new Preset();
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.DiskId = 1;
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();

        page.Disk.Layout = DiskLayoutChoice.Manual;

        Assert.Equal(DiskLayoutKind.None, host.Unattend.DiskLayout);
        Assert.Equal([PartitionKind.Efi, PartitionKind.Msr, PartitionKind.Primary], page.Disk.Partitions.Select(p => p.Kind));
        Assert.Same(host.Unattend.Fragments[0], Assert.Single(page.Fragments.Items).Model);
        Assert.Null(page.Disk.PartitionIssue);

        page.Disk.AddPartitionCommand.Execute(null);
        var added = page.Disk.Partitions[2];
        Assert.Equal([false, true, true, true], page.Disk.Partitions.Select(page.Disk.MoveUpCommand.CanExecute));
        Assert.Equal([true, true, true, false], page.Disk.Partitions.Select(page.Disk.MoveDownCommand.CanExecute));
        added.Label = "Données";
        added.Letter = "d:";
        added.Size = "2048";
        page.Disk.WipeDisk = false;
        page.Disk.DiskId.Text = "2";
        var plan = PartitionPlan.TryRead(host.Unattend.Fragments[0]);
        Assert.NotNull(plan);
        Assert.Equal((2, false), (plan.DiskId, plan.WipeDisk));
        Assert.Equal(new ManualPartition(PartitionKind.Primary, 2048, "NTFS", "Données", "D"), plan.Partitions[2]);
        Assert.True(plan.Partitions[3].IsWindows);

        // Revenir à une disposition automatique garde le découpage, désactivé.
        page.Disk.Layout = DiskLayoutChoice.UefiGptWithRecovery;
        Assert.False(host.Unattend.Fragments[0].Enabled);
        Assert.Equal(DiskLayoutKind.UefiGptWithRecovery, host.Unattend.DiskLayout);
        page.Disk.Layout = DiskLayoutChoice.Manual;
        Assert.Equal(4, page.Disk.Partitions.Count);
        Assert.Single(host.Unattend.Fragments);
    }

    [Fact]
    public async Task Les_partitions_manuelles_sont_controlees()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        page.Disk.Layout = DiskLayoutChoice.Manual;
        var rows = page.Disk.Partitions;
        var windows = rows.Single(r => r.IsWindows);

        page.Disk.MoveUpCommand.Execute(windows);
        Assert.Contains("dernière partition", page.Disk.PartitionIssue?.Message);
        windows.Size = "abc";
        Assert.True(windows.IsSizeInvalid);
        windows.Size = "80000";
        Assert.False(windows.IsSizeInvalid);
        Assert.Null(page.Disk.PartitionIssue);

        // Windows ne va que sur une partition.
        rows[0].IsWindows = true;
        Assert.False(windows.IsWindows);
        page.Disk.RemovePartitionCommand.Execute(rows[0]);
        Assert.Contains("Windows", page.Disk.PartitionIssue?.Message);
        rows[0].Kind = PartitionKind.Msr;
        Assert.Equal((null, "16", false), (rows[0].Format, rows[0].Size, rows[0].HasVolume));
    }

    [Fact]
    public async Task Partitions_manuelles_et_fragments_arrivent_dans_le_fichier_genere()
    {
        var preset = new Preset();
        preset.Unattend.Fragments.Add(new UnattendFragment { Name = "Fuseau", Pass = UnattendPass.Specialize, Xml = Component });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        page.Disk.Layout = DiskLayoutChoice.Manual;
        page.Disk.DiskId.Text = "2";
        page.Disk.AddPartitionCommand.Execute(null);
        page.Disk.Partitions.Single(p => p is { Kind: PartitionKind.Primary, IsWindows: false }).Label = "Atelier";

        page.SelectedTab = UnattendViewModel.PreviewTab;
        page.Preview.Kind = AnswerFileKind.Media;
        await page.Preview.Completion;

        Assert.Null(page.Preview.Error);
        var document = System.Xml.Linq.XDocument.Parse(page.Preview.Text!);
        System.Xml.Linq.XElement Setup() => document.Descendants().Single(e => e.Name.LocalName == "component"
            && (string?)e.Attribute("name") == "Microsoft-Windows-Setup" && (string?)e.Parent!.Attribute("pass") == "windowsPE");
        List<string> Values(string element, string child) =>
            Setup().Descendants().Where(e => e.Name.LocalName == element).Select(e => e.Elements().FirstOrDefault(c => c.Name.LocalName == child)?.Value ?? "-").ToList();
        Assert.Equal(["2"], Values("Disk", "DiskID"));
        Assert.Equal(["Primary", "EFI", "MSR", "Primary", "Primary"], Values("CreatePartition", "Type"));
        Assert.Equal(["Recovery", "System", "Atelier", "Windows"], Values("ModifyPartition", "Label"));
        Assert.Equal(["5"], Values("InstallTo", "PartitionID"));
        Assert.Contains("<TimeZone>UTC</TimeZone>", page.Preview.Text);
    }

    [Fact]
    public async Task Un_decoupage_inconnu_de_l_editeur_se_modifie_en_XML()
    {
        var preset = new Preset();
        preset.Unattend.Fragments.Add(new UnattendFragment { Name = "Autre", Pass = UnattendPass.Specialize, Xml = Component });
        preset.Unattend.Fragments.Add(new UnattendFragment
        {
            Name = "Deux disques",
            Pass = UnattendPass.WindowsPE,
            Xml = "<component name=\"Microsoft-Windows-Setup\"><DiskConfiguration><Disk><DiskID>0</DiskID></Disk><Disk><DiskID>1</DiskID></Disk></DiskConfiguration></component>",
        });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();

        Assert.True(page.Disk.IsXmlOnly);
        Assert.Equal(DiskLayoutChoice.Manual, page.Disk.Layout);
        Assert.False(page.Disk.HasDisk);
        page.Disk.EditXmlCommand.Execute(null);
        Assert.Equal(UnattendViewModel.FragmentsTab, page.SelectedTab);
        Assert.Equal("Deux disques", page.Fragments.Selected?.Name);
    }

    [Fact]
    public async Task Les_comptes_s_ajoutent_et_se_retirent()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();
        var accounts = page.Accounts;

        accounts.AddAccountCommand.Execute(null);
        accounts.AddAccountCommand.Execute(null);
        Assert.Equal(["Utilisateur", "Utilisateur2"], host.Unattend.LocalAccounts.Select(a => a.Name));
        accounts.Accounts[1].DisplayName.Text = "Atelier";
        accounts.Accounts[1].Description.Text = "Poste partagé";
        accounts.Accounts[1].IsAdministrator = !accounts.Accounts[1].IsAdministrator;
        var expected = accounts.Accounts[1].IsAdministrator;
        accounts.RemoveAccountCommand.Execute(accounts.Accounts[0]);

        var account = Assert.Single(host.Unattend.LocalAccounts);
        Assert.Equal(("Utilisateur2", "Atelier", "Poste partagé", expected), (account.Name, account.DisplayName, account.Description, account.IsAdministrator));

        accounts.AutoLogon = true;
        Assert.Equal("Utilisateur2", accounts.AutoLogonUser.Suggestion);
        accounts.AutoLogonUser.UseSuggestionCommand.Execute(null);
        Assert.Equal("Utilisateur2", host.Unattend.AutoLogon.Username);
        Assert.Null(accounts.AutoLogonUser.Suggestion);
    }

    [Fact]
    public async Task Plusieurs_commandes_changent_de_passe_ensemble()
    {
        var preset = new Preset();
        preset.Unattend.WinPECommands.Add(new UnattendCommand { CommandLine = "a" });
        preset.Unattend.WinPECommands.Add(new UnattendCommand { CommandLine = "b" });
        preset.Unattend.SpecializeCommands.Add(new UnattendCommand { CommandLine = "c" });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();

        page.Commands.Select(page.Commands.Items.Take(2));

        var batch = Assert.IsType<BatchEditViewModel>(page.Commands.Detail);
        Assert.Equal(("Passe", 0, true), (batch.StageLabel, batch.StageIndex, batch.Enabled));
        Assert.Null(batch.Timeout);
        Assert.Null(batch.ContinueOnError);
        batch.Enabled = false;
        batch.StageIndex = 2;
        Assert.Empty(host.Unattend.WinPECommands);
        Assert.All(host.Unattend.FirstLogonCommands, c => Assert.False(c.Enabled));
        Assert.Equal(["a", "b"], host.Unattend.FirstLogonCommands.Select(c => c.CommandLine));
        Assert.Single(host.Unattend.SpecializeCommands);
    }

    [Fact]
    public async Task Les_commandes_vont_dans_la_liste_de_leur_passe()
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();

        page.AddCommandCommand.Execute(UnattendPass.WindowsPE);
        page.AddCommandCommand.Execute(UnattendPass.OobeSystem);
        var command = Assert.IsType<SetupCommandViewModel>(page.Commands.Selected);
        command.CommandLine.Text = "cmd /c ver";
        command.Description.Text = "Version";
        command.RequiresUserInput = true;
        Assert.True(command.IsFirstLogon);
        Assert.Single(host.Unattend.WinPECommands);
        var stored = Assert.Single(host.Unattend.FirstLogonCommands);
        Assert.Equal(("cmd /c ver", "Version", true), (stored.CommandLine, stored.Description, stored.RequiresUserInput));

        command.Pass = UnattendPass.Specialize;
        command.WillReboot = "Always";
        Assert.Empty(host.Unattend.FirstLogonCommands);
        Assert.Equal("Always", Assert.Single(host.Unattend.SpecializeCommands).WillReboot);

        page.Commands.DuplicateCommand.Execute(null);
        Assert.Equal(2, host.Unattend.SpecializeCommands.Count);
        page.Commands.MoveUpCommand.Execute(null);
        page.Commands.MoveUpCommand.Execute(null);
        Assert.Equal(2, host.Unattend.WinPECommands.Count);
        page.Commands.RemoveCommand.Execute(null);
        Assert.Single(host.Unattend.WinPECommands);
    }

    [Fact]
    public async Task Un_redemarrage_inconnu_reste_visible_et_signale()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd /c ver", WillReboot = "Parfois" });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        var command = Assert.IsType<SetupCommandViewModel>(page.Commands.Items[0]);

        Assert.Equal("Parfois", command.WillReboot);
        Assert.Equal("Never, Always ou OnRequest attendu.", command.Reboot.Issue?.Message);
        command.WillReboot = null;
        await page.Check;
        Assert.Null(preset.Unattend.SpecializeCommands[0].WillReboot);
        Assert.Null(command.Reboot.Issue);
    }

    [Fact]
    public void Un_fragment_est_controle_pendant_la_saisie() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        var page = await host.OpenUnattendAsync();

        page.AddFragmentCommand.Execute(null);
        var fragment = Assert.IsType<FragmentViewModel>(page.Fragments.Selected);
        Assert.Equal(IssueSeverity.Error, fragment.Xml.Issue?.Severity);
        fragment.Xml.Text = "<component name=\"X\">\n</componen>";
        Assert.Equal("XML invalide, ligne 2.", fragment.Xml.Issue?.Message);
        Assert.NotNull(fragment.Attention);
        await page.Check;
        Assert.Equal("XML invalide, ligne 2.", fragment.Xml.Issue?.Message);

        fragment.Xml.Text = Component;
        await page.Check;
        Assert.Null(fragment.Xml.Issue);
        Assert.Equal("Microsoft-Windows-Shell-Setup", fragment.Summary);
        fragment.NameField.Text = "Fuseau";
        fragment.Pass = UnattendPass.OobeSystem;
        fragment.Enabled = false;
        var stored = Assert.Single(host.Unattend.Fragments);
        Assert.Equal(("Fuseau", UnattendPass.OobeSystem, false, Component), (stored.Name, stored.Pass, stored.Enabled, stored.Xml));
    });

    [Fact]
    public async Task Un_fichier_XML_s_importe_comme_fragment()
    {
        using var host = new UnattendHost();
        host.Inputs.AddText(@"D:\Presets\reseau.xml", $"<?xml version=\"1.0\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\">{Component}</settings></unattend>");
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\reseau.xml");
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\absent.xml");
        var page = await host.OpenUnattendAsync();

        page.ImportFragmentsCommand.Execute(null);
        page.ImportFragmentsCommand.Execute(null);

        Assert.Equal("reseau", Assert.Single(host.Unattend.Fragments).Name);
        Assert.Null(((FragmentViewModel)page.Fragments.Items[0]).Xml.Issue);
        Assert.Equal("error", Assert.Single(host.Dialogs.Messages).Kind);
    }

    [Fact]
    public async Task Les_remarques_sont_sous_leur_champ()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.ProductKey = "XXXXX";
        preset.Unattend.UILanguage = "francais";
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "A/B", Password = SecretValue.PromptAtBuild() });
        preset.Unattend.SpecializeCommands.Add(new UnattendCommand());
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();

        Assert.Equal("Clé invalide : 5 groupes de 5 caractères attendus.", page.General.ProductKey.Field.Issue?.Message);
        Assert.Contains("(NTL-UNATT-", page.General.ProductKey.Field.Issue?.Detail);
        Assert.NotNull(page.General.Languages[0].Field.Issue);
        Assert.NotNull(page.Accounts.Accounts[0].Name.Issue);
        Assert.NotNull(((SetupCommandViewModel)page.Commands.Items[0]).CommandLine.Issue);
        Assert.Null(page.PageIssue);
        Assert.Equal(IssueSeverity.Error, page.General.Attention?.Severity);
        Assert.NotNull(page.Accounts.Attention);
        Assert.NotNull(page.CommandsAttention);
        Assert.Null(page.Windows.Attention);
        Assert.Null(page.FragmentsAttention);

        page.General.ProductKey.Field.Text = string.Empty;
        await page.Check;
        Assert.Null(page.General.ProductKey.Field.Issue);

        page.WriteToMedia = false;
        await page.Check;
        Assert.NotNull(page.PageIssue);
    }

    [Fact]
    public async Task Un_fichier_existant_remplace_la_page()
    {
        using var host = new UnattendHost();
        host.Unattend.Enabled = true;
        host.Inputs.AddText(@"D:\Presets\mon.xml", $"<?xml version=\"1.0\" encoding=\"utf-8\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\">{Component}</settings></unattend>");
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\mon.xml");
        var page = await host.OpenUnattendAsync();

        page.General.CustomFile.ActionCommand!.Execute(null);
        page.SelectedTab = UnattendViewModel.PreviewTab;
        await page.Check;
        await page.Preview.Completion;

        Assert.Equal(@"{preset}\mon.xml", host.Unattend.CustomAnswerFile);
        Assert.Equal("Les autres réglages de cette page ne s'appliquent pas.", page.PageIssue?.Message);
        Assert.Contains("<TimeZone>UTC</TimeZone>", page.Preview.Text);

        page.General.CustomFile.Text = "absent.xml";
        await page.Preview.Completion;
        Assert.Null(page.Preview.Text);
        Assert.Equal("Fichier introuvable : absent.xml", page.Preview.Error);
        Assert.False(page.Preview.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task L_apercu_masque_les_mots_de_passe_et_suit_les_modifications()
    {
        var preset = new Preset();
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Atelier", Password = SecretValue.FromPlain("Secret-123") });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        Assert.Null(page.Preview.Text);

        page.SelectedTab = UnattendViewModel.PreviewTab;
        await page.Preview.Completion;
        Assert.Contains("<Name>Atelier</Name>", page.Preview.Text);
        Assert.DoesNotContain("Secret-123", page.Preview.Text);
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("Secret-123Password")), page.Preview.Text);

        page.Accounts.Accounts[0].Name.Text = "Bureau";
        await page.Preview.Completion;
        Assert.Contains("<Name>Bureau</Name>", page.Preview.Text);
        page.Preview.CopyCommand.Execute(null);
        Assert.Equal(page.Preview.Text, host.Host.Clipboard.Text);

        foreach (var kind in Enum.GetValues<AnswerFileKind>())
        {
            page.Preview.Kind = kind;
            await page.Preview.Completion;
            Assert.StartsWith("<?xml", page.Preview.Text);
            Assert.Null(page.Preview.Error);
        }
    }

    /// <summary>
    /// Une construction confie ces commandes à FirstLogon.ps1 ; le fichier enregistré depuis la page peut servir sans l'image construite : il
    /// les garde.
    /// </summary>
    [Fact]
    public async Task Le_fichier_affiche_et_enregistre_garde_les_commandes_de_premiere_session()
    {
        const string Line = @"cmd.exe /c echo session> C:\Essai\session.txt";
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.EmbedInImage = true;
        preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 1, CommandLine = Line, Description = "Témoin" });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        page.SelectedTab = UnattendViewModel.PreviewTab;

        foreach (var kind in Enum.GetValues<AnswerFileKind>())
        {
            page.Preview.Kind = kind;
            await page.Preview.Completion;
            Assert.Null(page.Preview.Error);
            Assert.Contains(SecurityElement.Escape(Line), page.Preview.Text);

            host.Dialogs.FilesToSave.Enqueue($@"D:\Sortie\{kind}.xml");
            await page.Preview.SaveCommand.ExecuteAsync(null);
            Assert.Contains(SecurityElement.Escape(Line), host.Files.Files[$@"D:\Sortie\{kind}.xml"]);
        }
    }

    [Fact]
    public async Task Enregistrer_demande_les_mots_de_passe_manquants()
    {
        var preset = new Preset();
        preset.Unattend.HidePasswords = false;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Atelier", Password = SecretValue.PromptAtBuild() });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        page.SelectedTab = UnattendViewModel.PreviewTab;
        await page.Preview.Completion;

        // Emplacement non choisi, puis mot de passe non saisi : rien n'est écrit.
        await page.Preview.SaveCommand.ExecuteAsync(null);
        host.Dialogs.FilesToSave.Enqueue(@"D:\Sortie\autounattend.xml");
        await page.Preview.SaveCommand.ExecuteAsync(null);
        Assert.Empty(host.Files.Files);
        Assert.Empty(host.Dialogs.Messages);

        host.Dialogs.FilesToSave.Enqueue(@"D:\Sortie\autounattend.xml");
        host.Dialogs.SecretAnswers.Enqueue("Secret-123");
        await page.Preview.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Secret-123", Assert.Single(host.Files.Files).Value);
        Assert.Equal("autounattend.xml enregistré", page.Preview.Saved);
        Assert.DoesNotContain("Secret-123", page.Preview.Text);
        Assert.False(page.Preview.IsSaving);
    }

    [Fact]
    public async Task Un_secret_illisible_est_signale_a_l_enregistrement()
    {
        var preset = new Preset();
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Atelier", Password = SecretValue.FromProtected("autre-pc", "???") });
        using var host = new UnattendHost(preset);
        var page = await host.OpenUnattendAsync();
        page.SelectedTab = UnattendViewModel.PreviewTab;
        await page.Preview.Completion;
        host.Dialogs.FilesToSave.Enqueue(@"D:\Sortie\autounattend.xml");

        await page.Preview.SaveCommand.ExecuteAsync(null);

        Assert.Equal("error", Assert.Single(host.Dialogs.Messages).Kind);
        Assert.Empty(host.Files.Files);
    }
}
