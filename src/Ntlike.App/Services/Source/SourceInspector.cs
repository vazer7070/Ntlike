using Ntlike.Core.Conversion;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>Ce que NTLike sait de la source chargée, en plus des valeurs de <see cref="ProjectSession"/>.</summary>
public sealed record SourceInspection
{
    /// <summary>ISO, dossier de support ou fichier image choisi.</summary>
    public required string Path { get; init; }

    public required SourceKind Kind { get; init; }

    /// <summary>Lecteur virtuel de l'ISO, si la source en est un.</summary>
    public IsoMount? Iso { get; init; }

    /// <summary>Racine du support (contient <c>sources\</c>) ; null pour une image choisie seule.</summary>
    public string? MediaRoot { get; init; }

    public required InstallImageLocation InstallImage { get; init; }

    /// <summary>Présence de <c>sources\boot.wim</c> (toujours faux pour une image choisie seule).</summary>
    public bool HasBootWim { get; init; }

    /// <summary>Taille de l'image d'installation, somme des fichiers pour une image découpée ; null si elle est inconnue.</summary>
    public long? InstallImageBytes { get; init; }

    /// <summary>Taille du fichier ISO ; null si la source n'est pas un ISO ou si la taille est inconnue.</summary>
    public long? IsoBytes { get; init; }

    /// <summary>Nombre de fichiers d'une image découpée (1 sinon).</summary>
    public int SplitFileCount { get; init; } = 1;

    /// <summary>Support complet auquel appartient une image choisie seule, ou null.</summary>
    public string? ContainingMedia { get; init; }

    /// <summary>Vrai si la source ne peut pas être modifiée sur place (ISO, lecteur optique) : montage en lecture seule uniquement.</summary>
    public bool IsReadOnlyMedia { get; init; }
}

/// <summary>
/// Ouvre une source : reconnaît sa nature, attache l'ISO si besoin, trouve l'image d'installation, lit ses éditions avec DISM
/// puis renseigne <see cref="ProjectSession"/> (source, support, éditions, édition courante) et les sources récentes.
/// </summary>
/// <remarks>
/// En cas d'échec avant la lecture des éditions, la source précédente reste en place. Les détails (architecture, build, langues)
/// sont lus ensuite, une édition à la fois : les éditions sont visibles tout de suite et une annulation garde ce qui est déjà lu.
/// </remarks>
public sealed class SourceInspector
{
    private readonly ProjectSession _session;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IDismService _dism;
    private readonly IFileSystem _fileSystem;
    private readonly IPlanInputs _inputs;
    private readonly IsoMountService _isoMounts;
    private readonly IDriveProbe _drives;
    private readonly IHostEnvironment _host;
    private readonly IUiDispatcher _dispatcher;
    private readonly ActivityLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SourceInspector(
        ProjectSession session,
        IAppSettingsStore settingsStore,
        IDismService dism,
        IFileSystem fileSystem,
        IPlanInputs inputs,
        IsoMountService isoMounts,
        IDriveProbe drives,
        IHostEnvironment host,
        IUiDispatcher dispatcher,
        ActivityLog log)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _isoMounts = isoMounts ?? throw new ArgumentNullException(nameof(isoMounts));
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Source chargée par <see cref="LoadAsync"/>, ou null.</summary>
    public SourceInspection? Current { get; private set; }

    /// <summary>La source chargée a changé (levé sur le fil de l'interface).</summary>
    public event EventHandler? CurrentChanged;

