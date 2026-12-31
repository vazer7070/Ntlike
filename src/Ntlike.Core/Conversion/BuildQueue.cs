using System.Globalization;
using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Conversion;

/// <summary>État d'une construction de la liste.</summary>
public enum BuildQueueState
{
    /// <summary>Attend son tour.</summary>
    Waiting,

    /// <summary>En cours ; au chargement d'une liste que personne n'exécute, la construction a été coupée.</summary>
    Running,

    /// <summary>Réussie.</summary>
    Succeeded,

    /// <summary>Terminée malgré des étapes en échec.</summary>
    CompletedWithErrors,

    /// <summary>En échec.</summary>
    Failed,

    /// <summary>Annulée, ou coupée par une fermeture brutale.</summary>
    Cancelled,
}

/// <summary>Édition choisie : reconnue par son nom si la source a changé de numérotation.</summary>
/// <param name="Index">Numéro à l'ajout.</param>
/// <param name="Name">Nom montré, que plusieurs éditions d'une image traduite peuvent partager.</param>
/// <param name="EditionId">Identifiant d'édition.</param>
/// <param name="ImageName">Nom écrit dans l'image (<c>NAME</c>) ; absent d'une liste plus ancienne.</param>
public sealed record BuildQueueEdition(int Index, string? Name = null, string? EditionId = null, string? ImageName = null)
{
    /// <summary>Édition lue dans la source.</summary>
    public static BuildQueueEdition Of(WimImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new(image.Index, image.Name, image.EditionId, image.ImageName ?? image.Name);
    }
}

/// <summary>Construction de la liste : preset, source, éditions et espace de travail.</summary>
public sealed class BuildQueueItem
{
    /// <summary>Identifiant dans la liste.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Fichier du preset, relu au lancement.</summary>
    public string Preset { get; set; } = string.Empty;

    /// <summary>Nom du preset à l'ajout.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>ISO, dossier de support, fichier image ou image Linux.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Éditions de Windows ; vide = toutes.</summary>
    public List<BuildQueueEdition> Editions { get; set; } = new();

    /// <summary>Variantes d'une image Linux (<c>--index</c>) ; vide = toutes.</summary>
    public List<string> Variants { get; set; } = new();

    /// <summary>Espace de travail de cette construction : support, journal, rapport et résultat.</summary>
    public string Workspace { get; set; } = string.Empty;

    /// <summary>ISO à créer, à la place de celui du preset.</summary>
    public string? Iso { get; set; }

    /// <summary>Construit malgré les erreurs du plan.</summary>
    public bool AllowErrors { get; set; }

    /// <summary>Continue après une étape en échec.</summary>
    public bool ContinueOnError { get; set; }

    /// <summary>État.</summary>
    public BuildQueueState State { get; set; }

    /// <summary>Début de la dernière exécution.</summary>
    public DateTimeOffset? Started { get; set; }

    /// <summary>Durée de la dernière exécution, en secondes.</summary>
    public double Seconds { get; set; }

    /// <summary>Raison d'un échec.</summary>
    public string? Error { get; set; }

    /// <summary>Journal de la dernière exécution.</summary>
    public string? Log { get; set; }

    /// <summary>Rapport de la dernière exécution.</summary>
    public string? Report { get; set; }

    /// <summary>« Windows 11 Pro, Windows 11 Famille », ou les numéros.</summary>
    public string EditionsText => string.Join(", ", Variants.Concat(Editions.Select(e => string.IsNullOrWhiteSpace(e.Name) ? e.Index.ToString(CultureInfo.InvariantCulture) : e.Name)));

    /// <summary>
    /// Numéros d'aujourd'hui des éditions choisies : même nom dans l'image, sinon même nom montré, sinon même numéro si la source n'a pas été
    /// renumérotée, sinon même identifiant d'édition s'il est seul.
    /// </summary>
    /// <param name="images">Éditions actuelles de la source.</param>
    /// <param name="missing">Éditions disparues.</param>
    public IReadOnlyList<int> FindIndexes(IReadOnlyList<WimImageInfo> images, out IReadOnlyList<BuildQueueEdition> missing)
    {
        var found = Editions.Select(e => (Edition: e, Index: EditionMatch.Find(images, e.Index, e.Name, e.EditionId, e.ImageName))).ToList();
        missing = found.Where(f => f.Index is null).Select(f => f.Edition).ToList();
        return found.Where(f => f.Index is not null).Select(f => f.Index!.Value).Distinct().Order().ToList();
    }

