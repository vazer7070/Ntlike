using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Linux.Install;

/// <summary>Liste déroulante d'une propriété du preset ; ses valeurs sont enveloppées : une liste ne sait pas chercher null.</summary>
public sealed partial class InstallChoice : ObservableObject
{
    private readonly Func<object?> _read;
    private readonly Action<object?> _write;
    private readonly Action _changed;

    [ObservableProperty]
    private FieldIssue? _issue;

    private InstallChoice(string label, IReadOnlyList<Choice<object?>> choices, Func<object?> read, Action<object?> write, Action changed)
    {
        Label = label;
        Choices = choices;
        (_read, _write, _changed) = (read, write, changed);
    }

    public string Label { get; }

    public IReadOnlyList<Choice<object?>> Choices { get; }

    public Choice<object?>? Selected
    {
        get => Choices.FirstOrDefault(c => Equals(c.Value, _read()));
        set
        {
            if (value is not null && !Equals(value.Value, _read()))
            {
                _write(value.Value);
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public static InstallChoice Of<T>(string label, Func<T> read, Action<T> write, Action changed, params (T Value, string Label)[] choices) =>
        new(label, [.. choices.Select(c => new Choice<object?>(c.Value, c.Label))], () => read(), v => write((T)v!), changed);

    internal void Reload() => OnPropertyChanged(nameof(Selected));
}