    /// <summary>
    /// Charge une source et renseigne la session. Recharger la source courante relit ses éditions en gardant l'édition
    /// sélectionnée et les éditions cochées, même si leurs numéros ont changé.
    /// </summary>
    /// <param name="path">ISO, dossier de support ou fichier image.</param>
    /// <param name="progress">Avancement.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <param name="numbers">Nouveau numéro de chaque ancienne édition, si NTLike vient de les changer ; sinon elles sont reconnues par leur nom.</param>
    /// <exception cref="SourceOperationException">Source absente, non reconnue, ou machine sans DISM.</exception>
    /// <exception cref="DismException">DISM n'a pas pu lire l'image.</exception>
    /// <exception cref="OperationCanceledException">Annulation avant la lecture des éditions ; la source précédente est conservée.</exception>
    public async Task<SourceInspection> LoadAsync(string path, IProgress<SourceProgress>? progress = null, CancellationToken cancellationToken = default, IReadOnlyDictionary<int, int>? numbers = null)
    {
        var source = SourceClassifier.CleanPath(path);
        if (source.Length == 0)
        {
            throw new SourceOperationException("Aucune image choisie.");
        }

        if (!WinPath.IsRooted(source))
        {
            throw new SourceOperationException($"Chemin incomplet : {source}", @"Exemple : D:\ISO\Win11.iso ou \\serveur\partage\Win11.iso.");
        }

        HostRequirements.Demand(_host, "Lecture de la source");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadCoreAsync(source, numbers, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Ferme la source : vide la session et éjecte l'ISO attaché par NTLike.</summary>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var iso = Current?.Iso;
            await _dispatcher.InvokeAsync(() =>
            {
                _session.SelectedEdition = null;
                _session.Editions.Clear();
                _session.SelectedIndexes.Clear();
                _session.MediaRoot = null;
                _session.InstallImagePath = null;
                _session.SourcePath = null;
                SetCurrent(null);
            }).ConfigureAwait(false);
            if (iso is not null)
            {
                await EjectAsync(iso, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SourceInspection> LoadCoreAsync(string source, IReadOnlyDictionary<int, int>? numbers, IProgress<SourceProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new SourceProgress("Analyse de la source…"));
        var previousIso = Current?.Iso;
        var previous = PreviousChoice.Capture(_session);
        IsoMount? newIso = null;
        SourceInspection inspection;
        IReadOnlyList<WimImageInfo> summary;
        try
        {
            // Accès disque ou réseau parfois lents (partage injoignable) : jamais sur le fil de l'interface.
            var kind = await Task.Run(() => SourceClassifier.Classify(source, _fileSystem), cancellationToken).ConfigureAwait(false);
            IsoMount? iso = null;
            if (kind == SourceKind.Iso)
            {
                progress?.Report(new SourceProgress("Ouverture de l'ISO…"));
                iso = await _isoMounts.MountAsync(source, cancellationToken).ConfigureAwait(false);
                newIso = previousIso is not null && WinPath.EqualsPath(previousIso.IsoPath, source) ? null : iso;
            }

            inspection = await Task.Run(() => Locate(source, kind, iso), cancellationToken).ConfigureAwait(false);
            progress?.Report(new SourceProgress($"Lecture des éditions de {WinPath.GetFileName(inspection.InstallImage.Path)}…"));
            summary = await _dism.GetImageInfoAsync(inspection.InstallImage.Path, cancellationToken).ConfigureAwait(false);
            if (summary.Count == 0)
            {
                throw new SourceOperationException(
                    $"Aucune édition dans {inspection.InstallImage.Path}.",
                    "Le fichier est peut-être incomplet.");
            }
        }
        catch
        {
            if (newIso is not null)
            {
                await _isoMounts.DismountAsync(newIso.IsoPath, CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }

        previous = previous.For(inspection.Path, summary, numbers);
        await _dispatcher.InvokeAsync(() => Apply(inspection, summary, previous)).ConfigureAwait(false);
        if (previousIso is not null && !WinPath.EqualsPath(previousIso.IsoPath, source))
        {
            await EjectAsync(previousIso, CancellationToken.None).ConfigureAwait(false);
        }

        // Le résumé ne donne pas l'identifiant d'édition : l'édition proposée est revue une fois les détails lus, sauf si
        // l'utilisateur en a choisi une autre entre-temps.
        var proposed = previous.Choose(summary)?.Index;
        var build = await Task.Run(() => ImageLibrary.BuildOf(inspection.Path), cancellationToken).ConfigureAwait(false);
        await ReadDetailsAsync(inspection.InstallImage.Path, build, summary, progress, cancellationToken).ConfigureAwait(false);
        await _dispatcher.InvokeAsync(() =>
        {
            if (!previous.HasEdition && (_session.SelectedEdition is null || _session.SelectedEdition.Index == proposed))
            {
                _session.SelectedEdition = previous.Choose(_session.Editions);
            }
        }).ConfigureAwait(false);
        return inspection;
    }

    /// <summary>Emplacements et tailles, sans DISM.</summary>
    private SourceInspection Locate(string source, SourceKind kind, IsoMount? iso)
    {
        switch (kind)
        {
            case SourceKind.Iso:
            case SourceKind.MediaFolder:
                var root = iso?.RootPath ?? SourceClassifier.ResolveMediaRoot(source, _fileSystem);
                var label = kind == SourceKind.Iso ? $"L'ISO « {WinPath.GetFileName(source)} »" : $"Le dossier {root}";
                var image = SourceClassifier.LocateInstallImage(root, _fileSystem, label);
                return new SourceInspection
                {
                    // Un dossier « sources » choisi par erreur est ramené à la racine du support : le moteur attend la racine.
                    Path = kind == SourceKind.Iso ? source : root,
                    Kind = kind,
                    Iso = iso,
                    MediaRoot = root,
                    InstallImage = image,
                    HasBootWim = _fileSystem.FileExists(WinPath.Combine(root, "sources", "boot.wim")),
                    InstallImageBytes = SizeOf(image),
                    IsoBytes = kind == SourceKind.Iso ? _inputs.GetFileSize(source) : null,
                    SplitFileCount = image.Kind == SourceKind.Swm ? SourceClassifier.SplitFiles(image.Path, _fileSystem).Count : 1,
                    IsReadOnlyMedia = kind == SourceKind.Iso || IsOptical(root),
                };
            default:
                if (kind == SourceKind.Swm)
                {
                    SourceClassifier.DemandFirstSplitFile(source, _fileSystem);
                }

                var single = new InstallImageLocation(source, kind);
                return new SourceInspection
                {
                    Path = source,
                    Kind = kind,
                    InstallImage = single,
                    InstallImageBytes = SizeOf(single),
                    SplitFileCount = kind == SourceKind.Swm ? SourceClassifier.SplitFiles(source, _fileSystem).Count : 1,
                    ContainingMedia = SourceClassifier.FindContainingMedia(source, _fileSystem),
                    IsReadOnlyMedia = IsOptical(source),
                };
        }
    }

    private bool IsOptical(string path) => _drives.Find(path)?.Type == DriveType.CDRom;

    private long? SizeOf(InstallImageLocation image)
    {
        if (image.Kind != SourceKind.Swm)
        {
            return _inputs.GetFileSize(image.Path);
        }

        var sizes = SourceClassifier.SplitFiles(image.Path, _fileSystem).Select(_inputs.GetFileSize).ToList();
        return sizes.Any(s => s is null) ? null : sizes.Sum();
    }

    private void Apply(SourceInspection inspection, IReadOnlyList<WimImageInfo> editions, PreviousChoice previous)
    {
        _session.SelectedEdition = null;
        _session.Editions.Clear();
        _session.SelectedIndexes.Clear();
        foreach (var edition in editions)
        {
            _session.Editions.Add(edition);
        }

        foreach (var index in previous.CheckedIndexes.Where(i => editions.Any(e => e.Index == i)))
        {
            _session.SelectedIndexes.Add(index);
        }

        _session.MediaRoot = inspection.MediaRoot;
        _session.InstallImagePath = inspection.InstallImage.Path;
        _session.SourcePath = inspection.Path;
        _session.SelectedEdition = previous.Choose(_session.Editions);
        SetCurrent(inspection);

        var settings = _session.Settings;
        settings.LastSourcePath = inspection.Path;
        settings.AddRecentSource(inspection.Path);
        SaveSettings(settings);
    }

    private async Task ReadDetailsAsync(
        string imageFile,
        int? build,
        IReadOnlyList<WimImageInfo> summary,
        IProgress<SourceProgress>? progress,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < summary.Count; i++)
        {
            var edition = summary[i];
            if (cancellationToken.IsCancellationRequested)
            {
                _log.Warning($"Lecture interrompue : détails non lus pour {summary.Count - i} édition(s).");
                return;
            }

            progress?.Report(new SourceProgress($"Lecture de l'édition {i + 1} sur {summary.Count} : {edition.Name}", 100d * i / summary.Count));
            try
            {
                var details = await _dism.GetImageInfoAsync(imageFile, edition.Index, cancellationToken).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() => ReplaceEdition(imageFile, details, build)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _log.Warning($"Lecture interrompue : détails non lus pour {summary.Count - i} édition(s).");
                return;
            }
            catch (DismException ex)
            {
                _log.Warning($"Détails de l'édition {edition.DisplayName} non lus : {SourceErrors.DescribeForLog(ex)}");
            }
        }
    }

    /// <summary>Une image encore montée garde le build lu dans son registre.</summary>
    private void ReplaceEdition(string imageFile, WimImageInfo details, int? build)
    {
        var mounted = _session.Mounted is { } image && image.Index == details.Index && WinPath.EqualsPath(image.ImageFile, imageFile) ? image.Info?.InstalledBuild : null;
        _session.ReplaceEdition(details.WithInstalledBuild(mounted ?? build));
    }

    /// <summary>
    /// Éjecte l'ISO d'une source quittée, sauf si l'image consultée en provient encore : il l'est alors à la fermeture de NTLike.
    /// </summary>
    private async Task EjectAsync(IsoMount iso, CancellationToken cancellationToken)
    {
        if (_session.Mounted is { } mounted && WinPath.IsUnder(mounted.ImageFile, iso.RootPath))
        {
            return;
        }

        await _isoMounts.DismountAsync(iso.IsoPath, cancellationToken).ConfigureAwait(false);
    }

    private void SetCurrent(SourceInspection? inspection)
    {
        Current = inspection;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveSettings(AppSettings settings)
    {
        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
        }
    }

    /// <summary>Édition sélectionnée et éditions cochées avant le chargement, pour les retrouver ensuite.</summary>
    private sealed record PreviousChoice(string? SourcePath, int? Index, string? EditionId, IReadOnlyList<int> CheckedIndexes, IReadOnlyList<WimImageInfo> Editions)
    {
        /// <summary>Vrai si une édition était choisie dans la même source.</summary>
        public bool HasEdition => Index is not null;

        public static PreviousChoice Capture(ProjectSession session) =>
            new(session.SourcePath, session.SelectedEdition?.Index, session.SelectedEdition?.EditionId, session.SelectedIndexes.ToArray(), session.Editions.ToArray());

        /// <summary>
        /// Choix utilisables pour cette source, avec les numéros d'aujourd'hui : ils n'ont de sens que dans le même fichier, qui a pu être
        /// renuméroté.
        /// </summary>
        public PreviousChoice For(string source, IReadOnlyList<WimImageInfo> editions, IReadOnlyDictionary<int, int>? numbers)
        {
            return !WinPath.EqualsPath(SourcePath, source)
                ? this with { Index = null, CheckedIndexes = [] }
                : this with { Index = Index is { } index ? Find(index) : null, CheckedIndexes = CheckedIndexes.Select(Find).OfType<int>().Distinct().ToList() };

            int? Find(int index)
            {
                if (numbers is not null)
                {
                    return numbers.TryGetValue(index, out var changed) ? changed : null;
                }

                var known = Editions.FirstOrDefault(e => e.Index == index);
                return EditionMatch.Find(editions, index, known?.Name, known?.EditionId, known?.ImageName ?? known?.Name);
            }
        }

        /// <summary>Même édition qu'avant, sinon l'édition Professionnel, sinon la première.</summary>
        public WimImageInfo? Choose(IReadOnlyList<WimImageInfo> editions) =>
            (Index is null ? null : editions.FirstOrDefault(e => e.Index == Index))
            ?? (EditionId is null ? null : editions.FirstOrDefault(e => Is(e, EditionId)))
            ?? editions.FirstOrDefault(e => Is(e, "Professional"))
            ?? editions.FirstOrDefault();

        private static bool Is(WimImageInfo edition, string editionId) =>
            string.Equals(edition.EditionId, editionId, StringComparison.OrdinalIgnoreCase);
    }
}
