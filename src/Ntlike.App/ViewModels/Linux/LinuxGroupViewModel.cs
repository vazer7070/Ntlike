using System.Globalization;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Identity;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Groupe local créé dans l'image.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxGroupView</c>.</remarks>
public sealed class LinuxGroupViewModel : LinuxElementViewModel<LinuxGroup>
{
    public LinuxGroupViewModel(LinuxGroup item, AdditionServices services)
        : base(item, services, "linux.identity.groups", o => o.Identity.Groups)
    {
        GroupName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "support");
        Members = Words("members", "Membres", () => Item.Members, "technicien, jean");
        Gid = Number("gid", "Numéro", () => Item.Gid, v => Item.Gid = v, "Premier libre");
    }

    public TextFieldViewModel GroupName { get; }

    public TextFieldViewModel Members { get; }

    public TextFieldViewModel Gid { get; }

    public override string Kind => string.Join(", ", Item.Members);

    public override string Extra => Item.Gid?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    protected override string? NameText => Item.Name;
}
