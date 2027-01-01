using System.Text.Json.Nodes;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Deployment.Fog.Publishing.FogPublishOutcome;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Publication d'un preset, sur un serveur FOG en mémoire (<see cref="FogServerModel"/>).</summary>
public sealed class FogPublisherTests : IDisposable
{
    private readonly FogServerModel _server = new();
    private readonly TempDirectory _temp = new();
    private readonly Preset _preset = new() { Name = "Poste standard" };
    private bool _account = true;

    public FogPublisherTests()
    {
        Fog.Enabled = true;
        Fog.ServerUrl = FakeFogServer.ServerUrl;
        Fog.ApiToken = SecretValue.FromPlain("fog_" + new string('a', 128));
        Fog.Publish.Enabled = true;
    }

    private FogOptions Fog => _preset.Deployment.Fog;

    public void Dispose()
    {
        _server.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task FullPreset_IsPreviewedThenPublished_AndASecondRunWritesNothing()
    {
        FullPreset();

        var preview = await PreviewAsync();
        Assert.True(preview.IsPreview);
        Assert.Empty(_server.Writes);
        Assert.All(preview.Items, i => Assert.True(i.Outcome is Created or Updated, i.ToString()));

        var published = await PublishAsync();
        Assert.False(published.HasFailures, string.Join('\n', published.Items));
        Assert.Equal(preview.Items.Select(i => (i.Kind, i.Name, i.Outcome)), published.Items.Select(i => (i.Kind, i.Name, i.Outcome)));

        _server.Writes.Clear();
        _server.Bodies.Clear();
        var again = await PublishAsync();
        AssertOnlyThePassword(again);
        Assert.Equal("PUT setting/", Assert.Single(_server.Writes)[..12]);
        Assert.Contains(Convert.ToBase64String("secret-domaine"u8), Assert.Single(_server.Bodies), StringComparison.Ordinal);
        AssertOnlyThePassword(await PreviewAsync());

        void AssertOnlyThePassword(FogPublishReport report)
        {
            var sent = Assert.Single(report.Items, i => i.Outcome != Unchanged);
            Assert.Equal(FogPublishKind.ActiveDirectory, sent.Kind);
            Assert.Equal("mot de passe envoyé", Assert.Single(sent.Changes).ToString());
        }
    }

    [Fact]
    public async Task FullPreset_LeavesTheServerReadyToDeploy()
    {
        FullPreset();
        await PublishAsync();

        var image = _server.Named("image", "Poste standard");
        Assert.Equal(10, (int)image["osID"]!);
        Assert.Equal(6, (int)image["compress"]!);
        var snapin = _server.Named("snapin", "Lecteur");
        Assert.Equal("1", snapin["isEnabled"]!.ToString());
        Assert.Equal("1", snapin["packtype"]!.ToString());
        Assert.Equal("windows", snapin["os"]!.ToString());
        Assert.Contains("3010=reboot", snapin["returnCodes"]!.ToString(), StringComparison.Ordinal);
        var group = _server.Named("group", "Salle 1");
        Assert.Equal("loglevel=4", group["kernelArgs"]!.ToString());
        Assert.Equal([(int)snapin["id"]!], _server.GroupSnapins[(int)group["id"]!]);

        Assert.Equal("corp.example.test", _server.Setting("FOG_AD_DEFAULT_DOMAINNAME"));
        Assert.Equal("jonction", _server.Setting("FOG_AD_DEFAULT_USER"));
        Assert.Equal(Convert.ToBase64String("secret-domaine"u8), _server.Setting("FOG_AD_DEFAULT_PASSWORD"));

        var media = Assert.Single(_server.WinPE);
        Assert.Equal("ntlike.winpe", media.Value.Name);
        Assert.Equal(3, media.Value.Files.Count);
        Assert.Equal(media.Key, (int)_server.Named("pxemenuoptions", "ntlike.winpe")["winpeID"]!);

        var profile = _server.Named("regprofile", "Poste standard");
        Assert.Equal("PC-***", profile["mask"]!.ToString());
        Assert.Equal((int)image["id"]!, (int)profile["imageID"]!);
        Assert.Equal([(int)_server.Named("group", "Inscrits")["id"]!], _server.ProfileGroups[(int)profile["id"]!]);
        var entry = _server.Named("pxemenuoptions", "fog.reg.ntlike");
        Assert.True((bool)entry["default"]!);
        Assert.Equal(0, (int)entry["parent"]!);
        Assert.Equal("10", _server.Setting("FOG_PXE_MENU_TIMEOUT"));
        Assert.Equal("refind_efi", _server.Setting("FOG_EFI_BOOT_EXIT_TYPE"));
    }

    [Fact]
    public async Task Secrets_AreNeverInTheReport()
    {
        FullPreset();
        var lines = new List<string>();
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync(), await PublishAsync() })
        {
            lines.AddRange(report.Items.SelectMany(i => i.Changes.Select(c => c.ToString()).Concat(i.Notes).Concat(i.Warnings).Append(i.ToString())));
        }

        Assert.DoesNotContain(lines, l => l.Contains("secret-domaine", StringComparison.Ordinal) || l.Contains("mot-de-passe-web", StringComparison.Ordinal) || l.Contains("fog_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExistingImage_KeepsTheSettingsThePresetDoesNotGive()
    {
        var id = _server.Add("image", new JsonObject { ["name"] = "Poste standard", ["osID"] = 9, ["imageTypeID"] = 2, ["compress"] = 19, ["path"] = "ancien", ["isEnabled"] = "0" });
        Fog.PartitionTypeId = 3;
        Fog.StorageGroupId = 4;

        var item = Assert.Single((await PublishAsync()).Items);

        Assert.Equal(Updated, item.Outcome);
        Assert.Equal(["système", "partitions", "groupe de stockage"], item.Changes.Select(c => c.Label));
        Assert.Contains("désactivée sur le serveur", item.Notes);
        var image = _server.Named("image", "Poste standard");
        Assert.Equal((2, 19, "ancien"), ((int)image["imageTypeID"]!, (int)image["compress"]!, image["path"]!.ToString()));
        Assert.Equal((10, 3), ((int)image["osID"]!, (int)image["imagePartitionTypeID"]!));
        Assert.Equal([(id, 1), (id, 4)], _server.All("imageassociation").Select(a => ((int)a["imageID"]!, (int)a["storagegroupID"]!)));
        Assert.False((await PublishAsync()).HasChanges);
    }

    /// <summary>FOG capture dans le groupe principal, et met d'abord une nouvelle image dans son premier groupe.</summary>
    [Fact]
    public async Task NewImage_HasTheRequestedStorageGroupAsItsMainOne()
    {
        Fog.StorageGroupId = 4;

        Assert.Equal(Created, Assert.Single((await PublishAsync()).Items).Outcome);

        var main = Assert.Single(_server.All("imageassociation"), a => a["primary"]!.ToString() is "true" or "1");
        Assert.Equal(4, (int)main["storagegroupID"]!);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task Snapin_IsSentAgainOnlyWhenItsFilesChange()
    {
        var installer = Software("Lecteur", "version 1");
        await PublishAsync();
        var first = _server.Named("snapin", "Lecteur")["file"]!.ToString();
        _server.Writes.Clear();

        File.SetLastWriteTimeUtc(installer, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.False((await PublishAsync()).HasChanges);
        Assert.Empty(_server.Writes);

        File.WriteAllText(installer, "version 2");
        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Snapin);
        Assert.Equal("fichier", Assert.Single(item.Changes).Label);
        Assert.Equal(["POST storagegroup/1/uploadsnapinfiles", "PUT snapin/" + item.Id], _server.Writes);
        Assert.NotEqual(first, _server.Named("snapin", "Lecteur")["file"]!.ToString());
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task Snapin_BuiltByThePlan_IsTheSameAsItsFiles()
    {
        var installer = Software("Lecteur", "contenu");
        await PublishAsync();
        Fog.GenerateSnapins = true;
        var action = Assert.Single(FogSnapinPlanner.CreateArtifacts(Deploy.Global(_preset)).ActionsOf<FogSnapinPackAction>());
        await action.WriteAsync(static path => OperatingSystem.IsWindows() ? path : path.Replace('\\', '/'), _temp.Combine("Lecteur.zip"));

        // Le paquet de la construction suffit : le fichier d'origine peut avoir disparu.
        File.Delete(installer);
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, _preset, new FogPublishInputs { SnapinsDirectory = _temp.FullName });
        Assert.Equal(Unchanged, Assert.Single((await publisher.PreviewAsync()).Items, i => i.Kind == FogPublishKind.Snapin).Outcome);
    }

    [Fact]
    public async Task Snapin_FollowsTheRestartOfTheSoftware()
    {
        Software("Lecteur", "contenu");
        var software = Assert.Single(_preset.PostSetup.Software);
        software.RestartAfter = RestartBehavior.Always;
        await PublishAsync();
        Assert.Equal("1", _server.Named("snapin", "Lecteur")["reboot"]!.ToString());
        Assert.False((await PublishAsync()).HasChanges);

        software.RestartAfter = RestartBehavior.WhenRequested;
        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Snapin);
        Assert.Equal(["redémarrage", "fichier"], item.Changes.Select(c => c.Label));
        Assert.Contains(_server.Named("snapin", "Lecteur")["reboot"]!.ToString(), new[] { "0", "false" });
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task Snapin_FromTheInternet_IsCompletedOnceItsInstallerIsThere()
    {
        Fog.Publish.UploadSnapins = true;
        _preset.PostSetup.Software.Add(new SoftwareItem { Name = "En ligne", Kind = SoftwareKind.Exe, Source = "https://exemple.invalid/outil.exe", Embed = true });

        var first = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Snapin);
        Assert.Equal(Created, first.Outcome);
        Assert.Contains("installateur non récupéré", Assert.Single(first.Warnings), StringComparison.Ordinal);

        var inputs = new FogPublishInputs { Build = 26200, WorkspaceDirectory = _temp.FullName };
        var download = Assert.Single(FogSnapinPackage.List(inputs.CreateContext(_preset))).Download!;
        var folder = Directory.CreateDirectory(inputs.Expand(download.Directory)).FullName;
        File.WriteAllText(Path.Combine(folder, "outil.exe"), "installateur");
        File.WriteAllText(folder + ".pret", "x");
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, _preset, inputs);
        var second = (await publisher.PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Snapin);
        Assert.Equal("fichier", Assert.Single(second.Changes).Label);
        Assert.Empty(second.Warnings);
    }

    /// <summary>Le rapport des ordinateurs passe par FOG même quand les logiciels sont installés autrement.</summary>
    [Fact]
    public async Task ComputerReport_IsPublishedWithoutTheOtherSnapins_AndJoinsTheGroups()
    {
        _preset.PostSetup.Software.Add(new SoftwareItem { Name = "Lecteur", Kind = SoftwareKind.Winget, PackageId = "Editeur.Lecteur" });
        _preset.PostSetup.Report.Enabled = true;
        Fog.Publish.UploadSnapins = false;
        Fog.Publish.Groups.Add("Salle 1");

        var item = Assert.Single((await PublishAsync()).Items, i => i.Kind == FogPublishKind.Snapin);

        Assert.Equal(("NTLike - Rapport - Poste standard", Created), (item.Name, item.Outcome));
        var snapin = _server.Named("snapin", item.Name);
        Assert.Contains("1618=retry", snapin["returnCodes"]!.ToString(), StringComparison.Ordinal);
        Assert.Equal([(int)snapin["id"]!], _server.GroupSnapins[(int)_server.Named("group", "Salle 1")["id"]!]);
        Assert.False((await PublishAsync()).HasChanges);
        Assert.Contains("Snapin « NTLike - Rapport - Poste standard »", FogPublishPlanner.Describe(_preset));

        _preset.PostSetup.Report.SendToFog = false;
        Assert.DoesNotContain((await PreviewAsync()).Items, i => i.Kind == FogPublishKind.Snapin);
    }

    [Fact]
    public async Task SoftwareThatCannotBeASnapin_IsReported()
    {
        Fog.Publish.UploadSnapins = true;
        _preset.PostSetup.Software.Add(new SoftwareItem { Name = "Sans fichier", Kind = SoftwareKind.Msi });

        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Snapin);
        Assert.Equal(("Sans fichier", Skipped), (item.Name, item.Outcome));
        Assert.Equal("indiquez un fichier local ou une URL https.", Assert.Single(item.Warnings));

        var context = Deploy.Global(_preset);
        Assert.Single(FogPublishPlanner.Publish(context));
        Assert.Contains("NTL-FOG-023", context.Codes());
        Assert.Contains(context.Issues, i => i.Severity == Validation.IssueSeverity.Error && i.Path == "postSetup.software[0].source");
    }

