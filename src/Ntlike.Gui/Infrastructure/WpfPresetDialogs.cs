using System.Windows;
using Ntlike.App.Services.Source;
using Ntlike.Core.Presets;
using Ntlike.Gui.Dialogs;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Boîtes de dialogue WPF propres aux presets : modèles, propriétés et mise en garde avant l'enregistrement.</summary>
public sealed class WpfPresetDialogs : IPresetDialogs
{
    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public PresetTemplateChoice? ChooseTemplate(IReadOnlyList<PresetTemplateInfo> templates) => PresetTemplateDialog.Choose(Owner, templates);

    public PresetProperties? EditProperties(PresetProperties current) => PresetPropertiesDialog.Edit(Owner, current);

    public PresetSaveChoice ConfirmSave(PresetSaveWarning warning) => PresetSaveDialog.Confirm(Owner, warning);
}
