using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Capture » : capture de l'image par une machine Hyper-V jetable à la fin de la construction.</summary>
public sealed partial class FogCaptureViewModel : FogSectionViewModel
{
    private bool _switchesRead;

    public FogCaptureViewModel(FogContext context)
        : base(context)
    {
        VirtualSwitch = new FogTextFieldViewModel("Premier commutateur externe", () => Options.VirtualSwitch, v => Options.VirtualSwitch = v, FieldChanged);
        Edition = new FogIdFieldViewModel("Première édition", () => Options.EditionIndex, v => Options.EditionIndex = v, FieldChanged);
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
        if (isVisible && !_switchesRead)
        {
            _ = ReadSwitchesAsync();
        }
    }

    public override void Reload()
    {
        VirtualSwitch.Reload();
        Edition.Reload();
        base.Reload();
    }

    private void RefreshEditions() => Edition.SetItems(Session.Editions.Select(e => new FogNamed(e.Index, e.Name ?? "Édition " + e.Index)));
}
