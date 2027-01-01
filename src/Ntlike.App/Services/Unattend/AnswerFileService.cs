using System.Text.RegularExpressions;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Unattend;

/// <summary>Emplacement d'un fichier de réponses, dont dépendent les passes écrites.</summary>
public enum AnswerFileKind
{
    /// <summary><c>autounattend.xml</c> à la racine du support.</summary>
    Media,

    /// <summary><c>Windows\Panther\unattend.xml</c> dans l'image.</summary>
    Image,

    /// <summary>Fichier remis à Sysprep sur le poste de référence.</summary>
    Sysprep,
}

/// <summary>
/// Fichier de réponses du preset : pour le support et l'image, les commandes ajoutées par les autres pages y figurent. Il sert aussi avec
/// une image que NTLike n'a pas construite : les commandes de première session du preset y restent, alors qu'une construction les confie à
/// <c>FirstLogon.ps1</c> (<see cref="BuildRequest.StandaloneAnswerFiles"/>).
/// </summary>
public sealed partial class AnswerFileService
{
    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IPlanInputs _inputs;
    private readonly ISecretResolver _secrets;
    private readonly IFileSystem _files;

    public AnswerFileService(ProjectSession session, BuildService build, IPlanInputs inputs, ISecretResolver secrets, IFileSystem files)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    public static string FileName(AnswerFileKind kind) => kind == AnswerFileKind.Media ? UnattendPlanner.MediaAnswerFileName : "unattend.xml";

