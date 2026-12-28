using System.Globalization;
using Ntlike.App.Services.Deploy;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Inscription » : profil donné aux postes inconnus qui démarrent par le réseau.</summary>
public sealed class FogRegistrationViewModel : FogSectionViewModel
{
    private const string Serial = "{SYSSERIAL}";
    private const string SampleSerial = "5CG1234XYZ";
    private const string SampleMac = "0A1B2C3D4E5F";

    public FogRegistrationViewModel(FogContext context)
        : base(context)
    {
        Groups = new FogNamesFieldViewModel(() => Options.Groups, FieldChanged);
        NameMask = new FogTextFieldViewModel(
            string.Empty,
            () => Options.NameMask,
            v => Options.NameMask = v ?? string.Empty,
            () => Changed(nameof(ExampleName)),
            ["PC-" + Serial, "PC-***", Serial, "MAC"]);
    }

    public override IReadOnlyList<string> IssuePaths => ["registration"];

    private FogRegistrationOptions Options => Fog.Registration;

    public bool Enabled
    {
        get => Options.Enabled;
        set => Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
    }

    /// <summary>Modèle du nom des postes : <c>{SYSSERIAL}</c>, un <c>*</c> par chiffre, ou <c>MAC</c>.</summary>
    public FogTextFieldViewModel NameMask { get; }

    /// <summary>Nom que FOG donnerait à un poste ; un nom que FOG refuse est remplacé par l'adresse MAC, comme sur le serveur.</summary>
    public string ExampleName
    {
        get
        {
            var mask = Options.NameMask.Trim();
            if (FogHostNames.RegistrationMaskError(mask) is not null || Options.NextNumber < 0)
            {
                return "Modèle invalide";
            }

            if (mask.Equals("MAC", StringComparison.OrdinalIgnoreCase))
            {
                return SampleMac;
            }

            var digits = mask.Count(c => c == '*');
            string name;
            if (digits > 0)
            {
                var number = Options.NextNumber.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
                var start = mask.IndexOf('*', StringComparison.Ordinal);
                name = mask[..start] + number + mask[(start + digits)..];
            }
            else
            {
                name = mask.Replace(Serial, SampleSerial, StringComparison.Ordinal);
            }

            return FogHostNames.IsValid(name) ? name : SampleMac;
        }
    }

    public int NextNumber
    {
        get => Options.NextNumber;
        set => Change(Options.NextNumber, value, v => Options.NextNumber = v, nameof(NextNumber), nameof(ExampleName));
    }

    public FogNamesFieldViewModel Groups { get; }

    public bool DeployImmediately
    {
        get => Options.DeployImmediately;
        set => Change(Options.DeployImmediately, value, v => Options.DeployImmediately = v, nameof(DeployImmediately));
    }

    public bool AddMenuEntry
    {
        get => Options.AddMenuEntry;
        set => Change(Options.AddMenuEntry, value, v => Options.AddMenuEntry = v, nameof(AddMenuEntry));
    }

    public bool DefaultForUnknownHosts
    {
        get => Options.DefaultForUnknownHosts;
        set => Change(Options.DefaultForUnknownHosts, value, v => Options.DefaultForUnknownHosts = v, nameof(DefaultForUnknownHosts));
    }

    public string Slug
    {
        get => Typed.Show(Options.Slug);
        set => Change(Options.Slug, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Options.Slug = v, nameof(Slug));
    }

    public string? ProfileName
    {
        get => Options.Name;
        set => Change(Options.Name, Verbatim(value), v => Options.Name = v, nameof(ProfileName));
    }

    public string NamePlaceholder => Session.Preset.Name;

    public bool UseFirmwareProductKey
    {
        get => Options.UseFirmwareProductKey;
        set => Change(Options.UseFirmwareProductKey, value, v => Options.UseFirmwareProductKey = v, nameof(UseFirmwareProductKey));
    }

    public string? ProductKey
    {
        get => Typed.Show(Options.ProductKey);
        set => Change(Options.ProductKey, Typed.Keep(value, Optional(value)), v => Options.ProductKey = v, nameof(ProductKey));
    }

    public override void Reload()
    {
        Groups.Reload();
        NameMask.Reload();
        base.Reload();
    }

    public override void OnConnectionChanged()
    {
        Groups.SetKnown(Connection.Lists.Groups.Select(g => g.Name));
        base.OnConnectionChanged();
    }
}
