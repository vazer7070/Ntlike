using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Liste de lignes du preset, contrôlées par le moteur et relues quand un autre onglet les change.</summary>
public sealed class LinuxLines
{
    private readonly Func<LinuxOptions, List<string>> _list;

    internal LinuxLines(LinuxPackageChoices choices, string header, string emptyText, Func<LinuxOptions, List<string>> list)
    {
        _list = list;
        Editor = new StringListEditorViewModel(() => list(choices.Session.Preset.Linux), choices.Changed, value => choices.Problem(p => list(p.Linux).Add(value)), ignoreCase: false) { Header = header, EmptyText = emptyText };
    }

    public StringListEditorViewModel Editor { get; }

    internal void Reload(LinuxPackageChoices choices)
    {
        if (!Editor.Items.SequenceEqual(_list(choices.Session.Preset.Linux)))
        {
            Editor.Reload();
        }
    }
}
