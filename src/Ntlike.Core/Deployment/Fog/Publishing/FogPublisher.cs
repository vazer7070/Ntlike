using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>
/// Publie un preset sur le serveur FOG : image, snapins, groupes, Active Directory, WinPE, inscription des postes et menu PXE.
/// Chaque objet est retrouvé par son nom ; seules les différences sont écrites et rien n'est supprimé. Une publication
/// interrompue reprend en la relançant.
/// </summary>
public sealed partial class FogPublisher : IDisposable
{
    private readonly FogApiClient _client;
    private readonly Preset _preset;
    private readonly FogPublishInputs _inputs;
    private readonly ISecretResolver _secrets;
    private readonly Func<CancellationToken, Task<FogWebSession?>> _signIn;
    private readonly Func<CancellationToken, Task<IFogServerShell?>> _openShell;
    private FogWebSession? _session;

    /// <param name="client">Client de l'API ; reste à l'appelant.</param>
    /// <param name="preset">Preset à publier.</param>
    /// <param name="inputs">Fichiers et version de Windows.</param>
    /// <param name="secrets">Résolution des secrets, au moment de les envoyer.</param>
    /// <param name="signIn">Ouvre la session de l'interface web quand elle est nécessaire ; null ou résultat null = sans compte.</param>
    /// <param name="openShell">Ouvre l'accès SSH au serveur quand il est nécessaire ; null ou résultat null = sans accès.</param>
    public FogPublisher(
        FogApiClient client,
        Preset preset,
        FogPublishInputs? inputs = null,
        ISecretResolver? secrets = null,
        Func<CancellationToken, Task<FogWebSession?>>? signIn = null,
        Func<CancellationToken, Task<IFogServerShell?>>? openShell = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _preset = preset ?? throw new ArgumentNullException(nameof(preset));
        _inputs = inputs ?? new FogPublishInputs();
        _secrets = secrets ?? SecretResolver.Basic;
        _signIn = signIn ?? (_ => Task.FromResult<FogWebSession?>(null));
        _openShell = openShell ?? (_ => Task.FromResult<IFogServerShell?>(null));
    }

