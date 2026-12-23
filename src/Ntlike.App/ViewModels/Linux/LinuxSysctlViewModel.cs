using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Paramètre du noyau (<c>sysctl</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxSysctlView</c>.</remarks>
public sealed class LinuxSysctlViewModel : LinuxElementViewModel<LinuxSysctl>
{
    public LinuxSysctlViewModel(LinuxSysctl item, AdditionServices services)
        : base(item, services, "linux.settings.sysctl", o => o.Settings.Sysctl)
    {
        Parameter = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "net.ipv4.ip_forward");
        Value = Field("value", "Valeur", () => Item.Value, v => Item.Value = v ?? string.Empty, "1");
    }

    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        Template("Routage IPv4", "net.ipv4.ip_forward", "1"),
        Template("Routage IPv6", "net.ipv6.conf.all.forwarding", "1"),
        Template("Usage de l'espace d'échange", "vm.swappiness", "10"),
        Template("Fichiers surveillés par utilisateur", "fs.inotify.max_user_watches", "524288"),
        Template("Fichiers ouverts, au total", "fs.file-max", "2097152"),
        Template("Zones de mémoire par processus", "vm.max_map_count", "262144"),
        Template("Connexions en attente", "net.core.somaxconn", "4096"),
        Template("Redémarrage après une panique (secondes)", "kernel.panic", "10"),
    ];

    public TextFieldViewModel Parameter { get; }

    public TextFieldViewModel Value { get; }

    public override string Kind => Item.Value;

    protected override string? NameText => Item.Name;

    private static Choice<Func<object>> Template(string label, string name, string value) => new(() => new LinuxSysctl { Name = name, Value = value }, label);
}
