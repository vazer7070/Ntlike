using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Linux.Images.Compression;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Essai » : réglages, Hyper-V absent, essai en cours, résultats, comparaison.</summary>
internal sealed class TrialScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(TrialViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("essai-reglages", static (host, _) =>
        {
            host.Trials.Status = new TrialHostStatus { State = TrialHostState.Ready, Switches = [new("Default Switch", "Internal"), new("Salle de préparation", "External")] };
            var preset = TrialSamples.Preset();
            preset.Unattend.LocalAccounts.Clear();
            preset.Trial.Scenarios = [TrialScenario.Normal, TrialScenario.TwoDisks, TrialScenario.Maintenance];
            preset.Trial.IgnoredChecks.Add("Pilotes*");
            preset.Trial.Update = @"\\srv-fichiers\maj$\windows11.0-kb5072033-x64_199ed7806a74fe78e3b0ef4f2073760000f71972.msu";
            var page = Open(host, preset);
            page.Image = @"D:\NTLike\Sortie\poste-comptabilite-2026-12-29.iso";
        }),
        new("essai-edition", static (host, _) =>
        {
            host.Trials.Status = new TrialHostStatus { State = TrialHostState.Ready };
            var file = Path.Combine(Path.GetTempPath(), "ntlike-essai-edition.wim");
            File.WriteAllBytes(file, TestWim.Create(("Windows 11 Famille", "Core", "fr-FR", 1), ("Windows 11 Professionnel", "Professional", "fr-FR", 1)));
            var page = Open(host, TrialSamples.Preset());
            page.Image = file;
        }),
        new("essai-sans-hyperv", static (host, _) =>
        {
            host.Trials.Status = new TrialHostStatus { State = TrialHostState.NotEnabled, Edition = "Windows 11 Professionnel" };
            Open(host, TrialSamples.Preset()).Image = @"D:\NTLike\Sortie\poste-comptabilite-2026-12-29.iso";
        }),
        new("essai-linux", static (host, _) =>
        {
            var page = Open(host, new Preset { Name = "Poste Ubuntu", System = PresetSystem.Linux });
            page.Image = @"D:\NTLike\Sortie\ubuntu-24.04-poste.iso";
        }),
        new("essai-en-cours", static (host, _) =>
        {
            var page = Open(host, TrialSamples.Preset());
            page.Image = @"D:\NTLike\Sortie\poste-comptabilite-2026-12-29.iso";
            page.Screen = Picture(1024, 768);
            foreach (var (time, text) in new[] { ("00:00:00", "Création de la machine"), ("00:00:41", "Machine démarrée"), ("00:14:22", "Machine éteinte d'elle-même"), ("00:14:31", "Machine démarrée"), ("00:21:07", "Post-installation"), ("00:33:52", "Installation finie"), ("00:34:20", "Contrôle dans la machine") })
            {
                page.Moments.Insert(0, new TrialMomentRow(time, text));
            }

            page.IsTrying = true;
        }),
        new("essai-resultats", static (host, _) => Results(host)),
        new("essai-comparaison", static (host, _) =>
        {
            var page = Results(host);
            page.ComparedTo = page.Others[0];
        }),
    ];

    private static TrialViewModel Results(TestHost host)
    {
        var service = host.Get<TrialService>();
        var store = host.Get<TrialStore>();
        store.Save(TrialSamples.Report("20261227-214000-AAAAAA", TrialSamples.Start.AddDays(-1)), service.Layout);
        store.Save(TrialSamples.Report("20261228-214000-BBBBBB", TrialSamples.Start, isBetter: true), service.Layout);
        store.Save(TrialSamples.Report("20261220-214000-DDDDDD", TrialSamples.Start.AddDays(-8)) with { Stopped = "Essai arrêté avant la fin" }, service.Layout);
        host.Trials.Leftovers.Add(new TrialLeftover { Name = TrialMachine.Prefix + "20261228-214000-BBBBBB-1", Kept = true, Bytes = 21L << 30 });
        var page = Open(host, TrialSamples.Preset());
        page.SelectedTab = TrialViewModel.ResultsTab;
        return page;
    }

    private static TrialViewModel Open(TestHost host, Preset preset)
    {
        host.Session.LoadPreset(preset, @"D:\Presets\poste-comptabilite.ntlike.json");
        var page = host.Get<TrialViewModel>();

        // La page lit hors du fil de l'interface : sans contexte, la suite n'attend pas ce fil, qui attend ici.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            page.OnActivatedAsync().GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }

        return page;
    }

    /// <summary>Écran bleu uni, en PNG, à la place de celui d'une machine.</summary>
    internal static byte[] Picture(int width, int height)
    {
        using var pixels = new MemoryStream();
        using (var zlib = new ZLibStream(pixels, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + (width * 3)];
            for (var x = 0; x < width; x++)
            {
                (row[1 + (x * 3)], row[2 + (x * 3)], row[3 + (x * 3)]) = (0, 92, 158);
            }

            for (var y = 0; y < height; y++)
            {
                zlib.Write(row);
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 2);
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR"u8, header), .. Chunk("IDAT"u8, pixels.ToArray()), .. Chunk("IEND"u8, [])];

        static byte[] Chunk(ReadOnlySpan<byte> name, byte[] content)
        {
            var chunk = new byte[content.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(chunk, content.Length);
            name.CopyTo(chunk.AsSpan(4));
            content.CopyTo(chunk, 8);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(content.Length + 8), Crc32.Compute(chunk.AsSpan(4, content.Length + 4)));
            return chunk;
        }
    }
}
