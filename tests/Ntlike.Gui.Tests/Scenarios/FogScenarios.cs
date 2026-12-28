using System.Text.Json.Nodes;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États de la page « FOG » avec un serveur : listes remplies, formulaires ouverts, publication, erreurs.</summary>
internal sealed class FogScenarios : IGuiScenarioSource
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public IReadOnlyList<Type> Pages => [typeof(FogViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("fog", static (host, dism) =>
        {
            Connect(host, dism);
            var fog = host.Get<FogViewModel>();
            Wait(fog.Hosts.RefreshAsync());
            fog.Hosts.Hosts[1].IsChecked = true;
            fog.Hosts.Hosts[2].IsChecked = true;
        }),

        // Formulaire d'un poste, aperçu de la publication, entrée du menu ouverte, sessions multicast.
        new("fog-poste", static (host, dism) =>
        {
            Connect(host, dism);
            var fog = host.Get<FogViewModel>();
            Wait(fog.Hosts.RefreshAsync());
            fog.Hosts.SelectedHost = fog.Hosts.Hosts.First(h => h.Name == "PC-ACCUEIL-01");
            Wait(fog.Hosts.EditCommand.ExecuteAsync(null));
            Wait(fog.Image.PublishNow.PreviewCommand.ExecuteAsync(null));
            Wait(fog.Menu.RefreshCommand.ExecuteAsync(null));
            fog.Menu.SelectedEntry = fog.Menu.Entries[^1];
            fog.Menu.EditCommand.Execute(null);
            fog.Tasks.View = FogTaskView.Multicast;
        }),

        // Plusieurs postes à la fois ; tâches planifiées ; publication en cours.
        new("fog-lot", static (host, dism) =>
        {
            Connect(host, dism);
            var fog = host.Get<FogViewModel>();
            Wait(fog.Hosts.RefreshAsync());
            fog.Hosts.AllChecked = true;
            Wait(fog.Hosts.EditCommand.ExecuteAsync(null));
            ((FogHostFormViewModel)fog.Hosts.Panel!).JoinsDomain = true;
            fog.Tasks.View = FogTaskView.Scheduled;
            Wait(fog.Image.PublishNow.PreviewCommand.ExecuteAsync(null));
            host.Get<FakeFogSite>().Delay = static (route, token) => route.StartsWith("group", StringComparison.Ordinal) ? Task.Delay(TimeSpan.FromMinutes(5), token) : Task.CompletedTask;
            _ = fog.Image.PublishNow.SendCommand.ExecuteAsync(null);
        }),

        // Importation vérifiée ; historique des tâches.
        new("fog-import", static (host, dism) =>
        {
            Connect(host, dism);
            var fog = host.Get<FogViewModel>();
            fog.Hosts.ImportCommand.Execute(null);
            var file = Path.Combine(Path.GetTempPath(), "ntlike-postes.csv");
            File.WriteAllText(file, """
                Nom;Adresse MAC;Image;Groupes;Disque
                PC-ACCUEIL-01;0A:1B:2C:00:00:01;Windows 11 24H2 Accueil;Accueil;
                PC-SALLE-101;0A:1B:2C:00:01:01;Windows 11 24H2 Accueil;Salles, Bâtiment B;plus petit
                PC-SALLE-102;0A:1B:2C:00:01:02;Windows 11 24H2 Accueil;Salles;/dev/nvme0n1
                PC-SALLE-103;0A:1B:2C:00:01;Windows 11 24H2 Accueil;Salles;
                PC-SALLE-104-RESERVE;0A:1B:2C:00:01:04;;Salles;petit
                """);
            Wait(((FogHostImportViewModel)fog.Hosts.Panel!).LoadAsync(file));
            fog.Tasks.View = FogTaskView.History;
        }),

        // Tâche planifiée sur un groupe.
        new("fog-tache", static (host, dism) =>
        {
            Connect(host, dism);
            var fog = host.Get<FogViewModel>();
            Wait(fog.Hosts.RefreshAsync());
            fog.Hosts.AllChecked = true;
            fog.Hosts.LaunchCommand.Execute(null);
            var form = (FogHostTaskViewModel)fog.Hosts.Panel!;
            form.TaskType = FogTaskTypes.Multicast;
            form.Group.Text = "Salles";
            form.When = FogTaskWhen.Once;
        }),

        // Extension d'inscription, docks ignorés, et postes comparés au preset.
        new("fog-identite", static (host, dism) =>
        {
            Connect(host, dism, configure: static preset =>
            {
                preset.Domain.Mode = DomainJoinMode.FogClient;
                preset.Domain.OrganizationalUnit = "OU=Postes,DC=exemple,DC=fr";
                preset.Unattend.ComputerNameIgnoredAddresses.Add("00:50:B6");
                var registration = preset.Deployment.Fog.Registration;
                registration.NameMask = "UC{MAC:12}";
                registration.Plugin.Enabled = true;
                registration.Plugin.PrimaryDisk = "/dev/nvme0n1";
                registration.SmbiosIdentity = FogSmbiosIdentity.Register;
            });
            var fog = host.Get<FogViewModel>();
            Wait(fog.Hosts.RefreshAsync());
            fog.Hosts.ApplyPresetCommand.Execute(null);
            var panel = (FogHostSyncViewModel)fog.Hosts.Panel!;
            Wait(Task.Delay(300));
            panel.Rename = true;
            Wait(panel.CheckAsync());
        }),

        // Certificat refusé, valeurs à corriger.
        new("fog-erreur", static (host, _) =>
        {
            var preset = new Preset { Name = "Postes" };
            var options = preset.Deployment.Fog;
            options.Enabled = true;
            options.ServerUrl = FakeFogSite.Url;
            options.ImagePath = "chemin avec espace/é";
            options.ImageCompression = 40;
            options.Publish.Enabled = true;
            options.Registration.Enabled = true;
            options.Registration.Slug = "Mauvais Nom";
            options.Capture.Enabled = true;
            options.InstallClient = true;
            options.ModelDrivers.Enabled = true;
            options.ModelDrivers.Models.Add(new FogModelDrivers { Model = "OptiPlex 7020" });
            host.Session.LoadPreset(preset, @"C:\Presets\postes.ntlike.json");
            var connection = host.Get<FogConnection>();
            connection.Error = "Le certificat du serveur FOG n'est pas reconnu.";
            connection.Detail = "The remote certificate is invalid because of errors in the certificate chain: UntrustedRoot";
            connection.IsCertificateRefused = true;
            connection.State = FogConnectionState.Failed;
        }),
    ];

    /// <summary>Preset complet et serveur rempli, connexion ouverte.</summary>
    internal static void Connect(TestHost host, FakeDismService dism, string address = FakeFogSite.Url, Action<Preset>? configure = null)
    {
        var preset = CreatePreset();
        preset.Deployment.Fog.ServerUrl = address;
        configure?.Invoke(preset);
        host.Session.LoadPreset(preset, @"C:\Presets\postes-fog.ntlike.json");
        SampleImage.Mount(host, dism);
        Fill(host.Get<FakeFogSite>());
        Wait(host.Get<FogConnection>().ConnectAsync());
    }

    internal static void Wait(Task task)
    {
        if (!WpfHost.PumpWhile(() => !task.IsCompleted, Patience))
        {
            throw new TimeoutException("Préparation du scénario trop longue.");
        }

        task.GetAwaiter().GetResult();
    }

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Windows 11 24H2 Accueil" };
        preset.Domain.Domain = "exemple.fr";
        preset.Domain.Username = "svc-jonction";
        preset.Domain.Password = SecretValue.PromptAtBuild();
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = FakeFogSite.Url;
        fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        fog.CaFingerprint = FakeFogAccess.Fingerprint;
        fog.OsId = 10;
        fog.StorageGroupId = 1;
        fog.ImageCompression = 9;
        fog.Publish.Enabled = true;
        fog.Publish.Groups.AddRange(["Accueil", "Salles"]);
        fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Only, UsedDisk = UsedDiskAction.Ask };
        fog.Publish.UserName = "fog";
        fog.Publish.Password = SecretValue.FromPlain(FakeFogSite.WebPassword);
        fog.Registration.Enabled = true;
        fog.Registration.Groups.Add("Accueil");
        fog.Menu.Enabled = true;
        fog.Menu.TimeoutSeconds = 5;
        fog.Capture.Enabled = true;
        fog.Capture.VirtualSwitch = "Réseau de l'atelier";
        fog.InstallClient = true;
        fog.ClientMsiPath = @"D:\Logiciels\FOG\fog-agent.msi";
        fog.ModelDrivers.Enabled = true;
        fog.ModelDrivers.Models.AddRange(
        [
            new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\Pilotes\Dell\Latitude 5450\Windows 11" },
            new FogModelDrivers { Model = "HP EliteBook 840", Match = FogModelMatch.Prefix, Path = @"D:\Pilotes\HP\EliteBook 840 G11" },
            new FogModelDrivers { Model = "ThinkCentre M70q Gen 5", Path = string.Empty, Enabled = false },
        ]);
        fog.Ssh.Enabled = true;
        fog.Ssh.UserName = "deploiement";
        fog.Ssh.Password = SecretValue.PromptAtBuild();
        fog.Ssh.HostKeyFingerprint = FakeFogAccess.SshKey;
        fog.GenerateIpxeMenu = true;
        return preset;
    }

    private static void Fill(FakeFogSite site)
    {
        var image = site.AddImage("Windows 11 24H2 Accueil");
        site.AddImage("Windows Server 2025 Fichiers");
        var desks = site.AddGroup("Accueil");
        var rooms = site.AddGroup("Salles");
        site.AddGroup("Salle informatique du bâtiment B, deuxième étage");
        site.AddSnapin("7-Zip");
        site.AddSnapin("LibreOffice 25.8");
        var first = site.AddHost("PC-ACCUEIL-01", "0a:1b:2c:00:00:01", "Latitude 5450", image, desks);
        site.Add("macaddressassociation", new JsonObject { ["hostID"] = first, ["mac"] = "0a:1b:2c:00:00:f1", ["primary"] = false });
        var details = site.Named("host", "PC-ACCUEIL-01");
        details["lastping"] = "2026-12-22 08:14:00";
        details["pingstatuscode"] = 0;
        details["lastcheckin"] = "2026-12-22 08:12:00";
        details["useAD"] = "1";
        details["ADDomain"] = "exemple.fr";
        details["ADOU"] = "OU=Accueil,DC=exemple,DC=fr";
        details["ADUser"] = "svc-jonction";
        details["description"] = "Guichet d'entrée";
        var second = site.AddHost("PC-ACCUEIL-02", "0a:1b:2c:00:00:02", "HP EliteBook 840 G11", image, desks, rooms);
        var third = site.AddHost("PC-SALLE-01", "0a:1b:2c:00:00:03", "ThinkCentre M70q Gen 5 (12TD0012FR)", image, rooms);
        site.AddHost("SRV-FICHIERS", "0a:1b:2c:00:00:04", "PowerEdge R660");
        site.AddHost("0a1b2c000005", "0a:1b:2c:00:00:05");
        site.Named("host", "0a1b2c000005")["pending"] = true;
        foreach (var inventory in site.All("inventory"))
        {
            inventory["hdmodel"] = "SAMSUNG MZVL2512HCJQ-00B07";
            inventory["hdserial"] = "S64DNF0R912345";
        }

        site.AddTask(first, FogTaskTypes.Deploy, percent: "42", remaining: "00:06:12");
        site.AddTask(second, FogTaskTypes.Deploy, state: 1);
        site.AddTask(third, FogTaskTypes.AllSnapins);
        site.Add("multicastsession", new JsonObject { ["name"] = "Salles", ["stateID"] = 3, ["percent"] = 63, ["clients"] = 24, ["image"] = image, ["starttime"] = "2026-12-22 08:20:00" });
        site.Add("scheduledtask", new JsonObject { ["name"] = "Nuit", ["hostID"] = rooms, ["isGroupTask"] = "1", ["taskTypeID"] = 1, ["type"] = "C", ["minute"] = "0", ["hour"] = "20", ["dayOfMonth"] = "*", ["month"] = "*", ["dayOfWeek"] = "1-5", ["imageID"] = image });
        site.Add("tasklog", new JsonObject { ["taskID"] = 1, ["stateID"] = 4, ["createdTime"] = "2026-12-21 20:04:00", ["hostName"] = "PC-ACCUEIL-01", ["taskTypeName"] = "Deploy", ["imageName"] = "Windows 11 24H2 Accueil" });
        site.Add("tasklog", new JsonObject { ["taskID"] = 2, ["stateID"] = 6, ["createdTime"] = "2026-12-21 20:01:00", ["hostName"] = "PC-SALLE-01", ["taskTypeName"] = "All Snapins", ["imageName"] = "Windows 11 24H2 Accueil" });
        site.Add("pxemenuoptions", new JsonObject { ["name"] = "fog.reginput", ["description"] = "Perform Full Host Registration and Inventory", ["default"] = false, ["regMenu"] = 0, ["order"] = 2, ["parent"] = 0 });
        site.Add("pxemenuoptions", new JsonObject
        {
            ["name"] = "ntlike.depannage",
            ["description"] = "Dépannage WinPE",
            ["default"] = false,
            ["regMenu"] = 2,
            ["order"] = 40,
            ["parent"] = 0,
            ["params"] = "kernel ${boot-url}/service/ipxe/wimboot gui\ninitrd ${boot-url}/service/ipxe/boot.wim boot.wim\nboot || goto MENU",
        });
    }
}
