using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Image » : définition de l'image FOG et publication.</summary>
public sealed class FogImageViewModel : FogSectionViewModel
{
    /// <summary>Valeurs de FOG 1.8, proposées sans connexion.</summary>
    private static readonly IReadOnlyList<FogNamed> KnownSystems =
    [
        new(FogOperatingSystems.Windows11, "Windows 11"),
        new(FogOperatingSystems.Windows10, "Windows 10"),
        new(FogOperatingSystems.WindowsServer, "Windows Server"),
        new(FogOperatingSystems.WindowsOther, "Windows (autre)"),
        new(FogOperatingSystems.Linux, "Linux"),
    ];

    private static readonly IReadOnlyList<FogNamed> KnownTypes =
    [
        new(FogImageTypes.SingleDiskResizable, "Un disque, redimensionnable"),
        new(FogImageTypes.MultiplePartitionsSingleDisk, "Un disque, taille fixe"),
        new(FogImageTypes.MultiplePartitionsAllDisks, "Tous les disques, taille fixe"),
        new(FogImageTypes.Raw, "Copie brute"),
    ];

    private static readonly IReadOnlyList<FogNamed> KnownPartitions =
    [
        new(FogImagePartitionTypes.Everything, "Toutes"),
        new(FogImagePartitionTypes.PartitionTableAndMbrOnly, "Table de partitions et MBR"),
        .. Enumerable.Range(1, 10).Select(n => new FogNamed(FogImagePartitionTypes.PartitionOnly(n), $"Partition {n} seulement")),
    ];

    public FogImageViewModel(FogContext context)
        : base(context)
    {
        PublishNow = new FogPublishViewModel(context);
        PublishNow.PresetChanged += (_, _) => Changed();
        System = new FogIdFieldViewModel("Selon l'image", () => Fog.OsId, v => Fog.OsId = v, FieldChanged);
        Type = new FogIdFieldViewModel(KnownTypes[0].Name, () => Fog.ImageTypeId, v => Fog.ImageTypeId = v, FieldChanged);
        Partitions = new FogIdFieldViewModel(KnownPartitions[0].Name, () => Fog.PartitionTypeId, v => Fog.PartitionTypeId = v, FieldChanged);
        StorageGroup = new FogIdFieldViewModel("Groupe par défaut du serveur", () => Fog.StorageGroupId, v => Fog.StorageGroupId = v, FieldChanged);
        RefreshLists();
    }

    public override IReadOnlyList<string> IssuePaths =>
        ["enabled", "imageName", "imagePath", "osId", "imageTypeId", "partitionTypeId", "storageGroupId", "imageCompression", "linuxHostName", "publish"];

    /// <summary>Prépare et publie pour FOG pendant la construction.</summary>
    public bool Enabled
    {
        get => Fog.Enabled;
        set => Change(Fog.Enabled, value, v => Fog.Enabled = v, nameof(Enabled));
    }

    public string? ImageName
    {
        get => Fog.ImageName;
        set => Change(Fog.ImageName, Verbatim(value), v => Fog.ImageName = v, nameof(ImageName), nameof(PathPlaceholder));
    }

    public string NamePlaceholder => Definition.Name ?? string.Empty;

    public string? ImagePath
    {
        get => Fog.ImagePath;
        set => Change(Fog.ImagePath, Verbatim(value), v => Fog.ImagePath = v, nameof(ImagePath));
    }

    public string PathPlaceholder => FogImageDefinition.SuggestPath(Definition.Name ?? string.Empty);

    public FogIdFieldViewModel System { get; }

    public FogIdFieldViewModel Type { get; }

    public FogIdFieldViewModel Partitions { get; }

    public FogIdFieldViewModel StorageGroup { get; }

    /// <summary>Compression zstd de la capture ; null = réglage du serveur.</summary>
    public int? Compression
    {
        get => Fog.ImageCompression;
        set => Change(Fog.ImageCompression, value, v => Fog.ImageCompression = v, nameof(Compression));
    }

    /// <summary>Un script de FOS écrit le nom du poste dans le système Linux déployé.</summary>
    public bool LinuxHostName
    {
        get => Fog.LinuxHostName;
        set => Change(Fog.LinuxHostName, value, v => Fog.LinuxHostName = v, nameof(LinuxHostName));
    }

    public FogPublishViewModel PublishNow { get; }

    private FogImageDefinition Definition => FogImageDefinition.FromOptions(Fog, Session.Preset.Name);

    public override void Reload()
    {
        System.Reload();
        Type.Reload();
        Partitions.Reload();
        StorageGroup.Reload();
        PublishNow.Reload();
        base.Reload();
    }

    public override void OnConnectionChanged()
    {
        RefreshLists();
        PublishNow.OnConnectionChanged();
        base.OnConnectionChanged();
    }

    private void RefreshLists()
    {
        static IEnumerable<FogNamed> Prefer(IReadOnlyList<FogNamed> server, IReadOnlyList<FogNamed> known) =>
            server.Count == 0 ? known : server.Select(s => known.FirstOrDefault(k => k.Id == s.Id) ?? s);

        var lists = Connection.Lists;
        System.SetItems(Prefer(lists.OperatingSystems, KnownSystems));
        Type.SetItems(Prefer(lists.ImageTypes, KnownTypes).OrderBy(i => i.Id));
        Partitions.SetItems(Prefer(lists.PartitionTypes, KnownPartitions).OrderBy(i => i.Id));
        StorageGroup.SetItems(lists.StorageGroups);
    }
}
