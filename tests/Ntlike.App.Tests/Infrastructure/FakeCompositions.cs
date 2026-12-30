using Ntlike.App.Services.Downloads;
using Ntlike.Core.Compose;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Compositions en mémoire : aucun catalogue lu, aucune image construite.</summary>
public sealed class FakeCompositions : ICompositions
{
    private static readonly DateTimeOffset BuildDate = new(2026, 12, 9, 2, 14, 0, TimeSpan.Zero);

    public List<KeptComposition> Kept { get; } = [];

    public List<UnreadComposition> Unread { get; } = [];

    public IReadOnlyList<UnreadComposition> ListUnreadable() => [.. Unread];

    /// <summary>Lecture rendue par composition ; sans réponse, l'image est à construire.</summary>
    public Dictionary<string, CompositionLook> Looks { get; } = new(StringComparer.Ordinal);

    /// <summary>Demandes, dans l'ordre : « lire X », « construire X [si besoin] [sans essai] ».</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Exécuté à chaque lecture (attente, panne).</summary>
    public Func<string, CancellationToken, Task> Before { get; set; } = static (_, _) => Task.CompletedTask;

    /// <summary>Construction simulée.</summary>
    public Func<Composition, ComposeOptions, CancellationToken, Task<CompositionOutcome>>? Build { get; set; }

    public string? Report { get; set; }

    public static CompositionLook Look(long download = 5_600_000_000, params string[] reasons) => new()
    {
        IsNeeded = true,
        Reasons = reasons.Length > 0 ? reasons : ["Aucune image construite."],
        Items = [new CompositionItem(CompositionItemKind.Image, "Windows 11 26H2, Français (France), x64", download, false)],
        DownloadBytes = download,
        DiskBytes = 66_000_000_000,
        Duration = TimeSpan.FromMinutes(100),
    };

    public static CompositionState Image(string version) => new()
    {
        Path = @"D:\NTLike\Output\image.iso",
        Version = version,
        Built = BuildDate,
        BuildId = "20261209-021400",
        Seconds = 5400,
    };

    public KeptComposition Add(Composition composition, CompositionState? state = null)
    {
        var kept = new KeptComposition(composition with { Name = composition.Name.Length > 0 ? composition.Name : composition.SuggestName() }, state ?? new CompositionState());
        Kept.Add(kept);
        return kept;
    }

    /// <summary>Change ou retient ce qui vient d'être lu.</summary>
    public Func<IReadOnlyList<KeptComposition>, IReadOnlyList<KeptComposition>> Listed { get; set; } = static kept => kept;

    public IReadOnlyList<KeptComposition> List() => Listed([.. Kept]);

    public void Save(Composition composition, string? previousName)
    {
        var index = Kept.FindIndex(k => k.Composition.Name == (previousName ?? composition.Name));
        if (index < 0)
        {
            Kept.Add(new KeptComposition(composition, new CompositionState()));
        }
        else
        {
            Kept[index] = new KeptComposition(composition, Kept[index].State);
        }
    }

    public void Delete(string name) => Kept.RemoveAll(k => k.Composition.Name == name);

    public string? ReportOf(KeptComposition kept) => Report;

    public async Task<CompositionLook> LookAsync(Composition composition, CancellationToken cancellationToken)
    {
        Requests.Add("lire " + composition.Name);
        await Before(composition.Name, cancellationToken);
        return Looks.GetValueOrDefault(composition.Name) ?? Look();
    }

    public async Task<CompositionOutcome> BuildAsync(Composition composition, ComposeOptions options, CancellationToken cancellationToken)
    {
        Requests.Add($"construire {composition.Name}{(options.IfNewer ? " si besoin" : string.Empty)}{(options.WithoutTrial ? " sans essai" : string.Empty)}");
        if (Build is not null)
        {
            return await Build(composition, options, cancellationToken);
        }

        var state = Image("26300.8246");
        Kept[Kept.FindIndex(k => k.Composition.Name == composition.Name)] = new KeptComposition(composition, state);
        return new CompositionOutcome(CompositionOutcomeState.Built) { Kept = state };
    }
}
