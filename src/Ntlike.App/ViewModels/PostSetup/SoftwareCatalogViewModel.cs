using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Logiciel du catalogue.</summary>
public sealed partial class CatalogSoftwareItem : ObservableObject
{
    private readonly Action<CatalogSoftwareItem> _checkedChanged;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private SoftwareInstallMethod _method;

    /// <summary>Déjà dans la liste d'installation.</summary>
    [ObservableProperty]
    private bool _isAdded;

    public CatalogSoftwareItem(SoftwareCatalogEntry entry, Action<CatalogSoftwareItem> checkedChanged)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _checkedChanged = checkedChanged ?? throw new ArgumentNullException(nameof(checkedChanged));
        Methods = Choices.ForEnum<SoftwareInstallMethod>(m => m switch
        {
            SoftwareInstallMethod.Winget => "winget",
            SoftwareInstallMethod.Chocolatey => "Chocolatey",
            _ => "Installateur…",
        }).Where(c => entry.Supports(c.Value)).ToList();
        _method = Methods[0].Value;
    }

    public SoftwareCatalogEntry Entry { get; }

    public string Name => Entry.Name;

    public string? Category => Entry.Category;

    public string? Description => Entry.Description;

    public IReadOnlyList<Choice<SoftwareInstallMethod>> Methods { get; }

    public bool HasHomepage => !string.IsNullOrWhiteSpace(Entry.Homepage);

    partial void OnIsCheckedChanged(bool value) => _checkedChanged(this);

    partial void OnMethodChanged(SoftwareInstallMethod value) => _checkedChanged(this);
}

/// <summary>Catalogue de logiciels : recherche, choix de plusieurs entrées, ajout à la liste.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.SoftwareCatalogView</c>.</remarks>
public sealed partial class SoftwareCatalogViewModel : ObservableObject
{
    private const string InstallerFilter = "Installateurs (*.exe;*.msi;*.msix;*.msixbundle)|*.exe;*.msi;*.msix;*.msixbundle|Tous les fichiers (*.*)|*.*";

    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly Func<string?> _initialDirectory;
    private readonly Action<IReadOnlyList<SoftwareItem>> _add;
    private readonly List<CatalogSoftwareItem> _all;

    [ObservableProperty]
    private string _search = string.Empty;

    /// <param name="add">Ajoute des logiciels au preset.</param>
    public SoftwareCatalogViewModel(IDialogService dialogs, IShellService shell, Func<string?> initialDirectory, Action<IReadOnlyList<SoftwareItem>> add)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _initialDirectory = initialDirectory ?? throw new ArgumentNullException(nameof(initialDirectory));
        _add = add ?? throw new ArgumentNullException(nameof(add));
        _all = SoftwareCatalog.Entries.Select(e => new CatalogSoftwareItem(e, OnCheckedChanged)).ToList();
        ApplySearch();
    }

    public ObservableCollection<CatalogSoftwareItem> Items { get; } = new();

    public string AddText => _all.Count(i => i.IsChecked) is var count && count > 1 ? $"Ajouter ({count})" : "Ajouter";

    private bool CanAdd => _all.Any(i => i.IsChecked);

    /// <summary>Signale les entrées déjà choisies.</summary>
    public void Refresh(IEnumerable<SoftwareItem> software)
    {
        var list = software.Where(s => s is not null).ToList();
        foreach (var item in _all)
        {
            item.IsAdded = list.Any(s => Matches(s, item.Entry));
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var added = new List<SoftwareItem>();
        foreach (var item in WithRequirementsFirst(_all.Where(i => i.IsChecked)))
        {
            string? source = null;
            if (item.Method == SoftwareInstallMethod.Installer)
            {
                source = _dialogs.OpenFile($"Installateur : {item.Name}", InstallerFilter, _initialDirectory());
                if (string.IsNullOrEmpty(source))
                {
                    continue;
                }
            }

            added.Add(SoftwareCatalog.CreateItem(item.Entry, item.Method, source));
            item.IsChecked = false;
        }

        if (added.Count > 0)
        {
            _add(added);
        }
    }

    [RelayCommand]
    private void OpenHomepage(CatalogSoftwareItem? item)
    {
        if (item is not { HasHomepage: true })
        {
            return;
        }

        try
        {
            _shell.OpenUrl(item.Entry.Homepage!);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _dialogs.ShowError("Logiciels", $"Ouverture impossible : {ex.Message}");
        }
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items.Clear();
        foreach (var item in _all.Where(i => words.All(w => Contains(i.Entry, w))))
        {
            Items.Add(item);
        }
    }

    private static bool Contains(SoftwareCatalogEntry entry, string word) =>
        new[] { entry.Name, entry.Description, entry.Category, entry.WingetId, entry.ChocolateyId }.Concat(entry.Tags)
            .Any(t => t is not null && System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                t, word, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0);

    private void OnCheckedChanged(CatalogSoftwareItem item)
    {
        // winget et Chocolatey installent eux-mêmes les dépendances ; un installateur les suppose présentes.
        if (item is { IsChecked: true, Method: SoftwareInstallMethod.Installer })
        {
            foreach (var required in _all.Where(i => item.Entry.Requires.Contains(i.Entry.Id) && !i.IsAdded))
            {
                required.IsChecked = true;
            }
        }

        OnPropertyChanged(nameof(AddText));
        AddCommand.NotifyCanExecuteChanged();
    }

    private static List<CatalogSoftwareItem> WithRequirementsFirst(IEnumerable<CatalogSoftwareItem> items)
    {
        var chosen = items.ToList();
        var required = chosen.Where(i => chosen.Any(o => o.Entry.Requires.Contains(i.Entry.Id))).ToList();
        return [.. required, .. chosen.Except(required)];
    }

    private static bool Matches(SoftwareItem item, SoftwareCatalogEntry entry) =>
        Same(item.CatalogId, entry.Id)
        || (item.Kind == SoftwareKind.Winget && Same(item.PackageId, entry.WingetId))
        || (item.Kind == SoftwareKind.Chocolatey && Same(item.PackageId, entry.ChocolateyId));

    private static bool Same(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && string.Equals(left.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
