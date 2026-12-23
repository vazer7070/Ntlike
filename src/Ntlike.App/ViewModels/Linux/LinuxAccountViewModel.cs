using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Identity;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Compte local créé dans l'image.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxAccountView</c>.</remarks>
public sealed class LinuxAccountViewModel : LinuxElementViewModel<LinuxAccount>
{
    private static readonly IReadOnlyList<InternationalChoice> Shells =
    [
        new("/bin/bash", "Bash"),
        new("/usr/bin/zsh", "Zsh"),
        new("/usr/bin/fish", "Fish"),
        new("/bin/sh", "Interpréteur du système"),
        new("/usr/sbin/nologin", "Aucune ouverture de session"),
    ];

    public LinuxAccountViewModel(LinuxAccount item, AdditionServices services)
        : base(item, services, "linux.identity.accounts", o => o.Identity.Accounts)
    {
        AccountName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "technicien");
        FullName = Field("fullName", "Nom affiché", () => Item.FullName, v => Item.FullName = v);
        Password = Secret("password", "Mot de passe", () => Item.Password, v => Item.Password = v);
        Groups = Words("groups", "Groupes", () => Item.Groups, "docker, lpadmin");
        SshKeys = Lines("sshKeys", "Clés SSH, une par ligne", () => Item.SshKeys, "ssh-ed25519 AAAA… nom@poste");
        Uid = Number("uid", "Numéro", () => Item.Uid, v => Item.Uid = v, "Premier libre");
        Home = Field("home", "Dossier", () => Item.Home, v => Item.Home = v);
        Shell = new SuggestedFieldViewModel(Field("shell", "Interpréteur de commandes", () => Item.Shell, v => Item.Shell = v), Shells, _ => null);
        Update();
    }

    public TextFieldViewModel AccountName { get; }

    public TextFieldViewModel FullName { get; }

    /// <summary>Mot de passe, ou son empreinte ; jamais affiché.</summary>
    public SecretInputViewModel Password { get; }

    public TextFieldViewModel Groups { get; }

    public TextFieldViewModel SshKeys { get; }

    public TextFieldViewModel Uid { get; }

    public TextFieldViewModel Home { get; }

    public SuggestedFieldViewModel Shell { get; }

    public bool Administrator
    {
        get => Item.Administrator;
        set => Set(Item.Administrator, value, v => Item.Administrator = v);
    }

    public bool PasswordlessSudo
    {
        get => Item.PasswordlessSudo;
        set => Set(Item.PasswordlessSudo, value, v => Item.PasswordlessSudo = v);
    }

    public bool ChangePassword
    {
        get => Item.ChangePassword;
        set => Set(Item.ChangePassword, value, v => Item.ChangePassword = v);
    }

    /// <summary>Compte de service.</summary>
    public bool IsSystem
    {
        get => Item.System;
        set => Set(Item.System, value, v => Item.System = v);
    }

    public override string Kind => Item.System ? "Service" : Item.Administrator || Item.PasswordlessSudo ? "Administrateur" : "Utilisateur";

    public override string Extra => string.Join(", ", Item.Groups);

    protected override string? NameText => Item.Name;

    protected override string? SearchText => Item.FullName;

    protected override void Refresh()
    {
        base.Refresh();
        Update();
        OnPropertyChanged(nameof(Administrator));
        OnPropertyChanged(nameof(PasswordlessSudo));
        OnPropertyChanged(nameof(ChangePassword));
        OnPropertyChanged(nameof(IsSystem));
    }

    private void Update()
    {
        Home.Placeholder = "/home/" + (Item.Name.Length == 0 ? "NOM" : Item.Name);
        Shell.Field.Placeholder = Item.System ? "/usr/sbin/nologin" : "/bin/bash";
    }
}
