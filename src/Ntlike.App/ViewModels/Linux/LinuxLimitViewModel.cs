using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Limite des processus d'un utilisateur ou d'un groupe.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxLimitView</c>.</remarks>
public sealed class LinuxLimitViewModel : LinuxElementViewModel<LinuxLimit>
{
    private static readonly IReadOnlyList<InternationalChoice> Items =
    [
        new("nofile", "Fichiers ouverts"),
        new("nproc", "Processus"),
        new("core", "Taille des vidages mémoire (Kio)"),
        new("fsize", "Taille d'un fichier (Kio)"),
        new("memlock", "Mémoire verrouillée (Kio)"),
        new("as", "Mémoire virtuelle (Kio)"),
        new("stack", "Pile (Kio)"),
        new("cpu", "Temps de calcul (minutes)"),
        new("rtprio", "Priorité temps réel"),
        new("nice", "Priorité"),
        new("maxlogins", "Connexions simultanées"),
        new("maxsyslogins", "Connexions simultanées de tous"),
    ];

    public LinuxLimitViewModel(LinuxLimit item, AdditionServices services)
        : base(item, services, "linux.settings.limits", o => o.Settings.Limits)
    {
        Domain = Field("domain", "Utilisateur, @groupe ou *", () => Item.Domain, v => Item.Domain = v ?? string.Empty, "*");
        Resource = new SuggestedFieldViewModel(Field("item", "Ressource", () => Item.Item, v => Item.Item = v ?? string.Empty), Items, Describe);
        Value = Field("value", "Valeur", () => Item.Value, v => Item.Value = v ?? string.Empty, "unlimited");
    }

    public IReadOnlyList<Choice<LinuxLimitKind>> Limits { get; } = Choices.ForEnum<LinuxLimitKind>(k => k switch
    {
        LinuxLimitKind.Soft => "Souple",
        LinuxLimitKind.Hard => "Stricte",
        _ => "Souple et stricte",
    });

    public TextFieldViewModel Domain { get; }

    public LinuxLimitKind Limit
    {
        get => Item.Kind;
        set => Set(Item.Kind, value, v => Item.Kind = v);
    }

    public SuggestedFieldViewModel Resource { get; }

    public TextFieldViewModel Value { get; }

    public override string Kind => Describe(Item.Item) ?? Item.Item;

    public override string Extra => Item.Value;

    protected override string? NameText => Item.Domain == "*" ? "Tous" : Item.Domain;

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Limit));
    }

    private static string? Describe(string item) => Items.FirstOrDefault(i => i.Value == item)?.Label;
}
