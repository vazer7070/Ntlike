using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Inscription » : profil donné aux postes inconnus qui démarrent par le réseau.</summary>
public sealed partial class FogRegistrationViewModel : FogSectionViewModel
{
    private const string Serial = "{SYSSERIAL}";
    private const string SampleSerial = "5CG1234XYZ";
    private const string SampleMac = "0A1B2C3D4E5F";

    private const string ChosenByFog = "Choisi par FOG";

    /// <summary>Texte d'un champ d'adresses de docks.</summary>
    internal const string DocksPlaceholder = "00:50:B6 ; A4:BB:6D:01:02:03";

    private static readonly string[] ServerPatterns = ["PC-" + Serial, "PC-***", Serial, "MAC"];
    private static readonly string[] PluginPatterns = ["UC{MAC:12}", "PC-{SERIAL:8}", .. ServerPatterns];

    public FogRegistrationViewModel(FogContext context)
        : base(context)
    {
        Groups = new FogNamesFieldViewModel(() => Options.Groups, FieldChanged);
        PluginGroups = new FogNamesFieldViewModel(() => Options.Plugin.Groups, FieldChanged);
        PluginImages = new FogNamesFieldViewModel(() => Options.Plugin.Images, FieldChanged);
        Docks = new FogNamesFieldViewModel(() => Session.Preset.Unattend.ComputerNameIgnoredAddresses, FieldChanged) { Placeholder = DocksPlaceholder };
        PrimaryDisk = new FogTextFieldViewModel(ChosenByFog, () => Options.Plugin.PrimaryDisk, v => Options.Plugin.PrimaryDisk = v?.Trim(), FieldChanged, ["/dev/nvme0n1", "/dev/sda"]);
        ShowDiskRule();
        NameMask = new FogTextFieldViewModel(
            string.Empty,
            () => Options.NameMask,
            v => Options.NameMask = v ?? string.Empty,
            () => Changed(nameof(ExampleName)),
            Options.Plugin.Enabled ? PluginPatterns : ServerPatterns);
    }

    public override IReadOnlyList<string> IssuePaths => ["registration"];

    private FogRegistrationOptions Options => Fog.Registration;

    public bool Enabled
    {
        get => Options.Enabled;
        set
        {
            Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
            RefreshCommands();
        }
    }

    /// <summary>Modèle du nom des postes : <c>{SYSSERIAL}</c>, un <c>*</c> par chiffre, ou <c>MAC</c>.</summary>
    public FogTextFieldViewModel NameMask { get; }

