using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Capture » : image FOG faite à la fin de la construction, directement ou par une machine Hyper-V jetable.</summary>
public sealed partial class FogCaptureViewModel : FogSectionViewModel
{
    private bool _switchesRead;

    public FogCaptureViewModel(FogContext context)
        : base(context)
    {
        VirtualSwitch = new FogTextFieldViewModel("Premier commutateur externe", () => Options.VirtualSwitch, v => Options.VirtualSwitch = v, FieldChanged);
        Edition = new FogIdFieldViewModel("Première édition", () => Options.EditionIndex, v => Options.EditionIndex = v, FieldChanged);
        Variant = new FogTextFieldViewModel("Première variante", () => Options.Variant, v => Options.Variant = v, FieldChanged);
        NodeSsh = new FogSshAccessViewModel("Nœud de stockage sur une autre machine", context, Operation, () => Options.Ssh, () => null, FieldChanged)
        {
            IsCompact = true,
        };
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.LinuxImage))
            {
                RefreshVariants();
            }
        };
        RefreshVariants();
        Session.Editions.CollectionChanged += (_, _) => RefreshEditions();
        RefreshEditions();
    }

    public override IReadOnlyList<string> IssuePaths => ["capture"];

    private FogCaptureOptions Options => Fog.Capture;

    public bool Enabled
    {
        get => Options.Enabled;
        set => Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
    }

    public IReadOnlyList<Choice<FogCaptureMethod>> Methods { get; } =
    [
        new(FogCaptureMethod.Direct, "Directe"),
        new(FogCaptureMethod.Machine, "Machine Hyper-V"),
    ];

    public FogCaptureMethod Method
    {
        get => FogDirectImagePlanner.Method(Session.Preset);
        set => Change(Method, value, v => Options.Method = v, nameof(Method), nameof(IsMachine), nameof(IsDirect), nameof(HasEdition), nameof(HasDiskSize));
    }

    public bool IsMachine => Method == FogCaptureMethod.Machine;

    public bool IsDirect => !IsMachine;

    /// <summary>Accès SSH au nœud qui garde l'image, quand ce n'est pas le serveur FOG.</summary>
    public FogSshAccessViewModel NodeSsh { get; }

    public bool HasEdition => IsWindows;

    /// <summary>Le disque d'une image Linux faite directement a la taille de son contenu.</summary>
    public bool HasDiskSize => IsMachine || IsWindows;

    /// <summary>Variante de l'image Linux.</summary>
    public FogTextFieldViewModel Variant { get; }

    public IReadOnlyList<string> FileSystems { get; } = ["ext4", "xfs", "btrfs"];

    public string FileSystem
    {
        get => Typed.Show(Options.FileSystem);
        set => Change(Options.FileSystem, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Options.FileSystem = v, nameof(FileSystem));
    }

    public int SwapMb
    {
        get => Options.SwapMb;
        set => Change(Options.SwapMb, value, v => Options.SwapMb = v, nameof(SwapMb));
    }

    public FogTextFieldViewModel VirtualSwitch { get; }

    public FogIdFieldViewModel Edition { get; }

    public string HostName
    {
        get => Typed.Show(Options.HostName);
        set => Change(Options.HostName, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Options.HostName = v, nameof(HostName));
    }

    public int MemoryMb
    {
        get => Options.MemoryMb;
        set => Change(Options.MemoryMb, value, v => Options.MemoryMb = v, nameof(MemoryMb));
    }

    public int DiskSizeGb
    {
        get => Options.DiskSizeGb;
        set => Change(Options.DiskSizeGb, value, v => Options.DiskSizeGb = v, nameof(DiskSizeGb));
    }

    public int TimeoutMinutes
    {
        get => Options.TimeoutMinutes;
        set => Change(Options.TimeoutMinutes, value, v => Options.TimeoutMinutes = v, nameof(TimeoutMinutes));
    }

    public bool RemoveWhenDone
    {
        get => Options.RemoveWhenDone;
        set => Change(Options.RemoveWhenDone, value, v => Options.RemoveWhenDone = v, nameof(RemoveWhenDone));
    }

    /// <summary>Lit les commutateurs de Hyper-V ; sans Hyper-V, la liste reste vide et le nom se saisit.</summary>
    [RelayCommand]
    private async Task ReadSwitchesAsync()
    {
        _switchesRead = true;
        IReadOnlyList<string> switches = [];
        if (await Operation.RunAsync("Commutateurs Hyper-V", async (_, token) => switches = await Context.Access.ReadSwitchesAsync(token)))
        {
            VirtualSwitch.Suggest(switches);
        }
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        if (isVisible && IsMachine && !_switchesRead)
        {
            _ = ReadSwitchesAsync();
        }
    }

    public override void Reload()
    {
        Variant.Reload();
        NodeSsh.Reload();
        VirtualSwitch.Reload();
        Edition.Reload();
        base.Reload();
    }

    private void RefreshVariants() => Variant.Suggest(Session.LinuxImage?.Variants.Select(v => v.Name ?? v.Id) ?? []);

    private void RefreshEditions() => Edition.SetItems(Session.Editions.Select(e => new FogNamed(e.Index, e.Name ?? "Édition " + e.Index)));
}
