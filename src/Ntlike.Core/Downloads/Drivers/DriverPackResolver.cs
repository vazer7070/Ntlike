using System.Globalization;
using System.Text;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Pack retenu pour une construction.</summary>
/// <param name="Pack">Pack.</param>
/// <param name="Folder">Dossier de ses pilotes, présent ou à venir.</param>
/// <param name="IsPresent">Les pilotes sont là.</param>
public sealed record ResolvedDriverPack(DriverPack Pack, string Folder, bool IsPresent);

/// <summary>Preset complété par les packs des constructeurs.</summary>
public sealed class DriverPackResult
{
    /// <summary>Preset à planifier : l'original si rien n'est ajouté, sinon une copie complétée.</summary>
    public required Preset Preset { get; init; }

    public IReadOnlyList<ResolvedDriverPack> Packs { get; init; } = [];

    /// <summary>Problèmes à joindre à ceux du plan.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    /// <summary>Entrées du plan, où les dossiers à venir sont vus comme présents.</summary>
    public IPlanInputs WrapInputs(IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var missing = Packs.Where(p => !p.IsPresent).ToList();
        return missing.Count == 0 || !inputs.IsAvailable ? inputs : new DriverPackPlanInputs(inputs, missing);
    }
}

/// <summary>Complète un preset avec les packs des constructeurs, avant la planification.</summary>
public interface IDriverPackResolver
{
    /// <summary>
    /// Applique <c>drivers.packs</c> et <c>deployment.fog.modelDrivers.models[].pack</c> ; sans effet s'il n'y en a pas. Le preset reçu n'est
    /// pas modifié.
    /// </summary>
    /// <exception cref="OperationCanceledException">Annulation ; ce qui est reçu est gardé.</exception>
    Task<DriverPackResult> ResolveAsync(
        Preset preset, BuildRequest request, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IDriverPackResolver"/>
public sealed class DriverPackResolver(IDriverPackCatalog catalog, DriverPackStore store) : IDriverPackResolver
{
    private const ImageTargets BootTargets = ImageTargets.WinRE | ImageTargets.BootWinPE | ImageTargets.BootSetup;

    /// <inheritdoc />
    public async Task<DriverPackResult> ResolveAsync(
        Preset preset, BuildRequest request, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        var wanted = Wanted(preset).ToList();
        if (wanted.Count == 0)
        {
            return new DriverPackResult { Preset = preset };
        }

        var run = new Run(mode, DriverPackStore.DefaultRoot(request.WorkspaceRoot), OsOf(request), progress);
        if (mode == OnlineUpdateMode.Download)
        {
            WorkspaceFolders.Prepare(run.Root, request.WorkspaceRoot);
        }

        await Task.Run(() => run.Stored = DriverPackStore.Read(run.Root), cancellationToken).ConfigureAwait(false);
        var copy = PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
        foreach (var entry in wanted)
        {
            await ResolveAsync(run, entry, copy, cancellationToken).ConfigureAwait(false);
        }

        var planned = run.Packs.Values.Where(p => !p.IsPresent).ToList();
        if (planned.Count > 0)
        {
            run.Add(
                IssueSeverity.Info,
                DriverIssueCodes.PackToDownload,
                planned[0].Path,
                "À télécharger au lancement : " + string.Join(", ", planned.Select(p => p.Resolved.Pack.Name + (p.Resolved.Pack.Size is { } size ? " " + DownloadText.Size(size) : string.Empty))) + ".",
                string.Join("\n", planned.Select(p => p.Resolved.Pack.FullName + " : " + p.Resolved.Pack.Address)));
        }

        return new DriverPackResult
        {
            Preset = run.Packs.Count == 0 ? preset : copy,
            Packs = run.Packs.Values.Select(p => p.Resolved).ToList(),
            Issues = run.Issues,
        };
    }

    /// <summary>Le preset demande au moins un pack.</summary>
    public static bool IsRequested(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return Wanted(preset).Any();
    }

    /// <summary>Système de l'image : le plus ancien des éditions choisies ; null s'il est inconnu.</summary>
    public static DriverPackOs? OsOf(BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.KnownImages
            .Where(i => request.Indexes.Count == 0 || request.Indexes.Contains(i.Index))
            .Select(DriverPackOs.From)
            .OfType<DriverPackOs>()
            .OrderBy(o => o.Rank)
            .ThenBy(o => o.VersionRank)
            .FirstOrDefault();
    }

    /// <summary>Pack à une adresse libre ; null si la référence passe par un catalogue.</summary>
    public static DriverPack? FromAddress(DriverPackReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (string.IsNullOrWhiteSpace(reference.Address))
        {
            return null;
        }

        var address = reference.Address.Trim();
        return new DriverPack
        {
            Manufacturer = Text(reference.Manufacturer) is { } name ? DriverPackSources.Default.Find(name)?.Name ?? name : "Autre",
            Model = Text(reference.Model) ?? WinPath.GetFileNameWithoutExtension(address.Split('?')[0].Replace('/', '\\')),
            Identifiers = Identifiers(reference),
            Os = DriverPackOs.Parse(reference.OsVersion),
            Address = address,
            Sha256 = Text(reference.Sha256)?.ToLowerInvariant(),
        };
    }

    /// <summary>
    /// La référence désigne quelque chose : modèle, identifiant, adresse, ou pack Windows PE d'un constructeur, qui vaut pour tous ses
    /// modèles.
    /// </summary>
    public static bool IsDescribed(DriverPackReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return Text(reference.Address) is not null || Text(reference.Model) is not null || Identifiers(reference).Count > 0
            || (Text(reference.Manufacturer) is not null && DriverPackOs.Parse(reference.OsVersion) is { IsWinPE: true });
    }

    /// <summary>Recherche que décrit une référence.</summary>
    public static DriverPackQuery QueryOf(DriverPackReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new DriverPackQuery { Manufacturer = Text(reference.Manufacturer), Model = Text(reference.Model), Identifiers = Identifiers(reference) };
    }

    private static IEnumerable<Entry> Wanted(Preset preset)
    {
        var packs = preset.Drivers?.Packs ?? [];
        for (var i = 0; i < packs.Count; i++)
        {
            if (packs[i] is not { Enabled: true } pack || !IsComplete(pack))
            {
                continue;
            }

            var path = $"drivers.packs[{i}]";
            var targets = pack.Targets & ImageTargets.All;
            if (Text(pack.OsVersion) is not null || Text(pack.Address) is not null)
            {
                yield return new Entry(pack, path, false, (p, folder, label) => AddSource(p, folder, label, targets, pack.OnlyForHardware));
                continue;
            }

            if (targets.HasFlag(ImageTargets.Install))
            {
                yield return new Entry(pack, path, false, (p, folder, label) => AddSource(p, folder, label, ImageTargets.Install, pack.OnlyForHardware));
            }

            if ((targets & BootTargets) != ImageTargets.None)
            {
                yield return new Entry(pack, path, true, (p, folder, label) => AddSource(p, folder, label, targets & BootTargets, pack.OnlyForHardware));
            }
        }

        if (preset.Deployment?.Fog is not { Enabled: true, ModelDrivers: { Enabled: true } drivers })
        {
            yield break;
        }

        var models = drivers.Models ?? [];
        for (var i = 0; i < models.Count; i++)
        {
            if (models[i] is { Enabled: true, Pack: { Enabled: true } pack } model && string.IsNullOrWhiteSpace(model.Path) && IsComplete(pack))
            {
                var index = i;
                yield return new Entry(pack, $"deployment.fog.modelDrivers.models[{i}].pack", false, (p, folder, _) => p.Deployment.Fog.ModelDrivers.Models[index].Path = folder);
            }
        }
    }

    /// <summary>Une référence vide ou mal écrite est déjà signalée par le contrôle du preset.</summary>
    private static bool IsComplete(DriverPackReference pack) =>
        (Text(pack.OsVersion) is null || DriverPackOs.Parse(pack.OsVersion) is not null)
        && (Text(pack.Address) is null ? IsDescribed(pack)
            : FileDownloader.Check(new DownloadRequest { Address = pack.Address!.Trim(), Destination = "pack", Sha256 = Text(pack.Sha256) }) is null);

    private static void AddSource(Preset preset, string folder, string label, ImageTargets targets, bool onlyForHardware) =>
        preset.Drivers.Sources.Add(new DriverSource { Path = folder, Recurse = true, Targets = targets, Label = label, OnlyForHardware = onlyForHardware });

    private async Task ResolveAsync(Run run, Entry entry, Preset copy, CancellationToken cancellationToken)
    {
        try
        {
            if (await ChooseAsync(run, entry, cancellationToken).ConfigureAwait(false) is not { } pack)
            {
                return;
            }

            var folder = DriverPackStore.Find(run.Stored, pack)?.Folder;
            var isPresent = folder is not null;
            if (folder is not null && (run.Mode is OnlineUpdateMode.Download or OnlineUpdateMode.Resume))
            {
                DriverPackShelf.MarkUsed(run.Root, folder);
            }

            if (folder is null && store.Check(pack) is { } refusal)
            {
                run.Add(IssueSeverity.Error, DriverIssueCodes.PackUnavailable, entry.Path, $"Pack {pack.FullName} non obtenu.", refusal + "\n" + pack.Address);
                return;
            }

            if (folder is null && run.Mode == OnlineUpdateMode.Download)
            {
                folder = await store.GetAsync(run.Root, pack, run.Forward(pack.Name), cancellationToken).ConfigureAwait(false);
                isPresent = true;
                run.Stored = [.. run.Stored.Where(s => !s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)), new StoredDriverPack(pack, folder)];
            }

            folder ??= DriverPackStore.FolderOf(run.Root, pack, run.Packs.Values.Select(p => p.Resolved));
            run.Packs.TryAdd(folder, new Found(new ResolvedDriverPack(pack, folder, isPresent), entry.Path));
            entry.Apply(copy, folder, pack.FullName);
        }
        catch (DownloadException ex)
        {
            run.Add(
                IssueSeverity.Error, DriverIssueCodes.PackUnavailable, entry.Path, $"Pack de pilotes {NameOf(entry.Reference)} non obtenu.", ex.Message + "\nPour construire sans lui, décochez-le.");
        }
    }

    private async Task<DriverPack?> ChooseAsync(Run run, Entry entry, CancellationToken cancellationToken)
    {
        if (FromAddress(entry.Reference) is { } free)
        {
            return free;
        }

        var query = QueryOf(entry.Reference);
        var os = DriverPackOs.Parse(entry.Reference.OsVersion)
            ?? (entry.IsWinPE && run.Os is { } image ? new DriverPackOs(image.Name, null, true, image.Architecture) : entry.IsWinPE ? null : run.Os);

        // Sans le catalogue, seul un pack qui est sûrement celui du modèle répond : un autre modèle peut porter un nom plus proche.
        var stored = Select(run.Stored.Select(s => s.Pack).Where(p => DriverPackFinder.IsCertain(p, query)), query, os, entry.IsWinPE);
        if (stored is { Choice.Fit: DriverPackFit.Exact, Models.Count: 1 } && !entry.Reference.Latest)
        {
            return stored.Choice.Pack;
        }

        var known = await run.LoadAsync(catalog, cancellationToken).ConfigureAwait(false);
        var found = Select(known.Packs, query, os, entry.IsWinPE);
        var source = DriverPackSources.Default.Find(query.Manufacturer);
        var failures = known.Sources.Where(s => s.Error is not null && (source is null || s.Manufacturer == source.Name)).ToList();
        if (found.Choice is null)
        {
            // Hors ligne et sans catalogue : les pilotes déjà extraits suffisent, ceux d'un nom approchant si le modèle reste inconnu.
            var last = stored.Choice is null && found.Models.Count == 0 ? Select(run.Stored.Select(s => s.Pack), query, os, entry.IsWinPE) : stored;
            found = last.Choice is null ? found : last;
        }

        if (found.Models.Count > 1)
        {
            run.Add(
                IssueSeverity.Error, DriverIssueCodes.PackAmbiguous, entry.Path + ".model", $"Plusieurs modèles pour « {NameOf(entry.Reference)} » : précisez-le.", string.Join("\n", found.Models));
            return null;
        }

        if (found.Choice is not { } choice)
        {
            ReportMissing(run, entry, found, os, known, failures);
            return null;
        }

        if (failures.Count > 0)
        {
            var own = failures.Find(f => f.Manufacturer == choice.Pack.Manufacturer);
            run.Add(
                IssueSeverity.Warning,
                DriverIssueCodes.PackLastCopyUsed,
                entry.Path,
                own is null ? $"Catalogue {string.Join(", ", failures.Select(f => f.Manufacturer))} non lu."
                    : own.ReadAt is { } date ? $"Catalogue {own.Manufacturer} non relu : copie {date.LocalDateTime.ToString("'du' dd/MM/yyyy", CultureInfo.InvariantCulture)} utilisée."
                    : $"Catalogue {own.Manufacturer} non lu : pack déjà téléchargé utilisé.",
                string.Join("\n", failures.Select(f => f.Error)));
        }

        if (DriverPackFinder.IsApproaching(choice.Pack, query))
        {
            run.Add(
                IssueSeverity.Warning,
                DriverIssueCodes.PackOfAnotherModel,
                entry.Path,
                $"Pack de {choice.Pack.Name} utilisé pour {NameOf(entry.Reference)}.",
                choice.Pack.Identifiers.Count == 0 ? null : "Identifiants : " + string.Join(", ", choice.Pack.Identifiers));
        }

        if (choice.Fit != DriverPackFit.Exact)
        {
            run.Add(
                IssueSeverity.Warning,
                DriverIssueCodes.PackClosestVersion,
                entry.Path,
                choice.Fit == DriverPackFit.Unknown
                    ? $"Version de l'image inconnue : pack {choice.Pack.FullName} utilisé."
                    : $"{choice.Pack.Name} : pas de pack {os!.Text}, celui de {choice.Pack.Os!.Text} est utilisé.",
                "Autre choix : osVersion (« 11 24H2 »).");
        }

        return choice.Pack;
    }

    private static void ReportMissing(Run run, Entry entry, Selection found, DriverPackOs? os, DriverPackCatalog known, List<DriverPackSourceState> failures)
    {
        var name = NameOf(entry.Reference);
        if (entry.IsWinPE && found.Models.Count > 0)
        {
            run.Add(
                IssueSeverity.Warning,
                DriverIssueCodes.PackWithoutWinPE,
                entry.Path,
                $"{name} : aucun pack Windows PE chez le constructeur.",
                "Les images de démarrage restent sans ces pilotes. Pour y mettre ceux de Windows, indiquez osVersion (« 11 »).");
        }
        else if (failures.Count > 0 && entry.IsWinPE && DriverPackFinder.OfModel(run.Stored.Select(s => s.Pack), QueryOf(entry.Reference)).Any(p => p.Os is { IsWinPE: false }))
        {
            run.Add(
                IssueSeverity.Warning, DriverIssueCodes.PackWithoutWinPE, entry.Path, $"{name} : pack Windows PE non cherché, catalogue non lu.", string.Join("\n", failures.Select(f => f.Error)));
        }
        else if (failures.Count > 0)
        {
            run.Add(
                IssueSeverity.Error, DriverIssueCodes.PackUnavailable, entry.Path, $"Pack de pilotes {name} non obtenu : catalogue non lu.", string.Join("\n", failures.Select(f => f.Error)));
        }
        else if (run.IsOffline && known.Sources.Any(s => s.ReadAt is null))
        {
            run.Add(IssueSeverity.Info, DriverIssueCodes.PackToDownload, entry.Path, $"Pack de pilotes à chercher au lancement : {name}.", null);
        }
        else
        {
            run.Add(
                IssueSeverity.Error,
                DriverIssueCodes.PackUnavailable,
                entry.Path,
                found.Models.Count > 0 ? $"{name} : aucun pack{(os is null ? string.Empty : " " + os.Text)}." : $"Modèle {name} absent des catalogues.",
                "Une adresse (address) permet d'indiquer un pack hors catalogue.");
        }
    }

    /// <summary>Choix parmi des packs, et modèles trouvés.</summary>
    private static Selection Select(IEnumerable<DriverPack> packs, DriverPackQuery query, DriverPackOs? os, bool winPE)
    {
        var all = packs as IReadOnlyList<DriverPack> ?? packs.ToList();
        var model = DriverPackFinder.OfModel(all, query);
        var names = model.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var isPE = os?.IsWinPE ?? winPE;
        if (isPE)
        {
            var makers = model.Select(p => p.Manufacturer).Append(query.Manufacturer).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var choice = DriverPackFinder.Choose(model, os, true)
                ?? (makers.Count == 1 ? DriverPackFinder.Choose(DriverPackFinder.ForWinPE(all, makers[0]), os, true) : null);
            return new Selection(choice, choice is null || choice.Pack.Model.Length > 0 ? names : [choice.Pack.Name]);
        }

        // Plusieurs modèles d'une même carte mère partagent souvent le même pack : le nom importe peu alors.
        var chosen = DriverPackFinder.Choose(model, os);
        var isShared = chosen is not null && names.All(n => model.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && p.Os == chosen.Pack.Os && p.IsSameArchive(chosen.Pack)));
        return new Selection(chosen, isShared ? [chosen!.Pack.Name] : names);
    }

