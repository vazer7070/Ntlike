using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Édition et clé du programme d'installation : <c>sources\ei.cfg</c> et <c>sources\PID.txt</c>.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.MediaSetupView</c>.</remarks>
public sealed partial class MediaSetupViewModel : InspectedViewModel
{
    private static readonly string[] KnownEditions =
    [
        "Core", "CoreN", "CoreSingleLanguage", "CoreCountrySpecific", "Professional", "ProfessionalN", "ProfessionalEducation", "ProfessionalWorkstation", "Education",
        "EducationN", "Enterprise", "EnterpriseN", "EnterpriseS", "IoTEnterprise", "ServerStandard", "ServerDatacenter",
    ];

    /// <summary>Contenu actuel de <c>ei.cfg</c> sur le support ouvert, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentText))]
    private EditionConfigOptions? _current;

    public MediaSetupViewModel(AdditionServices services)
        : base(services)
    {
        ProductKey = Field(
            "setupProductKey", @"Clé de produit (sources\PID.txt)", () => Options.SetupProductKey, v => Options.SetupProductKey = v?.ToUpperInvariant(), "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX");
    }

    public static IReadOnlyList<Choice<LicenseChannel>> Channels { get; } = Choices.ForEnum<LicenseChannel>(ChannelName);

    /// <summary>Clés génériques publiées par Microsoft (clés client KMS).</summary>
    public static IReadOnlyList<Choice<string>> GenericKeys { get; } = ProductKeyCatalog.All.Select(k => new Choice<string>(k.Key, k.Name)).ToList();

    /// <summary>NTLike écrit <c>ei.cfg</c>.</summary>
    public bool WritesEdition
    {
        get => Config is not null;
        set
        {
            if (value != WritesEdition)
            {
                Options.EditionConfig = value ? Current is null ? new EditionConfigOptions() : NtlikeJson.Clone(Current) : null;
                OnEdited();
            }
        }
    }

    /// <summary>« Actuel : Retail », ou null si le support n'a pas ce fichier.</summary>
    public string? CurrentText => Current is null ? null
        : "Actuel : " + string.Join(", ", new[] { Current.EditionId, ChannelName(Current.Channel), Current.VolumeLicense ? "licence en volume" : null }.OfType<string>());

    /// <summary>Éditions du support, puis éditions courantes.</summary>
    public IReadOnlyList<string> Editions => Services.Session.Editions.Select(e => e.EditionId).OfType<string>().Concat(KnownEditions)
        .Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Édition imposée ; vide : choix proposé à l'installation.</summary>
    public string EditionId
    {
        get => Config?.EditionId ?? string.Empty;
        set
        {
            var edition = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (Config is { } config && config.EditionId != edition)
            {
                config.EditionId = edition;
                OnEdited();
            }
        }
    }

    public LicenseChannel Channel
    {
        get => Config?.Channel ?? LicenseChannel.Retail;
        set
        {
            if (Config is { } config)
            {
                Set(config.Channel, value, v => config.Channel = v);
            }
        }
    }

    public bool VolumeLicense
    {
        get => Config?.VolumeLicense ?? false;
        set
        {
            if (Config is { } config)
            {
                Set(config.VolumeLicense, value, v => config.VolumeLicense = v);
            }
        }
    }

    public TextFieldViewModel ProductKey { get; }

    /// <summary>Clé générique égale à la clé écrite, ou null ; la choisir l'écrit.</summary>
    public string? GenericKey
    {
        get => GenericKeys.FirstOrDefault(k => string.Equals(k.Value, Options.SetupProductKey?.Trim(), StringComparison.OrdinalIgnoreCase))?.Value;
        set
        {
            if (value is not null)
            {
                ProductKey.Text = value;
            }
        }
    }

    private MediaOptions Options => Services.Session.Preset.Media;

    private EditionConfigOptions? Config => Options.EditionConfig;

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        ProductKey.Reload();
        Refresh();
    }

    internal override AdditionQuery CreateQuery()
    {
        var sections = new Preset { Media = { EditionConfig = Config, SetupProductKey = Options.SetupProductKey } };
        var root = Services.Session.MediaRoot;
        return new AdditionQuery(sections, "media")
        {
            ReadFacts = (context, _) => string.IsNullOrWhiteSpace(root) ? null
                : context.Inputs.TryReadText(WinPath.Combine(root, MediaContentPlanner.EditionConfigFile)) is { } text ? Parse(text) : null,
        };
    }

    protected override void ShowFacts(object? facts) => Current = facts as EditionConfigOptions;

    protected internal override void OnSessionChanged() => OnPropertyChanged(nameof(Editions));

    protected override void Refresh()
    {
        base.Refresh();
        foreach (var property in new[] { nameof(WritesEdition), nameof(EditionId), nameof(Channel), nameof(VolumeLicense), nameof(GenericKey), nameof(Editions) })
        {
            OnPropertyChanged(property);
        }
    }

    /// <summary>Lit <c>[EditionID]</c>, <c>[Channel]</c> et <c>[VL]</c>.</summary>
    internal static EditionConfigOptions? Parse(string text)
    {
        var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].Trim();
            }
            else if (section is not null)
            {
                sections.TryAdd(section, line);
            }
        }

        if (sections.Count == 0)
        {
            return null;
        }

        return new EditionConfigOptions
        {
            EditionId = sections.GetValueOrDefault("EditionID"),
            Channel = Enum.TryParse<LicenseChannel>(sections.GetValueOrDefault("Channel")?.TrimStart('_'), ignoreCase: true, out var channel) ? channel : LicenseChannel.Retail,
            VolumeLicense = sections.GetValueOrDefault("VL") == "1",
        };
    }

    [RelayCommand]
    private void ClearKey() => ProductKey.Text = string.Empty;

    private static string? ChannelName(LicenseChannel channel) => channel switch
    {
        LicenseChannel.Retail => "Commerce (Retail)",
        LicenseChannel.Oem => "Constructeur (OEM)",
        LicenseChannel.Volume => "Volume",
        _ => null,
    };
}
