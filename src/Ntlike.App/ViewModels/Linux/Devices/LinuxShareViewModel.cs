using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Devices;

/// <summary>Partage réseau (<c>linux.shares</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Devices.LinuxShareView</c>.</remarks>
public sealed class LinuxShareViewModel : LinuxRowViewModel<LinuxShareOptions>
{
    private const string AccountExample = @"EXEMPLE\partages";

    public LinuxShareViewModel(LinuxShareOptions item, AdditionServices services)
        : base(item, services, "linux.shares")
    {
        Source = Field("source", "Partage", () => Item.Source, v => Item.Source = v ?? string.Empty, "//serveur/partage", toolTip: "//serveur/partage (SMB), serveur:/chemin (NFS) ou autre adresse pour un signet");
        Folder = Field("folder", "Dossier", () => Item.Folder, v => Item.Folder = v, "/mnt/partage");
        ShareName = Field("name", "Nom affiché", () => Item.Name, v => Item.Name = v);
        Account = Field("account", "Compte", () => Item.Account, v => Item.Account = v, AccountExample);
        Password = Secret("password", "Mot de passe", () => Item.Password, v => Item.Password = v);
        Version = new RowSuggestion(Field("version", "Version du protocole", () => Item.Version, v => Item.Version = v, "La plus récente"));
        Group = new RowSuggestion(Field("group", "Groupe qui a accès au dossier", () => Item.Group, v => Item.Group = v, "Tous les utilisateurs"));
        Options = Field("options", "Autres options de montage", () => Item.Options, v => Item.Options = v, "soft,timeo=100");
        OpeningIssue = Slot("opening");
        SignInIssue = Slot("signIn");
        Update();
    }