    private static string NameOf(DriverPackReference reference) =>
        Text(DriverPack.NameOf(reference.Manufacturer, Text(reference.Model) ?? string.Join(", ", Identifiers(reference)))) ?? reference.Address!;

    private static List<string> Identifiers(DriverPackReference reference) => (reference.Identifiers ?? []).Select(Text).OfType<string>().ToList();

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Pack demandé et ce qu'il complète.</summary>
    private sealed record Entry(DriverPackReference Reference, string Path, bool IsWinPE, Action<Preset, string, string> Apply);

    private sealed record Selection(DriverPackChoice? Choice, IReadOnlyList<string> Models);

    private sealed record Found(ResolvedDriverPack Resolved, string Path)
    {
        public bool IsPresent => Resolved.IsPresent;
    }

    private sealed class Run(OnlineUpdateMode mode, string root, DriverPackOs? os, IProgress<OnlineUpdateProgress>? progress)
    {
        private DriverPackCatalog? _catalog;

        public OnlineUpdateMode Mode { get; } = mode;

        public bool IsOffline => Mode is OnlineUpdateMode.Offline or OnlineUpdateMode.Resume;

        public string Root { get; } = root;

        public DriverPackOs? Os { get; } = os;

        public IReadOnlyList<StoredDriverPack> Stored { get; set; } = [];

