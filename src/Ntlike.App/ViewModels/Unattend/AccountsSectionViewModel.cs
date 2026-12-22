using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Onglet « Comptes » : comptes locaux, administrateur intégré et ouverture de session automatique.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.AccountsSectionView</c>.</remarks>
public sealed partial class AccountsSectionViewModel : SectionViewModel
{
    private const string AccountsPath = "unattend.localAccounts";

    private readonly SecretStore _secrets;

    public AccountsSectionViewModel(ProjectSession session, SecretStore secrets, Action changed)
        : base(session, secrets, changed)
    {
        _secrets = secrets;
        AccountsIssue = Slot(AccountsPath);
        AdministratorPassword = Secret("unattend.administratorPassword", "Mot de passe", () => Options.AdministratorPassword, v => Options.AdministratorPassword = v);
        AutoLogonUser = Text("unattend.autoLogon.username", "Compte", () => Options.AutoLogon.Username, v => Options.AutoLogon.Username = v);
        AutoLogonDomain = Text("unattend.autoLogon.domain", "Domaine", () => Options.AutoLogon.Domain, v => Options.AutoLogon.Domain = v);
        AutoLogonDomain.Placeholder = "Compte local";
        AutoLogonCount = Number("unattend.autoLogon.logonCount", "Nombre d'ouvertures", () => Options.AutoLogon.LogonCount, v => Options.AutoLogon.LogonCount = v, 1);
        AutoLogonPassword = Secret("unattend.autoLogon.password", "Mot de passe", () => Options.AutoLogon.Password, v => Options.AutoLogon.Password = v);
        HidePasswordsIssue = Slot("unattend.hidePasswords");
        OnReload(LoadAccounts);
        LoadAccounts();
    }

    public ObservableCollection<LocalAccountViewModel> Accounts { get; } = [];

    public IssueSlot AccountsIssue { get; }

    public bool EnableBuiltInAdministrator
    {
        get => Options.EnableBuiltInAdministrator;
        set => Write(Options.EnableBuiltInAdministrator, value, v => Options.EnableBuiltInAdministrator = v);
    }

    /// <summary>Mot de passe du compte Administrateur intégré, même désactivé (Windows Server le demande).</summary>
    public SecretFieldViewModel AdministratorPassword { get; }

    public bool AutoLogon
    {
        get => Options.AutoLogon.Enabled;
        set => Write(Options.AutoLogon.Enabled, value, v =>
        {
            Options.AutoLogon.Enabled = v;
            RefreshSuggestion();
        });
    }

    public TextFieldViewModel AutoLogonUser { get; }

    public TextFieldViewModel AutoLogonDomain { get; }

    public TextFieldViewModel AutoLogonCount { get; }

    public SecretFieldViewModel AutoLogonPassword { get; }

    public bool HidePasswords
    {
        get => Options.HidePasswords;
        set => Write(Options.HidePasswords, value, v => Options.HidePasswords = v);
    }

    public IssueSlot HidePasswordsIssue { get; }

    public override IReadOnlyList<ValidationIssue> ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        var rest = new List<ValidationIssue>();
        var byAccount = new List<(int Index, string Property, ValidationIssue Issue)>();
        foreach (var issue in base.ShowIssues(issues))
        {
            if (UnattendText.ItemOf(issue.Path, AccountsPath) is { } item)
            {
                byAccount.Add((item.Index, item.Property, issue));
            }
            else
            {
                rest.Add(issue);
            }
        }

        for (var i = 0; i < Accounts.Count; i++)
        {
            Accounts[i].ShowIssues(byAccount.Where(a => a.Index == i).Select(a => (a.Property, a.Issue)).ToList());
        }

        return rest;
    }

    protected override void OnEdited()
    {
        RefreshSuggestion();
        base.OnEdited();
    }

    [RelayCommand]
    private void AddAccount()
    {
        var name = "Utilisateur";
        for (var i = 2; Options.LocalAccounts.Any(a => a?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true); i++)
        {
            name = $"Utilisateur{i}";
        }

        var account = new LocalAccount { Name = name };
        Options.LocalAccounts.Add(account);
        Accounts.Add(Create(account));
        OnEdited();
    }

    [RelayCommand]
    private void RemoveAccount(LocalAccountViewModel? account)
    {
        if (account is not null && Accounts.Remove(account))
        {
            Options.LocalAccounts.Remove(account.Model);
            OnEdited();
        }
    }

    private LocalAccountViewModel Create(LocalAccount account) => new(account, _secrets, OnEdited);

    private void LoadAccounts()
    {
        // Une entrée vide d'un preset écrit à la main n'a rien à montrer ; les positions restent celles du preset.
        Options.LocalAccounts.RemoveAll(a => a is null);
        Accounts.Clear();
        foreach (var account in Options.LocalAccounts)
        {
            Accounts.Add(Create(account));
        }

        RefreshSuggestion();
    }

    /// <summary>Premier compte administrateur, tant qu'aucun compte n'est indiqué.</summary>
    private void RefreshSuggestion() =>
        AutoLogonUser.Suggestion = Options.AutoLogon.Enabled && string.IsNullOrWhiteSpace(Options.AutoLogon.Username)
            ? (Options.LocalAccounts.FirstOrDefault(a => a.IsAdministrator) ?? Options.LocalAccounts.FirstOrDefault())?.Name is { Length: > 0 } name ? name : null
            : null;
}