    /// <summary>Contenu du fichier, mots de passe masqués ; aucun secret n'est lu ni demandé.</summary>
    /// <exception cref="InvalidOperationException">Le fichier ne peut pas être produit (message en français).</exception>
    public async Task<string> PreviewAsync(AnswerFileKind kind, CancellationToken cancellationToken = default)
    {
        var request = Capture();
        return await Task.Run(() => Indentation().Replace(AnswerFileMask.Apply(Generate(kind, request, MaskedSecrets.Instance)), m => new string(' ', 2 * m.Length)), cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Écrit le fichier avec ses vrais mots de passe. Ceux qui ne sont pas enregistrés sont demandés : à appeler depuis le fil de
    /// l'interface.
    /// </summary>
    /// <exception cref="OperationCanceledException">Saisie d'un mot de passe annulée.</exception>
    /// <exception cref="InvalidOperationException">Le fichier ne peut pas être produit (message en français).</exception>
    /// <exception cref="SecretResolutionException">Un mot de passe enregistré est illisible ici.</exception>
    public async Task SaveAsync(AnswerFileKind kind, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var request = Capture();
        var needed = new NeededSecrets(OwnSecrets(request.Preset));
        await Task.Run(() => Generate(kind, request, needed), cancellationToken);
        var answers = new AnsweredSecrets();
        foreach (var (secret, purpose) in needed.Requested)
        {
            answers.Add(secret, purpose, _secrets.Resolve(secret, purpose) is { Length: > 0 } value
                ? value
                : throw new OperationCanceledException("Saisie du mot de passe annulée."));
        }

        await Task.Run(() => _files.WriteAllText(path, Generate(kind, request, answers), UnattendDocument.FileEncoding), cancellationToken);
    }

    /// <summary>Tabulations en début de ligne, trop larges à l'écran.</summary>
    [GeneratedRegex(@"^\t+", RegexOptions.Multiline)]
    private static partial Regex Indentation();

    private Request Capture()
    {
        var edition = TargetEdition.Of(_session);
        var layout = _build.Layout;
        var editions = _session.Editions.ToList();
        var indexes = _session.SelectedIndexes.Distinct().Order().ToList();
        if (indexes.Count == 0 && edition is not null)
        {
            indexes.Add(edition.Index);
        }

        return new Request(
            NtlikeJson.Clone(_session.Preset),
            new BuildRequest
            {
                SourcePath = string.IsNullOrWhiteSpace(_session.SourcePath) ? layout.MediaDirectory : _session.SourcePath,
                WorkspaceRoot = layout.Root,
                Indexes = indexes,
                KnownImages = editions.Count > 0 || edition is null ? editions : [edition],
                PresetDirectory = _session.PresetPath is { Length: > 0 } path ? WinPath.GetDirectoryName(path) : null,
                StandaloneAnswerFiles = true,
            },
            IntegrationPaths.FromSession(_session),
            edition);
    }

    private string Generate(AnswerFileKind kind, Request request, ISecretResolver secrets)
    {
        var options = request.Preset.Unattend;
        if (!string.IsNullOrWhiteSpace(options.CustomAnswerFile))
        {
            return ReadCustomFile(request);
        }

        if (kind == AnswerFileKind.Sysprep)
        {
            return new UnattendGenerator().Generate(new UnattendRequest
            {
                Scenario = UnattendScenario.Sysprep,
                Options = options,
                Domain = request.Preset.Domain,
                NetworkAdapters = request.Preset.Additions.NetworkAdapters,
                Architecture = request.Edition?.Architecture is { } known && known != ImageArchitecture.Unknown ? known : ImageArchitecture.Amd64,
                TargetImage = request.Edition,
                Secrets = secrets,
            });
        }

        // Le fichier s'affiche même si sa création est désactivée.
        options.Enabled = true;
        options.WriteToMedia = kind == AnswerFileKind.Media;
        options.EmbedInImage = kind == AnswerFileKind.Image;
        var plan = new PlanBuilder(_build.Tools, _inputs).Build(request.Preset, request.Build, secrets, PresetValidationContexts.FromCatalogs(request.Build));
        var name = FileName(kind);
        var file = plan.Steps
            .Where(s => s.Phase == (kind == AnswerFileKind.Media ? PlanPhase.Media : PlanPhase.Unattend))
            .SelectMany(s => s.Actions)
            .OfType<WriteTextFileAction>()
            .FirstOrDefault(a => WinPath.GetFileName(a.Path).Equals(name, StringComparison.OrdinalIgnoreCase));
        return file?.Content ?? throw new InvalidOperationException("Le fichier de réponses n'a pas pu être créé.");
    }

    private string ReadCustomFile(Request request)
    {
        var path = request.Preset.Unattend.CustomAnswerFile!;
        return (request.Paths.Resolve(path) is { } file ? _inputs.TryReadText(file) : null)
            ?? throw new InvalidOperationException($"Fichier introuvable : {WinPath.GetFileName(IntegrationPaths.Clean(path))}");
    }

    /// <summary>Secrets que le fichier de réponses peut contenir ; les autres sections du preset n'y écrivent rien.</summary>
    private static IEnumerable<SecretValue> OwnSecrets(Preset preset) =>
        preset.Unattend.LocalAccounts.Select(a => a.Password)
            .Append(preset.Unattend.AdministratorPassword)
            .Append(preset.Unattend.AutoLogon.Password)
            .Append(preset.Domain.Password)
            .Append(preset.Domain.MachinePassword)
            .OfType<SecretValue>();

    private static (SecretStorage Storage, string? Protector, string? Data) KeyOf(SecretValue secret) => (secret.Storage, secret.Protector, secret.Data);

    private sealed record Request(Preset Preset, BuildRequest Build, IntegrationPaths Paths, WimImageInfo? Edition);

    /// <summary>Premier passage : note les secrets que le fichier demande.</summary>
    private sealed class NeededSecrets(IEnumerable<SecretValue> own) : ISecretResolver
    {
        private readonly HashSet<(SecretStorage, string?, string?)> _own = own.Select(KeyOf).ToHashSet();

        public List<(SecretValue Secret, string Purpose)> Requested { get; } = [];

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is not null && !secret.IsEmpty && _own.Contains(KeyOf(secret)) && !Requested.Any(r => r.Purpose == purpose && KeyOf(r.Secret) == KeyOf(secret)))
            {
                Requested.Add((secret, purpose));
            }

            return MaskedSecrets.Instance.Resolve(secret, purpose);
        }

        public bool IsPlaceholder(string value) => MaskedSecrets.Instance.IsPlaceholder(value);
    }

    /// <summary>Second passage : valeurs obtenues ; les secrets des autres sections restent masqués.</summary>
    private sealed class AnsweredSecrets : ISecretResolver
    {
        private readonly Dictionary<(SecretStorage, string?, string?, string), string> _values = [];

        public void Add(SecretValue secret, string purpose, string value) => _values[(secret.Storage, secret.Protector, secret.Data, purpose)] = value;

        public string? Resolve(SecretValue? secret, string purpose) =>
            secret is not null && _values.TryGetValue((secret.Storage, secret.Protector, secret.Data, purpose), out var value)
                ? value
                : MaskedSecrets.Instance.Resolve(secret, purpose);

        public bool IsPlaceholder(string value) => MaskedSecrets.Instance.IsPlaceholder(value);
    }
}
