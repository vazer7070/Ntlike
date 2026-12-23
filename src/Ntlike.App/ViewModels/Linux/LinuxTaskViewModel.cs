using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Tâche planifiée.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxTaskView</c>.</remarks>
public sealed class LinuxTaskViewModel : LinuxElementViewModel<LinuxTask>
{
    private static readonly IReadOnlyList<InternationalChoice> Moments =
    [
        new("@reboot", "À chaque démarrage"),
        new("hourly", "Chaque heure"),
        new("daily", "Chaque jour à minuit"),
        new("*-*-* 12:30", "Chaque jour à 12:30"),
        new("Mon..Fri *-*-* 07:00", "Du lundi au vendredi à 07:00"),
        new("Mon *-*-* 03:00", "Chaque lundi à 03:00"),
        new("*-*-01 04:00", "Le premier du mois à 04:00"),
        new("*:0/15", "Toutes les 15 minutes"),
    ];

    public LinuxTaskViewModel(LinuxTask item, AdditionServices services)
        : base(item, services, "linux.services.tasks", o => o.Services.Tasks)
    {
        TaskName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "sauvegarde");
        Schedule = new SuggestedFieldViewModel(
            Field("schedule", "Moment (systemd ou cron)", () => Item.Schedule, v => Item.Schedule = v ?? string.Empty),
            Moments,
            value => Moments.FirstOrDefault(m => m.Value == value)?.Label);
        Command = Track("command", new TextFieldViewModel("Commande ou script", () => Item.Command, LinuxText.Block(v => Item.Command = v), OnEdited));
        User = Field("user", "Compte", () => Item.User, v => Item.User = v ?? string.Empty, "root");
    }

    public TextFieldViewModel TaskName { get; }

    public SuggestedFieldViewModel Schedule { get; }

    public TextFieldViewModel Command { get; }

    public TextFieldViewModel User { get; }

    /// <summary>Une exécution manquée est rattrapée au démarrage.</summary>
    public bool Persistent
    {
        get => Item.Persistent;
        set => Set(Item.Persistent, value, v => Item.Persistent = v);
    }

    public bool Starts
    {
        get => Item.Enabled;
        set => Set(Item.Enabled, value, v => Item.Enabled = v);
    }

    public override string Kind => (Schedule.Description ?? Item.Schedule) + (Item.Enabled ? string.Empty : " (arrêtée)");

    public override string Extra => Item.User is { Length: > 0 } user ? user : "root";

    protected override string? NameText => Item.Name;

    protected override string? SearchText => Item.Command;

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Persistent));
        OnPropertyChanged(nameof(Starts));
    }
}
