using System.Windows;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Relais de liaison pour les éléments hors de l'arbre visuel (colonnes de <c>DataGrid</c>, menus contextuels) :
/// <c>&lt;infra:BindingProxy x:Key="Proxy" Data="{Binding}" /&gt;</c> puis
/// <c>Header="{Binding Data.Propriete, Source={StaticResource Proxy}}"</c>.
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy), new UIPropertyMetadata(null));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