        /// <summary>Packs retenus, par dossier.</summary>
        public Dictionary<string, Found> Packs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<ValidationIssue> Issues { get; } = [];

        public async Task<DriverPackCatalog> LoadAsync(IDriverPackCatalog catalog, CancellationToken cancellationToken)
        {
            if (_catalog is null)
            {
                progress?.Report(new OnlineUpdateProgress("Lecture des catalogues de pilotes…"));
                _catalog = await catalog.LoadAsync(IsOffline ? DriverPackRead.CacheOnly : DriverPackRead.Normal, cancellationToken).ConfigureAwait(false);
            }

            return _catalog;
        }

        /// <summary>Un même problème n'est dit qu'une fois pour l'image et les images de démarrage d'un pack.</summary>
        public void Add(IssueSeverity severity, string code, string path, string message, string? detail)
        {
            message = message.Length <= 120 ? message : message[..117] + "…";
            if (!Issues.Any(i => i.Code == code && i.Path == path && i.Message == message))
            {
                Issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
            }
        }

        public IProgress<DownloadProgress>? Forward(string name) => progress is null ? null : new Relay(p => progress.Report(new OnlineUpdateProgress(
            p.Stage switch
            {
                DownloadStage.Prepare => $"Extraction de {name}…",
                DownloadStage.Verify => $"Contrôle de {name}",
                _ => $"Téléchargement de {name} : {DownloadText.Amount(p.Bytes, p.Total)}" + (p.BytesPerSecond is { } rate ? $", {DownloadText.Rate(rate)}" : string.Empty),
            },
            p.Percent)));
    }

