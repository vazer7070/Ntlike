using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Stratégie de groupe : fichier <c>Registry.pol</c>, dossier <c>GroupPolicy</c> ou sauvegarde de GPO.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.GroupPolicyView</c>.</remarks>
public sealed partial class GroupPolicyViewModel : AdditionRowViewModel
{
    internal const string Filter = "Stratégies (*.pol)|*.pol|" + AdditionServices.AllFiles;

    private readonly GroupPolicyAddition _item;

    /// <summary>Contenu lu, ou null.</summary>
    [ObservableProperty]
    private PolicyFact? _content;

    public GroupPolicyViewModel(GroupPolicyAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Source = PathField("path", "Fichier ou dossier", () => _item.Path, v => _item.Path = v ?? string.Empty, BrowseFile, @"{preset}\gpo\{GUID}");
    }

    public static IReadOnlyList<Choice<GroupPolicyScope>> Scopes { get; } = Choices.ForEnum<GroupPolicyScope>(ScopeName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => IsFile ? ScopeName(_item.Scope) ?? string.Empty : "Dossier";

    public override string Extra => Content is null ? string.Empty : DesktopText.Count(Content.Values.Count, "valeur", "valeurs");

    /// <summary>Un fichier seul : la partie concernée est à choisir. Un dossier contient les deux.</summary>
    public bool IsFile => WinPath.GetExtension(_item.Path.Trim()).Equals(".pol", StringComparison.OrdinalIgnoreCase);

    public TextFieldViewModel Source { get; }

    public GroupPolicyScope Scope
    {
        get => _item.Scope;
        set => Set(_item.Scope, value, v => _item.Scope = v);
    }

    /// <summary>Fichiers appliqués à la post-installation.</summary>
    public string? FilesText => Content is { Files.Count: > 0 } content ? string.Join(", ", content.Files) : null;

    protected override string? NameText => Content?.Name ?? WinPath.GetFileName(_item.Path.TrimEnd('\\', '/'));

    protected override string? SearchText => _item.Path + " " + string.Join(' ', Content?.Values.Select(v => v.Key + @"\" + v.Name) ?? []);

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { Policies = { item } } }, "additions.policies[0]") { ReadFacts = AdditionFacts.Policy };
    }

    protected override void ShowFacts(object? facts)
    {
        Content = facts as PolicyFact;
        OnPropertyChanged(nameof(FilesText));
    }

    protected override void OnEdited()
    {
        OnPropertyChanged(nameof(IsFile));
        OnPropertyChanged(nameof(Scope));
        base.OnEdited();
    }

    private static string? ScopeName(GroupPolicyScope scope) => scope switch
    {
        GroupPolicyScope.Computer => "Ordinateur",
        GroupPolicyScope.User => "Utilisateur",
        _ => null,
    };

    private void BrowseFile()
    {
        if (Services.OpenFile("Stratégie", Filter, _item.Path) is { } file)
        {
            Source.Text = file;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (Services.OpenFolder("Dossier GroupPolicy ou sauvegarde de GPO", _item.Path) is { } folder)
        {
            Source.Text = folder;
        }
    }
}
