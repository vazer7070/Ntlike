using System.Globalization;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Élément d'une liste de <c>linux</c>, contrôlé à sa place dans la liste : un doublon est signalé.</summary>
/// <param name="path">Chemin de la liste (<c>linux.identity.accounts</c>).</param>
/// <param name="list">Liste du preset.</param>
public abstract class LinuxElementViewModel<T>(T item, AdditionServices services, string path, Func<LinuxOptions, List<T>> list) : AdditionRowViewModel(services)
    where T : class
{
    public override object Model => Item;

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set
        {
        }
    }

    protected T Item { get; } = item ?? throw new ArgumentNullException(nameof(item));

    public override object CloneModel() => NtlikeJson.Clone(Item);

    internal override AdditionQuery CreateQuery()
    {
        var options = Services.Session.Preset.Linux;
        return new AdditionQuery(new Preset { System = PresetSystem.Linux, Linux = options }, $"{path}[{Math.Max(list(options).IndexOf(Item), 0)}]");
    }

    /// <summary>Plusieurs mots, séparés par des virgules ou des espaces.</summary>
    protected TextFieldViewModel Words(string property, string label, Func<List<string>> words, string? placeholder = null, string? toolTip = null) =>
        Field(property, label, () => string.Join(", ", words()), text => LinuxText.Replace(words(), LinuxText.Words(text)), placeholder, toolTip: toolTip);

    /// <summary>Texte de plusieurs lignes, une par élément.</summary>
    protected TextFieldViewModel Lines(string property, string label, Func<List<string>> lines, string? placeholder = null) =>
        Field(property, label, () => string.Join('\n', lines()), text => LinuxText.Replace(lines(), LinuxText.Lines(text)), placeholder);

    /// <summary>Nombre entier facultatif.</summary>
    protected TextFieldViewModel Number(string property, string label, Func<int?> read, Action<int?> write, string? placeholder = null) =>
        Track(property, new TextFieldViewModel(label, () => read()?.ToString(CultureInfo.InvariantCulture), LinuxText.Number(write), OnEdited) { Placeholder = placeholder });
}
