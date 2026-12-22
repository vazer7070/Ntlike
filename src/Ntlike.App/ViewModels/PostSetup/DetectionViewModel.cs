using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Détection d'un logiciel sur le poste (<c>postSetup.software[].detection</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.DetectionView</c>.</remarks>
public sealed class DetectionViewModel : ObservableObject
{
    private const string DefaultValueName = "(par défaut)";

    private readonly SoftwareItem _model;
    private readonly Action _changed;

    /// <summary>Détection retirée du preset : la choisir à nouveau ne perd rien.</summary>
    private SoftwareDetection? _other;

    public DetectionViewModel(SoftwareItem model, Action changed)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        ProductCode = Text("Code de produit", d => d.ProductCode, (d, v) => d.ProductCode = v, "{00000000-0000-0000-0000-000000000000}");
        Path = Text("Fichier ou dossier du poste", d => d.Path, (d, v) => d.Path = v, @"%ProgramFiles%\Logiciel\logiciel.exe");
        RegistryKey = Text("Clé", d => d.RegistryKey, (d, v) => d.RegistryKey = v, @"HKLM\SOFTWARE\Éditeur\Logiciel");
        ValueName = Text(
            "Valeur",
            d => d.ValueName?.Length == 0 ? DefaultValueName : d.ValueName,
            (d, v) => d.ValueName = v?.Equals(DefaultValueName, StringComparison.OrdinalIgnoreCase) == true ? string.Empty : v,
            "La clé suffit",
            "(par défaut) : valeur sans nom de la clé");
        ValueData = Text("Donnée attendue", d => d.ValueData, (d, v) => d.ValueData = v, "N'importe laquelle");
        MinimumVersion = Text("Version minimale", d => d.MinimumVersion, (d, v) => d.MinimumVersion = v, "Toutes");
        Script = new("Script PowerShell", () => Detection?.Script, SetScript, OnChanged)
        {
            ToolTip = "Présent si le code est 0 et si le script écrit autre chose que « False »",
        };
        UpdateFields();
    }

    public IReadOnlyList<Choice<DetectionKind?>> Kinds => PostSetupText.DetectionKinds;

    /// <summary>Moyen de détection ; null = aucune.</summary>
    public DetectionKind? Kind
    {
        get => Detection?.Kind;
        set
        {
            if (value == Detection?.Kind)
            {
                return;
            }

            if (value is { } kind)
            {
                _model.Detection ??= _other ?? new SoftwareDetection();
                _model.Detection.Kind = kind;
            }
            else
            {
                _other = _model.Detection;
                _model.Detection = null;
            }

            Reload();
            OnChanged();
        }
    }

    /// <summary>Choix de la liste déroulante, où une valeur null (« Aucune ») ne peut pas être cherchée.</summary>
    public Choice<DetectionKind?> SelectedKind
    {
        get => Kinds.First(k => k.Value == Kind);
        set => Kind = value is null ? Kind : value.Value;
    }

    /// <summary>Titre du groupe replié.</summary>
    public string Header => Detection is { } detection ? $"Détection ({PostSetupText.LabelOf(PostSetupText.DetectionKinds, detection.Kind)})" : "Détection";

    public bool ShowRegistryView => Kind == DetectionKind.Registry;

    public bool ShowScript => Kind == DetectionKind.Script;

    public TextFieldViewModel ProductCode { get; }

    public TextFieldViewModel Path { get; }

    public TextFieldViewModel RegistryKey { get; }

    public TextFieldViewModel ValueName { get; }

    public TextFieldViewModel ValueData { get; }

    public TextFieldViewModel MinimumVersion { get; }

    public TextFieldViewModel Script { get; }

    public IReadOnlyList<Choice<RegistryBitness>> RegistryViews => PostSetupText.RegistryViews;

    public RegistryBitness RegistryView
    {
        get => Detection?.RegistryView ?? RegistryBitness.Bits64;
        set
        {
            if (RegistryView != value)
            {
                Write(d => d.RegistryView = value);
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    private SoftwareDetection? Detection => _model.Detection;

    /// <summary>Valeurs de l'installateur lu, proposées en un clic.</summary>
    internal void SetInstaller(InstallerInfo? installer)
    {
        ProductCode.Suggestion = Detection?.ProductCode is null ? installer?.ProductCode : null;
        MinimumVersion.Suggestion = Detection is { Kind: DetectionKind.Msi, MinimumVersion: null } ? installer?.Version : null;
    }

    /// <summary>Détection par le code de produit de l'installateur.</summary>
    internal void UseProductCode(string code)
    {
        _model.Detection = new SoftwareDetection { Kind = DetectionKind.Msi, ProductCode = code };
        Reload();
        OnChanged();
    }

    private void Reload()
    {
        foreach (var field in new[] { ProductCode, Path, RegistryKey, ValueName, ValueData, MinimumVersion, Script })
        {
            field.Reload();
        }

        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(SelectedKind));
        OnPropertyChanged(nameof(RegistryView));
    }

    private void UpdateFields()
    {
        var kind = Kind;
        ProductCode.IsVisible = kind == DetectionKind.Msi;
        Path.IsVisible = kind == DetectionKind.File;
        RegistryKey.IsVisible = ValueName.IsVisible = ValueData.IsVisible = kind == DetectionKind.Registry;
        MinimumVersion.IsVisible = kind is DetectionKind.Msi or DetectionKind.File or DetectionKind.Registry;
        OnPropertyChanged(nameof(ShowRegistryView));
        OnPropertyChanged(nameof(ShowScript));
        OnPropertyChanged(nameof(Header));
    }

    private void OnChanged()
    {
        UpdateFields();
        _changed();
    }

    private void Write(Action<SoftwareDetection> change)
    {
        if (Detection is { } detection)
        {
            change(detection);
        }
    }

    private string? SetScript(string text)
    {
        Write(d => d.Script = string.IsNullOrWhiteSpace(text) ? null : text);
        return null;
    }

    private TextFieldViewModel Text(string label, Func<SoftwareDetection, string?> get, Action<SoftwareDetection, string?> set, string placeholder, string? toolTip = null) => new(
        label,
        () => Detection is { } detection ? get(detection) : null,
        TextFieldViewModel.Free(v => Write(d => set(d, v))),
        OnChanged)
    {
        Placeholder = placeholder,
        ToolTip = toolTip,
    };
}
