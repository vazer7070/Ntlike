using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Valeur d'un fichier de configuration de l'image.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxConfigValueView</c>.</remarks>
public sealed partial class LinuxConfigValueViewModel : LinuxElementViewModel<LinuxConfigValue>
{
    private static readonly IReadOnlyList<Choice<string>> KnownSeparators =
    [
        new("=", "clé=valeur"),
        new(" = ", "clé = valeur"),
        new(" ", "clé valeur"),
        new(": ", "clé: valeur"),
        new(":", "clé:valeur"),
        new("\t", "clé, tabulation, valeur"),
    ];

    private readonly LinuxContents _contents;
    private readonly LatestTask _reading = new();

    /// <summary>Valeur actuelle dans l'image, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentText))]
    private string? _current;

    public LinuxConfigValueViewModel(LinuxConfigValue item, AdditionServices services, LinuxContents contents)
        : base(item, services, "linux.settings.values", o => o.Settings.Values)
    {
        _contents = contents ?? throw new ArgumentNullException(nameof(contents));
        File = Field("file", "Fichier", () => Item.File, v => Item.File = v ?? string.Empty, "/etc/systemd/logind.conf");
        ConfigSection = Field("section", "Section", () => Item.Section, v => Item.Section = v, "Login");
        Key = Field("key", "Clé", () => Item.Key, v => Item.Key = v ?? string.Empty, "HandleLidSwitch");
        Value = Field("value", "Valeur", () => Item.Value, v => Item.Value = v ?? string.Empty);
        Value.IsVisible = Item.Value is not null;
        SeparatorIssue = Slot("separator");
        Separators = KnownSeparators.Any(s => s.Value == Item.Separator) ? KnownSeparators : [.. KnownSeparators, new(Item.Separator, $"clé{Item.Separator}valeur")];
    }

    public TextFieldViewModel File { get; }

    /// <summary>Section du fichier ; vide = hors section.</summary>
    public TextFieldViewModel ConfigSection { get; }

    public TextFieldViewModel Key { get; }

    public TextFieldViewModel Value { get; }

    public IReadOnlyList<Choice<string>> Separators { get; }

    public string Separator
    {
        get => Item.Separator;
        set => Set(Item.Separator, value ?? Item.Separator, v => Item.Separator = v);
    }

    public IssueSlot SeparatorIssue { get; }

    /// <summary>La clé est retirée du fichier.</summary>
    public bool IsRemoval
    {
        get => Item.Value is null;
        set => Set(IsRemoval, value, v =>
        {
            Item.Value = v ? null : Value.Text;
            Value.IsVisible = !v;
        });
    }

    public string? CurrentText => Current is null ? null : "Dans l'image : " + (Current.Length == 0 ? "vide" : Current);

    public override string Kind => string.IsNullOrWhiteSpace(Item.Section) ? Item.Key : $"[{Item.Section}] {Item.Key}";

    public override string Extra => Item.Value ?? "Retirée";

    protected override string? NameText => Item.File;

    /// <summary>Fin de la lecture de l'image.</summary>
    internal Task Reading => _reading.Completion;

    protected override void ShowFacts(object? facts)
    {
        var path = Item.File;
        _ = _reading.Start(async token =>
        {
            string? text = null;
            try
            {
                if (path.StartsWith('/'))
                {
                    text = await _contents.ReadAsync("file:" + path, (root, _) => root.ReadText(path) ?? string.Empty, token);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
            {
                // La valeur actuelle n'est qu'une aide : la page dit déjà que l'image ne se lit pas.
            }

            token.ThrowIfCancellationRequested();
            Current = string.IsNullOrEmpty(text) || Item.Key.Length == 0 ? null : LinuxConfigFile.Value(text, Item.Section, Item.Key, LinuxConfigFile.IsSsh(path));
        });
    }

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Separator));
        OnPropertyChanged(nameof(IsRemoval));
    }
}
