using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Fragment XML ajouté au fichier de réponses, contrôlé pendant la saisie.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.FragmentView</c>.</remarks>
public sealed class FragmentViewModel : StagedItemViewModel
{
    private readonly UnattendFragment _fragment;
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
        return null;
    }

    private string Describe() => string.Join(", ", FragmentXml.Components(_fragment.Xml));
}