    /// <summary>Cas courants.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        new(() => new LinuxShareOptions { Source = "//", SignIn = LinuxShareSignIn.Account }, "SMB, compte commun"),
        new(() => new LinuxShareOptions { Source = "//", SignIn = LinuxShareSignIn.Kerberos }, "SMB, compte du domaine de chacun"),
        new(() => new LinuxShareOptions { Source = "smb://", Opening = LinuxShareOpening.Bookmark }, "SMB, signet de chacun"),
        new(() => new LinuxShareOptions { Source = "nfs://" }, "NFS"),
        new(() => new LinuxShareOptions { Source = "nfs://", SignIn = LinuxShareSignIn.Kerberos }, "NFS, Kerberos"),
    ];

    public IReadOnlyList<Choice<LinuxShareOpening>> Openings { get; } = Choices.ForEnum<LinuxShareOpening>(o => o == LinuxShareOpening.Bookmark ? "Signet du gestionnaire de fichiers" : "Dossier du système");

    public IReadOnlyList<Choice<LinuxShareSignIn>> SignIns { get; } = Choices.ForEnum<LinuxShareSignIn>(s => s switch
    {
        LinuxShareSignIn.Account => "Compte commun",
        LinuxShareSignIn.Kerberos => "Ticket Kerberos de l'utilisateur",
        _ => "Aucune",
    });

    public override string Kind => IsBookmark ? "Signet" : Parsed is { } source ? LinuxShareMount.Folder(Item, source) : Item.Folder ?? string.Empty;

    public override string Extra => string.Join(", ", new[]
    {
        Parsed?.Kind switch { LinuxShareKind.Smb => "SMB", LinuxShareKind.Nfs => "NFS", _ => null },
        IsBookmark ? null : Item.SignIn switch { LinuxShareSignIn.Account => Item.Account, LinuxShareSignIn.Kerberos => "Kerberos", _ => null },
    }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public TextFieldViewModel Source { get; }

    public LinuxShareOpening Opening
    {
        get => Item.Opening;
        set => Set(Item.Opening, value, v => Item.Opening = v);
    }

    /// <summary>Un signet n'a ni dossier, ni compte, ni options : seul ce qui est déjà rempli reste visible.</summary>
    public bool IsMounted => !IsBookmark;

    public TextFieldViewModel Folder { get; }

    public TextFieldViewModel ShareName { get; }

    public bool HasSignIn => !IsBookmark || Item.SignIn != LinuxShareSignIn.None;

    public LinuxShareSignIn SignIn
    {
        get => Item.SignIn;
        set => Set(Item.SignIn, value, v => Item.SignIn = v);
    }

    public TextFieldViewModel Account { get; }

    public SecretInputViewModel Password { get; }

    public RowSuggestion Version { get; }

    public bool HasVersion => !IsBookmark || Item.Version is not null;

    public RowSuggestion Group { get; }

    public bool HasGroup => (!IsBookmark && Item.SignIn != LinuxShareSignIn.Kerberos && Parsed?.Kind != LinuxShareKind.Nfs) || Item.Group is not null;

    public TextFieldViewModel Options { get; }

    public bool ReadOnly
    {
        get => Item.ReadOnly;
        set => Set(Item.ReadOnly, value, v => Item.ReadOnly = v);
    }

    public bool OnDemand
    {
        get => Item.OnDemand;
        set => Set(Item.OnDemand, value, v => Item.OnDemand = v);
    }

    public IssueSlot OpeningIssue { get; }

    public IssueSlot SignInIssue { get; }

    protected override string? NameText => Item.Source;

    protected override string? SearchText => string.Join(' ', Item.Name, Item.Folder);

    private bool IsBookmark => Item.Opening == LinuxShareOpening.Bookmark;

    private LinuxShareSource? Parsed => LinuxShareSource.Parse(Item.Source);

    /// <summary>Le partage à sa place dans la liste : son dossier, le ticket et le signet dépendent du reste du preset.</summary>
    internal override AdditionQuery CreateQuery()
    {
        var linux = Services.Session.Preset.Linux;
        var query = base.CreateQuery();
        var index = linux.Shares.IndexOf(Item);
        if (index < 0)
        {
            return query;
        }

        var options = query.Sections.Linux;
        options.Shares = [.. linux.Shares.Select(NtlikeJson.Clone)];
        options.Domain.Enabled = linux.Domain.HasKerberos;
        options.Desktop.Environment = linux.Desktop.Environment;
        return query with { ItemPath = FormattableString.Invariant($"linux.shares[{index}]") };
    }

    protected override void Put(LinuxOptions options, LinuxShareOptions item) => options.Shares.Add(item);

    protected override void OnEdited()
    {
        Update();
        foreach (var property in new[] { nameof(Opening), nameof(IsMounted), nameof(HasSignIn), nameof(SignIn), nameof(HasVersion), nameof(HasGroup) })
        {
            OnPropertyChanged(property);
        }

        base.OnEdited();
    }

    /// <summary>Les groupes du preset ont pu changer depuis une autre page.</summary>
    protected override void Refresh()
    {
        var groups = Services.Session.Preset.Linux.Identity.Groups.Select(g => g.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).Select(n => new Choice<string>(n, n)).ToList();
        if (!groups.SequenceEqual(Group.Choices))
        {
            Group.Choices = groups;
        }

        base.Refresh();
    }

    private void Update()
    {
        var source = Parsed;
        Folder.Placeholder = source is null ? "/mnt/partage" : LinuxShareMount.Folder(new LinuxShareOptions(), source);
        ShareName.Placeholder = source?.Name;
        Folder.IsVisible = !IsBookmark || Item.Folder is not null;
        Options.IsVisible = !IsBookmark || Item.Options is not null;
        var hasAccount = !IsBookmark && (source is null ? Item.SignIn : LinuxShareMount.SignIn(Item, source)) == LinuxShareSignIn.Account;
        Account.IsVisible = hasAccount || Item.Account is not null;
        Account.Placeholder = source?.User ?? AccountExample;
        Password.IsVisible = hasAccount || Item.Password is not null;
        Version.Choices = source?.Kind == LinuxShareKind.Nfs ? NfsVersions : SmbVersions;
    }

    private static IReadOnlyList<Choice<string>> SmbVersions { get; } =
    [
        new("3.1.1", "3.1.1", "Windows 10, Server 2016"), new("3.0", "3.0", "Windows 8, Server 2012"), new("2.1", "2.1", "Windows 7, Server 2008 R2"), new("1.0", "1.0", "Anciens NAS"),
    ];

    private static IReadOnlyList<Choice<string>> NfsVersions { get; } = [new("4.2", "4.2"), new("4.1", "4.1"), new("4", "4"), new("3", "3")];
}