    /// <summary>Remplace les variantes du preset par celles qui ont été choisies ; sans choix, le preset n'est pas changé.</summary>
    /// <param name="preset">Preset Linux de la construction, modifié.</param>
    /// <param name="linux">Image Linux de la source.</param>
    /// <returns>Variantes choisies que l'image n'a pas.</returns>
    public IReadOnlyList<string> ChooseVariants(Preset preset, LinuxImageInfo linux)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(linux);
        if (Variants.Count == 0)
        {
            return [];
        }

        var chosen = Variants.Select(name => (Name: name, Id: LinuxTargets.Find(linux, name)?.Id)).ToList();
        preset.Linux.Image.Variants = chosen.Select(c => c.Id).OfType<string>().Distinct().ToList();
        return chosen.Where(c => c.Id is null).Select(c => c.Name).ToList();
    }

    /// <summary>Demande de construction de cet élément.</summary>
    /// <param name="indexes">Numéros actuels des éditions (<see cref="FindIndexes"/>).</param>
    /// <param name="images">Éditions lues dans la source.</param>
    /// <param name="linux">Image Linux de la source, ou null.</param>
    public BuildRequest ToRequest(IReadOnlyList<int>? indexes = null, IReadOnlyList<WimImageInfo>? images = null, LinuxImageInfo? linux = null) => new()
    {
        SourcePath = Source,
        WorkspaceRoot = Workspace,
        Indexes = [.. indexes ?? []],
        KnownImages = [.. images ?? []],
        LinuxImage = linux,
        PresetFile = Preset,
        PresetDirectory = System.IO.Path.GetDirectoryName(Preset) is { Length: > 0 } folder ? folder : WinPath.GetDirectoryName(Preset),
        IsoOutputPath = string.IsNullOrWhiteSpace(Iso) ? null : Iso,
    };

    /// <summary>Fichiers que produira la construction ; ceux d'un preset Linux dépendent de l'image.</summary>
    /// <param name="preset">Preset de la construction.</param>
    /// <param name="linux">Image Linux de la source ; null si elle ne se lit pas : aucun fichier n'est annoncé.</param>
    public IReadOnlyList<string> OutputsOf(Preset preset, LinuxImageInfo? linux = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.System == PresetSystem.Linux)
        {
            // Le preset peut servir à d'autres constructions : ses variantes ne changent que dans une copie.
            preset = Variants.Count == 0 ? preset : PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
            if (linux is null || ChooseVariants(preset, linux).Count > 0)
            {
                return [];
            }
        }

        return BuildOutputs.Of(new PlanContext(preset, ToRequest(linux: linux), new WorkspaceLayout(Workspace), SecretResolver.Basic)).Select(o => o.Path).ToList();
    }

    internal BuildQueueItem Copy() => JsonSerializer.Deserialize<BuildQueueItem>(JsonSerializer.Serialize(this, NtlikeJson.Options), NtlikeJson.Options)!;
}

