using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Essais préparés.</summary>
internal static class TrialSamples
{
    public static readonly DateTimeOffset Start = new(2026, 12, 28, 21, 40, 0, TimeSpan.FromHours(1));

    /// <summary>Machine dont l'installation est finie.</summary>
    public static TrialMachineState Over { get; } = new()
    {
        Running = true,
        Heartbeat = true,
        Answer = TrialGuestAnswer.Ok,
        Guest = new TrialGuestState { Name = "PC-ESSAI", Uptime = 300, PostSetup = true, PostSetupDone = true },
    };

    /// <summary>Preset dont l'installation se passe de quelqu'un, avec un administrateur.</summary>
    public static Preset Preset(string password = "Secret-9876")
    {
        var preset = new Preset { Name = "Poste comptabilité" };
        preset.Unattend.Enabled = true;
        preset.Unattend.WriteToMedia = true;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(password), IsAdministrator = true });
        return preset;
    }

    public static TrialReport Report(string id, DateTimeOffset date, string buildId = "", bool isBetter = false) => new()
    {
        Id = id,
        Started = date,
        Seconds = 5460,
        Image = new TrialImage { Kind = TrialMediaKind.Iso, Path = @"D:\NTLike\Sortie\poste-comptabilite.iso", Preset = "Poste comptabilité", BuildId = buildId },
        Hardware = new TrialHardware { MemoryMb = 4096, Processors = 2, DiskSizeGb = 80, SecureBoot = TrialSecureBoot.Windows, Tpm = true },
        Results =
        [
            new TrialResult
            {
                Scenario = TrialScenario.Normal,
                Machine = TrialMachine.Prefix + id + "-1",
                Started = date,
                Seconds = 2700,
                System = "Windows 11 10.0.26200.6584",
                Reading = "dans la machine",
                Checks =
                [
                    new("Installation", "Installation sans personne", TrialCheckState.Right) { Actual = "31 min" },
                    new("Identité", "Nom de l'ordinateur", TrialCheckState.Right) { Expected = "PC-COMPTA-*", Actual = "PC-COMPTA-4711" },
                    new("Identité", "Domaine", TrialCheckState.Skipped) { Expected = "contoso.com", Actual = "Réseau isolé" },
                    new("Logiciels", "Suite bureautique 2027", isBetter ? TrialCheckState.Right : TrialCheckState.Failed) { Actual = isBetter ? "16.0.19725" : "Absent", Detail = "setup.exe : code 1603" },
                    new("Pilotes", "Périphériques sans problème", TrialCheckState.Review) { Actual = "1 périphérique : code 28" },
                    new("Secrets", "Mots de passe du preset", TrialCheckState.Right) { Actual = "Aucune trace" },
                ],
            },
            new TrialResult
            {
                Scenario = TrialScenario.TwoDisks,
                Machine = TrialMachine.Prefix + id + "-2",
                Started = date.AddMinutes(46),
                Seconds = 2760,
                Checks = [new("Installation", "Second disque intact", TrialCheckState.Right)],
            },
        ],
    };
}
