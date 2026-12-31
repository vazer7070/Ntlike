using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Reports;

/// <summary>
/// Contenu d'une image à un moment de la construction : à son ouverture, puis avant sa fermeture. La différence des deux est ce que la
/// construction a vraiment fait.
/// </summary>
/// <param name="Image">Image, telle que le plan la nomme.</param>
public sealed partial record ImageSnapshot(string Image)
{
    /// <summary>Temps de lecture, en secondes.</summary>
    public double Seconds { get; init; }

    /// <summary>Taille des fichiers de l'image.</summary>
    public long? Bytes { get; init; }

    /// <summary>Applications provisionnées : nom, version.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Apps { get; init; } = Names();

    /// <summary>Capacités installées.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Capabilities { get; init; } = Names();

    /// <summary>Fonctionnalités : nom, état.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Features { get; init; } = Names();

    /// <summary>Paquets installés : identité, numéro KB ou version.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Packages { get; init; } = Names();

    /// <summary>Pilotes : fichier .inf et version, éditeur.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Drivers { get; init; } = Names();

    /// <summary>Services : nom, démarrage.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Services { get; init; } = Names();

    /// <summary>Tâches planifiées : chemin, état.</summary>
    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> Tasks { get; init; } = Names();

    [JsonConverter(typeof(NamesConverter))]
    public SortedDictionary<string, string> SystemApps { get; init; } = Names();

    /// <summary>Parties non lues, et pourquoi.</summary>
    public List<string> Problems { get; init; } = [];

