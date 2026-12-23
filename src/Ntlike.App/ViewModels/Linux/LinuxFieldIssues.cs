using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Remarques du moteur sur une section de <c>linux</c>, montrées sous les champs qu'elles concernent.</summary>
/// <param name="prefix">Section (<c>linux.identity</c>).</param>
internal sealed class LinuxFieldIssues(ProjectSession session, string prefix)
{
    private readonly Dictionary<string, Action<FieldIssue?>> _targets = new(StringComparer.Ordinal);
    private readonly List<TextFieldViewModel> _fields = [];

    /// <summary>Champ relié à une propriété de la section, relu avec le preset.</summary>
    public TextFieldViewModel Track(string property, TextFieldViewModel field)
    {
        _targets.Add(property, field.SetChecked);
        _fields.Add(field);
        return field;
    }

    public void Track(string property, Action<FieldIssue?> show) => _targets.Add(property, show);

    public IssueSlot Slot(string property)
    {
        var slot = new IssueSlot();
        _targets.Add(property, issue => slot.Issue = issue);
        return slot;
    }

    /// <summary>Relit les champs.</summary>
    public void Reload() => _fields.ForEach(f => f.Reload());

    /// <summary>Contrôle le preset et montre une remarque par champ, la plus grave.</summary>
    /// <returns>Remarques de la section, sans les simples informations.</returns>
    public IReadOnlyList<ValidationIssue> Show()
    {
        var issues = PresetValidator.Validate(new Preset { System = PresetSystem.Linux, Linux = session.Preset.Linux }, new PresetValidationContext { LinuxImage = session.LinuxImage })
            .Where(i => i.Severity != IssueSeverity.Info && i.Path?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .ToList();

        // Un élément de liste (« locales[1] ») se corrige dans le champ de sa liste.
        var byProperty = issues.Where(i => i.Path!.Length > prefix.Length).ToLookup(i => i.Path![(prefix.Length + 1)..].Split('[')[0], StringComparer.Ordinal);
        foreach (var (property, show) in _targets)
        {
            show(FieldIssue.Worst(byProperty[property].Select(DesktopText.ToField)));
        }

        return issues;
    }
}
