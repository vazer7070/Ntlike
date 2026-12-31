using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.System;

/// <summary>
/// Applications système, services et pilotes fournis avec Windows dont le retrait a des conséquences importantes. Aucun n'est
/// refusé : la validation et les pages montrent la conséquence.
/// </summary>
public static class CriticalContent
{
    private const string NoStart = "Windows ne démarre plus";
    private const string NoSession = "aucune session ne s'ouvre";
    private const string NoShell = "pas de menu Démarrer ni de barre des tâches";
    private const string NoNetwork = "aucune connexion réseau";
    private const string NoDisk = "le disque n'est plus lisible";

    private static readonly IReadOnlyDictionary<string, string> SystemApps = Map(
        (NoShell, "MicrosoftWindows.Client.CBS_cw5n1h2txyewy MicrosoftWindows.Client.Core_cw5n1h2txyewy "
            + "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy ShellExperienceHost_cw5n1h2txyewy Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy "
            + "Microsoft.UI.Xaml.CBS_8wekyb3d8bbwe MicrosoftWindows.UndockedDevKit_cw5n1h2txyewy Microsoft.WindowsAppRuntime.CBS_8wekyb3d8bbwe "
            + "Microsoft.WindowsAppRuntime.vNext.CBS_8wekyb3d8bbwe"),
        ("pas de recherche ni de menu Démarrer", "Microsoft.Windows.Search_cw5n1h2txyewy"),
        ("l'Explorateur de fichiers est incomplet", "MicrosoftWindows.Client.FileExp_cw5n1h2txyewy"),
        ("le premier démarrage reste bloqué", "Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy MicrosoftWindows.Client.OOBE_cw5n1h2txyewy "
            + "Microsoft.Windows.OOBENetworkConnectionFlow_cw5n1h2txyewy Microsoft.Windows.OOBENetworkCaptivePortal_cw5n1h2txyewy"),
        ("pas de connexion aux comptes professionnels", "Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy"),
        ("pas de connexion aux comptes Microsoft", "Microsoft.AccountsControl_cw5n1h2txyewy"),
        ("les fenêtres d'identification ne s'ouvrent plus", "microsoft.creddialoghost_cw5n1h2txyewy"),
        ("pas d'application Paramètres", "ImmersiveControlPanel"));

    private static readonly IReadOnlyDictionary<string, string> Services = Map(
        (NoStart, "ACPI pci disk partmgr volmgr volmgrx volume mountmgr Ntfs FltMgr CLFS CNG KSecDD KSecPkg vdrvroot storahci stornvme Wof Wdf01000 "
            + "RpcSs DcomLaunch RpcEptMapper LSM SamSs Power PlugPlay BrokerInfrastructure SystemEventsBroker CoreMessagingRegistrar"),
        (NoSession, "ProfSvc UserManager gpsvc KeyIso TokenBroker StateRepository Schedule EventSystem"),
        ("pas d'affichage sans pilote graphique", "BasicDisplay BasicRender DXGKrnl"),
        ("clavier ou souris inutilisable", "kbdclass kbdhid mouclass mouhid i8042prt HidUsb USBXHCI USBHUB3"),
        (NoNetwork, "Tcpip AFD NDIS nsi Dhcp Dnscache NlaSvc netprofm"),
        ("pas de domaine ni de partage réseau", "LanmanWorkstation Netlogon"),
        ("le pare-feu ne filtre plus rien", "BFE MpsSvc"),
        ("les signatures ne sont plus vérifiées", "CryptSvc"),
        ("plus de journaux d'événements", "EventLog"),
        ("les outils d'administration ne répondent plus", "Winmgmt"),
        ("les logiciels .msi ne s'installent plus", "msiserver"),
        ("plus d'installation de mises à jour ni de fonctionnalités", "TrustedInstaller"),
        ("Windows n'est plus activé", "sppsvc"),
        ("plus de son", "AudioSrv AudioEndpointBuilder"));

