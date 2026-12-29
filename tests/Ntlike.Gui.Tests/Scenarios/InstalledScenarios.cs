using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Windows installé » : ordinateur ouvert, comparé, corrigé.</summary>
internal sealed class InstalledScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(InstalledViewModel), typeof(SourceViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("installe-ferme", static (host, dism) => Open(host)),
        new("installe-differences", static (host, _) =>
        {
            host.Installed.Comparison = Comparison();
            var page = Open(host);
            page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Preset.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-langues", static (host, _) =>
        {
            host.Installed.Comparison = Comparison() with
            {
                Differences =
                [
                    new() { Section = "features", Kind = DifferenceKind.Missing, Name = "Allemand (Allemagne) (de-DE)" },
                    new() { Section = "features", Kind = DifferenceKind.Missing, Name = "Allemand (Allemagne) : saisie et correction" },
                    new() { Section = "features", Kind = DifferenceKind.Present, Name = "es-ES" },
                    new() { Section = "settings", Kind = DifferenceKind.Different, Name = "Langue du système", Expected = "de-DE", Actual = "fr-FR" },
                    new() { Section = "settings", Kind = DifferenceKind.Different, Name = "Langue de l'écran d'accueil", Expected = "de-DE", Actual = "fr-FR" },
                    new() { Section = "settings", Kind = DifferenceKind.Different, Name = "Langue des nouveaux comptes", Expected = "de-DE", Actual = "fr-FR" },
                    new() { Section = "settings", Kind = DifferenceKind.Different, Name = "Édition", Expected = "Education", Actual = "Professional" },
                ],
                Notes = [],
            };
            OpenLanguages(host).Preset.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-edition", static (host, _) => OpenLanguages(host).Preset.ApplyCommand.Execute(null)),
        new("installe-simulation", static (host, _) =>
        {
            var page = Open(host);
            page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Preset.SimulateCommand.Execute(null);
        }),
        new("installe-reparer", static (host, _) =>
        {
            var repairs = host.Installed.Repairs;
            repairs[RepairKind.Store] = new() { Kind = RepairKind.Store, State = RepairState.Damaged, Text = "Composants endommagés, réparables", Details = ["DISM : le magasin de composants peut être réparé"] };
            repairs[RepairKind.Files] = new() { Kind = RepairKind.Files, State = RepairState.Damaged, Text = "2 fichiers endommagés", Details = [@"C:\Windows\System32\wuaueng.dll", @"C:\Windows\System32\fr-FR\comctl32.dll.mui"] };
            repairs[RepairKind.Recovery] = new() { Kind = RepairKind.Recovery, State = RepairState.Damaged, Text = "Désactivé, image présente" };
            var page = OpenWindows(host, 1);
            page.Repair.CheckCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-mettre-a-niveau", static (host, _) =>
        {
            host.Installed.Upgrade = host.Installed.Upgrade with
            {
                Findings =
                [
                    new() { Severity = IssueSeverity.Error, Text = "Langue du support : en-US, Windows est en fr-FR", Detail = "Setup ne garde les applications que dans la même langue." },
                    new() { Severity = IssueSeverity.Warning, Text = "BitLocker actif sur C:", Detail = string.Empty },
                ],
            };
            host.Installed.LastUpgrade = new() { State = UpgradeState.Failed, Text = "Échec 0xC1900208 : application incompatible", Advice = "Désinstallez l'application nommée, puis relancez.", Details = ["Ancien antivirus 12.4"], Logs = @"C:\$Windows.~BT\Sources\Panther" };
            var page = OpenWindows(host, 2);
            page.Upgrade.Media = @"\\srv-fichiers\images$\Win11-25H2-perso";
            page.Upgrade.CheckCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Upgrade.ReadResultCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-mettre-a-jour", static (host, _) =>
        {
            host.Installed.Updates.AddRange(
            [
                new() { Id = "a", Title = "2026-12 Mise à jour cumulative pour Windows 11, version 25H2 pour les systèmes x64 (KB5072033)", Kb = 5072033, Size = 912_000_000, Category = "Mises à jour de sécurité" },
                new() { Id = "b", Title = "Intel Corporation - Net - 12.19.2.65", Driver = true, Size = 4_200_000, Category = "Pilotes" },
            ]);
            host.Installed.History.AddRange(
            [
                new() { Date = new DateTimeOffset(2026, 12, 10, 8, 12, 0, TimeSpan.Zero), Title = "2026-11 Mise à jour cumulative (KB5068861)", State = UpdateHistoryState.Failed, Code = "0x80073712", Meaning = "Magasin de composants endommagé" },
                new() { Date = new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero), Title = "Outil de suppression de logiciels malveillants (KB890830)", State = UpdateHistoryState.Succeeded },
            ]);
            host.Installed.Keep = new() { Registered = true, Preset = "Poste comptabilité", Removed = 3, Written = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero) };
            var page = OpenWindows(host, 3);
            page.Updates.SearchCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Updates.ReadHistoryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Updates.ReadKeepCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-secureboot", static (host, _) =>
        {
            host.Installed.SecureBoot = FakeBootAudits.Computer();
            OpenWindows(host, 4).SecureBoot.ReadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
    ];

    private static InstalledViewModel Open(TestHost host)
    {
        host.Session.LoadPreset(CreatePreset(), @"D:\Presets\poste-comptabilite.ntlike.json");
        var page = host.Get<InstalledViewModel>();
        _ = page.OnActivatedAsync();
        return page;
    }

    /// <summary>Preset qui change les langues et l'édition.</summary>
    private static InstalledViewModel OpenLanguages(TestHost host)
    {
        var page = Open(host);
        var preset = host.Session.Preset;
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Features = [LanguageFeature.Basic];
        preset.Languages.Remove = ["es-*"];
        preset.Languages.Default = "de-DE";
        preset.Settings.Edition = "Education";
        page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        return page;
    }

    private static InstalledViewModel OpenWindows(TestHost host, int tab)
    {
        var page = Open(host);
        page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        page.SelectedTab = tab;
        return page;
    }

    internal static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Poste comptabilité" };
        preset.Components.RemoveAppx.AddRange(["Clipchamp.Clipchamp", "Microsoft.BingNews"]);
        preset.Services.Remove.Add("DiagTrack");
        preset.Unattend.Enabled = true;
        return preset;
    }

    internal static InstalledComparison Comparison() => new()
    {
        Kind = "ntlike-installed",
        Preset = "Poste comptabilité",
        Computer = new ComparedComputer { Name = "PC-COMPTA-12", Edition = "Professional", Release = "25H2", Version = "26200.6584" },
        Differences =
        [
            new() { Section = "components", Kind = DifferenceKind.Present, Name = "Clipchamp.Clipchamp" },
            new() { Section = "components", Kind = DifferenceKind.Present, Name = "Microsoft.MicrosoftSolitaireCollection_4.19.3190.0_neutral_~_8wekyb3d8bbwe" },
            new() { Section = "features", Kind = DifferenceKind.Different, Name = "TelnetClient", Expected = "activée", Actual = "désactivée" },
            new() { Section = "services", Kind = DifferenceKind.Different, Name = "Spooler", Expected = "désactivé", Actual = "automatique" },
            new() { Section = "settings", Kind = DifferenceKind.Missing, Name = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection\AllowTelemetry" },
        ],
        Notes = ["Présence non vérifiable : Suite bureautique 2027"],
    };
}
