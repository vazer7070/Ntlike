using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Réglage d'un fragment, modifiable sans toucher au XML.</summary>
public sealed partial class FragmentSettingRow(FragmentSetting setting, bool showComponent, Action<string> write, Action remove) : ObservableObject
{
    private string _value = setting.Value;

    /// <summary>Le composant n'est nommé que si le fragment en a plusieurs.</summary>
    public string Name { get; } = showComponent ? $"{setting.Component}/{setting.Name}" : setting.Name;

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                write(_value);
            }
        }
    }

    /// <summary>Ordre de la colonne : 16 avant 1024.</summary>
    public NaturalText? ValueOrder => NaturalText.Of(Value);

    [RelayCommand]
    private void Remove() => remove();
}

/// <summary>Fragment XML ajouté au fichier de réponses, contrôlé pendant la saisie.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.FragmentView</c>.</remarks>
public sealed class FragmentViewModel : StagedItemViewModel
{
    private readonly UnattendFragment _fragment;
    private IReadOnlyList<FragmentSettingRow>? _settings;
    private bool _isSettingValue;
    private string _components;

    public FragmentViewModel(UnattendFragment fragment)
    {
        _fragment = fragment ?? throw new ArgumentNullException(nameof(fragment));
        NameField = Field("name", new("Nom", () => fragment.Name, TextFieldViewModel.Free(v => fragment.Name = v ?? string.Empty), OnEdited));
        Xml = Field("xml", new("XML", () => fragment.Xml, SetXml, OnEdited) { Placeholder = "<component name=\"…\">" });
        _components = Describe();
        CheckXml();
    }

    public override object Model => _fragment;

    public override string Name => _fragment.Name;

    /// <summary>Composants du fragment.</summary>
    public override string Summary => _components;

    public IReadOnlyList<Choice<UnattendPass>> Passes => UnattendText.Passes;

    public UnattendPass Pass
    {
        get => _fragment.Pass;
        set
        {
            if (value != _fragment.Pass)
            {
                _fragment.Pass = value;
                OnRestaged();
            }
        }
    }

    public override int StageRank => (int)_fragment.Pass;

    public override string StageLabel => FragmentXml.PassName(_fragment.Pass);

    public override IReadOnlyList<string> StageLabels { get; } = UnattendText.Passes.Select(p => p.Label).ToList();

    public override string StageCaption => "Passe";

    public override bool Enabled
    {
        get => _fragment.Enabled;
        set
        {
            if (value != _fragment.Enabled)
            {
                _fragment.Enabled = value;
                OnEdited();
            }
        }
    }

    public TextFieldViewModel NameField { get; }

    public TextFieldViewModel Xml { get; }

    /// <summary>Réglages du fragment, lus quand on les montre ; vide si le XML est invalide.</summary>
    public IReadOnlyList<FragmentSettingRow> Settings =>
        _settings ??= FragmentSettings.List(_fragment.Xml).Select((s, i) => new FragmentSettingRow(s, _components.Contains(',', StringComparison.Ordinal), v => SetValue(i, v), () => Xml.Text = FragmentSettings.Remove(_fragment.Xml, i))).ToList();

    protected override string StageProperty => "pass";

    public override void SetStageRank(int rank) => _fragment.Pass = (UnattendPass)rank;

    public override StagedItemViewModel Duplicate() => new FragmentViewModel(NtlikeJson.Clone(_fragment));

    /// <summary>Contrôle du XML : l'erreur porte le numéro de ligne.</summary>
    public void CheckXml()
    {
        if (FragmentXml.Check(_fragment.Xml, out var detail) is { } error)
        {
            Xml.SetChecked(new FieldIssue(IssueSeverity.Error, error, detail));
            OnPropertyChanged(nameof(Attention));
        }
    }

    protected internal override void Refresh()
    {
        CheckXml();
        base.Refresh();
        OnPropertyChanged(nameof(Pass));
    }

    private string? SetXml(string text)
    {
        _fragment.Xml = text;
        _components = Describe();
        if (!_isSettingValue)
        {
            _settings = null;
            OnPropertyChanged(nameof(Settings));
        }

        return null;
    }

    /// <summary>La liste reste celle qu'on modifie : elle a déjà la nouvelle valeur.</summary>
    private void SetValue(int index, string value)
    {
        _isSettingValue = true;
        Xml.Text = FragmentSettings.SetValue(_fragment.Xml, index, value);
        _isSettingValue = false;
    }

    private string Describe() => string.Join(", ", FragmentXml.Components(_fragment.Xml));
}
