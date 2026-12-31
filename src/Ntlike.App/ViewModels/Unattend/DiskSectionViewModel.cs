using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Découpage proposé par la page : dispositions du preset, ou partitions libres.</summary>
public enum DiskLayoutChoice
{
    None,
    UefiGptWithRecovery,
    UefiGpt,
    BiosMbrWithRecovery,
    BiosMbr,
    Manual,
}

/// <summary>Onglet « Disque » : disposition automatique ou partitions libres.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.DiskSectionView</c>.</remarks>
public sealed partial class DiskSectionViewModel : SectionViewModel
{
    private readonly Action<UnattendFragment> _editXml;

    /// <summary>Découpage manuel affiché ; il fait foi pour le numéro du disque et son effacement.</summary>
    private PartitionPlan? _plan;

    [ObservableProperty]
    private FieldIssue? _partitionIssue;

    /// <param name="editXml">Ouvre un fragment dans l'éditeur XML.</param>
    public DiskSectionViewModel(ProjectSession session, SecretStore secrets, Action<UnattendFragment> editXml, Action changed)
        : base(session, secrets, changed)
    {
        _editXml = editXml ?? throw new ArgumentNullException(nameof(editXml));
        DiskId = Number("unattend.diskId", "Numéro du disque", () => _plan?.DiskId ?? Options.DiskId, SetDiskId, toolTip: "Numéro dans diskpart ; 0 : premier disque");
        TargetDisk = new TargetDiskViewModel(() => Options.TargetDisk, DiskId, OnRuleEdited);
        foreach (var (name, field) in TargetDisk.Fields)
        {
            Bind("unattend.targetDisk." + name, field);
        }

        OnReload(TargetDisk.Reload);
        TargetDisk.PropertyChanged += (_, _) => RefreshLayout();
        RuleIssue = Slot("unattend.targetDisk", "unattend.targetDisk.allowUsb");
        EfiSize = Number("unattend.efiPartitionSizeMb", "Partition EFI (Mo)", () => Options.EfiPartitionSizeMb, v => Options.EfiPartitionSizeMb = v);
        SystemSize = Number("unattend.systemPartitionSizeMb", "Partition système (Mo)", () => Options.SystemPartitionSizeMb, v => Options.SystemPartitionSizeMb = v);
        RecoverySize = Number("unattend.recoveryPartitionSizeMb", "Partition de récupération (Mo)", () => Options.RecoveryPartitionSizeMb, v => Options.RecoveryPartitionSizeMb = v);
        LayoutIssue = Slot("unattend.diskLayout");
        WipeIssue = Slot("unattend.wipeDisk");
        Partitions.CollectionChanged += (_, _) =>
        {
            MoveUpCommand.NotifyCanExecuteChanged();
            MoveDownCommand.NotifyCanExecuteChanged();
        };
        OnReload(LoadPartitions);
        LoadPartitions();
    }

    public IReadOnlyList<Choice<DiskLayoutChoice>> Layouts { get; } =
    [
        new(DiskLayoutChoice.None, "Demandé pendant l'installation"),
        new(DiskLayoutChoice.UefiGptWithRecovery, "UEFI, avec récupération"),
        new(DiskLayoutChoice.UefiGpt, "UEFI"),
        new(DiskLayoutChoice.BiosMbrWithRecovery, "BIOS, avec récupération"),
        new(DiskLayoutChoice.BiosMbr, "BIOS"),
        new(DiskLayoutChoice.Manual, "Partitions manuelles"),
    ];

