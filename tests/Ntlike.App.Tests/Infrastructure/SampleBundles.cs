using Ntlike.Core.Catalog;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Ensembles de démonstration, indépendants du catalogue livré.</summary>
public static class SampleBundles
{
    public static BundleCatalog Create() => new(
    [
        new RemovalBundle
        {
            Id = "edge",
            Name = "Microsoft Edge",
            Description = "Navigateur, mise à jour automatique et raccourcis.",
            Category = "Navigateur",
            Risk = RiskLevel.Caution,
            Notes = "Certaines applications ouvrent leurs liens dans Edge.",
            RemoveAppx = ["Microsoft.MicrosoftEdge.Stable"],
            RemoveSystemApps = ["Microsoft.MicrosoftEdgeDevToolsClient_*"],
            RemovePackages = ["Microsoft-Windows-Internet-Browser-Package~*"],
            RemovePaths = [@"Program Files (x86)\Microsoft\Edge", @"Program Files (x86)\Microsoft\EdgeUpdate"],
            RemoveTasks = [@"\MicrosoftEdgeUpdate*"],
            RemoveServices = ["edgeupdate", "edgeupdatem"],
            Registry = [RegistryOperation.SetDword(@"HKLM\SOFTWARE\Microsoft\EdgeUpdate", "DoNotUpdateToEdgeWithChromium", 1)],
        },
        new RemovalBundle
        {
            Id = "onedrive",
            Name = "OneDrive",
            Description = "Client de synchronisation et son installation automatique.",
            Category = "Cloud",
            Risk = RiskLevel.Safe,
            RemovePaths = [@"Windows\System32\OneDriveSetup.exe", @"Windows\SysWOW64\OneDriveSetup.exe"],
            RemovePackages = ["Microsoft-Windows-OneDrive-Setup-Package~*"],
        },
        new RemovalBundle
        {
            Id = "xbox",
            Name = "Xbox et jeux",
            Description = "Barre de jeu, services Xbox et tâches de sauvegarde.",
            Category = "Jeux",
            Risk = RiskLevel.Safe,
            RemoveAppx = ["Microsoft.GamingApp", "Microsoft.Xbox*"],
            RemoveSystemApps = ["Microsoft.XboxGameCallableUI_*"],
            RemoveTasks = [@"\Microsoft\XblGameSave\*"],
            DisableServices = ["XblAuthManager", "XblGameSave"],
        },
        new RemovalBundle
        {
            Id = "consumer",
            Name = "Applications grand public",
            Description = "Actualités, météo, solitaire et suggestions.",
            Category = "Applications",
            Risk = RiskLevel.Safe,
            RemoveAppx = ["Clipchamp.Clipchamp", "Microsoft.Bing*", "Microsoft.MicrosoftSolitaireCollection"],
            Requires = ["xbox"],
        },
        new RemovalBundle
        {
            Id = "windows10-only",
            Name = "Cortana",
            Category = "Applications",
            Risk = RiskLevel.Safe,
            MaxBuild = 19045,
            RemoveAppx = ["Microsoft.549981C3F5F10"],
        },
    ]);
}