    /// <summary>Lit une image montée ; une partie illisible est dite dans <see cref="Problems"/>.</summary>
    public static async Task<ImageSnapshot> ReadAsync(string image, string mountDirectory, IDismService dism, IImageInventory inventory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dism);
        ArgumentNullException.ThrowIfNull(inventory);
        var watch = Stopwatch.StartNew();
        var target = DismImageRef.Offline(mountDirectory);
        var problems = new List<string>();
        var snapshot = new ImageSnapshot(image)
        {
            Apps = await Read("applications", async () => (await dism.GetProvisionedAppxAsync(target, cancellationToken).ConfigureAwait(false)).Select(a => (a.DisplayName, a.Version))).ConfigureAwait(false),
            Capabilities = await Read("capacités", async () => (await dism.GetCapabilitiesAsync(target, cancellationToken).ConfigureAwait(false)).Where(c => c.State is InstallState.Installed or InstallState.InstallPending).Select(c => (c.Name, (string?)null))).ConfigureAwait(false),
            Features = await Read("fonctionnalités", async () => (await dism.GetFeaturesAsync(target, cancellationToken).ConfigureAwait(false)).Select(f => (f.Name, (string?)Text(f.State)))).ConfigureAwait(false),
            Packages = await Read("paquets", async () => (await inventory.GetPackagesAsync(mountDirectory, cancellationToken).ConfigureAwait(false)).Where(p => p.IsInstalled).Select(p => (p.Identity, p.Kb is { } kb ? $"KB{kb}" : KbOf(p.Identity)))).ConfigureAwait(false),
            Drivers = await Read("pilotes", async () => (await inventory.GetDriversAsync(mountDirectory, cancellationToken).ConfigureAwait(false)).Where(d => !d.IsInbox).Select(d => ($"{d.InfName} {d.Version}".TrimEnd(), d.Provider))).ConfigureAwait(false),
            Services = await Read("services", async () => (await inventory.GetServicesAsync(mountDirectory, cancellationToken).ConfigureAwait(false)).Select(s => (s.Name, s.StartMode?.ToString()))).ConfigureAwait(false),
            Tasks = await Read("tâches", async () => (await inventory.GetTasksAsync(mountDirectory, cancellationToken).ConfigureAwait(false)).Select(t => (t.Path, (string?)(t.Enabled ? "activée" : "désactivée")))).ConfigureAwait(false),
            SystemApps = await Read("applications système", async () => (await inventory.GetSystemAppsAsync(mountDirectory, cancellationToken).ConfigureAwait(false)).Select(a => (a.FolderName, a.Version))).ConfigureAwait(false),
            Bytes = await SizeAsync().ConfigureAwait(false),
            Problems = problems,
        };
        return snapshot with { Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1) };

        async Task<SortedDictionary<string, string>> Read(string part, Func<Task<IEnumerable<(string Name, string? Value)>>> read)
        {
            var found = Names();
            try
            {
                foreach (var (name, value) in await read().ConfigureAwait(false))
                {
                    found[name] = value ?? string.Empty;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                problems.Add($"{part} : {ex.Message}");
            }

            return found;
        }

        async Task<long?> SizeAsync()
        {
            try
            {
                return await inventory.MeasureAsync(mountDirectory, string.Empty, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                problems.Add("taille : " + ex.Message);
                return null;
            }
        }
    }

    /// <summary>« KB5044033 », ou la version d'une mise à jour cumulative, dont l'identité ne porte pas de numéro ; null pour un autre paquet.</summary>
    internal static string? KbOf(string identity)
    {
        if (Kb().Match(identity) is { Success: true } kb)
        {
            return kb.Value.ToUpperInvariant();
        }

        return identity.StartsWith("Package_for_", StringComparison.OrdinalIgnoreCase) && identity.LastIndexOf('~') is > 0 and var index ? identity[(index + 1)..] : null;
    }

    private static string Text(FeatureState state) => state switch
    {
        FeatureState.Enabled or FeatureState.EnablePending => "activée",
        FeatureState.Disabled or FeatureState.DisablePending => "désactivée",
        FeatureState.DisabledWithPayloadRemoved => "désactivée, fichiers retirés",
        _ => "inconnue",
    };

    private static SortedDictionary<string, string> Names() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Les noms d'une image gardent leur casse, et se comparent sans elle une fois relus.</summary>
    private sealed class NamesConverter : JsonConverter<SortedDictionary<string, string>>
    {
        public override SortedDictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var names = Names();
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("Objet attendu.");
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                reader.Read();
                names[name] = reader.GetString() ?? string.Empty;
            }

            return names;
        }

        public override void Write(Utf8JsonWriter writer, SortedDictionary<string, string> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var (name, detail) in value)
            {
                writer.WriteString(name, detail);
            }

            writer.WriteEndObject();
        }
    }

    [GeneratedRegex(@"KB\d{6,8}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Kb();
}

/// <summary>Relève le contenu d'une image montée dans le dossier de la construction.</summary>
/// <param name="Image">Nom de l'image.</param>
/// <param name="MountDirectory">Dossier où elle est montée.</param>
/// <param name="File">Fichier écrit.</param>
public sealed record ImageSnapshotAction(string Image, string MountDirectory, string File) : HostedAction
{
    public override string Summary => $"Inventaire de {Image}";

    public override IReadOnlyList<string> Details => ["Applications, fonctionnalités, paquets, pilotes, services, tâches et taille"];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    public override bool OnlyReads => true;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dism = context.GetService<IDismService>() ?? throw new InvalidOperationException("DISM n'est pas disponible.");
        var snapshot = await ImageSnapshot.ReadAsync(Image, MountDirectory, dism, context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files), cancellationToken).ConfigureAwait(false);
        context.Files.WriteDurable(File, NtlikeJson.Serialize(snapshot));
        foreach (var problem in snapshot.Problems)
        {
            context.Warn($"Inventaire incomplet, {problem}");
        }
    }
}

/// <summary>Étapes qui relèvent le contenu de chaque édition.</summary>
internal static class ImageSnapshotPlanner
{
    public static IEnumerable<PlanStep> Before(PlanContext context) => At(context, "inventory-before", isAfter: false, "Inventaire avant les modifications");

    public static IEnumerable<PlanStep> After(PlanContext context) => At(context, "inventory-after", isAfter: true, "Inventaire après les modifications");

    /// <summary>Fichier d'un inventaire dans le dossier de la construction.</summary>
    public static string File(string folder, int index, bool isAfter) => WinPath.Combine(folder, $"inventaire-{index}-{(isAfter ? "apres" : "avant")}.json");

    private static IEnumerable<PlanStep> At(PlanContext context, string name, bool isAfter, string title)
    {
        if (context.Target is not { Kind: ImageTargetKind.Install } target || !context.Preset.Build.Inventory)
        {
            return [];
        }

        var folder = BuildJournals.FolderOf(context.Layout.Root, context.Identity.Id);
        return
        [
            new PlanStep
            {
                Id = context.StepId(name),
                Title = title,
                Phase = isAfter ? PlanPhase.Unmount : PlanPhase.Mount,
                TargetLabel = target.Label,
                OnFailure = FailurePolicy.Continue,
                Actions = [new ImageSnapshotAction(target.Label, target.MountDirectory, File(folder, target.Index, isAfter))],
            },
        ];
    }
}
