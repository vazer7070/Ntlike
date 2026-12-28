using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>
/// Création d'un poste, modification d'un poste, ou modification de plusieurs postes à la fois : dans ce dernier cas, un champ vide
/// ne change rien.
/// </summary>
public sealed partial class FogHostFormViewModel : ObservableObject
{
    private readonly FogContext _context;
    private readonly FogHostsViewModel _owner;
    private readonly IReadOnlyList<FogHostRow> _hosts;
    private readonly List<string> _groups = [];
    private readonly List<string> _removedGroups = [];
    private readonly List<string> _snapins = [];
    private readonly List<string> _docks = [];
    private IReadOnlyList<string> _initialGroups = [];
    private IReadOnlyList<string> _initialDocks = [];

    /// <summary>Snapins du poste lus à l'ouverture, avec le texte qui les montre dans le champ.</summary>
    private IReadOnlyList<(FogSnapinLink Link, string Text)> _initialSnapins = [];
    private int? _imageId;

    /// <summary>Valeurs lues à l'ouverture : seules celles qui ont changé sont envoyées. Vides en lot et pour un nouveau poste.</summary>
    private Values _initial = new();

    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>Une adresse par ligne ; la première est la principale.</summary>
    [ObservableProperty]
    private string _macs = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>Jonction au domaine par le client FOG ; null (en lot) = inchangée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDomainVisible))]
    private bool? _joinsDomain;

    [ObservableProperty]
    private string _domain = string.Empty;

    [ObservableProperty]
    private string _organizationalUnit = string.Empty;

    [ObservableProperty]
    private string _domainUser = string.Empty;

    /// <summary>Mot de passe de jonction, gardé en mémoire le temps de l'envoi ; vide = inchangé.</summary>
    [ObservableProperty]
    private string _domainPassword = string.Empty;

    /// <summary>Le poste redémarre ou se renomme sans attendre.</summary>
    [ObservableProperty]
    private bool? _enforce;

    [ObservableProperty]
    private string _productKey = string.Empty;

    internal FogHostFormViewModel(FogContext context, FogHostsViewModel owner, IReadOnlyList<FogHostRow> hosts)
    {
        _context = context;
        _owner = owner;
        _hosts = hosts;
        Operation = context.CreateOperation();
        Operation.RunningChanged += (_, _) => SaveCommand.NotifyCanExecuteChanged();
        Image = new FogIdFieldViewModel(IsBulk ? "Inchangée" : "Aucune", () => _imageId, v => _imageId = v, static () => { });
        Groups = new FogNamesFieldViewModel(() => _groups, static () => { });
        RemovedGroups = new FogNamesFieldViewModel(() => _removedGroups, static () => { });
        Snapins = new FogNamesFieldViewModel(() => _snapins, static () => { });
        Docks = new FogNamesFieldViewModel(() => _docks, static () => { }) { Placeholder = FogRegistrationViewModel.DocksPlaceholder };
        if (IsNew)
        {
            JoinsDomain = false;
        }

        RefreshLists();
    }

    public FogOperation Operation { get; }

    public bool IsNew => _hosts.Count == 0;

    public bool IsBulk => _hosts.Count > 1;

    public bool IsSingle => !IsBulk;

    public string Title => _hosts switch
    {
        [] => "Nouveau poste",
        [var one] => one.Name,
        _ => FinishText.Count(_hosts.Count, "poste"),
    };

    public FogIdFieldViewModel Image { get; }

    /// <summary>Groupes du poste ; en lot, groupes à rejoindre.</summary>
    public FogNamesFieldViewModel Groups { get; }

    /// <summary>Groupes à quitter, en lot.</summary>
    public FogNamesFieldViewModel RemovedGroups { get; }

    /// <summary>Snapins du poste ; en lot, snapins à ajouter.</summary>
    public FogNamesFieldViewModel Snapins { get; }

    /// <summary>Adresses de docks de l'hôte, que FOG ignore pour l'imagerie et pour l'agent ; en lot, adresses ou préfixes à écarter.</summary>
    public FogNamesFieldViewModel Docks { get; }

    /// <summary>Effet d'un champ laissé vide en lot.</summary>
    public string UnchangedText => IsBulk ? "Inchangée" : string.Empty;

    public string? PasswordHint => IsNew ? null : "Vide : inchangé";

    public string GroupsLabel => IsBulk ? "Ajouter aux groupes" : "Groupes";

    public string SnapinsLabel => IsBulk ? "Ajouter les snapins" : "Snapins";

    public bool IsDomainVisible => JoinsDomain == true;

    /// <summary>Le preset décrit une jonction : elle peut être reprise ici.</summary>
    public bool HasPresetDomain => !string.IsNullOrWhiteSpace(_context.Session.Preset.Domain.Domain);

    internal void RefreshLists()
    {
        var lists = _context.Connection.Lists;
        Image.SetItems(lists.Images);
        Groups.SetKnown(lists.Groups.Select(g => g.Name));
        RemovedGroups.SetKnown(lists.Groups.Select(g => g.Name));
        Snapins.SetKnown(lists.Snapins.Select(s => s.Name));
    }

    /// <summary>Lit le poste : la liste de FOG ne donne pas sa jonction au domaine.</summary>
    internal async Task LoadAsync()
    {
        if (_hosts is not [var row])
        {
            return;
        }

        FogHost? host = null;
        IReadOnlyList<FogSnapinLink> links = [];
        IReadOnlyList<string> docks = [];
        await Operation.RunAsync("Lecture du poste", async (_, token) =>
        {
            var client = _context.Connection.Require();
            host = await client.GetHostAsync(row.Id, token) ?? throw new InvalidOperationException("Ce poste n'existe plus dans FOG.");
            links = (await client.ListAllAsync<FogSnapinLink>(FogClasses.SnapinAssociation, new FogQuery().Where("hostID", row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), token))
                .Where(l => l.HostId == row.Id)
                .ToList();

            docks = await FogDocks.ReadIgnoredAsync(client, row.Id, token);

            // Image, groupe ou snapin créé dans l'interface web depuis la connexion.
            var lists = _context.Connection.Lists;
            if ((host.ImageId is { } image and > 0 && lists.Images.All(i => i.Id != image))
                || links.Any(l => l.SnapinId is { } snapin && lists.Snapins.All(s => s.Id != snapin))
                || GroupNames(row).Except(lists.Groups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase).Any())
            {
                await _context.Connection.ReloadListsAsync(token);
            }
        });
        if (host is null)
        {
            return;
        }

        Name = host.Name ?? string.Empty;
        Macs = string.Join(Environment.NewLine, host.Macs is { Count: > 0 } macs ? macs : row.Macs);
        Description = host.Description ?? string.Empty;
        _imageId = host.ImageId is > 0 ? host.ImageId : null;
        JoinsDomain = host.UseAd is "1" or "true" or "True";
        Domain = host.AdDomain ?? string.Empty;
        OrganizationalUnit = host.AdOu ?? string.Empty;
        DomainUser = host.AdUser ?? string.Empty;
        Enforce = host.Enforce;
        _initial = Current();
        _initialGroups = GroupNames(row);
        _groups.AddRange(_initialGroups);

        // Un snapin qui reste inconnu est montré par son numéro : il n'est retiré que si l'utilisateur l'efface.
        var names = _context.Connection.Lists.Snapins.ToDictionary(s => s.Id, s => s.Name);
        _initialSnapins = links.Where(l => l is { Id: not null, SnapinId: not null })
            .Select(l => (l, names.GetValueOrDefault(l.SnapinId!.Value) ?? l.SnapinId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        _snapins.AddRange(_initialSnapins.Select(s => s.Text).Distinct(StringComparer.OrdinalIgnoreCase));
        _initialDocks = docks;
        _docks.AddRange(docks);
        Docks.SetKnown(host.Macs is { Count: > 0 } known ? known : row.Macs);
        Image.Reload();
        Groups.Reload();
        Snapins.Reload();
        Docks.Reload();
    }

    /// <summary>Reprend la jonction au domaine du preset.</summary>
    [RelayCommand]
    private async Task UsePresetDomainAsync()
    {
        var domain = _context.Session.Preset.Domain;
        JoinsDomain = true;
        Domain = domain.Domain?.Trim() ?? string.Empty;
        OrganizationalUnit = domain.OrganizationalUnit?.Trim() ?? string.Empty;
        DomainUser = JoinAccount(domain);
        await Operation.RunAsync("Mot de passe du domaine", (_, _) =>
        {
            DomainPassword = _context.Connection.Secrets.Resolve(domain.Password, "Mot de passe du compte de jonction") ?? string.Empty;
            return Task.CompletedTask;
        });
    }

    private bool CanSave => Operation.IsIdle;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (Image.Error is not null)
        {
            Operation.Clear();
            Operation.Fail(Title, new FogError("Image inconnue de FOG."));
            return;
        }

        var newGroups = Groups.Names.Except(_context.Connection.Lists.Groups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase).Any();
        var done = IsNew
            ? await Operation.RunAsync("Création du poste", (_, token) => CreateAsync(_context.Connection.Require(), token))
            : await _owner.ForEachAsync("Modification", _hosts, UpdateAsync, Operation);
        if (done)
        {
            DomainPassword = string.Empty;
            await _owner.CompleteAsync(newGroups);
        }
    }

    /// <summary>Adresses de docks ajoutées ou retirées depuis l'ouverture.</summary>
    private async Task UpdateDocksAsync(FogApiClient client, int hostId, CancellationToken token)
    {
        if (_docks.FirstOrDefault(d => NetworkAddress.Digits(d) is not { Length: >= NetworkAddress.VendorLength }) is { } invalid)
        {
            throw new ArgumentException($"Adresse de dock invalide : « {invalid} ».");
        }

        if (_docks.Except(_initialDocks, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } added)
        {
            await FogDocks.IgnoreAsync(client, hostId, added, token);
        }

        if (_initialDocks.Except(_docks, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } removed)
        {
            await FogDocks.UseAsync(client, hostId, removed, token);
        }
    }

    private async Task CreateAsync(FogApiClient client, CancellationToken token)
    {
        var created = await client.RegisterHostAsync(
            new FogHostRegistration
            {
                Name = Name.Trim(),
                Macs = MacList(),
                Description = Description.Trim(),
                ImageId = _imageId,
                Enforce = Enforce,
                UseAd = JoinsDomain,
                AdDomain = Domain.Trim(),
                AdOu = OrganizationalUnit.Trim(),
                AdUser = DomainUser.Trim(),
                AdPassword = Typed(DomainPassword),
                ProductKey = Typed(ProductKey),
                Groups = await GroupIdsAsync(client, Groups.Names, token),
                Snapins = SnapinIds(Snapins.Names),
            },
            token);
        if (created.Id is { } id)
        {
            await UpdateDocksAsync(client, id, token);
        }
    }

    private async Task UpdateAsync(FogApiClient client, FogHostRow host, CancellationToken token)
    {
        var values = Current();
        var wantsDomain = JoinsDomain == true;
        var joins = wantsDomain && _initial.JoinsDomain != true;
        var password = wantsDomain ? Typed(DomainPassword) : null;
        var key = Typed(ProductKey);
        if (values != _initial || password is not null || key is not null)
        {
            await client.UpdateHostAsync(
                host.Id,
                new FogHostUpdate
                {
                    Name = IfChanged(values.Name, _initial.Name),
                    Description = IfChanged(values.Description, _initial.Description),
                    Macs = values.Macs == _initial.Macs ? null : MacList(),
                    ImageId = values.ImageId == _initial.ImageId ? null : values.ImageId ?? 0,
                    Enforce = Enforce == _initial.Enforce ? null : Enforce,
                    UseAd = JoinsDomain == _initial.JoinsDomain ? null : JoinsDomain,
                    AdDomain = joins ? values.Domain : wantsDomain ? IfChanged(values.Domain, _initial.Domain) : null,
                    AdOu = joins ? values.OrganizationalUnit : wantsDomain ? IfChanged(values.OrganizationalUnit, _initial.OrganizationalUnit) : null,
                    AdUser = joins ? values.DomainUser : wantsDomain ? IfChanged(values.DomainUser, _initial.DomainUser) : null,
                    AdPassword = password,
                    ProductKey = key,
                },
                token);
        }

        await UpdateDocksAsync(client, host.Id, token);
        foreach (var group in await GroupIdsAsync(client, Groups.Names.Except(_initialGroups, StringComparer.OrdinalIgnoreCase), token))
        {
            await client.AddHostsToGroupAsync(group, [host.Id], token);
        }

        var left = IsBulk ? RemovedGroups.Names : _initialGroups.Except(Groups.Names, StringComparer.OrdinalIgnoreCase);
        foreach (var name in left)
        {
            if (await client.FindGroupByNameAsync(name, token) is { Id: { } id })
            {
                await client.RemoveHostsFromGroupAsync(id, [host.Id], token);
            }
        }

        if (SnapinIds(Snapins.Names.Except(_initialSnapins.Select(s => s.Text), StringComparer.OrdinalIgnoreCase)) is { Count: > 0 } added)
        {
            await client.AddSnapinsToHostsAsync([host.Id], added, token);
        }

        foreach (var (link, _) in _initialSnapins.Where(s => !Snapins.Names.Contains(s.Text, StringComparer.OrdinalIgnoreCase)))
        {
            await client.DeleteAsync(FogClasses.SnapinAssociation, link.Id!.Value, token);
        }
    }

    /// <summary>Identifiants des groupes ; un nom inconnu crée le groupe.</summary>
    private static async Task<IReadOnlyList<int>> GroupIdsAsync(FogApiClient client, IEnumerable<string> names, CancellationToken token)
    {
        var ids = new List<int>();
        foreach (var name in names.ToList())
        {
            var group = await client.FindGroupByNameAsync(name, token) ?? await client.CreateGroupAsync(new FogGroupDefinition { Name = name }, token);
            if (group.Id is { } id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private IReadOnlyList<int> SnapinIds(IEnumerable<string> names)
    {
        var known = _context.Connection.Lists.Snapins;
        return names
            .Select(n => known.FirstOrDefault(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase))?.Id
                ?? throw new ArgumentException($"Le snapin « {n} » n'existe pas dans FOG."))
            .Distinct()
            .ToList();
    }

    private IReadOnlyList<string> MacList()
    {
        var macs = Macs.Split(['\r', '\n', ' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var mac in macs)
        {
            if (!FogMacAddress.TryNormalize(mac, out _))
            {
                throw new ArgumentException($"Adresse MAC invalide : « {mac} ».");
            }
        }

        return macs.Length == 0 ? throw new ArgumentException("Indiquez au moins une adresse MAC.") : macs;
    }

    private static IReadOnlyList<string> GroupNames(FogHostRow row) =>
        row.Groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? IfChanged(string value, string initial) => value == initial ? null : value;

    private Values Current() => new()
    {
        Name = Name.Trim(),
        Macs = Macs.Trim(),
        Description = Description.Trim(),
        ImageId = _imageId,
        JoinsDomain = JoinsDomain,
        Domain = Domain.Trim(),
        OrganizationalUnit = OrganizationalUnit.Trim(),
        DomainUser = DomainUser.Trim(),
        Enforce = Enforce,
    };

    private static SecretValue? Typed(string text) => string.IsNullOrWhiteSpace(text) ? null : SecretValue.FromPlain(text);

    private static string JoinAccount(DomainJoinOptions domain)
    {
        var user = domain.Username?.Trim() ?? string.Empty;
        var realm = domain.CredentialDomain?.Trim();
        return user.Length == 0 || string.IsNullOrEmpty(realm) || user.Contains('\\', StringComparison.Ordinal) || user.Contains('@', StringComparison.Ordinal)
            || string.Equals(realm, domain.Domain?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? user
            : realm + "\\" + user;
    }

    /// <summary>Valeurs du poste montrées dans le formulaire.</summary>
    private sealed record Values
    {
        public string Name { get; init; } = string.Empty;

        public string Macs { get; init; } = string.Empty;

        public string Description { get; init; } = string.Empty;

        public int? ImageId { get; init; }

        public bool? JoinsDomain { get; init; }

        public string Domain { get; init; } = string.Empty;

        public string OrganizationalUnit { get; init; } = string.Empty;

        public string DomainUser { get; init; } = string.Empty;

        public bool? Enforce { get; init; }
    }

    /// <summary>Snapin associé à un poste.</summary>
    internal sealed class FogSnapinLink : FogEntity
    {
        [System.Text.Json.Serialization.JsonPropertyName("hostID")]
        public int? HostId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("snapinID")]
        public int? SnapinId { get; set; }
    }
}