    private sealed class Relay(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}

/// <summary>Entrées du plan complétées par les packs à télécharger, vus comme un dossier qui contient un pilote de leur architecture.</summary>
internal sealed class DriverPackPlanInputs(IPlanInputs inner, IEnumerable<ResolvedDriverPack> packs) : IPlanInputs
{
    private const string InfName = "pack.inf";

    private readonly Dictionary<string, ResolvedDriverPack> _packs = packs.ToDictionary(p => Key(p.Folder), StringComparer.OrdinalIgnoreCase);

    public bool IsAvailable => inner.IsAvailable;

    public bool FileExists(string path) => PackOf(path) is not null || inner.FileExists(path);

    public bool DirectoryExists(string path) => _packs.ContainsKey(Key(path)) || inner.DirectoryExists(path);

    public string? TryReadText(string path) => PackOf(path) is { } pack ? Inf(pack) : inner.TryReadText(path);

    public byte[]? TryReadBytes(string path) => PackOf(path) is { } pack ? Encoding.ASCII.GetBytes(Inf(pack)) : inner.TryReadBytes(path);

    public IReadOnlyList<DiscFile>? ListImage(string path) => inner.ListImage(path);

    public bool? WaitsForKey(string path) => inner.WaitsForKey(path);

    public IReadOnlyList<Imaging.WimImageInfo>? ReadEditions(string path) => inner.ReadEditions(path);

