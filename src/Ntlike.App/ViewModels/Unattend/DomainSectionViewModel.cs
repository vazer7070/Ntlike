using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Réglages de jonction (<c>domain</c>) ; seuls ceux du mode choisi sont affichés.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.DomainSectionView</c>.</remarks>
public sealed partial class DomainSectionViewModel : SectionViewModel
{
    private const string AdministratorsPath = "domain.localAdministrators";

    private readonly IDialogService _dialogs;

    public DomainSectionViewModel(ProjectSession session, SecretStore secrets, IDialogService dialogs, Action changed)
        : base(session, secrets, changed)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        ModeIssue = Slot("domain.mode", "deployment.fog.installClient");
        Workgroup = Text("domain.workgroup", "Groupe de travail", () => Domain.Workgroup, v => Domain.Workgroup = v);
        DomainName = Text("domain.domain", "Domaine", () => Domain.Domain, v => Domain.Domain = v);
        DomainName.Placeholder = "corp.contoso.local";
        Unit = Text("domain.organizationalUnit", "Unité d'organisation", () => Domain.OrganizationalUnit, v => Domain.OrganizationalUnit = v);
        Unit.Placeholder = "OU=Postes,DC=corp,DC=contoso,DC=local";
        Username = Text("domain.username", "Compte de jonction", () => Domain.Username, v => Domain.Username = v);
        Username.Placeholder = "svc-jonction";
        CredentialDomain = Text("domain.credentialDomain", "Domaine du compte", () => Domain.CredentialDomain, v => Domain.CredentialDomain = v);
        CredentialDomain.Placeholder = "Le même";
        Password = Secret("domain.password", "Mot de passe", () => Domain.Password, v => Domain.Password = v);
        UnsecureIssue = Slot("domain.unsecureJoin");
        MachinePassword = Secret("domain.machinePassword", "Mot de passe du compte ordinateur", () => Domain.MachinePassword, v => Domain.MachinePassword = v);
        BlobFile = Bind("domain.offlineBlobFile", new TextFieldViewModel("Fichier de jonction", () => Domain.OfflineBlobFile, SetBlobFile, OnEdited)
        {
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(BrowseBlobFile),
        });
        BlobMethodIssue = Slot("domain.blobMethod");
        RetryCount = Number("domain.retryCount", "Tentatives", () => Domain.RetryCount, v => Domain.RetryCount = v);
        RetryDelay = Number("domain.retryDelaySeconds", "Intervalle (secondes)", () => Domain.RetryDelaySeconds, v => Domain.RetryDelaySeconds = v);
        RebootIssue = Slot("domain.rebootAfterJoin");
        Administrators = new StringListEditorViewModel(() => Domain.LocalAdministrators, OnEdited)
        {
            Header = "Administrateurs du poste",
            EmptyText = "Aucun compte du domaine",
        };
        AdministratorsIssue = Slot(AdministratorsPath);
        OnReload(() =>
        {
            Administrators.Reload();
            RefreshMode();
        });
        RefreshMode();
    }

    public IReadOnlyList<Choice<DomainJoinMode>> Modes => UnattendText.JoinModes;

    public DomainJoinMode Mode
    {
        get => Domain.Mode;
        set
        {
            if (Write(Domain.Mode, value, v => Domain.Mode = v))
            {
                RefreshMode();
            }
        }
    }

    public IssueSlot ModeIssue { get; }

    public TextFieldViewModel Workgroup { get; }

    public TextFieldViewModel DomainName { get; }

    public TextFieldViewModel Unit { get; }

    public TextFieldViewModel Username { get; }

    public TextFieldViewModel CredentialDomain { get; }

    public SecretFieldViewModel Password { get; }

    /// <summary>Jonction à un compte ordinateur créé à l'avance, sans compte de jonction.</summary>
    public bool UnsecureJoin
    {
        get => Domain.UnsecureJoin;
        set
        {
            if (Write(Domain.UnsecureJoin, value, v => Domain.UnsecureJoin = v))
            {
                RefreshMode();
            }
        }
    }

    public IssueSlot UnsecureIssue { get; }

    public SecretFieldViewModel MachinePassword { get; }

    public TextFieldViewModel BlobFile { get; }

    public IReadOnlyList<Choice<OfflineBlobMethod>> BlobMethods => UnattendText.BlobMethods;

    public OfflineBlobMethod BlobMethod
    {
        get => Domain.BlobMethod;
        set
        {
            if (Write(Domain.BlobMethod, value, v => Domain.BlobMethod = v))
            {
                OnPropertyChanged(nameof(NeedsAnswerFile));
            }
        }
    }

    public IssueSlot BlobMethodIssue { get; }

    public TextFieldViewModel RetryCount { get; }

    public TextFieldViewModel RetryDelay { get; }

    public bool RebootAfterJoin
    {
        get => Domain.RebootAfterJoin;
        set => Write(Domain.RebootAfterJoin, value, v => Domain.RebootAfterJoin = v);
    }

    public IssueSlot RebootIssue { get; }

    /// <summary>Ne joint pas le poste sous un nom qui appartient à un autre ordinateur.</summary>
    public bool CheckExistingAccount
    {
        get => Domain.CheckExistingAccount;
        set => Write(Domain.CheckExistingAccount, value, v => Domain.CheckExistingAccount = v);
    }

    /// <summary>Comptes et groupes du domaine ajoutés aux administrateurs du poste.</summary>
    public StringListEditorViewModel Administrators { get; }

    public IssueSlot AdministratorsIssue { get; }

    /// <summary>Jonction par le client FOG, avec des réglages que NTLike donne au serveur.</summary>
    private bool GivesDomainToFog => Mode == DomainJoinMode.FogClient && Session.Preset.Deployment.Fog.Enabled;

    /// <summary>Un domaine est joint avec les réglages du preset ; sans l'intégration FOG, le client FOG n'a que ceux de son serveur.</summary>
    public bool HasDomain => Mode is DomainJoinMode.Unattend or DomainJoinMode.PostSetup or DomainJoinMode.OfflineBlob || GivesDomainToFog;

    /// <summary>Le poste ajoute des comptes du domaine à ses administrateurs.</summary>
    public bool HasAdministrators => HasDomain && Mode != DomainJoinMode.FogClient;

    public bool CanBeUnsecure => Mode == DomainJoinMode.Unattend;

    public bool HasCredentials => Mode == DomainJoinMode.PostSetup || GivesDomainToFog || (Mode == DomainJoinMode.Unattend && !Domain.UnsecureJoin);

    public bool IsOffline => Mode == DomainJoinMode.OfflineBlob;

    /// <summary>La jonction est faite après l'installation, par choix ou faute de connaître le nom plus tôt.</summary>
    public bool IsPostSetup => DomainPlanner.EffectiveJoin(Options, Domain).Mode == DomainJoinMode.PostSetup;

    /// <summary>Le nom du poste a changé : la jonction peut changer de moment.</summary>
    internal void RefreshMoment() => OnPropertyChanged(nameof(IsPostSetup));

    /// <summary>La jonction passe par le fichier de réponses, qui est désactivé.</summary>
    public bool NeedsAnswerFile => !Options.Enabled && (Mode == DomainJoinMode.Unattend || (IsOffline && Domain.BlobMethod == OfflineBlobMethod.Unattend));

    public bool HasComputer => Mode != DomainJoinMode.None;

    public override IReadOnlyList<ValidationIssue> ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        // Une remarque par nom de la liste : la première suffit, le nom est dans l'infobulle.
        var rest = base.ShowIssues(issues);
        if (AdministratorsIssue.Issue is null && rest.FirstOrDefault(IsAdministrator) is { } first)
        {
            AdministratorsIssue.Issue = UnattendText.ToFieldIssue(first);
        }

        return rest.Where(i => !IsAdministrator(i)).ToList();

        static bool IsAdministrator(ValidationIssue issue) => UnattendText.ItemOf(issue.Path, AdministratorsPath) is not null;
    }

    [RelayCommand]
    private void EnableAnswerFile()
    {
        Options.Enabled = true;
        OnPropertyChanged(nameof(NeedsAnswerFile));
        OnEdited();
    }

    private void RefreshMode()
    {
        Workgroup.IsVisible = Mode == DomainJoinMode.Workgroup;
        DomainName.IsVisible = HasDomain;

        // Hors ligne, l'unité se choisit à la création du fichier ; une valeur du preset reste visible, avec sa remarque.
        Unit.IsVisible = Mode is DomainJoinMode.Unattend or DomainJoinMode.PostSetup || GivesDomainToFog || (IsOffline && !string.IsNullOrWhiteSpace(Domain.OrganizationalUnit));
        MachinePassword.IsVisible = CanBeUnsecure && Domain.UnsecureJoin;
        OnPropertyChanged(string.Empty);
    }

    private string? SetBlobFile(string text)
    {
        var path = IntegrationPaths.Clean(text);
        Domain.OfflineBlobFile = path.Length == 0 ? null : path;
        return null;
    }

    private void BrowseBlobFile()
    {
        var paths = IntegrationPaths.FromSession(Session);
        var current = paths.Resolve(Domain.OfflineBlobFile);
        if (_dialogs.OpenFile("Fichier de jonction", "Fichiers de djoin (*.txt)|*.txt|Tous les fichiers (*.*)|*.*", current is null ? paths.PresetDirectory : WinPath.GetDirectoryName(current)) is { Length: > 0 } file)
        {
            BlobFile.Text = paths.MakePortable(file);
        }
    }
}
