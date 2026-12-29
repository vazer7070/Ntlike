using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Ntlike.App.Services;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Première colonne d'une longue liste, avec l'étoile de chaque ligne :
/// <c>infra:FavoriteColumn.Path="Id" infra:FavoriteColumn.List="{Binding Favorites}"</c>.
/// </summary>
public static class FavoriteColumn
{
    public static readonly DependencyProperty ListProperty = DependencyProperty.RegisterAttached(
        "List", typeof(FavoriteList), typeof(FavoriteColumn), new PropertyMetadata(null, OnListChanged));

    /// <summary>Propriété de la ligne qui la reconnaît d'une image à l'autre ; une valeur vide n'a pas d'étoile.</summary>
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(FavoriteColumn), new PropertyMetadata(null));

    public static FavoriteList? GetList(DependencyObject element) => (FavoriteList?)element.GetValue(ListProperty);

    public static void SetList(DependencyObject element, FavoriteList? value) => element.SetValue(ListProperty, value);

    public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

    public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

    private static void OnListChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not DataGrid grid)
        {
            return;
        }

        foreach (var old in grid.Columns.OfType<StarColumn>().ToList())
        {
            grid.Columns.Remove(old);
        }

        if (e.NewValue is FavoriteList list)
        {
            var star = new FrameworkElementFactory(typeof(FavoriteStar));
            star.SetValue(FavoriteStar.ListProperty, list);
            star.SetBinding(FavoriteStar.IdProperty, new Binding(GetPath(grid)) { Mode = BindingMode.OneWay });
            var cell = new Style(typeof(DataGridCell), grid.CellStyle ?? grid.TryFindResource(typeof(DataGridCell)) as Style);
            cell.Setters.Add(new Setter(Control.PaddingProperty, default(Thickness)));
            grid.Columns.Insert(0, new StarColumn { CellTemplate = new DataTemplate { VisualTree = star }, CellStyle = cell, Width = 30, MinWidth = 30, CanUserResize = false, CanUserSort = false });
        }
    }

    private sealed class StarColumn : DataGridTemplateColumn;
}

/// <summary>Étoile d'un élément : cliquer la met ou la retire.</summary>
public sealed class FavoriteStar : ToggleButton
{
    public static readonly DependencyProperty ListProperty = DependencyProperty.Register(
        nameof(List), typeof(FavoriteList), typeof(FavoriteStar), new PropertyMetadata(null, (star, _) => ((FavoriteStar)star).Read()));

    public static readonly DependencyProperty IdProperty = DependencyProperty.Register(
        nameof(Id), typeof(string), typeof(FavoriteStar), new PropertyMetadata(null, (star, _) => ((FavoriteStar)star).Read()));

    public FavoriteList? List
    {
        get => (FavoriteList?)GetValue(ListProperty);
        set => SetValue(ListProperty, value);
    }

    public string? Id
    {
        get => (string?)GetValue(IdProperty);
        set => SetValue(IdProperty, value);
    }

    protected override void OnToggle()
    {
        if (List is { } list && !string.IsNullOrWhiteSpace(Id))
        {
            list.Set(Id, !list.Contains(Id));
            Read();
        }
    }

    /// <summary>La grille réutilise l'étoile d'une ligne pour une autre.</summary>
    private void Read()
    {
        Visibility = string.IsNullOrWhiteSpace(Id) ? Visibility.Collapsed : Visibility.Visible;
        IsChecked = Id is not null && List?.Contains(Id) == true;
    }
}