/// <summary>Retrouve une édition dans une image dont les numéros ont pu changer.</summary>
public static class EditionMatch
{
    /// <summary>Numéro actuel de l'édition, ou null si elle a disparu.</summary>
    /// <param name="images">Éditions actuelles.</param>
    /// <param name="index">Ancien numéro.</param>
    /// <param name="name">Ancien nom, ou null s'il n'était pas connu.</param>
    /// <param name="editionId">Ancien identifiant d'édition (<c>Professional</c>), ou null.</param>
    /// <param name="imageName">Ancien nom écrit dans l'image (<c>NAME</c>), ou null : plusieurs éditions peuvent montrer le même nom.</param>
    public static int? Find(IReadOnlyList<WimImageInfo> images, int index, string? name, string? editionId, string? imageName = null)
    {
        ArgumentNullException.ThrowIfNull(images);
        var same = images.FirstOrDefault(i => i.Index == index);
        if (!string.IsNullOrWhiteSpace(imageName))
        {
            var written = images.Where(i => Is(i.ImageName ?? i.Name, imageName)).ToList();
            if (written.Count > 0)
            {
                return (written.Find(i => i.Index == index) ?? written[0]).Index;
            }
        }

        if (string.IsNullOrWhiteSpace(name) || (same is not null && same.IsNamed(name)))
        {
            return same?.Index;
        }

        return images.FirstOrDefault(i => i.IsNamed(name))?.Index
            ?? (editionId is { Length: > 0 } && images.Where(i => Is(i.EditionId, editionId)).ToList() is [var only] ? only.Index : null);

        static bool Is(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Liste des constructions de l'utilisateur, commune à la fenêtre et à la ligne de commande : chaque changement relit le fichier, puis le
/// remplace.
/// </summary>
/// <param name="path">Fichier ; <see cref="DefaultPath"/> par défaut.</param>
public sealed class BuildQueue(string? path = null)
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    /// <summary><c>%APPDATA%\NTLike\constructions.json</c></summary>
    public static string DefaultPath { get; } = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(UserSettingsFile.DefaultPath)!, "constructions.json");

    /// <summary>Fichier de la liste.</summary>
    public string Path { get; } = path ?? DefaultPath;

    /// <summary>Constructions, dans leur ordre ; vide si le fichier est absent.</summary>
    /// <exception cref="InvalidDataException">Fichier illisible : il n'est pas effacé.</exception>
    public IReadOnlyList<BuildQueueItem> Load()
    {
        if (!File.Exists(Path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<BuildQueueItem>>(File.ReadAllText(Path), NtlikeJson.Options) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Liste de constructions illisible : {Path}", ex);
        }
    }

    /// <summary>Constructions, dont l'état est celui d'aujourd'hui : une construction « en cours » dont le programme n'est plus là devient annulée.</summary>
    /// <exception cref="InvalidDataException">Fichier illisible : il n'est pas effacé.</exception>
    public IReadOnlyList<BuildQueueItem> LoadCurrent()
    {
        var items = Load();
        if (items.All(i => i.State != BuildQueueState.Running) || TryRun() is not { } free)
        {
            return items;
        }

        free.Dispose();
        return Load();
    }

    /// <summary>Change la liste ; deux programmes ne se marchent pas dessus.</summary>
    public IReadOnlyList<BuildQueueItem> Change(Action<List<BuildQueueItem>> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        using (Lock())
        {
            var items = Load().ToList();
            change(items);
            AtomicFile.Write(Path, JsonSerializer.SerializeToUtf8Bytes(items, NtlikeJson.Options));
            return items;
        }
    }

    /// <summary>Ajoute une construction à la fin, avec son identifiant et son espace de travail.</summary>
    /// <param name="item">Construction ; son espace de travail, s'il est vide, est pris sous <paramref name="workspace"/>.</param>
    /// <param name="workspace">Espace de travail de l'utilisateur.</param>
    public BuildQueueItem Add(BuildQueueItem item, string workspace)
    {
        ArgumentNullException.ThrowIfNull(item);
        var added = item.Copy();
        Change(items =>
        {
            var number = 1;
            while (items.Any(i => i.Id == number.ToString(CultureInfo.InvariantCulture)))
            {
                number++;
            }

            added.Id = number.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(added.Workspace))
            {
                added.Workspace = FreeWorkspace(items, workspace, added.Name);
            }

            items.Add(added);
        });
        return added;
    }

    /// <summary>Change une construction ; sans effet si elle n'est plus dans la liste.</summary>
    public void Update(string id, Action<BuildQueueItem> change) => Change(items =>
    {
        if (items.Find(i => i.Id == id) is { } item)
        {
            change(item);
        }
    });

    /// <summary>Déplace une construction ; sans effet hors de la liste.</summary>
    /// <param name="id">Construction.</param>
    /// <param name="offset">-1 : plus tôt ; 1 : plus tard.</param>
    public void Move(string id, int offset) => Change(items =>
    {
        var from = items.FindIndex(i => i.Id == id);
        if (from >= 0 && from + offset >= 0 && from + offset < items.Count)
        {
            var item = items[from];
            items.RemoveAt(from);
            items.Insert(from + offset, item);
        }
    });

    /// <summary>Retire des constructions ; leurs fichiers restent.</summary>
    public void Remove(IReadOnlyCollection<string> ids) => Change(items => items.RemoveAll(i => ids.Contains(i.Id)));

    /// <summary>
    /// Réserve l'exécution de la liste jusqu'à la libération du résultat ; null si un autre programme l'exécute. Une construction restée « en
    /// cours » a été coupée avec son programme : elle devient annulée.
    /// </summary>
    public IDisposable? TryRun()
    {
        FileStream handle;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            handle = new FileStream(Path + ".encours", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }

        try
        {
            if (Load().Any(i => i.State == BuildQueueState.Running))
            {
                Change(items => items.Where(i => i.State == BuildQueueState.Running).ToList().ForEach(i => (i.State, i.Error) = (BuildQueueState.Cancelled, "NTLike s'est arrêté pendant la construction.")));
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Remet des constructions en attente.</summary>
    public void Reset(IReadOnlyCollection<string> ids) => Change(items => items.Where(i => ids.Contains(i.Id) && i.State != BuildQueueState.Running).ToList().ForEach(i => (i.State, i.Error) = (BuildQueueState.Waiting, null)));

    /// <summary>Fichiers écrits par plusieurs constructions : la dernière efface celui des autres.</summary>
    /// <param name="items">Constructions à comparer.</param>
    /// <param name="load">Lit un preset ; null s'il est illisible, ce que sa construction dira.</param>
    /// <param name="readLinux">Lit une image Linux ; null si elle est absente ou illisible.</param>
    public static IReadOnlyList<(string Path, IReadOnlyList<string> Ids)> FindShared(IEnumerable<BuildQueueItem> items, Func<string, Preset?> load, Func<string, LinuxImageInfo?> readLinux)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(readLinux);
        return items.Select(i => (i.Id, Preset: load(i.Preset), Item: i)).Where(i => i.Preset is not null)
            .SelectMany(i => i.Item.OutputsOf(i.Preset!, i.Preset!.System == PresetSystem.Linux ? readLinux(i.Item.Source) : null).Select(path => (i.Id, Path: path)))
            .GroupBy(o => o.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(o => o.Id).Distinct().Count() > 1)
            .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(o => o.Id).Distinct().ToList())).ToList();
    }

    /// <summary>Prochaine construction à faire, ou null.</summary>
    public BuildQueueItem? Next() => Load().FirstOrDefault(i => i.State == BuildQueueState.Waiting);

    /// <summary>
    /// Espace de travail propre à une construction : deux d'entre elles ne partagent ni support, ni montage, ni résultat, même celui d'une
    /// construction qui n'est plus dans la liste.
    /// </summary>
    private static string FreeWorkspace(List<BuildQueueItem> items, string root, string name)
    {
        var stem = IsoOutputPath.SanitizeFileName(string.IsNullOrWhiteSpace(name) ? "Construction" : name);
        stem = stem.Length > 40 ? stem[..40].TrimEnd(' ', '.') : stem;
        for (var n = 1; ; n++)
        {
            var folder = JoinLocal(root, "Liste", n == 1 ? stem : $"{stem} {n.ToString(CultureInfo.InvariantCulture)}");
            if (items.All(i => !WinPath.EqualsPath(i.Workspace, folder)) && !HasResult(JoinLocal(folder, "Output")))
            {
                return folder;
            }
        }
    }

    private static bool HasResult(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Un espace de travail Linux garde ses barres obliques.</summary>
    private static string JoinLocal(string root, params string[] names) => root.StartsWith('/')
        ? root.TrimEnd('/') + "/" + string.Join('/', names)
        : names.Aggregate(root, (folder, name) => WinPath.Combine(folder, name));

    private FileStream Lock()
    {
        var until = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            try
            {
                return new FileStream(Path + ".verrou", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
            }
        }
    }
}
