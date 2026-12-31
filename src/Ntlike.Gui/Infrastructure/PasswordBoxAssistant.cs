using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Liaison bidirectionnelle du mot de passe d'un <see cref="PasswordBox"/> :
/// <c>&lt;PasswordBox infra:PasswordBoxAssistant.BoundPassword="{Binding Password, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" /&gt;</c>.
/// Le mot de passe transite en clair dans le ViewModel : réservé aux saisies converties aussitôt en <c>SecretValue</c>.
/// </summary>
public static class PasswordBoxAssistant
{
    public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
        "BoundPassword",
        typeof(string),
        typeof(PasswordBoxAssistant),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

    private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
        "IsUpdating", typeof(bool), typeof(PasswordBoxAssistant));

    /// <summary>
    /// Une saisie est suivie dans tout champ lié. Attendre un premier changement de la valeur liée ne suffit pas : vide au départ, elle ne
    /// change pas, et le mot de passe tapé n'irait nulle part.
    /// </summary>
    static PasswordBoxAssistant() =>
        EventManager.RegisterClassHandler(typeof(PasswordBox), PasswordBox.PasswordChangedEvent, new RoutedEventHandler(OnPasswordChanged));

    public static string GetBoundPassword(DependencyObject element) => (string)element.GetValue(BoundPasswordProperty);

    public static void SetBoundPassword(DependencyObject element, string value) => element.SetValue(BoundPasswordProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        if (!(bool)box.GetValue(IsUpdatingProperty))
        {
            box.Password = e.NewValue as string ?? string.Empty;
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        if (!BindingOperations.IsDataBound(box, BoundPasswordProperty))
        {
            return;
        }

        box.SetValue(IsUpdatingProperty, true);
        try
        {
            SetBoundPassword(box, box.Password);
        }
        finally
        {
            box.SetValue(IsUpdatingProperty, false);
        }
    }
}
