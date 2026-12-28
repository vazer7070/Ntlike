using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Deployment.Disks;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Règle du disque cible, la même pour le kit réseau, le fichier de réponses et FOG. Chaque modification est écrite aussitôt dans
/// le preset ; <see cref="Fields"/> donne les champs qui reçoivent les remarques du moteur.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.TargetDiskView</c> ; l'onglet « Disque » du fichier de réponses a sa propre mise en page.</remarks>
public sealed class TargetDiskViewModel : ObservableObject
{
    private readonly Func<TargetDiskOptions> _read;
    private readonly Action _changed;
    private readonly bool _isFog;
    private bool _isExpanded;

    /// <param name="read">Règle du preset actuel.</param>
    /// <param name="number">Numéro du disque ; null pour FOG, qui choisit alors lui-même.</param>
    /// <param name="changed">Appelé après chaque modification.</param>
    public TargetDiskViewModel(Func<TargetDiskOptions> read, TextFieldViewModel? number, Action changed)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _isFog = number is null;
        Number = number;
        Choices = TargetDiskText.Choices
            .Select(c => new Choice<TargetDiskChoice>(c.Choice, _isFog && c.Choice == TargetDiskChoice.Number ? "Choisi par FOG" : c.Label))
            .ToList();
        Models = List("Modèles", () => Rule.Models, v => Rule.Models = v, "Samsung*; Micron*");
        SerialNumbers = List("Numéros de série", () => Rule.SerialNumbers, v => Rule.SerialNumbers = v, null);
        MinSizeGb = Size("Taille minimale (Go)", () => Rule.MinSizeGb, v => Rule.MinSizeGb = v);
        MaxSizeGb = Size("Taille maximale (Go)", () => Rule.MaxSizeGb, v => Rule.MaxSizeGb = v);
        Fields = new Dictionary<string, TextFieldViewModel>(StringComparer.Ordinal)
        {
            ["models"] = Models,
            ["serialNumbers"] = SerialNumbers,
            ["minSizeGb"] = MinSizeGb,
            ["maxSizeGb"] = MaxSizeGb,
        };
        Refresh();
    }

    public IReadOnlyList<Choice<TargetDiskChoice>> Choices { get; }

    public IReadOnlyList<Choice<UsedDiskAction>> UsedDiskActions { get; } = TargetDiskText.UsedDiskActions.Select(a => new Choice<UsedDiskAction>(a.Action, a.Label)).ToList();

    public TargetDiskChoice Choice
    {
        get => Rule.Choice;
        set
        {
            Set(Rule.Choice, value, v => Rule.Choice = v);
            Refresh();
        }
    }

    public UsedDiskAction UsedDisk
    {
        get => Rule.UsedDisk;
        set => Set(Rule.UsedDisk, value, v => Rule.UsedDisk = v);
    }

    public bool KeepOtherPartitions
    {
        get => Rule.KeepOtherPartitions;
        set => Set(Rule.KeepOtherPartitions, value, v => Rule.KeepOtherPartitions = v);
    }

    public bool AllowUsb
    {
        get => Rule.AllowUsb;
        set => Set(Rule.AllowUsb, value, v => Rule.AllowUsb = v);
    }

    /// <summary>Numéro du disque, visible avec <see cref="TargetDiskChoice.Number"/>.</summary>
    public TextFieldViewModel? Number { get; }

    public TextFieldViewModel Models { get; }

    public TextFieldViewModel SerialNumbers { get; }

    public TextFieldViewModel MinSizeGb { get; }

    public TextFieldViewModel MaxSizeGb { get; }

    /// <summary>Champs, par propriété de la règle.</summary>
    public IReadOnlyDictionary<string, TextFieldViewModel> Fields { get; }

    public bool IsNumber => Rule.Choice == TargetDiskChoice.Number;

    /// <summary>La règle a un effet ; sans objet si FOG choisit lui-même.</summary>
    public bool HasRule => !_isFog || !IsNumber;

    /// <summary>« Disques acceptés » ouvert : la règle a des filtres, ou l'utilisateur l'a ouvert.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    private TargetDiskOptions Rule => _read();

    /// <summary>Relit le preset.</summary>
    public void Reload()
    {
        foreach (var field in Fields.Values)
        {
            field.Reload();
        }

        OnPropertyChanged(string.Empty);
        Refresh();
    }

    private void Refresh()
    {
        if (Number is not null)
        {
            Number.IsVisible = IsNumber;
        }

        var rule = Rule;
        IsExpanded |= rule.Models.Count > 0 || rule.SerialNumbers.Count > 0 || rule.MinSizeGb is not null || rule.MaxSizeGb is not null || rule.AllowUsb;
        OnPropertyChanged(nameof(IsNumber));
        OnPropertyChanged(nameof(HasRule));
    }

    private void Set<T>(T current, T value, Action<T> write, [CallerMemberName] string? property = null)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnPropertyChanged(property);
            _changed();
        }
    }

    private TextFieldViewModel List(string label, Func<List<string>> read, Action<List<string>> write, string? placeholder) => new(
        label,
        () => string.Join("; ", read()),
        text =>
        {
            write([.. StringListEditorViewModel.SplitLines(text).Distinct(StringComparer.OrdinalIgnoreCase)]);
            return null;
        },
        _changed)
    {
        Placeholder = placeholder,
    };

    private TextFieldViewModel Size(string label, Func<int?> read, Action<int?> write) => new(
        label,
        () => read()?.ToString(CultureInfo.InvariantCulture),
        text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                write(null);
                return null;
            }

            return TextFieldViewModel.Number(v => write(v), minimum: 1)(text);
        },
        _changed);
}