    /// <summary>
    /// Les partitions manuelles sont un fragment XML du preset ; choisir une autre disposition le désactive sans l'effacer.
    /// </summary>
    public DiskLayoutChoice Layout
    {
        get => ActiveFragment is not null
            ? DiskLayoutChoice.Manual
            : Options.DiskLayout switch
            {
                DiskLayoutKind.UefiGpt => DiskLayoutChoice.UefiGpt,
                DiskLayoutKind.UefiGptWithRecovery => DiskLayoutChoice.UefiGptWithRecovery,
                DiskLayoutKind.BiosMbr => DiskLayoutChoice.BiosMbr,
                DiskLayoutKind.BiosMbrWithRecovery => DiskLayoutChoice.BiosMbrWithRecovery,
                _ => DiskLayoutChoice.None,
            };
        set
        {
            if (value == Layout)
            {
                return;
            }

            if (value == DiskLayoutChoice.Manual)
            {
                UsePartitions();
            }
            else
            {
                Options.Fragments.Where(f => f.Enabled && PartitionPlan.IsDiskFragment(f)).ToList().ForEach(f => f.Enabled = false);
                Options.DiskLayout = value switch
                {
                    DiskLayoutChoice.UefiGpt => DiskLayoutKind.UefiGpt,
                    DiskLayoutChoice.UefiGptWithRecovery => DiskLayoutKind.UefiGptWithRecovery,
                    DiskLayoutChoice.BiosMbr => DiskLayoutKind.BiosMbr,
                    DiskLayoutChoice.BiosMbrWithRecovery => DiskLayoutKind.BiosMbrWithRecovery,
                    _ => DiskLayoutKind.None,
                };
            }

            LoadPartitions();
            base.OnEdited();
        }
    }

    public IssueSlot LayoutIssue { get; }

    public TextFieldViewModel DiskId { get; }

    /// <summary>Règle qui désigne le disque, pour une disposition automatique.</summary>
    public TargetDiskViewModel TargetDisk { get; }

    public IssueSlot RuleIssue { get; }

    /// <summary>La règle s'applique ; un découpage manuel désigne le disque par son numéro.</summary>
    public bool HasRule => Layout is not (DiskLayoutChoice.None or DiskLayoutChoice.Manual);

    /// <summary>Le disque de Windows Setup : son effacement est facultatif.</summary>
    public bool HasWipe => HasDisk && (!HasRule || Options.TargetDisk.IsNumberOnly);

    public bool WipeDisk
    {
        get => _plan?.WipeDisk ?? Options.WipeDisk;
        set => Write(WipeDisk, value, v =>
        {
            Options.WipeDisk = v;
            _plan = _plan is null ? null : _plan with { WipeDisk = v };
        });
    }

    public IssueSlot WipeIssue { get; }

    public TextFieldViewModel EfiSize { get; }

    public TextFieldViewModel SystemSize { get; }

    public TextFieldViewModel RecoverySize { get; }

    /// <summary>Un disque est choisi : son numéro et son effacement ont un sens.</summary>
    public bool HasDisk => Layout != DiskLayoutChoice.None && !IsXmlOnly;

    public bool IsManual => Layout == DiskLayoutChoice.Manual && !IsXmlOnly;

    /// <summary>Le fragment contient des réglages que l'éditeur de partitions ne connaît pas.</summary>
    public bool IsXmlOnly { get; private set; }

    public ObservableCollection<PartitionRowViewModel> Partitions { get; } = [];

    /// <summary>Fragment qui découpe le disque.</summary>
    private UnattendFragment? ActiveFragment => Options.Fragments.FirstOrDefault(f => f is { Enabled: true } && PartitionPlan.IsDiskFragment(f));

    /// <summary>Un fragment qui découpe le disque remplace la disposition automatique : les deux se contrediraient.</summary>
    public void OnFragmentsChanged()
    {
        if (ActiveFragment is not null)
        {
            Options.DiskLayout = DiskLayoutKind.None;
        }

        Load();
    }

    protected override void OnEdited()
    {
        // Le numéro du disque et son effacement font partie du fragment.
        WritePartitions();
        base.OnEdited();
    }

    private void OnRuleEdited()
    {
        RefreshLayout();
        base.OnEdited();
    }

    [RelayCommand]
    private void AddPartition()
    {
        var position = Partitions.TakeWhile(p => !p.IsWindows).Count();
        Partitions.Insert(position, CreateRow(new ManualPartition(PartitionKind.Primary, 1024, "NTFS")));
        OnEdited();
    }

    [RelayCommand]
    private void RemovePartition(PartitionRowViewModel? row)
    {
        if (row is not null && Partitions.Remove(row))
        {
            OnEdited();
        }
    }

    private bool CanMoveUp(PartitionRowViewModel? row) => row is not null && Partitions.IndexOf(row) > 0;