    public Guid? ReadImageId(string path) => inner.ReadImageId(path);

    public PostSetup.MsiPackage? ReadMsi(string path) => inner.ReadMsi(path);

    public string? ReadAppName(string path) => inner.ReadAppName(path);

    public Execution.VolumeSpace? GetVolumeSpace(string path) => inner.GetVolumeSpace(path);

    public long? GetFileSize(string path) => PackOf(path) is null ? inner.GetFileSize(path) : null;

    public Execution.FileStamp? GetStamp(string path) => inner.GetStamp(path);

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) =>
        !_packs.ContainsKey(Key(directory)) ? inner.EnumerateFiles(directory, searchPattern, recurse)
        : Wildcard.IsMatch(InfName, searchPattern) ? [WinPath.Combine(Key(directory), InfName)]
        : [];

    private static string Key(string path) => WinPath.TrimTrailingSeparator(WinPath.Normalize(path));

    private ResolvedDriverPack? PackOf(string path) =>
        WinPath.GetFileName(path).Equals(InfName, StringComparison.OrdinalIgnoreCase) && WinPath.GetDirectoryName(path) is { } folder ? _packs.GetValueOrDefault(Key(folder)) : null;

    private static string Inf(ResolvedDriverPack pack)
    {
        var architecture = pack.Pack.Os?.Architecture switch
        {
            ImageArchitecture.X86 => "NTx86",
            ImageArchitecture.Arm64 => "NTarm64",
            ImageArchitecture.Amd64 => "NTamd64",
            _ => "NTamd64,NTx86,NTarm64",
        };
        return $"[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=System\r\nProvider=\"NTLike\"\r\n[Manufacturer]\r\n\"Pack\"=Pack,{architecture}\r\n"
            + string.Concat(architecture.Split(',').Select(a => $"[Pack.{a}]\r\n"));
    }
}