    /// <summary>Nom que FOG donnerait à un poste ; un nom que FOG refuse est remplacé par l'adresse MAC, comme sur le serveur.</summary>
    public string ExampleName
    {
        get
        {
            var mask = Options.NameMask.Trim();
            if (FogRegistrationPlugin.MaskError(Options) is not null || Options.NextNumber < 0)
            {
                return "Modèle invalide";
            }

            if (UsesPluginPattern)
            {
                var rule = new ComputerNameRule(mask, ComputerNameAddress.FogHost, [], ComputerNameFallback.OtherIdentifier);
                return ComputerNameExpectation.Compute(rule, SampleMac, SampleSerial) is { Name: { } expected } ? expected : "Nom aléatoire";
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

    private bool UsesPluginPattern => Options.Plugin.Enabled && FogRegistrationPlugin.UsesWindowsTokens(Options.NameMask);

    /// <summary>Extension NTLike du serveur : elle finit l'inscription, et comprend les modèles de nom de Windows.</summary>
    public bool PluginEnabled
    {
        get => Options.Plugin.Enabled;
        set
        {
            Change(Options.Plugin.Enabled, value, v => Options.Plugin.Enabled = v, nameof(PluginEnabled), nameof(ExampleName));
            NameMask.Suggest(value ? PluginPatterns : ServerPatterns);
        }
    }

    /// <summary>Le client FOG fait la jonction : l'extension peut donner le domaine du preset.</summary>
    public bool CanJoinDomain => Session.Preset.Domain.Mode == DomainJoinMode.FogClient;

    public bool JoinDomain
    {
        get => Options.Plugin.JoinDomain;
        set => Change(Options.Plugin.JoinDomain, value, v => Options.Plugin.JoinDomain = v, nameof(JoinDomain));
    }

    public bool Enforce
    {
        get => Options.Plugin.Enforce;
        set => Change(Options.Plugin.Enforce, value, v => Options.Plugin.Enforce = v, nameof(Enforce));
    }

    /// <summary>Disque sur lequel FOS écrit l'image.</summary>
    public FogTextFieldViewModel PrimaryDisk { get; }

    /// <summary>Images et groupes concernés, en plus de l'image du preset et des groupes de l'inscription.</summary>
    public FogNamesFieldViewModel PluginImages { get; }

    public FogNamesFieldViewModel PluginGroups { get; }

    /// <summary>Adresses qui passent d'un poste à l'autre : jamais utilisées pour nommer un poste.</summary>
    public FogNamesFieldViewModel Docks { get; }

    public IReadOnlyList<Choice<FogSmbiosIdentity?>> Identities { get; } =
    [
        new(null, "Réglage du serveur"),
        new(FogSmbiosIdentity.Off, "Par l'adresse MAC seulement"),
        new(FogSmbiosIdentity.Log, "Par l'adresse MAC, écarts dans le journal"),
        new(FogSmbiosIdentity.Enforce, "Aussi par le firmware"),
        new(FogSmbiosIdentity.Register, "Par le firmware, même neuf sur un dock connu"),
    ];

    public FogSmbiosIdentity? Identity
    {
        get => Options.SmbiosIdentity;
        set => Change(Options.SmbiosIdentity, value, v => Options.SmbiosIdentity = v, nameof(Identity));
    }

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

    private bool CanSaveInstaller => Operation.IsIdle && Options.Enabled;

    /// <summary>Écrit l'installateur de l'extension, à lancer soi-même sur un serveur sans accès SSH.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveInstaller))]
    private async Task SaveInstallerAsync()
    {
        if (Context.Dialogs.OpenFolder("Installateur de l'extension") is not { Length: > 0 } folder)
        {
            return;
        }

        var preset = Copy();
        preset.Deployment.Fog.Enabled = true;
        var saved = await Operation.RunAsync("Écriture de l'installateur", (_, token) => Task.Run(
            () =>
            {
                Context.Files.CreateDirectory(folder);
                foreach (var (name, text) in FogRegistrationPlugin.Installer(preset))
                {
                    Context.Files.WriteAllText(WinPath.Combine(folder, name), text, TextFileEncoding.Utf8);
                }
            },
            token));
        if (saved)
        {
            Operation.Result = $"À lancer sur le serveur FOG : sudo sh {FogRegistrationPlugin.InstallFileName}";
        }
    }

    protected override void RefreshCommands() => SaveInstallerCommand.NotifyCanExecuteChanged();

    public override void Reload()
    {
        Groups.Reload();
        PluginGroups.Reload();
        PluginImages.Reload();
        Docks.Reload();
        ShowDiskRule();
        PrimaryDisk.Reload();
        NameMask.Suggest(Options.Plugin.Enabled ? PluginPatterns : ServerPatterns);
        NameMask.Reload();
        base.Reload();
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        // Le mode de jonction, les adresses ignorées et la règle du disque se changent aussi sur d'autres pages.
        if (isVisible)
        {
            ShowDiskRule();
            Docks.Reload();
            OnPropertyChanged(nameof(CanJoinDomain));
        }
    }

    /// <summary>Sans disque donné ici, les postes inscrits suivent la règle de la publication.</summary>
    private void ShowDiskRule() =>
        PrimaryDisk.Placeholder = FogTargetDisk.From(Session.Preset.Deployment.Fog.Publish.TargetDisk) is { } rule
            ? char.ToUpperInvariant(rule.Text[0]) + rule.Text[1..]
            : ChosenByFog;

    public override void OnConnectionChanged()
    {
        Groups.SetKnown(Connection.Lists.Groups.Select(g => g.Name));
        PluginGroups.SetKnown(Connection.Lists.Groups.Select(g => g.Name));
        PluginImages.SetKnown(Connection.Lists.Images.Select(i => i.Name));
        base.OnConnectionChanged();
    }
}