    private bool CanMoveDown(PartitionRowViewModel? row) => row is not null && Partitions.IndexOf(row) is >= 0 and var index && index < Partitions.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp(PartitionRowViewModel? row) => Move(row, -1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown(PartitionRowViewModel? row) => Move(row, 1);

    [RelayCommand]
    private void EditXml()
    {
        if (ActiveFragment is { } fragment)
        {
            _editXml(fragment);
        }
    }

    private void SetDiskId(int value)
    {
        Options.DiskId = value;
        _plan = _plan is null ? null : _plan with { DiskId = value };
    }

    private void Move(PartitionRowViewModel? row, int delta)
    {
        var index = row is null ? -1 : Partitions.IndexOf(row);
        if (index >= 0 && index + delta >= 0 && index + delta < Partitions.Count)
        {
            Partitions.Move(index, index + delta);
            OnEdited();
        }
    }

    private void UsePartitions()
    {
        var existing = Options.Fragments.FirstOrDefault(f => f is not null && PartitionPlan.IsDiskFragment(f));
        if (existing is null)
        {
            existing = new UnattendFragment { Name = PartitionPlan.FragmentName, Pass = UnattendPass.WindowsPE, Xml = PartitionPlan.From(Options).ToXml() };
            Options.Fragments.Add(existing);
        }

        existing.Enabled = true;
        Options.DiskLayout = DiskLayoutKind.None;
    }

    private void LoadPartitions()
    {
        var fragment = ActiveFragment;
        _plan = fragment is null ? null : PartitionPlan.TryRead(fragment);
        IsXmlOnly = fragment is not null && _plan is null;
        Partitions.Clear();
        foreach (var partition in _plan?.Partitions ?? [])
        {
            Partitions.Add(CreateRow(partition));
        }

        DiskId.Reload();
        RefreshLayout();
    }

    private PartitionRowViewModel CreateRow(ManualPartition partition) => new(partition, OnRowEdited);

    private void OnRowEdited(PartitionRowViewModel row)
    {
        if (row.IsWindows)
        {
            foreach (var other in Partitions.Where(p => p != row))
            {
                other.ClearWindows();
            }
        }

        OnEdited();
    }

    private void WritePartitions()
    {
        if (_plan is not null && ActiveFragment is { } fragment)
        {
            _plan = _plan with { Partitions = [.. Partitions.Select(p => p.ToPartition())] };
            fragment.Xml = _plan.ToXml();
        }

        PartitionIssue = IsManual ? CheckPartitions() : null;
    }

    private FieldIssue? CheckPartitions()
    {
        var kinds = Partitions.Select(p => p.Kind).ToHashSet();
        return Partitions.Count(p => p.IsWindows) != 1 ? new FieldIssue(IssueSeverity.Error, "Aucune partition n'est choisie pour Windows.")
            : Partitions.SkipLast(1).Any(p => p.UsesRest) ? new FieldIssue(IssueSeverity.Error, "Seule la dernière partition peut occuper le reste du disque.")
            : kinds.Contains(PartitionKind.Efi) && (kinds.Contains(PartitionKind.Extended) || kinds.Contains(PartitionKind.Logical)) ? new FieldIssue(IssueSeverity.Warning, "Un disque avec une partition EFI n'a que des partitions principales.")
            : null;
    }

    private void RefreshLayout()
    {
        var layout = Layout;
        DiskId.IsVisible = HasDisk && (!HasRule || TargetDisk.IsNumber);
        EfiSize.IsVisible = layout is DiskLayoutChoice.UefiGpt or DiskLayoutChoice.UefiGptWithRecovery;
        SystemSize.IsVisible = layout is DiskLayoutChoice.BiosMbr or DiskLayoutChoice.BiosMbrWithRecovery;
        RecoverySize.IsVisible = layout is DiskLayoutChoice.UefiGptWithRecovery or DiskLayoutChoice.BiosMbrWithRecovery;
        PartitionIssue = IsManual ? CheckPartitions() : null;
        OnPropertyChanged(nameof(Layout));
        OnPropertyChanged(nameof(HasDisk));
        OnPropertyChanged(nameof(HasRule));
        OnPropertyChanged(nameof(HasWipe));
        OnPropertyChanged(nameof(IsManual));
        OnPropertyChanged(nameof(IsXmlOnly));
        OnPropertyChanged(nameof(WipeDisk));
    }
}
