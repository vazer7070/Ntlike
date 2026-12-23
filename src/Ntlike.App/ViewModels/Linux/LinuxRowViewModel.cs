using System.Globalization;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Élément d'une liste de <c>linux</c>, contrôlé seul par les règles du moteur ; il ne se désactive pas, il se retire.</summary>
public abstract class LinuxRowViewModel<T>(T item, AdditionServices services, string path) : AdditionRowViewModel(services)
    where T : class
{
    protected T Item { get; } = item ?? throw new ArgumentNullException(nameof(item));

    public override object Model => Item;

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set => _ = value;
    }

    public override object CloneModel() => NtlikeJson.Clone(Item);

    internal override AdditionQuery CreateQuery()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        Put(preset.Linux, NtlikeJson.Clone(Item));
        return new AdditionQuery(preset, path + "[0]") { ReadFacts = (context, _) => MissingFile(context) };
    }

    /// <summary>Range l'élément seul à sa place dans un preset vide.</summary>
    protected abstract void Put(LinuxOptions options, T item);

    /// <summary>Fichiers de l'ordinateur que l'élément nomme.</summary>
    protected virtual IEnumerable<string?> Files => [];

    protected override void ShowFacts(object? facts) => FactIssue = facts as FieldIssue;

    /// <summary>Champ de plusieurs valeurs, séparées par des espaces, des virgules ou des points-virgules.</summary>
    protected TextFieldViewModel Words(string property, string label, Func<List<string>> list, string? placeholder = null) => Field(
        property,
        label,
        () => string.Join(" ; ", list()),
        text =>
        {
            list().Clear();
            list().AddRange((text ?? string.Empty).Split([' ', ',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal));
        },
        placeholder);

    /// <summary>Champ d'un nombre facultatif.</summary>
    protected TextFieldViewModel Number(string property, string label, Func<int?> read, Action<int?> write, string? placeholder = null) =>
        Track(property, LinuxFields.Number(label, read, write, OnEdited, placeholder));

    private FieldIssue? MissingFile(PlanContext context)
    {
        foreach (var file in Files.ToList())
        {
            if (LinuxSectionChecker.FindMissing(context.Inputs, p => context.ExpandTokens(p), file, string.Empty) is { } issue)
            {
                return DesktopText.ToField(issue) with { Message = $"{DesktopText.FileNotFound.TrimEnd('.')} : {LinuxSoftwareFiles.FileName(file!)}" };
            }
        }

        return null;
    }
}

/// <summary>Champs communs aux pages « Réseau et sécurité » et « Logiciels ».</summary>
internal static class LinuxFields
{
    /// <summary>Nombre facultatif : vide, la propriété vaut null.</summary>
    public static TextFieldViewModel Number(string label, Func<int?> read, Action<int?> write, Action changed, string? placeholder = null, string? toolTip = null) => new(
        label,
        () => read()?.ToString(CultureInfo.InvariantCulture),
        text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                write(null);
                return null;
            }

            return TextFieldViewModel.Number(v => write(v))(text);
        },
        changed)
    {
        Placeholder = placeholder,
        ToolTip = toolTip,
    };
}
