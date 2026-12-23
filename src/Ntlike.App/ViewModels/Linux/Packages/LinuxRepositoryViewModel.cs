using System.Globalization;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Dépôt ajouté.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxRepositoryView</c>.</remarks>
public sealed class LinuxRepositoryViewModel : AdditionRowViewModel
{
    internal const string Filter = "Dépôts (*.repo;*.deb;*.rpm)|*.repo;*.deb;*.rpm|" + AdditionServices.AllFiles;

    private readonly LinuxRepository _item;

    public LinuxRepositoryViewModel(LinuxRepository item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        RepositoryName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, "docker");
        Url = PathField("url", "Adresse, PPA, fichier ou dossier", () => _item.Url, v => _item.Url = v ?? string.Empty, () => Browse(Url!, Filter), "https://… ou ppa:equipe/nom");
        Suite = Field("suite", "Suite", () => _item.Suite, v => _item.Suite = v, "Nom de code de l'image");
        Components = Words("components", "Sections", () => _item.Components, "main");
        Architectures = Words("architectures", "Architectures", () => _item.Architectures, "Celles de l'image");
        Key = PathField("key", "Clé publique", () => _item.Key, v => _item.Key = v, () => Browse(Key!, "Clés (*.asc;*.gpg;*.key;*.pub)|*.asc;*.gpg;*.key;*.pub|" + AdditionServices.AllFiles), "https://… ou fichier");
        Fingerprint = Field("fingerprint", "Empreinte attendue", () => _item.Fingerprint, v => _item.Fingerprint = v, "40 ou 64 chiffres hexadécimaux");
        Priority = Track("priority", new TextFieldViewModel("Priorité", () => _item.Priority?.ToString(CultureInfo.InvariantCulture), ReadPriority, OnEdited) { Placeholder = "Celle de la distribution" });
        Update();
    }

    public override object Model => _item;

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set
        {
        }
    }

    public override string Kind => _item.Url;

    public TextFieldViewModel RepositoryName { get; }

    public TextFieldViewModel Url { get; }

    public TextFieldViewModel Suite { get; }

    public TextFieldViewModel Components { get; }

    public TextFieldViewModel Architectures { get; }

    public TextFieldViewModel Key { get; }

    public TextFieldViewModel Fingerprint { get; }

    public TextFieldViewModel Priority { get; }

    public IReadOnlyList<Choice<LinuxSignature>> Signatures { get; } =
    [
        new(LinuxSignature.Automatic, "Exigées si le dépôt a une clé"),
        new(LinuxSignature.Required, "Paquets et listes"),
        new(LinuxSignature.Packages, "Paquets seulement"),
        new(LinuxSignature.None, "Non contrôlées"),
    ];

    public LinuxSignature Signature
    {
        get => _item.Signature;
        set => Set(_item.Signature, value, v => _item.Signature = v);
    }

    public bool BuildOnly
    {
        get => _item.BuildOnly;
        set => Set(_item.BuildOnly, value, v => _item.BuildOnly = v);
    }

    /// <summary>Dépôt actif dans l'image.</summary>
    public bool IsActive
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    protected override string? NameText => _item.Name;

    protected override string SearchText => string.Join(' ', [_item.Suite, .. _item.Components]);

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Repositories.Add.Add(NtlikeJson.Clone(_item));
        return new AdditionQuery(preset, "linux.repositories.add[0]");
    }

    protected internal override void OnSessionChanged() => Update();

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(Signature));
        OnPropertyChanged(nameof(BuildOnly));
        OnPropertyChanged(nameof(IsActive));
        base.OnEdited();
    }

    /// <summary>Suite, sections et architectures n'existent que pour apt ; une valeur déjà écrite reste modifiable.</summary>
    private void Update()
    {
        var isApt = Services.Session.LinuxImage is not { } image || image.Family is LinuxFamily.Debian or LinuxFamily.Unknown;
        Suite.IsVisible = isApt || _item.Suite is not null;
        Components.IsVisible = isApt || _item.Components.Count > 0;
        Architectures.IsVisible = isApt || _item.Architectures.Count > 0;
    }

    private TextFieldViewModel Words(string property, string label, Func<List<string>> list, string placeholder) => Field(
        property, label, () => list().Count == 0 ? null : string.Join(' ', list()),
        text =>
        {
            list().Clear();
            list().AddRange((text ?? string.Empty).Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries));
        },
        placeholder);

    private string? ReadPriority(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _item.Priority = null;
            return null;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return "Nombre entier attendu.";
        }

        _item.Priority = value;
        return null;
    }

    private void Browse(TextFieldViewModel field, string filter)
    {
        if (Services.OpenFile(field.Label, filter, field.Text) is { } file)
        {
            field.Text = file;
        }
    }
}