    private static readonly IReadOnlyDictionary<string, string> InboxDrivers = Map(
        (NoStart, "acpi.inf pci.inf machine.inf hal.inf cpu.inf swenum.inf vdrvroot.inf mssmbios.inf c_computer.inf c_system.inf"),
        (NoDisk, "disk.inf volmgr.inf volume.inf volsnap.inf spaceport.inf mshdc.inf stornvme.inf nvmedisk.inf c_diskdrive.inf c_volume.inf c_hdc.inf "
            + "c_scsiadapter.inf c_nvmedisk.inf"),
        ("clavier ou souris inutilisable", "keyboard.inf msmouse.inf input.inf usb.inf usbport.inf usbhub3.inf usbxhci.inf c_keyboard.inf c_mouse.inf "
            + "c_hidclass.inf c_usb.inf"),
        ("pas d'affichage sans pilote graphique", "basicdisplay.inf basicrender.inf display.inf monitor.inf c_display.inf c_monitor.inf"),
        (NoNetwork, "nettcpip.inf netmscli.inf netserv.inf ndisuio.inf c_net.inf"),
        ("la machine virtuelle Hyper-V ne démarre plus", "wvmbus.inf wstorvsc.inf"));

    /// <summary>Éléments importants d'une liste et conséquence de leur retrait ; vide pour les listes qui ont un catalogue.</summary>
    public static IReadOnlyDictionary<string, string> For(RemovalList list) => list switch
    {
        RemovalList.SystemApps => SystemApps,
        RemovalList.Services => Services,
        RemovalList.InboxDrivers => InboxDrivers,
        _ => Map(),
    };

    /// <summary>Conséquence du retrait d'un élément (dossier, nom de service ou de .inf), ou null.</summary>
    public static string? ConsequenceOf(RemovalList list, string? name) =>
        name is not null && For(list).TryGetValue(name.Trim(), out var consequence) ? consequence : null;

    /// <summary>Éléments importants que retirent les motifs, avec leur conséquence.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> RemovedBy(RemovalList list, IEnumerable<string?>? patterns)
    {
        var set = RemovalPatterns.Parse(patterns);
        return For(list).Where(e => set.Match(NamesOf(list, e.Key)) is not null).ToList();
    }

    /// <summary>Avis de la validation : un par motif qui retire un élément important.</summary>
    internal static IEnumerable<(int Index, string Message, string? Detail)> Notices(RemovalList list, IReadOnlyList<string?>? patterns)
    {
        var set = RemovalPatterns.Parse(patterns);
        for (var i = 0; i < (patterns?.Count ?? 0); i++)
        {
            var pattern = patterns![i]?.Trim() ?? string.Empty;
            if (pattern.Length == 0 || RemovalPatterns.IsKeep(pattern))
            {
                continue;
            }

            var hits = For(list)
                .Where(e => NamesOf(list, e.Key).Any(n => Wildcard.IsMatch(n, pattern)) && !set.IsKept(NamesOf(list, e.Key)))
                .ToList();
            if (hits.Count == 0)
            {
                continue;
            }

            var consequences = hits.Select(h => h.Value).Distinct().ToList();
            yield return consequences.Count == 1
                ? (i, $"Sans {RemovalAdvice.Quote(pattern)}, {consequences[0]}.", null)
                : (i, $"{RemovalAdvice.Quote(pattern)} retire {hits.Count} éléments dont Windows dépend.", string.Join("\n", hits
                    .GroupBy(h => h.Value)
                    .Select(g => $"{char.ToUpperInvariant(g.Key[0])}{g.Key[1..]} : {string.Join(", ", g.Select(h => h.Key))}")));
        }
    }

    /// <summary>Noms auxquels les motifs sont comparés : dossier, puis identité pour une application système.</summary>
    internal static string[] NamesOf(RemovalList list, string name) => list switch
    {
        RemovalList.SystemApps when name.LastIndexOf('_') is > 0 and var separator => [name, name[..separator]],
        RemovalList.Tasks or RemovalList.DisabledTasks => [name, name.TrimStart('\\')],
        _ => [name],
    };

    private static IReadOnlyDictionary<string, string> Map(params (string Consequence, string Names)[] groups) =>
        groups.SelectMany(g => g.Names.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => (Name: n, g.Consequence)))
            .ToDictionary(e => e.Name, e => e.Consequence, StringComparer.OrdinalIgnoreCase);
}
