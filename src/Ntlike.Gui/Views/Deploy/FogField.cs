using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Ntlike.Gui.Views.Deploy;

/// <summary>
/// Ligne d'un formulaire des pages « FOG » et « PXE » : libellé dans une colonne fixe, champ à droite. Le libellé nomme aussi le
/// champ pour les lecteurs d'écran.
/// </summary>
/// <remarks>Style : <c>FogStyles.xaml</c>.</remarks>
public sealed class FogField : HeaderedContentControl
{
    /// <summary>Libellé hérité par les champs composés placés dans la ligne.</summary>
    public static readonly DependencyProperty LabelProperty = DependencyProperty.RegisterAttached(
        "Label", typeof(string), typeof(FogField), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.Inherits));

    public static string GetLabel(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string)element.GetValue(LabelProperty);
    }

    public static void SetLabel(DependencyObject element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(LabelProperty, value);
    }

    protected override void OnHeaderChanged(object oldHeader, object newHeader)
    {
        base.OnHeaderChanged(oldHeader, newHeader);
        SetLabel(this, newHeader as string ?? string.Empty);
        NameContent();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        NameContent();
    }

    private void NameContent()
    {
        if (Content is TextBox or ComboBox or PasswordBox && Header is string label && Content is DependencyObject field && AutomationProperties.GetName(field).Length == 0)
        {
            AutomationProperties.SetName(field, label);
        }
    }
}
