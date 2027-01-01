using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Publication et opérations contre un vrai serveur FOG jetable (voir <see cref="FogLiveServerTests"/>). Les objets créés
/// s'appellent <c>np-…</c> et sont supprimés ; les réglages du serveur sont remis comme avant.
/// <c>NTLIKE_FOG_WEB_USER</c> et <c>NTLIKE_FOG_WEB_PASSWORD</c> donnent un compte de l'interface web (facultatif).
/// </summary>
[Collection("Réglages du serveur FOG")]
public sealed class FogPublisherLiveTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) ?? string.Empty;

    private static bool HasWebAccount => Variable("WEB_USER").Length > 0;

    private static FogApiClientOptions Options => new()
    {
        Server = FogServerAddress.Parse(Variable("URL")),
        Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) },
        PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
    };

    private static string Unique() => "np-" + Guid.NewGuid().ToString("N")[..8];

    [LiveFogFact(NeedsSnapinStorage = true)]
    public async Task Publish_ThenAgain_ThenAfterAChange()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var installer = _temp.Combine("outil.exe");
        File.WriteAllText(installer, "MZ essai " + name);
        var preset = new Preset { Name = name };
        var fog = preset.Deployment.Fog;
        fog.ImageCompression = 6;
        fog.Publish.UploadSnapins = true;
        fog.Publish.Groups.Add(name + "-salle");
        fog.Publish.GroupKernelArguments = "loglevel=4";
        fog.Publish.GroupActiveDirectory = true;
        fog.Publish.ActiveDirectoryDefaults = true;
        fog.Publish.UserName = Variable("WEB_USER");
        fog.Publish.Password = SecretValue.FromPlain(Variable("WEB_PASSWORD"));
        fog.Registration.Enabled = true;
        fog.Registration.Slug = name;
        fog.Registration.NameMask = "NP-****";
        fog.Registration.DefaultForUnknownHosts = true;
        fog.Registration.Groups.Add(name + "-inscrits");
        fog.Menu.Enabled = true;
        fog.Menu.TimeoutSeconds = 7;
        preset.Domain.Domain = "np.example.test";
        preset.Domain.OrganizationalUnit = "OU=Postes,DC=np,DC=example,DC=test";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = SecretValue.FromPlain("essai-" + name);
        preset.PostSetup.Software.Add(new SoftwareItem { Name = name + " outil", Kind = SoftwareKind.Exe, Source = installer, Arguments = "/S" });

        var hostName = name.ToUpperInvariant();
        FogHost? host = null;
        try
        {
            var preview = await RunAsync(client, preset, apply: false);
            Assert.All(preview.Items, i => Assert.NotEqual(FogPublishOutcome.Failed, i.Outcome));
            Assert.Null(await client.FindImageByNameAsync(name));

            var first = await RunAsync(client, preset, apply: true);
            Assert.False(first.HasFailures);
            var image = await client.FindImageByNameAsync(name);
            Assert.Equal(6, image!.Compress);
            var snapin = await client.FindSnapinByNameAsync(name + " outil");
            Assert.Equal(1, snapin!.PackType);
            Assert.True(snapin.IsEnabled);
            Assert.True(snapin.Size > 0);
            var profile = Assert.Single(await client.ListRegistrationProfilesAsync(), p => p.Slug == name);
            Assert.Equal(image.Id, profile.ImageId);
            Assert.True((await client.GetAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, profile.MenuId!.Value))!.Default);

            // Un hôte rejoint le groupe : la publication suivante lui donne l'image et le domaine.
            var group = await client.FindGroupByNameAsync(name + "-salle");
            host = await client.RegisterHostAsync(new FogHostRegistration { Name = hostName, Macs = [RandomMac()], Groups = [group!.Id!.Value] });
            var second = await RunAsync(client, preset, apply: true);
            Assert.Equal([name + "-salle", string.Empty], second.Items.Where(i => i.Outcome == FogPublishOutcome.Updated).Select(i => i.Name));
            host = (await client.GetHostAsync(host.Id!.Value))!;
            Assert.Equal(image.Id, host.ImageId);
            Assert.Equal("1", host.UseAd);
            Assert.Equal("np.example.test", host.AdDomain);

            // FOG ne restitue pas le mot de passe de jonction : il repart à chaque fois.
            preset.Domain.Password = null;
            var third = await RunAsync(client, preset, apply: true);
            Assert.False(third.HasChanges);
            Assert.False((await RunAsync(client, preset, apply: false)).HasChanges);

            File.WriteAllText(installer, "MZ essai, version 2 " + name);
            preset.PostSetup.Software[0].TimeoutMinutes = 45;
            var fourth = await RunAsync(client, preset, apply: true);
            var updated = Assert.Single(fourth.Items, i => i.Outcome == FogPublishOutcome.Updated);
            Assert.Equal(["délai (s)", "fichier"], updated.Changes.Select(c => c.Label));
            var replaced = await client.GetSnapinAsync(snapin.Id!.Value);
            Assert.NotEqual(snapin.Hash, replaced!.Hash);
            Assert.NotEqual(snapin.File, replaced.File);
            Assert.Equal((45 + 60) * 60, replaced.Timeout);
            Assert.False((await RunAsync(client, preset, apply: true)).HasChanges);
        }
        finally
        {
            if (host?.Id is { } hostId)
            {
                await client.DeleteHostAsync(hostId);
            }

            await CleanAsync(client, name, settings);
        }
    }

    /// <summary>La règle du disque arrive jusqu'à la ligne de démarrage que FOG donne à FOS pour ce poste, par publication puis par import.</summary>
    [LiveFogFact]
    public async Task TargetDisk_ReachesTheBootLineOfTheHost()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var preset = new Preset { Name = name };
        var publish = preset.Deployment.Fog.Publish;
        publish.Groups.Add(name + "-salle");
        publish.TargetDisk = new TargetDiskOptions { Choice = TargetDiskChoice.Smallest };
        var hosts = new List<int>();
        try
        {
            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            var group = await client.FindGroupByNameAsync(name + "-salle");
            var mac = RandomMac();
            var hostName = name.ToUpperInvariant();
            var host = await client.RegisterHostAsync(new FogHostRegistration { Name = hostName, Macs = [mac], Groups = [group!.Id!.Value] });
            hosts.Add(host.Id!.Value);
            await client.JoinAsync(FogClasses.Host, hosts, new JsonObject { ["kernelArgs"] = "acpi=off largesize=1" });

            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            Assert.Equal("acpi=off smallsize=1", (await client.GetHostAsync(hosts[0]))!.KernelArgs);
            Assert.False((await RunAsync(client, preset, apply: true)).HasChanges);
            var image = await client.FindImageByNameAsync(name);
            await client.UpdateAsync(FogClasses.Image, image!.Id!.Value, new FogImage { IsEnabled = true });
            await client.LaunchTaskAsync(FogTaskTarget.Host(hosts[0]), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, Wake = false });
            var line = await BootLineAsync(mac);
            Assert.Contains("smallsize=1", line, StringComparison.Ordinal);
            Assert.Contains("acpi=off", line, StringComparison.Ordinal);
            Assert.DoesNotContain("largesize=1", line, StringComparison.Ordinal);
            Assert.DoesNotContain("fdrive=", line, StringComparison.Ordinal);

            // « Seulement s'il n'y en a qu'un » : la question de FOG, posée seulement au poste qui a plusieurs disques.
            publish.TargetDisk.Choice = TargetDiskChoice.Only;
            publish.GroupKernelArguments = "ntlike=groupe";
            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            line = await BootLineAsync(mac);
            Assert.Contains("diskselect=multi", line, StringComparison.Ordinal);
            Assert.DoesNotContain("smallsize", line, StringComparison.Ordinal);

            // FOG 1.8.1 ne transmet pas aux postes les arguments de leur groupe : d'où une écriture hôte par hôte.
            Assert.Equal("ntlike=groupe", (await client.FindGroupByNameAsync(name + "-salle"))!.KernelArgs);
            Assert.Contains("ntlike=groupe", line, StringComparison.Ordinal);
            Assert.Contains("acpi=off", line, StringComparison.Ordinal);

            // L'import d'un CSV remplace la règle de ce poste par un disque précis.
            var csv = FogHostCsv.Parse($"nom;mac;disque\n{hostName};{mac};S64DNF0R912345,ZN1A2B3C\n");
            var rows = await FogHostImporter.CheckAsync(client, csv, new FogHostImportOptions { Mapping = csv.SuggestMapping(), UpdateExisting = true });
            Assert.Null(Assert.Single(await FogHostImporter.ApplyAsync(client, rows)).Error);
            line = await BootLineAsync(mac);
            Assert.Contains("fdrive=S64DNF0R912345,ZN1A2B3C", line, StringComparison.Ordinal);
            Assert.DoesNotContain("diskselect", line, StringComparison.Ordinal);

            // Le disque précis reste quand la règle ne nomme pas de disque.
            await RunAsync(client, preset, apply: true);
            Assert.Equal("S64DNF0R912345,ZN1A2B3C", (await client.GetHostAsync(hosts[0]))!.KernelDevice);
        }
        finally
        {
            foreach (var id in hosts)
            {
                await client.CancelTasksAsync(FogTaskTarget.Host(id));
                await client.DeleteHostAsync(id);
            }

            await CleanAsync(client, name, settings);
        }

        async Task<string> BootLineAsync(string mac)
        {
            using var http = new HttpClient();
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["mac"] = mac, ["mac0"] = mac, ["arch"] = "x86_64", ["platform"] = "efi" });
            using var answer = await http.PostAsync(new Uri(Variable("HTTP_URL").TrimEnd('/') + "/service/ipxe/boot.php"), form);
            var script = await answer.Content.ReadAsStringAsync();
            output.WriteLine(script);
            return script.Split('\n').FirstOrDefault(l => l.StartsWith("kernel", StringComparison.Ordinal)) ?? string.Empty;
        }
    }

    /// <summary>Champs des snapins que seul un vrai serveur contrôle : nom de fichier, redémarrage, codes, arguments secrets.</summary>
    [LiveFogFact(NeedsSnapinStorage = true)]
    public async Task Snapins_KeepTheirOptionsOnTheServer()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var installer = _temp.Combine("installer.ps1");
        File.WriteAllText(installer, "exit 0");
        var preset = new Preset { Name = name };
        var fog = preset.Deployment.Fog;
        fog.Publish.CreateImage = false;
        fog.Publish.UploadSnapins = true;
        var software = new SoftwareItem
        {
            Name = name + " OpenSSL [été] : 100 %",
            Kind = SoftwareKind.PowerShell,
            Source = installer,
            Arguments = "-Cle {secret}",
            SecretArguments = SecretValue.FromPlain("cle-" + name),
            RestartAfter = RestartBehavior.Always,
        };
        preset.PostSetup.Software.Add(software);
        preset.PostSetup.Software.Add(new SoftwareItem { Name = name + " en ligne", Kind = SoftwareKind.Winget, PackageId = "VideoLAN.VLC" });
        var expected = name + " OpenSSL (été) - 100 _";
        try
        {
            var first = await RunAsync(client, preset, apply: true);
            Assert.False(first.HasFailures);
            Assert.Equal([expected, name + " en ligne"], first.Items.Select(i => i.Name));
            var snapin = (await client.FindSnapinByNameAsync(expected))!;
            Assert.Equal("cmd.exe", snapin.RunWith);
            Assert.Equal("/d /s /c \"\"[FOG_SNAPIN_PATH]\\ntlike-install.cmd\"\"", snapin.RunWithArgs);
            Assert.True(snapin.Size > 0);
            Assert.Equal(["0=success", "1618=retry", "3010=reboot"], snapin.ReturnCodes!.Split('\n', StringSplitOptions.TrimEntries).Order());
            output.WriteLine($"fichier {snapin.File} ; redémarrage {snapin.Reboot} ; arrêt {snapin.Shutdown}");
            Assert.False((await RunAsync(client, preset, apply: true)).HasChanges);

            software.RestartAfter = RestartBehavior.AtEnd;
            var second = await RunAsync(client, preset, apply: true);
            Assert.Equal(["redémarrage", "fichier"], Assert.Single(second.Items, i => i.Outcome == FogPublishOutcome.Updated).Changes.Select(c => c.Label));
            snapin = (await client.GetSnapinAsync(snapin.Id!.Value))!;
            output.WriteLine($"fichier {snapin.File} ; redémarrage {snapin.Reboot} ; arrêt {snapin.Shutdown}");
            Assert.False((await RunAsync(client, preset, apply: true)).HasChanges);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }
    }

    [LiveFogFact]
    public async Task QuickRegistration_WithASerialNumber()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var preset = new Preset { Name = name };
        var registration = preset.Deployment.Fog.Registration;
        registration.Enabled = true;
        registration.Slug = name;
        registration.NameMask = "{SYSSERIAL}";
        registration.DefaultForUnknownHosts = true;
        registration.Groups.Add(name + "-inscrits");
        try
        {
            var first = await RunAsync(client, preset, apply: true);
            Assert.False(first.HasFailures);
            var after = await client.ListSettingsAsync();
            Assert.Equal("{SYSSERIAL}", after["FOG_QUICKREG_SYS_NAME"].Value);
            Assert.Equal("1", after["FOG_QUICKREG_AUTOPOP"].Value);
            var entry = await client.FindPxeMenuEntryAsync("ntlike.reg." + name);
            Assert.True(entry!.Default);
            Assert.Equal("mode=autoreg", entry.Args);
            Assert.False((await RunAsync(client, preset, apply: true)).HasChanges);

            registration.DefaultForUnknownHosts = false;
            await RunAsync(client, preset, apply: true);
            Assert.False((await client.FindPxeMenuEntryAsync("ntlike.reg." + name))!.Default);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }
    }

    /// <summary>
    /// Un preset qui ne règle que le menu choisit l'entrée d'un autre, qui efface les postes inconnus : l'avertissement suit ce que FOG
    /// propose vraiment à un poste inconnu, menu montré puis masqué.
    /// </summary>
    [LiveFogFact]
    public async Task DefaultEntryOfAnotherPreset_IsToldWhenItWipesUnknownHosts()
    {
        var name = Unique();
        var entry = "ntlike.reg." + name;
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var other = new Preset { Name = name };
        other.Deployment.Fog.Registration.Enabled = true;
        other.Deployment.Fog.Registration.Slug = name;
        var preset = new Preset { Name = name + "-menu" };
        preset.Deployment.Fog.Publish.CreateImage = false;
        preset.Deployment.Fog.Menu.Enabled = true;
        preset.Deployment.Fog.Menu.DefaultEntry = entry;
        preset.Deployment.Fog.Menu.Hidden = false;
        try
        {
            Assert.False((await RunAsync(client, other, apply: true)).HasFailures);
            foreach (var apply in new[] { false, true, false })
            {
                var report = await RunAsync(client, preset, apply);
                Assert.False(report.HasFailures);
                Assert.Contains($"« {entry} »", Assert.Single(report.Items.SelectMany(i => i.Warnings)), StringComparison.Ordinal);
            }

            Assert.Contains($"choose --default {entry} ", await MenuAsync(), StringComparison.Ordinal);

            preset.Deployment.Fog.Menu.Hidden = true;
            foreach (var apply in new[] { false, true })
            {
                Assert.Empty((await RunAsync(client, preset, apply)).Items.SelectMany(i => i.Warnings));
            }

            Assert.DoesNotContain("choose ", await MenuAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }

        async Task<string> MenuAsync()
        {
            var mac = RandomMac();
            using var http = new HttpClient();
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["mac"] = mac, ["mac0"] = mac, ["arch"] = "x86_64", ["platform"] = "efi" });
            using var answer = await http.PostAsync(new Uri(Variable("HTTP_URL").TrimEnd('/') + "/service/ipxe/boot.php"), form);
            var script = await answer.Content.ReadAsStringAsync();
            output.WriteLine(script);
            return script;
        }
    }

    [LiveFogFact]
    public async Task Tasks_NowScheduledAndCancelled()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        FogHost? host = null;
        try
        {
            var image = await client.CreateImageAsync(FogImageDefinition.FromOptions(new FogOptions { ImageName = name }, name, build: 26200));
            var group = await client.CreateGroupAsync(new FogGroupDefinition { Name = name });
            host = await client.RegisterHostAsync(new FogHostRegistration { Name = name.ToUpperInvariant(), Macs = [RandomMac()], ImageId = image.Id });
            var id = host.Id!.Value;
            await client.AddHostsToGroupAsync(group.Id!.Value, [id]);
            Assert.Equal([id], await client.ListGroupHostIdsAsync(group.Id.Value));

            foreach (var type in new[] { FogTaskTypes.Deploy, FogTaskTypes.Capture, FogTaskTypes.HardwareInventory, FogTaskTypes.Memtest, FogTaskTypes.DiskSurfaceTest, FogTaskTypes.FastWipe })
            {
                var launch = await client.LaunchTaskAsync(FogTaskTarget.Host(id), new FogTaskOptions { TaskTypeId = type, Wake = false });
                Assert.Single(launch.TaskIds);
                Assert.Contains(await client.ListActiveTasksAsync(), t => t.Id == launch.TaskIds[0] && t.TypeId == type);
                Assert.True(await client.CancelTasksAsync(FogTaskTarget.Host(id)));
            }

            await client.LaunchTaskAsync(FogTaskTarget.Host(id), new FogTaskOptions { TaskTypeId = FogTaskTypes.WakeUp });
            var multicast = await client.LaunchTaskAsync(FogTaskTarget.Group(group.Id.Value), new FogTaskOptions { TaskTypeId = FogTaskTypes.Multicast, Shutdown = true });
            Assert.Single(multicast.TaskIds);
            var session = Assert.Single(await client.ListMulticastSessionsAsync());
            Assert.True(await client.CancelMulticastSessionAsync(session.Id!.Value));
            await client.CancelTasksAsync(FogTaskTarget.Group(group.Id.Value));

            var once = await client.LaunchTaskAsync(
                FogTaskTarget.Host(id), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, Shutdown = true }, FogTaskSchedule.At(DateTimeOffset.UtcNow.AddDays(2)));
            var weekly = await client.LaunchTaskAsync(
                FogTaskTarget.Group(group.Id.Value), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, Wake = true, Name = name }, FogTaskSchedule.Cron("30 22 * * 5"));
            var planned = await client.ListScheduledTasksAsync();
            Assert.Contains(planned, t => t.Id == once.ScheduledTaskId && !t.IsRecurring && t.TargetId == id && t.Shutdown == true);
            Assert.Contains(planned, t => t.Id == weekly.ScheduledTaskId && t is { IsRecurring: true, IsGroupTask: true, Schedule: "30 22 * * 5" });
            Assert.True(await client.CancelScheduledTaskAsync(once.ScheduledTaskId!.Value));
            Assert.True(await client.CancelScheduledTaskAsync(weekly.ScheduledTaskId!.Value));
            Assert.DoesNotContain(await client.ListScheduledTasksAsync(), t => t.Id == once.ScheduledTaskId || t.Id == weekly.ScheduledTaskId);

            Assert.Contains(await client.ListTaskHistoryAsync(50), t => t.HostName == host.Name);
            Assert.NotEmpty(await client.ListHistoryAsync(20));
            await client.RemoveHostsFromGroupAsync(group.Id.Value, [id]);
            Assert.Empty(await client.ListGroupHostIdsAsync(group.Id.Value));
        }
        finally
        {
            if (host?.Id is { } hostId)
            {
                await client.CancelHostTaskAsync(hostId);
                await client.DeleteHostAsync(hostId);
            }

            await CleanAsync(client, name, settings);
        }
    }

    [LiveFogFact]
    public async Task GenericAccess_CreatesReadsAndDeletes()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var software = await client.CreateAsync(FogClasses.Software, new FogSoftware { Name = name, Backend = "winget", Package = "7zip.7zip", State = "present", IsEnabled = true });
        var model = await client.CreateAsync(FogClasses.HardwareModel, new FogHardwareModel { Name = name });
        var bundle = await client.CreateAsync(FogClasses.Bundle, new FogBundle { Name = name, Description = "essai" });
        try
        {
            var changed = await client.UpdateAsync(FogClasses.Software, software.Id!.Value, new FogSoftware { Description = "changé" });
            Assert.Equal("changé", changed.Description);
            Assert.Equal("7zip.7zip", changed.Package);
            Assert.Contains((await client.SearchAsync<FogHardwareModel>(FogClasses.HardwareModel, name)).Data, m => m.Id == model.Id);
            Assert.Equal(name, (await client.GetAsync(FogClasses.Bundle, bundle.Id!.Value))!.Value.GetProperty("name").GetString());
            await client.SendAsync(HttpMethod.Put, FogClasses.Bundle, bundle.Id, new JsonObject { ["description"] = "autre" });
            Assert.Equal("autre", (await client.GetAsync<FogBundle>(FogClasses.Bundle, bundle.Id.Value))!.Description);
        }
        finally
        {
            await client.DeleteAsync(FogClasses.Software, software.Id!.Value);
            await client.DeleteAsync(FogClasses.HardwareModel, model.Id!.Value);
            await client.DeleteAsync(FogClasses.Bundle, bundle.Id!.Value);
        }

        Assert.Null(await client.GetAsync<FogBundle>(FogClasses.Bundle, bundle.Id.Value));
    }

    [LiveFogFact]
    public async Task HostImport_CreatesThenUpdatesThenSkips()
    {
        var name = Unique();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var (first, second, extra) = (RandomMac(), RandomMac(), RandomMac());
        try
        {
            await client.CreateImageAsync(FogImageDefinition.FromOptions(new FogOptions { ImageName = name }, name, build: 26200));
            var csv = FogHostCsv.Parse($"Nom;Adresse MAC;Description;Image;Groupe\n{name}-1;{first};Accueil;{name};{name}-salle\n{name}-2;{second.Replace(':', '-')};;;{name}-salle\n;zz;;;\n");
            var options = new FogHostImportOptions { Mapping = csv.SuggestMapping() };
            var rows = await FogHostImporter.CheckAsync(client, csv, options);
            Assert.Equal([FogHostImportAction.Create, FogHostImportAction.Create, FogHostImportAction.Invalid], rows.Select(r => r.Action));
            var results = await FogHostImporter.ApplyAsync(client, rows);
            Assert.All(results, r => Assert.Null(r.Error));
            var group = await client.FindGroupByNameAsync(name + "-salle");
            Assert.Equal(results.Select(r => r.HostId!.Value).Order(), (await client.ListGroupHostIdsAsync(group!.Id!.Value)).Order());
            Assert.All(await FogHostImporter.CheckAsync(client, csv, options), r => Assert.NotEqual(FogHostImportAction.Create, r.Action));

            var changed = FogHostCsv.Parse($"nom,mac,description\n{name}-1,{first} {extra},Bureau\n");
            var update = await FogHostImporter.CheckAsync(client, changed, new FogHostImportOptions { Mapping = changed.SuggestMapping(), UpdateExisting = true });
            Assert.Null(Assert.Single(await FogHostImporter.ApplyAsync(client, update)).Error);
            var host = await client.GetHostAsync(results[0].HostId!.Value);
            Assert.Equal("Bureau", host!.Description);
            Assert.Equal(new[] { first, extra }.Order(), host.Macs!.Order());
        }
        finally
        {
            foreach (var host in (await client.ListAllAsync<FogHost>(FogClasses.Host)).Where(h => h.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true))
            {
                await client.DeleteHostAsync(host.Id!.Value);
            }

            await CleanAsync(client, name, settings);
        }
    }

    [LiveFogFact]
    public async Task ServerState_IsRead()
    {
        using var client = await FogApiClient.CreateAsync(Options);
        using var session = HasWebAccount ? await FogWebSession.SignInAsync(Options, Variable("WEB_USER"), SecretValue.FromPlain(Variable("WEB_PASSWORD"))) : null;
        var state = await FogServerState.ReadAsync(client, session);
        output.WriteLine($"{state.Version} ; {state.Authority?.Fingerprint}");
        output.WriteLine(string.Join(" ; ", state.Services.Select(s => $"{s.Label}={s.Enabled}")));
        output.WriteLine(string.Join(" ; ", state.Nodes.Select(n => $"{n.Node.Name} {n.Online} {n.Space}")));
        Assert.False(string.IsNullOrEmpty(state.Version));
        Assert.Contains(state.Services, s => s.Label == "Tâches planifiées");
        Assert.NotEmpty(state.Nodes);
        Assert.NotNull(state.Authority);
    }

    private async Task<FogPublishReport> RunAsync(FogApiClient client, Preset preset, bool apply)
    {
        using var publisher = new FogPublisher(
            client,
            preset,
            new FogPublishInputs { Build = 26200 },
            signIn: token => HasWebAccount ? FogWebSession.FromPresetAsync(preset.Deployment.Fog.Publish, Options, null, token) : Task.FromResult<FogWebSession?>(null));
        var report = apply ? await publisher.PublishAsync() : await publisher.PreviewAsync();
        output.WriteLine($"--- {(apply ? "publication" : "aperçu")} : {report.Summary}");
        foreach (var item in report.Items)
        {
            output.WriteLine(item.ToString());
            foreach (var warning in item.Warnings)
            {
                output.WriteLine("    ! " + warning);
            }
        }

        return report;
    }

    private static string RandomMac()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return $"02:{bytes[0]:x2}:{bytes[1]:x2}:{bytes[2]:x2}:{bytes[3]:x2}:{bytes[4]:x2}";
    }

    private static async Task CleanAsync(FogApiClient client, string name, IReadOnlyDictionary<string, FogSetting> settings)
    {
        async Task Remove<T>(string fogClass, Func<T, string?> text)
            where T : FogEntity
        {
            foreach (var item in (await client.ListAllAsync<T>(fogClass)).Where(i => text(i)?.Contains(name, StringComparison.OrdinalIgnoreCase) == true))
            {
                await client.DeleteAsync(fogClass, item.Id!.Value);
            }
        }

        await Remove<FogRegistrationProfile>(FogClasses.RegistrationProfile, p => p.Slug);
        await Remove<FogPxeMenuEntry>(FogClasses.PxeMenu, e => e.Name);
        await Remove<FogGroup>(FogClasses.Group, g => g.Name);
        await Remove<FogSnapin>(FogClasses.Snapin, s => s.Name);
        await Remove<FogImage>(FogClasses.Image, i => i.Name);
        foreach (var (key, now) in await client.ListSettingsAsync())
        {
            if (settings.TryGetValue(key, out var before) && before.Value is not null && now.Value != before.Value
                && (key.Contains("QUICKREG", StringComparison.Ordinal) || key.Contains("MENU", StringComparison.Ordinal) || key.Contains("AD_DEFAULT", StringComparison.Ordinal)))
            {
                await client.UpdateSettingAsync(now.Id!.Value, before.Value);
            }

            if (key == "FOG_AD_DEFAULT_PASSWORD")
            {
                await client.UpdateSettingAsync(now.Id!.Value, string.Empty);
            }
        }
    }
}
