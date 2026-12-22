using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Réglage sélectionné : ce qu'il fait et les valeurs qu'il écrit.</summary>
public sealed class TweakDetails
{
    public required TweakRow Row { get; init; }

    /// <summary>Mises en garde, une phrase chacune.</summary>
    public IReadOnlyList<IssueNote> Warnings { get; init; } = [];

    public IReadOnlyList<TweakValueLine> Lines { get; init; } = [];

    /// <summary>Script exécuté sur le poste installé, ou null.</summary>
    public string? OnlineScript { get; init; }
}

/// <summary>Opération d'un réglage ; la donnée d'une valeur se modifie.</summary>
public sealed partial class TweakValueLine : ObservableObject
{
    private readonly Action<TweakValueLine, string?>? _write;
    private string _data;

    /// <param name="operation">Opération du catalogue.</param>
    /// <param name="custom">Donnée personnalisée du preset, ou null.</param>
    /// <param name="write">Écrit la donnée choisie (null = celle du catalogue).</param>
    public TweakValueLine(RegistryOperation operation, string? custom, Action<TweakValueLine, string?>? write)
    {
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
        Preview = RegistryOperationPreview.Create(operation);
        _write = write;
        _data = custom ?? operation.Data ?? string.Empty;
        _error = Check();
    }

    public RegistryOperation Operation { get; }

    public RegistryOperationPreview Preview { get; }

    public bool IsEditable => _write is not null && Operation.Kind == RegistryOperationKind.SetValue;

    public bool IsMultiLine => Operation.Type == RegistryValueType.MultiString;

    public string Data
    {
        get => _data;
        set
        {
            if (!SetProperty(ref _data, value ?? string.Empty))
            {
                return;
            }

            Error = Check();
            OnPropertyChanged(nameof(IsCustom));
            if (Error is null)
            {
                _write?.Invoke(this, IsCustom ? _data.ReplaceLineEndings("\n") : null);
            }
        }
    }

    /// <summary>La donnée n'est pas celle du catalogue.</summary>
    public bool IsCustom => _data.ReplaceLineEndings("\n") != (Operation.Data ?? string.Empty);

    [ObservableProperty]
    private string? _error;

    /// <summary>Donnée actuelle dans l'image, ou null si elle n'a pas été lue.</summary>
    [ObservableProperty]
    private string? _imageData;

    /// <summary>Opération avec la donnée choisie.</summary>
    internal RegistryOperation ToOperation()
    {
        var copy = OfflineRegistryTranslator.WithKey(Operation, Operation.Key);
        if (IsEditable && Error is null)
        {
            copy.Data = Data.ReplaceLineEndings("\n");
        }

        return copy;
    }

    internal void SetImage(OfflineRegistryKey? key) =>
        ImageData = RegistryComparison.CanCompare(Operation) ? "Image : " + RegistryComparison.Describe(Operation, key) : null;

    private string? Check()
    {
        if (Operation.Kind != RegistryOperationKind.SetValue)
        {
            return null;
        }

        var candidate = OfflineRegistryTranslator.WithKey(Operation, Operation.Key);
        candidate.Data = _data;
        return RegistryValueEncoder.Validate(candidate) is null ? null : "Donnée invalide";
    }
}
