using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ntlike.App.ViewModels.PostSetup;

namespace Ntlike.Gui.Views.Deploy;

/// <summary>
/// Ligne d'un formulaire des pages « WDS » et « Kit réseau » : libellé dans une colonne fixe, champ à droite, remarque dessous. Le
/// libellé nomme aussi le champ pour les lecteurs d'écran.
/// </summary>
/// <remarks>Style : <c>WdsStyles.xaml</c>.</remarks>
public sealed class WdsField : HeaderedContentControl
{
    /// <summary>Remarque sous le champ, ou null.</summary>
    public static readonly DependencyProperty IssueProperty = DependencyProperty.Register(nameof(Issue), typeof(FieldIssue), typeof(WdsField));

    public FieldIssue? Issue
    {
        get => (FieldIssue?)GetValue(IssueProperty);
        set => SetValue(IssueProperty, value);
    }

    protected override void OnHeaderChanged(object oldHeader, object newHeader)
    {
        base.OnHeaderChanged(oldHeader, newHeader);
        NameContent();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        NameContent();
    }

    /// <summary>Nomme le champ, ou le premier champ d'un groupe.</summary>
    private void NameContent()
    {
        var field = Content is Panel panel ? panel.Children.OfType<Control>().FirstOrDefault(IsInput) : Content as Control;
        if (Header is string label && field is not null && IsInput(field) && AutomationProperties.GetName(field).Length == 0)
        {
            AutomationProperties.SetName(field, label);
        }
    }

    private static bool IsInput(Control control) => control is TextBoxBase or Selector or PasswordBox;
}
