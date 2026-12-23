using System.Text.RegularExpressions;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Unité systemd ajoutée, ou complément d'une unité existante.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxUnitFileView</c>.</remarks>
public sealed partial class LinuxUnitFileViewModel : LinuxElementViewModel<LinuxUnitFile>
{
    public LinuxUnitFileViewModel(LinuxUnitFile item, AdditionServices services, bool isOverride)
        : base(item, services, isOverride ? "linux.services.override" : "linux.services.add", o => isOverride ? o.Services.Override : o.Services.Add)
    {
        IsOverride = isOverride;
        UnitName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, isOverride ? "cups.service" : "sauvegarde.service");
        Content = Track("content", new TextFieldViewModel("Contenu", () => Item.Content, LinuxText.Block(v => Item.Content = v), OnEdited)
        {
            Placeholder = isOverride ? "[Service]\nNice=10" : null,
        });
    }

    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        new(() => new LinuxUnitFile { Name = "exemple.service", Content = "[Unit]\nDescription=Exemple\n\n[Service]\nExecStart=/usr/local/bin/exemple\nRestart=on-failure\n\n[Install]\nWantedBy=multi-user.target\n" }, "Service"),
        new(() => new LinuxUnitFile { Name = "exemple-unique.service", Content = "[Unit]\nDescription=Exemple\nWants=network-online.target\nAfter=network-online.target\n\n[Service]\nType=oneshot\nExecStart=/usr/local/bin/exemple\n\n[Install]\nWantedBy=multi-user.target\n" }, "Commande au démarrage"),
        new(() => new LinuxUnitFile { Name = "srv-commun.mount", Content = "[Unit]\nDescription=Partage commun\n\n[Mount]\nWhat=//serveur/commun\nWhere=/srv/commun\nType=cifs\nOptions=guest,_netdev\n\n[Install]\nWantedBy=remote-fs.target\n" }, "Montage d'un partage"),
        new(() => new LinuxUnitFile { Name = "exemple.path", Content = "[Unit]\nDescription=Surveille un dossier\n\n[Path]\nPathChanged=/srv/depot\nUnit=exemple.service\n\n[Install]\nWantedBy=paths.target\n" }, "Dossier surveillé"),
    ];

    public bool IsOverride { get; }

    public TextFieldViewModel UnitName { get; }

    public TextFieldViewModel Content { get; }

    /// <summary>Démarre avec le système.</summary>
    public bool Starts
    {
        get => Item.Enabled;
        set => Set(Item.Enabled, value, v => Item.Enabled = v);
    }

    public override string Kind => IsOverride
        ? string.Join(", ", Key().Matches(Item.Content).Select(m => m.Value).Distinct(StringComparer.Ordinal))
        : Item.Enabled ? "Activé" : "Désactivé";

    protected override string? NameText => Item.Name;

    protected override string? SearchText => Item.Content;

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Starts));
    }

    [GeneratedRegex(@"(?m)^[A-Za-z]+(?==)")]
    private static partial Regex Key();
}