    /// <summary>Compare le preset et le serveur, sans rien écrire.</summary>
    public Task<FogPublishReport> PreviewAsync(IProgress<FogPublishProgress>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(apply: false, progress, cancellationToken);

    /// <summary>
    /// Publie. L'échec d'un élément n'arrête pas les suivants (<see cref="FogPublishReport.HasFailures"/>) ; la perte de la
    /// connexion ou l'annulation arrête tout.
    /// </summary>
    /// <exception cref="FogConnectionException">Serveur injoignable.</exception>
    public Task<FogPublishReport> PublishAsync(IProgress<FogPublishProgress>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(apply: true, progress, cancellationToken);

    /// <summary>Ferme la session de l'interface web et l'accès SSH.</summary>
    public void Dispose()
    {
        _session?.Dispose();
        _shell?.Dispose();
    }

    /// <summary>Compte de jonction au domaine, sous la forme attendue par le client FOG.</summary>
    internal static string? JoinUser(DomainJoinOptions domain)
    {
        var user = domain.Username?.Trim();
        var credentialDomain = domain.CredentialDomain?.Trim();
        return string.IsNullOrEmpty(user) || user.Contains('\\', StringComparison.Ordinal) || user.Contains('@', StringComparison.Ordinal)
            || string.IsNullOrEmpty(credentialDomain) || string.Equals(credentialDomain, domain.Domain?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? user
            : credentialDomain + "\\" + user;
    }

    /// <summary>Nom de l'entrée de menu qui démarre l'inscription rapide.</summary>
    internal static string QuickRegistrationEntryName(FogRegistrationOptions registration) => "ntlike.reg." + registration.Slug.Trim();

    /// <summary>Entrée « Quick Registration » livrée avec FOG : elle suit les réglages généraux, donc le preset sans numéro.</summary>
    internal const string BuiltInQuickRegistrationEntry = "fog.reg";

    /// <summary>Conséquence d'une inscription par défaut avec déploiement immédiat.</summary>
    internal const string WipesUnknownHosts = "Tout poste inconnu qui démarre par le réseau sera effacé et installé sans question.";

    /// <summary>Nom de l'entrée que FOG crée pour le profil d'inscription.</summary>
    private static string ProfileEntryName(FogRegistrationOptions registration) => "fog.reg." + registration.Slug.Trim();

    /// <summary>Nom de l'entrée PXE créée pour le mode d'inscription du preset.</summary>
    internal static string RegistrationEntryName(FogRegistrationOptions registration) =>
        UsesProfile(registration) ? ProfileEntryName(registration) : QuickRegistrationEntryName(registration);

    /// <summary>Entrée du même identifiant dans l'autre mode, laissée par un ancien modèle de nom.</summary>
    private static string FormerRegistrationEntryName(FogRegistrationOptions registration) =>
        UsesProfile(registration) ? QuickRegistrationEntryName(registration) : ProfileEntryName(registration);

    /// <summary>Un modèle numéroté passe par un profil d'inscription ; les autres, par l'inscription rapide de FOG.</summary>
    internal static bool UsesProfile(FogRegistrationOptions registration) => registration.NameMask.Contains('*', StringComparison.Ordinal);

    private string? SecretArguments(FogSnapinPackage package) =>
        package.SecretPurpose is { } purpose ? _secrets.Resolve(package.SecretArguments, purpose) ?? string.Empty : null;

    private FogSnapinSources Sources(FogSnapinPackage package) => new(
        package.Source,
        package.Download is { } download ? _inputs.Expand(download.Directory) : null,
        _inputs.SnapinsDirectory is { } directory ? Path.Combine(directory, package.ZipFileName) : null);

    private async Task<FogPublishReport> RunAsync(bool apply, IProgress<FogPublishProgress>? progress, CancellationToken cancellationToken)
    {
        var run = new Run(this, apply, progress, cancellationToken);
        return await run.ExecuteAsync().ConfigureAwait(false);
    }

    /// <summary>Élément en cours de comparaison.</summary>
    private sealed class Draft(FogPublishKind kind, string name)
    {
        public FogPublishKind Kind { get; } = kind;

        public string Name { get; } = name;

        public int? Id { get; set; }

        public bool Created { get; set; }

        public bool Skipped { get; set; }

        public string? Error { get; set; }

        public List<FogPublishChange> Changes { get; } = [];

        public List<string> Notes { get; } = [];

        public List<string> Warnings { get; } = [];

        /// <summary>Compare une valeur ; vrai si elle est à écrire.</summary>
        public bool Compare(string label, string? before, string? after)
        {
            if (string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal))
            {
                return false;
            }

            Changes.Add(new FogPublishChange(label, before, after));
            return true;
        }

        public bool Compare(string label, int? before, int? after) =>
            Compare(label, before?.ToString(CultureInfo.InvariantCulture), after?.ToString(CultureInfo.InvariantCulture));

        public FogPublishItem Finish(bool preview) => new()
        {
            Kind = Kind,
            Name = Name,
            Id = Id,
            IsPreview = preview,
            Error = Error,
            Changes = Changes,
            Notes = Notes,
            Warnings = Warnings,
            Outcome = Error is not null ? FogPublishOutcome.Failed
                : Skipped ? FogPublishOutcome.Skipped
                : Created ? FogPublishOutcome.Created
                : Changes.Count > 0 ? FogPublishOutcome.Updated
                : FogPublishOutcome.Unchanged,
        };
    }

    private sealed partial class Run(FogPublisher owner, bool apply, IProgress<FogPublishProgress>? progress, CancellationToken cancellationToken)
    {
        private readonly List<FogPublishItem> _items = [];
        private readonly Dictionary<string, int> _groups = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Name, int? Id)> _snapins = [];
        private string? _imageName;
        private int? _imageId;
        private bool _imageExpected;
        private IReadOnlyDictionary<string, FogSetting>? _settings;

        /// <summary>Valeur qu'avaient les réglages changés par cette publication.</summary>
        private readonly Dictionary<string, string> _formerSettings = new(StringComparer.Ordinal);

        private bool _signedIn;
        private double _done;
        private double _total;
        private string? _current;

        private FogApiClient Client => owner._client;

        private Preset Preset => owner._preset;

        private FogOptions Fog => owner._preset.Deployment.Fog;

        public async Task<FogPublishReport> ExecuteAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            _imageName = owner._inputs.ImageDefinition(Preset).Name;
            if (Fog.Registration is { Enabled: true } registration
                && (registration.NextNumber < 0 ? "Premier numéro négatif." : FogRegistrationPlugin.MaskError(registration)) is { } problem)
            {
                // Une inscription impossible se voit avant la première écriture : rien n'est publié à moitié.
                _total = 1;
                await ElementAsync(FogPublishKind.Registration, registration.Slug.Trim(), _ => throw new InvalidOperationException(problem)).ConfigureAwait(false);
                return new FogPublishReport(!apply, _items);
            }

            var refused = new List<(string Name, string Reason)>();
            var packages = FogSnapinPackage.Published(owner._inputs.CreateContext(Preset), owner._inputs.Expand, (name, issues) => refused.Add((name, Reason(issues))));
            var managedGroups = Names(Fog.Publish.Groups);
            var otherGroups = Fog.Registration.Enabled
                ? Names(Fog.Registration.Groups).Where(g => !managedGroups.Contains(g, StringComparer.OrdinalIgnoreCase)).ToList()
                : [];

            var work = new List<(FogPublishKind Kind, string Name, Func<Draft, Task> Do)>();
            if (Fog.Publish.CreateImage)
            {
                work.Add((FogPublishKind.Image, _imageName!, ImageAsync));
            }
            else if (managedGroups.Count > 0 || Fog.Registration.Enabled)
            {
                var existing = await Client.FindImageByNameAsync(_imageName!, cancellationToken).ConfigureAwait(false);
                _imageId = existing?.Id is > 0 ? existing.Id : null;
                _imageExpected = _imageId is null && BeforeBuild && owner._inputs.ImageComesBefore;
                if (existing is null && (owner._inputs.CaptureFollows ?? FogCapturePlanner.FillsPublishedImage(Preset)))
                {
                    // Sans la définition, l'inscription et les groupes n'auraient pas d'image à désigner.
                    work.Add((FogPublishKind.Image, _imageName!, async d =>
                    {
                        d.Notes.Add("nécessaire à la capture qui suit");
                        await ImageAsync(d).ConfigureAwait(false);
                    }));
                }
            }

            work.AddRange(packages.Select(p => (FogPublishKind.Snapin, p.Name, (Func<Draft, Task>)(d => SnapinAsync(d, p)))));
            work.AddRange(refused.Select(s => (FogPublishKind.Snapin, s.Name, (Func<Draft, Task>)(d => Refuse(d, s.Reason)))));
            work.AddRange(managedGroups.Select(g => (FogPublishKind.Group, g, (Func<Draft, Task>)(d => GroupAsync(d, managed: true)))));
            work.AddRange(otherGroups.Select(g => (FogPublishKind.Group, g, (Func<Draft, Task>)(d => GroupAsync(d, managed: false)))));
            if (Fog.Publish.ActiveDirectoryDefaults)
            {
                work.Add((FogPublishKind.ActiveDirectory, string.Empty, ActiveDirectoryAsync));
            }

            if (LinuxNetworkEntry() is { } entry)
            {
                work.Add((FogPublishKind.MenuEntry, entry.Name, async d => await EntryAsync(d, entry).ConfigureAwait(false)));
            }
            else if (Fog.Publish.UploadWinPE && Preset.System == PresetSystem.Windows)
            {
                AddWinPE(work);
            }

            // Quand le nom, le domaine ou le disque des postes dépendent de l'extension, rien n'est publié sans elle.
            var isPluginNeeded = FogRegistrationPlugin.IsNeeded(Preset);
            if (FogRegistrationPlugin.IsRequested(Preset))
            {
                work.Insert(isPluginNeeded ? 0 : work.Count, (FogPublishKind.Plugin, string.Empty, PluginAsync));
            }
            else if (await MayRetirePluginAsync().ConfigureAwait(false))
            {
                work.Add((FogPublishKind.Plugin, string.Empty, RetirePluginAsync));
            }

            if (Fog.Registration.Enabled)
            {
                work.Add((FogPublishKind.Registration, Fog.Registration.Slug.Trim(), async d =>
                {
                    await (UsesProfile(Fog.Registration) ? ProfileAsync(d) : QuickRegistrationAsync(d)).ConfigureAwait(false);
                    await SmbiosIdentityAsync(d).ConfigureAwait(false);
                    if (!Fog.Menu.Enabled)
                    {
                        await WarnDefaultRegistrationAsync(d).ConfigureAwait(false);
                    }

                    AddPresetWarnings(d, "deployment.fog.registration.");
                }));
            }

            if (Fog.Menu.Enabled)
            {
                work.Add((FogPublishKind.MenuSettings, string.Empty, async d =>
                {
                    await MenuAsync(d).ConfigureAwait(false);
                    await WarnDefaultRegistrationAsync(d).ConfigureAwait(false);
                    AddPresetWarnings(d, "deployment.fog.menu.");
                }));
            }

            _total = work.Count;
            foreach (var (kind, name, act) in work)
            {
                await ElementAsync(kind, name, act).ConfigureAwait(false);
                if (isPluginNeeded && _items is [{ Kind: FogPublishKind.Plugin, Outcome: FogPublishOutcome.Failed }])
                {
                    break;
                }
            }

            return new FogPublishReport(!apply, _items);
        }

        private async Task ElementAsync(FogPublishKind kind, string name, Func<Draft, Task> act)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var draft = new Draft(kind, name);
            _current = draft.Finish(!apply).Title;
            Report(0);
            try
            {
                await act(draft).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FogApiException or FogPreconditionException or FogCertificateException or SecretResolutionException
                or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException
                or FogServerShellException)
            {
                draft.Error = ex.Message;
                if (kind == FogPublishKind.Registration || (kind == FogPublishKind.Plugin && FogRegistrationPlugin.IsNeeded(Preset)))
                {
                    await WarnStillDeployedAsync(draft).ConfigureAwait(false);
                }
            }

            var item = draft.Finish(!apply);
            _items.Add(item);
            _done++;
            _current = null;
            progress?.Report(new FogPublishProgress(100 * _done / _total, null, item));
        }

