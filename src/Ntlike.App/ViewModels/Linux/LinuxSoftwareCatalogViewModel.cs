using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Software;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Logiciel du catalogue, avec ses moyens d'installation pour l'image ouverte.</summary>
public sealed partial class LinuxCatalogItem : ObservableObject
{
    private readonly Action _changed;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private LinuxSoftwareMethod _method;

    /// <summary>Déjà dans le preset.</summary>
    [ObservableProperty]
    private bool _isAdded;

    public LinuxCatalogItem(LinuxSoftwareEntry entry, LinuxImageInfo? image, Action changed)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Methods = [.. LinuxSoftwareCatalog.Methods(entry, image).Select(m => new Choice<LinuxSoftwareMethod>(m, Label(m)))];
        _method = Methods.Count > 0 ? Methods[0].Value : default;
    }

    public LinuxSoftwareEntry Entry { get; }

    public string Name => Entry.Name;

    public string? Category => Entry.Category;

    public string? Description => Entry.Description;

    public IReadOnlyList<Choice<LinuxSoftwareMethod>> Methods { get; }

    private static string Label(LinuxSoftwareMethod method) => method switch
    {
        LinuxSoftwareMethod.Publisher => "Dépôt de l'éditeur",
        LinuxSoftwareMethod.Download => "Paquet de l'éditeur",
        LinuxSoftwareMethod.Flatpak => "Flatpak",
        LinuxSoftwareMethod.Snap => "Snap",
        _ => "Distribution",
    };

    partial void OnIsCheckedChanged(bool value) => _changed();
}

/// <summary>Catalogue des logiciels Linux : recherche, choix de plusieurs entrées, ajout au preset.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxSoftwareCatalogView</c>.</remarks>
public sealed partial class LinuxSoftwareCatalogViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly Action _added;
    private List<LinuxCatalogItem> _all = [];
    private LinuxImageInfo? _image;

    [ObservableProperty]
    private string _search = string.Empty;

    /// <param name="added">Appelé quand des entrées ont été écrites dans le preset.</param>
    public LinuxSoftwareCatalogViewModel(ProjectSession session, Action added)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _added = added ?? throw new ArgumentNullException(nameof(added));
    }

    public ObservableCollection<LinuxCatalogItem> Items { get; } = [];

    public string AddText => _all.Count(i => i.IsChecked) is var count && count > 1 ? $"Ajouter ({count})" : "Ajouter";

    private bool CanAdd => _all.Any(i => i.IsChecked);

    /// <summary>Relit l'image, qui décide des moyens proposés, et signale les entrées déjà choisies.</summary>
    public void Refresh()
    {
        if (_all.Count == 0 || !ReferenceEquals(_image, _session.LinuxImage))
        {
            var chosen = _all.Where(i => i.IsChecked).Select(i => i.Entry.Id).ToHashSet(StringComparer.Ordinal);
            _image = _session.LinuxImage;
            _all = [.. LinuxSoftwareCatalog.Entries.Select(e => new LinuxCatalogItem(e, _image, OnCheckedChanged)).Where(i => i.Methods.Count > 0)];
            foreach (var item in _all.Where(i => chosen.Contains(i.Entry.Id)))
            {
                item.IsChecked = true;
            }

            ShowItems();
            OnCheckedChanged();
        }

        foreach (var item in _all)
        {
            item.IsAdded = LinuxSoftwareCatalog.IsChosen(_session.Preset.Linux, item.Entry, _image);
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        foreach (var item in _all.Where(i => i.IsChecked).ToList())
        {
            LinuxSoftwareCatalog.Add(_session.Preset.Linux, item.Entry, item.Method, _image);
            item.IsChecked = false;
        }

        _added();
    }

    partial void OnSearchChanged(string value) => ShowItems();

    private void ShowItems()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items.Clear();
        foreach (var item in _all.Where(i => words.All(w => Contains(i.Entry, w))))
        {
            Items.Add(item);
        }
    }

    private static bool Contains(LinuxSoftwareEntry entry, string word) =>
        new[] { entry.Name, entry.Description, entry.Category, entry.Flatpak, entry.Snap?.Name }.Concat(entry.Tags).Concat(entry.RepositoryPackages).Concat(entry.Packages.Values.SelectMany(p => p))
            .Any(t => t is not null && CultureInfo.InvariantCulture.CompareInfo.IndexOf(t, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    private void OnCheckedChanged()
    {
        OnPropertyChanged(nameof(AddText));
        AddCommand.NotifyCanExecuteChanged();
    }
}