    [Fact]
    public async Task MissingInstaller_FailsAlone_AndTheNextRunResumes()
    {
        var installer = Software("Lecteur", "contenu");
        Software("Bureautique", "autre contenu");
        File.Delete(installer);

        var first = await PublishAsync();
        Assert.True(first.HasFailures);
        Assert.Equal([Created, Failed, Created], first.Items.Select(i => i.Outcome));
        Assert.Contains("fichier introuvable", first.Items[1].Error, StringComparison.Ordinal);

        File.WriteAllText(installer, "contenu");
        Assert.Equal([Unchanged, Created, Unchanged], (await PublishAsync()).Items.Select(i => i.Outcome));
    }

    [Fact]
    public async Task ServerError_FailsOneElement_AndCancellationStopsAll()
    {
        Fog.Publish.Groups.Add("Salle 1");
        _server.Intercept = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/image", StringComparison.Ordinal)
            ? FakeFogServer.Problem(System.Net.HttpStatusCode.Forbidden, "auth.scope_missing", "Forbidden")
            : null;
        Assert.Equal([Failed, Created], (await PublishAsync()).Items.Select(i => i.Outcome));

        using var source = new CancellationTokenSource();
        _server.Intercept = r =>
        {
            source.Cancel();
            return null;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using var client = _server.Client();
            using var publisher = Publisher(client);
            await publisher.PublishAsync(cancellationToken: source.Token);
        });
    }

    [Fact]
    public async Task LostConnection_StopsThePublication()
    {
        _server.Intercept = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "coupure");

        await Assert.ThrowsAsync<FogConnectionException>(PublishAsync);
    }

    /// <summary>FOG 1.8.1 ne lit pas les réglages du groupe au démarrage : la règle du disque va sur chaque hôte.</summary>
    [Fact]
    public async Task GroupHosts_GetTheDiskOfTheRule_AndKeepTheirOtherArguments()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        var image = _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        foreach (var name in new[] { "PC-1", "PC-2", "PC-3", "PC-4", "AUTRE" })
        {
            _server.AddHost(name, name == "AUTRE" ? null : group);
            _server.Named("host", name)["imageID"] = image;
        }

        _server.Named("host", "PC-2")["kernelArgs"] = "acpi=off largesize=1";
        _server.Named("host", "PC-3")["kernelArgs"] = "smallsize=1";
        _server.Named("host", "PC-4")["kernelDevice"] = "/dev/nvme0n1";
        Assert.Equal(Unchanged, Assert.Single((await PublishAsync()).Items).Outcome);

        Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest, UsedDisk = UsedDiskAction.Ask };
        var preview = Assert.Single((await PreviewAsync()).Items);
        Assert.Equal("disque : le plus petit pour 2 hôtes", Assert.Single(preview.Changes).ToString());
        Assert.Contains("un disque déjà employé est effacé", Assert.Single(preview.Warnings), StringComparison.Ordinal);
        Assert.Empty(_server.Writes);

        Assert.Equal(Updated, Assert.Single((await PublishAsync()).Items).Outcome);
        Assert.Equal(["smallsize=1", "acpi=off smallsize=1", "smallsize=1", null, null], _server.All("host").Select(h => h["kernelArgs"]?.ToString()));
        Assert.Equal("/dev/nvme0n1", _server.Named("host", "PC-4")["kernelDevice"]!.ToString());
        Assert.Equal(Unchanged, Assert.Single((await PublishAsync()).Items).Outcome);

        Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["S64D", "ZN1"] };
        Assert.Equal("disque : S64D,ZN1 pour 4 hôtes", Assert.Single(Assert.Single((await PublishAsync()).Items).Changes).ToString());
        Assert.All(_server.All("host").Take(4), h => Assert.Equal("S64D,ZN1", h["kernelDevice"]!.ToString()));
        Assert.Equal("acpi=off", _server.Named("host", "PC-2")["kernelArgs"]!.ToString());
    }

    /// <summary>Revenir au disque choisi par FOG n'efface pas la règle déjà publiée sur les hôtes : la publication le dit.</summary>
    [Fact]
    public async Task GroupHosts_ThatKeepAnOldDiskRule_AreAnnounced()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        var image = _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        foreach (var name in new[] { "PC-1", "PC-2", "PC-3" })
        {
            _server.AddHost(name, group);
            _server.Named("host", name)["imageID"] = image;
        }

        _server.Named("host", "PC-3")["kernelDevice"] = "/dev/sda";
        Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
        Assert.Equal(Updated, Assert.Single((await PublishAsync()).Items).Outcome);

        Fog.Publish.TargetDisk = new();
        foreach (var item in new[] { Assert.Single((await PreviewAsync()).Items), Assert.Single((await PublishAsync()).Items) })
        {
            Assert.Equal("Règle de disque gardée par 2 hôtes : retirez-la de leur fiche FOG pour laisser FOG choisir.", Assert.Single(item.Warnings));
            Assert.Empty(item.Changes);
        }

        Assert.Equal(["smallsize=1", "smallsize=1"], _server.All("host").Take(2).Select(h => h["kernelArgs"]?.ToString()));

        // La même règle demandée par les arguments du preset est voulue.
        Fog.Publish.GroupKernelArguments = "smallsize=1";
        Assert.Empty(Assert.Single((await PreviewAsync()).Items).Warnings);
        Fog.Publish.GroupKernelArguments = null;
        _server.Named("host", "PC-1")["kernelArgs"] = "acpi=off";
        _server.Named("host", "PC-2")["kernelArgs"] = null;
        Assert.Empty(Assert.Single((await PublishAsync()).Items).Warnings);
        _server.Named("host", "PC-2")["kernelDevice"] = "S64D,ZN1";
        Assert.Contains("par 1 hôte :", Assert.Single(Assert.Single((await PublishAsync()).Items).Warnings), StringComparison.Ordinal);
    }

    /// <summary>Les arguments donnés au groupe n'atteignent pas ses postes : ils sont écrits sur chacun, sans toucher aux siens.</summary>
    [Fact]
    public async Task GroupHosts_GetTheKernelArgumentsOfTheGroup()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1", ["kernelArgs"] = "loglevel=4 acpi=off" });
        foreach (var name in new[] { "PC-1", "PC-2", "PC-3", "PC-4" })
        {
            _server.AddHost(name, group);
        }

        _server.Named("host", "PC-2")["kernelArgs"] = "loglevel=7 nomodeset largesize=1";
        _server.Named("host", "PC-3")["kernelArgs"] = " acpi=off  loglevel=4";
        _server.Named("host", "PC-4")["kernelDevice"] = "/dev/sdb";
        Fog.Publish.GroupKernelArguments = " loglevel=4 acpi=off ";

        var preview = Assert.Single((await PreviewAsync()).Items);
        Assert.Equal("arguments des hôtes : « loglevel=4 acpi=off » pour 3 hôtes", Assert.Single(preview.Changes).ToString());
        Assert.Empty(_server.Writes);
        Assert.Equal(Updated, Assert.Single((await PublishAsync()).Items).Outcome);
        Assert.Equal(["loglevel=4 acpi=off", "nomodeset largesize=1 loglevel=4 acpi=off", " acpi=off  loglevel=4", "loglevel=4 acpi=off"], Arguments());
        Assert.Equal(Unchanged, Assert.Single((await PublishAsync()).Items).Outcome);

        // Avec une règle du disque : les deux ensemble, sauf pour le poste dont le disque est déjà choisi.
        Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
        Assert.Equal("disque : le plus petit pour 3 hôtes", Assert.Single(Assert.Single((await PublishAsync()).Items).Changes).ToString());
        Assert.Equal(["loglevel=4 acpi=off smallsize=1", "nomodeset loglevel=4 acpi=off smallsize=1", "acpi=off loglevel=4 smallsize=1", "loglevel=4 acpi=off"], Arguments());
        Assert.Equal(Unchanged, Assert.Single((await PublishAsync()).Items).Outcome);

        IEnumerable<string?> Arguments() => _server.All("host").Select(h => h["kernelArgs"]?.ToString());
    }

    [Fact]
    public async Task GroupHosts_ADiskThatFogDidNotSave_IsAFailure()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Largest };
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.AddHost("PC-1", group);
        _server.Intercept = r => r.RequestUri!.AbsolutePath.EndsWith("/host/join", StringComparison.Ordinal) ? new HttpResponseMessage(System.Net.HttpStatusCode.Accepted) : null;

        Assert.Contains("n'a pas confirmé le disque", Assert.Single((await PublishAsync()).Items).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GroupHosts_IncompleteInventoryDoesNotGiveTheImageToAnUnknownMember()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.AddHost("PC-1", group);
        _server.Add("groupassociation", new JsonObject { ["groupID"] = group, ["hostID"] = 4567 });

        var preview = Assert.Single((await PreviewAsync()).Items);
        var published = Assert.Single((await PublishAsync()).Items);

        Assert.Equal(Failed, preview.Outcome);
        Assert.Equal(Failed, published.Outcome);
        Assert.Contains("4567", published.Error, StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
        Assert.Equal(0, (int)_server.Named("host", "PC-1")["imageID"]!);
    }

    /// <summary>FOG liste deux fois un hôte à deux adresses principales, ou que l'inscription d'une machine décale d'une page à l'autre.</summary>
    [Fact]
    public async Task GroupHosts_AHostListedTwiceStopsNothing_AndOnlyTheMembersAreRead()
    {
        Fog.Publish.CreateImage = false;
        var image = _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        for (var g = 1; g <= 2; g++)
        {
            Fog.Publish.Groups.Add($"Salle {g}");
            var group = _server.Add("group", new JsonObject { ["name"] = $"Salle {g}" });
            for (var h = 0; h < 120; h++)
            {
                _server.AddHost($"PC-{g}-{h}", group);
            }
        }

        var other = _server.AddHost("AUTRE");
        foreach (var name in new[] { "PC-1-0", "PC-1-1", "AUTRE" })
        {
            var host = _server.Named("host", name);
            _server.Add("host", (JsonObject)host.DeepClone(), (int)host["id"]!);
        }

        var reads = new List<string>();
        _server.Intercept = r =>
        {
            if (r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/host", StringComparison.Ordinal))
            {
                reads.Add(Uri.UnescapeDataString(r.RequestUri.Query));
            }

            return null;
        };

        var report = await PublishAsync();

        Assert.False(report.HasFailures, string.Join('\n', report.Items));
        Assert.All(_server.All("host").Where(h => (int)h["id"]! != other), h => Assert.Equal(image, (int)h["imageID"]!));
        Assert.Equal(8, reads.Count);
        Assert.All(reads, q => Assert.Contains("filter=id=", q, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroupHosts_UnreadableMemberPreventsTheImageAndDomainWrites(bool wrongId)
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupActiveDirectory = true;
        Domain();
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.AddHost("PC-1", group);
        var second = _server.AddHost("PC-2", group);
        _server.Intercept = r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/host/" + second, StringComparison.Ordinal)
            ? wrongId ? FakeFogServer.Json("""{"id":4567}""") : FakeFogServer.Problem(System.Net.HttpStatusCode.NotFound, "resource.not_found", "Not Found")
            : null;

        Assert.True((await PreviewAsync()).HasFailures);
        var failed = Assert.Single((await PublishAsync()).Items);

        Assert.Equal(Failed, failed.Outcome);
        Assert.DoesNotContain("secret-domaine", failed.ToString(), StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
        _server.Intercept = null;
        Assert.False((await PublishAsync()).HasFailures);
        Assert.Equal("1", _server.Named("host", "PC-2")["useAD"]!.ToString());
    }

    [Fact]
    public async Task GroupHosts_IgnoredImageUpdateIsDetectedBeforeJoiningTheDomain()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupActiveDirectory = true;
        Domain();
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.AddHost("PC-1", group);
        _server.Intercept = r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/group/" + group, StringComparison.Ordinal)
            ? FakeFogServer.Json(_server.Named("group", "Salle 1").ToJsonString())
            : null;

        var item = Assert.Single((await PublishAsync()).Items);

        Assert.Equal(Failed, item.Outcome);
        Assert.Contains("image", item.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0", _server.Named("host", "PC-1")["useAD"]!.ToString());
        Assert.Empty(_server.Writes);
        _server.Intercept = null;
        Assert.False((await PublishAsync()).HasFailures);
        _preset.Domain.Password = null;
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupHosts_ReceiveTheImageTheSnapinsAndTheDomain(bool account)
    {
        _account = account;
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.GroupSnapins[group] = [];
        _server.AddHost("PC-1", group);
        _server.AddHost("PC-2", group);
        _server.AddHost("AUTRE");
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupActiveDirectory = true;
        Software("Lecteur", "contenu");
        Domain();

        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Group);

        Assert.Equal(Updated, item.Outcome);
        Assert.Contains(item.Changes, c => c.ToString().Contains("2 hôtes", StringComparison.Ordinal));
        var image = (int)_server.Named("image", "Poste standard")["id"]!;
        var host = _server.Named("host", "PC-2");
        Assert.Equal(image, (int)host["imageID"]!);
        Assert.Equal("1", host["useAD"]!.ToString());
        Assert.Equal("OU=Postes,DC=corp,DC=example,DC=test", host["ADOU"]!.ToString());
        Assert.Equal("secret-domaine", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(host["ADPass"]!.ToString())));
        Assert.Equal(0, (int)_server.Named("host", "AUTRE")["imageID"]!);
        Assert.Single(_server.GroupSnapins[group]);
        _preset.Domain.Password = null;
        Assert.False((await PublishAsync()).HasChanges);
    }

    /// <summary>Même règle que « Appliquer aux postes » : pas de compte d'ordinateur sous un nom provisoire.</summary>
    [Fact]
    public async Task GroupHosts_WaitForTheirNameBeforeTheDomain()
    {
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        Named("PC-ACCUEIL", "a4:bb:cc:00:00:01");
        Named("UCA4BBCC000002", "a4:bb:cc:00:00:02");
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupActiveDirectory = true;
        Domain();
        (_preset.Unattend.Enabled, _preset.Unattend.ComputerNameMode, _preset.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        _preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;

        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Group);

        Assert.Contains("Sans domaine tant que leur nom n'est pas donné : PC-ACCUEIL.", item.Warnings);
        Assert.Equal(("0", "1"), (_server.Named("host", "PC-ACCUEIL")["useAD"]!.ToString(), _server.Named("host", "UCA4BBCC000002")["useAD"]!.ToString()));

        void Named(string name, string mac)
        {
            _server.AddHost(name, group);
            (_server.Named("host", name)["primac"], _server.Named("host", name)["macs"]) = (mac, new JsonArray(mac));
        }
    }

    [Fact]
    public async Task GroupHosts_ReceiveAChangedPassword()
    {
        var group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.GroupSnapins[group] = [];
        _server.AddHost("PC-1", group);
        _server.AddHost("PC-2", group);
        _server.AddHost("AUTRE");
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupActiveDirectory = true;
        Domain();
        await PublishAsync();

        _preset.Domain.Password = SecretValue.FromPlain("nouveau-secret");
        Assert.True((await PreviewAsync()).HasChanges);
        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Group);

        Assert.Equal("Groupe « Salle 1 » : mis à jour (mot de passe envoyé)", item.ToString());
        foreach (var name in new[] { "PC-1", "PC-2" })
        {
            Assert.Equal(Convert.ToBase64String("nouveau-secret"u8), _server.Named("host", name)["ADPass"]!.ToString());
        }

        Assert.Null(_server.Named("host", "AUTRE")["ADPass"]);
        _server.Probes.Clear();
        Assert.Empty((await CheckAsync()).Problems);
        Assert.Equal(["PUT host/join"], _server.Probes);
    }

    [Theory]
    [InlineData("MAC", "ntlike.reg.ntlike")]
    [InlineData("PC-***", "fog.reg.ntlike")]
    public async Task MissingImage_BlocksImmediateRegistrationAndTheExistingMenuEntry(string mask, string entry)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = mask;
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = entry;
        Fog.Menu.TimeoutSeconds = 1;
        _server.Add("image", new JsonObject { ["name"] = "Ancienne" }, id: 43);
        _server.Named("setting", "FOG_QUICKREG_IMG_ID")["value"] = "43";
        _server.Add("pxemenuoptions", new JsonObject { ["name"] = entry, ["default"] = false, ["parent"] = 0 });

        var (problems, warnings) = await CheckAsync();
        var preview = await PreviewAsync();
        var result = await PublishAsync();

        Assert.Equal([Failed, Skipped], preview.Items.Select(i => i.Outcome));
        Assert.Equal([Failed, Skipped], result.Items.Select(i => i.Outcome));
        var registration = result.Items[0];
        Assert.Equal(FogPublishKind.Registration, registration.Kind);
        Assert.Contains("Poste standard", registration.Error, StringComparison.Ordinal);
        Assert.Equal(preview.Items[0].Error, registration.Error);
        Assert.Equal($"{registration.Title} : {registration.Error}", Assert.Single(problems));
        Assert.Contains("menu PXE", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
        Assert.Empty(_server.All("regprofile"));
        Assert.Equal("43", _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.False((bool)_server.Named("pxemenuoptions", entry)["default"]!);
    }

    /// <summary>La capture d'un Windows vient après la publication : l'inscription a besoin de la définition de l'image tout de suite.</summary>
    [Theory]
    [InlineData(FogCaptureMethod.Machine, false)]
    [InlineData(FogCaptureMethod.Direct, true)]
    public async Task CaptureAfterThePublication_GetsItsImageEvenWithoutTheOption(FogCaptureMethod method, bool hasAccess)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Capture.Enabled = true;
        Fog.Capture.Method = method;
        Fog.OsId = FogOperatingSystems.Windows11;
        (Fog.Ssh.Enabled, Fog.Ssh.UserName) = (hasAccess, "fogadmin");
        SetAccount();

        var steps = DeploymentPlanner.CreateArtifacts(Deploy.Global(_preset)).ToList();
        var action = steps.ActionsOf<FogPublishAction>().Single();
        Assert.True(steps.FindIndex(s => s.Actions.Contains(action)) < steps.FindIndex(s => s.Actions.Any(a => a is FogCaptureAction or PublishFogImageAction)));
        var observer = new RecordingObserver();
        var result = await new PlanExecutor(new FakeProcessRunner(), new InMemoryFileSystem(), new FakeDismService(), services: new Services(_server))
            .ExecuteAsync(TestPlans.Plan([.. steps.Where(s => s.Actions.Contains(action))]), null, observer);

        Assert.True(result.Success, result.Error);
        Assert.Contains("Image « Poste standard » : créée (nécessaire à la capture qui suit)", observer.Outputs);
        var image = Assert.Single(_server.All("image"));
        Assert.Equal(image["id"]!.ToString(), _server.Setting("FOG_QUICKREG_IMG_ID"));

        // La commande des scripts exportés fait de même, sans jamais retoucher une image existante.
        image["osID"] = 9;
        Assert.False((await PublishAsync()).HasChanges);
        Assert.Equal(9, (int)image["osID"]!);
        _server.All("image").Single()["name"] = "Autre";
        var preview = (await PreviewAsync()).Items[0];
        Assert.Equal((FogPublishKind.Image, "Image « Poste standard » : à créer (nécessaire à la capture qui suit)"), (preview.Kind, preview.ToString()));
    }

    [Fact]
    public async Task CaptureThatSendsNothing_DoesNotCreateTheImage()
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Capture.Enabled = true;
        Fog.Capture.Method = FogCaptureMethod.Direct;
        Fog.Ssh.Enabled = false;

        Assert.Equal(Failed, Assert.Single((await PublishAsync()).Items).Outcome);
        Assert.Empty(_server.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedImagePublication_BlocksRegistrationUntilRetry(bool update)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.DefaultForUnknownHosts = true;
        _server.Named("setting", "FOG_QUICKREG_IMG_ID")["value"] = "43";
        if (update)
        {
            _server.Add("image", new JsonObject { ["name"] = "Poste standard", ["osID"] = 9 }, id: 44);
        }

        _server.Denied.Add(update ? "PUT image/44" : "POST image");
        Assert.False((await PreviewAsync()).HasFailures);
        Assert.Equal([Failed, Failed], (await PublishAsync()).Items.Select(i => i.Outcome));
        Assert.Empty(_server.Writes);
        Assert.Equal("43", _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));

        _server.Denied.Clear();
        Assert.False((await PublishAsync()).HasFailures);
        Assert.Equal(_server.Named("image", "Poste standard")["id"]!.ToString(), _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal("1", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.False((await PublishAsync()).HasChanges);
    }

    /// <summary>
    /// Une publication s'arrête après n'importe quelle écriture : coupée là, ou un refus isolé puis la suite. Un poste inconnu ne
    /// reçoit jamais l'ancienne image, et l'inscription ne devient le choix par défaut qu'avec la nouvelle.
    /// </summary>
    [Theory]
    [InlineData("MAC", "ntlike.reg.ntlike", true)]
    [InlineData("MAC", "ntlike.reg.ntlike", false)]
    [InlineData("PC-***", "fog.reg.ntlike", true)]
    [InlineData("PC-***", "fog.reg.ntlike", false)]
    public async Task InterruptedPublication_NeverDeploysThePreviousImage(string mask, string entry, bool cut)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = mask;
        Fog.Registration.DefaultForUnknownHosts = true;
        Fog.Registration.Groups.Add("Salle 1");
        SetAccount();
        for (var allowed = 0; ; allowed++)
        {
            using var server = new FogServerModel();
            server.Add("image", new JsonObject { ["name"] = "Ancienne", ["osID"] = 9 }, id: 43);
            server.Named("setting", "FOG_QUICKREG_IMG_ID")["value"] = "43";
            var stopped = false;
            server.Intercept = request =>
            {
                if (cut && stopped)
                {
                    throw new HttpRequestException("Connexion coupée.");
                }

                if (stopped || request.Method == HttpMethod.Get || request.RequestUri!.Query.Contains("sub=login", StringComparison.Ordinal) || server.Writes.Count < allowed)
                {
                    return null;
                }

                stopped = true;
                return cut ? throw new HttpRequestException("Connexion coupée.") : FakeFogServer.Problem(System.Net.HttpStatusCode.InternalServerError, "server.error", "Refusé");
            };

            using var client = server.Client();
            using var publisher = new FogPublisher(client, _preset, new FogPublishInputs { Build = 26200 }, signIn: async _ => await server.SignInAsync());
            var failed = false;
            try
            {
                failed = (await publisher.PublishAsync()).HasFailures;
            }
            catch (Exception ex) when (ex is FogApiException or HttpRequestException)
            {
                failed = true;
            }

            Assert.Equal(stopped, failed);
            var state = $"{allowed} écritures : {string.Join(", ", server.Writes)}";
            var image = server.All("image").FirstOrDefault(i => i["name"]!.ToString() == "Poste standard")?["id"]?.ToString();
            var assigned = server.Setting("FOG_QUICKREG_IMG_ID") == image;
            Assert.True(assigned || (server.Setting("FOG_QUICKREG_IMG_WHEN_REG"), server.Setting("FOG_QUICKREG_AUTOPOP")) == ("0", "0"), state);
            Assert.All(server.All("regprofile"), p => Assert.True(image is not null && p["imageID"]?.ToString() == image, state));
            var chosen = server.All("pxemenuoptions").FirstOrDefault(e => e["name"]!.ToString() == entry)?["default"]?.ToString() is "true" or "1";
            Assert.True(!chosen || assigned || server.All("regprofile").Count == 1, state);
            if (!stopped)
            {
                Assert.True(chosen, state);
                Assert.InRange(allowed, 3, 40);
                return;
            }
        }
    }

    [Theory]
    [InlineData("MAC", "ntlike.reg.ntlike")]
    [InlineData("PC-***", "fog.reg.ntlike")]
    public async Task RegistrationGroup_CreationFailureBlocksRegistrationAndMenuUntilRetry(string mask, string entry)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = mask;
        Fog.Registration.Groups.Add("Salle 1");
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = entry;
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        _server.Named("setting", "FOG_QUICKREG_GROUP_ASSOC")["value"] = "43";
        _server.Denied.Add("POST group");

        Assert.False((await PreviewAsync()).HasFailures);
        var result = await PublishAsync();

        Assert.Equal([Failed, Failed, Skipped], result.Items.Select(i => i.Outcome));
        Assert.Contains("Salle 1", result.Items[1].Error, StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
        Assert.Equal("43", _server.Setting("FOG_QUICKREG_GROUP_ASSOC"));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.Empty(_server.All("regprofile"));

        _server.Denied.Clear();
        Assert.False((await PublishAsync()).HasFailures);
        var group = (int)_server.Named("group", "Salle 1")["id"]!;
        if (mask == "MAC")
        {
            Assert.Equal(group.ToString(System.Globalization.CultureInfo.InvariantCulture), _server.Setting("FOG_QUICKREG_GROUP_ASSOC"));
        }
        else
        {
            Assert.Equal([group], Assert.Single(_server.ProfileGroups).Value);
        }

        Assert.False((await PublishAsync()).HasChanges);
    }

    [Theory]
    [InlineData("MAC", true)]
    [InlineData("PC-***", false)]
    public async Task RegistrationGroup_OnlyDependsOnTheGroupsUsedByTheChosenMode(string mask, bool quick)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = mask;
        Fog.Registration.Groups.AddRange(["Salle 1", "Salle 2"]);
        Fog.Publish.Groups.Add("salle 2");
        Fog.Publish.GroupKernelArguments = "debug";
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var first = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        var second = _server.Add("group", new JsonObject { ["name"] = "Salle 2" });
        _server.Denied.Add("PUT group/" + second);

        var result = await PublishAsync();

        Assert.Equal(Failed, result.Items[0].Outcome);
        if (quick)
        {
            Assert.Equal(Updated, result.Items[^1].Outcome);
            Assert.Equal(first.ToString(System.Globalization.CultureInfo.InvariantCulture), _server.Setting("FOG_QUICKREG_GROUP_ASSOC"));
        }
        else
        {
            Assert.Equal(Failed, result.Items[^1].Outcome);
            Assert.Empty(_server.All("regprofile"));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":0}""")]
    public async Task RegistrationGroup_RequiresAValidIdFromFog(string response)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.Groups.Add("Salle 1");
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        _server.Intercept = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/group", StringComparison.Ordinal)
            ? FakeFogServer.Json(response, System.Net.HttpStatusCode.Created)
            : null;

        Assert.Equal([Failed, Failed], (await PublishAsync()).Items.Select(i => i.Outcome));
        Assert.Empty(_server.Writes);
    }

    [Fact]
    public async Task QuickRegistrationGroup_MissingSettingBlocksOnlyAnExplicitAssignment()
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.Groups.Add("Salle 1");
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _server.Named("setting", "FOG_QUICKREG_GROUP_ASSOC")["name"] = "absent";

        Assert.Contains("FOG_QUICKREG_GROUP_ASSOC", Assert.Single((await CheckAsync()).Problems), StringComparison.Ordinal);
        Assert.True((await PublishAsync()).HasFailures);
        Assert.Empty(_server.Writes);

        Fog.Registration.Groups.Clear();
        Assert.False((await PublishAsync()).HasFailures);
    }

    [Fact]
    public async Task RejectedImageAssignment_DoesNotEnableImmediateDeployment()
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        var setting = _server.Named("setting", "FOG_QUICKREG_IMG_ID");
        setting["value"] = "43";
        _server.Denied.Add("PUT setting/" + setting["id"]);

        Assert.True((await PublishAsync()).HasFailures);
        Assert.Empty(_server.Writes);
        Assert.Equal("43", _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_AUTOPOP"));
    }

    [Theory]
    [InlineData("FOG_QUICKREG_IMG_ID")]
    [InlineData("FOG_QUICKREG_IMG_WHEN_REG")]
    [InlineData("FOG_QUICKREG_SYS_NAME")]
    public async Task MissingCriticalSetting_BlocksQuickRegistrationBeforeAnyWrite(string key)
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        _server.Named("setting", key)["name"] = "absent";

        Assert.Contains(key, Assert.Single((await CheckAsync()).Problems), StringComparison.Ordinal);
        Assert.True((await PublishAsync()).HasFailures);
        Assert.Empty(_server.Writes);
    }

    [Fact]
    public async Task RegistrationWithoutDeployment_ReportsTheOldAssignmentEvenWhenUnchanged()
    {
        Fog.Publish.CreateImage = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.DeployImmediately = false;
        _server.Named("setting", "FOG_QUICKREG_IMG_ID")["value"] = "43";
        _server.Named("setting", "FOG_QUICKREG_IMG_WHEN_REG")["value"] = "1";

        var (problems, warnings) = await CheckAsync();
        Assert.Empty(problems);
        var preview = Assert.Single((await PreviewAsync()).Items);
        Assert.Empty(_server.Writes);
        var item = Assert.Single((await PublishAsync()).Items);
        Assert.Equal(Updated, item.Outcome);
        Assert.Equal(preview.Warnings, item.Warnings);
        Assert.Equal($"{item.Title} : {Assert.Single(item.Warnings)}", Assert.Single(warnings));
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.Equal("43", _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal(Unchanged, Assert.Single((await PreviewAsync()).Items).Outcome);
        Assert.Equal(warnings, (await CheckAsync()).Warnings);
    }

    [Theory]
    [InlineData("MAC", "ntlike.reg.ntlike")]
    [InlineData("PC-***", "fog.reg.ntlike")]
    public async Task DefaultRegistration_WarnsOnceForEitherPathEvenWhenAlreadyPublished(string mask, string entry)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = mask;
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = entry;

        Assert.Empty((await CheckAsync()).Warnings);
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync(), await PublishAsync() })
        {
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
            Assert.Contains($"« {entry} »", Assert.Single(report.Items.SelectMany(i => i.Warnings)), StringComparison.Ordinal);
        }

        Assert.True((bool)_server.Named("pxemenuoptions", entry)["default"]!);
        Assert.False((await PublishAsync()).HasChanges);
        Assert.Single(PresetValidator.Validate(_preset), issue => issue.Code == "NTL-FOG-219");
        Fog.Registration.DefaultForUnknownHosts = true;
        Assert.Single(PresetValidator.Validate(_preset), issue => issue.Code == "NTL-FOG-219");
        Fog.Registration.DefaultForUnknownHosts = false;
        Fog.Registration.DeployImmediately = false;
        Assert.DoesNotContain(PresetValidator.Validate(_preset), issue => issue.Code == "NTL-FOG-219");
        Fog.Registration.DeployImmediately = true;
        Fog.Menu.DefaultEntry = "fog.local";
        Assert.DoesNotContain(PresetValidator.Validate(_preset), issue => issue.Code == "NTL-FOG-219");
    }

    /// <summary>Un menu masqué ou sans durée ne démarre rien seul ; sans menu pour les postes inscrits, FOG montre quand même le sien aux autres.</summary>
    [Fact]
    public void Menu_DecidesWhatAnUnknownHostStarts()
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.DefaultForUnknownHosts = true;
        Fog.Menu.Enabled = true;
        Fog.Menu.NoMenu = true;
        Assert.Equal(["NTL-FOG-219"], Codes());

        Fog.Menu.TimeoutSeconds = 0;
        Assert.Empty(Codes());

        Fog.Menu.Hidden = true;
        Assert.Equal(["NTL-FOG-222"], Codes());

        IEnumerable<string> Codes() => PresetValidator.Validate(_preset).Select(i => i.Code).Where(c => c is "NTL-FOG-219" or "NTL-FOG-222");
    }

    /// <summary>L'entrée par défaut du serveur ne partait pas seule : un preset qui montre le menu, ou lui donne une durée, suffit à effacer les postes inconnus.</summary>
    [Theory]
    [InlineData("FOG_PXE_MENU_HIDDEN", "1")]
    [InlineData("FOG_PXE_MENU_TIMEOUT", "0")]
    public async Task MenuThatNowStartsTheDefaultEntry_IsTold(string setting, string before)
    {
        DeployingServer("fog.reg")["default"] = true;
        _server.Named("setting", setting)["value"] = before;
        Fog.Menu.Enabled = true;
        (Fog.Menu.Hidden, Fog.Menu.TimeoutSeconds) = (false, 7);

        Assert.Contains("« fog.reg »", Assert.Single((await CheckAsync()).Warnings), StringComparison.Ordinal);
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync() })
        {
            Assert.Contains("« fog.reg »", Assert.Single(report.Items.SelectMany(i => i.Warnings)), StringComparison.Ordinal);
        }

        // Rien ne change plus.
        Assert.Empty((await PublishAsync()).Items.SelectMany(i => i.Warnings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickRegistrationOfFog_ByDefaultWarnsThatUnknownHostsAreWiped(bool chosenByThePreset)
    {
        _server.Add("pxemenuoptions", new JsonObject { ["name"] = "fog.reg", ["args"] = "mode=autoreg", ["regMenu"] = 0, ["default"] = !chosenByThePreset, ["parent"] = 0 });
        Fog.Registration.Enabled = true;
        if (chosenByThePreset)
        {
            Fog.Menu.Enabled = true;
            Fog.Menu.DefaultEntry = "fog.reg";
        }

        Assert.Equal(chosenByThePreset, PresetValidator.Validate(_preset).Any(i => i is { Code: "NTL-FOG-219", Path: "deployment.fog.menu.defaultEntry" }));
        var checks = await CheckAsync();
        Assert.Empty(checks.Problems);
        Assert.Contains("fog.reg", Assert.Single(checks.Warnings), StringComparison.Ordinal);
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync(), await PublishAsync() })
        {
            Assert.False(report.HasFailures);
            var warning = Assert.Single(report.Items[^1].Warnings);
            Assert.Contains("« fog.reg »", warning, StringComparison.Ordinal);
            Assert.Contains("sera effacé et installé sans question", warning, StringComparison.Ordinal);
            Assert.Empty(report.Items.SkipLast(1).SelectMany(i => i.Warnings));
        }

        Assert.Equal("1", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.True((bool)_server.Named("pxemenuoptions", "fog.reg")["default"]!);
    }

    [Theory]
    [InlineData("sans déploiement")]
    [InlineData("profil")]
    [InlineData("autre entrée par défaut")]
    [InlineData("autre profil")]
    [InlineData("sous-menu")]
    public async Task QuickRegistrationOfFog_DoesNotWarnWhenNothingIsWiped(string reason)
    {
        var entry = new JsonObject { ["name"] = "fog.reg", ["args"] = "mode=autoreg", ["regMenu"] = 0, ["default"] = true, ["parent"] = 0 };
        _server.Add("pxemenuoptions", entry);
        Fog.Registration.Enabled = true;
        switch (reason)
        {
            case "sans déploiement":
                Fog.Registration.DeployImmediately = false;
                break;
            case "profil":
                Fog.Registration.NameMask = "PC-***";
                break;
            case "autre entrée par défaut":
                Fog.Menu.Enabled = true;
                Fog.Menu.DefaultEntry = "fog.local";
                break;
            case "autre profil":
                entry["args"] = "mode=autoreg regprofile=salle12";
                break;
            default:
                entry["parent"] = 20;
                break;
        }

        Assert.Empty((await CheckAsync()).Warnings);
        Assert.Empty((await PreviewAsync()).Items.SelectMany(i => i.Warnings));
        Assert.Empty((await PublishAsync()).Items.SelectMany(i => i.Warnings));
    }

    /// <summary>Le serveur déploie déjà tout poste qui s'inscrit : le choix de l'entrée par défaut suffit à effacer les postes inconnus.</summary>
    [Theory]
    [InlineData("menu seul", "fog.reg")]
    [InlineData("entrée d'un autre preset", "ntlike.reg.autre")]
    [InlineData("entrée de ce preset, inscription désactivée", "ntlike.reg.ntlike")]
    [InlineData("entrée visible de tous", "fog.reg")]
    [InlineData("profil du preset, entrée de FOG", "fog.reg")]
    [InlineData("profil du preset, entrée de FOG déjà par défaut", "fog.reg")]
    [InlineData("profil d'un autre preset", "fog.reg.salle12")]
    [InlineData("profil d'un autre preset déjà par défaut", "fog.reg.salle12")]
    [InlineData("profil du preset, autre entrée", "salle")]
    [InlineData("inscription ouverte par le preset", "fog.reg")]
    [InlineData("menu montré par le preset", "fog.reg")]
    public async Task DefaultEntryThatWipesUnknownHosts_IsToldWhateverThePresetRegisters(string reason, string name)
    {
        var entry = DeployingServer(name);
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = name;
        switch (reason)
        {
            case "entrée visible de tous":
                entry["regMenu"] = FogPxeMenuVisibility.AllHosts;
                break;
            case "profil du preset, entrée de FOG":
                Fog.Registration.Enabled = true;
                Fog.Registration.NameMask = "PC-***";
                break;
            case "profil du preset, entrée de FOG déjà par défaut":
                Fog.Registration.Enabled = true;
                Fog.Registration.NameMask = "PC-***";
                Fog.Menu.Enabled = false;
                entry["default"] = true;
                break;
            case "profil d'un autre preset déjà par défaut":
                Fog.Registration.Enabled = true;
                Fog.Registration.DeployImmediately = false;
                Fog.Menu.Enabled = false;
                entry["default"] = true;
                break;
            case "profil du preset, autre entrée":
                Fog.Registration.Enabled = true;
                Fog.Registration.NameMask = "PC-***";
                entry["args"] = "mode=autoreg regprofile=ntlike";
                break;
            case "inscription ouverte par le preset":
                Fog.Registration.Enabled = true;
                Fog.Registration.NameMask = "PC-***";
                _server.Named("setting", "FOG_REGISTRATION_ENABLED")["value"] = "0";
                break;
            case "menu montré par le preset":
                Fog.Menu.Hidden = false;
                _server.Named("setting", "FOG_PXE_MENU_HIDDEN")["value"] = "1";
                break;
        }

        var checks = await CheckAsync();
        Assert.Empty(checks.Problems);
        Assert.Empty(_server.Writes);
        var checkedWarning = Assert.Single(checks.Warnings);
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync(), await PublishAsync() })
        {
            Assert.False(report.HasFailures);
            var warning = Assert.Single(report.Items.SelectMany(i => i.Warnings));
            Assert.Equal($"Tout poste inconnu qui démarre par le réseau sera effacé et installé sans question. Entrée par défaut : « {name} ».", warning);
            Assert.Equal($"{report.Items[^1].Title} : {warning}", checkedWarning);
        }
    }

    [Theory]
    [InlineData("inscription sans déploiement", "fog.reg")]
    [InlineData("déploiement arrêté par le preset", "fog.reg")]
    [InlineData("inscription avec questions", "fog.reg")]
    [InlineData("aucune image", "fog.reg")]
    [InlineData("inscription fermée", "fog.reg")]
    [InlineData("menu masqué", "fog.reg")]
    [InlineData("menu masqué par le preset", "fog.reg")]
    [InlineData("menu sans durée", "fog.reg")]
    [InlineData("menu sans durée par le preset", "fog.reg")]
    [InlineData("menu masqué, durée donnée par le preset", "fog.reg")]
    [InlineData("postes inscrits seulement", "fog.reg")]
    [InlineData("entrée masquée", "fog.reg")]
    [InlineData("ni inscription ni entrée par défaut", "fog.reg")]
    [InlineData("profil désactivé", "fog.reg.salle12")]
    [InlineData("profil sans déploiement", "fog.reg.salle12")]
    [InlineData("profil sans image", "fog.reg.salle12")]
    [InlineData("profil absent", "fog.reg.salle13")]
    [InlineData("profil du preset sans déploiement", "salle")]
    public async Task DefaultEntryThatWipesNothing_IsNotTold(string reason, string name)
    {
        var entry = DeployingServer(name);
        var profile = _server.Named("regprofile", "Salle 12");
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = name;
        switch (reason)
        {
            case "inscription sans déploiement":
                Set("FOG_QUICKREG_IMG_WHEN_REG", "0");
                break;
            case "déploiement arrêté par le preset":
                Fog.Registration.Enabled = true;
                Fog.Registration.DeployImmediately = false;
                break;
            case "inscription avec questions":
                Set("FOG_QUICKREG_AUTOPOP", "0");
                break;
            case "aucune image":
                Set("FOG_QUICKREG_IMG_ID", "0");
                break;
            case "inscription fermée":
                Set("FOG_REGISTRATION_ENABLED", "");
                break;
            case "menu masqué":
                Set("FOG_PXE_MENU_HIDDEN", "1");
                break;
            case "menu masqué par le preset":
                Fog.Menu.Hidden = true;
                break;
            case "menu sans durée":
                Set("FOG_PXE_MENU_TIMEOUT", "0");
                break;
            case "menu sans durée par le preset":
                Fog.Menu.TimeoutSeconds = 0;
                break;
            case "menu masqué, durée donnée par le preset":
                Set("FOG_PXE_MENU_HIDDEN", "1");
                Set("FOG_PXE_MENU_TIMEOUT", "0");
                Fog.Menu.TimeoutSeconds = 7;
                break;
            case "postes inscrits seulement":
                entry["regMenu"] = FogPxeMenuVisibility.Registered;
                break;
            case "entrée masquée":
                entry["regMenu"] = FogPxeMenuVisibility.DoNotList;
                break;
            case "ni inscription ni entrée par défaut":
                entry["default"] = true;
                Fog.Menu.DefaultEntry = null;
                Fog.Menu.TimeoutSeconds = 7;
                break;
            case "profil désactivé":
                profile["enabled"] = false;
                break;
            case "profil sans déploiement":
                profile["deploy"] = false;
                break;
            case "profil sans image":
                profile["imageID"] = 0;
                break;
            case "profil du preset sans déploiement":
                entry["args"] = "mode=autoreg regprofile=ntlike";
                profile["slug"] = "ntlike";
                Fog.Registration.Enabled = true;
                Fog.Registration.NameMask = "PC-***";
                Fog.Registration.DeployImmediately = false;
                break;
        }

        Assert.Empty((await CheckAsync()).Warnings);
        foreach (var report in new[] { await PreviewAsync(), await PublishAsync(), await PreviewAsync() })
        {
            Assert.False(report.HasFailures);
            Assert.Empty(report.Items.SelectMany(i => i.Warnings));
        }

        void Set(string key, string value) => _server.Named("setting", key)["value"] = value;
    }

    /// <summary>Un droit de lecture refusé n'arrête pas la publication ; elle dit ce qu'elle n'a pas pu vérifier.</summary>
    [Theory]
    [InlineData("GET setting", "fog.reg")]
    [InlineData("GET regprofile", "fog.reg.salle12")]
    public async Task DefaultEntry_RefusedReadingIsToldAndStopsNothing(string denied, string name)
    {
        DeployingServer(name);
        _server.Denied.Add(denied);
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = name;

        var (problems, warnings) = await CheckAsync();
        Assert.Empty(problems);
        Assert.Contains("n'a pas pu être vérifié", Assert.Single(warnings), StringComparison.Ordinal);
        var report = await PublishAsync();

        Assert.False(report.HasFailures);
        Assert.Contains($"« {name} »", Assert.Single(report.Items.SelectMany(i => i.Warnings)), StringComparison.Ordinal);
        Assert.True((bool)_server.Named("pxemenuoptions", name)["default"]!);
    }

    /// <summary>Serveur qui inscrit et déploie sans question, par ses réglages généraux et par le profil « salle12 » ; rend l'entrée ajoutée.</summary>
    private JsonObject DeployingServer(string name)
    {
        foreach (var (key, value) in new[] { ("FOG_QUICKREG_AUTOPOP", "1"), ("FOG_QUICKREG_IMG_WHEN_REG", "1"), ("FOG_QUICKREG_IMG_ID", "43") })
        {
            _server.Named("setting", key)["value"] = value;
        }

        _server.Add("image", new JsonObject { ["name"] = "Ancienne" }, id: 43);
        _server.Add("regprofile", new JsonObject { ["name"] = "Salle 12", ["slug"] = "salle12", ["enabled"] = true, ["deploy"] = true, ["imageID"] = 43 });
        var entry = new JsonObject
        {
            ["name"] = name,
            ["args"] = "mode=autoreg" + (name.StartsWith("fog.reg.", StringComparison.Ordinal) ? " regprofile=" + name[8..] : string.Empty),
            ["regMenu"] = FogPxeMenuVisibility.NotRegistered,
            ["default"] = false,
            ["parent"] = 0,
        };
        _server.Add("pxemenuoptions", entry);
        return entry;
    }

    [Fact]
    public async Task ProfileGroups_RefusedAccountLeavesNoProfile()
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "PC-***";
        Fog.Registration.Groups.Add("Salle 1");
        _server.Intercept = request => request.RequestUri!.Query.Contains("sub=login", StringComparison.Ordinal)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"Invalid Login"}""") }
            : null;

        Assert.Equal(Failed, (await PublishAsync()).Items[^1].Outcome);

        Assert.Empty(_server.All("regprofile"));
        Assert.DoesNotContain(_server.All("pxemenuoptions"), e => e["name"]!.ToString().StartsWith("fog.reg.", StringComparison.Ordinal));
        _server.Intercept = null;
        Assert.False((await PublishAsync()).HasFailures);
        Assert.Single(_server.ProfileGroups[(int)Assert.Single(_server.All("regprofile"))["id"]!]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileGroups_FailedAssociationLeavesTheProfileDisabledUntilRetry(bool isKnown)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "PC-***";
        if (isKnown)
        {
            await PublishAsync();
            _server.Named("regprofile", "Poste standard")["enabled"] = false;
        }

        Fog.Registration.Groups.Add("Salle 1");
        _server.Intercept = request => request.Method == HttpMethod.Post && request.RequestUri!.Query.Contains("node=regprofile", StringComparison.Ordinal)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }
            : null;

        Assert.Equal(Failed, (await PublishAsync()).Items[^1].Outcome);
        Assert.False((bool)Assert.Single(_server.All("regprofile"))["enabled"]!);

        _server.Intercept = null;
        Assert.False((await PublishAsync()).HasFailures);
        var profile = Assert.Single(_server.All("regprofile"));
        Assert.True((bool)profile["enabled"]!);
        Assert.Single(_server.ProfileGroups[(int)profile["id"]!]);
        Assert.Equal(FogPxeMenuVisibility.NotRegistered, (int)_server.Named("pxemenuoptions", "fog.reg.ntlike")["regMenu"]!);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task ProfileGroups_WithoutAccountAreOnlyReported()
    {
        _account = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "PC-***";
        Fog.Registration.Groups.Add("Salle 1");

        var item = (await PublishAsync()).Items[^1];

        Assert.Equal(Created, item.Outcome);
        Assert.Contains("compte de l'interface web", Assert.Single(item.Warnings), StringComparison.Ordinal);
        Assert.True((bool)Assert.Single(_server.All("regprofile"))["enabled"]!);
    }

    [Theory]
    [InlineData("PC-**-**")]
    [InlineData("UC{MAC:12}")]
    [InlineData("pc-{mac}")]
    [InlineData("  ")]
    public async Task InvalidRegistrationMask_BlocksTheWholePublicationBeforeWriting(string mask)
    {
        FullPreset();
        Fog.Registration.NameMask = mask;

        var (problems, _) = await CheckAsync();
        var preview = Assert.Single((await PreviewAsync()).Items);
        var actual = Assert.Single((await PublishAsync()).Items);

        Assert.Equal((FogPublishKind.Registration, Failed), (actual.Kind, actual.Outcome));
        Assert.Equal(preview.Error, actual.Error);
        Assert.Equal($"{actual.Title} : {actual.Error}", Assert.Single(problems));
        Assert.Empty(_server.Writes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Registration_CreatesTheRequestedCounterAndPreservesTheServerValue(int first)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "PC-***";
        Fog.Registration.NextNumber = first;

        await PublishAsync();
        var profile = _server.Named("regprofile", "Poste standard");
        Assert.Equal(first, (int)profile["nextNumber"]!);
        profile["nextNumber"] = 83;
        Fog.Registration.NameMask = "ABC-***";
        _server.Writes.Clear();
        var preview = (await PreviewAsync()).Items.Single(i => i.Kind == FogPublishKind.Registration);
        Assert.Contains(preview.Notes, note => note.Contains("83", StringComparison.Ordinal));
        Assert.Empty(_server.Writes);
        await PublishAsync();
        var updated = _server.Named("regprofile", "Poste standard");
        Assert.Equal("ABC-***", updated["mask"]!.ToString());
        Assert.Equal(83, (int)updated["nextNumber"]!);
    }

    [Fact]
    public async Task RegistrationWithASerialNumber_UsesTheQuickRegistration()
    {
        _account = false;
        Fog.Registration.Enabled = true;
        Fog.Registration.DefaultForUnknownHosts = true;
        Fog.Registration.Groups.AddRange(["Salle 1", "Salle 2"]);

        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Registration);

        Assert.Collection(
            item.Warnings,
            w => Assert.Contains("n'accepte qu'un groupe", w, StringComparison.Ordinal),
            w => Assert.Contains("« ntlike.reg.ntlike »", w, StringComparison.Ordinal));
        Assert.Empty(_server.All("regprofile"));
        Assert.Equal("PC-{SYSSERIAL}", _server.Setting("FOG_QUICKREG_SYS_NAME"));
        Assert.Equal("1", _server.Setting("FOG_QUICKREG_AUTOPOP"));
        Assert.Equal(_server.Named("image", "Poste standard")["id"]!.ToString(), _server.Setting("FOG_QUICKREG_IMG_ID"));
        Assert.Equal(_server.Named("group", "Salle 1")["id"]!.ToString(), _server.Setting("FOG_QUICKREG_GROUP_ASSOC"));
        var entry = _server.Named("pxemenuoptions", "ntlike.reg.ntlike");
        Assert.Equal("mode=autoreg", entry["args"]!.ToString());
        Assert.True((bool)entry["default"]!);
        Assert.False((await PublishAsync()).HasChanges);

        Fog.Registration.DefaultForUnknownHosts = false;
        Assert.True((await PublishAsync()).HasChanges);
        Assert.False((bool)entry["default"]!);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedNameTemplate_LeavesNoOldEntryThatWipesUnknownHosts(bool startsWithProfile)
    {
        const string profile = "fog.reg.ntlike", quick = "ntlike.reg.ntlike";
        var (before, after) = startsWithProfile ? ("SW-***", "SW-{SYSSERIAL}") : ("SW-{SYSSERIAL}", "SW-***");
        var (oldEntry, newEntry) = startsWithProfile ? (profile, quick) : (quick, profile);
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = before;
        Fog.Registration.DefaultForUnknownHosts = true;
        await PublishAsync();
        Assert.True((bool)_server.Named("pxemenuoptions", oldEntry)["default"]!);

        Fog.Registration.NameMask = after;
        Fog.Registration.DefaultForUnknownHosts = Fog.Registration.DeployImmediately = false;
        _server.Writes.Clear();
        var preview = (await PreviewAsync()).Items.Single(i => i.Kind == FogPublishKind.Registration);
        Assert.Empty(_server.Writes);
        _server.Probes.Clear();
        Assert.Empty((await CheckAsync()).Problems);
        Assert.Contains("PUT pxemenuoptions/join", _server.Probes);
        Assert.Contains(startsWithProfile ? "PUT regprofile/join" : "PUT setting/join", _server.Probes);
        var published = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Registration);

        Assert.Equal(startsWithProfile ? Updated : Created, preview.Outcome);
        foreach (var line in new[] { preview.ToString(), published.ToString() })
        {
            Assert.Contains($"entrée « {oldEntry} » : masquée, plus par défaut", line, StringComparison.Ordinal);
            Assert.Contains(startsWithProfile ? "ancien profil : actif → désactivé" : "déploiement de l'inscription rapide : oui → non", line, StringComparison.Ordinal);
        }

        var entry = _server.Named("pxemenuoptions", oldEntry);
        Assert.Equal((false, FogPxeMenuVisibility.DoNotList), ((bool)entry["default"]!, (int)entry["regMenu"]!));
        Assert.Equal(!startsWithProfile, (bool)Assert.Single(_server.All("regprofile"))["enabled"]!);
        Assert.Equal("0", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.False((await PublishAsync()).HasChanges);

        // Retour au premier modèle : son entrée reparaît, l'autre est masquée à son tour.
        Fog.Registration.NameMask = before;
        Assert.False((await PublishAsync()).HasFailures);
        Assert.Equal(FogPxeMenuVisibility.NotRegistered, (int)_server.Named("pxemenuoptions", oldEntry)["regMenu"]!);
        Assert.Equal(FogPxeMenuVisibility.DoNotList, (int)_server.Named("pxemenuoptions", newEntry)["regMenu"]!);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task ChangedNameTemplate_KeepsTheQuickDeploymentThatAnotherPresetUses()
    {
        Fog.Registration.Enabled = true;
        await PublishAsync();
        Fog.Registration.Slug = "autre";
        await PublishAsync();

        Fog.Registration.NameMask = "PC-***";
        Assert.False((await PublishAsync()).HasFailures);

        Assert.Equal("1", _server.Setting("FOG_QUICKREG_IMG_WHEN_REG"));
        Assert.Equal(FogPxeMenuVisibility.DoNotList, (int)_server.Named("pxemenuoptions", "ntlike.reg.autre")["regMenu"]!);
        Assert.Equal(FogPxeMenuVisibility.NotRegistered, (int)_server.Named("pxemenuoptions", "ntlike.reg.ntlike")["regMenu"]!);
    }

    [Theory]
    [InlineData("PC-***", "PC-{SYSSERIAL}", "fog.reg.ntlike")]
    [InlineData("PC-{SYSSERIAL}", "PC-***", "ntlike.reg.ntlike")]
    public async Task ChangedNameTemplate_DoesNotMakeTheOldEntryTheDefaultAgain(string before, string after, string entry)
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = before;
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = entry;
        await PublishAsync();

        Fog.Registration.NameMask = after;
        var preview = (await PreviewAsync()).Items[^1];
        var published = (await PublishAsync()).Items[^1];

        Assert.Contains(entry, Assert.Single(published.Warnings), StringComparison.Ordinal);
        Assert.Equal(preview.Warnings, published.Warnings);
        Assert.False((bool)_server.Named("pxemenuoptions", entry)["default"]!);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Theory]
    [InlineData("GET regprofile", false)]
    [InlineData("GET regprofile", true)]
    public async Task QuickRegistration_NeedsTheProfilesOnlyWhenAnOldEntryExists(string denied, bool hasEntry)
    {
        _server.Denied.Add(denied);
        Fog.Registration.Enabled = true;
        if (hasEntry)
        {
            _server.Add("pxemenuoptions", new JsonObject { ["name"] = "fog.reg.ntlike", ["args"] = "mode=autoreg regprofile=ntlike", ["default"] = true, ["parent"] = 0 });
        }

        Assert.Equal(hasEntry, (await PublishAsync()).HasFailures);
    }

    [Fact]
    public async Task DefaultEntry_WinsOverALaterOne()
    {
        var chosen = _server.Add("pxemenuoptions", new JsonObject { ["name"] = "outils", ["default"] = false, ["parent"] = 20 });
        var later = _server.Add("pxemenuoptions", new JsonObject { ["name"] = "autre", ["default"] = true, ["parent"] = 0 });
        Fog.Publish.CreateImage = false;
        Fog.Menu.Enabled = true;
        Fog.Menu.DefaultEntry = "outils";

        await PublishAsync();

        Assert.True(chosen < later);
        Assert.True((bool)_server.Named("pxemenuoptions", "outils")["default"]!);
        Assert.False((bool)_server.Named("pxemenuoptions", "autre")["default"]!);
        Assert.False((await PublishAsync()).HasChanges);

        Fog.Menu.DefaultEntry = "absente";
        Assert.Contains("n'existe pas", Assert.Single(Assert.Single((await PublishAsync()).Items).Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WinPE_SendsOnlyTheFilesThatChanged()
    {
        Fog.Publish.CreateImage = false;
        Fog.Publish.UploadWinPE = true;
        KitMedia();
        await PublishAsync();
        var hashes = Assert.Single(_server.WinPE).Value.Files.ToDictionary();

        File.WriteAllText(_temp.Combine("Media", "sources", "boot.wim"), "nouveau WinPE");
        var item = (await PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.WinPE);

        Assert.Equal("boot.wim", Assert.Single(item.Changes).Label);
        var after = Assert.Single(_server.WinPE).Value.Files;
        Assert.Equal(hashes["winpebcd"], after["winpebcd"]);
        Assert.NotEqual(hashes["winpewim"], after["winpewim"]);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task WinPEWithoutAccount_IsSkipped_OrUsesTheHostedFiles()
    {
        _account = false;
        Fog.Publish.CreateImage = false;
        Fog.Publish.UploadWinPE = true;
        KitMedia();

        var skipped = Assert.Single((await PublishAsync()).Items);
        Assert.Equal(Skipped, skipped.Outcome);
        Assert.Single(skipped.Warnings);
        Assert.Empty(_server.Writes);

        Fog.IpxeFilesBaseUrl = "https://srv.example.test/kit";
        Assert.Equal(Created, Assert.Single((await PublishAsync()).Items).Outcome);
        Assert.Contains("https://srv.example.test/kit/boot.wim", _server.Named("pxemenuoptions", "ntlike.winpe")["params"]!.ToString(), StringComparison.Ordinal);
        Assert.False((await PublishAsync()).HasChanges);
    }

    [Fact]
    public async Task Progress_GoesFromZeroToOneHundred_WithOneLinePerElement()
    {
        Fog.Publish.Groups.Add("Salle 1");
        var steps = new List<FogPublishProgress>();
        using var client = _server.Client();
        using var publisher = Publisher(client);

        await publisher.PublishAsync(new Recorder(steps));

        Assert.Equal(steps.Select(s => s.Percent).Order(), steps.Select(s => s.Percent));
        Assert.Equal((0, 100), (steps[0].Percent, steps[^1].Percent));
        Assert.Equal(["Image « Poste standard » : créée", "Groupe « Salle 1 » : créé"], steps.Where(s => s.Finished is not null).Select(s => s.Finished!.ToString()));
    }

    [Theory]
    [InlineData("jonction", null, "jonction")]
    [InlineData("jonction", "corp.example.test", "jonction")]
    [InlineData("jonction", "ADMIN", @"ADMIN\jonction")]
    [InlineData(@"CORP\jonction", "ADMIN", @"CORP\jonction")]
    [InlineData("jonction@corp.example.test", "ADMIN", "jonction@corp.example.test")]
    public void JoinUser_KeepsTheAccountForm(string user, string? credentialDomain, string expected) =>
        Assert.Equal(expected, FogPublisher.JoinUser(new DomainJoinOptions { Domain = "corp.example.test", Username = user, CredentialDomain = credentialDomain }));

    // ----- Plan -----

    [Fact]
    public void Planner_AddsOnePublishStep_WithItsDetails()
    {
        FullPreset();
        Fog.InstallClient = false;
        var context = Deploy.Global(_preset);

        var step = Assert.Single(FogPublishPlanner.Publish(context));

        Assert.Equal(PlanPhase.Publish, step.Phase);
        Assert.Equal(FailurePolicy.Continue, step.OnFailure);
        var action = Assert.IsType<FogPublishAction>(Assert.Single(step.Actions));
        Assert.Equal("fog publish", action.Command);
        Assert.Contains("Image « Poste standard »", action.Details);
        Assert.Contains("Snapin « Lecteur »", action.Details);
        Assert.DoesNotContain("secret-domaine", action.ToString() + string.Join('\n', action.Details), StringComparison.Ordinal);
    }

    [Fact]
    public void Planner_IsEmpty_WhenNothingIsAsked()
    {
        Fog.Publish.CreateImage = false;
        Assert.Empty(FogPublishPlanner.Publish(Deploy.Global(_preset)));
        Fog.Publish.CreateImage = true;
        Fog.Publish.Enabled = false;
        Assert.Empty(FogPublishPlanner.Publish(Deploy.Global(_preset)));
    }

    [Fact]
    public async Task HostedAction_Publishes_AndReportsEachElement()
    {
        Fog.Publish.Groups.Add("Salle 1");
        var observer = new RecordingObserver();

        var result = await ExecuteAsync(observer);

        Assert.True(result.Success, result.Error);
        Assert.Contains("Groupe « Salle 1 » : créé", observer.Outputs);
        Assert.Single(_server.All("image"));
    }

    [Fact]
    public async Task HostedAction_FailsWithTheElementsThatFailed()
    {
        Fog.Publish.ActiveDirectoryDefaults = true;

        var result = await ExecuteAsync(new RecordingObserver(), new ExecutionOptions { AllowPlanWithErrors = true });

        var step = Assert.Single(result.Steps);
        Assert.Contains("Publication FOG incomplète", step.Error, StringComparison.Ordinal);
        Assert.Contains("aucun domaine", step.Error, StringComparison.Ordinal);
    }

    /// <summary>Le contrôle avant construction les a déjà dits.</summary>
    [Fact]
    public async Task HostedAction_DoesNotRepeatTheWarningsOfThePreset()
    {
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "POSTE";
        Fog.Registration.DefaultForUnknownHosts = true;
        var observer = new RecordingObserver();

        Assert.True((await ExecuteAsync(observer)).Success);

        Assert.Empty(observer.Warnings);
        Assert.Equal(2, (await PreviewAsync()).Items.Single(i => i.Kind == FogPublishKind.Registration).Warnings.Count);
    }

    [Fact]
    public async Task HostedAction_SaysWhichImageARefusedRegistrationStillDeploys()
    {
        DeployingServer("fog.reg");
        Fog.Registration.Enabled = true;
        _server.Denied.Add("POST image");
        var observer = new RecordingObserver();

        var result = await ExecuteAsync(observer, new ExecutionOptions { AllowPlanWithErrors = true });

        Assert.Contains("Publication FOG incomplète", Assert.Single(result.Steps).Error, StringComparison.Ordinal);
        Assert.Single(observer.Warnings, w => w.Contains("déploie encore « Ancienne »", StringComparison.Ordinal));
    }

    private Task<ExecutionResult> ExecuteAsync(RecordingObserver observer, ExecutionOptions? options = null)
    {
        var steps = FogPublishPlanner.Publish(Deploy.Global(_preset)).ToList();
        var plan = TestPlans.Plan([.. steps]);
        return new PlanExecutor(new FakeProcessRunner(), new InMemoryFileSystem(), new FakeDismService(), services: new Services(_server)).ExecuteAsync(plan, options, observer);
    }

    [Fact]
    public async Task Check_FindsNothing_BeforeTheBuild_AndWritesNothing()
    {
        FullPreset();
        var (problems, warnings) = await CheckAsync();

        Assert.Empty(problems);
        Assert.Empty(_server.Writes);
        Assert.Equal("Espace libre sur le nœud FOG « principal » : 0 Mo, environ 400 Mo nécessaires.", Assert.Single(warnings));
        Assert.Equal(
            ["POST image", "POST snapin", "POST group", "PUT group/join", "PUT setting/join", "POST pxemenuoptions", "POST regprofile", "PUT regprofile/join", "PUT pxemenuoptions/join"],
            _server.Probes);

        // Une fois publié, seul le mot de passe du domaine, que FOG ne restitue pas, serait encore écrit.
        await PublishAsync();
        _server.Probes.Clear();
        Assert.Empty((await CheckAsync()).Problems);
        Assert.Equal(["PUT setting/join"], _server.Probes);
    }

    [Fact]
    public async Task Check_ReportsEveryProblem()
    {
        FullPreset();
        _preset.Domain.Domain = null;
        Fog.StorageGroupId = 7;
        _server.Denied.UnionWith(["POST image", "PUT setting/join"]);

        var (problems, _) = await CheckAsync();

        Assert.Equal(
            [
                "Réglages Active Directory : aucun domaine n'est renseigné dans le preset",
                "Le compte de l'API FOG n'a pas le droit de créer des images.",
                "Le compte de l'API FOG n'a pas le droit de modifier les réglages.",
                "Le groupe de stockage n° 7 n'existe pas dans FOG.",
            ],
            problems);
        Assert.Empty(_server.Writes);
    }

    [Fact]
    public async Task Check_OpensTheWebInterfaceOnlyWhenItIsUsed()
    {
        var web = 0;
        _server.Intercept = request =>
        {
            web += request.RequestUri!.AbsolutePath == "/fog/management/index.php" ? 1 : 0;
            return null;
        };
        Assert.Empty((await CheckAsync()).Problems);
        Assert.Equal(0, web);

        Fog.Publish.UploadWinPE = true;
        Assert.Empty((await CheckAsync()).Problems);
        Assert.NotEqual(0, web);
    }

    [Fact]
    public async Task WrongPassword_StopsTheRunBeforeItsFirstStep()
    {
        FullPreset();
        SetAccount();
        _server.Intercept = request => request.RequestUri!.Query.Contains("sub=login", StringComparison.Ordinal)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"Invalid Login"}""") }
            : null;
        var first = TestPlans.Step("s", TestPlans.Run("un"));
        var steps = FogPublishPlanner.Publish(Deploy.Global(_preset)).ToList();
        var runner = new FakeProcessRunner();
        var executor = new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), services: new Services(_server));

        var result = await executor.ExecuteAsync(TestPlans.Plan([first, .. steps]));

        Assert.Equal(ExecutionErrorCodes.ChecksFailed, result.ErrorCode);
        Assert.Contains("WinPE « ntlike.winpe »", result.Checks!.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("mot-de-passe-web", result.Error, StringComparison.Ordinal);
        Assert.Empty(runner.CommandLines);
        Assert.Empty(_server.Writes);
    }

    private async Task<(List<string> Problems, List<string> Warnings)> CheckAsync()
    {
        SetAccount();
        var problems = new List<string>();
        var warnings = new List<string>();
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, _preset, new FogPublishInputs { Build = 26200, SnapinsDirectory = "absent", WinPEMediaDirectory = "absent", IsValidated = true }, null, async _ => _account ? await _server.SignInAsync() : null);
        await publisher.CheckAsync(problems.Add, warnings.Add);
        return (problems, warnings);
    }

    private void FullPreset()
    {
        Fog.ImageCompression = 6;
        Fog.Publish.Groups.Add("Salle 1");
        Fog.Publish.GroupKernelArguments = "loglevel=4";
        Fog.Publish.ActiveDirectoryDefaults = true;
        Fog.Publish.UploadWinPE = true;
        Fog.Registration.Enabled = true;
        Fog.Registration.NameMask = "PC-***";
        Fog.Registration.DefaultForUnknownHosts = true;
        Fog.Registration.Groups.Add("Inscrits");
        Fog.Menu.Enabled = true;
        Fog.Menu.TimeoutSeconds = 10;
        Fog.Menu.EfiExitType = "refind_efi";
        Software("Lecteur", "contenu");
        Domain();
        KitMedia();
    }

    private void Domain()
    {
        _preset.Domain.Domain = "corp.example.test";
        _preset.Domain.OrganizationalUnit = "OU=Postes,DC=corp,DC=example,DC=test";
        _preset.Domain.Username = "jonction";
        _preset.Domain.Password = SecretValue.FromPlain("secret-domaine");
    }

    private string Software(string name, string content)
    {
        Fog.Publish.UploadSnapins = true;
        var path = _temp.Combine(name + ".exe");
        File.WriteAllText(path, content);
        _preset.PostSetup.Software.Add(new SoftwareItem { Name = name, Kind = SoftwareKind.Exe, Source = path, Arguments = "/S" });
        return path;
    }

    private void KitMedia()
    {
        Directory.CreateDirectory(_temp.Combine("Media", "Boot"));
        Directory.CreateDirectory(_temp.Combine("Media", "sources"));
        File.WriteAllText(_temp.Combine("Media", "Boot", "BCD"), "bcd");
        File.WriteAllText(_temp.Combine("Media", "Boot", "boot.sdi"), "sdi");
        File.WriteAllText(_temp.Combine("Media", "sources", "boot.wim"), "wim");
    }

    private FogPublisher Publisher(FogApiClient client) => new(
        client,
        _preset,
        new FogPublishInputs { Build = 26200, WinPEMediaDirectory = _temp.Combine("Media") },
        signIn: async _ => _account ? await _server.SignInAsync() : null);

    private async Task<FogPublishReport> PreviewAsync()
    {
        SetAccount();
        using var client = _server.Client();
        using var publisher = Publisher(client);
        return await publisher.PreviewAsync();
    }

    private async Task<FogPublishReport> PublishAsync()
    {
        SetAccount();
        using var client = _server.Client();
        using var publisher = Publisher(client);
        return await publisher.PublishAsync();
    }

    private void SetAccount()
    {
        Fog.Publish.UserName = _account ? "admin" : null;
        Fog.Publish.Password = _account ? SecretValue.FromPlain("mot-de-passe-web") : null;
    }

    private sealed class Recorder(List<FogPublishProgress> steps) : IProgress<FogPublishProgress>
    {
        public void Report(FogPublishProgress value) => steps.Add(value);
    }

    private sealed class Services(FogServerModel server) : FogConnector, IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(FogConnector) ? this : null;

        public override Task<FogApiClient> ConnectAsync(FogApiClientOptions options, CancellationToken cancellationToken) => Task.FromResult(server.Client());

        public override async Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) =>
            FogWebSession.HasAccount(publish) ? await server.SignInAsync() : null;
    }
}