        /// <summary>Raison d'un refus, sans le nom du logiciel : le titre de l'élément le donne déjà.</summary>
        private static string Reason(IReadOnlyList<ValidationIssue> issues)
        {
            var message = issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error)?.Message ?? "logiciel inutilisable";
            var end = message.IndexOf("» : ", StringComparison.Ordinal);
            return end < 0 ? message : message[(end + 4)..];
        }

        private static Task Refuse(Draft draft, string reason)
        {
            draft.Skipped = true;
            draft.Warnings.Add(reason);
            return Task.CompletedTask;
        }

        /// <summary>Contrôle fait avant la construction : les fichiers qu'elle produira manquent encore.</summary>
        public bool BeforeBuild { get; init; }

        /// <summary>Droits de l'API nécessaires pour écrire les différences trouvées, dans l'ordre des écritures.</summary>
        public List<(string Class, FogRight Right)> Rights { get; } = [];

        private void Needs(string fogClass, FogRight right)
        {
            if (!Rights.Contains((fogClass, right)))
            {
                Rights.Add((fogClass, right));
            }
        }

        /// <summary>Avancement à l'intérieur de l'élément en cours, de 0 à 1.</summary>
        private void Report(double fraction) =>
            progress?.Report(new FogPublishProgress(100 * (_done + Math.Clamp(fraction, 0, 1)) / _total, _current, null));

        private static List<string> Names(IEnumerable<string>? names) =>
            (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Session de l'interface web, ouverte à la première demande ; null sans compte.</summary>
        private async Task<FogWebSession?> SessionAsync()
        {
            if (!_signedIn)
            {
                owner._session ??= await owner._signIn(cancellationToken).ConfigureAwait(false);
                _signedIn = true;
            }

            return owner._session;
        }

        // ----- Image -----

        private async Task ImageAsync(Draft draft)
        {
            var definition = owner._inputs.ImageDefinition(Preset);
            var existing = await Client.FindImageByNameAsync(definition.Name!, cancellationToken).ConfigureAwait(false);
            if (existing?.Id is not { } id)
            {
                Needs(FogClasses.Image, FogRight.Create);
                if (Fog.StorageGroupId is not null)
                {
                    Needs(FogClasses.Image, FogRight.Edit);
                }

                if (!owner._inputs.KnowsOs(Preset))
                {
                    draft.Notes.Add("système supposé : " + SystemName(definition.OsId));
                }

                draft.Created = true;
                if (definition.ValidateForCreate() is { Count: > 0 } errors)
                {
                    throw new ArgumentException(string.Join(" ", errors));
                }

                if (!apply)
                {
                    _imageExpected = true;
                    return;
                }

                var created = await Client.CreateImageAsync(definition, cancellationToken).ConfigureAwait(false);
                if (created.Id is not > 0)
                {
                    throw new InvalidOperationException("FOG n'a pas renvoyé d'identifiant d'image valide.");
                }

                draft.Id = created.Id;
                if (Fog.StorageGroupId is { } storageGroup)
                {
                    // FOG met une nouvelle image dans son premier groupe, où la capture irait. Encore vide, elle peut en changer.
                    await FogImageDestination.AttachAsync(Client, created.Id.Value, storageGroup, cancellationToken).ConfigureAwait(false);
                }

                _imageId = created.Id;
                return;
            }

            if (id <= 0)
            {
                throw new InvalidOperationException("L'identifiant de l'image FOG est invalide.");
            }

            draft.Id = id;

            // Une valeur laissée au choix de NTLike ne sert qu'à la création : le serveur garde ses propres réglages.
            var groups = Fog.StorageGroupId is { } group && !await HasStorageGroupAsync(id, group).ConfigureAwait(false) ? new[] { group } : null;
            var isDirect = FogDirectImagePlanner.IsRequested(Preset) && FogDirectImagePlanner.Method(Preset) == FogCaptureMethod.Direct;
            var changes = new FogImageDefinition
            {
                OsId = owner._inputs.KnowsOs(Preset) && existing.OsId != definition.OsId ? definition.OsId : null,
                ImageTypeId = !isDirect && Fog.ImageTypeId is { } type && existing.ImageTypeId != type ? type : null,
                ImagePartitionTypeId = !isDirect && Fog.PartitionTypeId is { } partition && existing.ImagePartitionTypeId != partition ? partition : null,
                Compress = Fog.ImageCompression is { } compression && existing.Compress != compression ? compression : null,
                Path = !string.IsNullOrWhiteSpace(Fog.ImagePath) && existing.Path != definition.Path ? definition.Path : null,
            };
            if (changes.OsId is not null)
            {
                draft.Compare("système", SystemName(existing.OsId), SystemName(changes.OsId));
            }

            if (changes.ImageTypeId is not null)
            {
                draft.Compare("type", existing.ImageTypeId, changes.ImageTypeId);
            }

            if (changes.ImagePartitionTypeId is not null)
            {
                draft.Compare("partitions", existing.ImagePartitionTypeId, changes.ImagePartitionTypeId);
            }

            if (changes.Compress is not null)
            {
                draft.Compare("compression", existing.Compress, changes.Compress);
            }

            if (changes.Path is not null)
            {
                draft.Compare("dossier", existing.Path, changes.Path);
                draft.Warnings.Add($"Le dossier de l'image change : une image déjà capturée reste dans « {existing.Path} ».");
            }

            if (existing.IsEnabled == false)
            {
                draft.Notes.Add("désactivée sur le serveur");
            }

            if (draft.Changes.Count > 0 || groups is not null)
            {
                Needs(FogClasses.Image, FogRight.Edit);
            }

            if (apply && draft.Changes.Count > 0)
            {
                await Client.UpdateImageAsync(id, changes, cancellationToken).ConfigureAwait(false);
            }

            if (groups is not null)
            {
                draft.Changes.Add(new FogPublishChange("groupe de stockage", null, "n° " + groups[0].ToString(CultureInfo.InvariantCulture)));
                if (apply)
                {
                    await Client.JoinAsync(FogClasses.Image, [id], new JsonObject { ["storagegroups"] = new JsonArray(groups[0]) }, cancellationToken).ConfigureAwait(false);
                }
            }

            // Une mise à jour refusée ne doit pas fournir une ancienne image aux groupes ou à l'inscription.
            _imageId = id;
        }

        private async Task<bool> HasStorageGroupAsync(int imageId, int storageGroupId)
        {
            var rows = await Client.ListAllAsync<FogStorageAssociation>(
                FogClasses.ImageAssociation,
                new FogQuery().Where("imageID", imageId.ToString(CultureInfo.InvariantCulture)),
                cancellationToken).ConfigureAwait(false);
            return rows.Any(r => r.ImageId == imageId && r.StorageGroupId == storageGroupId);
        }

        private static string SystemName(int? osId) => osId switch
        {
            FogOperatingSystems.Windows10 => "Windows 10",
            FogOperatingSystems.Windows11 => "Windows 11",
            FogOperatingSystems.WindowsServer => "Windows Server",
            FogOperatingSystems.Linux => "Linux",
            null => string.Empty,
            _ => "n° " + osId.Value.ToString(CultureInfo.InvariantCulture),
        };

        // ----- Snapins -----

        private async Task SnapinAsync(Draft draft, FogSnapinPackage package)
        {
            using var content = BeforeBuild ? null : FogSnapinContent.Find(package, owner.SecretArguments(package), owner.Sources(package) with { ChecksContent = apply }, cancellationToken);
            if (content is { IsMissingInstaller: true })
            {
                draft.Warnings.Add("installateur non récupéré, le poste le téléchargera");
            }

            var existing = await Client.FindSnapinByNameAsync(package.Name, cancellationToken).ConfigureAwait(false);
            if (existing?.Id is not { } id)
            {
                draft.Created = true;
                Needs(FogClasses.Snapin, FogRight.Create);
                if (content is null && !BeforeBuild)
                {
                    throw new FileNotFoundException($"fichier introuvable : {package.Source}");
                }

                if (apply)
                {
                    var stream = await content!.OpenPackageAsync(cancellationToken).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                    {
                        var upload = package.ToUpload(FogSnapinPlanner.GeneratedDescription(Preset), Fog.StorageGroupId);
                        draft.Id = (await Client.UploadSnapinAsync(upload, stream, content.FileName, cancellationToken).ConfigureAwait(false)).Id;
                    }
                }

                JoinGroups(draft.Id);
                return;
            }

            draft.Id = id;
            JoinGroups(id);
            var wanted = package.ToUpload();
            var runWith = draft.Compare("programme", existing.RunWith, wanted.RunWith);
            var runWithArgs = draft.Compare("arguments", existing.RunWithArgs, wanted.RunWithArgs);
            var timeout = draft.Compare("délai (s)", existing.Timeout ?? 0, wanted.TimeoutSeconds);
            var system = draft.Compare("système", existing.Os, wanted.OperatingSystem);
            var codes = NormalizeCodes(existing.ReturnCodes) != NormalizeCodes(wanted.ReturnCodes);
            if (codes)
            {
                draft.Changes.Add(new FogPublishChange("codes de retour", OneLine(existing.ReturnCodes), OneLine(wanted.ReturnCodes)));
            }

            var restart = draft.Compare("redémarrage", IsSet(existing.Reboot) ? "oui" : "non", package.RestartsComputer ? "oui" : "non");
            var pack = existing.PackType is not 1;
            if (pack)
            {
                draft.Changes.Add(new FogPublishChange("type", "fichier", "paquet"));
            }

            if (existing.IsEnabled == false)
            {
                draft.Notes.Add("désactivé sur le serveur");
            }

            string? hash = null;
            long? size = null;
            if (content is null)
            {
                draft.Notes.Add("fichier absent de cet ordinateur, non comparé");
            }
            else if (existing.File != content.FileName
                && !string.Equals(existing.Hash, await content.PackageHashAsync(cancellationToken).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase))
            {
                draft.Compare("fichier", existing.File, content.FileName);
                if (apply)
                {
                    // Le fichier est envoyé sous un nouveau nom, puis désigné : les postes n'en voient jamais un incomplet.
                    var stream = await content.OpenPackageAsync(cancellationToken).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                    {
                        hash = await FogSnapinContent.HashAsync(stream, cancellationToken).ConfigureAwait(false);
                        size = stream.Length;
                        await Client.UploadSnapinFileAsync(await SnapinStorageGroupAsync(id).ConfigureAwait(false), stream, content.FileName, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (draft.Changes.Count > 0)
            {
                Needs(FogClasses.Snapin, FogRight.Edit);
            }

            if (apply && draft.Changes.Count > 0)
            {
                await Client.UpdateSnapinAsync(
                    id,
                    new FogSnapinUpdate
                    {
                        RunWith = runWith ? wanted.RunWith : null,
                        RunWithArgs = runWithArgs ? wanted.RunWithArgs : null,
                        TimeoutSeconds = timeout ? wanted.TimeoutSeconds : null,
                        OperatingSystem = system ? wanted.OperatingSystem : null,
                        ReturnCodes = codes ? wanted.ReturnCodes : null,
                        Reboot = restart ? package.RestartsComputer : null,
                        Shutdown = restart && package.RestartsComputer && IsSet(existing.Shutdown) ? false : null,
                        IsPack = pack ? true : null,
                        File = hash is null ? null : content!.FileName,
                        Hash = hash,
                        Size = size,
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            void JoinGroups(int? snapinId)
            {
                if (package.RunsOnDeployment)
                {
                    _snapins.Add((package.Name, snapinId));
                }
            }
        }

        /// <summary>Groupe de stockage du snapin : celui qu'il a (principal d'abord), sinon celui du preset, sinon le premier.</summary>
        private async Task<int> SnapinStorageGroupAsync(int snapinId)
        {
            var rows = await Client.ListAllAsync<FogStorageAssociation>(
                FogClasses.SnapinGroupAssociation,
                new FogQuery().Where("snapinID", snapinId.ToString(CultureInfo.InvariantCulture)),
                cancellationToken).ConfigureAwait(false);
            if (rows.Where(r => r.SnapinId == snapinId && r.StorageGroupId is > 0).OrderByDescending(r => r.Primary == true).FirstOrDefault()?.StorageGroupId is { } own)
            {
                return own;
            }

            return Fog.StorageGroupId
                ?? (await Client.ListStorageGroupsAsync(cancellationToken).ConfigureAwait(false)).Data.Select(g => g.Id).Where(i => i is > 0).Min()
                ?? throw new InvalidOperationException("Le serveur FOG n'a aucun groupe de stockage.");
        }

        /// <summary>Case cochée : FOG donne « 1 », ou « true » selon la version.</summary>
        private static bool IsSet(string? value) => value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

        private static string NormalizeCodes(string? codes) =>
            string.Join('\n', (codes ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal));

        private static string OneLine(string? codes) => NormalizeCodes(codes).Replace("\n", ", ", StringComparison.Ordinal);

        // ----- Groupes -----

        private async Task GroupAsync(Draft draft, bool managed)
        {
            var name = draft.Name;
            var existing = await Client.FindGroupByNameAsync(name, cancellationToken).ConfigureAwait(false);
            var kernelArgs = managed ? Fog.Publish.GroupKernelArguments?.Trim() : null;
            if (existing is null)
            {
                draft.Created = true;
                Needs(FogClasses.Group, FogRight.Create);
                if (managed && _snapins.Count > 0)
                {
                    Needs(FogClasses.Group, FogRight.Edit);
                    foreach (var (snapin, _) in _snapins)
                    {
                        draft.Changes.Add(new FogPublishChange("snapin", null, snapin));
                    }
                }

                if (!apply)
                {
                    return;
                }

                var created = await Client.CreateGroupAsync(
                    new FogGroupDefinition { Name = name, Description = FogSnapinPlanner.GeneratedDescription(Preset), KernelArgs = kernelArgs },
                    cancellationToken).ConfigureAwait(false);
                var newId = RequireGroupId(created);
                draft.Id = newId;
                if (managed && SnapinIds() is { Count: > 0 } ids)
                {
                    await Client.AddSnapinsToGroupAsync(newId, ids, cancellationToken).ConfigureAwait(false);
                }

                _groups[name] = newId;
                return;
            }

            var id = RequireGroupId(existing);
            draft.Id = id;
            _groups[name] = id;
            if (!managed)
            {
                return;
            }

            if (kernelArgs is not null && draft.Compare("arguments du noyau", existing.KernelArgs, kernelArgs) && apply)
            {
                await Client.UpdateGroupAsync(id, new FogGroupDefinition { KernelArgs = kernelArgs }, cancellationToken).ConfigureAwait(false);
            }

            await GroupSnapinsAsync(draft, id, existing).ConfigureAwait(false);
            if (draft.Changes.Count > 0)
            {
                Needs(FogClasses.Group, FogRight.Edit);
            }

            await GroupHostsAsync(draft, id).ConfigureAwait(false);
        }

        private static int RequireGroupId(FogGroup group) => group.Id is > 0 and { } id
            ? id
            : throw new InvalidOperationException("FOG n'a pas renvoyé d'identifiant de groupe valide.");

        private List<int> SnapinIds() => _snapins.Select(s => s.Id).OfType<int>().ToList();

        /// <summary>
        /// Snapins du groupe. L'API ne dit pas lesquels il a, seulement combien : sans session web, l'association est demandée
        /// à chaque fois (elle ne fait qu'ajouter) et le compte dit si elle a servi.
        /// </summary>
        private async Task GroupSnapinsAsync(Draft draft, int groupId, FogGroup existing)
        {
            if (_snapins.Count == 0)
            {
                return;
            }

            IReadOnlyList<int>? associated = null;
            try
            {
                if (await SessionAsync().ConfigureAwait(false) is { } session)
                {
                    associated = await session.ListGroupSnapinIdsAsync(groupId, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is FogApiException or InvalidOperationException)
            {
                draft.Warnings.Add("Interface web de FOG : " + ex.Message);
            }

            var grants = Grants(existing);
            if (associated is not null || grants.Length == 0)
            {
                var missing = _snapins.Where(s => s.Id is not { } id || associated?.Contains(id) != true).ToList();
                draft.Changes.AddRange(missing.Select(s => new FogPublishChange("snapin", null, s.Name)));
                if (apply && missing.Select(s => s.Id).OfType<int>().ToList() is { Count: > 0 } ids)
                {
                    await Client.AddSnapinsToGroupAsync(groupId, ids, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            if (!apply)
            {
                draft.Changes.AddRange(_snapins.Where(s => s.Id is null).Select(s => new FogPublishChange("snapin", null, s.Name)));
                draft.Notes.Add("snapins associés au besoin");
                return;
            }

            await Client.AddSnapinsToGroupAsync(groupId, SnapinIds(), cancellationToken).ConfigureAwait(false);
            var after = await Client.FindGroupByNameAsync(draft.Name, cancellationToken).ConfigureAwait(false);
            if (after is not null && Grants(after) is var count && count != grants)
            {
                draft.Changes.Add(new FogPublishChange("associations", grants, count));
            }
        }

        private static string Grants(FogGroup group) =>
            group.Extra?.TryGetValue("grants", out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

        /// <summary>Vérifie chaque membre avant une écriture collective. Seule la fiche individuelle donne les réglages du domaine.</summary>
        private async Task<List<FogHost>> GroupMembersAsync(IReadOnlyList<int> ids, bool details)
        {
            // FOG liste deux fois un hôte à deux adresses principales : la dernière ligne lue suffit.
            var listed = new Dictionary<int, FogHost>();
            foreach (var batch in details ? [] : ids.Chunk(100))
            {
                var query = new FogQuery { Length = 500 }.Where("id", string.Join(',', batch));
                foreach (var host in await Client.ListAllAsync<FogHost>(FogClasses.Host, query, cancellationToken).ConfigureAwait(false))
                {
                    listed[host.Id ?? 0] = host;
                }
            }

            var members = new List<FogHost>(ids.Count);
            foreach (var id in ids)
            {
                if (details)
                {
                    Report((double)members.Count / ids.Count);
                }

                var host = details ? await Client.GetHostAsync(id, cancellationToken).ConfigureAwait(false) : listed.GetValueOrDefault(id);
                if (host is null || host.Id != id)
                {
                    throw new InvalidOperationException($"Impossible de vérifier l'hôte FOG n° {id}. Vérifiez les membres du groupe puis relancez la publication.");
                }

                members.Add(host);
            }

            return members;
        }

        private async Task GroupHostsAsync(Draft draft, int groupId)
        {
            var joinsDomain = Fog.Publish.GroupActiveDirectory;
            var hasImage = _imageId is not null || _imageExpected;
            if (!hasImage)
            {
                draft.Warnings.Add($"L'image « {_imageName} » est indisponible. Les hôtes du groupe gardent la leur.");
            }

            var disk = FogTargetDisk.From(Fog.Publish.TargetDisk);
            var arguments = Fog.Publish.GroupKernelArguments?.Trim() ?? string.Empty;
            var ids = await Client.ListGroupHostIdsAsync(groupId, cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return;
            }

            var name = joinsDomain ? RequireDomain() : string.Empty;
            var hosts = await GroupMembersAsync(ids, details: joinsDomain).ConfigureAwait(false);
            var others = hosts.Count(h => _imageId is null || h.ImageId != _imageId);
            if (hasImage && others > 0)
            {
                draft.Changes.Add(new FogPublishChange("image", null, $"« {_imageName} » pour {Count(others)}"));
                Needs(FogClasses.Group, FogRight.Edit);
                if (apply && _imageId is { } image)
                {
                    // Un succès sur le groupe ne garantit pas que tous les membres ont reçu l'image.
                    var written = await GroupImageAsync(draft, groupId, image, hosts).ConfigureAwait(false);
                    var saved = await GroupMembersAsync(written, details: false).ConfigureAwait(false);
                    if (saved.FirstOrDefault(h => h.ImageId != image) is { } unchanged)
                    {
                        throw new InvalidOperationException($"FOG n'a pas confirmé l'image « {_imageName} » pour l'hôte n° {unchanged.Id}. Vérifiez le groupe avant de relancer.");
                    }
                }
            }

            if (disk is null && hosts.Count(h => FogTargetDisk.IsOn(h.KernelDevice, h.KernelArgs, arguments)) is > 0 and var ruled)
            {
                // Rien ne dit si elle vient d'une publication passée ou d'un opérateur : elle n'est pas effacée.
                draft.Warnings.Add($"Règle de disque gardée par {Count(ruled)} : retirez-la de leur fiche FOG pour laisser FOG choisir.");
            }

            if (disk is not null || arguments.Length > 0)
            {
                await GroupStartAsync(draft, hosts, disk, arguments).ConfigureAwait(false);
            }

            if (!joinsDomain)
            {
                return;
            }

            var domain = Preset.Domain;
            var unit = domain.OrganizationalUnit?.Trim() ?? string.Empty;
            var user = JoinUser(domain) ?? string.Empty;
            var rule = FogHostSync.NameRule(Preset);
            var names = rule is null || hosts.All(h => h.UseAd == "1") ? [] : await ExpectedNamesAsync(rule, hosts).ConfigureAwait(false);
            var unnamed = hosts.Where(h => FogHostSync.IsProvisional(h, rule, names.GetValueOrDefault(h.Id!.Value))).ToList();
            if (unnamed.Count > 0)
            {
                // Un compte d'ordinateur serait créé sous ce nom provisoire.
                draft.Warnings.Add($"Sans domaine tant que leur nom n'est pas donné : {string.Join(", ", unnamed.Select(h => h.Name))}.");
                hosts = hosts.Except(unnamed).ToList();
                ids = hosts.Select(h => h.Id!.Value).ToList();
            }

            var outdated = hosts.Where(h => h.UseAd != "1" || !Same(h.AdDomain, name) || !Same(h.AdOu, unit) || !Same(h.AdUser, user))
                .Select(h => h.Id!.Value).ToList();
            if (outdated.Count > 0)
            {
                draft.Changes.Add(new FogPublishChange("domaine", null, $"« {name} » pour {Count(outdated.Count)}"));
            }

            var targets = domain.Password is { IsEmpty: false } ? ids : outdated;
            if (targets.Count == 0)
            {
                return;
            }

            if (domain.Password is { IsEmpty: false })
            {
                draft.Changes.Add(PasswordChange);
            }

            Needs(FogClasses.Host, FogRight.Edit);
            if (apply)
            {
                var json = new JsonObject();
                FogRequestJson.AddAd(json, true, name, unit, user, domain.Password, owner._secrets);
                await Client.JoinAsync(FogClasses.Host, targets, json, cancellationToken).ConfigureAwait(false);
                var saved = await GroupMembersAsync(outdated, details: true).ConfigureAwait(false);
                if (saved.FirstOrDefault(h => h.UseAd != "1" || !Same(h.AdDomain, name) || !Same(h.AdOu, unit)) is { } unchanged)
                {
                    throw new InvalidOperationException($"FOG n'a pas confirmé le domaine « {name} » pour l'hôte n° {unchanged.Id}. Vérifiez le groupe avant de relancer.");
                }
            }
        }

        /// <summary>Noms attendus ; aucun si le jeton n'a pas le droit de lire l'inventaire.</summary>
        private async Task<Dictionary<int, ExpectedComputerName>> ExpectedNamesAsync(ComputerNameRule rule, List<FogHost> hosts)
        {
            try
            {
                return await FogHostSync.ExpectedAsync(Client, rule, hosts, cancellationToken).ConfigureAwait(false);
            }
            catch (FogApiException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Forbidden)
            {
                return [];
            }
        }

        /// <summary>
        /// Donne l'image aux membres et rend ceux qui l'ont reçue. FOG refuse tout le groupe quand un seul membre a une tâche en cours :
        /// les autres sont alors écrits un par un.
        /// </summary>
        private async Task<IReadOnlyList<int>> GroupImageAsync(Draft draft, int groupId, int image, List<FogHost> hosts)
        {
            var ids = hosts.Select(h => h.Id!.Value).ToList();
            try
            {
                await Client.UpdateGroupAsync(groupId, new FogGroupDefinition { ImageId = image }, cancellationToken).ConfigureAwait(false);
                return ids;
            }
            catch (FogApiException ex) when (ex.StatusCode is System.Net.HttpStatusCode.UnprocessableEntity)
            {
                var busy = (await Client.ListActiveTasksAsync(cancellationToken).ConfigureAwait(false)).Select(t => t.HostId ?? 0).ToHashSet();
                var skipped = hosts.Where(h => h.ImageId != image && busy.Contains(h.Id!.Value)).ToList();
                if (!ids.Any(busy.Contains))
                {
                    throw;
                }

                foreach (var host in hosts.Where(h => h.ImageId != image && !busy.Contains(h.Id!.Value)))
                {
                    await Client.UpdateHostAsync(host.Id!.Value, new FogHostUpdate { ImageId = image }, cancellationToken).ConfigureAwait(false);
                }

                if (skipped.Count > 0)
                {
                    draft.Warnings.Add($"Image non donnée, tâche en cours : {string.Join(", ", skipped.Select(h => h.Name))}.");
                }

                return ids.Except(skipped.Select(h => h.Id!.Value)).ToList();
            }
        }

        /// <summary>
        /// Disque et arguments du noyau des hôtes : FOG ne lit au démarrage que la fiche de l'hôte, pas celle du groupe. Les autres
        /// arguments d'un hôte et un disque principal choisi pour lui restent.
        /// </summary>
        private async Task GroupStartAsync(Draft draft, List<FogHost> hosts, FogTargetDisk? disk, string arguments)
        {
            if (disk is { Losses.Count: > 0 })
            {
                draft.Warnings.Add("Règle du disque dans FOG : " + string.Join(", ", disk.Losses) + (disk.AsksOnHost ? ". Un poste à plusieurs disques demande lequel." : "."));
            }

            var kept = disk is null or { KernelDevice.Length: > 0 } ? [] : hosts.Where(h => !string.IsNullOrWhiteSpace(h.KernelDevice)).ToList();
            if (kept.Count > 0)
            {
                draft.Notes.Add("disque principal déjà choisi pour " + Count(kept.Count));
            }

            bool HasDevice(FogHost host) => disk is not { KernelDevice.Length: > 0 } || disk.KernelDevice == host.KernelDevice?.Trim();
            string Wanted(FogHost host)
            {
                var merged = FogKernelArguments.Merge(host.KernelArgs, arguments);
                return disk is null || kept.Contains(host) ? merged : disk.MergeArguments(merged);
            }

            var outdated = hosts.Where(h => !HasDevice(h) || !FogKernelArguments.AreSame(Wanted(h), h.KernelArgs)).ToList();
            if (outdated.Count == 0)
            {
                return;
            }

            var disks = outdated.Count(h => disk is not null && !kept.Contains(h) && (!HasDevice(h) || !FogKernelArguments.AreSame(disk.MergeArguments(h.KernelArgs), h.KernelArgs)));
            if (disks > 0)
            {
                draft.Changes.Add(new FogPublishChange("disque", null, $"{disk!.Text} pour {Count(disks)}"));
            }

            var others = outdated.Count(h => !FogKernelArguments.AreSame(FogKernelArguments.Merge(h.KernelArgs, arguments), h.KernelArgs));
            if (others > 0)
            {
                draft.Changes.Add(new FogPublishChange("arguments des hôtes", null, $"« {arguments} » pour {Count(others)}"));
            }

            Needs(FogClasses.Host, FogRight.Edit);
            if (!apply)
            {
                return;
            }

            foreach (var same in outdated.GroupBy(Wanted, StringComparer.Ordinal))
            {
                var json = new JsonObject { ["kernelArgs"] = same.Key };
                if (disk is { KernelDevice.Length: > 0 })
                {
                    json["kernelDevice"] = disk.KernelDevice;
                }

                await Client.JoinAsync(FogClasses.Host, same.Select(h => h.Id!.Value).ToList(), json, cancellationToken).ConfigureAwait(false);
            }

            // Un poste sans la règle serait effacé sur un autre disque : l'écriture est relue.
            var expected = outdated.ToDictionary(h => h.Id!.Value, Wanted);
            var saved = await GroupMembersAsync([.. expected.Keys], details: false).ConfigureAwait(false);
            if (saved.FirstOrDefault(h => !HasDevice(h) || !FogKernelArguments.AreSame(expected[h.Id!.Value], h.KernelArgs)) is { } unchanged)
            {
                throw new InvalidOperationException($"FOG n'a pas confirmé {(disk is null ? "les arguments du noyau" : "le disque")} de l'hôte n° {unchanged.Id}. Vérifiez sa fiche avant de déployer.");
            }
        }

        /// <summary>Mot de passe de jonction : FOG ne le restitue pas, il ne peut pas être comparé et part donc à chaque fois.</summary>
        private static FogPublishChange PasswordChange { get; } = new("mot de passe envoyé");

        private static string Count(int hosts) => hosts == 1 ? "1 hôte" : hosts.ToString(CultureInfo.InvariantCulture) + " hôtes";

        private static bool Same(string? left, string? right) =>
            string.Equals(left?.Trim() ?? string.Empty, right?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        private string RequireDomain() => Preset.Domain.Domain?.Trim() is { Length: > 0 } name
            ? name
            : throw new InvalidOperationException("aucun domaine n'est renseigné dans le preset");

        // ----- Réglages -----

        private async Task<IReadOnlyDictionary<string, FogSetting>> SettingsAsync() =>
            _settings ??= await Client.ListSettingsAsync(cancellationToken).ConfigureAwait(false);

        /// <summary>Compare un réglage et l'écrit s'il diffère. L'aperçu retient aussi la valeur, pour la suite de la comparaison.</summary>
        private async Task SettingAsync(Draft draft, string name, string label, string value, string? shownBefore = null, string? shownAfter = null)
        {
            var settings = await SettingsAsync().ConfigureAwait(false);
            if (!settings.TryGetValue(name, out var setting) || setting.Id is not { } id)
            {
                draft.Warnings.Add($"Ce serveur FOG n'a pas le réglage {name}.");
                return;
            }

            // FOG laisse vides les cases jamais cochées.
            var before = setting.Value?.Trim() ?? string.Empty;
            if (string.Equals(before, value, StringComparison.Ordinal) || (value == "0" && before.Length == 0))
            {
                return;
            }

            draft.Changes.Add(new FogPublishChange(label, shownBefore ?? before, shownAfter ?? value));
            Needs(FogClasses.Setting, FogRight.Edit);
            if (apply)
            {
                await Client.UpdateSettingAsync(id, value, cancellationToken).ConfigureAwait(false);
            }

            _formerSettings.TryAdd(name, before);
            setting.Value = value;
        }

        private Task SwitchAsync(Draft draft, string name, string label, bool value) =>
            SettingAsync(draft, name, label, value ? "1" : "0", value ? "non" : "oui", value ? "oui" : "non");

        // ----- Active Directory -----

        private async Task ActiveDirectoryAsync(Draft draft)
        {
            var domain = Preset.Domain;
            await SettingAsync(draft, "FOG_AD_DEFAULT_DOMAINNAME", "domaine", RequireDomain()).ConfigureAwait(false);
            await SettingAsync(draft, "FOG_AD_DEFAULT_OU", "unité d'organisation", domain.OrganizationalUnit?.Trim() ?? string.Empty).ConfigureAwait(false);
            await SettingAsync(draft, "FOG_AD_DEFAULT_USER", "compte", JoinUser(domain) ?? string.Empty).ConfigureAwait(false);
            if (domain.Password is not { IsEmpty: false } password)
            {
                return;
            }

            if (!(await SettingsAsync().ConfigureAwait(false)).TryGetValue("FOG_AD_DEFAULT_PASSWORD", out var setting) || setting.Id is not { } id)
            {
                draft.Warnings.Add("Ce serveur FOG n'a pas le réglage FOG_AD_DEFAULT_PASSWORD.");
                return;
            }

            draft.Changes.Add(PasswordChange);
            Needs(FogClasses.Setting, FogRight.Edit);
            if (apply && owner._secrets.Resolve(password, "Mot de passe de jonction au domaine") is { Length: > 0 } secret)
            {
                // Base64 : FOG déforme un mot de passe brut qui contient « | » ou qui se lit déjà en base64.
                await Client.UpdateSettingAsync(id, FogRequestJson.EncodeAdPassword(secret), cancellationToken).ConfigureAwait(false);
            }
        }

        // ----- Menu -----

        private async Task MenuAsync(Draft draft)
        {
            // L'entrée d'une publication précédente peut encore exister malgré l'échec de l'inscription.
            if (_items.Any(i => i.Kind == FogPublishKind.Registration && i.Outcome == FogPublishOutcome.Failed))
            {
                await Refuse(draft, "Réglages du menu PXE ignorés après l'échec de l'inscription.").ConfigureAwait(false);
                return;
            }

            var menu = Fog.Menu;
            if (menu.TimeoutSeconds is { } timeout)
            {
                await SettingAsync(draft, "FOG_PXE_MENU_TIMEOUT", "durée d'affichage (s)", timeout.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }

            if (menu.Hidden is { } hidden)
            {
                await SwitchAsync(draft, "FOG_PXE_MENU_HIDDEN", "menu masqué", hidden).ConfigureAwait(false);
            }

            if (menu.HiddenTimeoutSeconds is { } hiddenTimeout)
            {
                await SettingAsync(draft, "FOG_PXE_HIDDENMENU_TIMEOUT", "attente du menu masqué (s)", hiddenTimeout.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }

            if (menu.NoMenu is { } noMenu)
            {
                await SwitchAsync(draft, "FOG_NO_MENU", "aucun menu", noMenu).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(menu.BiosExitType))
            {
                await SettingAsync(draft, "FOG_BOOT_EXIT_TYPE", "démarrage du disque en BIOS", menu.BiosExitType.Trim()).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(menu.EfiExitType))
            {
                await SettingAsync(draft, "FOG_EFI_BOOT_EXIT_TYPE", "démarrage du disque en UEFI", menu.EfiExitType.Trim()).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(menu.DefaultEntry))
            {
                var name = menu.DefaultEntry.Trim();
                var entry = await Client.FindPxeMenuEntryAsync(name, cancellationToken).ConfigureAwait(false);
                var planned = !apply && (_items.Any(i => i.Kind == FogPublishKind.MenuEntry && i.Name == name)
                    || (Fog.Registration.Enabled && (Fog.Registration.AddMenuEntry || Fog.Registration.DefaultForUnknownHosts)
                        && Same(name, RegistrationEntryName(Fog.Registration))));
                if (entry is null && !planned)
                {
                    draft.Warnings.Add($"L'entrée de menu « {name} » n'existe pas dans FOG.");
                    return;
                }

                if (Fog.Registration.Enabled && Same(name, FormerRegistrationEntryName(Fog.Registration)))
                {
                    draft.Warnings.Add($"L'entrée de menu « {name} » vient de l'ancien modèle de nom : elle n'est plus choisie par défaut.");
                    return;
                }

                await MakeDefaultAsync(draft, name, entry?.Id).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Choisit l'entrée par défaut du menu. FOG retient celle du plus grand numéro parmi les entrées marquées, et seulement
        /// une entrée du menu principal.
        /// </summary>
        private async Task MakeDefaultAsync(Draft draft, string name, int? entryId)
        {
            _defaultEntry = name;
            var entries = await MenuEntriesAsync().ConfigureAwait(false);
            var current = entries.Where(e => e.Default == true).MaxBy(e => e.Id ?? 0);
            var target = entries.FirstOrDefault(e => entryId is not null && e.Id == entryId);
            if (target is not null && current?.Id == target.Id && target.Parent is null or 0 && target?.Default == true)
            {
                return;
            }

            draft.Changes.Add(new FogPublishChange("entrée par défaut", current?.Name, name));
            Needs(FogClasses.PxeMenu, FogRight.Edit);
            if (!apply || entryId is not { } id)
            {
                return;
            }

            await Client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, id, new JsonObject { ["parent"] = 0, ["default"] = true }, cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var other in entries.Where(e => e.Default == true && e.Id > id))
            {
                await Client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, other.Id, new JsonObject { ["default"] = false }, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
    }
}
